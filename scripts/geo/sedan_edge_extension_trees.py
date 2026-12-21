#!/usr/bin/env python3
"""Tree refresh over the Sedan edge-extension ortho (WP1231).

Runs the reviewed WP1075 detection pipeline (sedan_tree_detection.run_detect and run_points,
same model revision, scales, thresholds and dedupe rules) over the derived ortho/superset. The
covered extent is whatever the derived inputs cover: the import extent plus the derivation
buffer chosen in sedan_edge_extension_inputs. The accepted points are then converted to placed
tree objects through sedan_trees_inputs.plan and trees_kml.

Inputs under --root (relative paths fixed in INPUT_PATHS, each a regular non-symlink file):
  prepared/sedan-ortho-32631.tif            derived ortho over the expanded extent
  derivation/sedan-search-extent.kml        derived search extent (superset of the import extent)
  prepared/sedan-proof-buildings.kml        expanded buildings
  prepared/sedan-proof-roads.kml            expanded roads
  prepared/sedan-proof-water.kml            expanded water
  derivation/zone_de_vegetation-expanded.json  expanded BD TOPO zone_de_vegetation response

Output: prepared/sedan-proof-trees.kml under --root. Detection work, candidates, receipts and
tree-refresh-receipt.json go under --work, which must be <root>/tree-detection.

Refuses a non-empty --work and an existing output KML. Hashes are taken from the files
actually read; the WP1075 pinned hashes are not checked. The receipt is written last, so a
failed run leaves no success receipt.
"""

from __future__ import annotations

import argparse
import contextlib
import json
import os
import stat
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sedan_tree_detection as detection  # noqa: E402
from sedan_trees_inputs import plan, trees_kml  # noqa: E402

WORK_DIRNAME = "tree-detection"
RECEIPT_NAME = "tree-refresh-receipt.json"
INPUT_PATHS = {
    "ortho": "prepared/sedan-ortho-32631.tif",
    "extent": "derivation/sedan-search-extent.kml",
    "buildings": "prepared/sedan-proof-buildings.kml",
    "roads": "prepared/sedan-proof-roads.kml",
    "water": "prepared/sedan-proof-water.kml",
    "vegetation": "derivation/zone_de_vegetation-expanded.json",
}
TREES_KML_RELATIVE = "prepared/sedan-proof-trees.kml"
BOUND_GLOBALS = ("ORTHO", "EXTENT", "BUILDINGS", "ROADS", "VEGETATION_SHA256", "VEGETATION_URL")
LIMITATIONS = [
    "Positions are estimated crown centres from aerial imagery, not surveyed trunks.",
    "The WP1075 operating point was labelled on the original extent only; the added edge area is not re-labelled, so its precision and recall are unmeasured.",
    "No review or evaluate stage was run for this refresh; no new accuracy labels were produced.",
]


def validate_paths(root: Path, work: Path) -> tuple[Path, Path]:
    root = Path(root).resolve()
    work = Path(work).resolve()
    if not root.is_dir():
        raise SystemExit(f"root is not a directory: {root}")
    if work != root / WORK_DIRNAME:
        raise SystemExit(f"--work must be {root / WORK_DIRNAME}, got {work}")
    return root, work


def refuse_non_empty_work(work: Path) -> None:
    if work.exists() and (not work.is_dir() or any(work.iterdir())):
        raise SystemExit(f"refusing non-empty work directory: {work}")


def verify_inputs(root: Path) -> dict[str, dict]:
    inputs = {}
    for name, relative in INPUT_PATHS.items():
        path = root / relative
        try:
            info = os.lstat(path)
        except OSError as exc:
            raise SystemExit(f"missing input {name}: {path}") from exc
        if not stat.S_ISREG(info.st_mode):
            raise SystemExit(f"input {name} is not a regular file (symlinks are refused): {path}")
        if not os.access(path, os.R_OK):
            raise SystemExit(f"input {name} is not readable: {path}")
        inputs[name] = {
            "relative": relative,
            "path": path,
            "sha256": detection.sha256_file(path),
            "bytes": info.st_size,
        }
    return inputs


@contextlib.contextmanager
def bound_inputs(root: Path, inputs: dict[str, dict]):
    """Point the reviewed detection module at the derived inputs for the duration of one run."""
    originals = {name: getattr(detection, name) for name in BOUND_GLOBALS}
    try:
        detection.ORTHO = (inputs["ortho"]["path"], inputs["ortho"]["sha256"])
        detection.EXTENT = (inputs["extent"]["path"], inputs["extent"]["sha256"])
        detection.BUILDINGS = (inputs["buildings"]["path"], inputs["buildings"]["sha256"])
        detection.ROADS = (inputs["roads"]["path"], inputs["roads"]["sha256"])
        detection.VEGETATION_SHA256 = inputs["vegetation"]["sha256"]
        detection.VEGETATION_URL = f"local-file:{INPUT_PATHS['vegetation']}"
        yield
    finally:
        for name, value in originals.items():
            setattr(detection, name, value)


