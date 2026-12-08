import unittest

from scripts.geo.sedan_roads_inputs import ASPHALT, derive


def manifest():
    return {
        "defaultMaterial": "grass",
        "sources": [
            {"id": "sedan-extent"},
            {"id": "sedan-proof-buildings"},
            {"id": "sedan-proof-roads"},
            {"id": "sedan-proof-water"},
        ],
        "featureMappings": [
            {"sourceId": "sedan-proof-buildings", "target": "passability"},
            {"sourceId": "sedan-proof-water", "target": "water"},
        ],
        "materialRules": [{"material": "dirt", "attribute": "paletteEntry"}],
        "lineMaterialRules": [{"sourceId": "sedan-proof-roads", "material": "dirt", "defaultWidthMeters": 4.0}],
    }


class DeriveTests(unittest.TestCase):
    def test_every_variant_drops_water(self):
        for name, variant in derive(manifest()).items():
            with self.subTest(name):
                self.assertNotIn("sedan-proof-water", [source["id"] for source in variant["sources"]])
                self.assertEqual(["passability"], [rule["target"] for rule in variant["featureMappings"]])

    def test_every_variant_shares_the_dirt_and_asphalt_palette(self):
        expected = [{"material": "dirt", "attribute": "paletteEntry"}, {"material": ASPHALT, "attribute": "paletteEntry"}]
        for name, variant in derive(manifest()).items():
            with self.subTest(name):
                self.assertEqual(expected, variant["materialRules"])

    def test_off_drops_the_roads(self):
        off = derive(manifest())["roads-off"]
        self.assertNotIn("sedan-proof-roads", [source["id"] for source in off["sources"]])
        self.assertNotIn("lineMaterialRules", off)

    def test_paved_changes_only_the_corridor_material(self):
        variants = derive(manifest())
        dirt, paved = variants["roads-dirt"], variants["roads-paved"]
        self.assertEqual(ASPHALT, paved["lineMaterialRules"][0]["material"])
        paved["lineMaterialRules"][0]["material"] = "dirt"
        self.assertEqual(dirt, paved)

    def test_rejects_an_unexpected_line_material(self):
        source = manifest()
        source["lineMaterialRules"][0]["material"] = "rock"
        with self.assertRaises(ValueError):
            derive(source)


if __name__ == "__main__":
    unittest.main()
