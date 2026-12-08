#!/usr/bin/env python3
"""Derived inputs for the Sedan Meuse bridges installed proof (r5-g9, WP1081).

Inventories the pinned BD TOPO road page for troncons above ground level
(position_par_rapport_au_sol = 1) and checks each against the pinned v3 water
surfaces. Every above-ground troncon must cross water, no ground-level troncon may
cross water, and every selected span must be straight within MAX_CHORD_DEVIATION_M.
Each span becomes a two-point line (first and last vertex) in a separate bridges KML
source added to the v3 water manifest. The source carries no feature mapping and no
line material rule, so it only reaches the package vector layer; bridges are placed
by the package verb's --bridge-source opt-in.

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
ROAD_PAGE = Path("/mnt/pit2/panopticon/geo-proof/r3-g6-roads-v1/provenance/pages/page-000.json")
ROAD_PAGE_SHA256 = "ebb621d1c864f68c3e6611dd43cfb972214ba44c33d9002354aa5d98d5735cca"
BRIDGES_SOURCE = "sedan-proof-bridges"
BRIDGES_KML = "prepared/sedan-proof-bridges.kml"
ABOVE_GROUND = "1"
MAX_CHORD_DEVIATION_M = 1.0
UTM_ZONE = 31


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def to_utm(longitude: float, latitude: float) -> tuple[float, float]:
    """WGS84 to UTM north (Karney/Krueger series, sub-millimetre inside one zone)."""
    a = 6378137.0
    f = 1 / 298.257223563
    k0 = 0.9996
    n = f / (2 - f)
    big_a = a / (1 + n) * (1 + n * n / 4 + n ** 4 / 64)
    alpha = (
        n / 2 - 2 * n * n / 3 + 5 * n ** 3 / 16,
        13 * n * n / 48 - 3 * n ** 3 / 5,
        61 * n ** 3 / 240,
    )
    lon0 = math.radians(UTM_ZONE * 6 - 183)
    phi = math.radians(latitude)
    lam = math.radians(longitude) - lon0
    e = math.sqrt(f * (2 - f))
    t = math.sinh(math.atanh(math.sin(phi)) - e * math.atanh(e * math.sin(phi)))
    xi = math.atan2(t, math.cos(lam))
    eta = math.atanh(math.sin(lam) / math.sqrt(1 + t * t))
    x = eta + sum(alpha[j] * math.cos(2 * (j + 1) * xi) * math.sinh(2 * (j + 1) * eta) for j in range(3))
    y = xi + sum(alpha[j] * math.sin(2 * (j + 1) * xi) * math.cosh(2 * (j + 1) * eta) for j in range(3))
    return 500000.0 + k0 * big_a * x, k0 * big_a * y


def chord_deviation(points: list[tuple[float, float]]) -> float:
    (ax, ay), (bx, by) = points[0], points[-1]
    length = math.hypot(bx - ax, by - ay)
    if length == 0:
        raise ValueError("zero-length span")
    return max(abs((bx - ax) * (ay - qy) - (ax - qx) * (by - ay)) / length for qx, qy in points)


def segments_intersect(p1, p2, q1, q2) -> bool:
    def orient(a, b, c):
        return (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])

    d1, d2 = orient(q1, q2, p1), orient(q1, q2, p2)
    d3, d4 = orient(p1, p2, q1), orient(p1, p2, q2)
    return (d1 > 0) != (d2 > 0) and (d3 > 0) != (d4 > 0)


def point_in_ring(point, ring) -> bool:
    x, y = point
    inside = False
    for (x1, y1), (x2, y2) in zip(ring, ring[1:] + ring[:1]):
        if (y1 > y) != (y2 > y) and x < x1 + (y - y1) * (x2 - x1) / (y2 - y1):
            inside = not inside
    return inside


def line_touches_polygon(line, rings) -> bool:
    """True when the line enters the polygon area: a vertex inside it, or an edge crossing."""
    outer, holes = rings[0], rings[1:]
    for point in line:
        if point_in_ring(point, outer) and not any(point_in_ring(point, hole) for hole in holes):
            return True
    for ring in rings:
        for q1, q2 in zip(ring, ring[1:] + ring[:1]):
            for p1, p2 in zip(line, line[1:]):
                if segments_intersect(p1, p2, q1, q2):
                    return True
    return False


def read_water(kml_path: Path) -> dict[str, list[list[tuple[float, float]]]]:
    import xml.etree.ElementTree as ElementTree

    ns = {"k": "http://www.opengis.net/kml/2.2"}
    root = ElementTree.parse(kml_path).getroot()
    water = {}
    for placemark in root.iterfind(".//k:Placemark", ns):
        name = placemark.findtext("k:name", namespaces=ns)
        rings = []
        for tag in ("k:outerBoundaryIs", "k:innerBoundaryIs"):
            for boundary in placemark.iterfind(f".//{tag}", ns):
                text = boundary.findtext(".//k:coordinates", namespaces=ns)
                ring = [to_utm(*map(float, token.split(",")[:2])) for token in text.split()]
                if ring[0] == ring[-1]:
                    ring = ring[:-1]
                rings.append(ring)
        water[name] = rings
    return water


def inventory(page: dict, water: dict) -> list[dict]:
    rows = []
    for feature in page["features"]:
        properties = feature["properties"]
        geometry = feature["geometry"]
        if geometry["type"] != "LineString":
            raise ValueError(f"{properties['cleabs']}: unexpected {geometry['type']}")
        coordinates = geometry["coordinates"]
        utm = [to_utm(c[0], c[1]) for c in coordinates]
        crossed = sorted(name for name, rings in water.items() if line_touches_polygon(utm, rings))
        above = str(properties.get("position_par_rapport_au_sol")) == ABOVE_GROUND
        if not above and not crossed:
            continue
        rows.append({
            "cleabs": properties["cleabs"],
            "aboveGround": above,
            "name": properties.get("nom_collaboratif_gauche"),
            "nature": properties.get("nature"),
            "widthMeters": properties.get("largeur_de_chaussee"),
            "lanes": properties.get("nombre_de_voies"),
            "vertexCount": len(coordinates),
            "lengthMeters": round(math.dist(utm[0], utm[-1]), 3),
            "chordDeviationMeters": round(chord_deviation(utm), 3),
            "water": crossed,
            "span": [coordinates[0], coordinates[-1]],
        })
    return rows


def select(rows: list[dict]) -> list[dict]:
    problems = []
    for row in rows:
        if row["aboveGround"] and not row["water"]:
            problems.append(f"{row['cleabs']}: above ground but crosses no water")
        if not row["aboveGround"] and row["water"]:
            problems.append(f"{row['cleabs']}: ground-level troncon crosses {row['water']}")
        if row["aboveGround"] and row["chordDeviationMeters"] > MAX_CHORD_DEVIATION_M:
            problems.append(f"{row['cleabs']}: chord deviation {row['chordDeviationMeters']} m")
    if problems:
        raise ValueError("; ".join(problems))
    selected = [row for row in rows if row["aboveGround"]]
    if not selected:
        raise ValueError("no above-ground troncons")
    return selected


def bridges_kml(selected: list[dict]) -> str:
    lines = [
        '<?xml version="1.0" encoding="UTF-8"?>',
        '<kml xmlns="http://www.opengis.net/kml/2.2">',
        '  <Document id="sedan-proof-bridges">',
        "    <Folder>",
        "      <name>bridges</name>",
    ]
    for row in selected:
        identifier = escape(row["cleabs"])
        coordinates = " ".join(",".join(repr(value) for value in point) for point in row["span"])
        lines += [
            f'      <Placemark id="{identifier}">',
            f"        <name>{identifier}</name>",
            "        <ExtendedData>",
            f'          <Data name="cleabs"><value>{identifier}</value></Data>',
            f'          <Data name="nom"><value>{escape(row["name"] or "")}</value></Data>',
            f'          <Data name="sourceVertexCount"><value>{row["vertexCount"]}</value></Data>',
            "        </ExtendedData>",
            "        <LineString>",
            f"          <coordinates>{coordinates}</coordinates>",
            "        </LineString>",
            "      </Placemark>",
        ]
    lines += ["    </Folder>", "  </Document>", "</kml>", ""]
    return "\n".join(lines)


def derive_manifest(manifest: dict) -> dict:
    result = copy.deepcopy(manifest)
    if any(source["id"] == BRIDGES_SOURCE for source in result["sources"]):
        raise ValueError("manifest already has a bridges source")
    result["sources"].append({
        "id": BRIDGES_SOURCE,
        "kind": "kml",
        "path": BRIDGES_KML,
        "role": "vector",
        "label": "IGN BD TOPO road troncons above ground level crossing the pinned water surfaces, as straight two-point spans",
        "attribution": "IGN, Licence Ouverte 2.0",
    })
    return result


def write_json(path: Path, value) -> None:
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(value, handle, ensure_ascii=False, indent=2)
        handle.write("\n")


def link_or_copy(source: Path, destination: Path) -> None:
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def build(out: Path) -> None:
    if out.exists() and any(out.iterdir()):
        raise FileExistsError(f"refusing to write into non-empty {out}")
    manifest_path = V3 / V3_MANIFEST
    pins = [(manifest_path, V3_MANIFEST_SHA256), (V3 / TEXTURES[0], TEXTURES[1]), (ROAD_PAGE, ROAD_PAGE_SHA256)]
    pins += [(V3 / relative, expected) for relative, expected in PREPARED]
    for path, expected in pins:
        if sha256_file(path) != expected:
            raise ValueError(f"pin mismatch: {path}")

    rows = inventory(json.loads(ROAD_PAGE.read_text(encoding="utf-8")), read_water(V3 / "prepared/sedan-proof-water.kml"))
    selected = select(rows)

    (out / "prepared").mkdir(parents=True)
    for relative, _ in PREPARED:
        link_or_copy(V3 / relative, out / relative)
    (out / BRIDGES_KML).write_text(bridges_kml(selected), encoding="utf-8")
    write_json(out / "manifest-bridges.json", derive_manifest(json.loads(manifest_path.read_text(encoding="utf-8"))))
    link_or_copy(V3 / TEXTURES[0], out / TEXTURES[0])
    write_json(out / "bridge-inventory.json", {
        "source": {"path": str(ROAD_PAGE), "sha256": ROAD_PAGE_SHA256},
        "selection": f"position_par_rapport_au_sol = {ABOVE_GROUND}; must cross water; chord deviation <= {MAX_CHORD_DEVIATION_M} m",
        "troncons": rows,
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
    args = parser.parse_args(argv)
    try:
        build(args.out)
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
