import contextlib
import io
import json
import subprocess
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import find_merged_prs


BEFORE = "1111111111111111111111111111111111111111"
SHA = "2222222222222222222222222222222222222222"
ZEROS = "0" * 40


def pull(number, commit, body, merged_at="2026-12-20T00:00:00Z", base="feature-below"):
    return {
        "number": number, "merged_at": merged_at, "merge_commit_sha": commit,
        "base": {"ref": base}, "body": body,
    }


def closure_body(ticket):
    return (f"Summary of group work.\n\nCloses OP: {ticket}\n"
            f"OP acceptance: #{ticket} passed the route tests.\n")


class Runner:
    """Fake command runner for git and gh, with a scripted gh answer queue."""

    def __init__(self, rev_list="", subjects=(), gh=(), ancestor=True):
        self.rev_list = rev_list
        self.subjects = list(subjects)
        self.gh = list(gh)
        self.ancestor = ancestor
        self.commands = []
        self.sleeps = []

    def __call__(self, command):
        self.commands.append(command)
        if command[0] == "git":
            if command[1] == "merge-base":
                if self.ancestor:
                    return ""
                raise subprocess.CalledProcessError(1, command)
            if command[1] == "rev-list":
                return self.rev_list
            return self.subjects.pop(0)
        answer = self.gh.pop(0)
        if isinstance(answer, Exception):
            raise answer
        return answer

    def gh_calls(self):
        return [command for command in self.commands if command[0] == "gh"]

    def run(self, before, sha, repository="rmessinger/Panopticon"):
        stdout, stderr = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            result = find_merged_prs.find_pull_requests(before, sha, repository,
                                                        run=self, sleep=self.sleeps.append)
        return result, stdout.getvalue(), stderr.getvalue()


