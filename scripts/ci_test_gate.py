#!/usr/bin/env python3
"""CI test gate for `dotnet test` runs. Applies test/known-failures.json to a TRX log.

A Failed UnitTestResult is listed only when its `testName` equals a manifest `test`
value exactly (no trimming, case folding, or normalization), as in the panopticon MCP runner.

Subcommands:
  run       Run the dotnet command with a TRX logger at --trx, then evaluate.
            ci_test_gate.py run --project P --trx T.trx --log L.log [--manifest M] [--summary-json S]
                                [--timeout SECONDS] -- dotnet test <project-or-sln> [args]
  evaluate  Evaluate existing --trx and --log artifacts with the recorded --exit-code.
            ci_test_gate.py evaluate --project P --trx T.trx --log L.log --exit-code N [--manifest M]

Verdicts and exit codes:
  0  pass: no unlisted failure. Listed failures and skipped tests are printed; a listed
     determinism-suite failure is printed as a suspected deviation and does not fail.
  1  test gate failed: at least one failure not listed in the manifest (including an
     unlisted determinism-suite failure).
  2  fail closed: usage, manifest, evidence, crash, build error, timeout, or an unexplained
     exit. dotnet test exit must be 0 (no failures) or 1 (failures present); any other
     status fails even when every failure is listed.

--trx and --log must not exist beforehand; each invocation writes its own artifacts, and
they are kept after the run. The summary JSON records the real dotnet exit code (null when
the process was killed or timed out).
"""

from __future__ import annotations

import argparse
import json
import os
import re
import signal
import subprocess
import sys
import threading
import xml.etree.ElementTree as ET
from datetime import datetime
from typing import Any, TextIO

TRX_NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
DEFAULT_MANIFEST = "test/known-failures.json"
DEFAULT_TIMEOUT_SECONDS = 3600
OUTPUT_JOIN_SECONDS = 60
TAIL_LINES = 80
MESSAGE_CAP = 500
PRINT_MESSAGE_CAP = 300

EXIT_PASS = 0
EXIT_TEST_FAILURE = 1
EXIT_FAIL_CLOSED = 2
# dotnet test status for "tests ran and some failed". Build errors and crashes also return 1,
# so the gate relies on the log scan and TRX content to tell them apart.
DOTNET_TEST_FAILED_STATUS = 1
DOTNET_TEST_PASSED_STATUS = 0

DETERMINISM_MARKERS = ("SeededRunTests", "UnitValidationGround", "BaselineGoldenFrames_")

# Lowercase substrings. Any hit means the testhost or run died and the TRX is truncated.
CRASH_MARKERS = (
    "test host process crashed",
    "testhost process exited",
    "the active test run was aborted",
    "test run aborted",
    "process terminated unexpectedly",
    "unhandled exception.",
    "fatal error.",
    "stack overflow",
    "segmentation fault",
    "aborted (core dumped)",
)

# MSBuild/compiler diagnostics ("file(1,2): error CS1002: ...", "error MSB4019:", "error NU1101:")
# and the summary line of a failed build.
BUILD_ERROR_RE = re.compile(r":\s*error\s+[A-Z]{1,6}\d{3,6}\s*:|\bBuild FAILED\b")

RESULT_OUTCOMES = frozenset({"Passed", "Failed", "NotExecuted"})
RUN_INFO_OUTCOMES = frozenset({"Completed", "Passed", "Information"})
# xUnit writes one RunInfo per failed test (outcome Error) and per skipped test (Warning), e.g.
# "[xUnit.net 00:00:00.11]     FailTests.Fails [FAIL]". These repeat rows already in Results.
XUNIT_PER_TEST_RUNINFO_RE = re.compile(r"^\[xUnit\.net [^\]]*\]\s+.+\s\[(?:FAIL|SKIP)\]$")
SUMMARY_OUTCOMES = frozenset({"Completed", "Failed"})
ZERO_REQUIRED_COUNTERS = (
    "error",
    "timeout",
    "aborted",
    "inProgress",
    "pending",
    "passedButRunAborted",
    "notRunnable",
    "disconnected",
    "inconclusive",
    "warning",
)


