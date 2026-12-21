#!/usr/bin/env python3
"""Derived inputs for the Sedan paved areas installed proof (r6-g2, WP1149).

Inventories car-park and pedestrian-square polygons for the pinned Sedan AOI from the
IGN BD TOPO WFS and the Overpass API (OSM), writes two KML polygon sources, picks one
installed Generals terrain texture per class by colour against the pinned 2022 ortho,
and derives two Sedan manifests (paved rule off/on) that share one terrain palette.
Parking and pedestrian polygons are carried as a terrain overlay layer that `geoimport package` switches on with `--terrain-overlay-source sedan-proof-parking;sedan-proof-pedestrian --terrain-overlay-attribute terrainOverlay`. Native roads are clipped at parking-lot boundaries, and every decision is recorded in road-clipping.json.

Subcommands:
  fetch   WFS GetFeature for BDTOPO_V3:equipement_de_transport and
          BDTOPO_V3:zone_d_activite_ou_d_interet plus one Overpass query into
          <out>/raw, pinned by a fetch receipt carrying a sha256 per file.
  build   Verifies the r5-showcase-v1 pins and the raw pins, hard-links the pinned
          prepared inputs, clips candidate polygons to the AOI (Sutherland-Hodgman),
          samples the pinned ortho on a 1 m lattice, selects one installed terrain
          texture per class by RGB distance, and writes manifests, KML sources, the
          textures map, the inventory, the clipped roads KML with road-clipping.json,
          and the output manifest.

OSM parking is admitted only because BD TOPO "Parking" coverage here is mostly fictive
5x5 m placeholders; the justification counts live in paved-inventory.json. Geometry,
ortho sampling and texture selection depend only on the pinned inputs; the receipts
carry the only wall-clock timestamps.
Writes only under --out/--inputs and refuses an existing non-empty directory.
"""

from __future__ import annotations

import argparse
import copy
import datetime as dt
import hashlib
import json
import math
import os
import re
import struct
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from collections import Counter
from dataclasses import dataclass
from io import BytesIO
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sedan_bridges_inputs import to_utm  # noqa: E402
from sedan_lot_road_clipping import (  # noqa: E402
    DECISIONS,
    clip_roads,
    read_bridge_endpoints,
    read_lots,
    read_roads,
    receipt_record,
    write_roads,
)
from sedan_roads_inputs import link_or_copy, sha256_file, write_json  # noqa: E402
from sedan_tree_detection import Polygon as PolygonShape, point_in_polygon, point_in_ring  # noqa: E402
from sedan_trees_inputs import to_wgs84  # noqa: E402

SHOWCASE = Path("/mnt/pit2/panopticon/geo-proof/r5-showcase-v1")
SHOWCASE_MANIFEST = "manifest-showcase.json"
SHOWCASE_MANIFEST_SHA256 = "d60065ce84411cde96dbc79b21aed5eab0401225a5d15ea7f8bace6cb3ff41db"
SHOWCASE_TEXTURES = "textures-roads.json"
SHOWCASE_TEXTURES_SHA256 = "8dcbe5f15307e4105f14d3d84f40ac5d6e4fda51caa8730a241456d145883b96"
PREPARED = (
    ("prepared/sedan-dem-32631.tif", "93c97b48ce1e9f924abe31f24bb94c229dce495235f452b332ae988ec6b0b35e"),
    ("prepared/sedan-extent.kml", "cfa7beaec9bbf89339093cf6ce2933f8306dcc8a723cf0e6854cf1f568418102"),
    ("prepared/sedan-ortho-32631.tif", "c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288"),
    ("prepared/sedan-native-roads.kml", "da462e38a23f26414a4d3745702327bfdca776ad629aaad36d2b29037d151444"),
    ("prepared/sedan-proof-bridges.kml", "982397facdfd27975edcc78a7527ce0d8296d2662060fa82d038ca4a08260e00"),
    ("prepared/sedan-proof-buildings.kml", "a4d278db93662b0b17fb1a68b687fb382b71529bdecd7e073c6906412f66a3e4"),
    ("prepared/sedan-proof-roads.kml", "0f57146b9b5b1e7279416143e5f9c43fbc555f9b7141388cf0c3a6a1e6382828"),
    ("prepared/sedan-proof-trees.kml", "a07ca080dbb7bda352c5c476425c89e39c3d5aaf7f0d299f847ece24f32b77e0"),
    ("prepared/sedan-proof-water.kml", "3567d2c137c6befc031d1d5cc660ecf22fe38f75befcc5da3a852fdbd27b88bd"),
)
AOI = (639841.9969767919, 5506768.178955606, 640941.9969767919, 5507868.178955606)
KML_NS = "http://www.opengis.net/kml/2.2"
ET.register_namespace("", KML_NS)
WFS_URL = "https://data.geopf.fr/wfs/ows"
WFS_SOURCES = (
    ("bdtopo-equipement-de-transport", "BDTOPO_V3:equipement_de_transport"),
    ("bdtopo-zone-d-activite-ou-d-interet", "BDTOPO_V3:zone_d_activite_ou_d_interet"),
)
OVERPASS_ENDPOINTS = (
    "https://overpass-api.de/api/interpreter",
    "https://overpass.kumi.systems/api/interpreter",
    "https://overpass.private.coffee/api/interpreter",
)
OVERPASS_QUERY = ('[out:json][timeout:120];\n(\n  nwr["amenity"="parking"]({bbox});\n'
                  '  nwr["highway"="pedestrian"]({bbox});\n  nwr["place"="square"]({bbox});\n);\nout body geom;\n')
