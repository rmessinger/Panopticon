#!/usr/bin/env python3
"""Derived inputs for the Sedan buildings-and-roads installed proof (r5-g8, WP1072 and WP1080).

Derives three manifests from the pinned r5-g6 v3 Sedan manifest, without water:
- roads-off: buildings only.
- roads-dirt: buildings plus the WP1026 road corridors painted "dirt".
- roads-paved: roads-dirt with the corridor material set to "asphalt"; corridor geometry
  and width ladder are unchanged.

Every variant carries dormant "dirt" and "asphalt" palette rules, so all three share the
grass/dirt/asphalt palette. The terrain texture array is sized to its largest member
(DirtMediumType1 is 256 px, GrassType1 and AsphaltType2 128 px), so a differing palette
would resample grass map-wide and confound the render comparison.

The texture map adds "asphalt" mapped to a paved Generals terrain texture chosen by
comparison against the pinned 2022 BD ORTHO (see road-texture-selection.json).
Prepared inputs are hard-linked (copied across devices) after hash verification.
Writes only under --out and refuses an existing non-empty directory.
"""

from __future__ import annotations

import argparse
import copy
import hashlib
import json
import os
import shutil
import sys
from pathlib import Path

V3 = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v3")
V3_MANIFEST = "manifest-water.json"
V3_MANIFEST_SHA256 = "de0863bd73254e06bdd1456e001c3f9a5bb6f4789f5568d4284a078e0513c9de"
PREPARED = (
    ("prepared/sedan-dem-32631.tif", "93c97b48ce1e9f924abe31f24bb94c229dce495235f452b332ae988ec6b0b35e"),
    ("prepared/sedan-extent.kml", "cfa7beaec9bbf89339093cf6ce2933f8306dcc8a723cf0e6854cf1f568418102"),
    ("prepared/sedan-ortho-32631.tif", "c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288"),
    ("prepared/sedan-proof-buildings.kml", "a4d278db93662b0b17fb1a68b687fb382b71529bdecd7e073c6906412f66a3e4"),
    ("prepared/sedan-proof-roads.kml", "0f57146b9b5b1e7279416143e5f9c43fbc555f9b7141388cf0c3a6a1e6382828"),
)
WATER_SOURCE = "sedan-proof-water"
ROADS_SOURCE = "sedan-proof-roads"
DIRT = "dirt"
ASPHALT = "asphalt"
ASPHALT_TEXTURE = "AsphaltType2"
TEXTURES = {
    "grass": "GrassType1",
    "dirt": "DirtMediumType1",
    "asphalt": ASPHALT_TEXTURE,
    "rock": "RockType1",
    "sand": "SandType1",
}


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def without_water(manifest: dict) -> dict:
    result = copy.deepcopy(manifest)
    result["sources"] = [source for source in result["sources"] if source["id"] != WATER_SOURCE]
    result["featureMappings"] = [rule for rule in result["featureMappings"] if rule["sourceId"] != WATER_SOURCE]
    return result


def derive(manifest: dict) -> dict[str, dict]:
    dirt = without_water(manifest)
    if [rule["material"] for rule in dirt.get("lineMaterialRules", [])] != [DIRT]:
        raise ValueError("expected exactly one dirt line material rule")
    if {"material": DIRT, "attribute": "paletteEntry"} not in dirt.get("materialRules", []):
        raise ValueError("expected the dormant dirt palette rule")

    dirt["materialRules"].append({"material": ASPHALT, "attribute": "paletteEntry"})

    off = copy.deepcopy(dirt)
    off["sources"] = [source for source in off["sources"] if source["id"] != ROADS_SOURCE]
    del off["lineMaterialRules"]

    paved = copy.deepcopy(dirt)
    paved["lineMaterialRules"][0]["material"] = ASPHALT
    return {"roads-off": off, "roads-dirt": dirt, "roads-paved": paved}


def write_json(path: Path, value) -> None:
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(value, handle, ensure_ascii=False, indent=2)
        handle.write("\n")


def link_or_copy(source: Path, destination: Path) -> None:
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def build(out: Path, selection: Path) -> None:
    if out.exists() and any(out.iterdir()):
        raise FileExistsError(f"refusing to write into non-empty {out}")
    manifest_path = V3 / V3_MANIFEST
    if sha256_file(manifest_path) != V3_MANIFEST_SHA256:
        raise ValueError(f"pin mismatch: {manifest_path}")
    for relative, expected in PREPARED:
        if sha256_file(V3 / relative) != expected:
            raise ValueError(f"pin mismatch: {V3 / relative}")
    selection_record = json.loads(selection.read_text(encoding="utf-8"))
    if selection_record.get("selected") != ASPHALT_TEXTURE:
        raise ValueError(f"selection record does not select {ASPHALT_TEXTURE}")

    (out / "prepared").mkdir(parents=True)
    for relative, _ in PREPARED:
        link_or_copy(V3 / relative, out / relative)
    manifests = derive(json.loads(manifest_path.read_text(encoding="utf-8")))
    for name, manifest in manifests.items():
        write_json(out / f"manifest-{name}.json", manifest)
    write_json(out / "textures-roads.json", TEXTURES)
    write_json(out / "road-texture-selection.json", selection_record)

    files = sorted(path.relative_to(out).as_posix() for path in out.rglob("*") if path.is_file())
    write_json(out / "output-manifest.json", {
        "derivedFrom": {"manifest": str(manifest_path), "sha256": V3_MANIFEST_SHA256},
        "files": {name: sha256_file(out / name) for name in files},
        "manifestExcludesItself": True,
    })


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--selection", required=True, type=Path,
                        help="road texture selection record (colour comparison against the pinned ortho)")
    args = parser.parse_args(argv)
    try:
        build(args.out, args.selection)
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