class GateError(Exception):
    """Fail-closed condition: the run's evidence or host state cannot be trusted."""


def stamp() -> str:
    return datetime.now().astimezone().isoformat(timespec="milliseconds")


def say(message: str) -> None:
    print(f"{stamp()} [ci-test-gate] {message}", flush=True)


def one_line(text: str, cap: int = PRINT_MESSAGE_CAP) -> str:
    flat = " | ".join(part.strip() for part in text.splitlines() if part.strip())
    return flat[:cap]


def qname(tag: str) -> str:
    return f"{{{TRX_NS}}}{tag}"


def load_manifest(path: str) -> list[str]:
    try:
        with open(path, encoding="utf-8") as fh:
            text = fh.read()
    except OSError as exc:
        raise GateError(f"manifest unreadable: {path}: {exc}") from None
    try:
        data = json.loads(text)
    except json.JSONDecodeError as exc:
        raise GateError(f"manifest is not valid JSON: {path}: {exc}") from None
    if not isinstance(data, list):
        raise GateError(f"manifest must be a JSON array: {path}")
    names: list[str] = []
    for index, entry in enumerate(data):
        if not isinstance(entry, dict) or not isinstance(entry.get("test"), str) or not entry["test"]:
            raise GateError(f"manifest entry {index} lacks a non-empty string 'test': {path}")
        names.append(entry["test"])
    return names


def scan_log(text: str) -> None:
    for line in text.splitlines():
        low = line.lower()
        for marker in CRASH_MARKERS:
            if marker in low:
                raise GateError(f"crash marker in log ({marker!r}): {line.strip()[:300]}")
        if BUILD_ERROR_RE.search(line):
            raise GateError(f"build error in log: {line.strip()[:300]}")


def verify_counters(counters: ET.Element, rows: list[dict[str, str]]) -> None:
    def number(attr: str, default: str | None = None) -> int:
        raw = counters.get(attr, default)
        if raw is None:
            raise GateError(f"Counters lacks '{attr}'")
        try:
            return int(raw)
        except ValueError:
            raise GateError(f"Counters.{attr}={raw!r} is not an integer") from None

    total = number("total")
    if total != len(rows):
        raise GateError(f"Counters.total={total} but TRX holds {len(rows)} results (truncated or inconsistent)")
    for attr, outcome in (("passed", "Passed"), ("failed", "Failed")):
        counted = sum(1 for row in rows if row["outcome"] == outcome)
        if number(attr) != counted:
            raise GateError(f"Counters.{attr}={number(attr)} but TRX holds {counted} {outcome} results")
    # Observed dotnet TRX: `executed` excludes skipped tests (NotExecuted rows).
    executed_rows = sum(1 for row in rows if row["outcome"] != "NotExecuted")
    if number("executed") != executed_rows:
        raise GateError(f"Counters.executed={number('executed')} but TRX holds {executed_rows} executed results")
    for attr in ZERO_REQUIRED_COUNTERS:
        value = number(attr, "0")
        if value:
            raise GateError(f"Counters.{attr}={value}; run is incomplete")


