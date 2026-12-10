"""Planar geometry for the Sedan sidewalk inputs (r6-g3, WP1151).

Pure Python and numpy. Coordinates are planar metres in float64 arrays shaped (N, 2).
Left of travel for edge direction (dx, dy) is the normal (-dy, dx).
"""

from __future__ import annotations

import math
from dataclasses import dataclass

import numpy as np

EPS = 1e-12
POINT_MERGE = 1e-9
RING_CLOSE = 1e-6
CUT_MERGE = 1e-6
ANGLE_TOL = 1e-9
MITER_EPS = 1e-12


@dataclass(frozen=True)
class Capsule:
    """Blocked set: points at distance < radius from segment a-b (boundary not blocked)."""

    a: tuple[float, float]
    b: tuple[float, float]
    radius: float

    def __post_init__(self):
        object.__setattr__(self, "a", (float(self.a[0]), float(self.a[1])))
        object.__setattr__(self, "b", (float(self.b[0]), float(self.b[1])))
        object.__setattr__(self, "radius", float(self.radius))

    def bounds(self):
        r = self.radius
        return (
            min(self.a[0], self.b[0]) - r,
            min(self.a[1], self.b[1]) - r,
            max(self.a[0], self.b[0]) + r,
            max(self.a[1], self.b[1]) + r,
        )


@dataclass(frozen=True)
class Polygon:
    """Blocked set: interior of rings[0] minus rings[1:] (boundary blocked), plus a band of
    width margin around every ring edge."""

    rings: tuple[np.ndarray, ...]
    margin: float = 0.0

    def __post_init__(self):
        object.__setattr__(self, "rings", tuple(_open_ring(r) for r in self.rings))
        object.__setattr__(self, "margin", float(self.margin))

    def bounds(self):
        exterior = self.rings[0]
        m = self.margin
        return (
            float(exterior[:, 0].min()) - m,
            float(exterior[:, 1].min()) - m,
            float(exterior[:, 0].max()) + m,
            float(exterior[:, 1].max()) + m,
        )


def _open_ring(ring):
    pts = _as_points(ring)
    if len(pts) > 1 and np.hypot(*(pts[-1] - pts[0])) <= EPS:
        pts = pts[:-1]
    return pts


def _as_points(points):
    arr = np.asarray(points, dtype=float)
    if arr.size == 0:
        return np.zeros((0, 2))
    if arr.ndim != 2 or arr.shape[1] != 2:
        raise ValueError("points must have shape (N, 2)")
    return arr


def _point(value):
    arr = np.asarray(value, dtype=float)
    if arr.shape != (2,):
        raise ValueError("point must have shape (2,)")
    return arr


def _cross(u, v):
    return u[..., 0] * v[..., 1] - u[..., 1] * v[..., 0]


def _norm(v):
    return np.hypot(v[..., 0], v[..., 1])


def _dedupe_consecutive(points, tol=POINT_MERGE):
    pts = _as_points(points)
    if len(pts) < 2:
        return pts
    keep = [0]
    for i in range(1, len(pts)):
        if np.hypot(*(pts[i] - pts[keep[-1]])) >= tol:
            keep.append(i)
    return pts[keep]


def _left_normals(edges):
    lengths = _norm(edges)
    return np.column_stack([-edges[:, 1], edges[:, 0]]) / lengths[:, None]


def _join(point, n1, n2, distance, miter_limit):
    denom = 1.0 + float(n1 @ n2)
    if denom < MITER_EPS:
        return [point + distance * n1, point + distance * n2]
    miter = (n1 + n2) / denom
    if math.hypot(miter[0], miter[1]) > miter_limit:
        return [point + distance * n1, point + distance * n2]
    return [point + distance * miter]


