#!/usr/bin/env python3
"""Individual tree crown detection for the Sedan R5 extent (WP1075).

Runs the pretrained DeepForest tree detector over the pinned 20 cm IGN BD ORTHO
mosaic and turns its crown boxes into a deduplicated, georeferenced point set of
estimated tree positions (crown centres, not surveyed trunks).

Stages:
  detect   DeepForest inference over the whole ortho; writes candidates.csv.
           Requires the DeepForest venv (torch, deepforest, rasterio).
  points   Pure post-processing of candidates.csv: georeference, greenness
           filter, extent clip, woodland-interior exclusion, deduplication,
           roadside/building/hedge/woodland-edge flags and stable IDs.
  review   Fixed review tiles with numbered candidates and the full-extent overlay.

Forest interiors (BD TOPO Bois / Foret zones eroded by WOODLAND_EDGE_M) are kept
out of the individual-tree pass; dense woodland generation is separate work.
Roadside detections are flagged, never rejected for overlapping a road.

Writes only under --out and refuses an existing non-empty directory.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import math
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sedan_bridges_inputs import to_utm  # noqa: E402

PINNED = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v3/prepared")
ORTHO = (PINNED / "sedan-ortho-32631.tif", "c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288")
EXTENT = (PINNED / "sedan-extent.kml", "cfa7beaec9bbf89339093cf6ce2933f8306dcc8a723cf0e6854cf1f568418102")
BUILDINGS = (PINNED / "sedan-proof-buildings.kml", "a4d278db93662b0b17fb1a68b687fb382b71529bdecd7e073c6906412f66a3e4")
ROADS = (PINNED / "sedan-proof-roads.kml", "0f57146b9b5b1e7279416143e5f9c43fbc555f9b7141388cf0c3a6a1e6382828")
VEGETATION_URL = (
    "https://data.geopf.fr/wfs/ows?SERVICE=WFS&VERSION=2.0.0&REQUEST=GetFeature"
    "&TYPENAMES=BDTOPO_V3:zone_de_vegetation&OUTPUTFORMAT=application/json"
    "&SRSNAME=EPSG:32631&BBOX=639837,5506763,640998,5507944,EPSG:32631&COUNT=1000"
)
VEGETATION_SHA256 = "867dffde26377b71e307830e001003318bcc58ce3f2c9a5eaf096d5499f8343e"

MODEL = "weecology/deepforest-tree"
MODEL_REVISION = "cc21436bc5d572dde8ff5f93c1e71a32f563cace"
PATCH_SIZE = 400
PATCH_OVERLAP = 0.25
IOU_THRESHOLD = 0.15
SCORE_FLOOR = 0.10

# Native 0.2 m finds large crowns; the 2x pass (the detector's 10 cm training GSD) finds small
# street and garden trees but splits large crowns, so its centres inside an accepted native
# crown box are dropped.
SCALES = (1, 2)

# Reviewed operating point; see the review receipt for the precision/recall table.
SCORE_THRESHOLDS = {1: 0.25, 2: 0.25}
MIN_EXCESS_GREEN = 0.05
# Smaller 2x boxes are mostly fragments of one large crown; shrubs below this are out of scope.
MIN_CROWN_DIAMETER_M = 2.0
DEDUPE_DISTANCE_M = 1.5
WOODLAND_NATURES = ("Bois", "Forêt fermée de feuillus", "Forêt fermée de conifères", "Forêt fermée mixte")
HEDGE_NATURE = "Haie"
WOODLAND_EDGE_M = 5.0
ROAD_DEFAULT_WIDTH_M = 4.0
ROAD_WIDTH_ATTRIBUTE = "largeur_de_chaussee"

REVIEW_CELL_M = 100.0
REVIEW_TILE_M = 50.0
# Chosen from the plain ortho overview before any detection was run: (column, row) of the
# 100 m grid anchored at the ortho's upper-left corner, with the land-use reason. Each review
# tile is the central REVIEW_TILE_M square of its cell.
REVIEW_TILES = (
    (10, 3, "suburban gardens"),
    (6, 1, "gardens and detached houses"),
    (1, 8, "tree-lined avenue rows"),
    (8, 9, "roadside and plaza trees"),
    (4, 6, "dense roofs and shadows (confounders)"),
    (5, 11, "town park"),
    (2, 7, "riverbank"),
    (9, 5, "woodland edge and gardens"),
)

Ring = list[tuple[float, float]]

# Uniform-grid cell sizes for the candidate filters; the final decisions always come from the
# exact functions, so these only trade memory for fewer exact checks and never change a result.
CLASSIFY_CELL_M = 25.0
MERGE_CELL_PX = 64.0
# Padding added when registering indexed boxes so a quotient rounding at a cell border cannot
# exclude a true hit; it can only add candidates.
BOX_PAD_M = 1e-6
_EMPTY_CELLS: tuple = ()


@dataclass
class Polygon:
    outer: Ring
    holes: list[Ring] = field(default_factory=list)
    attributes: dict[str, str] = field(default_factory=dict)

    def bbox(self) -> tuple[float, float, float, float]:
        xs = [p[0] for p in self.outer]
        ys = [p[1] for p in self.outer]
        return min(xs), min(ys), max(xs), max(ys)


@dataclass
class Line:
    points: Ring
    half_width: float
    feature_id: str


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def point_in_ring(x: float, y: float, ring: Ring) -> bool:
    inside = False
    j = len(ring) - 1
    for i in range(len(ring)):
        xi, yi = ring[i]
        xj, yj = ring[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / (yj - yi) + xi:
            inside = not inside
        j = i
    return inside


def point_in_polygon(x: float, y: float, polygon: Polygon) -> bool:
    return point_in_ring(x, y, polygon.outer) and not any(point_in_ring(x, y, h) for h in polygon.holes)


def segment_distance(x: float, y: float, a: tuple[float, float], b: tuple[float, float]) -> float:
    dx = b[0] - a[0]
    dy = b[1] - a[1]
    length2 = dx * dx + dy * dy
    t = 0.0 if length2 == 0 else max(0.0, min(1.0, ((x - a[0]) * dx + (y - a[1]) * dy) / length2))
    return math.hypot(x - (a[0] + t * dx), y - (a[1] + t * dy))


def boundary_distance(x: float, y: float, polygon: Polygon) -> float:
    best = math.inf
    for ring in [polygon.outer, *polygon.holes]:
        for i in range(len(ring) - 1):
            best = min(best, segment_distance(x, y, ring[i], ring[i + 1]))
    return best


def line_distance(x: float, y: float, line: Line) -> float:
    return min(segment_distance(x, y, line.points[i], line.points[i + 1]) for i in range(len(line.points) - 1))


def excess_green(r: float, g: float, b: float) -> float:
    """Normalised excess-green index 2g - r - b on chromatic coordinates."""
    total = r + g + b
    if total <= 0:
        return 0.0
    return (2 * g - r - b) / total


def stable_id(easting: float, northing: float) -> str:
    """Identity from the crown centre on a 0.2 m (one ortho pixel) lattice."""
    return f"sedan-tree-E{round(easting * 5):08d}-N{round(northing * 5):08d}"


class BoxIndex:
    """Uniform grid of feature bounding boxes used only as a conservative candidate filter.

    Every feature is registered in each cell its padded bbox overlaps, so a query point always
    finds every feature that could contain or reach it by looking at its own cell alone.
    """

    def __init__(self, cell: float):
        self.cell = cell
        self.cells: dict[tuple[int, int], list] = {}

    def add(self, x0: float, y0: float, x1: float, y1: float, item) -> None:
        cell = self.cell
        for cx in range(math.floor((x0 - BOX_PAD_M) / cell), math.floor((x1 + BOX_PAD_M) / cell) + 1):
            for cy in range(math.floor((y0 - BOX_PAD_M) / cell), math.floor((y1 + BOX_PAD_M) / cell) + 1):
                self.cells.setdefault((cx, cy), []).append(item)

    def candidates(self, x: float, y: float) -> tuple:
        return self.cells.get((math.floor(x / self.cell), math.floor(y / self.cell)), _EMPTY_CELLS)


@dataclass
class ClassifyIndex:
    extent: Polygon
    woodland: BoxIndex
    hedges: BoxIndex
    buildings: BoxIndex
    roads: BoxIndex


def build_classify_index(extent: Polygon, woodland: list[Polygon], hedges: list[Polygon],
                         buildings: list[Polygon], roads: list[Line]) -> ClassifyIndex:
    """Index each feature category once per run; classification stays exact per point."""
    def boxes(items: list[Polygon]) -> BoxIndex:
        index = BoxIndex(CLASSIFY_CELL_M)
        for polygon in items:
            index.add(*polygon.bbox(), polygon)
        return index

    road_index = BoxIndex(CLASSIFY_CELL_M)
    for line in roads:
        xs = [p[0] for p in line.points]
        ys = [p[1] for p in line.points]
        width = line.half_width
        road_index.add(min(xs) - width, min(ys) - width, max(xs) + width, max(ys) + width, line)
    return ClassifyIndex(extent, boxes(woodland), boxes(hedges), boxes(buildings), road_index)


def merge_scales(points: list[dict]) -> tuple[list[dict], list[dict]]:
    """Keep native crowns; keep 2x crowns whose centre lies outside every native crown box."""
    native = [p for p in points if p["scale"] == 1]
    kept = list(native)
    dropped = []
    index = BoxIndex(MERGE_CELL_PX)
    for n in native:
        x0, y0, x1, y1 = n["box"]
        index.add(x0, y0, x1, y1, n)
    for point in points:
        if point["scale"] == 1:
            continue
        px, py = point["pixel"]
        if any(n["box"][0] <= px <= n["box"][2] and n["box"][1] <= py <= n["box"][3] for n in index.candidates(px, py)):
            dropped.append(point)
        else:
            kept.append(point)
    return kept, dropped


def dedupe(points: list[dict], distance: float) -> tuple[list[dict], list[dict]]:
    """Greedy highest-score-first suppression of centres closer than distance."""
    ordered = sorted(points, key=lambda p: (-p["score"], p["easting"], p["northing"]))
    kept: list[dict] = []
    dropped: list[dict] = []
    grid: dict[tuple[int, int], list[dict]] = {}
    for point in ordered:
        suppressed = False
        if distance > 0:
            x = point["easting"]
            y = point["northing"]
            lo_x = math.floor((x - distance) / distance - BOX_PAD_M)
            hi_x = math.floor((x + distance) / distance + BOX_PAD_M)
            lo_y = math.floor((y - distance) / distance - BOX_PAD_M)
            hi_y = math.floor((y + distance) / distance + BOX_PAD_M)
            for cx in range(lo_x, hi_x + 1):
                for cy in range(lo_y, hi_y + 1):
                    if any(math.hypot(x - k["easting"], y - k["northing"]) < distance
                           for k in grid.get((cx, cy), _EMPTY_CELLS)):
                        suppressed = True
                        break
                if suppressed:
                    break
            if suppressed:
                dropped.append(point)
            else:
                kept.append(point)
                grid.setdefault((math.floor(x / distance), math.floor(y / distance)), []).append(point)
        else:
            # distance <= 0 can never satisfy the strict < test, so nothing is suppressed.
            kept.append(point)
    return kept, dropped


def classify_indexed(
    point: dict,
    index: ClassifyIndex,
    score_thresholds: dict[int, float] = SCORE_THRESHOLDS,
    min_excess_green: float = MIN_EXCESS_GREEN,
) -> tuple[str | None, list[str]]:
    """classify() against a prebuilt ClassifyIndex; identical decisions and flag order."""
    x = point["easting"]
    y = point["northing"]
    if point["score"] < score_thresholds[point["scale"]]:
        return "below-threshold", []
    if point["excess_green"] < min_excess_green:
        return "not-green", []
    if point["crown_diameter_m"] < MIN_CROWN_DIAMETER_M:
        return "crown-too-small", []
    if not point_in_polygon(x, y, index.extent):
        return "outside-extent", []
    flags: list[str] = []
    for zone in index.woodland.candidates(x, y):
        if point_in_polygon(x, y, zone):
            if boundary_distance(x, y, zone) >= WOODLAND_EDGE_M:
                return "woodland-interior", []
            flags.append("woodland-edge")
            break
    if any(point_in_polygon(x, y, h) for h in index.hedges.candidates(x, y)):
        flags.append("hedge")
    if any(point_in_polygon(x, y, b) for b in index.buildings.candidates(x, y)):
        flags.append("over-building")
    if any(line_distance(x, y, r) <= r.half_width for r in index.roads.candidates(x, y)):
        flags.append("roadside-ambiguous")
    return None, flags


def classify(
    point: dict,
    extent: Polygon,
    woodland: list[Polygon],
    hedges: list[Polygon],
    buildings: list[Polygon],
    roads: list[Line],
    score_thresholds: dict[int, float] = SCORE_THRESHOLDS,
    min_excess_green: float = MIN_EXCESS_GREEN,
) -> tuple[str | None, list[str]]:
    """Return (rejection reason or None, flags) for one georeferenced candidate."""
    return classify_indexed(point, build_classify_index(extent, woodland, hedges, buildings, roads),
                            score_thresholds, min_excess_green)


def parse_kml_coordinates(text: str) -> Ring:
    ring: Ring = []
    for token in text.split():
        parts = token.split(",")
        ring.append(to_utm(float(parts[0]), float(parts[1])))
    return ring


def read_kml_polygons(path: Path) -> list[Polygon]:
    text = path.read_text(encoding="utf-8")
    polygons: list[Polygon] = []
    for placemark in re.findall(r"<Placemark\b.*?</Placemark>", text, flags=re.S):
        attributes = dict(re.findall(r'<SimpleData name="([^"]+)">([^<]*)</SimpleData>', placemark))
        for body in re.findall(r"<Polygon>(.*?)</Polygon>", placemark, flags=re.S):
            outer = re.search(r"<outerBoundaryIs>.*?<coordinates>(.*?)</coordinates>", body, flags=re.S)
            holes = re.findall(r"<innerBoundaryIs>.*?<coordinates>(.*?)</coordinates>", body, flags=re.S)
            polygons.append(Polygon(parse_kml_coordinates(outer.group(1)), [parse_kml_coordinates(h) for h in holes], attributes))
    return polygons


def read_kml_lines(path: Path) -> list[Line]:
    text = path.read_text(encoding="utf-8")
    lines: list[Line] = []
    for placemark in re.findall(r"<Placemark\b.*?</Placemark>", text, flags=re.S):
        attributes = dict(re.findall(r'<SimpleData name="([^"]+)">([^<]*)</SimpleData>', placemark))
        name = re.search(r"<name>([^<]*)</name>", placemark)
        try:
            width = float(attributes.get(ROAD_WIDTH_ATTRIBUTE) or ROAD_DEFAULT_WIDTH_M)
        except ValueError:
            width = ROAD_DEFAULT_WIDTH_M
        if width <= 0:
            width = ROAD_DEFAULT_WIDTH_M
        for coordinates in re.findall(r"<LineString>.*?<coordinates>(.*?)</coordinates>", placemark, flags=re.S):
            points = parse_kml_coordinates(coordinates)
            if len(points) >= 2:
                lines.append(Line(points, width / 2, attributes.get("cleabs") or (name.group(1) if name else "")))
    return lines


def read_vegetation(path: Path) -> tuple[list[Polygon], list[Polygon]]:
    data = json.loads(path.read_text(encoding="utf-8"))
    woodland: list[Polygon] = []
    hedges: list[Polygon] = []
    for feature in data["features"]:
        nature = feature["properties"].get("nature")
        geometry = feature["geometry"]
        parts = geometry["coordinates"] if geometry["type"] == "MultiPolygon" else [geometry["coordinates"]]
        for part in parts:
            polygon = Polygon(
                [tuple(p[:2]) for p in part[0]],
                [[tuple(p[:2]) for p in h] for h in part[1:]],
                {"cleabs": feature["properties"].get("cleabs", ""), "nature": nature or ""},
            )
            if nature in WOODLAND_NATURES:
                woodland.append(polygon)
            elif nature == HEDGE_NATURE:
                hedges.append(polygon)
    return woodland, hedges


def verify_inputs(vegetation: Path) -> dict[str, str]:
    hashes = {}
    for path, expected in (ORTHO, EXTENT, BUILDINGS, ROADS, (vegetation, VEGETATION_SHA256)):
        actual = sha256_file(path)
        if actual != expected:
            raise SystemExit(f"input hash mismatch: {path} {actual} != {expected}")
        hashes[str(path)] = actual
    return hashes


def prepare_out(out: Path) -> None:
    if out.exists() and any(out.iterdir()):
        raise SystemExit(f"refusing non-empty output directory: {out}")
    out.mkdir(parents=True, exist_ok=True)


def run_detect(out: Path) -> None:
    import numpy as np
    import rasterio
    import torch
    from deepforest import __version__ as deepforest_version
    from deepforest import main

    from PIL import Image

    with rasterio.open(ORTHO[0]) as raster:
        image = raster.read([1, 2, 3]).transpose(1, 2, 0)
        transform = tuple(raster.transform)[:6]
        crs = str(raster.crs)
        size = (raster.width, raster.height)
    model = main.deepforest()
    model.load_model(MODEL, revision=MODEL_REVISION)
    model.config["score_thresh"] = SCORE_FLOOR
    model.model.score_thresh = SCORE_FLOOR
    torch.manual_seed(0)
    rows = []
    for scale in SCALES:
        scaled = image if scale == 1 else np.asarray(
            Image.fromarray(image).resize((size[0] * scale, size[1] * scale), Image.BICUBIC))
        frame = model.predict_tile(
            image=scaled.astype("float32"),
            patch_size=PATCH_SIZE,
            patch_overlap=PATCH_OVERLAP,
            iou_threshold=IOU_THRESHOLD,
        )
        del scaled
        for record in frame.itertuples():
            xmin, ymin, xmax, ymax = (float(record.xmin) / scale, float(record.ymin) / scale,
                                      float(record.xmax) / scale, float(record.ymax) / scale)
            x0 = int(xmin + (xmax - xmin) / 4)
            x1 = max(x0 + 1, int(xmax - (xmax - xmin) / 4))
            y0 = int(ymin + (ymax - ymin) / 4)
            y1 = max(y0 + 1, int(ymax - (ymax - ymin) / 4))
            core = image[y0:y1, x0:x1].reshape(-1, 3).astype(np.float64).mean(axis=0)
            rows.append({
                "scale": scale,
                "xmin": round(xmin, 2), "ymin": round(ymin, 2), "xmax": round(xmax, 2), "ymax": round(ymax, 2),
                "score": round(float(record.score), 6),
                "core_r": round(core[0], 2), "core_g": round(core[1], 2), "core_b": round(core[2], 2),
            })
    rows.sort(key=lambda r: (r["scale"], r["ymin"], r["xmin"], -r["score"]))
    with open(out / "candidates.csv", "w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0].keys()))
        writer.writeheader()
        writer.writerows(rows)
    receipt = {
        "ortho": {"path": str(ORTHO[0]), "sha256": ORTHO[1], "crs": crs, "transform": transform, "size": size,
                  "product": "IGN BD ORTHO 20 cm, 2022 campaign (08-2022 tiles), Licence Ouverte 2.0"},
        "model": {"name": MODEL, "revision": MODEL_REVISION, "deepforest": deepforest_version, "torch": torch.__version__,
                  "cuda": torch.cuda.is_available(), "license": "DeepForest package and weecology/deepforest-tree weights: MIT"},
        "inference": {"patchSize": PATCH_SIZE, "patchOverlap": PATCH_OVERLAP, "iouThreshold": IOU_THRESHOLD,
                      "scoreFloor": SCORE_FLOOR, "bands": [1, 2, 3],
                      "scales": {"1": "native 0.2 m", "2": "bicubic 2x upsample to 0.1 m, the detector's training GSD"}},
        "candidates": len(rows),
        "candidatesSha256": sha256_file(out / "candidates.csv"),
    }
    (out / "detect-receipt.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(f"detected {len(rows)} candidates")


def georeference(rows: list[dict], transform: list[float]) -> list[dict]:
    a, b, c, d, e, f = transform
    points = []
    for row in rows:
        px = (float(row["xmin"]) + float(row["xmax"])) / 2
        py = (float(row["ymin"]) + float(row["ymax"])) / 2
        width_m = (float(row["xmax"]) - float(row["xmin"])) * abs(a)
        height_m = (float(row["ymax"]) - float(row["ymin"])) * abs(e)
        points.append({
            "scale": int(row["scale"]),
            "box": (float(row["xmin"]), float(row["ymin"]), float(row["xmax"]), float(row["ymax"])),
            "easting": a * px + b * py + c,
            "northing": d * px + e * py + f,
            "score": float(row["score"]),
            "crown_diameter_m": (width_m + height_m) / 2,
            "excess_green": excess_green(float(row["core_r"]), float(row["core_g"]), float(row["core_b"])),
            "pixel": (px, py),
        })
    return points


def run_points(out: Path, candidates: Path, detect_receipt: Path, vegetation: Path, thresholds: dict[int, float]) -> None:
    receipt = json.loads(detect_receipt.read_text(encoding="utf-8"))
    with open(candidates, newline="", encoding="utf-8") as handle:
        rows = list(csv.DictReader(handle))
    if sha256_file(candidates) != receipt["candidatesSha256"]:
        raise SystemExit("candidates.csv does not match its detect receipt")
    extent = read_kml_polygons(EXTENT[0])[0]
    woodland, hedges = read_vegetation(vegetation)
    buildings = read_kml_polygons(BUILDINGS[0])
    roads = read_kml_lines(ROADS[0])
    points = georeference(rows, receipt["ortho"]["transform"])
    index = build_classify_index(extent, woodland, hedges, buildings, roads)
    accepted: list[dict] = []
    decisions: list[dict] = []
    for point in points:
        reason, flags = classify_indexed(point, index, thresholds)
        point["flags"] = flags
        point["id"] = stable_id(point["easting"], point["northing"])
        if reason is None:
            accepted.append(point)
        else:
            decisions.append({**point, "decision": reason})
    merged, inside_native = merge_scales(accepted)
    decisions.extend({**p, "decision": "inside-native-crown"} for p in inside_native)
    kept, duplicates = dedupe(merged, DEDUPE_DISTANCE_M)
    decisions.extend({**p, "decision": "duplicate"} for p in duplicates)
    decisions.extend({**p, "decision": "accepted"} for p in kept)
    ids = [p["id"] for p in kept]
    if len(ids) != len(set(ids)):
        raise SystemExit("stable tree IDs collide")
    kept.sort(key=lambda p: p["id"])
    features = [{
        "type": "Feature",
        "id": p["id"],
        "geometry": {"type": "Point", "coordinates": [round(p["easting"], 2), round(p["northing"], 2)]},
        "properties": {
            "id": p["id"],
            "confidence": round(p["score"], 4),
            "detectionScale": p["scale"],
            "crownDiameterMeters": round(p["crown_diameter_m"], 2),
            "excessGreen": round(p["excess_green"], 4),
            "flags": p["flags"],
            "position": "estimated crown centre, not a surveyed trunk",
        },
    } for p in kept]
    collection = {
        "type": "FeatureCollection",
        "crs": {"type": "name", "properties": {"name": "urn:ogc:def:crs:EPSG::32631"}},
        "features": features,
    }
    (out / "trees.geojson").write_text(json.dumps(collection, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    with open(out / "decisions.csv", "w", newline="", encoding="utf-8") as handle:
        writer = csv.writer(handle)
        writer.writerow(["id", "decision", "scale", "easting", "northing", "score", "crown_diameter_m", "excess_green", "flags"])
        for p in sorted(decisions, key=lambda p: (p["id"], p["scale"], -p["score"])):
            writer.writerow([p["id"], p["decision"], p["scale"], f"{p['easting']:.2f}", f"{p['northing']:.2f}", f"{p['score']:.6f}",
                             f"{p['crown_diameter_m']:.2f}", f"{p['excess_green']:.4f}", ";".join(p["flags"])])
    counts: dict[str, int] = {}
    for p in decisions:
        counts[p["decision"]] = counts.get(p["decision"], 0) + 1
    flag_counts: dict[str, int] = {}
    for p in kept:
        for flag in p["flags"]:
            flag_counts[flag] = flag_counts.get(flag, 0) + 1
    points_receipt = {
        "inputs": {
            "candidates": {"path": str(candidates), "sha256": receipt["candidatesSha256"]},
            "extent": {"path": str(EXTENT[0]), "sha256": EXTENT[1]},
            "buildings": {"path": str(BUILDINGS[0]), "sha256": BUILDINGS[1], "polygons": len(buildings)},
            "roads": {"path": str(ROADS[0]), "sha256": ROADS[1], "lines": len(roads),
                      "corridor": f"{ROAD_WIDTH_ATTRIBUTE} / 2, default {ROAD_DEFAULT_WIDTH_M} m"},
            "vegetation": {"path": str(vegetation), "sha256": VEGETATION_SHA256, "url": VEGETATION_URL,
                           "product": "IGN BD TOPO V3 zone_de_vegetation, Licence Ouverte 2.0",
                           "woodland": len(woodland), "hedges": len(hedges)},
        },
        "settings": {"minCrownDiameterMeters": MIN_CROWN_DIAMETER_M, "scoreThresholds": {str(k): v for k, v in thresholds.items()},
                     "scaleMerge": "2x centres inside an accepted native crown box are dropped", "minExcessGreen": MIN_EXCESS_GREEN,
                     "dedupeDistanceMeters": DEDUPE_DISTANCE_M, "woodlandNatures": list(WOODLAND_NATURES),
                     "woodlandEdgeMeters": WOODLAND_EDGE_M},
        "counts": {"candidates": len(points), "accepted": len(kept), **counts},
        "acceptedFlags": flag_counts,
        "positionSemantics": "estimated crown centres from aerial imagery, not surveyed trunks",
        "treesSha256": sha256_file(out / "trees.geojson"),
        "decisionsSha256": sha256_file(out / "decisions.csv"),
    }
    (out / "points-receipt.json").write_text(json.dumps(points_receipt, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps(points_receipt["counts"]), json.dumps(flag_counts))


FLAG_COLOURS = {"roadside-ambiguous": (255, 160, 0), "over-building": (255, 0, 255), "woodland-edge": (0, 200, 255),
                "hedge": (120, 255, 120)}


def flag_colour(flags: list[str]) -> tuple[int, int, int]:
    for flag in flags:
        if flag in FLAG_COLOURS:
            return FLAG_COLOURS[flag]
    return (255, 40, 40)


def run_review(out: Path, detect_receipt: Path, trees: Path) -> None:
    """Numbered accepted points on the fixed review tiles plus the full-extent overlay."""
    import rasterio
    from PIL import Image, ImageDraw
    from rasterio.windows import Window

    receipt = json.loads(detect_receipt.read_text(encoding="utf-8"))
    a, _, c, _, e, f = receipt["ortho"]["transform"]
    features = json.loads(trees.read_text(encoding="utf-8"))["features"]
    tile_px = int(REVIEW_TILE_M / abs(a))
    cell_px = int(REVIEW_CELL_M / abs(a))
    scale = 4
    manifest = []
    with rasterio.open(ORTHO[0]) as raster:
        for column, row, reason in REVIEW_TILES:
            x0 = column * cell_px + (cell_px - tile_px) // 2
            y0 = row * cell_px + (cell_px - tile_px) // 2
            image = Image.fromarray(raster.read([1, 2, 3], window=Window(x0, y0, tile_px, tile_px)).transpose(1, 2, 0))
            plain = image.resize((tile_px * scale, tile_px * scale), Image.LANCZOS)
            marked = plain.copy()
            draw = ImageDraw.Draw(marked)
            listed = []
            for feature in features:
                easting, northing = feature["geometry"]["coordinates"]
                px = (easting - c) / a - x0
                py = (northing - f) / e - y0
                if not (0 <= px < tile_px and 0 <= py < tile_px):
                    continue
                number = len(listed) + 1
                properties = feature["properties"]
                listed.append({"n": number, "id": properties["id"], "confidence": properties["confidence"],
                               "scale": properties["detectionScale"],
                               "flags": properties["flags"], "pixel": [round(px, 1), round(py, 1)]})
                colour = flag_colour(properties["flags"])
                radius = max(6.0, properties["crownDiameterMeters"] / 2 / abs(a) * scale)
                cx = px * scale
                cy = py * scale
                draw.ellipse([cx - radius, cy - radius, cx + radius, cy + radius], outline=colour, width=2)
                draw.ellipse([cx - 3, cy - 3, cx + 3, cy + 3], fill=colour)
                draw.text((cx + 5, cy - 14), str(number), fill=(255, 255, 255), stroke_width=2, stroke_fill=(0, 0, 0))
            name = f"tile-c{column:02d}-r{row:02d}"
            plain.save(out / f"{name}-plain.png")
            marked.save(out / f"{name}-points.png")
            manifest.append({"tile": name, "column": column, "row": row, "reason": reason,
                             "pixelOrigin": [x0, y0], "sizeMeters": REVIEW_TILE_M, "points": listed})
        overview_px = 2000
        image = Image.fromarray(raster.read([1, 2, 3], out_shape=(3, overview_px, overview_px)).transpose(1, 2, 0))
        factor = overview_px / raster.width
        draw = ImageDraw.Draw(image)
        for feature in features:
            easting, northing = feature["geometry"]["coordinates"]
            px = (easting - c) / a * factor
            py = (northing - f) / e * factor
            radius = max(2.0, feature["properties"]["crownDiameterMeters"] / 2 / abs(a) * factor)
            draw.ellipse([px - radius, py - radius, px + radius, py + radius], outline=flag_colour(feature["properties"]["flags"]), width=2)
        image.save(out / "trees-overlay.png")
    (out / "review-tiles.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")


def evaluate_review(tiles: list[dict], labels: dict, thresholds: dict[int, float]) -> dict:
    """Precision/recall of a stricter operating point from labels made at a looser one.

    A labelled tree whose only point falls below the threshold becomes a miss. Tiles with
    unassessable recall (misses null) contribute to precision only; ambiguous points to neither.
    """
    tp = fp = missed = recall_tp = 0
    for tile in tiles:
        label = labels["tiles"][tile["tile"]]
        kept = {p["n"] for p in tile["points"] if p["confidence"] >= thresholds[p["scale"]]}
        tile_tp = len([n for n in label["T"] if n in kept])
        tp += tile_tp
        fp += len([n for n in label["F"] if n in kept])
        if label.get("misses") is not None:
            recall_tp += tile_tp
            missed += label["misses"] + len(label["T"]) - tile_tp
    return {
        "thresholds": {str(k): v for k, v in thresholds.items()},
        "truePositives": tp,
        "falsePositives": fp,
        "precision": round(tp / (tp + fp), 4) if tp + fp else None,
        "recallTruePositives": recall_tp,
        "misses": missed,
        "recall": round(recall_tp / (recall_tp + missed), 4) if recall_tp + missed else None,
    }


def run_evaluate(out: Path, review: Path, labels_path: Path) -> None:
    tiles = json.loads(review.read_text(encoding="utf-8"))
    labels = json.loads(labels_path.read_text(encoding="utf-8"))
    grid = [0.2, 0.25, 0.3, 0.35, 0.4, 0.5]
    rows = [evaluate_review(tiles, labels, {1: native, 2: fine}) for native in grid for fine in grid]
    current = evaluate_review(tiles, labels, SCORE_THRESHOLDS)
    result = {
        "review": {"path": str(review), "sha256": sha256_file(review)},
        "labels": {"path": str(labels_path), "sha256": sha256_file(labels_path), "reviewer": labels["reviewer"]},
        "selected": current,
        "grid": rows,
    }
    (out / "evaluation.json").write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8")
    print(json.dumps(current))


def parse_thresholds(text: str) -> dict[int, float]:
    thresholds = dict(SCORE_THRESHOLDS)
    for part in filter(None, text.split(",")):
        scale, value = part.split(":")
        if int(scale) not in thresholds:
            raise SystemExit(f"unknown scale {scale}")
        thresholds[int(scale)] = float(value)
    return thresholds


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("stage", choices=("detect", "points", "review", "evaluate"))
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--candidates", type=Path, help="candidates.csv from the detect stage")
    parser.add_argument("--vegetation", type=Path, help=f"pinned WFS response (sha256 {VEGETATION_SHA256})")
    parser.add_argument("--trees", type=Path, help="trees.geojson from the points stage")
    parser.add_argument("--review", type=Path, help="review-tiles.json from the review stage")
    parser.add_argument("--labels", type=Path, help="reviewer labels for the review tiles")
    parser.add_argument("--score-thresholds", default="",
                        help="review-only override such as 1:0.3,2:0.4; the reviewed values are SCORE_THRESHOLDS")
    args = parser.parse_args(argv)
    prepare_out(args.out)
    if args.stage == "detect":
        if sha256_file(ORTHO[0]) != ORTHO[1]:
            raise SystemExit(f"input hash mismatch: {ORTHO[0]}")
        run_detect(args.out)
        return 0
    if args.stage == "evaluate":
        run_evaluate(args.out, args.review, args.labels)
        return 0
    detect_receipt = args.candidates.parent / "detect-receipt.json"
    if args.stage == "points":
        verify_inputs(args.vegetation)
        run_points(args.out, args.candidates, detect_receipt, args.vegetation, parse_thresholds(args.score_thresholds))
    else:
        run_review(args.out, detect_receipt, args.trees)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
