import json
import math
import random
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from scripts.geo.sedan_tree_detection import (
    CLASSIFY_CELL_M,
    DEDUPE_DISTANCE_M,
    MERGE_CELL_PX,
    MIN_CROWN_DIAMETER_M,
    SCORE_THRESHOLDS,
    WOODLAND_EDGE_M,
    Line,
    Polygon,
    boundary_distance,
    build_classify_index,
    classify,
    classify_indexed,
    dedupe,
    evaluate_review,
    excess_green,
    georeference,
    line_distance,
    merge_scales,
    parse_thresholds,
    point_in_polygon,
    read_vegetation,
    stable_id,
)

EXTENT = Polygon([(0.0, 0.0), (100.0, 0.0), (100.0, 100.0), (0.0, 100.0), (0.0, 0.0)])
THRESHOLDS = {1: 0.25, 2: 0.25}


def square(x0, y0, size):
    return [(x0, y0), (x0 + size, y0), (x0 + size, y0 + size), (x0, y0 + size), (x0, y0)]


def point(x, y, score=0.5, scale=1, green=0.1, crown=4.0, box=(0, 0, 0, 0)):
    return {"easting": x, "northing": y, "score": score, "scale": scale, "excess_green": green,
            "crown_diameter_m": crown, "box": box, "pixel": ((box[0] + box[2]) / 2, (box[1] + box[3]) / 2)}


class GeometryTests(unittest.TestCase):
    def test_hole_is_outside(self):
        polygon = Polygon(square(0, 0, 10), [square(4, 4, 2)])
        self.assertTrue(point_in_polygon(1, 1, polygon))
        self.assertFalse(point_in_polygon(5, 5, polygon))
        self.assertFalse(point_in_polygon(11, 5, polygon))

    def test_excess_green_is_zero_for_grey_and_positive_for_foliage(self):
        self.assertEqual(0.0, excess_green(120, 120, 120))
        self.assertGreater(excess_green(80, 110, 60), 0.1)
        self.assertEqual(0.0, excess_green(0, 0, 0))

    def test_georeference_uses_box_centre_and_ortho_transform(self):
        row = {"scale": "2", "xmin": "10", "ymin": "20", "xmax": "30", "ymax": "40", "score": "0.4",
               "core_r": "80", "core_g": "110", "core_b": "60"}
        (located,) = georeference([row], [0.2, 0.0, 1000.0, 0.0, -0.2, 2000.0])
        self.assertAlmostEqual(1004.0, located["easting"])
        self.assertAlmostEqual(1994.0, located["northing"])
        self.assertAlmostEqual(4.0, located["crown_diameter_m"])
        self.assertEqual(2, located["scale"])


class ClassifyTests(unittest.TestCase):
    def classify(self, candidate, woodland=(), hedges=(), buildings=(), roads=()):
        return classify(candidate, EXTENT, list(woodland), list(hedges), list(buildings), list(roads), THRESHOLDS)

    def test_rejections_in_order(self):
        self.assertEqual(("below-threshold", []), self.classify(point(50, 50, score=0.2)))
        self.assertEqual(("not-green", []), self.classify(point(50, 50, green=0.01)))
        self.assertEqual(("crown-too-small", []), self.classify(point(50, 50, crown=MIN_CROWN_DIAMETER_M - 0.1)))
        self.assertEqual(("outside-extent", []), self.classify(point(150, 50)))

    def test_threshold_is_per_scale(self):
        self.assertEqual("below-threshold", classify(point(50, 50, score=0.3, scale=2), EXTENT, [], [], [], [], {1: 0.25, 2: 0.4})[0])
        self.assertIsNone(classify(point(50, 50, score=0.3, scale=1), EXTENT, [], [], [], [], {1: 0.25, 2: 0.4})[0])

    def test_woodland_interior_rejected_and_edge_flagged(self):
        wood = Polygon(square(20, 20, 40))
        self.assertEqual("woodland-interior", self.classify(point(40, 40), woodland=[wood])[0])
        self.assertEqual((None, ["woodland-edge"]), self.classify(point(20 + WOODLAND_EDGE_M / 2, 40), woodland=[wood]))
        self.assertEqual((None, []), self.classify(point(10, 10), woodland=[wood]))

    def test_roadside_building_and_hedge_are_flags_not_rejections(self):
        road = Line([(0.0, 50.0), (100.0, 50.0)], 3.0, "road")
        building = Polygon(square(45, 45, 10))
        hedge = Polygon(square(40, 40, 20))
        reason, flags = self.classify(point(50, 51), hedges=[hedge], buildings=[building], roads=[road])
        self.assertIsNone(reason)
        self.assertEqual(["hedge", "over-building", "roadside-ambiguous"], flags)
        self.assertEqual((None, []), self.classify(point(50, 54), roads=[road]))


