#!/usr/bin/env python3
"""Derived inputs for the Sedan native-roads installed proof (r5-g12, WP1096).

Builds on the pinned r5-g9 bridges inputs (water, buildings, roads, Meuse bridges) and
derives two manifests that share one palette (grass, dirt, asphalt):
- roads-painted: the WP1080 paved corridors painted into the terrain material layer.
- roads-native: no painted corridors; the roads source points at a derived KML whose
  placemarks carry a roadTemplate attribute, for the package --road-source opt-in.

The native KML drops the three bridge troncons (the bridge source places those spans)
and the Escalier steps, and names one engine road template per remaining troncon:
paths and unpaved tracks become DirtPath1, every other road TwoLaneDarkDotted. One paved
template keeps junctions joined: the engine only meshes crossings and bends between
segments of the same template. Template widths are fixed in Roads.ini, so widths are
recorded, not scaled (see road-templates.json).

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
from xml.etree import ElementTree

G9 = Path("/mnt/pit2/panopticon/geo-proof/r5-g9-meuse-bridges-v1")
G9_OUTPUT_MANIFEST_SHA256 = "81cf26468525a9529c988bf3daec08440c132ba86186e092c59cebedf3bf4aa4"
G8_TEXTURES = Path("/mnt/pit2/panopticon/geo-proof/r5-g8-sedan-roads-v2/textures-roads.json")
G8_TEXTURES_SHA256 = "8dcbe5f15307e4105f14d3d84f40ac5d6e4fda51caa8730a241456d145883b96"
PREPARED = (
    "prepared/sedan-dem-32631.tif",
    "prepared/sedan-extent.kml",
    "prepared/sedan-ortho-32631.tif",
    "prepared/sedan-proof-bridges.kml",
    "prepared/sedan-proof-buildings.kml",
    "prepared/sedan-proof-roads.kml",
    "prepared/sedan-proof-water.kml",
)
ROADS_SOURCE = "sedan-proof-roads"
ROADS_KML = "prepared/sedan-proof-roads.kml"
NATIVE_ROADS_KML = "prepared/sedan-native-roads.kml"
TEMPLATE_ATTRIBUTE = "roadTemplate"
PAVED_TEMPLATE = "TwoLaneDarkDotted"
PATH_TEMPLATE = "DirtPath1"
PATH_NATURES = ("Sentier", "Chemin", "Route empierrée")
EXCLUDED_NATURES = ("Escalier",)
TEMPLATE_WIDTH_UNITS = {PAVED_TEMPLATE: 35.0, PATH_TEMPLATE: 10.0}
METERS_PER_GAME_UNIT = 0.3048
ASPHALT = "asphalt"
KML_NS = "http://www.opengis.net/kml/2.2"


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def template_for(nature: str) -> str | None:
    if nature in EXCLUDED_NATURES:
        return None
    return PATH_TEMPLATE if nature in PATH_NATURES else PAVED_TEMPLATE


def native_kml(kml_text: str, bridge_ids: set[str]) -> tuple[str, list[dict]]:
    """Returns the native roads KML and one record per source troncon."""
    ElementTree.register_namespace("", KML_NS)
    root = ElementTree.fromstring(kml_text)
    ns = {"k": KML_NS}
    records = []
    for folder in root.iter(f"{{{KML_NS}}}Folder"):
        for placemark in list(folder.findall("k:Placemark", ns)):
            cleabs = placemark.get("id")
            data = {item.get("name"): item.findtext("k:value", default="", namespaces=ns)
                    for item in placemark.iterfind("k:ExtendedData/k:Data", ns)}
            nature = data.get("nature", "")
            template = None if cleabs in bridge_ids else template_for(nature)
            reason = "bridge" if cleabs in bridge_ids else ("excluded-nature" if template is None else None)
            records.append({"cleabs": cleabs, "nature": nature, "widthMeters": data.get("largeur_de_chaussee") or None,
                            "template": template, "excluded": reason})
            if template is None:
                folder.remove(placemark)
                continue
            extended = placemark.find("k:ExtendedData", ns)
            element = ElementTree.SubElement(extended, f"{{{KML_NS}}}Data", {"name": TEMPLATE_ATTRIBUTE})
            ElementTree.SubElement(element, f"{{{KML_NS}}}value").text = template
    ElementTree.indent(root, space="  ")
    text = '<?xml version="1.0" encoding="UTF-8"?>\n' + ElementTree.tostring(root, encoding="unicode") + "\n"
    return text, records


def derive(manifest: dict) -> dict[str, dict]:
    rules = manifest.get("lineMaterialRules", [])
    if [rule["sourceId"] for rule in rules] != [ROADS_SOURCE]:
        raise ValueError("expected exactly one roads line material rule")
    base = copy.deepcopy(manifest)
    base["materialRules"].append({"material": ASPHALT, "attribute": "paletteEntry"})

    painted = copy.deepcopy(base)
    painted["lineMaterialRules"][0]["material"] = ASPHALT

    native = copy.deepcopy(base)
    del native["lineMaterialRules"]
    roads = [source for source in native["sources"] if source["id"] == ROADS_SOURCE]
    if len(roads) != 1:
        raise ValueError("expected one roads source")
    roads[0]["path"] = NATIVE_ROADS_KML
    roads[0]["label"] = (roads[0].get("label", "") + "; native-road derivative: bridge troncons and Escalier removed, "
                         f"{TEMPLATE_ATTRIBUTE} attribute added").lstrip("; ")
    return {"roads-painted": painted, "roads-native": native}


def write_json(path: Path, value) -> None:
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(value, handle, ensure_ascii=False, indent=2)
        handle.write("\n")


def link_or_copy(source: Path, destination: Path) -> None:
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def verify_pins() -> dict:
    output_manifest = G9 / "output-manifest.json"
    if sha256_file(output_manifest) != G9_OUTPUT_MANIFEST_SHA256:
        raise ValueError(f"pin mismatch: {output_manifest}")
    files = json.loads(output_manifest.read_text(encoding="utf-8"))["files"]
    for relative, expected in files.items():
        if sha256_file(G9 / relative) != expected:
            raise ValueError(f"pin mismatch: {G9 / relative}")
    if sha256_file(G8_TEXTURES) != G8_TEXTURES_SHA256:
        raise ValueError(f"pin mismatch: {G8_TEXTURES}")
    return files


def build(out: Path) -> None:
    if out.exists() and any(out.iterdir()):
        raise FileExistsError(f"refusing to write into non-empty {out}")
    verify_pins()
    inventory = json.loads((G9 / "bridge-inventory.json").read_text(encoding="utf-8"))
    bridge_ids = {row["cleabs"] for row in inventory["troncons"]}
    if len(bridge_ids) != 3:
        raise ValueError("expected the three Meuse bridge troncons")

    (out / "prepared").mkdir(parents=True)
    for relative in PREPARED:
        link_or_copy(G9 / relative, out / relative)
    kml, records = native_kml((G9 / ROADS_KML).read_text(encoding="utf-8"), bridge_ids)
    if {row["cleabs"] for row in records if row["excluded"] == "bridge"} != bridge_ids:
        raise ValueError("bridge troncons missing from the roads KML")
    (out / NATIVE_ROADS_KML).write_text(kml, encoding="utf-8")

    for name, manifest in derive(json.loads((G9 / "manifest-bridges.json").read_text(encoding="utf-8"))).items():
        write_json(out / f"manifest-{name}.json", manifest)
    link_or_copy(G8_TEXTURES, out / "textures-roads.json")

    counts: dict[str, int] = {}
    for row in records:
        key = row["template"] or f"excluded:{row['excluded']}"
        counts[key] = counts.get(key, 0) + 1
    write_json(out / "road-templates.json", {
        "templateAttribute": TEMPLATE_ATTRIBUTE,
        "rules": {
            "excludedNatures": list(EXCLUDED_NATURES),
            "pathNatures": list(PATH_NATURES),
            "pathTemplate": PATH_TEMPLATE,
            "pavedTemplate": PAVED_TEMPLATE,
            "bridgeTroncons": sorted(bridge_ids),
        },
        "templateWidths": {name: {"gameUnits": units, "meters": round(units * METERS_PER_GAME_UNIT, 3)}
                           for name, units in TEMPLATE_WIDTH_UNITS.items()},
        "counts": dict(sorted(counts.items())),
        "troncons": records,
    })

    files = sorted(path.relative_to(out).as_posix() for path in out.rglob("*") if path.is_file())
    write_json(out / "output-manifest.json", {
        "derivedFrom": {"g9OutputManifestSha256": G9_OUTPUT_MANIFEST_SHA256, "g8TexturesSha256": G8_TEXTURES_SHA256},
        "files": {name: sha256_file(out / name) for name in files},
        "manifestExcludesItself": True,
    })


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args(argv)
    try:
        build(args.out)
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