USER_AGENT = "Panopticon-Sedan-paved-areas-inputs/1.0"
RAW_NAMES = ("bdtopo-equipement-de-transport", "bdtopo-zone-d-activite-ou-d-interet", "osm-overpass")
ATTRIBUTION = "IGN, Licence Ouverte 2.0; (c) OpenStreetMap contributors, ODbL 1.0"
CLASSES = {
    "parking": {"material": "parking", "source": "sedan-proof-parking", "file": "prepared/sedan-proof-parking.kml",
                "layer": "parking",
                "label": "Derived Sedan parking areas (WP1149): BD TOPO equipement_de_transport nature=Parking, "
                         "non-fictive, plus OpenStreetMap amenity=parking polygons where BD TOPO lacks coverage"},
    "pedestrian": {"material": "pedestrian", "source": "sedan-proof-pedestrian",
                   "file": "prepared/sedan-proof-pedestrian.kml", "layer": "pedestrian",
                   "label": "Derived Sedan pedestrian squares (WP1149): OpenStreetMap highway=pedestrian areas and "
                            "place=square plus BD TOPO zone_d_activite_ou_d_interet nature=Espace public, "
                            "non-fictive and not vegetation in the 2022 ortho"},
}
OVERLAY_ATTRIBUTE = "terrainOverlay"
# WP1149, coordinator decision 2026-12-10: the road along the castle Basse Cour strip (osm-way-430418038) is a
# through street; the 2022 ortho shows the road with parked cars beside it. Named exception, not a rule change.
NAMED_KEEP_ROADS = {"TRONROUT0000002011702354": "through street, ortho shows road"}
CLIPPED_ROADS_FILE = "prepared/sedan-native-roads-clipped.kml"
ROAD_CLIPPING_RECEIPT = "road-clipping.json"
ROADS_SOURCE = "sedan-proof-roads"
ROAD_DERIVATIVE_SUFFIX = ("; parking-lot derivative (WP1149): lot interiors clipped at kept parking polygon "
                          "boundaries, every keep recorded in road-clipping.json")
NON_SURFACE_PARKING = ("underground", "roof", "rooftop", "multi-level", "lane", "streetside",
                       "carports", "garage_boxes", "sheds")
MIN_AREA_SQUARE_METERS = 1.0
LATTICE_STEP_METERS = 1.0
EXCESS_GREEN_THRESHOLD = 20.0
SELECTION_METHOD = ("Euclidean RGB distance from the pooled in-polygon median of the pinned 2022 BD ORTHO "
                    "(1 m lattice, nearest pixel) to the mean RGB of the installed TGA bound through "
                    "Data/INI/Terrain.ini; smallest distance wins, ties keep candidate order")
PARKING_TEXTURES = ("ConcreteType1", "ConcreteType2", "ConcreteType3", "ConcreteType4",
                    "ConcreteType5", "ConcreteType6", "ConcreteMediumType1")
PEDESTRIAN_TEXTURES = ("CobblestoneType1",) + PARKING_TEXTURES
DEFAULT_GAME_PATH = Path("/home/rmessinger/dev/Command and Conquer Generals")

Ring = list[tuple[float, float]]


@dataclass
class Ortho:
    pixels: np.ndarray
    x0: float
    y0: float
    dx: float
    dy: float


@dataclass
class Candidate:
    id: str
    cls: str
    source: str
    name: str | None
    tags: dict[str, str]
    outer: Ring | None
    holes: list[Ring]
    reason: str | None = None


@dataclass
class Evaluated:
    candidate: Candidate
    status: str
    reason: str | None
    source_area: float
    area_square_meters: float | None
    median: list[float] | None
    samples: list[tuple[int, int, int]]
    outer: Ring | None
    holes: list[Ring]


def safe_id(text: str) -> str:
    return re.sub(r"[^A-Za-z0-9_-]", "_", text)


def signed_area(ring: Ring) -> float:
    total = 0.0
    count = len(ring)
    for index in range(count):
        x1, y1 = ring[index]
        x2, y2 = ring[(index + 1) % count]
        total += x1 * y2 - x2 * y1
    return total / 2


def polygon_area(outer: Ring, holes: list[Ring]) -> float:
    return abs(signed_area(outer)) - sum(abs(signed_area(hole)) for hole in holes)


def oriented(ring: Ring, counter_clockwise: bool) -> Ring:
    return ring if (signed_area(ring) > 0) == counter_clockwise else list(reversed(ring))


def ring_bbox(ring: Ring) -> tuple[float, float, float, float]:
    xs = [point[0] for point in ring]
    ys = [point[1] for point in ring]
    return min(xs), min(ys), max(xs), max(ys)


def bboxes_overlap(a: tuple, b: tuple) -> bool:
    return a[0] < b[2] and b[0] < a[2] and a[1] < b[3] and b[1] < a[3]


