#!/usr/bin/env python3
"""Pre-tree recovery for interrupted Sedan edge-extension derivations (WP1231).

Recovers a derivation whose raster, WFS and vector stages completed but whose tree stage never
started. The existing ordinary files under --source-partial are hard-linked (copied where linking
fails) into a fresh --out, the tree stage runs there through sedan_edge_extension_inputs.stage_trees,
then manifest-widths-on.json, provenance/derivation-receipt.json and output-manifest.json are written.

The recovery never fetches WFS or OSM data and never runs GDAL or 7z. The only process it starts is
the tree stage. The source partial is read only. This is a recovery of pre-tree artifacts after an
interruption, not a normal uninterrupted derivation; the receipt says so.

Refusals (exit 2) happen before any write: non-empty or symlinked --out, source and destination
equal or nested, symlinks or special files under the source, missing required inputs, source final
artifacts, and a non-empty source tree-detection directory. Failures after the first write leave --out
as it was at the failure; no success receipt or output manifest is written.

Exit codes follow sedan_prepare_inputs: 0 success, 2 guard refusal, 3 subprocess failure, 4 state failure.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import sys

_HERE = os.path.dirname(os.path.abspath(__file__))
if _HERE not in sys.path:
    sys.path.insert(0, _HERE)

import sedan_edge_extension_inputs as ext  # noqa: E402  (reviewed derivation helpers, no edits)
import sedan_prepare_inputs as prep  # noqa: E402

SCHEMA = "sedan-edge-extension-pre-tree-recovery/1"
RECOVERY_KIND = "pre-tree-recovery"
RECOVERY_STATEMENT = (
    "Recovery of pre-tree artifacts after an interrupted derivation. The raster, WFS and vector "
    "outputs were produced by the interrupted run and are hard-linked here unchanged. The tree stage "
    "ran in this recovery with the current reviewed tree implementation. This is not a normal "
    "uninterrupted derivation and records no source measurements."
)
TREE_WORK_REL = "tree-detection"
FINAL_ARTIFACT_RELS = (
    ext.OUTPUT_MANIFEST_NAME,
    ext.WIDTHS_ON_NAME,
    ext.DERIVATION_RECEIPT_REL,
    ext.TREE_KML_REL,
)


def check_distinct_dirs(source, out):
    """Refuses equal, nested or overlapping source and destination directories."""
    real_source = os.path.realpath(source)
    real_out = os.path.realpath(out)
    if real_source == real_out:
        prep.fail_guard("source partial and output are the same directory")
    for outer, inner, label in ((real_source, real_out, "output is inside the source partial"),
                                (real_out, real_source, "source partial is inside the output")):
        if os.path.commonpath([outer, inner]) == outer:
            prep.fail_guard(label)


def check_source_directory(source):
    if os.path.islink(source):
        prep.fail_guard(f"source partial is a symlink: {source}")
    if not os.path.isdir(source):
        prep.fail_guard(f"source partial is not a directory: {source}")


def check_destination(out):
    if os.path.islink(out):
        prep.fail_guard(f"output path is a symlink: {out}")
    if os.path.lexists(out):
        if not os.path.isdir(out):
            prep.fail_guard(f"output path exists and is not a directory: {out}")
        if os.listdir(out):
            prep.fail_guard(f"output directory is not empty; refusing to write: {out}")


def walk_source(source):
    """Ordinary files under source as {relative posix path: (absolute path, size)}.

    Symlinks and special files (FIFOs, sockets, devices) are refused, not skipped.
    """
    files = {}

    def visit(directory, prefix):
        with os.scandir(directory) as iterator:
            entries = sorted(iterator, key=lambda entry: entry.name)
        for entry in entries:
            rel = f"{prefix}{entry.name}"
            if entry.is_symlink():
                prep.fail_guard(f"source partial contains a symlink (refused): {rel}")
            if entry.is_dir(follow_symlinks=False):
                visit(entry.path, rel + "/")
            elif entry.is_file(follow_symlinks=False):
                files[rel] = (entry.path, entry.stat(follow_symlinks=False).st_size)
            else:
                prep.fail_guard(f"source partial contains a special file (refused): {rel}")

    visit(source, "")
    return files


def required_relatives(manifest):
    """Tree inputs plus every manifest source path the final manifest needs from the partial.

    The tree KML is produced by the tree stage and is excluded; the source must not hold it.
    """
    sources = manifest["sources"]
    manifest_paths = [source["path"] for source in sources if source["path"] != ext.TREE_KML_REL]
    return sorted(set(ext.TREE_INPUT_PATHS) | set(manifest_paths))


def check_source_contents(source, files, required):
    for rel in FINAL_ARTIFACT_RELS:
        if os.path.lexists(os.path.join(source, rel)):
            prep.fail_guard(f"source partial already holds a final artifact (refused): {rel}")
    for rel in files:
        if rel == TREE_WORK_REL or rel.startswith(TREE_WORK_REL + "/"):
            prep.fail_guard(f"source partial holds tree-detection work (refused): {rel}")
    for rel in required:
        if rel not in files:
            prep.fail_guard(f"required input missing from source partial: {rel}")
        if files[rel][1] == 0:
            prep.fail_guard(f"required input is empty: {rel}")


def link_file(source_path, destination):
    """Hard-links one immutable file; copies it when linking is not possible. Never overwrites."""
    os.makedirs(os.path.dirname(destination), exist_ok=True)
    try:
        os.link(source_path, destination)
        return "hardlink"
    except FileExistsError:
        prep.fail_guard(f"refusing to overwrite {destination}")
    except OSError:
        with open(source_path, "rb") as reader, open(destination, "xb") as writer:
            shutil.copyfileobj(reader, writer)
        return "copy"


def tree_only_runner(out):
    """The only process runner the recovery accepts: the tree stage argv for this output."""
    expected = ext.tree_argv(out)

    def run_tree(argv, cwd=None, timeout_seconds=ext.TREE_TIMEOUT_SECONDS):
        if list(argv) != expected:
            raise prep.Failure(prep.EXIT_STATE, f"recovery runs only the tree stage, got {argv[:1]}")
        return ext.run_external(argv, cwd=cwd, timeout_seconds=timeout_seconds)

    return run_tree


def recover(source, out, *, import_utm, buffer_m, run=None, pinned_widths_bytes=None):
    """Recovers one interrupted derivation. Preflight completes before the first write."""
    if import_utm is None:
        prep.fail_guard("an explicit --import-extent-utm is required; no default extent is used")
    ext.validate_options(import_utm=import_utm, derivation_buffer_m=buffer_m, osm_api=False,
                         wfs_page_cap=ext.WFS_PAGE_CAP, wfs_feature_cap=ext.WFS_FEATURE_CAP,
                         extra_dem_basenames=())
    coverage = ext.coverage_math(buffer_m, import_utm)
    suffix = ext.label_suffix(buffer_m, import_utm)

    source = os.path.abspath(source)
    out = os.path.abspath(out)
    check_source_directory(source)
    check_distinct_dirs(source, out)
    check_destination(out)

    pinned = (pinned_widths_bytes if pinned_widths_bytes is not None
              else ext._read_bytes(ext.PINNED_WIDTHS_ON))
    manifest = ext.build_widths_on_manifest(json.loads(pinned.decode("utf-8")), suffix=suffix)
    required = required_relatives(manifest)
    files = walk_source(source)
    check_source_contents(source, files, required)

    os.makedirs(out, exist_ok=True)
    copied = []
    for rel in sorted(files):
        source_path, _size = files[rel]
        destination = os.path.join(out, rel)
        method = link_file(source_path, destination)
        copied.append({"path": rel, "bytes": os.path.getsize(destination),
                       "sha256": prep.sha256_file(destination), "method": method})

    tree = ext.stage_trees(out, tree_only_runner(out) if run is None else run)

    ext.verify_manifest_sources_present(out, manifest)
    ext.write_new(os.path.join(out, ext.WIDTHS_ON_NAME),
                  (json.dumps(manifest, indent=2) + "\n").encode("utf-8"))

    methods = {}
    for entry in copied:
        methods[entry["method"]] = methods.get(entry["method"], 0) + 1
    receipt = {
        "schema": SCHEMA,
        "recovery": {"kind": RECOVERY_KIND, "statement": RECOVERY_STATEMENT,
                     "normalDerivation": False},
        "sourcePartial": source,
        "importExtent": {"utm": ext._rect_dict(ext.selected_import_rect(import_utm)),
                         "sizeM": ext.original_grid(import_utm)["aoi_size_m"],
                         "source": "custom"},
        "derivedBufferMeters": buffer_m,
        "labelSuffix": suffix,
        "coverage": coverage,
        "copiedFiles": {"count": len(copied), "bytes": sum(e["bytes"] for e in copied),
                        "linkMethods": dict(sorted(methods.items())), "files": copied},
        "tree": {"argv": tree["argv"], "cwd": tree["cwd"], "returnCode": tree["returnCode"],
                 "path": tree["path"], "sha256": tree["sha256"], "bytes": tree["bytes"]},
        "tool": {"script": "scripts/geo/sedan_edge_extension_recovery.py",
                 "sha256": prep.sha256_file(os.path.abspath(__file__))},
        "recoveredAt": ext.now_iso(),
    }
    ext.write_new(os.path.join(out, ext.DERIVATION_RECEIPT_REL),
                  (json.dumps(receipt, indent=2) + "\n").encode("utf-8"))
    ext.write_output_manifest(out)
    ext.verify_output_manifest(out)
    return {"output": out, "manifest": ext.WIDTHS_ON_NAME, "copiedFiles": len(copied),
            "tree": tree["path"]}


def build_parser():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--source-partial", required=True,
                        help="existing interrupted partial directory (read only)")
    parser.add_argument("--out", required=True, help="fresh empty output directory")
    parser.add_argument("--import-extent-utm", required=True, metavar="W,S,E,N",
                        help="square import extent in EPSG:32631 metres (no default)")
    parser.add_argument("--derivation-buffer-m", required=True, type=float,
                        help="derivation buffer per side in metres (no default)")
    return parser


def main(argv=None):
    args = build_parser().parse_args(argv)
    try:
        import_utm = ext.parse_import_extent(args.import_extent_utm)
        result = recover(args.source_partial, args.out, import_utm=import_utm,
                         buffer_m=args.derivation_buffer_m)
        print(json.dumps(result, indent=2))
        return prep.EXIT_OK
    except prep.Failure as error:
        print(f"error: {error.message}", file=sys.stderr)
        return error.code


if __name__ == "__main__":
    sys.exit(main())
