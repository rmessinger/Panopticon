#!/usr/bin/env python3
"""Derived inputs for the Sedan tree placement installed proof (r5-g10, WP1076).

Turns the reviewed WP1075 point set into native tree objects through the existing
manifest point-to-object mapping; no converter or engine change is involved.

Placement checks, against the same pinned sources the R5 package uses:
- over a building footprint: excluded (a trunk cannot stand on a roof);
- inside the mapped water extent (sedan-proof-water, island holes stay dry): excluded;
- roadside-ambiguous (crown centre inside a painted road corridor): excluded from
  placement and listed for separate review, because crown overhang is not evidence
  that the trunk is on the road.

Each placed tree carries a "placement" attribute "<template>@<heading>" matched by one
object rule per (template, heading) pair. The template follows the detected crown
diameter; the heading is a stable function of the tree ID. Terrain height at each
point is sampled by the importer.

Writes two manifests from the pinned r5-g6 v3 manifest: trees-off (verbatim) and
trees-on (plus the trees source and its object rules).
Writes only under --out and refuses an existing non-empty directory.
"""

from __future__ import annotations

import argparse
import copy
import hashlib
import json
import math
import os
import shutil
import sys
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sedan_bridges_inputs import UTM_ZONE  # noqa: E402
from sedan_tree_detection import point_in_polygon, read_kml_polygons  # noqa: E402

V3 = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v3")
V3_MANIFEST = "manifest-water.json"
V3_MANIFEST_SHA256 = "de0863bd73254e06bdd1456e001c3f9a5bb6f4789f5568d4284a078e0513c9de"
PREPARED = (
    ("prepared/sedan-dem-32631.tif", "93c97b48ce1e9f924abe31f24bb94c229dce495235f452b332ae988ec6b0b35e"),
    ("prepared/sedan-extent.kml", "cfa7beaec9bbf89339093cf6ce2933f8306dcc8a723cf0e6854cf1f568418102"),
    ("prepared/sedan-ortho-32631.tif", "c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288"),
    ("prepared/sedan-proof-buildings.kml", "a4d278db93662b0b17fb1a68b687fb382b71529bdecd7e073c6906412f66a3e4"),
    ("prepared/sedan-proof-roads.kml", "0f57146b9b5b1e7279416143e5f9c43fbc555f9b7141388cf0c3a6a1e6382828"),
    ("prepared/sedan-proof-water.kml", "3567d2c137c6befc031d1d5cc660ecf22fe38f75befcc5da3a852fdbd27b88bd"),
)
TEXTURES = ("textures-water.json", "6c852d41be44bbf1e802e923fc77080b8ad3103e5fa3bbb1becb670a4be721fc")
DETECTION = Path("/mnt/pit2/panopticon/geo-proof/r5-g10-sedan-trees-v1")
TREES_GEOJSON = "points/trees.geojson"
TREES_SOURCE = "sedan-proof-trees"
TREES_KML = "prepared/sedan-proof-trees.kml"
PLACEMENT_ATTRIBUTE = "placement"

# Installed GenericTree reskins whose models ship in W3D.big, by detected crown diameter.
TEMPLATES = (
    (3.0, "TreeBirch01"),
    (6.0, "TreeMaple1"),
    (math.inf, "TreeOak1"),
)
HEADINGS = (0, 90, 180, 270)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def to_wgs84(easting: float, northing: float) -> tuple[float, float]:
    """UTM north to WGS84 (Karney/Krueger inverse series), the inverse of to_utm."""
    a = 6378137.0
    f = 1 / 298.257223563
    k0 = 0.9996
    n = f / (2 - f)
    big_a = a / (1 + n) * (1 + n * n / 4 + n ** 4 / 64)
    beta = (
        n / 2 - 2 * n * n / 3 + 37 * n ** 3 / 96,
        n * n / 48 + n ** 3 / 15,
        17 * n ** 3 / 480,
    )
    delta = (
        2 * n - 2 * n * n / 3 - 2 * n ** 3,
        7 * n * n / 3 - 8 * n ** 3 / 5,
        56 * n ** 3 / 15,
    )
    xi = northing / (k0 * big_a)
    eta = (easting - 500000.0) / (k0 * big_a)
    xi_p = xi - sum(beta[j] * math.sin(2 * (j + 1) * xi) * math.cosh(2 * (j + 1) * eta) for j in range(3))
    eta_p = eta - sum(beta[j] * math.cos(2 * (j + 1) * xi) * math.sinh(2 * (j + 1) * eta) for j in range(3))
    chi = math.asin(math.sin(xi_p) / math.cosh(eta_p))
    phi = chi + sum(delta[j] * math.sin(2 * (j + 1) * chi) for j in range(3))
    lon0 = UTM_ZONE * 6 - 183
    return lon0 + math.degrees(math.atan2(math.sinh(eta_p), math.cos(xi_p))), math.degrees(phi)


