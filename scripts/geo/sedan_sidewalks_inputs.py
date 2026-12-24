#!/usr/bin/env python3
"""Derived sidewalk inputs for the Sedan installed proof (r6-g3, WP1151).

Derives sidewalk centrelines beside the clipped native paved road troncons of the pinned r6-g2
inputs-v3 (prepared/sedan-native-roads-clipped.kml, the same roads the plan composite draws):
offsets at road half width plus sidewalk half width, trimmed at road crossings,
clipped against buildings, water and bridge decks. Sides come from OpenStreetMap sidewalk
tags and footway lines where present, else from an urban rule. Writes one KML source, a
manifest adding that source to the r6-g2 paved-on manifest, an inventory and an output
manifest. Geometry is planar UTM metres from sedan_sidewalk_geometry.

Side rule, per paved troncon: the OSM sidewalk tag of the matching way decides (both or yes
gives both sides, left or right gives that side, no gives none); else footway=sidewalk lines
alongside decide; else an urban street (at least 60 percent of its length within 25 m of a
building footprint) gets both sides and every other street none. DirtPath1 troncons never get
sidewalks. Sidewalks are clipped against the g2 parking and pedestrian square polygons because
those are paved areas without sidewalks. Sidewalks are also clipped to the import map
rectangle (the chunk-rounded 1170.432 m square anchored at the AOI south-west corner, inset
0.01 m), because the import drops anything outside it.

Subcommands:
  fetch   Uses the official OSM API 0.6 map call instead of Overpass, which refuses this host, for the g2 bbox into <out>/raw, pinned by a fetch receipt.
  build   Verifies the r6-g2 output manifest and every file it lists, verifies the raw OSM
          pin, hard-links the pinned prepared inputs, derives the sidewalks, and writes the
          KML, manifest, inventory and output manifest into --inputs.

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
import sys
import time
import urllib.request
import xml.etree.ElementTree as ET
from collections import Counter
from dataclasses import dataclass
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sedan_bridges_inputs import to_utm  # noqa: E402
from sedan_roads_inputs import link_or_copy, sha256_file, write_json  # noqa: E402
from sedan_sidewalk_geometry import (  # noqa: E402
    BlockerIndex,
    Capsule,
    Polygon,
    blocked_mask,
    clean_offset,
    clip_rectangle,
    corridor_capsules,
    keep_unblocked,
    offset_polyline,
    polyline_length,
    self_intersects,
)
from sedan_trees_inputs import to_wgs84  # noqa: E402

G2 = Path("/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/inputs-v3")
G2_OUTPUT_MANIFEST_SHA256 = "1667e5028f821f12e8272bed4da51eabb6499d090c0ac801c82f9901198993e1"
G2_MANIFEST = "manifest-paved-on.json"
G2_TEXTURES = "textures-paved.json"
G2_ROADS = "prepared/sedan-native-roads-clipped.kml"
G2_BUILDINGS = "prepared/sedan-proof-buildings.kml"
G2_WATER = "prepared/sedan-proof-water.kml"
G2_BRIDGES = "prepared/sedan-proof-bridges.kml"
G2_PARKING = "prepared/sedan-proof-parking.kml"
G2_PEDESTRIAN = "prepared/sedan-proof-pedestrian.kml"
AOI = (639841.9969767919, 5506768.178955606, 640941.9969767919, 5507868.178955606)
KML_NS = "http://www.opengis.net/kml/2.2"
ET.register_namespace("", KML_NS)
OSM_MAP_URL = "https://api.openstreetmap.org/api/0.6/map.json?bbox={west},{south},{east},{north}"
USER_AGENT = "Panopticon-Sedan-sidewalks-inputs/1.0"
FETCH_TIMEOUT_S = 180
FETCH_ATTEMPTS = 3
FETCH_RETRY_DELAY_S = 20
OSM_SOURCE = "osm-map"
OSM_FILE = "raw/osm-map.json"
RECEIPT_FILE = "raw/fetch-receipt.json"
OSM_SELECTION = ("selection: highway ways carrying a sidewalk tag; "
                 "highway=footway ways with footway=sidewalk")
ATTRIBUTION = "IGN, Licence Ouverte 2.0; (c) OpenStreetMap contributors, ODbL 1.0"
SIDEWALKS_SOURCE = "sedan-proof-sidewalks"
SIDEWALKS_KML = "prepared/sedan-native-sidewalks.kml"
MANIFEST = "manifest-sidewalks.json"
INVENTORY = "sidewalk-inventory.json"
TEMPLATE_ATTRIBUTE = "roadTemplate"
WIDTH_SCALE_ATTRIBUTE = "roadWidthScale"
PAVED_TEMPLATE = "TwoLaneDarkDotted"
PATH_TEMPLATE = "DirtPath1"
SIDEWALK_TEMPLATE = "Sidewalk"
TEMPLATE_WIDTH_UNITS = {"TwoLaneDarkDotted": 35.0, "DirtPath1": 10.0, "Sidewalk": 8.0}
TEMPLATE_WIDTH_IN_TEXTURE = {"TwoLaneDarkDotted": 0.9, "DirtPath1": 0.95, "Sidewalk": 0.9}
METERS_PER_GAME_UNIT = 0.3048
SAMPLE_STEP_M = 5.0
MATCH_TOLERANCE_M = 12.0
MATCH_SHARE = 0.5
FOOTWAY_SAMPLE_STEP_M = 2.0
FOOTWAY_MIN_DISTANCE_M = 1.0
FOOTWAY_MAX_DISTANCE_M = 15.0
FOOTWAY_SHARE = 0.5
URBAN_BUILDING_DISTANCE_M = 25.0
URBAN_LENGTH_SHARE = 0.6
MITER_LIMIT = 1.5
TRIM_TOLERANCE_M = 0.01
MIN_PIECE_LENGTH_M = 3.0
CLIP_MARGIN_M = 0.05
SIDES = ("left", "right")
OFFSET_METERS = (TEMPLATE_WIDTH_UNITS[PAVED_TEMPLATE] + TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE]) / 2 * METERS_PER_GAME_UNIT
SIDEWALK_HALF_METERS = TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE] / 2 * METERS_PER_GAME_UNIT
# Drawn sidewalk ribbon half width (texture-scaled); the extension corner probes track it.
SIDEWALK_RIBBON_HALF_METERS = TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE] * TEMPLATE_WIDTH_IN_TEXTURE[SIDEWALK_TEMPLATE] \
    / 2 * METERS_PER_GAME_UNIT
# The import clips features to this chunk-rounded map rectangle anchored at the AOI south-west
# corner; the inset keeps boundary points inside after the WGS84 round trip.
MAP_CHUNKS = 3
MAP_CHUNK_SPAN_GAME_UNITS = 1280
MAP_SIDE_METERS = MAP_CHUNKS * MAP_CHUNK_SPAN_GAME_UNITS * METERS_PER_GAME_UNIT
MAP_EXTENT_INSET_M = 0.01
MAP_RECTANGLE = (AOI[0] + MAP_EXTENT_INSET_M, AOI[1] + MAP_EXTENT_INSET_M,
                 AOI[0] + MAP_SIDE_METERS - MAP_EXTENT_INSET_M, AOI[1] + MAP_SIDE_METERS - MAP_EXTENT_INSET_M)
VALIDATION_DELTA_M = 1e-6
ROUND_TRIP_TOLERANCE_M = 0.002
POINT_MERGE_M = 1e-9
CUT_EPS_M = 1e-9
RUN_JOIN_TOLERANCE_M = 1e-6
# Opt-in end extension: probes run at most one sidewalk width past a blocker cut, stop at the
# reduced blocker sets, and are skipped when shorter than MIN_EXTENSION_M. A stop by a blocker
# is backed off by EXTENSION_STOP_BACKOFF_M so the end lies strictly outside polygon boundaries.
MAX_EXTENSION_M = 2 * SIDEWALK_HALF_METERS
MIN_EXTENSION_M = 1e-3
EXTENSION_STOP_BACKOFF_M = 1e-4
ORIGIN_TOLERANCE_M = 1e-6
ACCOUNTING_DIGITS = 9
SIDE_SOURCES = ("osm-sidewalk-tag", "osm-footway-line", "rule")


@dataclass
class Road:
    cleabs: str
    nature: str
    template: str
    points: np.ndarray
    width_scale: float | None = None


@dataclass
class OsmLine:
    way_id: int
    name: str | None
    sidewalk: str | None
    points: np.ndarray


@dataclass
class Decision:
    side_source: str
    sides: tuple
    osm_way: int | None = None
    osm_name: str | None = None
    sidewalk_tag: str | None = None
    matched_share: float | None = None
    urban: bool | None = None


def road_width_units(template: str, width_scale: float | None = None) -> float:
    """Template RoadWidth in game units, scaled like the engine scales a roadWidthScale road (WP1156)."""
    width = TEMPLATE_WIDTH_UNITS[template]
    return width if width_scale is None else width * width_scale


def sidewalk_offset(template: str, width_scale: float | None = None) -> float:
    """Sidewalk centreline offset in metres: road half width plus sidewalk half width.

    Scaled roads (WP1156) use the drawn ribbon widths (RoadWidth x RoadWidthInTexture) so the sidewalk
    meets the road edge; unscaled roads keep the WP1151 RoadWidth offsets byte for byte."""
    if width_scale is None:
        return (road_width_units(template) + TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE]) / 2 * METERS_PER_GAME_UNIT
    road = road_width_units(template, width_scale) * TEMPLATE_WIDTH_IN_TEXTURE[template]
    sidewalk = TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE] * TEMPLATE_WIDTH_IN_TEXTURE[SIDEWALK_TEMPLATE]
    return (road + sidewalk) / 2 * METERS_PER_GAME_UNIT


def corridor_radius(template: str, width_scale: float | None = None) -> float:
    return sidewalk_offset(template, width_scale) - TRIM_TOLERANCE_M


def now_iso() -> str:
    return dt.datetime.now().astimezone().isoformat()


def atomic_write(path: Path, payload: bytes) -> None:
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_bytes(payload)
    os.replace(temporary, path)


def dedupe(points) -> np.ndarray:
    pts = np.asarray(points, dtype=float).reshape(-1, 2)
    if len(pts) < 2:
        return pts
    keep = [0]
    for index in range(1, len(pts)):
        if math.hypot(*(pts[index] - pts[keep[-1]])) >= POINT_MERGE_M:
            keep.append(index)
    return pts[keep]


def as_rings(polygon) -> list[np.ndarray]:
    if isinstance(polygon, np.ndarray) and polygon.ndim == 2:
        return [polygon]
    return [np.asarray(ring, dtype=float) for ring in polygon]


def bbox_of(points, pad: float = 0.0) -> tuple[float, float, float, float]:
    pts = np.asarray(points, dtype=float)
    return (float(pts[:, 0].min()) - pad, float(pts[:, 1].min()) - pad,
            float(pts[:, 0].max()) + pad, float(pts[:, 1].max()) + pad)


class Segments:
    """Straight segments with owners and bounding boxes, for prefiltered nearest-segment queries."""

    def __init__(self, starts: np.ndarray, ends: np.ndarray, owners: np.ndarray):
        self.starts = starts
        self.ends = ends
        self.owners = owners
        if len(starts):
            self.bounds = np.column_stack([np.minimum(starts[:, 0], ends[:, 0]), np.minimum(starts[:, 1], ends[:, 1]),
                                           np.maximum(starts[:, 0], ends[:, 0]), np.maximum(starts[:, 1], ends[:, 1])])
        else:
            self.bounds = np.zeros((0, 4))

    @classmethod
    def from_lines(cls, lines, owners=None) -> "Segments":
        starts, ends, own = [], [], []
        for index, raw in enumerate(lines):
            pts = dedupe(raw)
            if len(pts) < 2:
                continue
            starts.append(pts[:-1])
            ends.append(pts[1:])
            owner = index if owners is None else owners[index]
            own.append(np.full(len(pts) - 1, owner, dtype=int))
        if not starts:
            return cls(np.zeros((0, 2)), np.zeros((0, 2)), np.zeros(0, dtype=int))
        return cls(np.vstack(starts), np.vstack(ends), np.concatenate(own))

    def within(self, box):
        b = self.bounds
        mask = (b[:, 0] <= box[2]) & (b[:, 2] >= box[0]) & (b[:, 1] <= box[3]) & (b[:, 3] >= box[1])
        return self.starts[mask], self.ends[mask], self.owners[mask]


def nearest_segment(points, starts, ends):
    """Distance, segment index and parameter of the nearest segment for each point."""
    count = len(points)
    if len(starts) == 0:
        return np.full(count, np.inf), np.full(count, -1), np.zeros(count)
    e = ends - starts
    ee = (e * e).sum(axis=1)
    w = points[:, None, :] - starts[None, :, :]
    with np.errstate(divide="ignore", invalid="ignore"):
        t = np.where(ee[None, :] > 0, (w * e[None, :, :]).sum(axis=2) / ee[None, :], 0.0)
    t = np.clip(t, 0.0, 1.0)
    diff = w - t[:, :, None] * e[None, :, :]
    distance = np.hypot(diff[:, :, 0], diff[:, :, 1])
    index = distance.argmin(axis=1)
    rows = np.arange(count)
    return distance[rows, index], index, t[rows, index]


def sample_line(points, step: float):
    """Evenly spaced positions (at most step apart) and unit directions along a polyline."""
    pts = dedupe(points)
    seg = np.diff(pts, axis=0)
    seglen = np.hypot(seg[:, 0], seg[:, 1])
    cum = np.concatenate([[0.0], np.cumsum(seglen)])
    total = float(cum[-1])
    count = max(1, math.ceil(total / step)) + 1
    arc = np.linspace(0.0, total, count)
    index = np.clip(np.searchsorted(cum, arc, side="right") - 1, 0, len(seg) - 1)
    local = (arc - cum[index]) / seglen[index]
    positions = pts[index] + local[:, None] * seg[index]
    directions = seg[index] / seglen[index][:, None]
    return positions, directions


class SideContext:
    def __init__(self, tagged_lines, tagged, footway_lines, buildings):
        self.tagged_lines = tagged_lines
        self.tagged = tagged
        self.footway_lines = footway_lines
        self.buildings = buildings

    @classmethod
    def build(cls, tagged_lines, footways, buildings) -> "SideContext":
        footway_lines = [dedupe(line) for line in footways]
        building_lines = []
        for polygon in buildings:
            for ring in as_rings(polygon):
                building_lines.append(np.vstack([ring, ring[:1]]))
        return cls(list(tagged_lines), Segments.from_lines([line.points for line in tagged_lines]),
                   [line for line in footway_lines if len(line) >= 2], Segments.from_lines(building_lines))


def tag_decision(positions, directions, ctx: SideContext):
    box = bbox_of(positions, MATCH_TOLERANCE_M)
    starts, ends, owners = ctx.tagged.within(box)
    if len(starts) == 0:
        return None
    distance, index, _ = nearest_segment(positions, starts, ends)
    matched = distance <= MATCH_TOLERANCE_M
    share = float(matched.mean())
    if share < MATCH_SHARE:
        return None
    way_of = owners[index]
    seg = ends - starts
    seg_unit = seg / np.hypot(seg[:, 0], seg[:, 1])[:, None]
    dot = (directions * seg_unit[index]).sum(axis=1)
    candidates = []
    for way in np.unique(way_of[matched]):
        mask = matched & (way_of == way)
        candidates.append((-int(mask.sum()), int(way), int((dot[mask] < 0).sum()), int((dot[mask] > 0).sum())))
    _, way, against, along = min(candidates)
    line = ctx.tagged_lines[way]
    tag = line.sidewalk
    if tag in ("both", "yes"):
        sides = SIDES
    elif tag in ("left", "right"):
        side = tag
        if against > along:
            side = "right" if side == "left" else "left"
        sides = (side,)
    elif tag in ("no", "none", "false"):
        sides = ()
    else:
        return None
    return Decision("osm-sidewalk-tag", sides, osm_way=line.way_id, osm_name=line.name, sidewalk_tag=tag,
                    matched_share=round(share, 4))


def footway_decision(troncon, ctx: SideContext):
    if not ctx.footway_lines:
        return None
    starts, ends = troncon[:-1], troncon[1:]
    troncon_box = bbox_of(troncon, FOOTWAY_MAX_DISTANCE_M)
    sides = set()
    qualifying = False
    for line in ctx.footway_lines:
        lx0, ly0, lx1, ly1 = bbox_of(line)
        if lx0 > troncon_box[2] or lx1 < troncon_box[0] or ly0 > troncon_box[3] or ly1 < troncon_box[1]:
            continue
        positions, _ = sample_line(line, FOOTWAY_SAMPLE_STEP_M)
        distance, index, t = nearest_segment(positions, starts, ends)
        inband = (distance >= FOOTWAY_MIN_DISTANCE_M) & (distance <= FOOTWAY_MAX_DISTANCE_M)
        if inband.mean() < FOOTWAY_SHARE:
            continue
        qualifying = True
        e = (ends - starts)[index]
        nearest_point = starts[index] + t[:, None] * e
        v = positions - nearest_point
        cross = e[:, 0] * v[:, 1] - e[:, 1] * v[:, 0]
        left = int((inband & (cross > 0)).sum())
        right = int((inband & (cross < 0)).sum())
        if left > right:
            sides.add("left")
        elif right > left:
            sides.add("right")
    if not qualifying:
        return None
    return Decision("osm-footway-line", tuple(side for side in SIDES if side in sides))


def rule_decision(positions, ctx: SideContext) -> Decision:
    box = bbox_of(positions, URBAN_BUILDING_DISTANCE_M)
    starts, ends, _ = ctx.buildings.within(box)
    distance, _, _ = nearest_segment(positions, starts, ends)
    share = float((distance <= URBAN_BUILDING_DISTANCE_M).mean())
    urban = share >= URBAN_LENGTH_SHARE
    return Decision("rule", SIDES if urban else (), urban=bool(urban))


def select_sides(points, template: str, ctx: SideContext) -> Decision:
    if template == PATH_TEMPLATE:
        return Decision("path", ())
    troncon = dedupe(points)
    if len(troncon) < 2:
        return Decision("rule", (), urban=False)
    positions, directions = sample_line(troncon, SAMPLE_STEP_M)
    decision = tag_decision(positions, directions, ctx)
    if decision is None:
        decision = footway_decision(troncon, ctx)
    if decision is None:
        decision = rule_decision(positions, ctx)
    return decision


def build_blockers(roads, buildings, water, bridges, paved, delta: float = 0.0) -> dict[str, BlockerIndex]:
    """Blocker sets by step. delta widens (positive) or narrows (negative) every radius and margin."""
    road_capsules = []
    for road in roads:
        pts = dedupe(road.points)
        if len(pts) >= 2:
            road_capsules.extend(corridor_capsules(pts, corridor_radius(road.template, road.width_scale) + delta))
    building_polygons = [Polygon(as_rings(polygon), SIDEWALK_HALF_METERS + CLIP_MARGIN_M + delta)
                         for polygon in buildings]
    water_polygons = [Polygon(as_rings(polygon), SIDEWALK_HALF_METERS + delta) for polygon in water]
    bridge_capsules = []
    for span in bridges:
        pts = dedupe(span)
        if len(pts) >= 2:
            bridge_capsules.extend(corridor_capsules(pts, corridor_radius(PAVED_TEMPLATE) + delta))
    paved_polygons = [Polygon(as_rings(polygon), SIDEWALK_HALF_METERS + delta) for polygon in paved]
    return {"road": BlockerIndex(road_capsules), "building": BlockerIndex(building_polygons),
            "water": BlockerIndex(water_polygons), "bridgeDeck": BlockerIndex(bridge_capsules),
            "pavedArea": BlockerIndex(paved_polygons)}


def drawn_half_width(template: str, width_scale: float | None = None) -> float:
    """Drawn ribbon half width in metres: RoadWidth x InTexture / 2, the edge the engine draws."""
    return road_width_units(template, width_scale) * TEMPLATE_WIDTH_IN_TEXTURE[template] / 2 * METERS_PER_GAME_UNIT


def build_extension_blockers(roads, buildings, water, bridges, paved, delta: float = 0.0) -> dict[str, BlockerIndex]:
    """Stop set for end extension: road and deck capsules at the drawn edge, polygons at their boundary.

    Building margin is CLIP_MARGIN_M; water and paved margins are 0. delta is added to each radius and margin."""
    road_capsules = []
    for road in roads:
        pts = dedupe(road.points)
        if len(pts) >= 2:
            road_capsules.extend(corridor_capsules(pts, drawn_half_width(road.template, road.width_scale) + delta))
    bridge_capsules = []
    for span in bridges:
        pts = dedupe(span)
        if len(pts) >= 2:
            bridge_capsules.extend(corridor_capsules(pts, drawn_half_width(PAVED_TEMPLATE) + delta))
    return {"road": BlockerIndex(road_capsules),
            "building": BlockerIndex([Polygon(as_rings(polygon), CLIP_MARGIN_M + delta) for polygon in buildings]),
            "water": BlockerIndex([Polygon(as_rings(polygon), delta) for polygon in water]),
            "bridgeDeck": BlockerIndex(bridge_capsules),
            "pavedArea": BlockerIndex([Polygon(as_rings(polygon), delta) for polygon in paved])}


def empty_accounting(extend: bool = False) -> dict:
    def step():
        return {"cuts": 0, "lengthMeters": 0.0}
    accounting = {"candidates": {"polylines": 0, "segments": 0, "lengthMeters": 0.0},
                  "trimmedCrossings": step(),
                  "clipped": {"building": step(), "water": step(), "bridgeDeck": step(), "pavedArea": step(),
                              "mapExtent": step()},
                  "droppedShort": {"polylines": 0, "lengthMeters": 0.0},
                  "emitted": {"polylines": 0, "segments": 0, "lengthMeters": 0.0}}
    if extend:
        accounting["extended"] = {"ends": 0, "lengthMeters": 0.0}
    return accounting


def add_into(total: dict, part: dict) -> None:
    for key, value in part.items():
        if isinstance(value, dict):
            add_into(total[key], value)
        else:
            total[key] += value


def cut_runs(piece: np.ndarray, kept: list[np.ndarray]) -> int:
    """Removed runs along one piece: gaps between kept pieces plus removed ends."""
    if not kept:
        return 1
    leading = math.hypot(*(kept[0][0] - piece[0])) > RUN_JOIN_TOLERANCE_M
    trailing = math.hypot(*(kept[-1][-1] - piece[-1])) > RUN_JOIN_TOLERANCE_M
    return len(kept) - 1 + int(leading) + int(trailing)


def blocker_clip(index: BlockerIndex):
    return lambda piece: keep_unblocked(piece, index)


def rectangle_clip(bounds: tuple):
    return lambda piece: clip_rectangle(piece, bounds)


def apply_step(pieces: list[np.ndarray], clip, step: dict) -> list[np.ndarray]:
    out = []
    for piece in pieces:
        before = polyline_length(piece)
        kept = clip(piece)
        removed = before - sum(polyline_length(part) for part in kept)
        if removed > CUT_EPS_M:
            step["cuts"] += cut_runs(piece, kept)
        step["lengthMeters"] += removed
        out.extend(kept)
    return out


def reduced_stops(extend_blockers: dict[str, BlockerIndex]) -> BlockerIndex:
    """Union of the stop sets. Capsules shrink by ORIGIN_TOLERANCE_M so a probe tangent to a drawn edge is not
    blocked at its origin by rounding; a sidewalk corner of a width-scaled road lies exactly on its parent's edge."""
    stops = []
    for index in extend_blockers.values():
        for blocker in index:
            if isinstance(blocker, Capsule):
                blocker = Capsule(blocker.a, blocker.b, blocker.radius - ORIGIN_TOLERANCE_M)
            stops.append(blocker)
    return BlockerIndex(stops)