class FindPullRequestsTests(unittest.TestCase):
    def test_finds_every_pr_of_a_stack_push_in_merge_order(self):
        commits = ["c1", "c2", "c3"]
        runner = Runner(
            rev_list="\n".join(commits),
            subjects=["Bottom (#462)", "Middle (#464)", "Top (#477)"],
            gh=[json.dumps([pull(462, "c1", closure_body(1191), base="main")]),
                json.dumps([pull(464, "c2", closure_body(1231))]),
                json.dumps([pull(477, "c3", closure_body(1243))])],
        )
        result, stdout, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"], [
            {"number": 462, "merge_commit_sha": "c1", "merged": True,
             "body": "Closes OP: 1191\nOP acceptance: #1191 passed the route tests."},
            {"number": 464, "merge_commit_sha": "c2", "merged": True,
             "body": "Closes OP: 1231\nOP acceptance: #1231 passed the route tests."},
            {"number": 477, "merge_commit_sha": "c3", "merged": True,
             "body": "Closes OP: 1243\nOP acceptance: #1243 passed the route tests."},
        ])
        self.assertEqual(result["unresolved"], [])
        self.assertEqual(result["repository"], {"full_name": "rmessinger/Panopticon"})
        self.assertEqual(stdout, "")

    def test_associations_that_do_not_match_the_commit_are_never_used(self):
        runner = Runner(
            rev_list="c1",
            subjects=["Squashed group push"],
            gh=[json.dumps([pull(500, "other-sha", closure_body(1)),
                            pull(501, "c1", closure_body(2), merged_at=None)])]
                + [json.dumps([])] * find_merged_prs.MAX_ATTEMPTS,
        )
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"], [])
        self.assertEqual(result["unresolved"], ["c1"])
        self.assertEqual(len(runner.gh_calls()), find_merged_prs.MAX_ATTEMPTS)

    def test_retries_through_github_lag_until_the_pr_appears(self):
        runner = Runner(
            rev_list="c1",
            subjects=["Group 3 (#477)"],
            gh=[json.dumps([]), json.dumps([pull(477, "c1", closure_body(1243))])],
        )
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"][0]["number"], 477)
        self.assertEqual(result["unresolved"], [])
        self.assertEqual(len(runner.sleeps), 1)
        self.assertEqual(len(runner.gh_calls()), 2)

    def test_reports_unresolved_after_the_attempt_budget_is_spent(self):
        runner = Runner(rev_list="c1", subjects=["Group 3 (#477)"],
                        gh=[json.dumps([])] * find_merged_prs.MAX_ATTEMPTS + ["unused"])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["unresolved"], ["c1"])
        self.assertEqual(result["pull_requests"], [])
        self.assertEqual(len(runner.gh_calls()), find_merged_prs.MAX_ATTEMPTS)
        self.assertEqual(len(runner.sleeps), find_merged_prs.MAX_ATTEMPTS - 1)

    def test_failed_gh_calls_count_as_attempts(self):
        failure = subprocess.CalledProcessError(1, ["gh"])
        runner = Runner(rev_list="c1", subjects=["Group 3 (#477)"],
                        gh=[failure] * find_merged_prs.MAX_ATTEMPTS + ["unused"])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["unresolved"], ["c1"])
        self.assertEqual(len(runner.gh_calls()), find_merged_prs.MAX_ATTEMPTS)

    def test_failed_lookup_never_skips_a_commit_without_a_pr_reference(self):
        failure = subprocess.CalledProcessError(1, ["gh"])
        runner = Runner(rev_list="c1", subjects=["Reworded squash subject"],
                        gh=[failure, json.dumps([pull(462, "c1", closure_body(1191))])])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"][0]["number"], 462)

    def test_failed_lookup_then_empty_answer_is_a_direct_commit(self):
        failure = subprocess.CalledProcessError(1, ["gh"])
        runner = Runner(rev_list="c1", subjects=["Update release notes"],
                        gh=[failure, json.dumps([])])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertIsNone(result)

    def test_acceptance_line_alone_is_not_a_closure(self):
        runner = Runner(rev_list="c1", subjects=["Group 1 (#462)"],
                        gh=[json.dumps([pull(462, "c1", "OP acceptance: tests passed.")])])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertIsNone(result)

    def test_direct_commit_without_pr_signs_is_skipped_without_retry(self):
        runner = Runner(rev_list="c1", subjects=["Update release notes"], gh=[json.dumps([])])
        result, stdout, _ = runner.run(BEFORE, SHA)
        self.assertIsNone(result)
        self.assertEqual(len(runner.gh_calls()), 1)
        self.assertEqual(runner.sleeps, [])
        self.assertEqual(stdout, "")

    def test_all_zero_before_falls_back_to_the_tip_alone(self):
        runner = Runner(subjects=["Group 3 (#471)"],
                        gh=[json.dumps([pull(471, SHA, closure_body(950))])])
        result, _, stderr = runner.run(ZEROS, SHA)
        self.assertEqual(result["pull_requests"][0]["number"], 471)
        self.assertIn("::warning::", stderr)
        self.assertFalse(any(command[1] == "merge-base" for command in runner.commands))

    def test_before_that_is_not_an_ancestor_falls_back_to_the_tip_alone(self):
        runner = Runner(subjects=["Group 3 (#471)"], ancestor=False,
                        gh=[json.dumps([pull(471, SHA, closure_body(950))])])
        result, _, stderr = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"][0]["number"], 471)
        self.assertIn("::warning::", stderr)

    def test_concatenated_paginated_arrays_are_all_read(self):
        runner = Runner(rev_list="c1", subjects=["Group 1 (#462)"],
                        gh=[json.dumps([pull(462, "c1", closure_body(1191))]) + json.dumps([])])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"][0]["number"], 462)

    def test_bodies_are_reduced_to_the_closure_lines(self):
        body = ("A noisy description paragraph.\n\n"
                "Closes OP: 5, 6\nSome middle line.\nOP acceptance: #5 ok; #6 ok.\nTrailer.")
        runner = Runner(rev_list="c1", subjects=["Group 1 (#462)"],
                        gh=[json.dumps([pull(462, "c1", body)])])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"][0]["body"],
                         "Closes OP: 5, 6\nOP acceptance: #5 ok; #6 ok.")

    def test_pr_without_closure_lines_is_left_out_and_not_unresolved(self):
        runner = Runner(rev_list="c1", subjects=["Group 1 (#462)"],
                        gh=[json.dumps([pull(462, "c1", "No closure lines here.")])])
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertIsNone(result)

    def test_ambiguous_matches_stay_unresolved(self):
        runner = Runner(
            rev_list="c1",
            subjects=["Group 1 (#462)"],
            gh=[json.dumps([pull(462, "c1", closure_body(1191)),
                            pull(463, "c1", closure_body(1192))])],
        )
        result, _, _ = runner.run(BEFORE, SHA)
        self.assertEqual(result["pull_requests"], [])
        self.assertEqual(result["unresolved"], ["c1"])


class MainTests(unittest.TestCase):
    def run_main(self, argv, result, env=None):
        stdout, stderr = io.StringIO(), io.StringIO()
        with patch.object(find_merged_prs, "find_pull_requests", return_value=result):
            with patch.dict("os.environ", env, clear=bool(env is not None)):
                with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                    code = find_merged_prs.main(argv)
        return code, stdout.getvalue(), stderr.getvalue()

    def test_prints_nothing_when_there_is_nothing_to_do(self):
        code, stdout, _ = self.run_main([BEFORE, SHA], None, {"GITHUB_REPOSITORY": "r/p"})
        self.assertEqual(code, 0)
        self.assertEqual(stdout, "")

    def test_prints_one_line_of_json(self):
        event = {"repository": {"full_name": "r/p"}, "pull_requests": [], "unresolved": ["c1"]}
        code, stdout, _ = self.run_main([BEFORE, SHA], event, {"GITHUB_REPOSITORY": "r/p"})
        self.assertEqual(code, 0)
        self.assertEqual(stdout, json.dumps(event) + "\n")

    def test_fails_without_a_repository(self):
        code, stdout, _ = self.run_main([BEFORE, SHA], None, {})
        self.assertEqual(code, 2)
        self.assertEqual(stdout, "")


if __name__ == "__main__":
    unittest.main()