def read_trx(path: str) -> list[dict[str, str]]:
    if not os.path.isfile(path):
        raise GateError(f"TRX missing: {path}")
    if os.path.getsize(path) == 0:
        raise GateError(f"TRX is empty: {path}")
    try:
        root = ET.parse(path).getroot()
    except ET.ParseError as exc:
        raise GateError(f"TRX is not well-formed XML (truncated?): {exc}") from None
    if root.tag != qname("TestRun"):
        raise GateError("TRX root element is not TestRun")
    for info in root.iter(qname("RunInfo")):
        text = " ".join((node.text or "").strip() for node in info.iter(qname("Text")) if node.text)
        low = text.lower()
        for marker in CRASH_MARKERS:
            if marker in low:
                raise GateError(f"TRX RunInfo reports a crash ({marker!r}): {one_line(text, 300)}")
        if info.get("outcome") in RUN_INFO_OUTCOMES or XUNIT_PER_TEST_RUNINFO_RE.match(text):
            continue
        raise GateError(f"TRX RunInfo outcome {info.get('outcome')!r}: {one_line(text, 300) or '(no text)'}")
    summary = root.find(qname("ResultSummary"))
    if summary is None:
        raise GateError("TRX has no ResultSummary (run did not finish)")
    if summary.get("outcome") not in SUMMARY_OUTCOMES:
        raise GateError(f"ResultSummary outcome is {summary.get('outcome')!r}")
    counters = summary.find(qname("Counters"))
    if counters is None:
        raise GateError("ResultSummary has no Counters")

    rows: list[dict[str, str]] = []
    for node in root.iter(qname("UnitTestResult")):
        name = node.get("testName")
        if not name:
            raise GateError("UnitTestResult without testName")
        outcome = node.get("outcome") or ""
        if outcome not in RESULT_OUTCOMES:
            raise GateError(f"test {name!r} has outcome {outcome!r}; run is incomplete")
        message_el = node.find(f".//{qname('Message')}")
        message = ((message_el.text or "").strip() if message_el is not None else "")[:MESSAGE_CAP]
        rows.append({"test": name, "outcome": outcome, "message": message})
    if not rows:
        raise GateError("TRX contains no UnitTestResult rows")
    if all(row["outcome"] == "NotExecuted" for row in rows):
        raise GateError("every TRX result is NotExecuted; no test ran")
    verify_counters(counters, rows)
    return rows


def judge(report: dict[str, Any], manifest: list[str], rows: list[dict[str, str]], dotnet_exit: int) -> int:
    known = set(manifest)
    failures = [row for row in rows if row["outcome"] == "Failed"]
    skipped = [row for row in rows if row["outcome"] == "NotExecuted"]

    if dotnet_exit == DOTNET_TEST_PASSED_STATUS and failures:
        raise GateError(f"dotnet test exited 0 but TRX records {len(failures)} failed results")
    if dotnet_exit == DOTNET_TEST_FAILED_STATUS and not failures:
        raise GateError("dotnet test exited 1 with no failed results in TRX; cause unexplained")
    if dotnet_exit not in (DOTNET_TEST_PASSED_STATUS, DOTNET_TEST_FAILED_STATUS):
        raise GateError(
            f"dotnet test exited {dotnet_exit}; only 0 (pass) and 1 (test failures) are explained, "
            "so the run fails even if every failure is listed"
        )

    listed = [row for row in failures if row["test"] in known]
    new = [row for row in failures if row["test"] not in known]
    deviations = [row for row in failures if any(m in row["test"] for m in DETERMINISM_MARKERS)]
    listed_deviations = [row for row in deviations if row["test"] in known]

    report.update(
        {
            "results_total": len(rows),
            "passed": sum(1 for row in rows if row["outcome"] == "Passed"),
            "failed": len(failures),
            "skipped": [{"test": row["test"], "reason": row["message"] or "(no reason recorded)"} for row in skipped],
            "known_failures": [{"test": row["test"], "message": row["message"]} for row in listed],
            "new_failures": [{"test": row["test"], "message": row["message"]} for row in new],
            "suspected_deviations": [
                {"test": row["test"], "message": row["message"], "listed": row["test"] in known}
                for row in deviations
            ],
            "resolved_known": sorted({row["test"] for row in rows if row["outcome"] == "Passed" and row["test"] in known}),
            "untested_manifest_entries": sorted(known - {row["test"] for row in rows}),
        }
    )
    if new:
        report["status"], code = "new_failures", EXIT_TEST_FAILURE
    elif listed_deviations:
        report["status"], code = "suspected_deviation", EXIT_PASS
    else:
        report["status"], code = "pass", EXIT_PASS
    report["reasons"].append(
        f"{len(rows)} results: {report['passed']} passed, {len(failures)} failed "
        f"({len(listed)} listed, {len(new)} unlisted), {len(skipped)} skipped"
    )
    return code