def offset_polyline(points, distance, miter_limit=1.5):
    """Offset left for positive distance, right for negative. Miter joins, bevel when sharp."""
    pts = _dedupe_consecutive(points)
    d = float(distance)
    if len(pts) < 2:
        return np.zeros((0, 2))
    if len(pts) >= 4 and np.hypot(*(pts[-1] - pts[0])) <= RING_CLOSE:
        ring = pts[:-1]
        normals = _left_normals(np.roll(ring, -1, axis=0) - ring)
        out = []
        for i in range(len(ring)):
            out.extend(_join(ring[i], normals[i - 1], normals[i], d, miter_limit))
        out.append(out[0])
        return np.array(out)
    normals = _left_normals(np.diff(pts, axis=0))
    out = [pts[0] + d * normals[0]]
    for i in range(1, len(pts) - 1):
        out.extend(_join(pts[i], normals[i - 1], normals[i], d, miter_limit))
    out.append(pts[-1] + d * normals[-1])
    return np.array(out)


def _segment_hits(p, r, q0, q1):
    """Closed intersection of segment p+t*r (t in [0,1]) with segments q0[k]-q1[k].

    Returns (hit mask, point per segment). Collinear overlaps report the overlap end nearest p+r.
    """
    s = q1 - q0
    w = q0 - p
    den = _cross(r, s)
    lr = math.hypot(r[0], r[1])
    lr2 = lr * lr
    ls = _norm(s)
    nonpar = np.abs(den) > ANGLE_TOL * lr * ls
    with np.errstate(divide="ignore", invalid="ignore"):
        t = _cross(w, s) / den
        u = _cross(w, r) / den
    proper = nonpar & (t >= -ANGLE_TOL) & (t <= 1 + ANGLE_TOL) & (u >= -ANGLE_TOL) & (u <= 1 + ANGLE_TOL)
    collinear = (~nonpar) & (np.abs(_cross(w, r)) <= ANGLE_TOL * max(lr, 1.0))
    tq0 = (w @ r) / lr2
    tq1 = ((q1 - p) @ r) / lr2
    lo = np.maximum(0.0, np.minimum(tq0, tq1))
    hi = np.minimum(1.0, np.maximum(tq0, tq1))
    overlap = collinear & (lo <= hi + ANGLE_TOL)
    hit = proper | overlap
    param = np.where(proper, t, hi)
    points = p + np.where(hit, param, 0.0)[:, None] * r
    return hit, points


def _folds(a1, a2):
    """Adjacent edge vectors that reverse direction along one line (overlap beyond the shared vertex)."""
    collinear = np.abs(_cross(a1, a2)) <= ANGLE_TOL * _norm(a1) * _norm(a2)
    return collinear & ((a1 * a2).sum(axis=1) < 0)


def _next_fix(pts):
    starts, ends = pts[:-1], pts[1:]
    edges = ends - starts
    if len(edges) >= 2:
        fold = _folds(edges[:-1], edges[1:])
        if fold.any():
            k = int(np.argmax(fold))
            return np.delete(pts, k + 1, axis=0)
    for i in range(len(edges) - 2):
        hit, points = _segment_hits(starts[i], edges[i], starts[i + 2 :], ends[i + 2 :])
        if hit.any():
            k = int(np.argmax(hit))
            j = i + 2 + k
            return np.vstack([pts[: i + 1], points[k : k + 1], pts[j + 1 :]])
    return None


def clean_offset(points):
    """Remove self-intersections from an open polyline by dropping folds and cutting loops."""
    pts = _dedupe_consecutive(points)
    while len(pts) >= 2:
        fixed = _next_fix(pts)
        if fixed is None:
            return pts
        pts = _dedupe_consecutive(fixed)
    return np.zeros((0, 2))


def self_intersects(points):
    pts = _dedupe_consecutive(points)
    if len(pts) < 2:
        return False
    starts, ends = pts[:-1], pts[1:]
    edges = ends - starts
    if len(edges) >= 2 and _folds(edges[:-1], edges[1:]).any():
        return True
    for i in range(len(edges) - 2):
        hit, _ = _segment_hits(starts[i], edges[i], starts[i + 2 :], ends[i + 2 :])
        if hit.any():
            return True
    return False


def polyline_length(points):
    pts = _as_points(points)
    if len(pts) < 2:
        return 0.0
    return float(np.sum(_norm(np.diff(pts, axis=0))))


