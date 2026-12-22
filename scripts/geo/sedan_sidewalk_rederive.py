#!/usr/bin/env python3
"""Re-derives only the sidewalk KML of an existing prepared Sedan inputs directory (WP1252).

Hard-links every source file into a new directory (os.link, copy fallback), re-reads the raw
OSM map response from the source instead of the network, and re-runs the sidewalk stage,
optionally with extended ends, so extended sidewalks can be packaged without re-running the
full preparer.

Regenerated, never linked: the sidewalk KML, the sidewalk inventory, the raw OSM map and its
receipt. output-manifest.json is dropped: its file digests describe the source derivation and
cannot describe a re-derived one. manifest-*.json files are copied; absolute sources[].path
entries under the source directory are rewritten to the output directory, every other field
stays untouched.

Usage:
  python3 scripts/geo/sedan_sidewalk_rederive.py --src <inputs dir> --out <new dir> [--extend-ends]

Prints one JSON summary (counts, files written, sha256 of the new sidewalk KML) to stdout.
"""

from __future__ import annotations

import argparse
import fnmatch
import json
import os
import sys
from pathlib import Path
from types import SimpleNamespace

_HERE = os.path.dirname(os.path.abspath(__file__))
if _HERE not in sys.path:
    sys.path.insert(0, _HERE)

import sedan_edge_extension_vectors as vectors  # noqa: E402

SIDEWALK_KML_REL = vectors.REL["widths_sidewalks"]
INVENTORY_REL = "derivation/sidewalk-inventory.json"
OSM_MAP_REL = "derivation/raw/osm-map.json"
OSM_RECEIPT_REL = "derivation/raw/osm-map-receipt.json"
OUTPUT_MANIFEST_REL = "output-manifest.json"
REGEN_RELS = frozenset({SIDEWALK_KML_REL, INVENTORY_REL, OSM_MAP_REL, OSM_RECEIPT_REL,
                        OUTPUT_MANIFEST_REL})
REQUIRED_RELS = (vectors.REL["widths_roads"], vectors.REL["buildings"], vectors.REL["water"],
                 vectors.REL["bridges"], vectors.REL["parking"], vectors.REL["pedestrian"],
                 INVENTORY_REL, OSM_MAP_REL)
MANIFEST_GLOB = "manifest*.json"


def fail(message):
    vectors.prep.fail_guard(message)


def check_sources(src: Path) -> None:
    if not src.is_dir():
        fail(f"source directory does not exist: {src}")
    for rel in REQUIRED_RELS:
        if not os.path.isfile(os.path.join(src, rel)):
            fail(f"source is missing {rel}")


def link_or_copy(source: Path, target: Path) -> None:
    """Hard-links one file, copying only when the link is unsupported."""
    os.makedirs(os.path.dirname(target), exist_ok=True)
    try:
        os.link(source, target)
    except OSError:
        vectors.prep.write_bytes_atomic(target, source.read_bytes())


def populate(src: Path, out: Path) -> list[str]:
    """Hard-links every file that is neither regenerated nor a manifest; returns the rel paths."""
    linked = []
    for path in sorted(p for p in src.rglob("*") if p.is_file()):
        rel = path.relative_to(src).as_posix()
        if rel in REGEN_RELS or fnmatch.fnmatch(path.name, MANIFEST_GLOB):
            continue
        link_or_copy(path, out / rel)
        linked.append(rel)
    return linked


def read_superset(src: Path) -> SimpleNamespace:
    inventory = json.loads((src / INVENTORY_REL).read_text(encoding="utf-8"))
    aoi = inventory.get("aoi")
    if not isinstance(aoi, dict) or not {"xmin", "ymin", "xmax", "ymax"} <= set(aoi):
        fail(f"{INVENTORY_REL} carries no aoi bounds")
    west, south, east, north = (float(aoi[key]) for key in ("xmin", "ymin", "xmax", "ymax"))
    if not (west < east and south < north):
        fail(f"{INVENTORY_REL} aoi is degenerate")
    return SimpleNamespace(west=west, south=south, east=east, north=north)


def osm_map_seam(src: Path):
    """fetch_osm_map seam bound to the source raw response, so the stage stays offline."""
    payload = (src / OSM_MAP_REL).read_bytes()
    document = json.loads(payload.decode("utf-8"))

    def seam(url: str):
        return payload, document

    return seam


def rewritten_path(value, src_abs: str, out_abs: str):
    if isinstance(value, str) and os.path.isabs(value):
        if value == src_abs:
            return out_abs
        if value.startswith(src_abs + os.sep):
            return out_abs + value[len(src_abs):]
    return value


def copy_manifests(src: Path, out: Path) -> tuple[list[str], list[str]]:
    """Copies manifest-*.json, rewriting absolute sources[].path prefixes from src to out.

    Manifests without a rewrite are copied byte for byte. Returns (copied, rewritten) rels."""
    copied, rewritten = [], []
    src_abs, out_abs = os.path.abspath(src), os.path.abspath(out)
    for path in sorted(p for p in src.rglob("*") if p.is_file() and fnmatch.fnmatch(p.name, MANIFEST_GLOB)):
        rel = path.relative_to(src).as_posix()
        raw = path.read_bytes()
        try:
            manifest = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            fail(f"manifest {rel} is not readable JSON: {exc}")
        adjusted, changed = manifest, False
        if isinstance(manifest, dict) and isinstance(manifest.get("sources"), list):
            sources = []
            for source in manifest["sources"]:
                if isinstance(source, dict) and "path" in source:
                    new_path = rewritten_path(source["path"], src_abs, out_abs)
                    if new_path != source["path"]:
                        source = {**source, "path": new_path}
                        changed = True
                sources.append(source)
            if changed:
                adjusted = dict(manifest)
                adjusted["sources"] = sources
        if changed:
            payload = (json.dumps(adjusted, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
            rewritten.append(rel)
        else:
            payload = raw
        vectors.prep.write_bytes_atomic(out / rel, payload)
        copied.append(rel)
    return copied, rewritten


def rederive(src: Path, out: Path, extend_ends: bool) -> dict:
    if os.path.lexists(out):
        fail(f"refusing to overwrite existing output path {out}")
    check_sources(src)
    out.mkdir(parents=True)
    linked = populate(src, out)
    copied, rewritten = copy_manifests(src, out)
    superset = read_superset(src)
    record = vectors.stage_sidewalks(str(out), superset, osm_map_seam(src), extend_ends=extend_ends)
    kml_path = out / SIDEWALK_KML_REL
    return {
        "src": str(src),
        "out": str(out),
        "extendEnds": bool(extend_ends),
        "counts": record["counts"],
        "sidewalkKml": {"path": SIDEWALK_KML_REL, "sha256": vectors.prep.sha256_file(kml_path),
                        "bytes": os.path.getsize(kml_path)},
        "linkedFiles": linked,
        "copiedManifests": copied,
        "rewrittenManifests": rewritten,
        "files": sorted(p.relative_to(out).as_posix() for p in out.rglob("*") if p.is_file()),
    }


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--src", required=True, type=Path, help="existing prepared inputs directory")
    parser.add_argument("--out", required=True, type=Path, help="new directory to create; must not exist")
    parser.add_argument("--extend-ends", action="store_true",
                        help="extend blocker-trimmed sidewalk ends (WP1252)")
    args = parser.parse_args(argv)
    try:
        print(json.dumps(rederive(args.src, args.out, args.extend_ends), indent=2, ensure_ascii=False))
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
