#!/usr/bin/env python3
"""Derived inputs for Sedan native road widths (r6-g4, WP1156).

Builds on the pinned r6-g3 sidewalk inputs (inputs-v2: paved-area overlays, clipped native
roads, sidewalks). Every paved TwoLaneDarkDotted troncon gets a roadWidthScale attribute that
the package --road-width-scale-attribute opt-in carries to the engine, which scales the template
width and keeps its texture. DirtPath1 troncons keep the template width.

Width rule, per paved troncon: the BD TOPO carriageway width (largeur_de_chaussee) when it is
positive; else nombre_de_voies x LANE_WIDTH_M; else NATURE_DEFAULT_WIDTH_M. The width selects
one of three bands, and the band target width (not the raw width) is rendered: the engine joins
bends and crossings only between segments of the same template instance, so one scale per band
keeps most junctions joined. Scales are relative to the template's rendered width
(RoadWidth x RoadWidthInTexture from the installed Roads.ini, legacy game units), so they stay
valid when the runtime reads template widths in metres.

Sidewalks are re-derived with sedan_sidewalks_inputs at the drawn (RoadWidth x RoadWidthInTexture)
scaled road half width plus the drawn sidewalk half width, so sidewalk and road edges meet; side
selection and clipping rules are unchanged.

Writes:
  prepared/sedan-native-roads-widths.kml      clipped roads plus roadWidthScale/roadWidthMeters/
                                              roadWidthBand/roadWidthSource on paved troncons
  prepared/sedan-native-sidewalks-widths.kml  sidewalks at the scaled offsets
  manifest-widths-off.json                    the r6-g3 sidewalks manifest, unchanged
  manifest-widths-on.json                     roads and sidewalks sources point at the new KMLs
  road-widths.json                            mapping table, per-road widths, counts, junctions
  sidewalk-inventory.json, output-manifest.json

Writes only under --out and refuses an existing non-empty directory.
"""

from __future__ import annotations

import argparse
import copy
import json
import math
import sys
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from dataclasses import dataclass
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sedan_sidewalks_inputs as sidewalks  # noqa: E402
from sedan_roads_inputs import link_or_copy, sha256_file, write_json  # noqa: E402
from sedan_sidewalk_geometry import _inside_ring as inside_ring  # noqa: E402

G3 = Path("/mnt/pit2/panopticon/geo-proof/r6-g3-sidewalks-v1/inputs-v2")
G3_OUTPUT_MANIFEST_SHA256 = "7339663f0b893e9b41f77c03dd72a2dfefd741ae4a40352edee714eca72f8430"
G3_MANIFEST = "manifest-sidewalks.json"
G3_TEXTURES = "textures-paved.json"
G3_ROADS = "prepared/sedan-native-roads-clipped.kml"
G3_SIDEWALKS = "prepared/sedan-native-sidewalks.kml"
ROADS_SOURCE = "sedan-proof-roads"
WIDTH_ROADS_KML = "prepared/sedan-native-roads-widths.kml"
WIDTH_SIDEWALKS_KML = "prepared/sedan-native-sidewalks-widths.kml"
MANIFEST_OFF = "manifest-widths-off.json"
MANIFEST_ON = "manifest-widths-on.json"
RECEIPT = "road-widths.json"
KML_NS = "http://www.opengis.net/kml/2.2"
TEMPLATE_ATTRIBUTE = "roadTemplate"
WIDTH_SCALE_ATTRIBUTE = sidewalks.WIDTH_SCALE_ATTRIBUTE
PAVED_TEMPLATE = "TwoLaneDarkDotted"
METERS_PER_GAME_UNIT = 0.3048
# Installed Roads.ini, Road TwoLaneDarkDotted: RoadWidth 35.0, RoadWidthInTexture 0.9 (legacy units).
PAVED_ROAD_WIDTH_UNITS = 35.0
PAVED_ROAD_WIDTH_IN_TEXTURE = 0.9
BASE_RENDERED_WIDTH_M = PAVED_ROAD_WIDTH_UNITS * PAVED_ROAD_WIDTH_IN_TEXTURE * METERS_PER_GAME_UNIT
LANE_WIDTH_M = 3.0
NATURE_DEFAULT_WIDTH_M = 4.0
SCALE_DIGITS = 4
ROAD_WIDTH_IN_TEXTURE = {PAVED_TEMPLATE: PAVED_ROAD_WIDTH_IN_TEXTURE, "DirtPath1": 0.95}
SQUARES_KML = "prepared/sedan-proof-pedestrian.kml"
COVERAGE_STEP_M = 0.5
# A square counts as ribbon-covered when road ribbons cover more than this share of its area.
RIBBON_COVERED_SHARE = 0.5