def corridor_capsules(centerline, radius):
    pts = _as_points(centerline)
    return [Capsule(tuple(a), tuple(b), float(radius)) for a, b in zip(pts[:-1], pts[1:])]


def _linear_bounds(c0, c1, lo, hi):
    """Parameters t with lo < c0 + c1*t < hi, as (tmin, tmax), or None when empty."""
    if c1 == 0.0:
        return (-math.inf, math.inf) if lo <= c0 <= hi else None
    t1 = (lo - c0) / c1
    t2 = (hi - c0) / c1
    return (min(t1, t2), max(t1, t2))


def _clip(lo, hi):
    lo = max(0.0, lo)
    hi = min(1.0, hi)
    return (lo, hi) if hi - lo > EPS else None


def _disc_interval(a, d, centre, r):
    w = a - centre
    qa = float(d @ d)
    qb = 2.0 * float(w @ d)
    qc = float(w @ w) - r * r
    disc = qb * qb - 4.0 * qa * qc
    if disc <= 0.0:
        return None
    root = math.sqrt(disc)
    return _clip((-qb - root) / (2.0 * qa), (-qb + root) / (2.0 * qa))


def _band_interval(a, d, ca, cb, r):
    e = cb - ca
    length = math.hypot(e[0], e[1])
    if length <= EPS:
        return None
    u = e / length
    w = a - ca
    perp = _linear_bounds(float(_cross(u, w)), float(_cross(u, d)), -r, r)
    along = _linear_bounds(float(u @ w), float(u @ d), 0.0, length)
    if perp is None or along is None:
        return None
    return _clip(max(perp[0], along[0]), min(perp[1], along[1]))


def _capsule_intervals(a, d, ca, cb, radius):
    r = radius - EPS
    if r <= 0.0:
        return []
    found = [_disc_interval(a, d, ca, r), _disc_interval(a, d, cb, r), _band_interval(a, d, ca, cb, r)]
    return [iv for iv in found if iv is not None]


def _ring_edges(ring):
    return ring, np.roll(ring, -1, axis=0)


def _dist_to_segments(points, starts, ends):
    """Distance from each point (G,2) to each segment (K,2), shape (G, K)."""
    e = ends - starts
    ee = np.einsum("kj,kj->k", e, e)
    w = points[:, None, :] - starts[None, :, :]
    with np.errstate(divide="ignore", invalid="ignore"):
        t = np.einsum("gkj,kj->gk", w, e) / ee
    t = np.where(ee > 0, np.clip(t, 0.0, 1.0), 0.0)
    diff = w - t[..., None] * e[None, :, :]
    return np.sqrt(np.einsum("gkj,gkj->gk", diff, diff))


def _inside_ring(points, ring):
    starts, ends = _ring_edges(ring)
    py = points[:, None, 1]
    px = points[:, None, 0]
    ay, by = starts[None, :, 1], ends[None, :, 1]
    cond = (ay > py) != (by > py)
    with np.errstate(divide="ignore", invalid="ignore"):
        x_at = starts[None, :, 0] + (ends[None, :, 0] - starts[None, :, 0]) * (py - ay) / (by - ay)
    return (cond & (px < x_at)).sum(axis=1) % 2 == 1


def _polygon_edge_distance(points, polygon):
    dist = None
    for ring in polygon.rings:
        starts, ends = _ring_edges(ring)
        d = _dist_to_segments(points, starts, ends).min(axis=1)
        dist = d if dist is None else np.minimum(dist, d)
    return dist


def _polygon_interior(points, polygon):
    """Inside the exterior and outside holes; boundary counts as inside."""
    on_boundary = _polygon_edge_distance(points, polygon) <= EPS
    inside = _inside_ring(points, polygon.rings[0])
    for hole in polygon.rings[1:]:
        inside &= ~_inside_ring(points, hole)
    return on_boundary | inside


def _merge(intervals):
    out = []
    for lo, hi in sorted(intervals):
        if out and lo <= out[-1][1]:
            out[-1] = (out[-1][0], max(out[-1][1], hi))
        else:
            out.append((lo, hi))
    return [(lo, hi) for lo, hi in out if hi - lo >= EPS]


