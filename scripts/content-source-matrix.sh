#!/usr/bin/env bash
# Runs the installed (operator) cells of the content source matrix.
#
# Inputs come only from the environment:
#   CNC_GENERALS_PATH, CNC_GENERALS_ZH_PATH, EMPIRE_EARTH_II_PATH   install roots; unset means not installed
#   PANOPTICON_PROOF_DIR   capture and log directory; default is a new directory under ${TMPDIR:-/tmp}
#   TMPDIR                 scratch root (the test host uses it through Path.GetTempPath)
#
# Usage: content-source-matrix.sh [--masked] [--trace]
#   (none)    runs the operator cells; skipped cells are reported as unverified
#   --masked  runs the portable cell a under bwrap with both Generals roots hidden by tmpfs,
#             discovery variables unset, and strace inside the sandbox; fails on any syscall naming a Generals root
#   --trace   runs each operator cell alone under strace with only its declared variables set; lists the install roots opened
#
# Exit status: non-zero on a failed test, a Generals root named in a masked trace, or an undeclared root opened in --trace.

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/test/Panopticon.Simulation.Tests/Panopticon.Simulation.Tests.csproj"
FILTER_OPERATOR="FullyQualifiedName~ContentSourceMatrixInstalled"
FILTER_PORTABLE_A="FullyQualifiedName~Cell_a_e"
MASKED_CAPTURE="independent-map-portable-gltf-unit-v1.png"
MASKED_CAPTURE_RENAMED="a6g6-a-independent-unit-independent-map-masked-v1.png"

GENERALS_VAR="CNC_GENERALS_PATH"
ZERO_HOUR_VAR="CNC_GENERALS_ZH_PATH"
EE2_VAR="EMPIRE_EARTH_II_PATH"
ALL_VARS=("$GENERALS_VAR" "$ZERO_HOUR_VAR" "$EE2_VAR")

log() {
    printf '%s %s\n' "$(date '+%Y-%m-%dT%H:%M:%S%:z')" "$*"
}

die() {
    log "ERROR $*"
    exit 2
}

MODE_MASKED=0
MODE_TRACE=0
for arg in "$@"; do
    case "$arg" in
        --masked) MODE_MASKED=1 ;;
        --trace) MODE_TRACE=1 ;;
        -h|--help)
            log "usage: content-source-matrix.sh [--masked] [--trace]"
            exit 0
            ;;
        *) die "unknown argument: $arg" ;;
    esac
done

# The proof directory must not already hold files: captures and logs are never overwritten.
if [[ -n "${PANOPTICON_PROOF_DIR:-}" ]]; then
    PROOF_DIR="$PANOPTICON_PROOF_DIR"
else
    PROOF_DIR="${TMPDIR:-/tmp}/panopticon-content-matrix-$(date '+%Y%m%dT%H%M%S')-$$"
fi
if [[ -e "$PROOF_DIR" ]]; then
    if [[ ! -d "$PROOF_DIR" ]] || [[ -n "$(ls -A "$PROOF_DIR")" ]]; then
        die "PANOPTICON_PROOF_DIR '$PROOF_DIR' already holds files; choose a new directory"
    fi
else
    mkdir -p "$PROOF_DIR"
fi
export PANOPTICON_PROOF_DIR="$PROOF_DIR"
SCRATCH="${TMPDIR:-/tmp}"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

# Install roots set in the environment; an unset variable is an absent install.
declare -A ROOTS=()
for var in "${ALL_VARS[@]}"; do
    if [[ -n "${!var:-}" ]]; then
        ROOTS[$var]="${!var}"
    fi
done

log "content-source-matrix: repo=$ROOT proof=$PROOF_DIR"
for var in "${ALL_VARS[@]}"; do
    if [[ -n "${ROOTS[$var]:-}" ]]; then
        log "install $var=${ROOTS[$var]}"
    else
        log "install $var=unset"
    fi
done

log "building the test project"
dotnet build "$PROJECT" -nologo -v q > "$PROOF_DIR/build.log" 2>&1 || {
    log "ERROR build failed; see $PROOF_DIR/build.log"
    exit 1
}
log "build succeeded"

# Summarises a TRX file: one line per test, skipped tests carry their reason. Prints the totals on the last line.
summarise_trx() {
    local trx="$1" label="$2"
    python3 -I - "$trx" "$label" <<'PY'
import sys, xml.etree.ElementTree as ET
path, label = sys.argv[1], sys.argv[2]
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
root = ET.parse(path).getroot()
counts = {"passed": 0, "failed": 0, "unverified": 0}
for r in root.iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult"):
    name = r.get("testName")
    outcome = r.get("outcome")
    if outcome == "Passed":
        counts["passed"] += 1
        print(f"PASS {name}")
    elif outcome == "Failed":
        counts["failed"] += 1
        msg = r.find(".//t:ErrorInfo/t:Message", ns)
        print(f"FAIL {name}: {(msg.text or '').strip() if msg is not None else ''}")
    else:
        counts["unverified"] += 1
        reason = ""
        for node in r.iter():
            if node.tag.endswith("Message") and node.text:
                reason = node.text.strip()
                break
        print(f"UNVERIFIED {name}: {reason or 'skipped; no reason recorded in the TRX'}")
print(f"TOTAL {label}: passed={counts['passed']} failed={counts['failed']} unverified={counts['unverified']}")
PY
}

