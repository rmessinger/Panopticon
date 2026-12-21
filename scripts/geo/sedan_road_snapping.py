"""Joins free road ends that stop a few metres short of another road (WP1247).

Source road data has near-miss dangling ends: a road's free end stops short of a neighbouring
road instead of joining it. This step runs on the native road lines before the lot clip, so only
source ends are joined; the ends the lot clip creates are left as they are. Width annotation and
the sidewalks derived from the widths file both see the joined network. For each free end E (no
other vertex within VERTEX_EPSILON_M):

- the nearest point P on any other road line (never the same line) within SNAP_TOLERANCE_M is
  found; if none is in range, the end is a true dead end and is left alone;
- P becomes a vertex of the target line, unless an existing target vertex lies within
  VERTEX_EPSILON_M of P, in which case that vertex is used; the dangling line gets the same
  coordinate token appended (or prepended at its start), so both lines share an identical vertex;
- an end closer than VERTEX_EPSILON_M to the target line is joined by inserting E itself;
- existing vertices never move, no new segment is shorter than VERTEX_EPSILON_M, attributes and
  ids are kept, and ends within BOUNDARY_MARGIN_M of the boundary (or outside it) are skipped.

Passes repeat until nothing changes, so a second call on the output changes nothing.
"""

from __future__ import annotations

import dataclasses
import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sedan_trees_inputs import to_wgs84  # noqa: E402

# Largest free-end gap joined. Measured on the r6 inputs-v5 final roads: the 1x near-misses are
# 3.4-5.96 m and 8.5-20.6 m (none in 6-8 m); at 2x a continuous tail runs past 8 m, so 6 m takes
# every 1x near-miss and the bulk of the 2x cluster without reaching into the tail.
SNAP_TOLERANCE_M = 6.0
# Vertices closer than this are one vertex, and no new segment is shorter than this.
VERTEX_EPSILON_M = 0.05
# Free ends this close to (or beyond) the boundary are left alone.
BOUNDARY_MARGIN_M = 0.5
MAX_PASSES = 10


class _Line:
    def __init__(self, road):
        self.road = road
        self.verts: list[list] = []  # [serial, token, x, y, z] in line order
        self.changed = False


class _VertexIndex:
    """Grid of every vertex, so the free-end test and coincidence checks stay fast."""

    def __init__(self):
        self.cells: dict[tuple[int, int], list[tuple[int, float, float]]] = {}

    @staticmethod
    def _key(x, y):
        return (math.floor(x / VERTEX_EPSILON_M), math.floor(y / VERTEX_EPSILON_M))

    def add(self, serial, x, y):
        self.cells.setdefault(self._key(x, y), []).append((serial, x, y))

    def has_other_within(self, x, y, serial):
        cx, cy = self._key(x, y)
        for i in (-1, 0, 1):
            for j in (-1, 0, 1):
                for other, ox, oy in self.cells.get((cx + i, cy + j), ()):
                    if other != serial and math.hypot(ox - x, oy - y) < VERTEX_EPSILON_M:
                        return True
        return False


def _on_or_outside(x, y, rect):
    west, south, east, north = rect
    if not (west <= x <= east and south <= y <= north):
        return True
    return min(abs(x - west), abs(x - east), abs(y - south), abs(y - north)) < BOUNDARY_MARGIN_M


def _segment(p, a, b):
    """Distance from p to segment ab, and the foot point parameter t and foot coordinates."""
    dx, dy = b[2] - a[2], b[3] - a[3]
    length2 = dx * dx + dy * dy
    t = 0.0 if length2 == 0 else max(0.0, min(1.0, ((p[0] - a[2]) * dx + (p[1] - a[3]) * dy) / length2))
    fx, fy = a[2] + t * dx, a[3] + t * dy
    return math.hypot(p[0] - fx, p[1] - fy), t, fx, fy