def probe_reach(origin: np.ndarray, unit: np.ndarray, stops: BlockerIndex) -> float:
    """Distance along unit from origin to the first stop, backed off; 0.0 when origin is blocked or off the map."""
    probe = np.array([origin, origin + unit * MAX_EXTENSION_M])
    within_map = clip_rectangle(probe, MAP_RECTANGLE)
    if not within_map:
        return 0.0
    reach = keep_unblocked(within_map[0], stops)
    if not reach or math.hypot(*(reach[0][0] - origin)) > ORIGIN_TOLERANCE_M:
        return 0.0
    stop = reach[0][-1]
    along = float((stop - origin) @ unit)
    if math.hypot(*(stop - within_map[0][-1])) > ORIGIN_TOLERANCE_M:
        # Polygon boundaries count as blocked, so a stop on one would be rejected by validate_emitted.
        along -= EXTENSION_STOP_BACKOFF_M
    return max(along, 0.0)


def tail_extension(points: np.ndarray, stops: BlockerIndex) -> tuple[np.ndarray, float]:
    """Extend the last point along the terminal segment up to the first stop; returns (points, added length)."""
    if len(points) < 2:
        return points, 0.0
    end = points[-1]
    heading = end - points[-2]
    norm = math.hypot(*heading)
    if norm <= POINT_MERGE_M:
        return points, 0.0
    unit = heading / norm
    lateral = np.array([-unit[1], unit[0]]) * SIDEWALK_RIBBON_HALF_METERS
    # The ribbon corners track the centreline offset by one half width; the shortest reach keeps both clear.
    along = min(probe_reach(end, unit, stops), probe_reach(end + lateral, unit, stops),
                probe_reach(end - lateral, unit, stops))
    if along < MIN_EXTENSION_M:
        return points, 0.0
    new_end = end + unit * along
    if len(points) == 2:
        candidate = np.vstack([points[:1], new_end])
    else:
        candidate = np.vstack([points, new_end])
    clipped = clip_rectangle(candidate, MAP_RECTANGLE)
    if len(clipped) != 1:
        return points, 0.0
    return clipped[0], polyline_length(clipped[0]) - polyline_length(points)


