import json
import tempfile
import unittest
from pathlib import Path

from scripts.geo.sedan_tree_detection import (
    MIN_CROWN_DIAMETER_M,
    WOODLAND_EDGE_M,
    Line,
    Polygon,
    classify,
    dedupe,
    evaluate_review,
    excess_green,
    georeference,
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


if __name__ == "__main__":
    unittest.main()
