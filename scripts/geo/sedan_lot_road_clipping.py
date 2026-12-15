"""Clips native road polylines at parking-lot boundaries.

Roads that run inside a lot are removed, except streets that run along a lot edge
(kept-edge), important roads (kept-importance) and bridge approaches (kept-bridge).
Clipping works in UTM metres; new vertices are written back as WGS84 tokens.
"""

from __future__ import annotations

import math
import re
import statistics
import sys
from bisect import bisect_right
from collections.abc import Mapping
from dataclasses import dataclass, field
from pathlib import Path
from xml.etree import ElementTree
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sedan_bridges_inputs import to_utm  # noqa: E402
from sedan_tree_detection import Polygon, point_in_polygon, point_in_ring  # noqa: E402
from sedan_trees_inputs import to_wgs84  # noqa: E402

KML_NS = "http://www.opengis.net/kml/2.2"
NS = {"k": KML_NS}

HEADER = (
    '<?xml version="1.0" encoding="UTF-8"?>\n'
    f'<kml xmlns="{KML_NS}">\n'
    '  <Document id="sedan-proof-roads">\n'
    "    <Folder>\n"
    "      <name>roads</name>\n"
)
FOOTER = "    </Folder>\n  </Document>\n</kml>\n"
PLACEMARK = re.compile(r'      <Placemark id="[^"]*">\n.*?\n      </Placemark>\n', re.S)
COORDINATES = re.compile(r"<coordinates>.*?</coordinates>", re.S)

DECISIONS = ("kept-named", "kept-bridge", "kept-importance", "kept-edge", "clipped", "removed")
THROUGH_IMPORTANCE_MAX = 4
EDGE_TIGHT_METERS = 8.0
EDGE_NEAR_METERS = 10.0
EDGE_SHARE = 0.8
EDGE_FAR_METERS = 12.0
EDGE_OUTSIDE_METERS = 20.0
SAMPLE_STEP_METERS = 1.0
MIN_PIECE_METERS = 1.0
DEPTH_CAP_METERS = 60.0
BRIDGE_JOIN_RADIUS_METERS = 30.0
MARCH_STEP_METERS = 0.25


@dataclass
class Road:
    id: str
    attributes: dict[str, str]
    coordinates: list[str]
    block: str = field(default="", repr=False, compare=False)

    @property
    def points_utm(self) -> list[tuple[float, float, float]]:
        return [_utm_point(token) for token in self.coordinates]


@dataclass
class Lot:
    id: str
    outer: list[tuple[float, float]]
    holes: list[list[tuple[float, float]]]


@dataclass
class Decision:
    id: str
    importance: str | None
    decision: str
    lots: list[str]
    inside_meters: float
    total_meters: float
    output_ids: list[str]
    near_meters: float | None = None
    far_meters: float | None = None
    outer_share: float | None = None
    tight_share: float | None = None
    outside_meters: float | None = None
    reason: str | None = None


@dataclass
class _EdgeProfile:
    outer_median: float
    far_median: float
    tight_share: float
    near_share: float


@dataclass
class ClipResult:
    roads: list[Road]
    decisions: list[Decision]
    totals: dict
    rules: dict = field(default_factory=dict)


@dataclass
class _Area:
    index: int
    polygon: Polygon
    bbox: tuple[float, float, float, float]
    edges: list[tuple[tuple[float, float], tuple[float, float]]]
    outer_edges: list[tuple[tuple[float, float], tuple[float, float]]]


def parse_coordinate(text: str) -> tuple[float, float, float]:
    parts = text.split(",")
    if len(parts) not in (2, 3):
        raise ValueError(f"bad coordinate token: {text!r}")
    z = float(parts[2]) if len(parts) == 3 else 0.0
    return float(parts[0]), float(parts[1]), z


def read_roads(kml_text: str) -> list[Road]:
    roads = []
    for match in PLACEMARK.finditer(kml_text):
        block = match.group(0)
        root = ElementTree.fromstring(f'<kml xmlns="{KML_NS}">{block}</kml>')
        placemark = root.find("k:Placemark", NS)
        lines = placemark.findall(".//k:LineString", NS)
        if len(lines) != 1:
            raise ValueError(f"placemark {placemark.get('id')} must hold exactly one LineString")
        attributes = {
            item.get("name"): item.findtext("k:value", default="", namespaces=NS)
            for item in placemark.iterfind("k:ExtendedData/k:Data", NS)
        }
        coordinates = lines[0].findtext("k:coordinates", default="", namespaces=NS).split()
        roads.append(Road(placemark.get("id"), attributes, coordinates, block))
    if write_roads(roads) != kml_text:
        raise ValueError("roads KML is not in the expected layout")
    return roads