def extend_blocked_ends(piece, stops: BlockerIndex, extend_start: bool, extend_end: bool):
    """Extend the flagged ends of a piece to the stop set; returns (piece, ends extended, added length)."""
    current = np.asarray(piece, dtype=float)
    ends = 0
    added = 0.0
    if extend_end:
        current, grown = tail_extension(current, stops)
        if grown > 0.0:
            ends += 1
            added += grown
    if extend_start:
        reversed_piece, grown = tail_extension(current[::-1], stops)
        if grown > 0.0:
            current = reversed_piece[::-1]
            ends += 1
            added += grown
    return current, ends, added


def is_blocker_cut(point, offset: np.ndarray) -> bool:
    """A piece end made by a blocker cut: not an original polyline end and not on the map edge."""
    at_original_end = min(math.hypot(*(point - offset[0])), math.hypot(*(point - offset[-1])))
    if at_original_end <= ORIGIN_TOLERANCE_M:
        return False
    xmin, ymin, xmax, ymax = MAP_RECTANGLE
    x, y = point
    on_map_edge = min(abs(x - xmin), abs(x - xmax), abs(y - ymin), abs(y - ymax)) <= ORIGIN_TOLERANCE_M
    return not on_map_edge


def extend_cut_pieces(pieces: list[np.ndarray], offset: np.ndarray, stops: BlockerIndex,
                      step: dict) -> list[np.ndarray]:
    out = []
    for piece in pieces:
        extend_start = is_blocker_cut(piece[0], offset)
        extend_end = is_blocker_cut(piece[-1], offset)
        if extend_start or extend_end:
            piece, ends, added = extend_blocked_ends(piece, stops, extend_start, extend_end)
            step["ends"] += ends
            step["lengthMeters"] += added
        out.append(piece)
    return out


