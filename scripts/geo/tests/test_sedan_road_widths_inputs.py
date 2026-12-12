import unittest

import numpy as np

from scripts.geo import sedan_road_widths_inputs as module
from scripts.geo.sedan_road_widths_inputs import (
    BANDS,
    BASE_RENDERED_WIDTH_M,
    junction_stats,
    ribbon_coverage,
    road_width,
    width_band,
)


class RoadWidthTests(unittest.TestCase):
    def test_recorded_width_wins(self):
        self.assertEqual(road_width({"largeur_de_chaussee": "5.5", "nombre_de_voies": "1", "nature": "Route à 1 chaussée"}),
                         (5.5, "recorded"))

    def test_lane_count_fills_missing_width(self):
        self.assertEqual(road_width({"largeur_de_chaussee": "", "nombre_de_voies": "2", "nature": "Route à 1 chaussée"}),
                         (2 * module.LANE_WIDTH_M, "lanes"))

    def test_zero_width_counts_as_missing(self):
        self.assertEqual(road_width({"largeur_de_chaussee": "0", "nombre_de_voies": "", "nature": "Rond-point"}),
                         (module.NATURE_DEFAULT_WIDTH_M, "nature-default"))

    def test_nature_default_fills_missing_width_and_lanes(self):
        self.assertEqual(road_width({"nature": "Route à 1 chaussée"}), (module.NATURE_DEFAULT_WIDTH_M, "nature-default"))


class BandTests(unittest.TestCase):
    def test_band_edges(self):
        self.assertEqual(width_band(2.0).name, "narrow")
        self.assertEqual(width_band(4.0).name, "narrow")
        self.assertEqual(width_band(4.5).name, "narrow")
        self.assertEqual(width_band(4.51).name, "medium")
        self.assertEqual(width_band(7.0).name, "medium")
        self.assertEqual(width_band(10.5).name, "wide")

    def test_rejects_non_positive_widths(self):
        with self.assertRaises(ValueError):
            width_band(0.0)

    def test_band_scales_render_the_target_width(self):
        for band in BANDS:
            rendered = BASE_RENDERED_WIDTH_M * float(band.scale_text)
            self.assertAlmostEqual(rendered, band.target_m, delta=0.001)
            self.assertGreaterEqual(float(band.scale_text), 0.1)
            self.assertLessEqual(float(band.scale_text), 4.0)

    def test_bands_are_ordered_and_contiguous(self):
        uppers = [band.upper_m for band in BANDS]
        self.assertEqual(uppers, sorted(uppers))
        self.assertEqual(uppers[-1], float("inf"))


class CoverageTests(unittest.TestCase):
    def test_counts_points_inside_the_ribbon_half_width(self):
        points = np.array([[0.0, 0.0], [0.0, 1.9], [0.0, 2.1], [5.0, 0.0]])
        ribbons = [(np.array([-1.0, 0.0]), np.array([1.0, 0.0]), 2.0)]
        self.assertEqual(ribbon_coverage(points, ribbons), 0.5)

    def test_empty_square_has_no_cover(self):
        self.assertEqual(ribbon_coverage(np.zeros((0, 2)), []), 0.0)


class JunctionTests(unittest.TestCase):
    def test_counts_joined_and_mixed_junctions(self):
        roads = [
            {"band": "narrow", "ends": ((0, 0), (1, 0))},
            {"band": "narrow", "ends": ((1, 0), (2, 0))},
            {"band": "medium", "ends": ((2, 0), (3, 0))},
            {"band": "narrow", "ends": ((5, 5), (6, 6))},
        ]
        stats = junction_stats([(road["band"], [road["ends"][0], road["ends"][1]]) for road in roads])
        self.assertEqual(stats, {"junctions": 2, "joined": 1, "mixed": 1})


if __name__ == "__main__":
    unittest.main()


class SidewalkOffsetTests(unittest.TestCase):
    def test_scaled_sidewalks_meet_the_drawn_road_edge(self):
        from scripts.geo.sedan_sidewalks_inputs import sidewalk_offset
        for band in BANDS:
            sidewalk_half = 8.0 * 0.9 / 2 * 0.3048
            self.assertAlmostEqual(sidewalk_offset("TwoLaneDarkDotted", float(band.scale_text)) - sidewalk_half, band.target_m / 2, places=3)

    def test_unscaled_sidewalks_keep_the_road_width_offset(self):
        from scripts.geo.sedan_sidewalks_inputs import sidewalk_offset
        self.assertAlmostEqual(sidewalk_offset("TwoLaneDarkDotted"), 6.5532, places=9)