def _polygon_intervals(a, d, polygon):
    params = [0.0, 1.0]
    dd = float(d @ d)
    for ring in polygon.rings:
        q0, q1 = _ring_edges(ring)
        edges = q1 - q0
        w = q0 - a
        den = _cross(d, edges)
        nonpar = np.abs(den) > ANGLE_TOL * math.sqrt(dd) * _norm(edges)
        with np.errstate(divide="ignore", invalid="ignore"):
            t = _cross(w, edges) / den
            s = _cross(w, d) / den
        ok = nonpar & (t >= 0.0) & (t <= 1.0) & (s >= -ANGLE_TOL) & (s <= 1.0 + ANGLE_TOL)
        params.extend(t[ok].tolist())
        collinear = (~nonpar) & (np.abs(_cross(w, d)) / math.sqrt(dd) <= ANGLE_TOL)
        for k in np.flatnonzero(collinear):
            for end in (q0[k], q1[k]):
                tp = float((end - a) @ d) / dd
                if 0.0 <= tp <= 1.0:
                    params.append(tp)
    found = []
    cuts = np.unique(np.clip(np.array(params), 0.0, 1.0))
    lo, hi = cuts[:-1], cuts[1:]
    keep = hi - lo > EPS
    lo, hi = lo[keep], hi[keep]
    if len(lo) > 0:
        mids = a + ((lo + hi) / 2.0)[:, None] * d
        inside = _polygon_interior(mids, polygon)
        found.extend((float(l), float(h)) for l, h, flag in zip(lo, hi, inside) if flag)
    if polygon.margin > 0.0:
        for ring in polygon.rings:
            starts, ends = _ring_edges(ring)
            for ca, cb in zip(starts, ends):
                found.extend(_capsule_intervals(a, d, ca, cb, polygon.margin))
    return found


def _blocker_intervals(a, d, blocker):
    if isinstance(blocker, Capsule):
        return _capsule_intervals(a, d, np.array(blocker.a), np.array(blocker.b), blocker.radius)
    if isinstance(blocker, Polygon):
        return _polygon_intervals(a, d, blocker)
    raise TypeError(f"unsupported blocker: {type(blocker).__name__}")


def blocked_intervals(start, end, blockers):
    """Sorted, merged half-open parameter intervals of [0, 1] where the segment is blocked."""
    a = _point(start)
    d = _point(end) - a
    if math.hypot(d[0], d[1]) <= EPS:
        return []
    found = []
    for blocker in blockers:
        found.extend(_blocker_intervals(a, d, blocker))
    return _merge(found)


def blocked_mask(points, blockers):
    pts = _as_points(points)
    mask = np.zeros(len(pts), dtype=bool)
    if len(pts) == 0:
        return mask
    for blocker in blockers:
        if isinstance(blocker, Capsule):
            if blocker.radius - EPS > 0.0:
                a = np.array([blocker.a])
                b = np.array([blocker.b])
                mask |= _dist_to_segments(pts, a, b)[:, 0] < blocker.radius - EPS
        elif isinstance(blocker, Polygon):
            mask |= _polygon_interior(pts, blocker)
            if blocker.margin > 0.0:
                mask |= _polygon_edge_distance(pts, blocker) < blocker.margin - EPS
        else:
            raise TypeError(f"unsupported blocker: {type(blocker).__name__}")
    return mask


def _complement(intervals):
    gaps = []
    cursor = 0.0
    for lo, hi in intervals:
        if lo > cursor:
            gaps.append((cursor, lo))
        cursor = max(cursor, hi)
    if cursor < 1.0:
        gaps.append((cursor, 1.0))
    return [(g0, g1) for g0, g1 in gaps if g1 > g0]


def _merge_close(points, tol=CUT_MERGE):
    kept = [points[0]]
    for p in points[1:]:
        if np.hypot(*(p - kept[-1])) >= tol:
            kept.append(p)
    return np.array(kept)