class MergeTests(unittest.TestCase):
    def test_fine_centre_inside_native_box_is_dropped(self):
        native = point(0, 0, scale=1, box=(100, 100, 140, 140))
        inside = point(1, 1, scale=2, box=(110, 110, 120, 120))
        outside = point(9, 9, scale=2, box=(200, 200, 215, 215))
        kept, dropped = merge_scales([native, inside, outside])
        self.assertEqual([native, outside], kept)
        self.assertEqual([inside], dropped)

    def test_dedupe_keeps_highest_score(self):
        low = point(0.0, 0.0, score=0.3)
        high = point(1.0, 0.0, score=0.6)
        far = point(5.0, 0.0, score=0.4)
        kept, dropped = dedupe([low, high, far], 1.5)
        self.assertEqual([high, far], kept)
        self.assertEqual([low], dropped)

    def test_stable_id_is_on_the_ortho_pixel_lattice(self):
        self.assertEqual("sedan-tree-E03200125-N27535716", stable_id(640025.04, 5507143.18))
        self.assertEqual(stable_id(640025.0, 5507143.2), stable_id(640025.04, 5507143.18))


class InputTests(unittest.TestCase):
    def test_vegetation_partitions_woodland_and_hedges(self):
        feature = lambda nature: {"type": "Feature", "properties": {"cleabs": nature, "nature": nature},
                                  "geometry": {"type": "MultiPolygon", "coordinates": [[square(0, 0, 1)]]}}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "v.json"
            path.write_text(json.dumps({"features": [feature("Bois"), feature("Haie"), feature("Lande ligneuse")]}))
            woodland, hedges = read_vegetation(path)
        self.assertEqual(["Bois"], [p.attributes["nature"] for p in woodland])
        self.assertEqual(["Haie"], [p.attributes["nature"] for p in hedges])

    def test_parse_thresholds_overrides_known_scales_only(self):
        self.assertEqual({1: 0.25, 2: 0.4}, parse_thresholds("2:0.4"))
        with self.assertRaises(SystemExit):
            parse_thresholds("3:0.4")


class EvaluateTests(unittest.TestCase):
    def test_dropped_true_positives_become_misses(self):
        tiles = [
            {"tile": "a", "points": [{"n": 1, "confidence": 0.5, "scale": 1}, {"n": 2, "confidence": 0.22, "scale": 2},
                                     {"n": 3, "confidence": 0.3, "scale": 2}]},
            {"tile": "b", "points": [{"n": 1, "confidence": 0.5, "scale": 1}, {"n": 2, "confidence": 0.5, "scale": 1}]},
        ]
        labels = {"tiles": {"a": {"T": [1, 2], "F": [3], "misses": 1},
                            "b": {"T": [1], "F": [], "ambiguous": [2], "misses": None}}}
        result = evaluate_review(tiles, labels, {1: 0.25, 2: 0.25})
        self.assertEqual((2, 1), (result["truePositives"], result["falsePositives"]))
        self.assertEqual(0.6667, result["precision"])
        self.assertEqual((1, 2), (result["recallTruePositives"], result["misses"]))
        self.assertEqual(0.3333, result["recall"])


# Brute-force references below are verbatim copies of the pre-index implementations. The
# indexed code must return exactly what these return, including list order.

def reference_dedupe(points, distance):
    ordered = sorted(points, key=lambda p: (-p["score"], p["easting"], p["northing"]))
    kept, dropped = [], []
    for point in ordered:
        if any(math.hypot(point["easting"] - k["easting"], point["northing"] - k["northing"]) < distance for k in kept):
            dropped.append(point)
        else:
            kept.append(point)
    return kept, dropped