def derive_side(points, side: str, blockers: dict[str, BlockerIndex], offset_meters: float = OFFSET_METERS,
                extend_blockers: dict[str, BlockerIndex] | None = None):
    """Offset one side of a troncon and clip it; returns (kept pieces, accounting).

    extend_blockers, when given, holds the reduced blocker sets. Blocker-cut ends are then extended to them."""
    accounting = empty_accounting(extend=extend_blockers is not None)
    troncon = dedupe(points)
    if len(troncon) < 2:
        return [], accounting
    distance = offset_meters if side == "left" else -offset_meters
    offset = clean_offset(offset_polyline(troncon, distance, MITER_LIMIT))
    if len(offset) < 2:
        return [], accounting
    accounting["candidates"] = {"polylines": 1, "segments": len(offset) - 1,
                                "lengthMeters": polyline_length(offset)}
    pieces = [offset]
    pieces = apply_step(pieces, blocker_clip(blockers["road"]), accounting["trimmedCrossings"])
    pieces = apply_step(pieces, blocker_clip(blockers["building"]), accounting["clipped"]["building"])
    pieces = apply_step(pieces, blocker_clip(blockers["water"]), accounting["clipped"]["water"])
    pieces = apply_step(pieces, blocker_clip(blockers["bridgeDeck"]), accounting["clipped"]["bridgeDeck"])
    pieces = apply_step(pieces, blocker_clip(blockers["pavedArea"]), accounting["clipped"]["pavedArea"])
    pieces = apply_step(pieces, rectangle_clip(MAP_RECTANGLE), accounting["clipped"]["mapExtent"])
    if extend_blockers is not None:
        pieces = extend_cut_pieces(pieces, offset, reduced_stops(extend_blockers), accounting["extended"])
    kept = []
    for piece in pieces:
        length = polyline_length(piece)
        if length < MIN_PIECE_LENGTH_M:
            accounting["droppedShort"]["polylines"] += 1
            accounting["droppedShort"]["lengthMeters"] += length
            continue
        kept.append(piece)
        accounting["emitted"]["polylines"] += 1
        accounting["emitted"]["segments"] += len(piece) - 1
        accounting["emitted"]["lengthMeters"] += length
    return kept, accounting