def clip_ring(ring: Ring, aoi: tuple[float, float, float, float]) -> Ring:
    xmin, ymin, xmax, ymax = aoi
    points = list(ring)
    for keep, crossing in (
        (lambda p: p[0] >= xmin, lambda a, b: (xmin, a[1] + (b[1] - a[1]) * (xmin - a[0]) / (b[0] - a[0]))),
        (lambda p: p[0] <= xmax, lambda a, b: (xmax, a[1] + (b[1] - a[1]) * (xmax - a[0]) / (b[0] - a[0]))),
        (lambda p: p[1] >= ymin, lambda a, b: (a[0] + (b[0] - a[0]) * (ymin - a[1]) / (b[1] - a[1]), ymin)),
        (lambda p: p[1] <= ymax, lambda a, b: (a[0] + (b[0] - a[0]) * (ymax - a[1]) / (b[1] - a[1]), ymax)),
    ):
        if not points:
            return []
        clipped, previous = [], points[-1]
        for current in points:
            if keep(current):
                if not keep(previous):
                    clipped.append(crossing(previous, current))
                clipped.append(current)
            elif keep(previous):
                clipped.append(crossing(previous, current))
            previous = current
        points = [point for index, point in enumerate(clipped) if index == 0 or point != clipped[index - 1]]
    return points


def check_max_pixels(max_pixels: int | None) -> int | None:
    """None keeps Pillow's global limit. An explicit cap must be a positive int, not a bool."""
    if max_pixels is None:
        return None
    if isinstance(max_pixels, bool) or not isinstance(max_pixels, int) or max_pixels <= 0:
        raise ValueError(f"max_pixels must be a positive integer or None, got {max_pixels!r}")
    return max_pixels


def _read_ortho_file(path: Path, max_pixels: int | None) -> Ortho:
    with Image.open(path) as image:
        if max_pixels is not None and image.width * image.height > max_pixels:
            raise ValueError(f"ortho {path} has {image.width * image.height} pixels, above the explicit "
                             f"cap of {max_pixels}")
        tiepoint = image.tag_v2[33922]
        scale = image.tag_v2[33550]
        pixels = np.asarray(image.convert("RGB"), dtype=np.uint8)
    return Ortho(pixels, float(tiepoint[3]), float(tiepoint[4]), float(scale[0]), float(scale[1]))


def read_ortho(path: Path, max_pixels: int | None = None) -> Ortho:
    """Reads a local ortho. With max_pixels None, Pillow's global limit is untouched.

    An explicit cap sets Image.MAX_IMAGE_PIXELS for the open and decode of this file only, refuses
    a larger raster before decoding, and restores the previous global value on success and failure.
    """
    cap = check_max_pixels(max_pixels)
    if cap is None:
        return _read_ortho_file(path, None)
    saved = Image.MAX_IMAGE_PIXELS
    try:
        Image.MAX_IMAGE_PIXELS = cap
        return _read_ortho_file(path, cap)
    finally:
        Image.MAX_IMAGE_PIXELS = saved


def lattice_samples(outer: Ring, holes: list[Ring], ortho: Ortho) -> list[tuple[int, int, int]]:
    polygon = PolygonShape(outer, holes)
    x_min, y_min, x_max, y_max = ring_bbox(outer)
    samples = []
    for k in range(max(0, math.ceil(x_min - AOI[0] - 0.5)), math.floor(x_max - AOI[0] - 0.5) + 1):
        x = AOI[0] + k + 0.5
        for m in range(max(0, math.ceil(y_min - AOI[1] - 0.5)), math.floor(y_max - AOI[1] - 0.5) + 1):
            y = AOI[1] + m + 0.5
            if not point_in_polygon(x, y, polygon):
                continue
            column = int((x - ortho.x0) / ortho.dx)
            row = int((ortho.y0 - y) / ortho.dy)
            if 0 <= column < ortho.pixels.shape[1] and 0 <= row < ortho.pixels.shape[0]:
                samples.append(tuple(int(value) for value in ortho.pixels[row, column]))
    return samples


def evaluate_area(candidate: Candidate, ortho: Ortho) -> Evaluated:
    if candidate.outer is None:
        return Evaluated(candidate, "dropped", candidate.reason, 0.0, None, None, [], None, [])
    source_area = polygon_area(candidate.outer, candidate.holes)
    if not bboxes_overlap(ring_bbox(candidate.outer), AOI):
        return Evaluated(candidate, "dropped", "outside-aoi", source_area, None, None, [], None, [])
    outer = clip_ring(candidate.outer, AOI)
    holes = [hole for hole in (clip_ring(ring, AOI) for ring in candidate.holes) if len(hole) >= 3]
    clipped_area = polygon_area(outer, holes) if len(outer) >= 3 else 0.0
    if clipped_area < MIN_AREA_SQUARE_METERS:
        return Evaluated(candidate, "dropped", "degenerate", source_area,
                         clipped_area if len(outer) >= 3 else None, None, [], None, [])
    inside = all(AOI[0] <= x <= AOI[2] and AOI[1] <= y <= AOI[3]
                 for ring in [candidate.outer, *candidate.holes] for x, y in ring)
    samples = lattice_samples(outer, holes, ortho)
    if not samples:
        return Evaluated(candidate, "dropped", "no-ortho-samples", source_area, clipped_area, None, [], None, [])
    median = [float(value) for value in np.median(np.asarray(samples, dtype=np.float64), axis=0)]
    if candidate.cls == "pedestrian" and 2 * median[1] - median[0] - median[2] > EXCESS_GREEN_THRESHOLD:
        return Evaluated(candidate, "dropped", "vegetation-in-ortho", source_area, clipped_area,
                         median, samples, None, [])
    return Evaluated(candidate, "kept" if inside else "clipped", None, source_area, clipped_area,
                     median, samples, oriented(outer, True), [oriented(hole, False) for hole in holes])