def reference_merge_scales(points):
    native = [p for p in points if p["scale"] == 1]
    kept = list(native)
    dropped = []
    for point in points:
        if point["scale"] == 1:
            continue
        px, py = point["pixel"]
        if any(n["box"][0] <= px <= n["box"][2] and n["box"][1] <= py <= n["box"][3] for n in native):
            dropped.append(point)
        else:
            kept.append(point)
    return kept, dropped


def reference_classify(point, extent, woodland, hedges, buildings, roads,
                       score_thresholds=SCORE_THRESHOLDS, min_excess_green=0.05):
    x = point["easting"]
    y = point["northing"]
    if point["score"] < score_thresholds[point["scale"]]:
        return "below-threshold", []
    if point["excess_green"] < min_excess_green:
        return "not-green", []
    if point["crown_diameter_m"] < MIN_CROWN_DIAMETER_M:
        return "crown-too-small", []
    if not point_in_polygon(x, y, extent):
        return "outside-extent", []
    flags = []
    for zone in woodland:
        if point_in_polygon(x, y, zone):
            if boundary_distance(x, y, zone) >= WOODLAND_EDGE_M:
                return "woodland-interior", []
            flags.append("woodland-edge")
            break
    if any(point_in_polygon(x, y, h) for h in hedges):
        flags.append("hedge")
    if any(point_in_polygon(x, y, b) for b in buildings):
        flags.append("over-building")
    if any(line_distance(x, y, r) <= r.half_width for r in roads):
        flags.append("roadside-ambiguous")
    return None, flags


class RandomisedDedupeTests(unittest.TestCase):
    @staticmethod
    def candidate(x, y, score=0.5):
        return {"easting": x, "northing": y, "score": score}

    def assert_same_partition(self, points, distance):
        expected_kept, expected_dropped = reference_dedupe([dict(p) for p in points], distance)
        kept, dropped = dedupe([dict(p) for p in points], distance)
        self.assertEqual(expected_kept, kept)
        self.assertEqual(expected_dropped, dropped)

    def test_matches_bruteforce_on_seeded_random_fields(self):
        for seed in (1, 7, 2026):
            rng = random.Random(seed)
            points = []
            for _ in range(300):
                cx, cy = rng.uniform(-500.0, 500.0), rng.uniform(-500.0, 500.0)
                points.append(self.candidate(cx + rng.uniform(-1.2, 1.2), cy + rng.uniform(-1.2, 1.2),
                                             score=rng.choice([0.3, 0.5, 0.5, 0.7])))
            # Pairs exactly `distance` apart and duplicated coordinates.
            base = points[0]
            points.append(self.candidate(base["easting"] + 1.5, base["northing"]))
            points.append(self.candidate(base["easting"] - 1.5, base["northing"], score=0.9))
            points.append(self.candidate(base["easting"], base["northing"]))
            self.assert_same_partition(points, 1.5)

    def test_exact_distance_pair_is_never_suppressed(self):
        low = self.candidate(10.0, 0.0, score=0.4)
        far_left = self.candidate(10.0 - 1.5, 0.0, score=0.9)
        far_right = self.candidate(10.0 + 1.5, 0.0)
        self.assert_same_partition([low, far_left, far_right], 1.5)
        kept, dropped = dedupe([low, far_left, far_right], 1.5)
        # Every pair sits at exactly 1.5 m or more, and the strict < test never suppresses.
        self.assertEqual([far_left, far_right, low], kept)
        self.assertEqual([], dropped)

    def test_zero_negative_and_empty_inputs(self):
        self.assert_same_partition([self.candidate(1.0, 1.0), self.candidate(1.0, 1.0)], 0.0)
        self.assert_same_partition([self.candidate(-3.0, 2.0)], -1.0)
        self.assertEqual(([], []), dedupe([], 1.5))
        kept, dropped = dedupe([self.candidate(4.0, -4.0)], 0.0)
        self.assertEqual([self.candidate(4.0, -4.0)], kept)
        self.assertEqual([], dropped)