@dataclass(frozen=True)
class Band:
    name: str
    upper_m: float
    target_m: float

    @property
    def scale_text(self) -> str:
        return f"{self.target_m / BASE_RENDERED_WIDTH_M:.{SCALE_DIGITS}f}"


BANDS = (
    Band("narrow", 4.5, 4.0),
    Band("medium", 7.0, 5.5),
    Band("wide", math.inf, 10.5),
)


def road_width(data: dict) -> tuple[float, str]:
    """Carriageway width in metres and its source for one BD TOPO troncon."""
    recorded = _positive(data.get("largeur_de_chaussee"))
    if recorded is not None:
        return recorded, "recorded"
    lanes = _positive(data.get("nombre_de_voies"))
    if lanes is not None:
        return lanes * LANE_WIDTH_M, "lanes"
    return NATURE_DEFAULT_WIDTH_M, "nature-default"


def _positive(text) -> float | None:
    if text is None or str(text).strip() == "":
        return None
    value = float(text)
    return value if math.isfinite(value) and value > 0 else None


def width_band(width_m: float) -> Band:
    if not math.isfinite(width_m) or width_m <= 0:
        raise ValueError(f"invalid road width {width_m}")
    return next(band for band in BANDS if width_m <= band.upper_m)


def junction_stats(roads: list[tuple[str, list]]) -> dict:
    """Shared endpoints of two or more roads; joined when every road there has the same band."""
    bands_at = defaultdict(list)
    for band, points in roads:
        for end in (tuple(points[0]), tuple(points[-1])):
            bands_at[end].append(band)
    shared = [bands for bands in bands_at.values() if len(bands) >= 2]
    joined = sum(1 for bands in shared if len(set(bands)) == 1)
    return {"junctions": len(shared), "joined": joined, "mixed": len(shared) - joined}


def _coordinates(placemark, ns) -> list[tuple[str, str]]:
    texts = [node.text or "" for node in placemark.iterfind(".//k:LineString/k:coordinates", ns)]
    if len(texts) != 1:
        raise ValueError(f"expected one LineString for {placemark.get('id')}")
    return [tuple(token.split(",")[:2]) for token in texts[0].split()]


def annotate_roads(kml_text: str) -> tuple[str, list[dict]]:
    """Adds the width attributes to paved placemarks; returns the KML and one record per troncon."""
    ET.register_namespace("", KML_NS)
    root = ET.fromstring(kml_text)
    ns = {"k": KML_NS}
    records = []
    for placemark in root.iter(f"{{{KML_NS}}}Placemark"):
        data = {item.get("name"): item.findtext("k:value", default="", namespaces=ns)
                for item in placemark.iterfind("k:ExtendedData/k:Data", ns)}
        if WIDTH_SCALE_ATTRIBUTE in data:
            raise ValueError(f"{placemark.get('id')} already carries {WIDTH_SCALE_ATTRIBUTE}")
        template = data.get(TEMPLATE_ATTRIBUTE)
        coordinates = _coordinates(placemark, ns)
        record = {"cleabs": placemark.get("id"), "nature": data.get("nature", ""), "template": template,
                  "recordedWidthMeters": data.get("largeur_de_chaussee") or None,
                  "lanes": data.get("nombre_de_voies") or None, "ends": [coordinates[0], coordinates[-1]],
                  "lengthMeters": _length_m(coordinates)}
        if template == PAVED_TEMPLATE:
            width, source = road_width(data)
            band = width_band(width)
            record.update({"widthMeters": width, "widthSource": source, "band": band.name,
                           "renderedWidthMeters": round(BASE_RENDERED_WIDTH_M * float(band.scale_text), 4),
                           "scale": band.scale_text})
            extended = placemark.find("k:ExtendedData", ns)
            for name, value in ((WIDTH_SCALE_ATTRIBUTE, band.scale_text), ("roadWidthMeters", f"{width:g}"),
                                ("roadWidthBand", band.name), ("roadWidthSource", source)):
                element = ET.SubElement(extended, f"{{{KML_NS}}}Data", {"name": name})
                ET.SubElement(element, f"{{{KML_NS}}}value").text = value
        records.append(record)
    ET.indent(root, space="  ")
    return '<?xml version="1.0" encoding="UTF-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n", records