def derive_all(roads: list[Road], ctx: SideContext, blockers: dict[str, BlockerIndex],
               extend_blockers: dict[str, BlockerIndex] | None = None):
    total = empty_accounting(extend=extend_blockers is not None)
    records = []
    polylines = []
    for road in roads:
        troncon = dedupe(road.points)
        decision = select_sides(road.points, road.template, ctx)
        record = {"cleabs": road.cleabs, "nature": road.nature, "roadTemplate": road.template,
                  "lengthMeters": round(polyline_length(troncon), ACCOUNTING_DIGITS),
                  "urban": decision.urban, "osmWay": decision.osm_way, "osmName": decision.osm_name,
                  "sidewalkTag": decision.sidewalk_tag, "matchedShare": decision.matched_share,
                  "sideSource": decision.side_source, "sides": list(decision.sides)}
        offset_meters = OFFSET_METERS
        if road.width_scale is not None:
            offset_meters = sidewalk_offset(road.template, road.width_scale)
            record["roadWidthScale"] = road.width_scale
            record["offsetMeters"] = round(offset_meters, ACCOUNTING_DIGITS)
        emitted_polylines = emitted_segments = 0
        emitted_length = 0.0
        for side in decision.sides:
            pieces, accounting = derive_side(road.points, side, blockers, offset_meters,
                                             extend_blockers=extend_blockers)
            add_into(total, accounting)
            for number, piece in enumerate(pieces, 1):
                length = polyline_length(piece)
                source = "osm" if decision.side_source.startswith("osm") else "rule"
                polylines.append({"id": f"SW-{road.cleabs}-{'L' if side == 'left' else 'R'}-{number}",
                                  "cleabs": road.cleabs, "side": side, "sidewalkSource": decision.side_source,
                                  "source": source, "lengthMeters": length, "points": piece})
                emitted_polylines += 1
                emitted_segments += len(piece) - 1
                emitted_length += length
        record.update({"emittedPolylines": emitted_polylines, "emittedSegments": emitted_segments,
                       "emittedLengthMeters": round(emitted_length, ACCOUNTING_DIGITS)})
        records.append(record)
    return records, polylines, total


def check_ledger(total: dict, tolerance: float = 1e-6) -> None:
    clipped = sum(total["clipped"][name]["lengthMeters"]
                  for name in ("building", "water", "bridgeDeck", "pavedArea", "mapExtent"))
    parts = total["emitted"]["lengthMeters"] + total["trimmedCrossings"]["lengthMeters"] + clipped \
        + total["droppedShort"]["lengthMeters"]
    extended = total.get("extended", {}).get("lengthMeters", 0.0)
    if abs(total["candidates"]["lengthMeters"] + extended - parts) > tolerance:
        raise ValueError(f"length accounting does not add up: {total['candidates']['lengthMeters']} "
                         f"+ {extended} vs {parts}")


def validate_emitted(items: list[dict], blockers: dict[str, BlockerIndex]) -> None:
    """Raises ValueError on duplicate ids, self-intersections or vertices inside a blocker set."""
    ids = [item["id"] for item in items]
    if len(set(ids)) != len(ids):
        raise ValueError("emitted ids are not unique")
    for item in items:
        points = np.asarray(item["points"], dtype=float)
        if self_intersects(points):
            raise ValueError(f"emitted polyline self-intersects: {item['id']}")
        for a, b in zip(points[:-1], points[1:]):
            pair = np.array([a, b])
            for name, index in blockers.items():
                local = index.near(a, b)
                if local and blocked_mask(pair, local).any():
                    raise ValueError(f"emitted polyline {item['id']} enters the {name} blocker set")