class RandomisedMergeTests(unittest.TestCase):
    @staticmethod
    def entry(scale, box):
        return {"scale": scale, "box": box, "pixel": ((box[0] + box[2]) / 2, (box[1] + box[3]) / 2)}

    def test_matches_bruteforce_on_seeded_random_boxes(self):
        for seed in (2, 9):
            rng = random.Random(seed)
            points = []
            for _ in range(200):
                x0 = rng.uniform(-500.0, 500.0)
                y0 = rng.uniform(-500.0, 500.0)
                size = rng.uniform(0.0, 40.0)
                points.append(self.entry(1, (x0, y0, x0 + size, y0 + rng.uniform(0.0, 40.0))))
            for _ in range(300):
                px = rng.choice([rng.uniform(-520.0, 520.0),
                                 rng.uniform(-512.0, 512.0) + MERGE_CELL_PX * rng.randrange(-4, 5),
                                 rng.choice([-512.0, 0.0, 64.0, -64.0, 128.0])])
                py = rng.choice([rng.uniform(-520.0, 520.0),
                                 MERGE_CELL_PX * rng.randrange(-4, 5),
                                 rng.choice([0.0, 64.0, -1.0])])
                x0 = rng.choice([px, px - rng.uniform(0.0, 30.0), px - MERGE_CELL_PX * 3])
                y0 = rng.choice([py, py - rng.uniform(0.0, 30.0)])
                points.append(self.entry(2, (x0, y0, x0 + rng.uniform(0.0, 200.0), y0 + rng.uniform(0.0, 200.0))))
            expected_kept, expected_dropped = reference_merge_scales([dict(p) for p in points])
            kept, dropped = merge_scales([dict(p) for p in points])
            self.assertEqual(expected_kept, kept)
            self.assertEqual(expected_dropped, dropped)

    def test_point_on_box_edge_and_degenerate_box(self):
        native = self.entry(1, (100.0, 100.0, 140.0, 140.0))
        on_edge = self.entry(2, (139.0, 119.0, 141.0, 121.0))  # centre lands exactly on the native box edge
        outside = self.entry(2, (141.0, 119.0, 143.0, 121.0))
        degenerate = self.entry(1, (200.0, 200.0, 200.0, 200.0))
        on_degenerate = self.entry(2, (199.0, 199.0, 201.0, 201.0))  # centre equals the degenerate box
        expected_kept, expected_dropped = reference_merge_scales([native, on_edge, outside, degenerate, on_degenerate])
        kept, dropped = merge_scales([native, on_edge, outside, degenerate, on_degenerate])
        self.assertEqual(expected_kept, kept)
        self.assertEqual(expected_dropped, dropped)
        self.assertEqual([native, degenerate, outside], kept)
        self.assertEqual([on_edge, on_degenerate], dropped)
        self.assertEqual(([], []), merge_scales([]))