def template_for(crown_diameter: float) -> str:
    for upper, template in TEMPLATES:
        if crown_diameter < upper:
            return template
    raise ValueError(crown_diameter)


def heading_for(tree_id: str) -> int:
    return HEADINGS[int(hashlib.sha256(tree_id.encode("utf-8")).hexdigest(), 16) % len(HEADINGS)]


def plan(features: list[dict], buildings: list, water: list) -> tuple[list[dict], dict[str, list[dict]]]:
    """Split the reviewed point set into placed trees and recorded exclusions."""
    placed: list[dict] = []
    excluded: dict[str, list[dict]] = {"over-building": [], "in-water": [], "roadside-ambiguous": []}
    for feature in sorted(features, key=lambda f: f["properties"]["id"]):
        properties = feature["properties"]
        easting, northing = feature["geometry"]["coordinates"]
        row = {
            "id": properties["id"],
            "easting": easting,
            "northing": northing,
            "crownDiameterMeters": properties["crownDiameterMeters"],
            "confidence": properties["confidence"],
            "flags": properties["flags"],
        }
        if any(point_in_polygon(easting, northing, b) for b in buildings):
            excluded["over-building"].append(row)
        elif any(point_in_polygon(easting, northing, w) for w in water):
            excluded["in-water"].append(row)
        elif "roadside-ambiguous" in properties["flags"]:
            excluded["roadside-ambiguous"].append(row)
        else:
            row["template"] = template_for(row["crownDiameterMeters"])
            row["heading"] = heading_for(row["id"])
            placed.append(row)
    return placed, excluded


def placement_value(template: str, heading: int) -> str:
    return f"{template}@{heading}"


def object_rules() -> list[dict]:
    return [
        {
            "sourceId": TREES_SOURCE,
            "layerName": "trees",
            "geometry": "point",
            "attribute": PLACEMENT_ATTRIBUTE,
            "value": placement_value(template, heading),
            "target": "object",
            "objectDefinition": template,
            "orientation": "fixed",
            "orientationDegrees": heading,
        }
        for _, template in TEMPLATES
        for heading in HEADINGS
    ]


def trees_kml(placed: list[dict]) -> str:
    lines = [
        '<?xml version="1.0" encoding="UTF-8"?>',
        '<kml xmlns="http://www.opengis.net/kml/2.2">',
        f'  <Document id="{TREES_SOURCE}">',
        "    <Folder>",
        "      <name>trees</name>",
    ]
    for row in placed:
        identifier = escape(row["id"])
        longitude, latitude = to_wgs84(row["easting"], row["northing"])
        lines += [
            f'      <Placemark id="{identifier}">',
            f"        <name>{identifier}</name>",
            "        <ExtendedData>",
            f'          <Data name="{PLACEMENT_ATTRIBUTE}"><value>{placement_value(row["template"], row["heading"])}</value></Data>',
            f'          <Data name="crownDiameterMeters"><value>{row["crownDiameterMeters"]}</value></Data>',
            f'          <Data name="confidence"><value>{row["confidence"]}</value></Data>',
            "        </ExtendedData>",
            "        <Point>",
            f"          <coordinates>{longitude!r},{latitude!r}</coordinates>",
            "        </Point>",
            "      </Placemark>",
        ]
    lines += ["    </Folder>", "  </Document>", "</kml>", ""]
    return "\n".join(lines)