def write_roads(roads: list[Road]) -> str:
    return HEADER + "".join(road.block or _render_placemark(road.id, road.attributes, road.coordinates)
                            for road in roads) + FOOTER


def read_lots(kml_text: str) -> list[Lot]:
    root = ElementTree.fromstring(kml_text)
    lots = []
    for placemark in root.iterfind(".//k:Placemark", NS):
        outer = placemark.findtext("k:Polygon/k:outerBoundaryIs/k:LinearRing/k:coordinates", namespaces=NS)
        if outer is None:
            continue
        holes = [
            _ring_utm(boundary.findtext("k:LinearRing/k:coordinates", default="", namespaces=NS))
            for boundary in placemark.iterfind("k:Polygon/k:innerBoundaryIs", NS)
        ]
        lots.append(Lot(placemark.get("id"), _ring_utm(outer), holes))
    return lots


def read_bridge_endpoints(kml_text: str) -> list[tuple[float, float]]:
    root = ElementTree.fromstring(kml_text)
    endpoints = []
    for placemark in root.iterfind(".//k:Placemark", NS):
        text = placemark.findtext("k:LineString/k:coordinates", namespaces=NS)
        if not text:
            continue
        tokens = text.split()
        endpoints.append(_utm_xy(tokens[0]))
        endpoints.append(_utm_xy(tokens[-1]))
    return endpoints