class RandomisedClassifyTests(unittest.TestCase):
    EXTENT = Polygon([(0.0, 0.0), (200.0, 0.0), (200.0, 200.0), (0.0, 200.0), (0.0, 0.0)])

    @staticmethod
    def world_point(x, y, score=0.5, scale=1):
        return {"easting": x, "northing": y, "score": score, "scale": scale, "excess_green": 0.1,
                "crown_diameter_m": 4.0}

    def build_world(self, rng):
        woodland = []
        for _ in range(8):
            x0, y0 = rng.uniform(0.0, 180.0), rng.uniform(0.0, 180.0)
            size = rng.uniform(10.0, 60.0)
            hole = [square(x0 + 5, y0 + 5, 2)] if rng.random() < 0.5 else []
            woodland.append(Polygon(square(x0, y0, size), hole))
        hedges = [Polygon(square(rng.uniform(0.0, 190.0), rng.uniform(0.0, 190.0), rng.uniform(1.0, 15.0)))
                  for _ in range(10)]
        buildings = [Polygon(square(rng.uniform(0.0, 195.0), rng.uniform(0.0, 195.0), rng.uniform(2.0, 12.0)))
                     for _ in range(40)]
        roads = []
        for _ in range(12):
            x, y = rng.uniform(0.0, 200.0), rng.uniform(0.0, 200.0)
            dx, dy = rng.uniform(-40.0, 40.0), rng.uniform(-40.0, 40.0)
            roads.append(Line([(x, y), (x + dx, y + dy)], rng.choice([1.5, 2.0, 3.0]), "road"))
        return woodland, hedges, buildings, roads

    def test_matches_bruteforce_on_seeded_random_worlds(self):
        edge_points = [(50.0, 50.0), (100.0, 100.0), (25.0, 175.0), (150.0, 75.0)]
        for seed in (3, 11):
            rng = random.Random(seed)
            woodland, hedges, buildings, roads = self.build_world(rng)
            index = build_classify_index(self.EXTENT, woodland, hedges, buildings, roads)
            for _ in range(400):
                x = rng.choice([rng.uniform(-5.0, 205.0),
                                rng.uniform(0.0, 200.0) // CLASSIFY_CELL_M * CLASSIFY_CELL_M,
                                rng.choice([0.0, 25.0, 50.0, 100.0, 200.0])])
                y = rng.choice([rng.uniform(-5.0, 205.0),
                                rng.uniform(0.0, 200.0) // CLASSIFY_CELL_M * CLASSIFY_CELL_M,
                                rng.choice([0.0, 25.0, 75.0, 100.0, 200.0])])
                candidate = self.world_point(x, y, score=rng.choice([0.2, 0.5]), scale=rng.choice([1, 2]))
                self.assertEqual(reference_classify(candidate, self.EXTENT, woodland, hedges, buildings, roads),
                                 classify_indexed(candidate, index), f"seed {seed} at ({x}, {y})")
            for x, y in edge_points:
                candidate = self.world_point(x, y)
                self.assertEqual(reference_classify(candidate, self.EXTENT, woodland, hedges, buildings, roads),
                                 classify_indexed(candidate, index))

    def test_point_exactly_half_width_from_road_is_roadside(self):
        road = Line([(0.0, 50.0), (100.0, 50.0)], 3.0, "road")
        index = build_classify_index(self.EXTENT, [], [], [], [road])
        candidate = self.world_point(40.0, 53.0)
        self.assertEqual((None, ["roadside-ambiguous"]), classify_indexed(candidate, index))
        self.assertEqual(reference_classify(candidate, self.EXTENT, [], [], [], [road]),
                         classify_indexed(candidate, index))

    def test_empty_categories_and_overlapping_woodland_first_match(self):
        index = build_classify_index(self.EXTENT, [], [], [], [])
        self.assertEqual((None, []), classify_indexed(self.world_point(100.0, 100.0), index))
        deep = Polygon(square(10, 10, 60))
        overlapping = Polygon(square(10, 10, 80))
        shallow = Polygon(square(65, 10, 5))
        ordered = [deep, overlapping, shallow]
        index = build_classify_index(self.EXTENT, ordered, [], [], [])
        for x in (40.0, 70.0, 72.5):
            candidate = self.world_point(x, 12.0)
            self.assertEqual(reference_classify(candidate, self.EXTENT, ordered, [], [], []),
                             classify_indexed(candidate, index))
        self.assertEqual((None, ["woodland-edge"]), classify_indexed(self.world_point(72.5, 12.0), index))

    def test_plain_lists_still_work_through_classify(self):
        road = Line([(0.0, 50.0), (100.0, 50.0)], 3.0, "road")
        building = Polygon(square(45, 45, 10))
        self.assertEqual((None, ["over-building", "roadside-ambiguous"]),
                         classify(self.world_point(50.0, 50.0), self.EXTENT, [], [], [building], [road]))


class IndexWorkCountTests(unittest.TestCase):
    def test_dedupe_exact_checks_stay_far_below_quadratic(self):
        spacing = 10.0
        points = [{"easting": float(i % 20) * spacing, "northing": float(i // 20) * spacing, "score": 0.5}
                  for i in range(400)]
        calls = 0
        real_hypot = math.hypot

        def counting_hypot(*args):
            nonlocal calls
            calls += 1
            return real_hypot(*args)

        with mock.patch.object(math, "hypot", counting_hypot):
            kept, dropped = dedupe(points, DEDUPE_DISTANCE_M)
        self.assertEqual(400, len(kept))
        self.assertEqual(0, len(dropped))
        # The brute-force reference performs 400 * 399 / 2 = 79 800 checks here.
        self.assertLess(calls, 800)


if __name__ == "__main__":
    unittest.main()