run_operator_cells() {
    local trx="$PROOF_DIR/operator.trx"
    local status=0
    dotnet test "$PROJECT" --no-build --filter "$FILTER_OPERATOR" \
        --logger "trx;LogFileName=$trx" \
        > "$PROOF_DIR/operator-test.log" 2>&1 || status=$?
    if [[ ! -f "$trx" ]]; then
        log "ERROR no TRX written; dotnet test exit $status; see $PROOF_DIR/operator-test.log"
        return 1
    fi
    summarise_trx "$trx" "operator" | while IFS= read -r line; do log "$line"; done
    # Pipeline above hides the counts; read them back from the TRX for the exit decision.
    local failed
    failed=$(python3 -I -c "import sys,xml.etree.ElementTree as E;r=E.parse(sys.argv[1]).getroot();print(sum(1 for x in r.iter('{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult') if x.get('outcome')=='Failed'))" "$trx")
    if [[ "$failed" != "0" ]]; then
        log "operator cells: $failed failed (exit $status)"
        return 1
    fi
    log "operator cells: no failures (dotnet test exit $status)"
    return 0
}

# Prints the directories that the traced syscalls opened most often.
top_directories() {
    python3 -I - "$1" <<'PY'
import re, sys, collections, os
counts = collections.Counter()
for line in open(sys.argv[1], errors="replace"):
    m = re.search(r'"([^"]*)"', line)
    if m and re.search(r'\b(openat|open|newfstatat|stat|statx|access|readlink)\(', line):
        counts[os.path.dirname(m.group(1)) or m.group(1)] += 1
for path, n in counts.most_common(12):
    print(f"{n:8d} {path}")
PY
}

roots_named() {
    # Counts trace lines that name the given root (fixed string).
    local trace="$1" root="$2"
    grep -F -c -- "$root" "$trace" || true
}

run_masked() {
    if ! command -v bwrap >/dev/null 2>&1 || ! command -v strace >/dev/null 2>&1; then
        log "UNVERIFIED masked run: needs bwrap and strace on PATH (bwrap: $(command -v bwrap || echo missing), strace: $(command -v strace || echo missing))"
        return 0
    fi

    local trace="$PROOF_DIR/masked-strace.txt"
    local home_rw="$SCRATCH/dotnet-cli-home-masked-$$"
    mkdir -p "$home_rw"

    # Both Generals roots are replaced by empty tmpfs mounts; a set variable names a root that is hidden.
    local -a masks=()
    local masked_roots=()
    for var in "$GENERALS_VAR" "$ZERO_HOUR_VAR"; do
        if [[ -n "${ROOTS[$var]:-}" ]]; then
            masks+=(--tmpfs "${ROOTS[$var]}")
            masked_roots+=("${ROOTS[$var]}")
        fi
    done
    log "masked: tmpfs over ${#masked_roots[@]} Generals root(s); discovery variables unset"

    local status=0
    env -u "$GENERALS_VAR" -u "$ZERO_HOUR_VAR" -u "$EE2_VAR" \
        bwrap --unshare-all --die-with-parent \
            --ro-bind / / \
            --dev-bind /dev /dev \
            --proc /proc \
            --bind "$ROOT" "$ROOT" \
            --bind "$SCRATCH" "$SCRATCH" \
            --bind "$PROOF_DIR" "$PROOF_DIR" \
            "${masks[@]}" \
            --setenv PANOPTICON_PROOF_DIR "$PROOF_DIR" \
            --setenv TMPDIR "$SCRATCH" \
            --setenv DOTNET_CLI_HOME "$home_rw" \
            --setenv DOTNET_CLI_TELEMETRY_OPTOUT 1 \
            --setenv DOTNET_NOLOGO 1 \
            --setenv DOTNET_SKIP_FIRST_TIME_EXPERIENCE 1 \
            -- \
            strace -f -e trace=%file -o "$trace" \
            dotnet test "$PROJECT" --no-build --filter "$FILTER_PORTABLE_A" \
                --logger "trx;LogFileName=$PROOF_DIR/masked.trx" \
                > "$PROOF_DIR/masked-test.log" 2>&1 || status=$?

    if [[ ! -f "$trace" ]]; then
        log "ERROR masked run wrote no trace; see $PROOF_DIR/masked-test.log"
        return 1
    fi

    local lines hits=0
    lines=$(wc -l < "$trace")
    for root in "${masked_roots[@]}"; do
        local n
        n=$(roots_named "$trace" "$root")
        hits=$((hits + n))
    done
    log "masked: trace lines=$lines syscalls naming a Generals root=$hits (expected 0)"
    log "masked: top opened directories:"
    top_directories "$trace" | while IFS= read -r line; do log "  $line"; done

    if [[ -f "$PROOF_DIR/$MASKED_CAPTURE" && ! -e "$PROOF_DIR/$MASKED_CAPTURE_RENAMED" ]]; then
        cp -- "$PROOF_DIR/$MASKED_CAPTURE" "$PROOF_DIR/$MASKED_CAPTURE_RENAMED"
        log "masked: capture $PROOF_DIR/$MASKED_CAPTURE_RENAMED"
    fi

    if [[ -f "$PROOF_DIR/masked.trx" ]]; then
        summarise_trx "$PROOF_DIR/masked.trx" "masked" | while IFS= read -r line; do log "$line"; done
    else
        log "masked: no TRX written; see $PROOF_DIR/masked-test.log"
        return 1
    fi
    if [[ "$status" -ne 0 ]]; then
        log "masked: dotnet test exit $status; see $PROOF_DIR/masked-test.log"
        return 1
    fi
    if [[ "$hits" -ne 0 ]]; then
        log "masked: FAIL $hits syscall(s) named a Generals root"
        return 1
    fi
    log "masked: PASS no syscall named a Generals root"
    return 0
}

