import contextlib
import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import close_openproject
from close_openproject import CLOSED, DEVELOPED, PROJECT, close_ticket, main, openproject_client, read_closure


REPOSITORY = "rmessinger/Panopticon"


def pr(body, **overrides):
    payload = {"number": 42, "merged": True, "merge_commit_sha": "abc", "body": body}
    payload.update(overrides)
    return payload


def event(pull_requests, unresolved=()):
    return {
        "repository": {"full_name": REPOSITORY},
        "pull_requests": pull_requests,
        "unresolved": list(unresolved),
    }


def ticket(status=DEVELOPED, project=PROJECT, version=1):
    return {"lockVersion": version, "_links": {"status": {"href": status}, "project": {"href": project}}}


class ClosureTests(unittest.TestCase):
    @patch("close_openproject.build_opener")
    def test_identifies_client_to_public_gateway(self, build):
        send = build.return_value.open
        send.return_value.__enter__.return_value.read.return_value = b'{"id":9}'
        openproject_client("test")("/users/me")
        request = send.call_args.args[0]
        self.assertTrue(request.get_header("User-agent").startswith("Panopticon-OpenProject-Closure/"))

    def test_requires_explicit_accepted_closure(self):
        self.assertEqual(read_closure(pr("Refs OP #3"), REPOSITORY), ([], ""))
        ids, note = read_closure(pr("Closes OP: 3, 8, 3\nOP acceptance: validated locally"), REPOSITORY)
        self.assertEqual(ids, [3, 8])
        self.assertIn("/pull/42 (commit `abc`): validated locally", note)
        with self.assertRaises(ValueError):
            read_closure(pr("Closes OP: 3"), REPOSITORY)
        with self.assertRaises(ValueError):
            read_closure(pr("Closes OP: 3 and 4\nOP acceptance: validated locally"), REPOSITORY)

    def test_accepts_a_pr_without_base_information(self):
        ids, _ = read_closure(pr("Closes OP: 3\nOP acceptance: validated locally"), REPOSITORY)
        self.assertEqual(ids, [3])

    def test_refuses_unmerged_pr(self):
        payload = pr("Closes OP: 3\nOP acceptance: validated locally", merged=False)
        with self.assertRaises(ValueError):
            read_closure(payload, REPOSITORY)

    def test_records_evidence_and_updates_with_fresh_lock_version(self):
        request = Mock(side_effect=[ticket(), {"_embedded": {"elements": []}}, {}, ticket(version=2), {}, ticket(CLOSED)])
        self.assertEqual(close_ticket(request, 3, "evidence", 9), "Closed (verified)")
        request.assert_any_call("/work_packages/3/activities", "POST", {"comment": {"raw": "evidence"}})
        request.assert_any_call("/work_packages/3", "PATCH", {
            "lockVersion": 2, "_links": {"status": {"href": CLOSED}},
        })

    def test_does_not_write_to_other_projects_or_unready_tickets(self):
        for response in (ticket(project="/api/v3/projects/3"), ticket(status="/api/v3/statuses/7")):
            request = Mock(return_value=response)
            with self.assertRaises(ValueError):
                close_ticket(request, 3, "evidence", 9)
            request.assert_called_once_with("/work_packages/3")

    def test_already_closed_is_a_no_op(self):
        request = Mock(return_value=ticket(CLOSED))
        self.assertEqual(close_ticket(request, 3, "evidence", 9), "already Closed")
        request.assert_called_once_with("/work_packages/3")

    def test_reuses_own_comment_after_failed_patch(self):
        activities = {"_embedded": {"elements": [
            {"comment": {"raw": "evidence"}, "_links": {"user": {"href": "/api/v3/users/9"}}}
        ]}}
        request = Mock(side_effect=[ticket(), activities, ticket(), {}, ticket(CLOSED)])
        close_ticket(request, 3, "evidence", 9)
        self.assertNotIn("POST", [call.args[1] for call in request.call_args_list if len(call.args) > 1])


class MainTests(unittest.TestCase):
    def run_main(self, payload, *flags):
        handle = tempfile.NamedTemporaryFile("w", suffix=".json", delete=False)
        json.dump(payload, handle)
        handle.close()
        self.addCleanup(os.unlink, handle.name)
        stdout, stderr = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            code = main([handle.name, *flags])
        return code, stdout.getvalue(), stderr.getvalue()

    def test_processes_the_remaining_prs_when_one_is_malformed(self):
        payload = event([
            pr("Closes OP: 3", number=1),
            pr("Closes OP: 3, 8\nOP acceptance: validated locally", number=2),
        ])
        code, stdout, stderr = self.run_main(payload, "--validate")
        self.assertEqual(code, 1)
        self.assertIn("PR #1", stderr)
        self.assertIn("PR #2: closure targets [3, 8]", stdout)

    def test_reports_an_unresolved_commit(self):
        code, _, stderr = self.run_main(event([], unresolved=["f001"]), "--validate")
        self.assertEqual(code, 1)
        self.assertIn("f001", stderr)

    def test_all_valid_prs_exit_zero(self):
        payload = event([
            pr("Closes OP: 3\nOP acceptance: validated locally", number=1),
            pr("Refs OP #9", number=2),
        ])
        code, stdout, _ = self.run_main(payload, "--validate")
        self.assertEqual(code, 0)
        self.assertIn("closure targets [3]", stdout)

    def test_closes_every_pr_even_when_one_ticket_fails(self):
        responses = [
            {"id": 9},
            ticket(project="/api/v3/projects/3"),
            ticket(),
            {"_embedded": {"elements": []}},
            {},
            ticket(version=2),
            {},
            ticket(CLOSED),
        ]
        request = Mock(side_effect=responses)
        payload = event([
            pr("Closes OP: 3\nOP acceptance: first evidence", number=1),
            pr("Closes OP: 8\nOP acceptance: second evidence", number=2),
        ])
        with patch.dict(os.environ, {"OPENPROJECT_TOKEN": "token"}):
            with patch.object(close_openproject, "openproject_client", return_value=request):
                code, stdout, stderr = self.run_main(payload)
        self.assertEqual(code, 1)
        self.assertIn("PR #1, OP #3", stderr)
        self.assertIn("OP #8: Closed (verified)", stdout)
        request.assert_any_call("/work_packages/8", "PATCH", {
            "lockVersion": 2, "_links": {"status": {"href": CLOSED}},
        })

    def test_validate_never_contacts_openproject_or_needs_a_token(self):
        payload = event([pr("Closes OP: 3\nOP acceptance: validated locally", number=1)])
        with patch.dict(os.environ, clear=True):
            with patch.object(close_openproject, "openproject_client") as client:
                code, stdout, _ = self.run_main(payload, "--validate")
        self.assertEqual(code, 0)
        self.assertIn("closure targets [3]", stdout)
        client.assert_not_called()


if __name__ == "__main__":
    unittest.main()