class _Snapper:
    def __init__(self, roads, tolerance_m, boundary):
        self.tolerance = tolerance_m
        self.boundary = boundary
        self.index = _VertexIndex()
        self.serial = 0
        self.lines = []
        for road in roads:
            line = _Line(road)
            for (x, y, z), token in zip(road.points_utm, road.coordinates):
                line.verts.append([self._next(), token, x, y, z])
                self.index.add(line.verts[-1][0], x, y)
            self.lines.append(line)
        self.records: list[dict] = []

    def _next(self):
        self.serial += 1
        return self.serial

    def _add_vertex(self, line_index, position, vertex):
        """Inserts a vertex (given as serial-less list) at position, with a fresh serial."""
        new = [self._next(), vertex[1], vertex[2], vertex[3], vertex[4]]
        self.lines[line_index].verts.insert(position, new)
        self.lines[line_index].changed = True
        self.index.add(new[0], new[2], new[3])
        return new

    def _nearest(self, end, own):
        best = None
        for li, line in enumerate(self.lines):
            if li == own:
                continue
            verts = line.verts
            for j in range(len(verts) - 1):
                a, b = verts[j], verts[j + 1]
                if max(a[2], b[2]) + self.tolerance < end[2] or min(a[2], b[2]) - self.tolerance > end[2]:
                    continue
                if max(a[3], b[3]) + self.tolerance < end[3] or min(a[3], b[3]) - self.tolerance > end[3]:
                    continue
                d, t, fx, fy = _segment((end[2], end[3]), a, b)
                if d <= self.tolerance and (best is None or d < best[0]):
                    best = (d, li, j, t, fx, fy)
        return best

    def try_end(self, li, which):
        line = self.lines[li]
        position = 0 if which == "start" else len(line.verts) - 1
        end = line.verts[position]
        if self.index.has_other_within(end[2], end[3], end[0]):
            return False
        if self.boundary is not None and _on_or_outside(end[2], end[3], self.boundary):
            return False
        best = self._nearest(end, li)
        if best is None:
            return False
        d, tli, j, t, fx, fy = best
        target = self.lines[tli]
        a, b = target.verts[j], target.verts[j + 1]
        record = {"cleabs": line.road.id, "end": which, "target": target.road.id,
                  "distanceMeters": round(d, 4), "point": [round(end[2], 3), round(end[3], 3)]}

        if d < VERTEX_EPSILON_M:
            self._add_vertex(tli, j + 1, end)
            record["mode"] = "touch"
            self.records.append(record)
            return True

        shared = next((v for v in (a, b) if math.hypot(v[2] - fx, v[3] - fy) < VERTEX_EPSILON_M), None)
        if shared is not None:
            new_xy = (shared[2], shared[3])
            token, z = shared[1], shared[4]
            record["mode"] = "existing-vertex"
        else:
            new_xy = (fx, fy)
            z = a[4] + t * (b[4] - a[4])
            lon, lat = to_wgs84(fx, fy)
            token = f"{lon:.8f},{lat:.8f},{z:.1f}"
            record["mode"] = "inserted"
        if math.hypot(new_xy[0] - end[2], new_xy[1] - end[3]) < VERTEX_EPSILON_M:
            return False  # would create a segment shorter than the minimum

        if record["mode"] == "inserted":
            self._add_vertex(tli, j + 1, [None, token, fx, fy, z])
        appended = [None, token, new_xy[0], new_xy[1], z]
        if which == "start":
            self._add_vertex(li, 0, appended)
        else:
            self._add_vertex(li, len(line.verts), appended)
        self.records.append(record)
        return True

    def run(self):
        for _ in range(MAX_PASSES):
            changed = 0
            for li, line in enumerate(self.lines):
                if len(line.verts) < 2:
                    continue
                for which in ("start", "end"):
                    if len(line.verts) >= 2 and self.try_end(li, which):
                        changed += 1
            if not changed:
                return
        raise RuntimeError(f"road snapping did not settle within {MAX_PASSES} passes")

    def result(self):
        roads = []
        for line in self.lines:
            if not line.changed:
                roads.append(line.road)
                continue
            roads.append(dataclasses.replace(line.road, coordinates=[v[1] for v in line.verts], block=""))
        return roads


def snap_dangling_ends(roads, tolerance_m: float = SNAP_TOLERANCE_M, boundary=None):
    """Joins free road ends to the nearest other road within tolerance_m.

    roads: lot-clip Road objects (id, attributes, coordinates as WGS84 tokens).
    boundary: optional (west, south, east, north) in EPSG:32631; ends on or outside it are skipped.
    Returns (roads, records): one record per snapped end, with cleabs, end, target, mode
    ("inserted", "existing-vertex" or "touch"), distanceMeters and the end's UTM point.
    """
    if not tolerance_m > VERTEX_EPSILON_M:
        raise ValueError("snapping tolerance must exceed the vertex epsilon")
    snapper = _Snapper(roads, tolerance_m, boundary)
    snapper.run()
    return snapper.result(), snapper.records


def summarize(records: list[dict]) -> dict:
    counts: dict[str, int] = {}
    for record in records:
        counts[record["mode"]] = counts.get(record["mode"], 0) + 1
    return {"snapped": len(records), "byMode": dict(sorted(counts.items())),
            "toleranceMeters": SNAP_TOLERANCE_M}