def _length_m(coordinates) -> float:
    points = [sidewalks.to_utm(float(lon), float(lat)) for lon, lat in coordinates]
    return sum(math.hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(points, points[1:]))


def derive_on_manifest(base: dict) -> dict:
    manifest = copy.deepcopy(base)
    paths = {source["id"]: source for source in manifest["sources"]}
    for source_id, expected, replacement, note in (
            (ROADS_SOURCE, G3_ROADS, WIDTH_ROADS_KML,
             f"width derivative: {WIDTH_SCALE_ATTRIBUTE} per paved troncon from the BD TOPO carriageway width (WP1156)"),
            (sidewalks.SIDEWALKS_SOURCE, G3_SIDEWALKS, WIDTH_SIDEWALKS_KML,
             "re-derived at the scaled road half widths (WP1156)")):
        source = paths[source_id]
        if source["path"] != expected:
            raise ValueError(f"{source_id} path is {source['path']}, expected {expected}")
        source["path"] = replacement
        source["label"] = f"{source.get('label', '')}; {note}".lstrip("; ")
    return manifest


def verify_pins() -> dict[str, str]:
    output_manifest = G3 / "output-manifest.json"
    if sha256_file(output_manifest) != G3_OUTPUT_MANIFEST_SHA256:
        raise ValueError(f"pin mismatch: {output_manifest}")
    files = json.loads(output_manifest.read_text(encoding="utf-8"))["files"]
    for relative, expected in files.items():
        if sha256_file(G3 / relative) != expected:
            raise ValueError(f"pin mismatch: {G3 / relative}")
    return files


def counts(records: list[dict]) -> dict:
    paved = [row for row in records if row["template"] == PAVED_TEMPLATE]
    by_band = {}
    for band in BANDS:
        mine = [row for row in paved if row["band"] == band.name]
        by_band[band.name] = {"roads": len(mine), "lengthMeters": round(sum(row["lengthMeters"] for row in mine), 3)}
    by_template = Counter(row["template"] for row in records)
    return {
        "roads": len(records),
        "byTemplate": dict(sorted(by_template.items())),
        "pavedByBand": by_band,
        "widthSource": dict(sorted(Counter(row["widthSource"] for row in paved).items())),
        "missingRecordedWidth": sum(1 for row in paved if row["widthSource"] != "recorded"),
        "junctions": junction_stats([(row.get("band", row["template"]), row["ends"]) for row in records]),
        "pavedJunctionsBefore": junction_stats([(row["template"], row["ends"]) for row in paved]),
        "pavedJunctionsAfter": junction_stats([(row["band"], row["ends"]) for row in paved]),
    }


def ribbon_coverage(points: np.ndarray, ribbons: list[tuple[np.ndarray, np.ndarray, float]]) -> float:
    """Share of the sample points within a ribbon's rendered half width of its centreline segment."""
    if len(points) == 0:
        return 0.0
    hit = np.zeros(len(points), dtype=bool)
    for start, end, half_width in ribbons:
        along = end - start
        length_squared = float(along @ along)
        t = np.zeros(len(points)) if length_squared == 0 else np.clip(((points - start) @ along) / length_squared, 0, 1)
        hit |= np.hypot(*(points - (start + t[:, None] * along)).T) <= half_width
    return float(hit.mean())


