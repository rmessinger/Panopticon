import math
import unittest

import numpy as np

from scripts.geo.sedan_sidewalk_geometry import (
    BlockerIndex,
    Capsule,
    Polygon,
    blocked_intervals,
    blocked_mask,
    clean_offset,
    clip_rectangle,
    corridor_capsules,
    keep_unblocked,
    offset_polyline,
    polyline_length,
    self_intersects,
)


def distance_to_polyline(point, line):
    best = math.inf
    for a, b in zip(line[:-1], line[1:]):
        e = b - a
        length2 = e @ e
        t = 0.0 if length2 == 0 else min(1.0, max(0.0, (point - a) @ e / length2))
        best = min(best, float(np.hypot(*(point - (a + t * e)))))
    return best


def rect(x0, y0, x1, y1, closed=True):
    ring = [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
    if closed:
        ring.append((x0, y0))
    return np.array(ring, dtype=float)


class OffsetTests(unittest.TestCase):
    def test_straight_line_offsets_both_sides(self):
        road = np.array([[0.0, 0.0], [10.0, 0.0], [20.0, 0.0]])
        np.testing.assert_allclose(offset_polyline(road, 3.0), [[0, 3], [10, 3], [20, 3]], atol=1e-12)
        np.testing.assert_allclose(offset_polyline(road, -3.0), [[0, -3], [10, -3], [20, -3]], atol=1e-12)

    def test_ninety_degree_left_turn_inner_and_outer(self):
        road = np.array([[0.0, 0.0], [10.0, 0.0], [10.0, 10.0]])
        inner = offset_polyline(road, 1.0)
        np.testing.assert_allclose(inner, [[0, 1], [9, 1], [9, 10]], atol=1e-12)
        outer = offset_polyline(road, -1.0)
        self.assertEqual(len(outer), 3)
        np.testing.assert_allclose(outer[1], [11, -1], atol=1e-12)
        self.assertAlmostEqual(float(np.hypot(*(outer[1] - road[1]))), math.sqrt(2), places=12)

    def test_sharp_outer_turn_becomes_bevel(self):
        heading = np.array([math.cos(math.radians(120)), math.sin(math.radians(120))])
        road = np.array([[0.0, 0.0], [10.0, 0.0], np.array([10.0, 0.0]) + 10.0 * heading])
        outer = offset_polyline(road, -1.0)
        self.assertEqual(len(outer), 4)
        # Edge 1 is the x-axis; edge 2 passes through road[1] along heading.
        self.assertAlmostEqual(abs(outer[1][1]), 1.0, places=12)
        offset = outer[2] - road[1]
        self.assertAlmostEqual(abs(heading[0] * offset[1] - heading[1] * offset[0]), 1.0, places=12)
        for p in outer[1:3]:
            self.assertLessEqual(float(np.hypot(*(p - road[1]))), 1.5 + 1e-9)

    def test_closed_square_ring_corners(self):
        ring = rect(0, 0, 10, 10)
        inner = offset_polyline(ring, 1.0)
        self.assertEqual(len(inner), 5)
        np.testing.assert_allclose(inner, [[1, 1], [9, 1], [9, 9], [1, 9], [1, 1]], atol=1e-12)
        for corner, p in zip([(0, 0), (10, 0), (10, 10), (0, 10)], inner[:4]):
            self.assertAlmostEqual(float(np.hypot(*(p - np.array(corner)))), math.sqrt(2), places=12)

    def test_sharp_fold_loop_is_removed_and_output_stays_clear(self):
        # The spec's parallel-legs hairpin (legs 4 m apart, straight connector) does not
        # self-intersect under miter offset, so this wedge (30 degree apex, legs 40 m) is used.
        d = 6.55
        road = np.array([[0.0, 0.0], [40.0, 0.0], [40.0 - 40.0 * math.cos(math.radians(30)), 20.0]])
        raw = offset_polyline(road, d)
        self.assertTrue(self_intersects(raw))
        cleaned = clean_offset(raw)
        self.assertFalse(self_intersects(cleaned))
        for p in cleaned:
            self.assertGreaterEqual(distance_to_polyline(p, road), d - 1e-6)

    def test_degenerate_offsets(self):
        self.assertEqual(offset_polyline(np.array([[1.0, 1.0]]), 2.0).shape, (0, 2))
        dup = np.array([[0.0, 0.0], [0.0, 0.0], [10.0, 0.0], [10.0, 0.0], [20.0, 0.0]])
        np.testing.assert_allclose(offset_polyline(dup, 1.0), [[0, 1], [10, 1], [20, 1]], atol=1e-12)


class CleanOffsetTests(unittest.TestCase):
    def test_simple_polyline_with_direction_noise_is_unchanged(self):
        rng = np.random.default_rng(0)
        x = np.linspace(0.0, 50.0, 101)
        pts = np.column_stack([x, 0.02 * np.sin(x / 5.0) + 1e-4 * rng.standard_normal(len(x))])
        self.assertFalse(self_intersects(pts))
        cleaned = clean_offset(pts)
        self.assertEqual(cleaned.shape, pts.shape)
        np.testing.assert_allclose(cleaned, pts, atol=1e-12)

    def test_fewer_than_two_points_gives_empty(self):
        self.assertEqual(clean_offset(np.array([[0.0, 0.0]])).shape, (0, 2))

    def test_self_intersects_detects_figure_eight_and_accepts_simple(self):
        self.assertFalse(self_intersects(np.array([[0, 0], [10, 0], [10, 10]], dtype=float)))
        eight = np.array([[0, 0], [10, 10], [10, 0], [0, 10]], dtype=float)
        self.assertTrue(self_intersects(eight))

    def test_polyline_length(self):
        self.assertAlmostEqual(polyline_length(np.array([[0, 0], [3, 4], [3, 14]], dtype=float)), 15.0)
        self.assertEqual(polyline_length(np.array([[1.0, 1.0]])), 0.0)


class CorridorTests(unittest.TestCase):
    def setUp(self):
        self.corridor = Capsule((0.0, 0.0), (20.0, 0.0), 2.0)
        self.sidewalk = np.array([[10.0, -5.0], [10.0, 5.0]])

    def test_crossing_interval_matches_analytic(self):
        intervals = blocked_intervals(self.sidewalk[0], self.sidewalk[1], [self.corridor])
        self.assertEqual(len(intervals), 1)
        lo, hi = intervals[0]
        self.assertAlmostEqual(lo, 0.5 - 2.0 / 10.0, places=9)
        self.assertAlmostEqual(hi, 0.5 + 2.0 / 10.0, places=9)

    def test_keep_unblocked_cuts_on_corridor_boundary(self):
        pieces = keep_unblocked(self.sidewalk, [self.corridor])
        self.assertEqual(len(pieces), 2)
        self.assertAlmostEqual(abs(pieces[0][-1][1]), 2.0, places=9)
        self.assertAlmostEqual(abs(pieces[1][0][1]), 2.0, places=9)

    def test_segment_exactly_on_radius_is_not_blocked(self):
        on_edge = blocked_intervals([0.0, 2.0], [10.0, 2.0], [Capsule((0.0, 0.0), (10.0, 0.0), 2.0)])
        self.assertEqual(on_edge, [])

    def test_segment_moved_inward_is_fully_blocked(self):
        inside = blocked_intervals([0.0, 1.99], [10.0, 1.99], [Capsule((0.0, 0.0), (10.0, 0.0), 2.0)])
        self.assertEqual(len(inside), 1)
        self.assertAlmostEqual(inside[0][0], 0.0, places=12)
        self.assertAlmostEqual(inside[0][1], 1.0, places=12)

    def test_end_disc_interval_is_quadratic_root(self):
        # Segment at y=1 passes beyond the corridor end a=(0,0); the disc of radius 2 covers x > -sqrt(3).
        intervals = blocked_intervals([-5.0, 1.0], [-1.0, 1.0], [Capsule((0.0, 0.0), (10.0, 0.0), 2.0)])
        self.assertEqual(len(intervals), 1)
        self.assertAlmostEqual(intervals[0][0], (5.0 - math.sqrt(3.0)) / 4.0, places=9)
        self.assertAlmostEqual(intervals[0][1], 1.0, places=12)


class PolygonTests(unittest.TestCase):
    def test_line_through_rectangle_blocked_over_span_widened_by_margin(self):
        poly = Polygon((rect(0, 0, 10, 10),), margin=1.0)
        intervals = blocked_intervals([-5.0, 5.0], [15.0, 5.0], [poly])
        self.assertEqual(len(intervals), 1)
        self.assertAlmostEqual(intervals[0][0], 0.2, places=9)
        self.assertAlmostEqual(intervals[0][1], 0.8, places=9)

    def test_open_and_closed_rings_are_equivalent(self):
        a = blocked_intervals([-5.0, 5.0], [15.0, 5.0], [Polygon((rect(0, 0, 10, 10),), margin=1.0)])
        b = blocked_intervals([-5.0, 5.0], [15.0, 5.0], [Polygon((rect(0, 0, 10, 10, closed=False),), margin=1.0)])
        self.assertEqual(len(a), len(b))
        np.testing.assert_allclose(np.array(a), np.array(b), atol=1e-12)

    def test_hole_interior_is_open_but_hole_band_is_blocked(self):
        poly = Polygon((rect(0, 0, 10, 10), rect(4, 4, 6, 6)), margin=0.5)
        intervals = blocked_intervals([-1.0, 5.0], [11.0, 5.0], [poly])
        expected = [(0.5 / 12, 5.5 / 12), (6.5 / 12, 11.5 / 12)]
        self.assertEqual(len(intervals), 2)
        for got, want in zip(intervals, expected):
            self.assertAlmostEqual(got[0], want[0], places=9)
            self.assertAlmostEqual(got[1], want[1], places=9)
        mask = blocked_mask(np.array([[5.0, 5.0], [4.2, 5.0]]), [poly])
        self.assertFalse(mask[0])
        self.assertTrue(mask[1])

    def test_segment_at_exactly_margin_from_edge_is_not_blocked(self):
        poly = Polygon((rect(0, 0, 10, 10),), margin=0.5)
        self.assertEqual(blocked_intervals([-1.0, -0.5], [11.0, -0.5], [poly]), [])


class MultiBlockerTests(unittest.TestCase):
    def test_keep_unblocked_across_several_blockers(self):
        road = np.array([[0.0, 0.0], [30.0, 0.0], [30.0, 30.0]])
        blockers = [
            Capsule((5.0, -5.0), (5.0, 5.0), 1.0),
            Capsule((15.0, -5.0), (15.0, 5.0), 1.0),
            Capsule((-5.0, 20.0), (35.0, 20.0), 1.0),
        ]
        pieces = keep_unblocked(road, blockers)
        self.assertEqual(len(pieces), 4)
        lengths = [polyline_length(p) for p in pieces]
        np.testing.assert_allclose(lengths, [4.0, 8.0, 33.0, 9.0], atol=1e-9)

    def test_overlapping_intervals_merge_and_far_blocker_changes_nothing(self):
        seg = ([0.0, 0.0], [10.0, 0.0])
        near = [Capsule((5.0, -5.0), (5.0, 5.0), 2.0), Capsule((6.0, -5.0), (6.0, 5.0), 2.0)]
        merged = blocked_intervals(*seg, near)
        self.assertEqual(len(merged), 1)
        self.assertAlmostEqual(merged[0][0], 0.3, places=9)
        self.assertAlmostEqual(merged[0][1], 0.8, places=9)
        far = blocked_intervals(*seg, near + [Capsule((100.0, 100.0), (100.0, 110.0), 1.0)])
        self.assertEqual(far, merged)


class DegenerateTests(unittest.TestCase):
    def test_zero_length_segment_has_no_intervals(self):
        self.assertEqual(blocked_intervals([1.0, 1.0], [1.0, 1.0], [Capsule((0, 0), (5, 5), 2.0)]), [])

    def test_duplicate_points_are_dropped_in_keep_unblocked(self):
        pieces = keep_unblocked(np.array([[0.0, 0.0], [0.0, 0.0], [10.0, 0.0]]), [])
        self.assertEqual(len(pieces), 1)
        np.testing.assert_allclose(pieces[0], [[0, 0], [10, 0]], atol=1e-12)

    def test_fully_blocked_polyline_gives_no_pieces(self):
        pieces = keep_unblocked(np.array([[0.0, 0.0], [10.0, 0.0]]), [Capsule((-5, 0), (15, 0), 1.0)])
        self.assertEqual(pieces, [])


class BlockerIndexTests(unittest.TestCase):
    def test_near_is_superset_of_actual_blockers(self):
        rng = np.random.default_rng(1)
        near_blockers = [Capsule(tuple(rng.uniform(0, 60, 2)), tuple(rng.uniform(0, 60, 2)), 2.0) for _ in range(20)]
        far_blockers = [Capsule((200.0 + i, 200.0), (200.0 + i, 210.0), 1.0) for i in range(20)]
        everything = near_blockers + far_blockers
        index = BlockerIndex(everything)
        a, b = (10.0, 10.0), (60.0, 50.0)
        actual = [blk for blk in everything if blocked_intervals(a, b, [blk])]
        self.assertTrue(actual)
        candidates = index.near(a, b)
        for blk in actual:
            self.assertTrue(any(blk is c for c in candidates))
        self.assertLess(len(candidates), len(everything))


class CorridorBuildTests(unittest.TestCase):
    def test_one_capsule_per_consecutive_pair(self):
        caps = corridor_capsules(np.array([[0.0, 0.0], [10.0, 0.0], [10.0, 10.0]]), 3.0)
        self.assertEqual(len(caps), 2)
        self.assertEqual(caps[1].a, (10.0, 0.0))
        self.assertEqual(caps[1].b, (10.0, 10.0))
        self.assertEqual(caps[0].radius, 3.0)
        minx, miny, maxx, maxy = caps[1].bounds()
        self.assertEqual((minx, miny, maxx, maxy), (7.0, -3.0, 13.0, 13.0))


class ClipRectangleTests(unittest.TestCase):
    BOUNDS = (0.0, 0.0, 10.0, 10.0)

    def test_segment_crossing_the_rectangle_yields_the_inside_interval(self):
        pieces = clip_rectangle(np.array([[-5.0, 5.0], [15.0, 5.0]]), self.BOUNDS)
        self.assertEqual(1, len(pieces))
        self.assertTrue(np.array_equal(np.array([[0.0, 5.0], [10.0, 5.0]]), pieces[0]))

    def test_leaving_and_re_entering_gives_two_pieces_ending_on_the_boundary(self):
        line = np.array([[2.0, 2.0], [12.0, 2.0], [12.0, 8.0], [2.0, 8.0]])
        pieces = clip_rectangle(line, self.BOUNDS)
        self.assertEqual(2, len(pieces))
        self.assertTrue(np.array_equal(np.array([[2.0, 2.0], [10.0, 2.0]]), pieces[0]))
        self.assertTrue(np.array_equal(np.array([[10.0, 8.0], [2.0, 8.0]]), pieces[1]))

    def test_fully_inside_polyline_is_returned_unchanged(self):
        line = np.array([[1.0, 1.0], [4.0, 2.0], [9.0, 9.0]])
        pieces = clip_rectangle(line, self.BOUNDS)
        self.assertEqual(1, len(pieces))
        self.assertTrue(np.array_equal(line, pieces[0]))

    def test_fully_outside_polyline_yields_no_pieces(self):
        self.assertEqual([], clip_rectangle(np.array([[20.0, 20.0], [30.0, 20.0]]), self.BOUNDS))

    def test_point_exactly_on_the_boundary_is_kept(self):
        pieces = clip_rectangle(np.array([[-5.0, 0.0], [0.0, 0.0], [5.0, 0.0]]), self.BOUNDS)
        self.assertEqual(1, len(pieces))
        self.assertTrue(np.array_equal(np.array([[0.0, 0.0], [5.0, 0.0]]), pieces[0]))


if __name__ == "__main__":
    unittest.main()
