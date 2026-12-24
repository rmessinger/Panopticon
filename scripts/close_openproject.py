"""Close explicitly accepted Panopticon work packages from a merged PR event."""

import argparse
import base64
import json
import os
import re
import sys
from urllib.error import HTTPError
from urllib.request import HTTPRedirectHandler, Request, build_opener


API = "https://projects.reid-corp.com/api/v3"
PROJECT = "/api/v3/projects/4"
DEVELOPED = "/api/v3/statuses/8"
CLOSED = "/api/v3/statuses/12"


def read_closure(pull_request, repository):
    if not pull_request.get("merged"):
        raise ValueError("Closure requires a merged PR.")

    lines = (pull_request.get("body") or "").splitlines()
    trailers = [line for line in lines if line.startswith("Closes OP:")]
    if not trailers:
        return [], ""
    evidence = [line.removeprefix("OP acceptance:").strip()
                for line in lines if line.startswith("OP acceptance:")]
    if len(evidence) != 1 or not evidence[0]:
        raise ValueError("An explicit closure requires one nonempty OP acceptance: line.")
    if len(trailers) != 1 or not re.fullmatch(r"Closes OP: [1-9]\d*(?:, *[1-9]\d*)*", trailers[0]):
        raise ValueError("Use one trailer in the form Closes OP: 123, 456.")

    ids = list(dict.fromkeys(int(item) for item in trailers[0].removeprefix("Closes OP:").split(",")))
    url = f"https://github.com/{repository}/pull/{pull_request['number']}"
    note = (f"Acceptance for merged PR {url} "
            f"(commit `{pull_request['merge_commit_sha']}`): {evidence[0]}")
    return ids, note


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def openproject_client(token):
    authorization = base64.b64encode(f"apikey:{token}".encode()).decode()
    opener = build_opener(NoRedirect())

    def request(path, method="GET", payload=None):
        data = json.dumps(payload).encode() if payload is not None else None
        req = Request(API + path, data=data, method=method, headers={
            "User-Agent": "Panopticon-OpenProject-Closure/1.0 (+https://github.com/rmessinger/Panopticon)",
            "Authorization": f"Basic {authorization}",
            "Content-Type": "application/json",
            "Accept": "application/hal+json",
        })
        try:
            with opener.open(req, timeout=30) as response:
                return json.load(response)
        except HTTPError as error:
            print(f"{method} {path}: HTTP {error.code}, "
                  f"CF-Ray: {error.headers.get('CF-Ray', 'none')}, "
                  f"request ID: {error.headers.get('X-Request-Id', 'none')}", file=sys.stderr)
            raise

    return request


def close_ticket(request, ticket_id, note, actor_id):
    path = f"/work_packages/{ticket_id}"
    ticket = request(path)
    links = ticket["_links"]
    if links["project"]["href"] != PROJECT:
        raise ValueError("work package is outside Panopticon")
    status = links["status"]["href"]
    if status == CLOSED:
        return "already Closed"
    if status != DEVELOPED:
        raise ValueError("work package must be Developed before automated closure")

    # Record acceptance first so a failed or interrupted run cannot leave a
    # closed ticket without evidence. A rerun reuses this account's comment.
    activities = request(path + "/activities")["_embedded"]["elements"]
    if not any(item.get("comment", {}).get("raw") == note
               and item["_links"]["user"]["href"] == f"/api/v3/users/{actor_id}"
               for item in activities):
        request(path + "/activities", "POST", {"comment": {"raw": note}})

    for attempt in range(2):
        ticket = request(path)
        if (ticket["_links"]["project"]["href"] != PROJECT
                or ticket["_links"]["status"]["href"] != DEVELOPED):
            raise ValueError("work package changed while recording acceptance; review and rerun")
        try:
            request(path, "PATCH", {"lockVersion": ticket["lockVersion"], "_links": {"status": {"href": CLOSED}}})
            break
        except HTTPError as error:
            if error.code != 409 or attempt:
                raise
    if request(path)["_links"]["status"]["href"] != CLOSED:
        raise ValueError("could not verify Closed after the update")
    return "Closed (verified)"


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("event_path", help="JSON file containing the PRs merged by this push.")
    parser.add_argument("--validate", action="store_true", help="Check every PR without contacting OpenProject.")
    args = parser.parse_args(argv)
    with open(args.event_path, encoding="utf-8") as source:
        event = json.load(source)
    full_name = event["repository"]["full_name"]
    for sha in event.get("unresolved", []):
        print(f"Commit {sha} has no matching merged PR; review it.", file=sys.stderr)

    request = None
    actor_id = None
    failed = False
    for pull_request in event["pull_requests"]:
        number = pull_request.get("number", "?")
        try:
            ids, note = read_closure(pull_request, full_name)
            if ids and not args.validate:
                if request is None:
                    token = os.environ.get("OPENPROJECT_TOKEN")
                    if not token:
                        raise ValueError("OPENPROJECT_TOKEN is missing from the openproject-closure environment.")
                    request = openproject_client(token)
                    actor_id = request("/users/me")["id"]
                for ticket_id in ids:
                    try:
                        result = close_ticket(request, ticket_id, note, actor_id)
                        print(f"PR #{number}, OP #{ticket_id}: {result}")
                    except (OSError, ValueError, KeyError) as error:
                        failed = True
                        print(f"PR #{number}, OP #{ticket_id}: {error}", file=sys.stderr)
            else:
                print(f"PR #{number}: closure targets {ids}")
        except (OSError, ValueError, KeyError) as error:
            failed = True
            print(f"PR #{number}: {error}", file=sys.stderr)
    if event.get("unresolved"):
        failed = True
    return 1 if failed else 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError) as error:
        sys.exit(str(error))
