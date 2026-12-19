import sys
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from close_openproject import CLOSED, DEVELOPED, PROJECT, close_ticket, openproject_client, read_closure


def event(body):
    return {
        "repository": {"full_name": "rmessinger/Panopticon"},
        "pull_request": {
            "number": 42, "merged": True, "base": {"ref": "main"},
            "merge_commit_sha": "abc", "body": body,
        },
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
        self.assertEqual(read_closure(event("Refs OP #3")), ([], ""))
        ids, note = read_closure(event("Closes OP: 3, 8, 3\nOP acceptance: validated locally"))
        self.assertEqual(ids, [3, 8])
        self.assertIn("/pull/42 (commit `abc`): validated locally", note)
        with self.assertRaises(ValueError):
            read_closure(event("Closes OP: 3"))
        with self.assertRaises(ValueError):
            read_closure(event("Closes OP: 3 and 4\nOP acceptance: validated locally"))

    def test_refuses_unmerged_pr(self):
        payload = event("Closes OP: 3\nOP acceptance: validated locally")
        payload["pull_request"]["merged"] = False
        with self.assertRaises(ValueError):
            read_closure(payload)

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