def check_round_trip(points) -> None:
    for easting, northing in np.asarray(points, dtype=float):
        lon, lat = to_wgs84(easting, northing)
        back = to_utm(lon, lat)
        if math.hypot(back[0] - easting, back[1] - northing) > ROUND_TRIP_TOLERANCE_M:
            raise ValueError(f"UTM round trip exceeds {ROUND_TRIP_TOLERANCE_M} m at {easting}, {northing}")


def sidewalk_kml(pieces: list[dict]) -> str:
    root = ET.Element(f"{{{KML_NS}}}kml")
    document = ET.SubElement(root, f"{{{KML_NS}}}Document", {"id": SIDEWALKS_SOURCE})
    folder = ET.SubElement(document, f"{{{KML_NS}}}Folder")
    ET.SubElement(folder, f"{{{KML_NS}}}name").text = "sidewalks"
    for piece in pieces:
        placemark = ET.SubElement(folder, f"{{{KML_NS}}}Placemark", {"id": piece["id"]})
        ET.SubElement(placemark, f"{{{KML_NS}}}name").text = piece["id"]
        extended = ET.SubElement(placemark, f"{{{KML_NS}}}ExtendedData")
        values = {"cleabs": piece["cleabs"], "side": piece["side"], "sidewalkSource": piece["sidewalkSource"],
                  "lengthMeters": f"{piece['lengthMeters']:.3f}", TEMPLATE_ATTRIBUTE: SIDEWALK_TEMPLATE}
        for key, value in values.items():
            node = ET.SubElement(extended, f"{{{KML_NS}}}Data", {"name": key})
            ET.SubElement(node, f"{{{KML_NS}}}value").text = value
        geometry = ET.SubElement(placemark, f"{{{KML_NS}}}MultiGeometry")
        line = ET.SubElement(geometry, f"{{{KML_NS}}}LineString")
        ET.SubElement(line, f"{{{KML_NS}}}tessellate").text = "1"
        coordinates = " ".join(f"{lon:.9f},{lat:.9f}" for lon, lat in
                               (to_wgs84(easting, northing) for easting, northing in piece["points"]))
        ET.SubElement(line, f"{{{KML_NS}}}coordinates").text = coordinates
    ET.indent(root, space="  ")
    return '<?xml version="1.0" encoding="UTF-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n"


def derive_manifest(base: dict) -> dict:
    if any(source.get("id") == SIDEWALKS_SOURCE for source in base.get("sources", [])):
        raise ValueError(f"base manifest already carries source {SIDEWALKS_SOURCE}")
    manifest = copy.deepcopy(base)
    manifest.setdefault("sources", []).append({
        "id": SIDEWALKS_SOURCE, "kind": "kml", "path": SIDEWALKS_KML, "role": "vector",
        "label": ("Derived Sedan sidewalks (WP1151): offsets of the clipped native paved road troncons at road half width "
                  "plus sidewalk half width, trimmed at road crossings and clipped against buildings, water and "
                  "bridge decks; sides from OpenStreetMap sidewalk tags where present, else an urban rule; the "
                  f"{TEMPLATE_ATTRIBUTE} attribute names the engine sidewalk template"),
        "attribution": ATTRIBUTION,
    })
    return manifest


def osm_bbox() -> tuple[float, float, float, float]:
    """WGS84 (west, south, east, north) of the g2 AOI with the g2 Overpass padding."""
    pad = 0.0005
    west, south = to_wgs84(AOI[0], AOI[1])
    east, north = to_wgs84(AOI[2], AOI[3])
    return west - pad, south - pad, east + pad, north + pad


def osm_map_url() -> str:
    west, south, east, north = osm_bbox()
    return OSM_MAP_URL.format(west=f"{west:.6f}", south=f"{south:.6f}", east=f"{east:.6f}", north=f"{north:.6f}")


def validate_osm_document(document) -> None:
    if not isinstance(document, dict) or not isinstance(document.get("elements"), list) \
            or not document["elements"]:
        raise ValueError("response has no non-empty elements list")


def summarize_osm(elements: list[dict]) -> dict:
    ways = [element for element in elements if element.get("type") == "way"]
    tags = [element.get("tags") or {} for element in ways]
    return {"elements": len(elements),
            "nodes": sum(1 for element in elements if element.get("type") == "node"),
            "ways": len(ways),
            "relations": sum(1 for element in elements if element.get("type") == "relation"),
            "highwayWays": sum(1 for tag in tags if "highway" in tag),
            "sidewalkTaggedWays": sum(1 for tag in tags if "highway" in tag and "sidewalk" in tag),
            "footwaySidewalkWays": sum(1 for tag in tags
                                       if tag.get("highway") == "footway" and tag.get("footway") == "sidewalk")}


def fetch_osm_map(url: str) -> tuple[bytes, dict]:
    failures = []
    for attempt in range(FETCH_ATTEMPTS):
        if attempt:
            time.sleep(FETCH_RETRY_DELAY_S)
        request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
        try:
            with urllib.request.urlopen(request, timeout=FETCH_TIMEOUT_S) as response:
                payload = response.read()
            document = json.loads(payload)
            validate_osm_document(document)
            return payload, document
        except (OSError, ValueError) as exc:
            failures.append(f"attempt {attempt + 1}: {exc}")
    raise ValueError("OSM map fetch failed: " + "; ".join(failures))


def fetch(out: Path) -> None:
    for name in (OSM_FILE, RECEIPT_FILE):
        if (out / name).exists():
            raise FileExistsError(f"refusing to overwrite {out / name}")
    url = osm_map_url()
    payload, document = fetch_osm_map(url)
    west, south, east, north = osm_bbox()
    stamp = now_iso()
    source = {"name": OSM_SOURCE, "file": OSM_FILE, "url": url,
              "query": (f"map call bbox {west:.6f},{south:.6f},{east:.6f},{north:.6f} (west,south,east,north); "
                        f"{OSM_SELECTION}"),
              "fetchedAt": stamp, "sha256": hashlib.sha256(payload).hexdigest(), "bytes": len(payload)}
    source.update(summarize_osm(document["elements"]))
    receipt = json.dumps({"generated": now_iso(), "sources": [source]}, ensure_ascii=False, indent=2) + "\n"
    (out / "raw").mkdir(parents=True, exist_ok=True)
    atomic_write(out / OSM_FILE, payload)
    atomic_write(out / RECEIPT_FILE, receipt.encode("utf-8"))


def verify_pins() -> dict[str, str]:
    manifest = G2 / "output-manifest.json"
    if sha256_file(manifest) != G2_OUTPUT_MANIFEST_SHA256:
        raise ValueError(f"pin mismatch: {manifest}")
    files = json.loads(manifest.read_text(encoding="utf-8"))["files"]
    for relative, expected in files.items():
        if sha256_file(G2 / relative) != expected:
            raise ValueError(f"pin mismatch: {G2 / relative}")
    return files


