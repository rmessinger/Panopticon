#!/usr/bin/env python3
"""Offline tests for scripts/ci_test_gate.py."""

from __future__ import annotations

import contextlib
import importlib.util
import io
import json
import os
import re
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest.mock import patch
from xml.sax.saxutils import escape

SCRIPT_PATH = Path(__file__).resolve().parents[1] / "ci_test_gate.py"
spec = importlib.util.spec_from_file_location("ci_test_gate", SCRIPT_PATH)
gate = importlib.util.module_from_spec(spec)
assert spec and spec.loader
spec.loader.exec_module(gate)

KNOWN = "Panopticon, Tests, Data, InstallationLocator, SteamLocatorTests, FindInstallations FindsGeneralsOnThisMachine"
KNOWN_DOTTED = "Panopticon.Tests.Data.Map.MapFileTests.CanRoundtripMaps"


def trx_text(rows, *, counters=None, summary_outcome="Failed", run_info_outcome=None, summary=True):
    """Build a TRX document. rows: (testName, outcome, message)."""
    failed = sum(1 for _, o, _ in rows if o == "Failed")
    passed = sum(1 for _, o, _ in rows if o == "Passed")
    not_executed = sum(1 for _, o, _ in rows if o == "NotExecuted")
    default_counters = {
        "total": len(rows),
        "executed": len(rows) - not_executed,
        "passed": passed,
        "failed": failed,
        "notExecuted": 0,
    }
    if counters is not None:
        default_counters.update(counters)
    results = []
    for name, outcome, message in rows:
        msg = f"<Output><ErrorInfo><Message>{escape(message)}</Message></ErrorInfo></Output>" if message else ""
        results.append(
            f'<UnitTestResult executionId="x" testId="y" testName="{escape(name, {chr(34): "&quot;"})}" '
            f'outcome="{outcome}">{msg}</UnitTestResult>'
        )
    counter_attrs = " ".join(f'{k}="{v}"' for k, v in default_counters.items())
    run_info = ""
    if run_info_outcome:
        run_info = f'<RunInfos><RunInfo text="info" outcome="{run_info_outcome}" timestamp="t"/></RunInfos>'
    summary_xml = (
        f'<ResultSummary outcome="{summary_outcome}"><Counters {counter_attrs}/></ResultSummary>' if summary else ""
    )
    return (
        '<?xml version="1.0" encoding="utf-8"?>'
        f'<TestRun id="r" xmlns="{gate.TRX_NS}">{run_info}'
        f"<Results>{''.join(results)}</Results>{summary_xml}</TestRun>"
    )


class GateTestCase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self._tmp.name)
        self.manifest = self.dir / "known-failures.json"
        self.write_manifest([{"test": KNOWN, "since": "x", "reason": "r", "tracking": "TF-01"},
                             {"test": KNOWN_DOTTED, "since": "x", "reason": "r", "tracking": "TF-06"}])
        self.trx = self.dir / "out" / "proj.trx"
        self.log = self.dir / "out" / "proj.log"
        self.trx.parent.mkdir()
        self.log.write_text("2026-12-26T10:00:00.000-05:00 ok\n", encoding="utf-8")

    def tearDown(self):
        self._tmp.cleanup()

    def write_manifest(self, data):
        self.manifest.write_text(data if isinstance(data, str) else json.dumps(data), encoding="utf-8")

    def write_trx(self, text):
        self.trx.write_text(text, encoding="utf-8")

    def evaluate(self, exit_code, extra=()):
        argv = ["evaluate", "--project", "proj", "--manifest", str(self.manifest), "--trx", str(self.trx),
                "--log", str(self.log), "--exit-code", str(exit_code), *extra]
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
            code = gate.main(argv)
        return code, out.getvalue()