def road_ribbons(roads, scaled: bool) -> list[tuple[np.ndarray, np.ndarray, float]]:
    """Rendered road ribbons in UTM metres: template RoadWidth x RoadWidthInTexture, optionally width-scaled."""
    ribbons = []
    for road in roads:
        scale = road.width_scale if scaled and road.width_scale is not None else 1.0
        half = sidewalks.TEMPLATE_WIDTH_UNITS[road.template] * scale * ROAD_WIDTH_IN_TEXTURE[road.template] \
            * METERS_PER_GAME_UNIT / 2
        points = sidewalks.dedupe(road.points)
        ribbons.extend((start, end, half) for start, end in zip(points[:-1], points[1:]))
    return ribbons


def square_coverage(roads, squares_kml: Path) -> list[dict]:
    """Road ribbon cover of each pedestrian square, template widths versus scaled widths."""
    root = ET.fromstring(squares_kml.read_text(encoding="utf-8"))
    ns = {"k": KML_NS}
    before, after = road_ribbons(roads, scaled=False), road_ribbons(roads, scaled=True)
    rows = []
    for placemark in root.iter(f"{{{KML_NS}}}Placemark"):
        ring = sidewalks.parse_coordinates(placemark.findtext(".//k:outerBoundaryIs/k:LinearRing/k:coordinates", namespaces=ns))
        xs = np.arange(ring[:, 0].min(), ring[:, 0].max(), COVERAGE_STEP_M)
        ys = np.arange(ring[:, 1].min(), ring[:, 1].max(), COVERAGE_STEP_M)
        grid = np.stack(np.meshgrid(xs, ys), axis=-1).reshape(-1, 2)
        inside = grid[inside_ring(grid, ring)]
        rows.append({"id": placemark.get("id"), "samples": int(len(inside)),
                     "coveredBefore": round(ribbon_coverage(inside, before), 4),
                     "coveredAfter": round(ribbon_coverage(inside, after), 4)})
    return rows


def build_sidewalks(out: Path) -> tuple[str, dict]:
    roads = sidewalks.load_roads(out / WIDTH_ROADS_KML)
    buildings = sidewalks.load_polygons(G3 / sidewalks.G2_BUILDINGS)
    water = sidewalks.load_polygons(G3 / sidewalks.G2_WATER)
    bridges = sidewalks.load_lines(G3 / sidewalks.G2_BRIDGES)
    paved = sidewalks.load_polygons(G3 / sidewalks.G2_PARKING) + sidewalks.load_polygons(G3 / sidewalks.G2_PEDESTRIAN)
    tagged, footways = sidewalks.load_osm(G3 / sidewalks.OSM_FILE)
    ctx = sidewalks.SideContext.build(tagged, footways, buildings)
    blockers = sidewalks.build_blockers(roads, buildings, water, bridges, paved)
    records, polylines, total = sidewalks.derive_all(roads, ctx, blockers)
    sidewalks.check_ledger(total)
    items = [{"id": polyline["id"], "points": polyline["points"]} for polyline in polylines]
    sidewalks.validate_emitted(items, sidewalks.build_blockers(roads, buildings, water, bridges, paved,
                                                               delta=-sidewalks.VALIDATION_DELTA_M))
    for polyline in polylines:
        sidewalks.check_round_trip(polyline["points"])
    inventory = {
        "generated": sidewalks.now_iso(),
        "sources": {"derivedFrom": {"sidewalksOutputManifestSha256": G3_OUTPUT_MANIFEST_SHA256}},
        "rules": sidewalks.rules_record() | {"widthScaleAttribute": WIDTH_SCALE_ATTRIBUTE,
                                             "offsetRule": "(RoadWidth x roadWidthScale x RoadWidthInTexture + Sidewalk RoadWidth x RoadWidthInTexture) / 2"},
        "counts": sidewalks.rounded(sidewalks.counts_record(records, total, polylines)),
        "roads": sidewalks.rounded(records),
        "polylines": [{"id": polyline["id"], "cleabs": polyline["cleabs"], "side": polyline["side"],
                       "sidewalkSource": polyline["sidewalkSource"], "source": polyline["source"],
                       "lengthMeters": round(polyline["lengthMeters"], sidewalks.ACCOUNTING_DIGITS),
                       "points": [[round(float(x), 4), round(float(y), 4)] for x, y in polyline["points"]]}
                      for polyline in polylines],
    }
    return sidewalks.sidewalk_kml(polylines), inventory