def bdtopo_candidates(features: list[dict], cls: str, wanted_nature: str) -> list[Candidate]:
    candidates: list[Candidate] = []
    for feature in features:
        properties = feature.get("properties", {})
        if properties.get("nature") != wanted_nature:
            continue
        geometry = feature["geometry"]
        if geometry["type"] == "Polygon":
            polygons = [geometry["coordinates"]]
        elif geometry["type"] == "MultiPolygon":
            polygons = geometry["coordinates"]
        else:
            raise ValueError(f"unsupported BD TOPO geometry: {geometry['type']}")
        base = f"bdtopo-{safe_id(properties['cleabs'])}"
        name = properties.get("toponyme") or None
        if properties.get("fictif"):
            candidates.append(Candidate(base, cls, "bdtopo", name, {}, None, [], "fictive-placeholder"))
            continue
        for index, rings in enumerate(polygons, 1):
            identifier = base if len(polygons) == 1 else f"{base}-part-{index}"
            utm = [[(float(point[0]), float(point[1])) for point in ring] for ring in rings]
            candidates.append(Candidate(identifier, cls, "bdtopo", name, {}, utm[0], utm[1:]))
    return candidates


def osm_ring(points: list[dict]) -> Ring:
    return [to_utm(point["lon"], point["lat"]) for point in points]


def osm_relation_candidates(element: dict, cls: str, name: str | None, selected: dict) -> list[Candidate]:
    identifier = f"osm-relation-{safe_id(str(element['id']))}"
    rings = [(member.get("role"), osm_ring(member["geometry"])) for member in element.get("members") or []
             if member.get("type") == "way" and member.get("geometry")]
    unsupported = not rings or any(ring[0] != ring[-1] for _, ring in rings) \
        or not any(role == "outer" for role, _ in rings)
    if unsupported:
        return [Candidate(identifier, cls, "osm", name, selected, None, [], "unsupported-ring")]
    outers = [ring for role, ring in rings if role == "outer"]
    inners = [ring for role, ring in rings if role == "inner"]
    return [Candidate(f"{identifier}-{index}", cls, "osm", name, selected, outer,
                      [inner for inner in inners if point_in_ring(inner[0][0], inner[0][1], outer)])
            for index, outer in enumerate(outers, 1)]


def osm_candidates(elements: list[dict], cls: str) -> list[Candidate]:
    candidates: list[Candidate] = []
    for element in elements:
        tags = element.get("tags") or {}
        if cls == "parking":
            if tags.get("amenity") != "parking":
                continue
        elif tags.get("highway") != "pedestrian" and tags.get("place") != "square":
            continue
        identifier = f"osm-{element['type']}-{safe_id(str(element['id']))}"
        name = tags.get("name")
        selected = {key: tags[key] for key in ("parking", "access", "surface", "area") if key in tags}
        if cls == "parking" and tags.get("parking") in NON_SURFACE_PARKING:
            candidates.append(Candidate(identifier, cls, "osm", name, selected, None, [], "non-surface-parking"))
        elif element["type"] == "node":
            candidates.append(Candidate(identifier, cls, "osm", name, selected, None, [], "not-an-area"))
        elif element["type"] == "way":
            geometry = element.get("geometry") or []
            ring = osm_ring(geometry)
            if not geometry or ring[0] != ring[-1]:
                candidates.append(Candidate(identifier, cls, "osm", name, selected, None, [], "not-an-area"))
            else:
                candidates.append(Candidate(identifier, cls, "osm", name, selected, ring, []))
        else:
            candidates.extend(osm_relation_candidates(element, cls, name, selected))
    return candidates


def collect_candidates(cls: str, equipement: dict, zone: dict, overpass: dict) -> list[Candidate]:
    features = equipement["features"] if cls == "parking" else zone["features"]
    wanted = "Parking" if cls == "parking" else "Espace public"
    return bdtopo_candidates(features, cls, wanted) + osm_candidates(overpass.get("elements", []), cls)


def ring_coordinates(ring: Ring) -> str:
    coords = [f"{lon:.9f},{lat:.9f}" for lon, lat in (to_wgs84(x, y) for x, y in ring)]
    if coords[0] != coords[-1]:
        coords.append(coords[0])
    return " ".join(coords)