def gate(report: dict[str, Any], manifest: list[str], trx: str, log_path: str, dotnet_exit: int) -> int:
    if not os.path.isfile(log_path):
        raise GateError(f"log missing: {log_path}")
    with open(log_path, encoding="utf-8", errors="replace") as fh:
        scan_log(fh.read())
    rows = read_trx(trx)
    return judge(report, manifest, rows, dotnet_exit)


def run_dotnet(command: list[str], trx: str, log_path: str, timeout: float, report: dict[str, Any]) -> int:
    # dotnet's TRX logger resolves a relative LogFileName against its results directory, not the cwd.
    trx = os.path.abspath(trx)
    with open(log_path, "x", encoding="utf-8") as log_fh:
        proc = subprocess.Popen(
            command + ["--logger", f"trx;LogFileName={trx}"],
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            start_new_session=True,
        )

        def pump() -> None:
            for raw in iter(proc.stdout.readline, b""):
                text = raw.decode("utf-8", errors="replace").rstrip("\r\n")
                stamped = f"{stamp()} {text}"
                log_fh.write(stamped + "\n")
                log_fh.flush()
                print(stamped, flush=True)

        reader = threading.Thread(target=pump, daemon=True)
        reader.start()
        timed_out = False
        try:
            rc = proc.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            timed_out = True
            try:
                os.killpg(proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            rc = proc.wait()
        reader.join(timeout=OUTPUT_JOIN_SECONDS)
        if reader.is_alive():
            raise GateError("dotnet output pipe still open after exit; log may be incomplete")

    if timed_out:
        raise GateError(f"dotnet test exceeded {timeout:g}s and was killed")
    if rc < 0:
        raise GateError(f"dotnet test killed by signal {-rc}")
    report["dotnet_exit"] = rc
    return rc


def run_gate(args: argparse.Namespace, command: list[str], report: dict[str, Any]) -> int:
    if not command:
        raise GateError("run needs the dotnet command after '--'")
    for token in command:
        low = token.lower()
        if low == "trx" or low.startswith("trx;") or "logfilename=" in low:
            raise GateError("command must not configure its own TRX logger; the gate owns --trx")
    manifest = load_manifest(args.manifest)
    if os.path.lexists(args.trx) or os.path.lexists(args.log):
        raise GateError(f"refusing to reuse existing --trx or --log path: {args.trx} / {args.log}")
    os.makedirs(os.path.dirname(args.trx) or ".", exist_ok=True)
    os.makedirs(os.path.dirname(args.log) or ".", exist_ok=True)
    say(f"[{args.project}] running: {' '.join(command)}")
    rc = run_dotnet(command, args.trx, args.log, args.timeout, report)
    say(f"[{args.project}] dotnet test exited {rc}")
    return gate(report, manifest, args.trx, args.log, rc)


def evaluate_only(args: argparse.Namespace, report: dict[str, Any]) -> int:
    manifest = load_manifest(args.manifest)
    report["dotnet_exit"] = args.exit_code
    return gate(report, manifest, args.trx, args.log, args.exit_code)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="cmd", required=True)
    for name in ("run", "evaluate"):
        p = sub.add_parser(name)
        p.add_argument("--project", required=True, help="label for logs and the summary")
        p.add_argument("--manifest", default=DEFAULT_MANIFEST)
        p.add_argument("--trx", required=True, help="unique .trx path for this invocation")
        p.add_argument("--log", required=True, help="unique log path for captured output")
        p.add_argument("--summary-json", help="unique path for the machine-readable summary")
        if name == "run":
            p.add_argument("--timeout", type=float, default=DEFAULT_TIMEOUT_SECONDS, help="seconds")
        else:
            p.add_argument("--exit-code", type=int, required=True, help="recorded dotnet test exit code")
    return parser