def verify_osm_pin(inputs: Path, expect: dict[str, str]) -> tuple[dict, str]:
    receipt = json.loads((inputs / RECEIPT_FILE).read_text(encoding="utf-8"))
    source = next((entry for entry in receipt["sources"] if entry.get("name") == OSM_SOURCE), None)
    if source is None:
        raise ValueError(f"fetch receipt is missing {OSM_SOURCE}")
    digest = sha256_file(inputs / source["file"])
    if digest != source["sha256"] or digest != expect[OSM_SOURCE]:
        raise ValueError(f"pin mismatch: {inputs / source['file']}")
    return source, digest


def parse_expect(items: list[str]) -> dict[str, str]:
    expect = {}
    for item in items:
        name, separator, value = item.partition("=")
        if not separator:
            raise ValueError(f"--expect-sha256 expects NAME=SHA256, got {item}")
        expect[name] = value.strip().lower()
    if set(expect) != {OSM_SOURCE}:
        raise ValueError(f"--expect-sha256 expects exactly {OSM_SOURCE}=SHA256")
    return expect


def parse_coordinates(text: str) -> np.ndarray:
    pairs = [token.split(",") for token in text.split()]
    if not pairs:
        return np.zeros((0, 2))
    return np.array([to_utm(float(pair[0]), float(pair[1])) for pair in pairs], dtype=float)


def load_roads(path: Path) -> list[Road]:
    root = ET.fromstring(path.read_text(encoding="utf-8"))
    ns = {"k": KML_NS}
    roads = []
    for placemark in root.iter(f"{{{KML_NS}}}Placemark"):
        data = {node.get("name"): node.findtext("k:value", default="", namespaces=ns)
                for node in placemark.iterfind("k:ExtendedData/k:Data", ns)}
        template = data.get(TEMPLATE_ATTRIBUTE)
        if template not in (PAVED_TEMPLATE, PATH_TEMPLATE):
            raise ValueError(f"unexpected {TEMPLATE_ATTRIBUTE} for {placemark.get('id')}: {template}")
        coordinates = [node.findtext("k:coordinates", default="", namespaces=ns)
                       for node in placemark.iterfind(".//k:LineString", ns)]
        if len(coordinates) != 1:
            raise ValueError(f"expected one LineString for {placemark.get('id')}")
        scale_text = data.get(WIDTH_SCALE_ATTRIBUTE)
        width_scale = float(scale_text) if scale_text else None
        roads.append(Road(placemark.get("id"), data.get("nature", ""), template, parse_coordinates(coordinates[0]),
                          width_scale))
    return roads


def load_polygons(path: Path) -> list[list[np.ndarray]]:
    root = ET.fromstring(path.read_text(encoding="utf-8"))
    ns = {"k": KML_NS}
    polygons = []
    for element in root.iter(f"{{{KML_NS}}}Polygon"):
        outer = element.findtext("k:outerBoundaryIs/k:LinearRing/k:coordinates", namespaces=ns)
        if outer is None:
            raise ValueError(f"polygon without outerBoundaryIs in {path}")
        rings = [parse_coordinates(outer)]
        for inner in element.iterfind("k:innerBoundaryIs/k:LinearRing/k:coordinates", ns):
            rings.append(parse_coordinates(inner.text or ""))
        polygons.append(rings)
    return polygons


def load_lines(path: Path) -> list[np.ndarray]:
    root = ET.fromstring(path.read_text(encoding="utf-8"))
    ns = {"k": KML_NS}
    lines = []
    for line_string in root.iter(f"{{{KML_NS}}}LineString"):
        lines.append(parse_coordinates(line_string.findtext("k:coordinates", default="", namespaces=ns)))
    return lines


def way_runs(node_ids: list[int], nodes: dict[int, tuple[float, float]]) -> list[np.ndarray]:
    runs, current = [], []
    for node_id in node_ids:
        if node_id in nodes:
            current.append(nodes[node_id])
        else:
            if len(current) >= 2:
                runs.append(np.array(current, dtype=float))
            current = []
    if len(current) >= 2:
        runs.append(np.array(current, dtype=float))
    return runs


def load_osm(path: Path) -> tuple[list[OsmLine], list[np.ndarray]]:
    elements = json.loads(path.read_text(encoding="utf-8"))["elements"]
    nodes = {element["id"]: to_utm(element["lon"], element["lat"])
             for element in elements if element.get("type") == "node"}
    tagged: list[OsmLine] = []
    footways: list[np.ndarray] = []
    for element in elements:
        if element.get("type") != "way":
            continue
        tags = element.get("tags") or {}
        if "highway" in tags and "sidewalk" in tags:
            for run in way_runs(element.get("nodes", []), nodes):
                tagged.append(OsmLine(element["id"], tags.get("name"), tags["sidewalk"], run))
        if tags.get("highway") == "footway" and tags.get("footway") == "sidewalk":
            footways.extend(way_runs(element.get("nodes", []), nodes))
    return tagged, footways


def rules_record() -> dict:
    return {
        "sidewalkSource": SIDEWALKS_SOURCE,
        "sidewalkKml": SIDEWALKS_KML,
        "sidewalkTemplate": SIDEWALK_TEMPLATE,
        "templateAttribute": TEMPLATE_ATTRIBUTE,
        "templateWidths": {name: {"gameUnits": units, "meters": round(units * METERS_PER_GAME_UNIT, 4)}
                           for name, units in TEMPLATE_WIDTH_UNITS.items()},
        "offsetMeters": round(OFFSET_METERS, 4),
        "PAVED_TEMPLATE": PAVED_TEMPLATE,
        "PATH_TEMPLATE": PATH_TEMPLATE,
        "SIDEWALK_TEMPLATE": SIDEWALK_TEMPLATE,
        "METERS_PER_GAME_UNIT": METERS_PER_GAME_UNIT,
        "SAMPLE_STEP_M": SAMPLE_STEP_M,
        "MATCH_TOLERANCE_M": MATCH_TOLERANCE_M,
        "MATCH_SHARE": MATCH_SHARE,
        "FOOTWAY_SAMPLE_STEP_M": FOOTWAY_SAMPLE_STEP_M,
        "FOOTWAY_MIN_DISTANCE_M": FOOTWAY_MIN_DISTANCE_M,
        "FOOTWAY_MAX_DISTANCE_M": FOOTWAY_MAX_DISTANCE_M,
        "FOOTWAY_SHARE": FOOTWAY_SHARE,
        "URBAN_BUILDING_DISTANCE_M": URBAN_BUILDING_DISTANCE_M,
        "URBAN_LENGTH_SHARE": URBAN_LENGTH_SHARE,
        "MITER_LIMIT": MITER_LIMIT,
        "TRIM_TOLERANCE_M": TRIM_TOLERANCE_M,
        "MIN_PIECE_LENGTH_M": MIN_PIECE_LENGTH_M,
        "CLIP_MARGIN_M": CLIP_MARGIN_M,
        "SIDES": list(SIDES),
        "mapExtent": {"xmin": round(MAP_RECTANGLE[0], 4), "ymin": round(MAP_RECTANGLE[1], 4),
                      "xmax": round(MAP_RECTANGLE[2], 4), "ymax": round(MAP_RECTANGLE[3], 4)},
    }