def polygons_kml(cls: str, evaluated: list[Evaluated]) -> str:
    root = ET.Element(f"{{{KML_NS}}}kml")
    document = ET.SubElement(root, f"{{{KML_NS}}}Document", {"id": CLASSES[cls]["source"]})
    folder = ET.SubElement(document, f"{{{KML_NS}}}Folder")
    ET.SubElement(folder, f"{{{KML_NS}}}name").text = cls
    for item in sorted((item for item in evaluated if item.outer is not None),
                       key=lambda item: item.candidate.id):
        placemark = ET.SubElement(folder, f"{{{KML_NS}}}Placemark", {"id": item.candidate.id})
        ET.SubElement(placemark, f"{{{KML_NS}}}name").text = item.candidate.name or item.candidate.id
        extended = ET.SubElement(placemark, f"{{{KML_NS}}}ExtendedData")
        values = {"source": item.candidate.source}
        if item.candidate.name:
            values["sourceName"] = item.candidate.name
        values["areaSquareMeters"] = f"{item.area_square_meters:.3f}"
        values[OVERLAY_ATTRIBUTE] = CLASSES[cls]["material"]
        for key, value in values.items():
            node = ET.SubElement(extended, f"{{{KML_NS}}}Data", {"name": key})
            ET.SubElement(node, f"{{{KML_NS}}}value").text = value
        polygon = ET.SubElement(placemark, f"{{{KML_NS}}}Polygon")
        boundaries = [("outerBoundaryIs", item.outer)] + [("innerBoundaryIs", hole) for hole in item.holes]
        for tag, ring in boundaries:
            boundary = ET.SubElement(polygon, f"{{{KML_NS}}}{tag}")
            linear_ring = ET.SubElement(boundary, f"{{{KML_NS}}}LinearRing")
            ET.SubElement(linear_ring, f"{{{KML_NS}}}coordinates").text = ring_coordinates(ring)
    ET.indent(root, space="  ")
    return '<?xml version="1.0" encoding="UTF-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n"


def area_record(item: Evaluated) -> dict:
    candidate = item.candidate
    record = {"id": candidate.id, "source": candidate.source, "name": candidate.name}
    if candidate.tags:
        record["tags"] = candidate.tags
    record.update({"status": item.status, "reason": item.reason,
                   "sourceAreaSquareMeters": round(item.source_area, 3),
                   "areaSquareMeters": None if item.area_square_meters is None else round(item.area_square_meters, 3),
                   "orthoMedianRGB": item.median, "orthoSamples": len(item.samples),
                   "placemarks": 1 if item.outer is not None else 0})
    return record


def parking_justification(candidates: list[Candidate], evaluated: list[Evaluated]) -> dict:
    kept = Counter(item.candidate.source for item in evaluated if item.status in ("kept", "clipped"))
    return {"bdTopoCandidates": sum(1 for candidate in candidates if candidate.source == "bdtopo"),
            "bdTopoFictive": sum(1 for item in evaluated if item.reason == "fictive-placeholder"),
            "bdTopoKept": kept["bdtopo"], "osmKept": kept["osm"]}


def inventory_class(cls: str, evaluated: list[Evaluated]) -> dict:
    counts = Counter(item.status for item in evaluated)
    dropped = Counter(item.reason for item in evaluated if item.status == "dropped")
    kept = [item for item in evaluated if item.status in ("kept", "clipped")]
    kept_source = Counter(item.candidate.source for item in kept)
    spec = CLASSES[cls]
    return {"material": spec["material"],
            "source": {"id": spec["source"], "path": spec["file"], "layer": spec["layer"]},
            "counts": {"candidates": len(evaluated), "kept": counts["kept"],
                       "clipped": counts["clipped"], "dropped": counts["dropped"]},
            "droppedByReason": dict(sorted(dropped.items())),
            "keptBySource": {"bdtopo": kept_source["bdtopo"], "osm": kept_source["osm"]},
            "placemarks": len(kept),
            "keptAreaSquareMeters": round(sum(item.area_square_meters for item in kept), 3),
            "textureSelection": "texture-selection.json",
            "polygons": [area_record(item) for item in sorted(evaluated, key=lambda item: item.candidate.id)]}


def terrain_texture_bindings(ini_text: str) -> dict[str, str]:
    bindings: dict[str, str] = {}
    current = None
    for raw_line in ini_text.splitlines():
        line = raw_line.strip()
        if not line:
            continue
        lowered = line.lower()
        if lowered.startswith("terrain ") and current is None:
            current = line.split(None, 1)[1].strip()
        elif current is not None and lowered.startswith("texture") and "=" in line:
            bindings.setdefault(current, line.split("=", 1)[1].strip())
        elif lowered == "end":
            current = None
    return bindings


def big_entry_path(name: str) -> str:
    return name.replace("\\", "/").lower()


def big_entries(path: Path) -> list[tuple[str, int, int]]:
    with open(path, "rb") as handle:
        header = handle.read(16)
        if header[:4] not in (b"BIGF", b"BIG4"):
            raise ValueError(f"not a BIG archive: {path}")
        count = struct.unpack(">I", header[8:12])[0]
        entries = []
        for _ in range(count):
            offset, size = struct.unpack(">II", handle.read(8))
            name = b""
            while (byte := handle.read(1)) != b"\0":
                name += byte
            entries.append((name.decode("latin1"), offset, size))
    return entries


def read_big_entry(path: Path, wanted: str) -> bytes:
    target = big_entry_path(wanted)
    for name, offset, size in big_entries(path):
        if big_entry_path(name) == target:
            with open(path, "rb") as handle:
                handle.seek(offset)
                return handle.read(size)
    raise ValueError(f"BIG entry not found: {wanted} in {path}")


def require_unpatched_terrain_ini(game_path: Path) -> None:
    loose = game_path / "Data" / "INI" / "Terrain.ini"
    if loose.exists():
        raise ValueError(f"loose Terrain.ini override not handled: {loose}")
    for patch in sorted(game_path.glob("Patch*.big")):
        if any(big_entry_path(name) == "data/ini/terrain.ini" for name, _, _ in big_entries(patch)):
            raise ValueError(f"patch Terrain.ini override not handled: {patch}")