def validate_paths(args: argparse.Namespace) -> None:
    if not args.trx.lower().endswith(".trx"):
        raise GateError(f"--trx must end with .trx: {args.trx}")
    if args.summary_json and os.path.lexists(args.summary_json):
        raise GateError(f"refusing to overwrite --summary-json: {args.summary_json}")


def print_findings(report: dict[str, Any], project: str) -> None:
    for item in report.get("new_failures", []):
        say(f"[{project}] NEW FAILURE (not in manifest): {item['test']} | {one_line(item['message'])}")
    for item in report.get("known_failures", []):
        say(f"[{project}] KNOWN FAILURE (listed): {item['test']} | {one_line(item['message'])}")
    for item in report.get("suspected_deviations", []):
        tag = "listed" if item["listed"] else "unlisted"
        say(
            f"[{project}] SUSPECTED DEVIATION ({tag}; determinism suite, operator review; "
            f"TRX and log kept): {item['test']} | {one_line(item['message'])}"
        )
    for item in report.get("skipped", []):
        say(f"[{project}] SKIPPED: {item['test']} | reason: {one_line(item['reason'])}")
    for name in report.get("untested_manifest_entries", []):
        say(f"[{project}] UNTESTED (listed but not in this run): {name}")
    for name in report.get("resolved_known", []):
        say(f"[{project}] RESOLVED (listed and passed; consider removing from manifest): {name}")


def write_summary(path: str, report: dict[str, Any]) -> None:
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "x", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2, sort_keys=True)
        fh.write("\n")


def print_tail(log_path: str, out: TextIO) -> None:
    if not os.path.isfile(log_path):
        return
    with open(log_path, encoding="utf-8", errors="replace") as fh:
        lines = fh.readlines()
    print(f"--- last {min(TAIL_LINES, len(lines))} lines of {log_path} ---", file=out)
    for line in lines[-TAIL_LINES:]:
        print(line.rstrip("\n"), file=out)


def main(argv: list[str] | None = None) -> int:
    raw = list(sys.argv[1:] if argv is None else argv)
    command: list[str] = []
    if "--" in raw:
        cut = raw.index("--")
        command, raw = raw[cut + 1 :], raw[:cut]
    args = build_parser().parse_args(raw)
    report: dict[str, Any] = {
        "project": args.project,
        "subcommand": args.cmd,
        "trx": os.path.abspath(args.trx),
        "log": os.path.abspath(args.log),
        "manifest": args.manifest,
        "dotnet_exit": None,
        "status": "fail_closed",
        "exit": EXIT_FAIL_CLOSED,
        "reasons": [],
    }
    try:
        validate_paths(args)
        code = run_gate(args, command, report) if args.cmd == "run" else evaluate_only(args, report)
    except GateError as exc:
        report["status"] = "fail_closed"
        report["reasons"].append(str(exc))
        code = EXIT_FAIL_CLOSED
    report["exit"] = code
    prefix = "FAIL CLOSED: " if code == EXIT_FAIL_CLOSED else ""
    for reason in report["reasons"]:
        say(f"[{args.project}] {prefix}{reason}")
    print_findings(report, args.project)
    say(f"[{args.project}] verdict={report['status']} exit={code} dotnet_exit={report['dotnet_exit']}")
    if code != EXIT_PASS:
        print_tail(args.log, sys.stderr)
    if args.summary_json:
        try:
            write_summary(args.summary_json, report)
        except OSError as exc:
            say(f"[{args.project}] could not write summary: {exc}")
            return EXIT_FAIL_CLOSED
    return code


if __name__ == "__main__":
    sys.exit(main())