def clip_roads(
    roads: list[Road],
    lots: list[Lot],
    bridge_endpoints=(),
    *,
    through_importance_max: int = THROUGH_IMPORTANCE_MAX,
    edge_tight_meters: float = EDGE_TIGHT_METERS,
    edge_near_meters: float = EDGE_NEAR_METERS,
    edge_share: float = EDGE_SHARE,
    edge_far_meters: float = EDGE_FAR_METERS,
    edge_outside_meters: float = EDGE_OUTSIDE_METERS,
    sample_step_meters: float = SAMPLE_STEP_METERS,
    min_piece_meters: float = MIN_PIECE_METERS,
    depth_cap_meters: float = DEPTH_CAP_METERS,
    bridge_join_radius_meters: float = BRIDGE_JOIN_RADIUS_METERS,
    named_keeps: Mapping[str, str] | None = None,
) -> ClipResult:
    """Clips roads at lot boundaries. A road named in named_keeps (id to reason) is kept intact and decided
    kept-named before any other rule; every other decision is independent of it."""
    named = dict(named_keeps or {})
    areas = [_area(index, lot) for index, lot in enumerate(lots)]
    rules = {
        "namedKeeps": dict(named),
        "throughImportanceMax": through_importance_max,
        "edgeTightMeters": edge_tight_meters,
        "edgeNearMeters": edge_near_meters,
        "edgeShare": edge_share,
        "edgeFarMeters": edge_far_meters,
        "edgeOutsideMeters": edge_outside_meters,
        "sampleStepMeters": sample_step_meters,
        "minPieceMeters": min_piece_meters,
        "depthCapMeters": depth_cap_meters,
        "marchStepMeters": MARCH_STEP_METERS,
        "bridgeJoinRadiusMeters": bridge_join_radius_meters,
    }
    output: list[Road] = []
    decisions: list[Decision] = []
    counts = {name: 0 for name in DECISIONS}
    inside_before = inside_after = removed = 0.0
    input_count = len(roads)

    for road in roads:
        points = _road_points(road)
        road_box = _box(points)
        candidates = [area for area in areas if _overlaps(area.bbox, road_box)]
        subsegments = _split(points, candidates)
        if not any(lot is not None for _, _, lot in subsegments):
            output.append(road)
            continue

        runs = _runs(subsegments)
        lot_ids = sorted({lot for _, _, lot in subsegments if lot is not None})
        inside_runs = [run for inside, run in runs if inside]
        outside_runs = [run for inside, run in runs if not inside]
        inside_length = sum(_length(run) for run in inside_runs)
        total_length = _length(points)
        inside_before += inside_length

        importance = road.attributes.get("importance")
        level = _importance_level(importance)
        outside_length = sum(_length(run) for run in outside_runs)
        edge = None
        if road.id in named:
            decision = "kept-named"
        elif any(_near_point(point, bridge_endpoints, bridge_join_radius_meters) for point in points):
            decision = "kept-bridge"
        elif level is not None and level <= through_importance_max:
            decision = "kept-importance"
        else:
            samples = _samples(inside_runs, sample_step_meters, candidates)
            profile = _edge_profile(samples, areas, depth_cap_meters, edge_tight_meters, edge_near_meters)
            if profile is not None and profile.far_median >= edge_far_meters \
                    and profile.near_share >= edge_share \
                    and (profile.tight_share >= edge_share or outside_length >= edge_outside_meters):
                decision = "kept-edge"
                edge = profile
            else:
                decision = None

        if decision is not None:
            output.append(road)
            output_ids = [road.id]
            after = inside_length
        else:
            pieces = []
            for index, run in enumerate(r for r in outside_runs if _length(r) >= min_piece_meters):
                piece_id = f"{road.id}_{_suffix(index)}"
                pieces.append((piece_id, run, _piece(road, piece_id, run)))
            decision = "clipped" if pieces else "removed"
            output.extend(piece for _, _, piece in pieces)
            output_ids = [piece_id for piece_id, _, _ in pieces]
            after = sum(_inside_length(run, candidates) for _, run, _ in pieces)
            removed += total_length - sum(_length(run) for _, run, _ in pieces)
        inside_after += after
        counts[decision] += 1
        decisions.append(Decision(
            id=road.id,
            importance=importance,
            decision=decision,
            lots=[lots[index].id for index in lot_ids],
            inside_meters=round(inside_length, 1),
            total_meters=round(total_length, 1),
            output_ids=output_ids,
            near_meters=None if edge is None else round(edge.outer_median, 1),
            far_meters=None if edge is None else round(edge.far_median, 1),
            outer_share=None if edge is None else round(edge.near_share, 3),
            tight_share=None if edge is None else round(edge.tight_share, 3),
            outside_meters=None if edge is None else round(outside_length, 1),
            reason=named.get(road.id) if decision == "kept-named" else None,
        ))

    totals = {
        "inputPlacemarks": input_count,
        "outputPlacemarks": len(output),
        "roadsTouchingLots": len(decisions),
        "byDecision": counts,
        "insideLengthBeforeMeters": round(inside_before, 1),
        "insideLengthAfterMeters": round(inside_after, 1),
        "removedLengthMeters": round(removed, 1),
    }
    return ClipResult(output, decisions, totals, rules)


def receipt_record(result: ClipResult, **inputs) -> dict:
    return {
        "inputs": dict(inputs),
        "rules": dict(result.rules),
        "totals": result.totals,
        "decisions": [
            {
                "id": decision.id,
                "importance": decision.importance,
                "decision": decision.decision,
                "lots": list(decision.lots),
                "insideMeters": decision.inside_meters,
                "totalMeters": decision.total_meters,
                "outputIds": list(decision.output_ids),
                "nearMeters": decision.near_meters,
                "farMeters": decision.far_meters,
                "outerShare": decision.outer_share,
                "tightShare": decision.tight_share,
                "outsideMeters": decision.outside_meters,
                "reason": decision.reason,
            }
            for decision in result.decisions
        ],
    }


def road_runs(road: Road, lots: list[Lot]) -> list[tuple[bool, list[tuple[float, float, float]]]]:
    """Splits a road at lot boundaries, as clip_roads does: (inside any lot, UTM x, y, z points) in line order."""
    points = _road_points(road)
    if not points:
        return []
    areas = [_area(index, lot) for index, lot in enumerate(lots)]
    candidates = [area for area in areas if _overlaps(area.bbox, _box(points))]
    return [(inside, [(x, y, z) for x, y, z, _ in run]) for inside, run in _runs(_split(points, candidates))]


def _utm_xy(token: str) -> tuple[float, float]:
    lon, lat, _ = parse_coordinate(token)
    return to_utm(lon, lat)


def _utm_point(token: str) -> tuple[float, float, float]:
    lon, lat, z = parse_coordinate(token)
    x, y = to_utm(lon, lat)
    return x, y, z