# Cells traced alone. Each runs with only the variables it declares, so an undeclared root cannot be found.
# Format: name|filter|declared variables (space separated).
TRACE_CELLS=(
    "b|Cell_b_|$GENERALS_VAR"
    "c-gltf|Cell_c_Gltf|$GENERALS_VAR"
    "c-ee2|Cell_c_Ee2|$GENERALS_VAR $EE2_VAR"
    "d|Cell_d_|$GENERALS_VAR"
    "h|Cell_h_|$GENERALS_VAR"
)

run_trace() {
    local overall=0
    for entry in "${TRACE_CELLS[@]}"; do
        IFS='|' read -r name filter declared <<< "$entry"
        local trace="$PROOF_DIR/trace-$name.txt"
        local roots_file="$PROOF_DIR/roots-opened-$name.txt"
        local trx="$PROOF_DIR/trace-$name.trx"

        # Each traced cell writes its captures to its own directory, so no capture of the main run is overwritten.
        local cell_proof="$PROOF_DIR/trace-$name"
        mkdir -p "$cell_proof"
        local -a assign=("PANOPTICON_PROOF_DIR=$cell_proof")
        for var in $declared; do
            if [[ -n "${ROOTS[$var]:-}" ]]; then
                assign+=("$var=${ROOTS[$var]}")
            fi
        done

        log "trace $name: declared=[$declared] filter=$filter"
        local status=0
        env -u "$GENERALS_VAR" -u "$ZERO_HOUR_VAR" -u "$EE2_VAR" "${assign[@]}" \
            strace -f -e trace=%file -o "$trace" \
            dotnet test "$PROJECT" --no-build --filter "$FILTER_OPERATOR&FullyQualifiedName~$filter" \
                --logger "trx;LogFileName=$trx" \
                > "$PROOF_DIR/trace-$name-test.log" 2>&1 || status=$?

        if [[ ! -f "$trace" ]]; then
            log "ERROR trace $name wrote no trace file"
            overall=1
            continue
        fi

        # Each install root in the environment: which ones were named, opened successfully, or attempted.
        : > "$roots_file"
        local undeclared=0
        for var in "${ALL_VARS[@]}"; do
            local root="${ROOTS[$var]:-}"
            [[ -z "$root" ]] && continue
            local named opened declared_here="no"
            named=$(roots_named "$trace" "$root")
            opened=$(grep -F -- "$root" "$trace" | grep -E 'open(at)?\(' | grep -cE '\) = [0-9]+$' || true)
            [[ " $declared " == *" $var "* ]] && declared_here="yes"
            printf '%s\t%s\tdeclared=%s\tsyscalls_naming=%s\topened_ok=%s\n' "$var" "$root" "$declared_here" "$named" "$opened" >> "$roots_file"
            if [[ "$declared_here" == "no" && "$named" -gt 0 ]]; then
                undeclared=$((undeclared + named))
                grep -F -- "$root" "$trace" | head -20 | sed 's/^/    undeclared: /' | while IFS= read -r line; do log "$line"; done
            fi
        done

        log "trace $name: lines=$(wc -l < "$trace") dotnet test exit=$status"
        while IFS= read -r line; do log "  roots $line"; done < "$roots_file"
        summarise_trx "$trx" "trace-$name" | while IFS= read -r line; do log "  $line"; done

        if [[ "$undeclared" -ne 0 ]]; then
            log "trace $name: FAIL $undeclared syscall(s) named an undeclared install root"
            overall=1
        fi
        if [[ "$status" -ne 0 ]]; then
            log "trace $name: dotnet test exit $status; see $PROOF_DIR/trace-$name-test.log"
            overall=1
        fi
    done
    return "$overall"
}

overall=0
run_operator_cells || overall=1

if [[ "$MODE_MASKED" -eq 1 ]]; then
    run_masked || overall=1
fi

if [[ "$MODE_TRACE" -eq 1 ]]; then
    run_trace || overall=1
fi

if [[ "$overall" -eq 0 ]]; then
    log "content-source-matrix: done, exit 0 (artifacts in $PROOF_DIR)"
else
    log "content-source-matrix: done, exit 1 (artifacts in $PROOF_DIR)"
fi
exit "$overall"