def _candidates(blockers, a, b):
    if isinstance(blockers, BlockerIndex):
        return blockers.near(a, b)
    return blockers


def keep_unblocked(points, blockers):
    """Split a polyline at blocked intervals and return the unblocked pieces."""
    pts = _as_points(points)
    if len(pts) < 2:
        return []
    if not isinstance(blockers, BlockerIndex):
        blockers = list(blockers)
    pieces = []
    current = None
    open_end = False
    for i in range(len(pts) - 1):
        a = pts[i]
        b = pts[i + 1]
        local = _candidates(blockers, a, b)
        d = b - a
        if math.hypot(d[0], d[1]) <= EPS:
            blocked_here = bool(local) and bool(blocked_mask(a[None, :], local)[0])
            gaps = [] if blocked_here else [(0.0, 1.0)]
        else:
            gaps = _complement(blocked_intervals(a, b, local))
        if not gaps:
            open_end = False
        for g0, g1 in gaps:
            p0 = a + g0 * d
            p1 = a + g1 * d
            if current is not None and open_end and g0 <= 0.0:
                current.append(p1)
            else:
                if current is not None:
                    pieces.append(current)
                current = [p0, p1]
            open_end = g1 >= 1.0
    if current is not None:
        pieces.append(current)
    out = []
    for piece in pieces:
        merged = _merge_close(np.array(piece))
        if len(merged) >= 2:
            out.append(merged)
    return out


class BlockerIndex:
    """Bounding-box prefilter over blockers; near() never misses a blocker that could block."""

    def __init__(self, blockers):
        self._blockers = list(blockers)
        self._bounds = np.array([blk.bounds() for blk in self._blockers], dtype=float).reshape(-1, 4)

    def __iter__(self):
        return iter(self._blockers)

    def __len__(self):
        return len(self._blockers)

    def near(self, start, end):
        a = _point(start)
        b = _point(end)
        minx, maxx = min(a[0], b[0]), max(a[0], b[0])
        miny, maxy = min(a[1], b[1]), max(a[1], b[1])
        bx0, by0, bx1, by1 = self._bounds.T
        mask = (bx0 <= maxx) & (bx1 >= minx) & (by0 <= maxy) & (by1 >= miny)
        return [self._blockers[i] for i in np.flatnonzero(mask)]


def _rect_interval(a, d, xmin, ymin, xmax, ymax):
    """Closed parameter interval (t0, t1) of a + t*d inside the rectangle, or None."""
    t0, t1 = 0.0, 1.0
    for p, q in ((-d[0], a[0] - xmin), (d[0], xmax - a[0]), (-d[1], a[1] - ymin), (d[1], ymax - a[1])):
        if p == 0.0:
            if q < 0.0:
                return None
        else:
            r = q / p
            if p < 0.0:
                t0 = max(t0, r)
            else:
                t1 = min(t1, r)
        if t0 > t1:
            return None
    return t0, t1


def clip_rectangle(points, bounds):
    """Sub-polylines of `points` inside the axis-aligned rectangle bounds = (xmin, ymin, xmax, ymax); boundary points are kept."""
    pts = _as_points(points)
    xmin, ymin, xmax, ymax = (float(v) for v in bounds)
    pieces = []
    current = None
    open_end = False
    for i in range(len(pts) - 1):
        a = pts[i]
        d = pts[i + 1] - a
        interval = _rect_interval(a, d, xmin, ymin, xmax, ymax)
        if interval is None:
            current = None
            open_end = False
            continue
        t0, t1 = interval
        p0 = np.clip(a + t0 * d, [xmin, ymin], [xmax, ymax])
        p1 = np.clip(a + t1 * d, [xmin, ymin], [xmax, ymax])
        if current is not None and open_end and t0 == 0.0:
            if np.hypot(*(p1 - current[-1])) >= RING_CLOSE:
                current.append(p1)
        else:
            current = [p0]
            pieces.append(current)
            if np.hypot(*(p1 - p0)) >= RING_CLOSE:
                current.append(p1)
        open_end = t1 == 1.0
    return [np.array(piece) for piece in pieces if len(piece) >= 2]