def _ring_utm(text: str) -> list[tuple[float, float]]:
    ring = [_utm_xy(token) for token in text.split()]
    if len(ring) > 1 and ring[0] == ring[-1]:
        ring = ring[:-1]
    return ring


def _area(index: int, lot: Lot) -> _Area:
    outer_edges = list(zip(lot.outer, lot.outer[1:] + lot.outer[:1]))
    edges = list(outer_edges)
    for hole in lot.holes:
        edges.extend(zip(hole, hole[1:] + hole[:1]))
    xs = [x for x, _ in lot.outer]
    ys = [y for _, y in lot.outer]
    return _Area(index, Polygon(list(lot.outer), [list(hole) for hole in lot.holes]),
                 (min(xs), min(ys), max(xs), max(ys)), edges, outer_edges)


def _road_points(road: Road) -> list[tuple]:
    points = []
    for token in road.coordinates:
        x, y, z = _utm_point(token)
        points.append((x, y, z, token))
    return points


def _box(points) -> tuple[float, float, float, float]:
    xs = [point[0] for point in points]
    ys = [point[1] for point in points]
    return min(xs), min(ys), max(xs), max(ys)


def _overlaps(a, b) -> bool:
    return a[0] <= b[2] and b[0] <= a[2] and a[1] <= b[3] and b[1] <= a[3]


def _at(a, b, t: float) -> tuple:
    if t <= 0.0:
        return a
    if t >= 1.0:
        return b
    return (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t, None)


def _crossings(a, b, areas) -> list[float]:
    rx, ry = b[0] - a[0], b[1] - a[1]
    ts = []
    for area in areas:
        for (cx, cy), (ex, ey) in area.edges:
            sx, sy = ex - cx, ey - cy
            denominator = rx * sy - ry * sx
            if abs(denominator) < 1e-12:
                continue
            qx, qy = cx - a[0], cy - a[1]
            t = (qx * sy - qy * sx) / denominator
            u = (qx * ry - qy * rx) / denominator
            if 0.0 < t < 1.0 and 0.0 <= u <= 1.0:
                ts.append(t)
    return sorted(ts)


def _lot_at(x: float, y: float, areas) -> int | None:
    for area in areas:
        if area.bbox[0] <= x <= area.bbox[2] and area.bbox[1] <= y <= area.bbox[3] \
                and point_in_polygon(x, y, area.polygon):
            return area.index
    return None


def _split(points, areas) -> list[tuple]:
    """Splits the polyline at lot boundary crossings; each sub-segment carries its lot index or None."""
    subsegments = []
    for a, b in zip(points, points[1:]):
        if a[0] == b[0] and a[1] == b[1]:
            continue
        cuts = [0.0] + _crossings(a, b, areas) + [1.0]
        for t0, t1 in zip(cuts, cuts[1:]):
            if t1 <= t0:
                continue
            middle = _at(a, b, (t0 + t1) / 2)
            subsegments.append((_at(a, b, t0), _at(a, b, t1), _lot_at(middle[0], middle[1], areas)))
    return subsegments


def _runs(subsegments) -> list[tuple[bool, list]]:
    runs: list[tuple[bool, list]] = []
    for start, end, lot in subsegments:
        inside = lot is not None
        if runs and runs[-1][0] == inside:
            runs[-1][1].append(end)
        else:
            runs.append((inside, [start, end]))
    return runs


def _length(points) -> float:
    return sum(math.hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(points, points[1:]))


def _inside_length(points, areas) -> float:
    return sum(_length(run) for inside, run in _runs(_split(points, areas)) if inside)


def _samples(inside_runs, step: float, areas) -> list[tuple[float, float, float, float, int]]:
    samples = []
    for run in inside_runs:
        lengths = [math.hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(run, run[1:])]
        cumulative = [0.0]
        for length in lengths:
            cumulative.append(cumulative[-1] + length)
        total = cumulative[-1]
        count = max(1, round(total / step))
        for i in range(count):
            distance = (i + 0.5) * total / count
            j = min(max(bisect_right(cumulative, distance) - 1, 0), len(lengths) - 1)
            a, b = run[j], run[j + 1]
            t = (distance - cumulative[j]) / lengths[j]
            x, y = a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t
            lot = _lot_at(x, y, areas)
            if lot is None:
                continue
            dx, dy = (b[0] - a[0]) / lengths[j], (b[1] - a[1]) / lengths[j]
            samples.append((x, y, -dy, dx, lot))
    return samples


