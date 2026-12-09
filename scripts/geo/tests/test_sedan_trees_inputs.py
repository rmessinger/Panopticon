import unittest

from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_tree_detection import Polygon
from scripts.geo.sedan_trees_inputs import (
    HEADINGS,
    TREES_SOURCE,
    derive_manifests,
    heading_for,
    object_rules,
    plan,
    template_for,
    to_wgs84,
    trees_kml,
)


def square(x0, y0, size):
    return [(x0, y0), (x0 + size, y0), (x0 + size, y0 + size), (x0, y0 + size), (x0, y0)]


def feature(tree_id, x, y, crown=4.0, flags=()):
    return {"geometry": {"coordinates": [x, y]},
            "properties": {"id": tree_id, "crownDiameterMeters": crown, "confidence": 0.5, "flags": list(flags)}}


class ProjectionTests(unittest.TestCase):
    def test_inverse_round_trips_within_a_millimetre(self):
        for longitude, latitude in ((4.94221531, 49.70244137), (4.9395, 49.6972), (4.9548, 49.7068)):
            easting, northing = to_utm(longitude, latitude)
            back = to_utm(*to_wgs84(easting, northing))
            self.assertAlmostEqual(easting, back[0], delta=0.001)
            self.assertAlmostEqual(northing, back[1], delta=0.001)


class PlanTests(unittest.TestCase):
    def test_exclusions_and_templates(self):
        building = Polygon(square(10, 10, 10))
        water = Polygon(square(40, 0, 20), [square(45, 5, 5)])
        placed, excluded = plan([
            feature("a-roof", 15, 15),
            feature("b-water", 42, 2),
            feature("c-island", 47, 7, crown=2.5),
            feature("d-road", 80, 80, flags=["roadside-ambiguous"]),
            feature("e-large", 90, 10, crown=7.0, flags=["hedge"]),
        ], [building], [water])
        self.assertEqual(["a-roof"], [row["id"] for row in excluded["over-building"]])
        self.assertEqual(["b-water"], [row["id"] for row in excluded["in-water"]])
        self.assertEqual(["d-road"], [row["id"] for row in excluded["roadside-ambiguous"]])
        self.assertEqual([("c-island", "TreeBirch01"), ("e-large", "TreeOak1")], [(row["id"], row["template"]) for row in placed])

    def test_template_bounds(self):
        self.assertEqual("TreeBirch01", template_for(2.99))
        self.assertEqual("TreeMaple1", template_for(3.0))
        self.assertEqual("TreeOak1", template_for(6.0))

    def test_heading_is_stable_and_from_the_set(self):
        self.assertEqual(heading_for("sedan-tree-E1-N2"), heading_for("sedan-tree-E1-N2"))
        self.assertIn(heading_for("sedan-tree-E1-N2"), HEADINGS)
        self.assertEqual(set(HEADINGS), {heading_for(f"sedan-tree-E{i}-N0") for i in range(64)})


class ManifestTests(unittest.TestCase):
    def test_one_rule_per_template_and_heading(self):
        rules = object_rules()
        self.assertEqual(12, len(rules))
        self.assertEqual(12, len({rule["value"] for rule in rules}))
        self.assertTrue(all(rule["value"] == f"{rule['objectDefinition']}@{rule['orientationDegrees']}" for rule in rules))

    def test_off_is_verbatim_and_on_adds_source_and_rules(self):
        manifest = {"sources": [{"id": "x"}], "featureMappings": [{"sourceId": "x"}]}
        manifests = derive_manifests(manifest)
        self.assertEqual(manifest, manifests["trees-off"])
        self.assertEqual(["x", TREES_SOURCE], [source["id"] for source in manifests["trees-on"]["sources"]])
        self.assertEqual(13, len(manifests["trees-on"]["featureMappings"]))
        with self.assertRaises(ValueError):
            derive_manifests(manifests["trees-on"])

    def test_kml_carries_placement_value(self):
        easting, northing = to_utm(4.94, 49.70)
        text = trees_kml([{"id": "t1", "easting": easting, "northing": northing, "template": "TreeOak1", "heading": 90,
                           "crownDiameterMeters": 7.0, "confidence": 0.5}])
        self.assertIn('<Placemark id="t1">', text)
        self.assertIn("<value>TreeOak1@90</value>", text)
        self.assertIn("<coordinates>4.94", text)


if __name__ == "__main__":
    unittest.main()
