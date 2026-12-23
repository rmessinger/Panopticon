"""Find the PRs whose merge commits a push landed on main, for OpenProject closure.

Prints one line of JSON on stdout when there is something to process and
nothing at all otherwise; diagnostics go to stderr. Before/after default to
the push event's GITHUB_EVENT_BEFORE and GITHUB_SHA.
"""

import argparse
import json
import os
import re
import subprocess
import sys
import time


MAX_ATTEMPTS = 5
RETRY_DELAY_SECONDS = 10
CLOSURE_PREFIXES = ("Closes OP:", "OP acceptance:")
TIP_REFERENCE = re.compile(r"\(#\d+\)$")
FULL_SHA = re.compile(r"(?!0{40})[0-9a-f]{40}")


def warn(message):
    print(f"::warning::{message}", file=sys.stderr)


def run_command(command):
    completed = subprocess.run(command, check=True, capture_output=True, text=True)
    return completed.stdout


def parse_concatenated_arrays(text):
    """Split the concatenated JSON arrays `gh api --paginate` prints."""
    decoder = json.JSONDecoder()
    arrays = []
    index = 0
    while index < len(text):
        while index < len(text) and text[index].isspace():
            index += 1
        if index >= len(text):
            break
        value, index = decoder.raw_decode(text, index)
        arrays.append(value)
    return arrays


def commit_range(before, sha, run):
    if not FULL_SHA.fullmatch(before or ""):
        warn(f"Push event carries no usable before SHA ({before!r}); considering only {sha}.")
        return [sha]
    try:
        run(["git", "merge-base", "--is-ancestor", before, sha])
    except subprocess.CalledProcessError:
        warn(f"{before} is not an ancestor of {sha}; considering only {sha}.")
        return [sha]
    return run(["git", "rev-list", "--first-parent", "--reverse", f"{before}..{sha}"]).split()


def subject_of(commit, run):
    return run(["git", "show", "-s", "--format=%s", commit]).strip()


def associated_pull_requests(commit, repository, run):
    output = run(["gh", "api", "--paginate", f"repos/{repository}/commits/{commit}/pulls"])
    return [pull for array in parse_concatenated_arrays(output) for pull in array]


def resolve(commit, subject, fetch, sleep, max_attempts=MAX_ATTEMPTS):
    """Return "found"/"skipped"/"unresolved" plus the matching PR, if any."""
    expects_pull_request = bool(TIP_REFERENCE.search(subject))
    for attempt in range(max_attempts):
        answered = True
        try:
            pulls = fetch(commit)
        except (subprocess.CalledProcessError, OSError) as error:
            warn(f"PR lookup for {commit} failed: {getattr(error, 'stderr', '') or error}")
            pulls = []
            answered = False
        matches = [pull for pull in pulls
                   if pull.get("merged_at") and pull.get("merge_commit_sha") == commit]
        if len(matches) == 1:
            return "found", matches[0]
        if len(matches) > 1:
            warn(f"{len(matches)} merged PRs claim commit {commit}; leaving it unresolved.")
            return "unresolved", None
        # A commit on main with no (#N) reference and no associated PRs is a
        # direct push; anything else can still be missing because GitHub
        # indexes associations shortly after a stack merge.
        expects_pull_request = expects_pull_request or bool(pulls)
        if answered and not expects_pull_request:
            return "skipped", None
        if attempt + 1 < max_attempts:
            warn(f"No merged PR recorded for {commit} yet; retrying in {RETRY_DELAY_SECONDS}s.")
            sleep(RETRY_DELAY_SECONDS)
    return "unresolved", None


def closure_lines(body):
    lines = [line for line in body.splitlines() if line.startswith(CLOSURE_PREFIXES)]
    if not any(line.startswith("Closes OP:") for line in lines):
        return ""
    return "\n".join(lines)


def find_pull_requests(before, sha, repository, run=run_command, sleep=time.sleep):
    commits = commit_range(before, sha, run)
    resolved = []
    unresolved = []
    for commit in commits:
        status, pull = resolve(commit, subject_of(commit, run),
                               lambda tip: associated_pull_requests(tip, repository, run), sleep)
        if status == "found":
            body = closure_lines(pull.get("body") or "")
            if body:
                resolved.append({
                    "number": pull["number"],
                    "merge_commit_sha": pull["merge_commit_sha"],
                    "merged": True,
                    "body": body,
                })
        elif status == "unresolved":
            unresolved.append(commit)
    if not resolved and not unresolved:
        return None
    return {"repository": {"full_name": repository},
            "pull_requests": resolved,
            "unresolved": unresolved}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before", nargs="?", default=os.environ.get("GITHUB_EVENT_BEFORE", ""),
                        help="Push event's before SHA; defaults to GITHUB_EVENT_BEFORE.")
    parser.add_argument("after", nargs="?", default=os.environ.get("GITHUB_SHA", ""),
                        help="Push event's after SHA; defaults to GITHUB_SHA.")
    args = parser.parse_args(argv)
    repository = os.environ.get("GITHUB_REPOSITORY")
    if not repository or not FULL_SHA.fullmatch(args.after or ""):
        missing = "GITHUB_REPOSITORY" if not repository else "GITHUB_SHA"
        print(f"{missing} is not set.", file=sys.stderr)
        return 2
    result = find_pull_requests(args.before, args.after, repository)
    if result is not None:
        print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main())