def derive_manifests(manifest: dict) -> dict[str, dict]:
    if any(source["id"] == TREES_SOURCE for source in manifest["sources"]):
        raise ValueError("manifest already has a trees source")
    on = copy.deepcopy(manifest)
    on["sources"].append({
        "id": TREES_SOURCE,
        "kind": "kml",
        "path": TREES_KML,
        "role": "vector",
        "label": "estimated tree crown centres detected in the pinned 2022 BD ORTHO (WP1075), not surveyed trunks",
        "attribution": "derived from IGN BD ORTHO, Licence Ouverte 2.0; DeepForest weecology/deepforest-tree (MIT)",
    })
    on["featureMappings"] = on["featureMappings"] + object_rules()
    return {"trees-off": copy.deepcopy(manifest), "trees-on": on}


def write_json(path: Path, value) -> None:
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(value, handle, ensure_ascii=False, indent=2)
        handle.write("\n")


def link_or_copy(source: Path, destination: Path) -> None:
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def build(out: Path, detection: Path) -> None:
    if out.exists() and any(out.iterdir()):
        raise FileExistsError(f"refusing to write into non-empty {out}")
    manifest_path = V3 / V3_MANIFEST
    pins = [(manifest_path, V3_MANIFEST_SHA256), (V3 / TEXTURES[0], TEXTURES[1])]
    pins += [(V3 / relative, expected) for relative, expected in PREPARED]
    for path, expected in pins:
        if sha256_file(path) != expected:
            raise ValueError(f"pin mismatch: {path}")
    trees_path = detection / TREES_GEOJSON
    points_receipt = json.loads((detection / "points/points-receipt.json").read_text(encoding="utf-8"))
    if sha256_file(trees_path) != points_receipt["treesSha256"]:
        raise ValueError(f"pin mismatch: {trees_path}")

    buildings = read_kml_polygons(V3 / "prepared/sedan-proof-buildings.kml")
    water = read_kml_polygons(V3 / "prepared/sedan-proof-water.kml")
    if not water:
        raise ValueError("no water polygons read; water clearance cannot be checked")
    features = json.loads(trees_path.read_text(encoding="utf-8"))["features"]
    placed, excluded = plan(features, buildings, water)

    (out / "prepared").mkdir(parents=True)
    for relative, _ in PREPARED:
        link_or_copy(V3 / relative, out / relative)
    link_or_copy(V3 / TEXTURES[0], out / TEXTURES[0])
    (out / TREES_KML).write_text(trees_kml(placed), encoding="utf-8")
    for name, manifest in derive_manifests(json.loads(manifest_path.read_text(encoding="utf-8"))).items():
        write_json(out / f"manifest-{name}.json", manifest)
    counts: dict[str, int] = {}
    for row in placed:
        counts[row["template"]] = counts.get(row["template"], 0) + 1
    write_json(out / "tree-placement.json", {
        "detection": {"path": str(trees_path), "sha256": points_receipt["treesSha256"], "points": len(features)},
        "checks": {
            "buildings": {"path": str(V3 / "prepared/sedan-proof-buildings.kml"), "polygons": len(buildings)},
            "water": {"path": str(V3 / "prepared/sedan-proof-water.kml"), "polygons": len(water),
                      "coverage": "mapped water extent only; the excluded retention basin is not in this source"},
            "roads": "roadside-ambiguous flag from WP1075 (crown centre inside the painted corridor half-width)",
        },
        "templates": {template: f"crown diameter < {upper} m" if upper != math.inf else "larger crowns"
                      for upper, template in TEMPLATES},
        "headings": list(HEADINGS),
        "placed": len(placed),
        "placedByTemplate": counts,
        "excludedCounts": {reason: len(rows) for reason, rows in excluded.items()},
        "excluded": excluded,
        "placedIds": [row["id"] for row in placed],
    })
    files = sorted(path.relative_to(out).as_posix() for path in out.rglob("*") if path.is_file())
    write_json(out / "output-manifest.json", {
        "derivedFrom": {"manifest": str(manifest_path), "sha256": V3_MANIFEST_SHA256},
        "files": {name: sha256_file(out / name) for name in files},
        "manifestExcludesItself": True,
    })


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--detection", type=Path, default=DETECTION, help="WP1075 detection run root")
    args = parser.parse_args(argv)
    try:
        build(args.out, args.detection)
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