def rounded(value):
    if isinstance(value, dict):
        return {key: rounded(item) for key, item in value.items()}
    if isinstance(value, float):
        return round(value, ACCOUNTING_DIGITS)
    return value


def counts_record(records: list[dict], total: dict, polylines: list[dict]) -> dict:
    paved = [record for record in records if record["roadTemplate"] == PAVED_TEMPLATE]
    paths = [record for record in records if record["roadTemplate"] == PATH_TEMPLATE]
    selected = Counter()
    for record in paved:
        sides = tuple(record["sides"])
        selected["both" if sides == SIDES else (sides[0] if sides else "none")] += 1
    by_source = {}
    for source in ("osm", "rule"):
        mine = [polyline for polyline in polylines if polyline["source"] == source]
        by_source[source] = {"polylines": len(mine), "segments": sum(len(p["points"]) - 1 for p in mine),
                             "lengthMeters": sum(p["lengthMeters"] for p in mine)}
    emitted = total["emitted"]
    counts = {
        "roads": {"paved": len(paved), "path": len(paths)},
        "sides": {source: sum(1 for record in paved if record["sideSource"] == source) for source in SIDE_SOURCES},
        "sidesSelected": {name: selected.get(name, 0) for name in ("both", "left", "right", "none")},
        "candidates": total["candidates"],
        "trimmedCrossings": total["trimmedCrossings"],
        "clipped": total["clipped"],
        "droppedShort": total["droppedShort"],
    }
    if "extended" in total:
        counts["extended"] = {"ends": total["extended"]["ends"],
                              "lengthMeters": total["extended"]["lengthMeters"]}
    counts["emitted"] = {"polylines": emitted["polylines"], "segments": emitted["segments"],
                         "lengthMeters": emitted["lengthMeters"], "bySource": by_source}
    return counts


def build(inputs: Path, expect: dict[str, str]) -> str:
    if inputs.exists() and ((inputs / SIDEWALKS_KML).exists() or any(entry.name != "raw" for entry in inputs.iterdir())):
        raise FileExistsError(f"refusing to write into non-empty {inputs}")
    files = verify_pins()
    receipt_source, osm_hash = verify_osm_pin(inputs, expect)

    (inputs / "prepared").mkdir(parents=True, exist_ok=True)
    for relative in [name for name in files if name.startswith("prepared/")] + [G2_TEXTURES]:
        link_or_copy(G2 / relative, inputs / relative)

    roads = load_roads(G2 / G2_ROADS)
    buildings = load_polygons(G2 / G2_BUILDINGS)
    water = load_polygons(G2 / G2_WATER)
    bridges = load_lines(G2 / G2_BRIDGES)
    paved = load_polygons(G2 / G2_PARKING) + load_polygons(G2 / G2_PEDESTRIAN)
    tagged, footways = load_osm(inputs / OSM_FILE)
    ctx = SideContext.build(tagged, footways, buildings)
    blockers = build_blockers(roads, buildings, water, bridges, paved)
    records, polylines, total = derive_all(roads, ctx, blockers)
    check_ledger(total)

    items = [{"id": polyline["id"], "points": polyline["points"]} for polyline in polylines]
    validate_emitted(items, build_blockers(roads, buildings, water, bridges, paved, delta=-VALIDATION_DELTA_M))
    for polyline in polylines:
        check_round_trip(polyline["points"])

    (inputs / SIDEWALKS_KML).write_text(sidewalk_kml(polylines), encoding="utf-8")
    write_json(inputs / MANIFEST, derive_manifest(json.loads((G2 / G2_MANIFEST).read_text(encoding="utf-8"))))
    inventory = {
        "generated": now_iso(),
        "aoi": {"epsg": 32631, "xmin": AOI[0], "ymin": AOI[1], "xmax": AOI[2], "ymax": AOI[3]},
        "sources": {OSM_SOURCE: receipt_source,
                    "derivedFrom": {"pavedAreasOutputManifestSha256": G2_OUTPUT_MANIFEST_SHA256}},
        "rules": rules_record(),
        "counts": rounded(counts_record(records, total, polylines)),
        "roads": rounded(records),
        "polylines": [{"id": polyline["id"], "cleabs": polyline["cleabs"], "side": polyline["side"],
                       "sidewalkSource": polyline["sidewalkSource"], "source": polyline["source"],
                       "lengthMeters": round(polyline["lengthMeters"], ACCOUNTING_DIGITS),
                       "points": [[round(float(x), 4), round(float(y), 4)] for x, y in polyline["points"]]}
                      for polyline in polylines],
    }
    write_json(inputs / INVENTORY, inventory)

    written = sorted(path.relative_to(inputs).as_posix() for path in inputs.rglob("*")
                     if path.is_file() and path.name != "output-manifest.json")
    write_json(inputs / "output-manifest.json", {
        "derivedFrom": {"pavedAreasOutputManifestSha256": G2_OUTPUT_MANIFEST_SHA256, "raw": {OSM_SOURCE: osm_hash}},
        "files": {name: sha256_file(inputs / name) for name in written},
        "manifestExcludesItself": True,
    })
    emitted = total["emitted"]
    osm_count = sum(1 for polyline in polylines if polyline["source"] == "osm")
    return (f"sidewalks: {emitted['polylines']} polylines, {emitted['segments']} segments, "
            f"{emitted['lengthMeters']:.3f} m (osm {osm_count}, rule {emitted['polylines'] - osm_count})")


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    fetch_parser = commands.add_parser("fetch", help="fetch the OSM map call into <out>/raw")
    fetch_parser.add_argument("--out", required=True, type=Path)
    build_parser = commands.add_parser("build", help="verify pins and derive the sidewalk inputs into <inputs>")
    build_parser.add_argument("--inputs", required=True, type=Path)
    build_parser.add_argument("--expect-sha256", action="append", default=[], metavar="NAME=SHA256",
                              help="expected raw sha256 for osm-map, required")
    args = parser.parse_args(argv)
    try:
        if args.command == "fetch":
            fetch(args.out)
            print(f"wrote {args.out / OSM_FILE} and {args.out / RECEIPT_FILE}")
        else:
            print(build(args.inputs, parse_expect(args.expect_sha256)))
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