def _march(polygon: Polygon, x: float, y: float, dx: float, dy: float, step: float, cap: float):
    """Returns (distance to leave the lot, whether the exit lies outside the outer ring)."""
    for k in range(1, round(cap / step) + 1):
        qx, qy = x + dx * step * k, y + dy * step * k
        if not point_in_polygon(qx, qy, polygon):
            return step * k, not point_in_ring(qx, qy, polygon.outer)
    return cap, False


def _segment_distance(x: float, y: float, a: tuple[float, float], b: tuple[float, float]) -> float:
    dx, dy = b[0] - a[0], b[1] - a[1]
    length_squared = dx * dx + dy * dy
    if length_squared == 0.0:
        return math.hypot(x - a[0], y - a[1])
    t = min(max(((x - a[0]) * dx + (y - a[1]) * dy) / length_squared, 0.0), 1.0)
    return math.hypot(x - (a[0] + dx * t), y - (a[1] + dy * t))


def _edge_profile(samples, areas, cap: float, tight: float, near: float) -> _EdgeProfile | None:
    """Per sample: distance to the outer ring and the larger perpendicular exit depth."""
    if not samples:
        return None
    outer_values, far_values, tight_count, near_count = [], [], 0, 0
    for x, y, nx, ny, lot in samples:
        area = areas[lot]
        outer = min(_segment_distance(x, y, a, b) for a, b in area.outer_edges)
        left = _march(area.polygon, x, y, nx, ny, MARCH_STEP_METERS, cap)[0]
        right = _march(area.polygon, x, y, -nx, -ny, MARCH_STEP_METERS, cap)[0]
        outer_values.append(outer)
        far_values.append(max(left, right))
        tight_count += outer <= tight
        near_count += outer <= near
    count = len(samples)
    return _EdgeProfile(statistics.median(outer_values), statistics.median(far_values),
                        tight_count / count, near_count / count)


def _near_point(point, endpoints, radius: float) -> bool:
    return any(math.hypot(point[0] - ex, point[1] - ey) <= radius for ex, ey in endpoints)


def _importance_level(text: str | None) -> int | None:
    try:
        return int(text)
    except (TypeError, ValueError):
        return None


def _suffix(index: int) -> str:
    text = ""
    number = index + 1
    while number:
        number, remainder = divmod(number - 1, 26)
        text = chr(ord("a") + remainder) + text
    return text


def _format_token(x: float, y: float, z: float) -> str:
    lon, lat = to_wgs84(x, y)
    return f"{lon:.8f},{lat:.8f},{z:.1f}"


def _piece(road: Road, piece_id: str, run) -> Road:
    coordinates = [point[3] if point[3] is not None else _format_token(point[0], point[1], point[2])
                   for point in run]
    return Road(piece_id, dict(road.attributes), coordinates, _piece_block(road, piece_id, coordinates))


def _piece_block(road: Road, piece_id: str, coordinates: list[str]) -> str:
    if not road.block:
        return _render_placemark(piece_id, road.attributes, coordinates)
    text = road.block.replace(f'<Placemark id="{road.id}">', f'<Placemark id="{piece_id}">', 1)
    text = text.replace(f"<name>{road.id}</name>", f"<name>{piece_id}</name>", 1)
    return COORDINATES.sub(lambda _: "<coordinates>" + " ".join(coordinates) + "</coordinates>", text, count=1)


def _attr(text: str) -> str:
    return escape(text, {'"': "&quot;"})


def _render_placemark(road_id: str, attributes: dict[str, str], coordinates: list[str]) -> str:
    data = "".join(
        f'          <Data name="{_attr(name)}">\n'
        f"            <value>{escape(value)}</value>\n"
        "          </Data>\n"
        for name, value in attributes.items())
    return (
        f'      <Placemark id="{_attr(road_id)}">\n'
        f"        <name>{escape(road_id)}</name>\n"
        "        <ExtendedData>\n"
        f"{data}"
        "        </ExtendedData>\n"
        "        <MultiGeometry>\n"
        "          <LineString>\n"
        "            <tessellate>1</tessellate>\n"
        f"            <coordinates>{escape(' '.join(coordinates))}</coordinates>\n"
        "          </LineString>\n"
        "        </MultiGeometry>\n"
        "      </Placemark>\n"
    )