def texture_candidates(game_path: Path, names: tuple[str, ...]) -> list[dict]:
    bindings = terrain_texture_bindings(read_big_entry(game_path / "INI.big", "Data/INI/Terrain.ini").decode("latin1"))
    candidates = []
    for name in names:
        file = next((value for key, value in bindings.items() if key.lower() == name.lower()), None)
        if file is None:
            raise ValueError(f"terrain not bound in Terrain.ini: {name}")
        image = Image.open(BytesIO(read_big_entry(game_path / "Terrain.big", f"Art/Terrain/{file}"))).convert("RGB")
        mean = np.asarray(image, dtype=np.float64).mean(axis=(0, 1))
        candidates.append({"terrainName": name, "textureFile": file, "sizePx": image.size[0],
                           "meanRGB": [round(float(value), 3) for value in mean]})
    return candidates


def class_selection(median: list[float], samples: int, candidates: list[dict]) -> dict:
    entries = [{**candidate, "distance": round(math.dist(median, candidate["meanRGB"]), 3)}
               for candidate in candidates]
    return {"orthoMedianRGB": median, "samples": samples, "candidates": entries,
            "selected": min(entries, key=lambda entry: entry["distance"])["terrainName"]}


def derive(manifest: dict) -> dict[str, dict]:
    for spec in CLASSES.values():
        if any(source.get("id") == spec["source"] for source in manifest.get("sources", [])):
            raise ValueError(f"base manifest already carries source {spec['source']}")
        if any(rule.get("material") == spec["material"] for rule in manifest.get("materialRules", [])):
            raise ValueError(f"base manifest already carries material rule {spec['material']}")
        if any(rule.get("sourceId") == spec["source"] for rule in manifest.get("featureMappings", [])):
            raise ValueError(f"base manifest already carries feature mapping {spec['source']}")
    off = copy.deepcopy(manifest)
    for spec in CLASSES.values():
        off.setdefault("materialRules", []).append({"material": spec["material"], "attribute": "paletteEntry"})
        off.setdefault("sources", []).append({"id": spec["source"], "kind": "kml", "path": spec["file"],
                                              "role": "vector", "label": spec["label"], "attribution": ATTRIBUTION})
    on = copy.deepcopy(off)
    roads = [source for source in on["sources"] if source.get("id") == ROADS_SOURCE]
    if not roads:
        raise ValueError(f"base manifest has no {ROADS_SOURCE} source")
    roads[0]["path"] = CLIPPED_ROADS_FILE
    roads[0]["label"] = roads[0]["label"] + ROAD_DERIVATIVE_SUFFIX
    return {"paved-off": off, "paved-on": on}


def wfs_url(layer: str) -> str:
    xmin, ymin, xmax, ymax = AOI
    params = [("service", "WFS"), ("version", "2.0.0"), ("request", "GetFeature"), ("typeNames", layer),
              ("srsName", "EPSG:32631"), ("bbox", f"{xmin},{ymin},{xmax},{ymax},EPSG:32631"),
              ("count", "5000"), ("outputFormat", "application/json")]
    return f"{WFS_URL}?{urllib.parse.urlencode(params)}"


def overpass_bbox() -> str:
    pad = 0.0005
    west, south = to_wgs84(AOI[0], AOI[1])
    east, north = to_wgs84(AOI[2], AOI[3])
    return f"{south - pad:.6f},{west - pad:.6f},{north + pad:.6f},{east + pad:.6f}"


def overpass_query() -> str:
    return OVERPASS_QUERY.format(bbox=overpass_bbox())


def fetch_overpass(query: str) -> tuple[str, bytes, dict]:
    body = urllib.parse.urlencode({"data": query}).encode("utf-8")
    failures = []
    for attempt in range(5):
        if attempt:
            time.sleep(20)
        for endpoint in OVERPASS_ENDPOINTS:
            request = urllib.request.Request(endpoint, data=body, headers={
                "Content-Type": "application/x-www-form-urlencoded", "User-Agent": USER_AGENT})
            try:
                with urllib.request.urlopen(request, timeout=180) as response:
                    payload = response.read()
                document = json.loads(payload)
            except (urllib.error.URLError, TimeoutError, json.JSONDecodeError) as exc:
                failures.append(f"{endpoint}: {exc}")
                continue
            if "elements" not in document or "remark" in document:
                failures.append(f"{endpoint}: {document.get('remark', 'no elements member')}")
                continue
            return endpoint, payload, document
    raise ValueError("all Overpass attempts failed: " + "; ".join(failures))


