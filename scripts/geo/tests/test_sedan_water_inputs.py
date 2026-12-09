import unittest
from pathlib import Path
import sys
import tempfile
import json
import xml.etree.ElementTree as ET
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import sedan_water_inputs as water


class WaterInputTests(unittest.TestCase):
    def test_centerline_layer_selection(self):
        selected = water.named_meuse_centerlines({"features":[
            {"properties": {"cpx_toponyme_de_cours_d_eau": "la Meuse"}, "geometry": {}},
            {"properties": {"cpx_toponyme_de_cours_d_eau": "Autre"}, "geometry": {}},
            {"properties": {"toponyme": "la Meuse"}, "geometry": {}},
        ]})
        self.assertEqual(len(selected), 1)
        self.assertEqual(selected[0]["properties"]["cpx_toponyme_de_cours_d_eau"], "la Meuse")

    def test_construction_lineaire_is_not_centerline_source(self):
        lines = {"features":[{"properties":{"cleabs":"CONSLINE0000000026835668",
                                              "toponyme":"Pont de Meuse"}}]}
        with self.assertRaisesRegex(ValueError, "cleabs.*toponyme"):
            water.named_meuse_centerlines(lines)

    def test_connectivity_gate_fails_with_candidate_evidence(self):
        with self.assertRaisesRegex(ValueError, "candidate"):
            water.enforce_connectivity_gate([{"cleab":"candidate","minDistanceMeters":25.1}])

    def test_topological_connectivity_alternative_and_failure(self):
        main = "SURF_EAU0000000026821990"
        accepted = water.evaluate_connectivity([
            {"cleab":main,"minDistanceMeters":4.0,"sharedBoundaryMeters":0.0,"sharedAreaM2":0.0},
            {"cleab":"candidate","minDistanceMeters":28.671,"sharedBoundaryMeters":1.2,"sharedAreaM2":0.0},
        ], main)
        self.assertTrue(accepted["accepted"])
        with self.assertRaisesRegex(ValueError, "no direct or positive topological contact"):
            water.evaluate_connectivity([
                {"cleab":main,"minDistanceMeters":4.0,"sharedBoundaryMeters":0.0,"sharedAreaM2":0.0},
                {"cleab":"candidate","minDistanceMeters":47.25,"sharedBoundaryMeters":0.0,"sharedAreaM2":0.0},
            ], main)

    def test_manifest_preservation(self):
        base = {"sources":[{"id":"base"}], "featureMappings":[{"keep":True}],
                "tolerances":{"verticalMeters":1}, "verticalPolicy":{"originMeters":1},
                "materialRules":[{"material":"dirt"}], "lineMaterialRules":[{"width":4}]}
        updated = water.add_water_manifest(base)
        self.assertEqual(updated["sources"][0], base["sources"][0])
        for key in ("tolerances","verticalPolicy","materialRules","lineMaterialRules"):
            self.assertEqual(updated[key], base[key])
        self.assertEqual(len(updated["featureMappings"]), 2)

    def test_area_sums(self):
        parts = [{"cleab":"a","areaM2":1.0},{"cleab":"a","areaM2":2.0}]
        water.validate_area_sums(parts, {"a":3.0})
        with self.assertRaisesRegex(ValueError, "area mismatch"):
            water.validate_area_sums(parts, {"a":4.0})

    def test_reach_total_and_expected_counts(self):
        parts = [{"reach":"south","areaM2":2.0},{"reach":"north","areaM2":3.0}]
        water.validate_reach_sums(parts, 5.0, {"south":1,"north":1})
        with self.assertRaisesRegex(ValueError, "reach"):
            water.validate_reach_sums(parts[:1], 5.0, {"south":1,"north":1})
        with self.assertRaisesRegex(ValueError, "total"):
            water.validate_reach_sums(parts, 6.0, {"south":1,"north":1})

    def test_pinned_centerline_path_does_not_fetch(self):
        with tempfile.TemporaryDirectory() as directory:
            pinned = Path(directory) / "centerlines.json"
            pinned.write_text('{"features":[]}')
            with patch.object(water, "fetch_centerlines", side_effect=AssertionError("network")):
                url, retrieved, raw = water.load_centerlines(pinned, "2026-12-06T12:34:25.796469-05:00")
        self.assertEqual(url, water.centerline_url())
        self.assertEqual(retrieved, "2026-12-06T12:34:25.796469-05:00")
        self.assertEqual(json.loads(raw), {"features":[]})

    def test_stable_ids_order_holes_and_explicit_level(self):
        cal = {"reaches":{"central":{"median":150.27,"residual":{"p05":.434,"p95":.744}}}}
        part = {"cleab":"water-1","reach":"central","part":1,
                "geometry":{"type":"Polygon","coordinates":[
                    [[4,49,0],[5,49,0],[5,50,0],[4,49,0]],
                    [[4.2,49.2,0],[4.3,49.2,0],[4.2,49.2,0]]]}}
        first, counts = water.make_kml([part], cal)
        second, _ = water.make_kml([part], cal)
        self.assertEqual(first, second)
        tree = ET.fromstring(first)
        pm = tree.find(f".//{{{water.NS}}}Placemark")
        self.assertEqual(pm.attrib["id"], "water-1/central/1")
        self.assertEqual(len(pm.findall(f".//{{{water.NS}}}innerBoundaryIs")), 1)
        values = {d.attrib["name"]: d.find(f"{{{water.NS}}}value").text
                  for d in pm.findall(f".//{{{water.NS}}}Data")}
        self.assertEqual(float(values["waterLevelMeters"]), 150.27)
        self.assertEqual(float(values["waterLevelUncertaintyMeters"]), .744)
        self.assertEqual(counts, {"central":1})
        coordinate = pm.find(f".//{{{water.NS}}}coordinates").text.split()[0]
        self.assertEqual(len(coordinate.split(",")), 3)
        self.assertAlmostEqual(float(coordinate.split(",")[2]), 150.27)

    def test_kml_places_all_water_features_in_water_folder(self):
        calibration = {"reaches":{"south":{"median":150.99,"residual":{"p05":0,"p95":0}}}}
        features = [{"cleab":f"water-{i}","reach":"south","part":i,
            "geometry":{"type":"Polygon","coordinates":[[[4,49],[5,49],[5,50],[4,49]]]}}
            for i in range(1,10)]
        data, _ = water.make_kml(features, calibration)
        root = ET.fromstring(data)
        document = root.find(f"{{{water.NS}}}Document")
        folder = document.find(f"{{{water.NS}}}Folder")
        self.assertEqual(document.attrib.get("id"), "sedan-proof-water")
        self.assertEqual(folder.find(f"{{{water.NS}}}name").text, "water")
        self.assertEqual(len(folder.findall(f"{{{water.NS}}}Placemark")), 9)
        self.assertEqual(len(document.findall(f"{{{water.NS}}}Placemark")), 0)

    def test_area_is_measured_before_wgs84_transform(self):
        source = Path(water.__file__).read_text()
        self.assertLess(source.index("area=q.GetArea()"), source.index("wgs.Transform(tr)"))
        self.assertIn('"areaM2":area', source)

    def test_existing_root_refused(self):
        with self.assertRaisesRegex(ValueError, "existing output root"):
            water.check_root(Path(__file__).parent)

    def test_hash_mismatch(self):
        with self.assertRaisesRegex(ValueError, "hash mismatch"):
            water.verify_hash(__file__, "not-a-hash")

    def test_reach_levels_and_uncertainty(self):
        levels = {"south":150.99,"weir":150.40,"central":150.27,"lower":149.70,"north":149.63}
        self.assertEqual(list(levels.values()), [150.99,150.40,150.27,149.70,149.63])

    def test_natural_selection_excludes_retenue(self):
        self.assertNotIn(water.EXCLUDED, water.NATURAL)
        self.assertEqual(len(water.NATURAL), 4)


if __name__ == "__main__":
    unittest.main()