def build(out: Path) -> str:
    if out.exists() and any(out.iterdir()):
        raise FileExistsError(f"refusing to write into non-empty {out}")
    files = verify_pins()
    (out / "prepared").mkdir(parents=True, exist_ok=True)
    (out / "raw").mkdir(exist_ok=True)
    for relative in [name for name in files if name.startswith(("prepared/", "raw/"))] + [G3_TEXTURES]:
        link_or_copy(G3 / relative, out / relative)
    link_or_copy(G3 / G3_MANIFEST, out / MANIFEST_OFF)

    kml, records = annotate_roads((G3 / G3_ROADS).read_text(encoding="utf-8"))
    (out / WIDTH_ROADS_KML).write_text(kml, encoding="utf-8")
    sidewalk_kml, inventory = build_sidewalks(out)
    (out / WIDTH_SIDEWALKS_KML).write_text(sidewalk_kml, encoding="utf-8")
    write_json(out / sidewalks.INVENTORY, inventory)
    write_json(out / MANIFEST_ON, derive_on_manifest(json.loads((G3 / G3_MANIFEST).read_text(encoding="utf-8"))))

    summary = counts(records)
    squares = square_coverage(sidewalks.load_roads(out / WIDTH_ROADS_KML), G3 / SQUARES_KML)
    summary["squares"] = {
        "ribbonCoveredShare": RIBBON_COVERED_SHARE,
        "ribbonCoveredBefore": sum(1 for row in squares if row["coveredBefore"] > RIBBON_COVERED_SHARE),
        "ribbonCoveredAfter": sum(1 for row in squares if row["coveredAfter"] > RIBBON_COVERED_SHARE),
        "bySquare": squares,
    }
    write_json(out / RECEIPT, {
        "rules": {
            "widthScaleAttribute": WIDTH_SCALE_ATTRIBUTE,
            "pavedTemplate": PAVED_TEMPLATE,
            "pavedTemplateRoadsIni": {"RoadWidth": PAVED_ROAD_WIDTH_UNITS, "RoadWidthInTexture": PAVED_ROAD_WIDTH_IN_TEXTURE},
            "baseRenderedWidthMeters": round(BASE_RENDERED_WIDTH_M, 4),
            "widthSourceOrder": ["recorded: largeur_de_chaussee > 0",
                                 f"lanes: nombre_de_voies x {LANE_WIDTH_M} m",
                                 f"nature-default: {NATURE_DEFAULT_WIDTH_M} m"],
            "bands": [{"name": band.name, "upperMeters": None if math.isinf(band.upper_m) else band.upper_m,
                       "targetMeters": band.target_m, "scale": band.scale_text,
                       "renderedWidthMeters": round(BASE_RENDERED_WIDTH_M * float(band.scale_text), 4)}
                      for band in BANDS],
            "unscaledTemplates": "DirtPath1 keeps its installed width",
        },
        "counts": summary,
        "troncons": [{key: value for key, value in row.items() if key != "ends"} for row in records],
    })

    written = sorted(path.relative_to(out).as_posix() for path in out.rglob("*")
                     if path.is_file() and path.name != "output-manifest.json")
    write_json(out / "output-manifest.json", {
        "derivedFrom": {"sidewalksOutputManifestSha256": G3_OUTPUT_MANIFEST_SHA256},
        "files": {name: sha256_file(out / name) for name in written},
        "manifestExcludesItself": True,
    })
    bands = ", ".join(f"{name} {value['roads']}" for name, value in summary["pavedByBand"].items())
    emitted = inventory["counts"]["emitted"]
    return (f"paved roads by band: {bands}; junctions {summary['pavedJunctionsAfter']}; ribbon-covered squares "
            f"{summary['squares']['ribbonCoveredBefore']} -> {summary['squares']['ribbonCoveredAfter']}; sidewalks "
            f"{emitted['polylines']} polylines, {emitted['segments']} segments, {emitted['lengthMeters']:.3f} m")


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args(argv)
    try:
        print(build(args.out))
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