def fetch(out: Path) -> None:
    raw = out / "raw"
    if raw.exists() and any(raw.iterdir()):
        raise FileExistsError(f"refusing to write into non-empty {raw}")
    downloads = []
    for name, layer in WFS_SOURCES:
        url = wfs_url(layer)
        payload = urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": USER_AGENT}),
                                         timeout=180).read()
        document = json.loads(payload)
        if document.get("numberReturned") != document.get("numberMatched"):
            raise ValueError(f"{name}: numberReturned {document.get('numberReturned')} != "
                             f"numberMatched {document.get('numberMatched')}")
        downloads.append((f"{name}.geojson", payload,
                          {"name": name, "file": f"raw/{name}.geojson", "url": url, "query": layer,
                           "fetchedAt": dt.datetime.now().astimezone().isoformat(),
                           "sha256": hashlib.sha256(payload).hexdigest(),
                           "bytes": len(payload), "numberReturned": document.get("numberReturned"),
                           "numberMatched": document.get("numberMatched")}))
    query = overpass_query()
    endpoint, payload, document = fetch_overpass(query)
    downloads.append(("osm-overpass.json", payload,
                      {"name": "osm-overpass", "file": "raw/osm-overpass.json", "endpoint": endpoint,
                       "query": query, "fetchedAt": dt.datetime.now().astimezone().isoformat(),
                       "sha256": hashlib.sha256(payload).hexdigest(),
                       "bytes": len(payload),
                       "timestampOsmBase": (document.get("osm3s") or {}).get("timestamp_osm_base")}))
    raw.mkdir(parents=True, exist_ok=True)
    for filename, payload, _ in downloads:
        (raw / filename).write_bytes(payload)
    (raw / "osm-overpass.overpassql").write_text(query, encoding="utf-8")
    write_json(raw / "fetch-receipt.json",
               {"generated": dt.datetime.now().astimezone().isoformat(),
                "sources": [source for _, _, source in downloads]})


def verify_showcase_pins() -> None:
    pins = [(SHOWCASE_MANIFEST, SHOWCASE_MANIFEST_SHA256), (SHOWCASE_TEXTURES, SHOWCASE_TEXTURES_SHA256), *PREPARED]
    for relative, expected in pins:
        if sha256_file(SHOWCASE / relative) != expected:
            raise ValueError(f"pin mismatch: {SHOWCASE / relative}")


def verify_raw_pins(inputs: Path, expect: dict[str, str]) -> tuple[list[dict], dict[str, str]]:
    receipt = json.loads((inputs / "raw" / "fetch-receipt.json").read_text(encoding="utf-8"))
    by_name = {source["name"]: source for source in receipt["sources"]}
    hashes = {}
    for name in RAW_NAMES:
        source = by_name.get(name)
        if source is None:
            raise ValueError(f"fetch receipt is missing {name}")
        path = inputs / source["file"]
        digest = sha256_file(path)
        if digest != source["sha256"] or digest != expect[name]:
            raise ValueError(f"pin mismatch: {path}")
        hashes[name] = digest
    return receipt["sources"], hashes


def parse_expect(items: list[str]) -> dict[str, str]:
    expect = {}
    for item in items:
        name, separator, value = item.partition("=")
        if not separator:
            raise ValueError(f"--expect-sha256 expects NAME=SHA256, got {item}")
        expect[name] = value.strip().lower()
    missing = [name for name in RAW_NAMES if name not in expect]
    unexpected = sorted(set(expect) - set(RAW_NAMES))
    if missing:
        raise ValueError(f"missing --expect-sha256 for: {', '.join(missing)}")
    if unexpected:
        raise ValueError(f"unexpected --expect-sha256 names: {', '.join(unexpected)}")
    return expect


def rules_record() -> dict:
    return {"bdTopoParkingNature": "Parking", "bdTopoPedestrianNature": "Espace public",
            "osmParking": {"amenity": "parking"}, "osmPedestrian": {"highway": "pedestrian", "place": "square"},
            "nonSurfaceParkingTags": list(NON_SURFACE_PARKING), "minAreaSquareMeters": MIN_AREA_SQUARE_METERS,
            "latticeStepMeters": LATTICE_STEP_METERS, "excessGreenThreshold": EXCESS_GREEN_THRESHOLD,
            "vegetationGateClass": "pedestrian", "clip": "sutherland-hodgman to the AOI rectangle",
            "terrainOverlayAttribute": OVERLAY_ATTRIBUTE}