class ManifestTests(GateTestCase):
    def test_entries_load_verbatim(self):
        self.assertEqual(gate.load_manifest(str(self.manifest)), [KNOWN, KNOWN_DOTTED])

    def test_invalid_manifests_fail_closed(self):
        cases = {
            "not json": "[",
            "not array": json.dumps({"test": KNOWN}),
            "missing test": json.dumps([{"reason": "x"}]),
            "empty test": json.dumps([{"test": ""}]),
            "non-string test": json.dumps([{"test": 3}]),
            "non-object entry": json.dumps(["x"]),
        }
        for label, text in cases.items():
            with self.subTest(label):
                self.write_manifest(text)
                with self.assertRaises(gate.GateError):
                    gate.load_manifest(str(self.manifest))

    def test_missing_manifest_fails_closed(self):
        with self.assertRaises(gate.GateError):
            gate.load_manifest(str(self.dir / "absent.json"))

    def test_invalid_manifest_is_exit_2_from_cli(self):
        self.write_manifest("[")
        self.write_trx(trx_text([("a", "Passed", "")]))
        code, _ = self.evaluate(0)
        self.assertEqual(code, 2)


class ExactMatchTests(GateTestCase):
    def test_known_failures_match_exactly_with_commas_and_dots(self):
        self.write_trx(trx_text([(KNOWN_DOTTED, "Failed", "boom"), (KNOWN, "Failed", "x")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 0, out)
        self.assertIn("verdict=pass", out)

    def test_trailing_space_is_not_a_match(self):
        self.write_trx(trx_text([(KNOWN + " ", "Failed", "boom")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 1, out)
        self.assertIn("NEW FAILURE", out)

    def test_case_difference_is_not_a_match(self):
        self.write_trx(trx_text([(KNOWN.lower(), "Failed", "boom")]))
        code, _ = self.evaluate(1)
        self.assertEqual(code, 1)

    def test_partial_name_is_not_a_match(self):
        self.write_trx(trx_text([(KNOWN_DOTTED.replace("CanRoundtripMaps", "CanRoundtrip"), "Failed", "boom")]))
        code, _ = self.evaluate(1)
        self.assertEqual(code, 1)

    def test_unlisted_failure_is_test_failure_exit_1(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x"), ("Panopticon.Other.Test", "Failed", "new boom")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 1)
        self.assertIn("NEW FAILURE (not in manifest): Panopticon.Other.Test", out)

    def test_known_entry_passing_is_reported_resolved_not_failed(self):
        self.write_trx(trx_text([(KNOWN, "Passed", ""), ("ok", "Passed", "")]))
        code, out = self.evaluate(0)
        self.assertEqual(code, 0)
        summary = self.dir / "summary.json"
        self.evaluate(0, ["--summary-json", str(summary)])
        report = json.loads(summary.read_text())
        self.assertEqual(report["resolved_known"], [KNOWN])
        self.assertEqual(report["untested_manifest_entries"], [KNOWN_DOTTED])

    def test_listed_determinism_failure_is_printed_and_does_not_fail(self):
        name = "Panopticon.Tests.SeededRunTests.SameSeedEqual"
        self.write_manifest([{"test": name}])
        self.write_trx(trx_text([(name, "Failed", "Expected 1 Actual 2")]))
        summary = self.dir / "summary.json"
        code, out = self.evaluate(1, ["--summary-json", str(summary)])
        self.assertEqual(code, 0, out)
        self.assertIn("verdict=suspected_deviation exit=0", out)
        self.assertIn(f"SUSPECTED DEVIATION (listed; determinism suite, operator review; TRX and log kept): {name} | Expected 1 Actual 2", out)
        report = json.loads(summary.read_text())
        self.assertEqual(report["suspected_deviations"], [{"test": name, "message": "Expected 1 Actual 2", "listed": True}])
        self.assertEqual(report["new_failures"], [])

    def test_unlisted_determinism_failure_fails(self):
        name = "Panopticon.Tests.UnitValidationGround.Baseline"
        self.write_trx(trx_text([(name, "Failed", "diff")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 1, out)
        self.assertIn(f"NEW FAILURE (not in manifest): {name}", out)
        self.assertIn(f"SUSPECTED DEVIATION (unlisted;", out)

    def test_every_listed_failure_is_printed_with_name(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "first"), (KNOWN_DOTTED, "Failed", "second")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 0, out)
        self.assertIn(f"KNOWN FAILURE (listed): {KNOWN} | first", out)
        self.assertIn(f"KNOWN FAILURE (listed): {KNOWN_DOTTED} | second", out)

    def test_every_skipped_test_is_printed_with_reason(self):
        self.write_trx(trx_text([
            ("Panopticon.Skip.WithReason", "NotExecuted", "needs installed corpus"),
            ("Panopticon.Skip.NoReason", "NotExecuted", ""),
            ("ok", "Passed", ""),
        ]))
        code, out = self.evaluate(0)
        self.assertEqual(code, 0, out)
        self.assertIn("SKIPPED: Panopticon.Skip.WithReason | reason: needs installed corpus", out)
        self.assertIn("SKIPPED: Panopticon.Skip.NoReason | reason: (no reason recorded)", out)

    def test_skip_count_is_in_summary_with_reasons(self):
        summary = self.dir / "summary.json"
        self.write_trx(trx_text([("s", "NotExecuted", "why")]))
        code, _ = self.evaluate(0, ["--summary-json", str(summary)])
        self.assertEqual(code, 2)  # a run with no executed results is incomplete
        self.write_trx(trx_text([("s", "NotExecuted", "why"), ("p", "Passed", "")]))
        summary.unlink()
        code, _ = self.evaluate(0, ["--summary-json", str(summary)])
        self.assertEqual(code, 0)
        report = json.loads(summary.read_text())
        self.assertEqual(report["skipped"], [{"test": "s", "reason": "why"}])

    def test_every_output_line_is_timestamped(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x"), ("s", "NotExecuted", "why"), ("p", "Passed", "")]))
        _, out = self.evaluate(1)
        stamp = re.compile(r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2} ")
        self.assertTrue(out.splitlines())
        for line in out.splitlines():
            self.assertRegex(line, stamp)

    def test_executed_counter_mismatch_fails_closed(self):
        self.write_trx(trx_text([("p", "Passed", ""), ("s", "NotExecuted", "why")], counters={"executed": 2}))
        self.assertFailsClosedFor(0)

    def assertFailsClosedFor(self, exit_code):
        code, out = self.evaluate(exit_code)
        self.assertEqual(code, 2, out)
        self.assertIn("FAIL CLOSED", out)

    def test_exit_status_other_than_0_or_1_fails_even_with_listed_failures(self):
        for status in (2, 3, 128, 134, 255):
            with self.subTest(status=status):
                self.write_trx(trx_text([(KNOWN, "Failed", "x")]))
                code, out = self.evaluate(status)
                self.assertEqual(code, 2, out)
                self.assertIn("only 0 (pass) and 1 (test failures) are explained", out)

    def test_exit_1_with_only_listed_failures_passes(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 0, out)
        self.assertIn("verdict=pass exit=0 dotnet_exit=1", out)


class EvidenceTests(GateTestCase):
    def assertFailsClosed(self, exit_code=0):
        code, out = self.evaluate(exit_code)
        self.assertEqual(code, 2, out)
        self.assertIn("FAIL CLOSED", out)

    def test_clean_pass(self):
        self.write_trx(trx_text([("a", "Passed", ""), ("b", "NotExecuted", "")],
                                counters={"notExecuted": 1}, summary_outcome="Completed"))
        code, out = self.evaluate(0)
        self.assertEqual(code, 0, out)
        self.assertIn("verdict=pass exit=0 dotnet_exit=0", out)

    def test_missing_trx(self):
        self.trx.unlink(missing_ok=True)
        self.assertFailsClosed(0)

    def test_empty_trx(self):
        self.write_trx("")
        self.assertFailsClosed(0)

    def test_truncated_xml(self):
        self.write_trx(trx_text([("a", "Passed", "")])[:-40])
        self.assertFailsClosed(0)

    def test_no_result_summary(self):
        self.write_trx(trx_text([("a", "Passed", "")], summary=False))
        self.assertFailsClosed(0)

    def test_no_rows(self):
        self.write_trx(trx_text([], summary_outcome="Completed"))
        self.assertFailsClosed(0)

    def test_total_counter_mismatch(self):
        self.write_trx(trx_text([("a", "Passed", "")], counters={"total": 5}))
        self.assertFailsClosed(0)

    def test_passed_counter_mismatch(self):
        self.write_trx(trx_text([("a", "Passed", "")], counters={"passed": 0}))
        self.assertFailsClosed(0)

    def test_incomplete_outcomes_fail_closed(self):
        for outcome in ("Error", "Timeout", "Aborted", "InProgress", "Pending", "Inconclusive", ""):
            with self.subTest(outcome=outcome):
                self.write_trx(trx_text([("a", "Passed", ""), ("b", outcome, "")]))
                self.assertFailsClosed(0)

    def test_nonzero_counters_for_incomplete_state(self):
        for attr in ("error", "aborted", "notRunnable", "passedButRunAborted"):
            with self.subTest(attr=attr):
                self.write_trx(trx_text([("a", "Passed", "")], counters={attr: 1}))
                self.assertFailsClosed(0)

    def test_aborted_result_summary(self):
        self.write_trx(trx_text([("a", "Passed", "")], summary_outcome="Aborted"))
        self.assertFailsClosed(0)

    def test_bad_run_info_outcome(self):
        self.write_trx(trx_text([("a", "Passed", "")], summary_outcome="Completed", run_info_outcome="Error"))
        self.assertFailsClosed(0)

    def test_result_without_test_name(self):
        text = trx_text([("a", "Passed", "")]).replace('testName="a"', "")
        self.write_trx(text)
        self.assertFailsClosed(0)

    def test_nonzero_exit_without_failures_is_unexplained(self):
        self.write_trx(trx_text([("a", "Passed", "")], summary_outcome="Completed"))
        self.assertFailsClosed(1)

    def test_zero_exit_with_failures_is_inconsistent(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x")]))
        self.assertFailsClosed(0)

    def test_nonzero_exit_explained_only_by_known_failures_passes(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x"), (KNOWN_DOTTED, "Failed", "y"), ("ok", "Passed", "")]))
        code, out = self.evaluate(1)
        self.assertEqual(code, 0, out)

    def test_signal_style_exit_fails_closed(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x")]))
        self.assertFailsClosed(134)

    def test_crash_marker_truncates_known_only_run(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x")]))
        self.log.write_text("2026 Test host process crashed\n", encoding="utf-8")
        self.assertFailsClosed(1)

    def test_crash_marker_on_zero_exit_fails_closed(self):
        self.write_trx(trx_text([("a", "Passed", "")]))
        self.log.write_text("2026 The active test run was aborted\n", encoding="utf-8")
        self.assertFailsClosed(0)

    def test_build_error_fails_closed_even_with_trx(self):
        self.write_trx(trx_text([("a", "Passed", "")]))
        self.log.write_text(
            "2026 /src/A.cs(3,5): error CS1002: ; expected\n", encoding="utf-8"
        )
        self.assertFailsClosed(0)

    def test_msbuild_failure_summary_fails_closed(self):
        self.write_trx(trx_text([(KNOWN, "Failed", "x")]))
        self.log.write_text("2026 Build FAILED.\n", encoding="utf-8")
        self.assertFailsClosed(1)

    def test_missing_log_fails_closed(self):
        self.write_trx(trx_text([("a", "Passed", "")]))
        self.log.unlink()
        self.assertFailsClosed(0)

    def test_failed_test_message_is_kept_in_summary(self):
        summary = self.dir / "summary.json"
        self.write_trx(trx_text([("Panopticon.New", "Failed", "Assert.Equal() Failure")]))
        code, _ = self.evaluate(1, ["--summary-json", str(summary)])
        self.assertEqual(code, 1)
        report = json.loads(summary.read_text())
        self.assertEqual(report["new_failures"], [{"test": "Panopticon.New", "message": "Assert.Equal() Failure"}])
        self.assertEqual(report["exit"], 1)
        self.assertEqual(report["dotnet_exit"], 1)


REAL_TRX_MIXED = f"""<?xml version="1.0" encoding="utf-8"?>
<TestRun id="5ea0" name="x@h 2026-12-26 09:16:06" xmlns="{gate.TRX_NS}">
  <RunInfos>
    <RunInfo computerName="h" outcome="Warning" timestamp="2026-12-26T09:16:06.4">
      <Text>[xUnit.net 00:00:00.09]     SkipTests.Skipped [SKIP]</Text>
    </RunInfo>
    <RunInfo computerName="h" outcome="Error" timestamp="2026-12-26T09:16:06.5">
      <Text>[xUnit.net 00:00:00.10]     FailTests.Fails [FAIL]</Text>
    </RunInfo>
  </RunInfos>
  <Results>
    <UnitTestResult executionId="a" testId="b" testName="FailTests.Fails" computerName="h" duration="00:00:00.0040648" outcome="Failed">
      <Output>
        <ErrorInfo>
          <Message>Assert.Equal() Failure: Values differ
Expected: 1
Actual:   2</Message>
        </ErrorInfo>
      </Output>
    </UnitTestResult>
    <UnitTestResult executionId="c" testId="d" testName="SkipTests.Skipped" computerName="h" duration="00:00:00.0010000" outcome="NotExecuted">
      <Output>
        <ErrorInfo>
          <Message>needs installed corpus</Message>
        </ErrorInfo>
      </Output>
    </UnitTestResult>
    <UnitTestResult executionId="e" testId="f" testName="PassTests.Passes" computerName="h" duration="00:00:00.0015544" outcome="Passed">
      <Output>
        <StdOut>x</StdOut>
      </Output>
    </UnitTestResult>
  </Results>
  <ResultSummary outcome="Failed">
    <Counters total="3" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0" inconclusive="0" passedButRunAborted="0" notRunnable="0" notExecuted="0" disconnected="0" warning="0" completed="0" inProgress="0" pending="0" />
  </ResultSummary>
</TestRun>
"""

# Shape of a TRX written after "Test Run Aborted." (testhost crash): RunInfo error, zero counters.
REAL_TRX_CRASHED = f"""<?xml version="1.0" encoding="utf-8"?>
<TestRun id="1" xmlns="{gate.TRX_NS}">
  <Times creation="2026-12-26T09:16:18" />
  <RunInfos>
    <RunInfo computerName="h" outcome="Error" timestamp="2026-12-26T09:16:18.6789237-05:00" />
  </RunInfos>
  <ResultSummary outcome="Failed">
    <Counters total="0" executed="0" passed="0" failed="0" error="0" timeout="0" aborted="0" inconclusive="0" passedButRunAborted="0" notRunnable="0" notExecuted="0" disconnected="0" warning="0" completed="0" inProgress="0" pending="0" />
  </ResultSummary>
</TestRun>
"""


class RealShapeTests(GateTestCase):
    """TRX shapes captured from dotnet test 10.0 (xunit 2.9.3, runner 3.1.5)."""

    def test_real_mixed_trx_parses_skip_reason_and_failure_message(self):
        self.write_trx(REAL_TRX_MIXED)
        code, out = self.evaluate(1)
        self.assertEqual(code, 1, out)  # FailTests.Fails is not listed in this manifest
        self.write_manifest([{"test": "FailTests.Fails"}])
        summary = self.dir / "summary.json"
        code, out = self.evaluate(1, ["--summary-json", str(summary)])
        self.assertEqual(code, 0, out)
        self.assertIn("KNOWN FAILURE (listed): FailTests.Fails | Assert.Equal() Failure: Values differ | Expected: 1 | Actual:   2", out)
        self.assertIn("SKIPPED: SkipTests.Skipped | reason: needs installed corpus", out)
        report = json.loads(summary.read_text())
        self.assertEqual(report["skipped"], [{"test": "SkipTests.Skipped", "reason": "needs installed corpus"}])
        self.assertEqual(report["passed"], 1)

    def test_real_crashed_trx_fails_closed_even_with_listed_failures(self):
        self.write_manifest([{"test": "CrashTests.Crash"}])
        self.write_trx(REAL_TRX_CRASHED)
        self.log.write_text("2026 The active test run was aborted. Reason: Test host process crashed\n", encoding="utf-8")
        code, out = self.evaluate(1)
        self.assertEqual(code, 2, out)
        self.assertIn("FAIL CLOSED", out)

    def test_crash_text_in_runinfo_fails_closed_even_with_completed_outcome(self):
        self.write_manifest([{"test": "FailTests.Fails"}])
        text = REAL_TRX_MIXED.replace(
            "<Results>",
            '<RunInfos><RunInfo outcome="Completed"><Text>Test host process crashed : Process terminated.</Text>'
            "</RunInfo></RunInfos><Results>",
            1,
        )
        self.write_trx(text)
        code, out = self.evaluate(1)
        self.assertEqual(code, 2, out)
        self.assertIn("TRX RunInfo reports a crash", out)

    def test_unknown_runinfo_error_text_is_rejected(self):
        text = REAL_TRX_MIXED.replace("[xUnit.net 00:00:00.10]     FailTests.Fails [FAIL]", "something else broke")
        self.write_trx(text)
        code, out = self.evaluate(1)
        self.assertEqual(code, 2, out)
        self.assertIn("RunInfo outcome 'Error': something else broke", out)

    def test_real_crashed_trx_without_log_marker_still_fails_closed(self):
        self.write_trx(REAL_TRX_CRASHED)
        code, out = self.evaluate(1)
        self.assertEqual(code, 2, out)
        self.assertIn("RunInfo outcome 'Error'", out)


class RunTests(GateTestCase):
    """Runs a fake dotnet command that writes the TRX the gate asks for."""

    FAKE = (
        "import os, sys\n"
        "target = next(a.split('LogFileName=', 1)[1] for a in sys.argv if 'LogFileName=' in a)\n"
        "if 'FAKE_TRX' in os.environ:\n"
        "    open(target, 'w', encoding='utf-8').write(os.environ['FAKE_TRX'])\n"
        "if 'FAKE_ARGV_OUT' in os.environ:\n"
        "    open(os.environ['FAKE_ARGV_OUT'], 'w', encoding='utf-8').write(repr(sys.argv))\n"
        "print('fake dotnet ran')\n"
        "sys.exit(int(os.environ.get('FAKE_EXIT', '0')))\n"
    )

    def setUp(self):
        super().setUp()
        # run mode must create its own TRX and log; the fixtures from GateTestCase would be refused.
        self.trx.unlink(missing_ok=True)
        self.log.unlink(missing_ok=True)

    def run_gate(self, command, extra=(), env=None):
        argv = ["run", "--project", "proj", "--manifest", str(self.manifest), "--trx", str(self.trx),
                "--log", str(self.log), "--summary-json", str(self.dir / "sum.json"), *extra,
                "--", *command]
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
            with patch.dict(os.environ, env or {}, clear=False):
                code = gate.main(argv)
        return code, out.getvalue()

    def fake(self, *, trx=None, exit_code=0):
        script = self.dir / "fake_dotnet.py"
        script.write_text(self.FAKE, encoding="utf-8")
        env = {"FAKE_EXIT": str(exit_code)}
        if trx is not None:
            env["FAKE_TRX"] = trx
        return [sys.executable, str(script)], env

    def test_pass_run_records_exit_and_timestamped_log(self):
        cmd, env = self.fake(trx=trx_text([("a", "Passed", "")]), exit_code=0)
        self.trx.unlink(missing_ok=True)
        code, out = self.run_gate(cmd, env=env)
        self.assertEqual(code, 0, out)
        report = json.loads((self.dir / "sum.json").read_text())
        self.assertEqual(report["dotnet_exit"], 0)
        self.assertEqual(report["status"], "pass")
        stamp = re.compile(r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2} ")
        lines = self.log.read_text(encoding="utf-8").splitlines()
        self.assertTrue(any("fake dotnet ran" in line for line in lines))
        self.assertTrue(all(stamp.match(line) for line in lines), lines)

    def test_real_dotnet_exit_preserved_in_summary(self):
        cmd, env = self.fake(exit_code=3)
        code, _ = self.run_gate(cmd, env=env)
        self.assertEqual(code, 2)
        report = json.loads((self.dir / "sum.json").read_text())
        self.assertEqual(report["dotnet_exit"], 3)
        self.assertEqual(report["exit"], 2)

    def test_known_only_failure_run_exit_1_code_is_0(self):
        cmd, env = self.fake(trx=trx_text([(KNOWN, "Failed", "x")]), exit_code=1)
        code, out = self.run_gate(cmd, env=env)
        self.assertEqual(code, 0, out)

    def test_new_failure_run_is_exit_1(self):
        cmd, env = self.fake(trx=trx_text([("Panopticon.New", "Failed", "x")]), exit_code=1)
        code, out = self.run_gate(cmd, env=env)
        self.assertEqual(code, 1, out)

    def test_run_without_trx_fails_closed(self):
        cmd, env = self.fake(trx=None, exit_code=0)
        code, _ = self.run_gate(cmd, env=env)
        self.assertEqual(code, 2)

    def test_existing_trx_is_never_reused(self):
        self.trx.write_text("previous run", encoding="utf-8")
        cmd, env = self.fake(trx=trx_text([("a", "Passed", "")]))
        code, _ = self.run_gate(cmd, env=env)
        self.assertEqual(code, 2)
        self.assertEqual(self.trx.read_text(encoding="utf-8"), "previous run")

    def test_command_with_own_trx_logger_is_refused(self):
        cmd, env = self.fake(trx=trx_text([("a", "Passed", "")]))
        code, _ = self.run_gate(cmd + ["--logger", "trx;LogFileName=other.trx"], env=env)
        self.assertEqual(code, 2)

    def test_trx_suffix_required(self):
        cmd, env = self.fake(trx=trx_text([("a", "Passed", "")]))
        argv = ["run", "--project", "p", "--manifest", str(self.manifest), "--trx", str(self.dir / "x.xml"),
                "--log", str(self.dir / "x.log"), "--", *cmd]
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(gate.main(argv), 2)

    def test_missing_command_is_refused(self):
        argv = ["run", "--project", "p", "--manifest", str(self.manifest), "--trx", str(self.dir / "x.trx"),
                "--log", str(self.dir / "x.log")]
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(gate.main(argv), 2)

    def test_timeout_kills_dotnet_and_fails_closed(self):
        script = self.dir / "sleep.py"
        script.write_text("import time\ntime.sleep(60)\n", encoding="utf-8")
        start = time.monotonic()
        code, out = self.run_gate([sys.executable, str(script)], extra=("--timeout", "1"))
        self.assertEqual(code, 2, out)
        self.assertIn("killed", out)
        self.assertLess(time.monotonic() - start, 30)

    def test_relative_trx_path_is_passed_to_logger_as_absolute(self):
        # dotnet resolves a relative LogFileName against its results directory, so the gate passes absolute.
        cmd, env = self.fake(trx=trx_text([("a", "Passed", "")]))
        argv_out = self.dir / "argv.txt"
        env["FAKE_ARGV_OUT"] = str(argv_out)
        old_cwd = os.getcwd()
        os.chdir(self.dir)
        try:
            argv = ["run", "--project", "proj", "--manifest", str(self.manifest),
                    "--trx", "out/rel.trx", "--log", "out/rel.log", "--", *cmd]
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                with patch.dict(os.environ, env):
                    code = gate.main(argv)
        finally:
            os.chdir(old_cwd)
        self.assertEqual(code, 0)
        logger = next(a for a in eval(argv_out.read_text()) if "LogFileName=" in a)
        target = logger.split("LogFileName=", 1)[1]
        self.assertTrue(os.path.isabs(target), target)
        self.assertEqual(Path(target).resolve(), (self.dir / "out" / "rel.trx").resolve())

    def test_summary_is_not_overwritten(self):
        (self.dir / "sum.json").write_text("{}", encoding="utf-8")
        cmd, env = self.fake(trx=trx_text([("a", "Passed", "")]))
        code, _ = self.run_gate(cmd, env=env)
        self.assertEqual(code, 2)
        self.assertEqual((self.dir / "sum.json").read_text(encoding="utf-8"), "{}")


if __name__ == "__main__":
    unittest.main()
