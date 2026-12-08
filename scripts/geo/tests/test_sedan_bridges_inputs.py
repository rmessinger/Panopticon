import unittest

from scripts.geo.sedan_bridges_inputs import (
    BRIDGES_SOURCE,
    bridges_kml,
    chord_deviation,
    derive_manifest,
    inventory,
    select,
    to_utm,
)

SQUARE = [[(0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0)]]


def page(*features):
    return {"features": [
        {
            "geometry": {"type": "LineString", "coordinates": coordinates},
            "properties": {"cleabs": cleabs, "position_par_rapport_au_sol": position},
        }
        for cleabs, position, coordinates in features
    ]}


class ProjectionTests(unittest.TestCase):
    def test_matches_gdal_for_pont_de_meuse_start(self):
        easting, northing = to_utm(4.94221531, 49.70244137)
        self.assertAlmostEqual(640045.74, easting, delta=0.01)
        self.assertAlmostEqual(5507358.31, northing, delta=0.01)


class InventoryTests(unittest.TestCase):
    def setUp(self):
        import scripts.geo.sedan_bridges_inputs as module

        self.module = module
        self.original = module.to_utm
        module.to_utm = lambda longitude, latitude: (longitude, latitude)

    def tearDown(self):
        self.module.to_utm = self.original

    def test_keeps_above_ground_crossings_and_skips_unrelated_ground_lines(self):
        rows = inventory(page(
            ("bridge", "1", [[-5.0, 5.0, 155.0], [15.0, 5.0, 155.0]]),
            ("street", "0", [[20.0, 0.0, 150.0], [30.0, 0.0, 150.0]]),
        ), {"river": SQUARE})
        self.assertEqual(["bridge"], [row["cleabs"] for row in rows])
        self.assertEqual(["river"], rows[0]["water"])

    def test_rejects_ground_level_water_crossing(self):
        rows = inventory(page(("ford", "0", [[-5.0, 5.0, 150.0], [15.0, 5.0, 150.0]])), {"river": SQUARE})
        with self.assertRaisesRegex(ValueError, "ground-level"):
            select(rows)

    def test_rejects_above_ground_line_without_water(self):
        rows = inventory(page(("viaduct", "1", [[20.0, 0.0, 160.0], [30.0, 0.0, 160.0]])), {"river": SQUARE})
        with self.assertRaisesRegex(ValueError, "crosses no water"):
            select(rows)

    def test_rejects_curved_span(self):
        rows = inventory(page(("curve", "1", [[-5.0, 5.0, 155.0], [5.0, 8.0, 155.0], [15.0, 5.0, 155.0]])), {"river": SQUARE})
        with self.assertRaisesRegex(ValueError, "chord deviation"):
            select(rows)

    def test_straightens_near_straight_span_to_its_endpoints(self):
        rows = inventory(page(("bend", "1", [[-5.0, 5.0, 1.0], [5.0, 5.5, 2.0], [15.0, 5.0, 3.0]])), {"river": SQUARE})
        selected = select(rows)
        self.assertEqual([[-5.0, 5.0, 1.0], [15.0, 5.0, 3.0]], selected[0]["span"])
        self.assertIn("<coordinates>-5.0,5.0,1.0 15.0,5.0,3.0</coordinates>", bridges_kml(selected))


class GeometryTests(unittest.TestCase):
    def test_chord_deviation_measures_farthest_vertex(self):
        self.assertAlmostEqual(2.0, chord_deviation([(0.0, 0.0), (5.0, 2.0), (10.0, 0.0)]))


class ManifestTests(unittest.TestCase):
    def test_adds_unmapped_bridges_source_only(self):
        manifest = {"sources": [{"id": "sedan-proof-roads"}], "featureMappings": [], "lineMaterialRules": [{"sourceId": "sedan-proof-roads"}]}
        derived = derive_manifest(manifest)
        self.assertEqual(["sedan-proof-roads", BRIDGES_SOURCE], [source["id"] for source in derived["sources"]])
        self.assertEqual(manifest["featureMappings"], derived["featureMappings"])
        self.assertEqual(manifest["lineMaterialRules"], derived["lineMaterialRules"])
        self.assertEqual(1, len(manifest["sources"]))


if __name__ == "__main__":
    unittest.main()
