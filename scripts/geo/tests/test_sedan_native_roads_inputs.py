import unittest

from scripts.geo import sedan_native_roads_inputs as inputs

KML = """<?xml version="1.0" encoding="UTF-8"?>
<kml xmlns="http://www.opengis.net/kml/2.2">
  <Document id="sedan-proof-roads">
    <Folder>
      <name>roads</name>
      <Placemark id="A"><ExtendedData><Data name="nature"><value>Route à 1 chaussée</value></Data></ExtendedData>
        <MultiGeometry><LineString><coordinates>4.9,49.7,0 4.91,49.7,0</coordinates></LineString></MultiGeometry></Placemark>
      <Placemark id="B"><ExtendedData><Data name="nature"><value>Sentier</value></Data></ExtendedData>
        <MultiGeometry><LineString><coordinates>4.9,49.7,0 4.9,49.71,0</coordinates></LineString></MultiGeometry></Placemark>
      <Placemark id="C"><ExtendedData><Data name="nature"><value>Escalier</value></Data></ExtendedData>
        <MultiGeometry><LineString><coordinates>4.9,49.7,0 4.92,49.7,0</coordinates></LineString></MultiGeometry></Placemark>
      <Placemark id="D"><ExtendedData><Data name="nature"><value>Route à 1 chaussée</value></Data></ExtendedData>
        <MultiGeometry><LineString><coordinates>4.9,49.7,0 4.93,49.7,0</coordinates></LineString></MultiGeometry></Placemark>
    </Folder>
  </Document>
</kml>
"""


class TemplateTests(unittest.TestCase):
    def test_natures_map_to_paved_path_or_excluded(self):
        self.assertEqual(inputs.template_for("Route à 1 chaussée"), "TwoLaneDarkDotted")
        self.assertEqual(inputs.template_for("Rond-point"), "TwoLaneDarkDotted")
        self.assertEqual(inputs.template_for("Sentier"), "DirtPath1")
        self.assertEqual(inputs.template_for("Route empierrée"), "DirtPath1")
        self.assertIsNone(inputs.template_for("Escalier"))


class NativeKmlTests(unittest.TestCase):
    def test_drops_bridges_and_stairs_and_names_a_template_per_road(self):
        text, records = inputs.native_kml(KML, {"D"})

        self.assertEqual([(row["cleabs"], row["template"], row["excluded"]) for row in records], [
            ("A", "TwoLaneDarkDotted", None),
            ("B", "DirtPath1", None),
            ("C", None, "excluded-nature"),
            ("D", None, "bridge"),
        ])
        self.assertIn('id="A"', text)
        self.assertIn('id="B"', text)
        self.assertNotIn('id="C"', text)
        self.assertNotIn('id="D"', text)
        self.assertEqual(text.count('<Data name="roadTemplate">'), 2)
        self.assertTrue(text.startswith('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">'))


class DeriveTests(unittest.TestCase):
    MANIFEST = {
        "sources": [{"id": "sedan-proof-roads", "kind": "kml", "path": "prepared/sedan-proof-roads.kml", "label": "roads"}],
        "materialRules": [{"material": "dirt", "attribute": "paletteEntry"}],
        "lineMaterialRules": [{"sourceId": "sedan-proof-roads", "material": "dirt"}],
    }

    def test_painted_paves_corridors_and_native_drops_them_with_a_shared_palette(self):
        derived = inputs.derive(self.MANIFEST)
        painted, native = derived["roads-painted"], derived["roads-native"]

        self.assertEqual(painted["lineMaterialRules"][0]["material"], "asphalt")
        self.assertNotIn("lineMaterialRules", native)
        self.assertEqual(painted["materialRules"], native["materialRules"])
        self.assertIn({"material": "asphalt", "attribute": "paletteEntry"}, native["materialRules"])
        self.assertEqual(native["sources"][0]["path"], "prepared/sedan-native-roads.kml")
        self.assertEqual(painted["sources"][0]["path"], "prepared/sedan-proof-roads.kml")
        self.assertEqual(self.MANIFEST["lineMaterialRules"][0]["material"], "dirt")

    def test_rejects_unexpected_line_rules(self):
        manifest = dict(self.MANIFEST, lineMaterialRules=[])
        with self.assertRaises(ValueError):
            inputs.derive(manifest)


if __name__ == "__main__":
    unittest.main()