def build(inputs: Path, expect: dict[str, str], game_path: Path | None = None) -> str:
    verify_showcase_pins()
    receipt_sources, raw_hashes = verify_raw_pins(inputs, expect)
    outside = sorted(entry.name for entry in inputs.iterdir() if entry.name != "raw")
    if outside:
        raise FileExistsError(f"refusing to write into non-empty {inputs}")
    (inputs / "prepared").mkdir(parents=True)
    for relative, _ in PREPARED:
        link_or_copy(SHOWCASE / relative, inputs / relative)
    game = game_path or (Path(os.environ["CNC_GENERALS_PATH"]) if os.environ.get("CNC_GENERALS_PATH")
                         else DEFAULT_GAME_PATH)
    require_unpatched_terrain_ini(game)
    ortho = read_ortho(inputs / "prepared/sedan-ortho-32631.tif")
    equipement = json.loads((inputs / "raw/bdtopo-equipement-de-transport.geojson").read_text(encoding="utf-8"))
    zone = json.loads((inputs / "raw/bdtopo-zone-d-activite-ou-d-interet.geojson").read_text(encoding="utf-8"))
    overpass = json.loads((inputs / "raw/osm-overpass.json").read_text(encoding="utf-8"))
    inventory = {"generated": dt.datetime.now().astimezone().isoformat(),
                 "aoi": {"epsg": 32631, "xmin": AOI[0], "ymin": AOI[1], "xmax": AOI[2], "ymax": AOI[3]},
                 "sources": receipt_sources, "rules": rules_record(),
                 "osmParkingJustification": None, "classes": {}}
    selection: dict[str, dict] = {}
    textures = json.loads((SHOWCASE / SHOWCASE_TEXTURES).read_text(encoding="utf-8"))
    for cls in ("parking", "pedestrian"):
        candidates = collect_candidates(cls, equipement, zone, overpass)
        evaluated = [evaluate_area(candidate, ortho) for candidate in candidates]
        if not any(item.status in ("kept", "clipped") for item in evaluated):
            raise ValueError(f"class {cls} ended with no kept polygons")
        (inputs / CLASSES[cls]["file"]).write_text(polygons_kml(cls, evaluated), encoding="utf-8")
        if cls == "parking":
            inventory["osmParkingJustification"] = parking_justification(candidates, evaluated)
        pooled = [sample for item in evaluated if item.status in ("kept", "clipped") for sample in item.samples]
        median = [float(value) for value in np.median(np.asarray(pooled, dtype=np.float64), axis=0)]
        names = PARKING_TEXTURES if cls == "parking" else PEDESTRIAN_TEXTURES
        selection[cls] = class_selection(median, len(pooled), texture_candidates(game, names))
        textures[CLASSES[cls]["material"]] = selection[cls]["selected"]
        inventory["classes"][cls] = inventory_class(cls, evaluated)
    summary_roads = clip_native_roads(inputs)
    manifests = derive(json.loads((SHOWCASE / SHOWCASE_MANIFEST).read_text(encoding="utf-8")))
    for name, manifest in manifests.items():
        write_json(inputs / f"manifest-{name}.json", manifest)
    write_json(inputs / "textures-paved.json", textures)
    write_json(inputs / "texture-selection.json", {"method": SELECTION_METHOD, **selection})
    write_json(inputs / "paved-inventory.json", inventory)
    files = sorted(path.relative_to(inputs).as_posix() for path in inputs.rglob("*")
                   if path.is_file() and path.name != "output-manifest.json")
    write_json(inputs / "output-manifest.json", {
        "derivedFrom": {"showcaseManifest": str(SHOWCASE / SHOWCASE_MANIFEST),
                        "showcaseManifestSha256": SHOWCASE_MANIFEST_SHA256,
                        "texturesSha256": SHOWCASE_TEXTURES_SHA256, "raw": raw_hashes},
        "files": {name: sha256_file(inputs / name) for name in files},
        "manifestExcludesItself": True})
    classes = "; ".join(f"{cls}: {inventory['classes'][cls]['counts']['kept']} kept, "
                        f"{inventory['classes'][cls]['counts']['clipped']} clipped, "
                        f"{inventory['classes'][cls]['counts']['dropped']} dropped, "
                        f"texture {selection[cls]['selected']}" for cls in ("parking", "pedestrian"))
    return f"{classes}; roads: " + ", ".join(f"{name} {summary_roads[name]}" for name in DECISIONS)


def clip_native_roads(inputs: Path) -> dict[str, int]:
    """Clips the pinned native roads at the parking polygons just written; returns decision counts."""
    roads_path = inputs / "prepared/sedan-native-roads.kml"
    parking_path = inputs / CLASSES["parking"]["file"]
    bridges_path = inputs / "prepared/sedan-proof-bridges.kml"
    roads_text = roads_path.read_text(encoding="utf-8")
    parking_text = parking_path.read_text(encoding="utf-8")
    bridges_text = bridges_path.read_text(encoding="utf-8")
    result = clip_roads(read_roads(roads_text), read_lots(parking_text), read_bridge_endpoints(bridges_text),
                        named_keeps=NAMED_KEEP_ROADS)
    clipped_path = inputs / CLIPPED_ROADS_FILE
    clipped_path.write_text(write_roads(result.roads), encoding="utf-8")
    record = receipt_record(
        result,
        roads={"file": "prepared/sedan-native-roads.kml", "sha256": sha256_file(roads_path)},
        parkingLots={"file": CLASSES["parking"]["file"], "sha256": sha256_file(parking_path)},
        bridges={"file": "prepared/sedan-proof-bridges.kml", "sha256": sha256_file(bridges_path)})
    record["output"] = {"file": CLIPPED_ROADS_FILE, "sha256": sha256_file(clipped_path)}
    record["generated"] = dt.datetime.now().astimezone().isoformat()
    write_json(inputs / ROAD_CLIPPING_RECEIPT, record)
    return result.totals["byDecision"]


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    fetch_parser = commands.add_parser("fetch", help="fetch BD TOPO WFS and Overpass raw inputs into <out>/raw")
    fetch_parser.add_argument("--out", required=True, type=Path)
    build_parser = commands.add_parser(
        "build", help="verify pins, derive the paved inputs and clip native roads at parking lots into <inputs>")
    build_parser.add_argument("--inputs", required=True, type=Path)
    build_parser.add_argument("--expect-sha256", action="append", default=[], metavar="NAME=SHA256",
                              help="expected raw sha256 per fetched source, repeatable")
    build_parser.add_argument("--game-path", type=Path, default=None,
                              help="Generals install (default: $CNC_GENERALS_PATH or the pinned install)")
    args = parser.parse_args(argv)
    try:
        if args.command == "fetch":
            fetch(args.out)
        else:
            print(build(args.inputs, parse_expect(args.expect_sha256), args.game_path))
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