def run(root: Path, work: Path) -> dict:
    root, work = validate_paths(root, work)
    refuse_non_empty_work(work)
    if os.path.lexists(root / TREES_KML_RELATIVE):
        raise SystemExit(f"refusing to overwrite existing tree KML: {root / TREES_KML_RELATIVE}")
    inputs = verify_inputs(root)
    work.mkdir(parents=True, exist_ok=True)

    points_out = work / "points"
    with bound_inputs(root, inputs):
        detection.run_detect(work)
        points_out.mkdir()
        detection.run_points(
            points_out,
            work / "candidates.csv",
            work / "detect-receipt.json",
            inputs["vegetation"]["path"],
            dict(detection.SCORE_THRESHOLDS),
        )

    features = json.loads((points_out / "trees.geojson").read_text(encoding="utf-8"))["features"]
    buildings = detection.read_kml_polygons(inputs["buildings"]["path"])
    water = detection.read_kml_polygons(inputs["water"]["path"])
    if not water:
        raise SystemExit("no water polygons read; water clearance cannot be checked")
    placed, excluded = plan(features, buildings, water)

    kml_path = root / TREES_KML_RELATIVE
    kml_path.parent.mkdir(parents=True, exist_ok=True)
    with open(kml_path, "x", encoding="utf-8") as handle:
        handle.write(trees_kml(placed))

    placed_by_template: dict[str, int] = {}
    for row in placed:
        placed_by_template[row["template"]] = placed_by_template.get(row["template"], 0) + 1

    detect_receipt_path = work / "detect-receipt.json"
    points_receipt_path = points_out / "points-receipt.json"
    trees_path = points_out / "trees.geojson"
    points_receipt = json.loads(points_receipt_path.read_text(encoding="utf-8"))
    detect_receipt = json.loads(detect_receipt_path.read_text(encoding="utf-8"))
    receipt = {
        "tool": {
            "script": "scripts/geo/sedan_edge_extension_trees.py",
            "sha256": detection.sha256_file(Path(__file__).resolve()),
        },
        "inputs": {
            name: {"path": entry["relative"], "sha256": entry["sha256"], "bytes": entry["bytes"]}
            for name, entry in inputs.items()
        },
        "model": {
            "name": detection.MODEL,
            "revision": detection.MODEL_REVISION,
            "scales": list(detection.SCALES),
            "patchSize": detection.PATCH_SIZE,
            "patchOverlap": detection.PATCH_OVERLAP,
            "iouThreshold": detection.IOU_THRESHOLD,
            "scoreFloor": detection.SCORE_FLOOR,
            "scoreThresholds": {str(k): v for k, v in detection.SCORE_THRESHOLDS.items()},
            "minExcessGreen": detection.MIN_EXCESS_GREEN,
            "minCrownDiameterMeters": detection.MIN_CROWN_DIAMETER_M,
            "dedupeDistanceMeters": detection.DEDUPE_DISTANCE_M,
            "woodlandEdgeMeters": detection.WOODLAND_EDGE_M,
        },
        "detect": {
            "receipt": "detect-receipt.json",
            "sha256": detection.sha256_file(detect_receipt_path),
            "candidates": "candidates.csv",
            "candidatesSha256": detection.sha256_file(work / "candidates.csv"),
            "candidateCount": detect_receipt["candidates"],
        },
        "points": {
            "receipt": "points/points-receipt.json",
            "sha256": detection.sha256_file(points_receipt_path),
            "counts": points_receipt["counts"],
        },
        "trees": {
            "path": "points/trees.geojson",
            "sha256": detection.sha256_file(trees_path),
            "features": len(features),
        },
        "placement": {
            "features": len(features),
            "placed": len(placed),
            "placedByTemplate": placed_by_template,
            "excludedCounts": {reason: len(rows) for reason, rows in excluded.items()},
            "placedIds": [row["id"] for row in placed],
        },
        "output": {
            "path": TREES_KML_RELATIVE,
            "sha256": detection.sha256_file(kml_path),
            "placed": len(placed),
        },
        "limitations": LIMITATIONS,
    }
    (work / RECEIPT_NAME).write_text(json.dumps(receipt, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps(receipt["placement"]["excludedCounts"]), f"placed={len(placed)}")
    return receipt


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--root", required=True, type=Path, help="derived input root")
    parser.add_argument("--work", required=True, type=Path, help="must be <root>/tree-detection")
    args = parser.parse_args(argv)
    run(args.root, args.work)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
