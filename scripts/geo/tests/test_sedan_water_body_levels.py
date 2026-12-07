import unittest
from pathlib import Path
import sys
import tempfile
import xml.etree.ElementTree as ET

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import sedan_water_body_levels as bl

NS = bl.KML_NS


def square(x0, y0, x1, y1):
    return np.array([(x0, y0), (x1, y0), (x1, y1), (x0, y1)], dtype=np.float64)


def piece(feature_id, cleab, reach, part, ring):
    return {"featureId": feature_id, "cleab": cleab, "reach": reach, "part": part, "ring": ring}


def points(xs_, ys_, zs_):
    return (np.array(xs_, dtype=np.float64), np.array(ys_, dtype=np.float64), np.array(zs_, dtype=np.float64))


def grid(x0, y0, value, count):
    xs_ = [x0 + 0.5 + (i % 10) for i in range(count)]
    ys_ = [y0 + 0.5 + (i // 10) for i in range(count)]
    return xs_, ys_, [value] * count


class BodyLevelTests(unittest.TestCase):
    def test_module_does_not_import_laspy(self):
        self.assertNotIn("laspy", sys.modules)

    def test_points_in_ring_even_odd(self):
        ring = square(0, 0, 10, 10)
        inside = bl.points_in_ring(np.array([5.0, 15.0, -1.0, 9.9]), np.array([5.0, 5.0, 5.0, 0.1]), ring)
        self.assertEqual(inside.tolist(), [True, False, False, True])

    def test_threshold_and_methods(self):
        a = piece("A/north/1", "A", "north", 1, square(0, 0, 10, 10))
        b = piece("B/north/1", "B", "north", 1, square(10, 0, 20, 10))
        xs_a, ys_a, zs_a = grid(0, 0, 150.0, 100)
        xs_b, ys_b, zs_b = grid(10, 0, 151.0, 99)
        xs = np.array(xs_a + xs_b)
        ys = np.array(ys_a + ys_b)
        zs = np.array(zs_a + zs_b)
        rows = {p["featureId"]: p for p in bl.assign_levels([dict(a), dict(b)], xs, ys, zs)}
        self.assertEqual(rows["A/north/1"]["basis"], bl.LIDAR)
        self.assertEqual(rows["A/north/1"]["level"], 150.0)
        self.assertEqual(rows["B/north/1"]["basis"], bl.CONNECTED)
        self.assertEqual(rows["B/north/1"]["level"], 150.0)
        self.assertEqual(bl.part_row(rows["A/north/1"])["method"], bl.METHOD_LIDAR)
        self.assertEqual(bl.part_row(rows["B/north/1"])["method"], bl.METHOD_CONNECTED)

    def test_99_points_alone_fail_loudly(self):
        a = piece("A/north/1", "A", "north", 1, square(0, 0, 10, 10))
        xs_a, ys_a, zs_a = grid(0, 0, 150.0, 99)
        with self.assertRaisesRegex(ValueError, "no evidence-bearing neighbour"):
            bl.assign_levels([a], np.array(xs_a), np.array(ys_a), np.array(zs_a))

    def test_uncertainty_from_p05_p95(self):
        values = np.array([1.0] * 50 + [5.0] * 50)
        stats = bl.summarize_points(values)
        self.assertEqual(stats["median"], 3.0)
        self.assertEqual(bl.uncertainty(stats), 2.0)

    def test_evidence_isolation(self):
        a = piece("A/north/1", "A", "north", 1, square(0, 0, 10, 10))
        b = piece("B/north/1", "B", "north", 1, square(20, 0, 30, 10))
        xa, ya, za = grid(0, 0, 150.0, 100)
        xb, yb, zb = grid(20, 0, 151.0, 100)
        xs = np.array(xa + xb)
        ys = np.array(ya + yb)
        zs = np.array(za + zb)
        before = {p["featureId"]: p for p in bl.assign_levels([dict(a), dict(b)], xs, ys, zs)}
        zs_changed = zs.copy()
        zs_changed[:100] = 152.0
        after = {p["featureId"]: p for p in bl.assign_levels([dict(a), dict(b)], xs, ys, zs_changed)}
        self.assertEqual(before["B/north/1"]["level"], 151.0)
        self.assertEqual(after["B/north/1"]["level"], 151.0)
        self.assertEqual(after["A/north/1"]["level"], 152.0)

    def test_feature_level_pool_uses_longest_boundary(self):
        f = piece("F/south/1", "F", "south", 1, square(20, 0, 30, 10))
        g = piece("G/north/1", "G", "north", 1, square(10, 0, 20, 10))
        h = piece("H/north/1", "H", "north", 1, square(20, 10, 25, 20))
        xg, yg, zg = grid(10, 0, 150.4, 100)
        xh = [20.5 + (i % 4) for i in range(100)]
        yh = [10.5 + (i // 10) for i in range(100)]
        zh = [149.0] * 100
        xs = np.array(xg + xh)
        ys = np.array(yg + yh)
        zs = np.array(zg + zh)
        rows = {p["featureId"]: p for p in bl.assign_levels([f, g, h], xs, ys, zs)}
        self.assertEqual(rows["F/south/1"]["basis"], bl.CONNECTED)
        self.assertEqual(rows["F/south/1"]["level"], 150.4)
        self.assertEqual(rows["F/south/1"]["connected"]["neighbourFeatureId"], "G/north/1")
        self.assertEqual(rows["F/south/1"]["connected"]["scope"], "feature")
        self.assertAlmostEqual(rows["F/south/1"]["connected"]["sharedBoundaryMeters"], 10.0, places=6)

    def test_piece_level_pool_uses_sibling(self):
        s1 = piece("S/weir/1", "S", "weir", 1, square(0, 0, 10, 10))
        s2 = piece("S/weir/2", "S", "weir", 2, square(10, 0, 20, 10))
        xs_, ys_, zs_ = grid(0, 0, 150.2, 100)
        rows = {p["featureId"]: p for p in bl.assign_levels([s1, s2], np.array(xs_), np.array(ys_), np.array(zs_))}
        self.assertEqual(rows["S/weir/2"]["basis"], bl.CONNECTED)
        self.assertEqual(rows["S/weir/2"]["level"], 150.2)
        self.assertEqual(rows["S/weir/2"]["connected"]["scope"], "piece")
        self.assertEqual(rows["S/weir/2"]["connected"]["neighbourFeatureId"], "S/weir/1")

    def test_boundary_below_1mm_is_not_a_neighbour(self):
        a = piece("A/south/1", "A", "south", 1, np.array([(0, 0), (10, 0), (10, 0.0005), (0, 0.0005)], dtype=float))
        b = piece("B/south/1", "B", "south", 1, square(10, 0, 20, 10))
        xb, yb, zb = grid(10, 0, 150.0, 100)
        with self.assertRaisesRegex(ValueError, "no evidence-bearing neighbour"):
            bl.assign_levels([a, b], np.array(xb), np.array(yb), np.array(zb))

    def test_kml_extended_data_and_coordinate_z(self):
        v2 = (
            f'<kml xmlns="{NS}"><Document id="sedan-proof-water"><Folder><name>water</name>'
            '<Placemark id="X/north/1"><name>X/north/1</name><ExtendedData>'
            '<Data name="waterLevelMeters"><value>149.63</value></Data>'
            '<Data name="waterLevelDatum"><value>NGF-IGN69</value></Data>'
            '<Data name="waterLevelUncertaintyMeters"><value>0.05</value></Data>'
            '<Data name="waterLevelMethod"><value>old</value></Data>'
            '<Data name="waterLevelEvidence"><value>old</value></Data>'
            '</ExtendedData><Polygon><outerBoundaryIs><LinearRing><coordinates>'
            '4.0,49.0,149.630 4.1,49.0,149.630 4.1,49.1,149.630 4.0,49.0,149.630'
            '</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>'
            '</Folder></Document></kml>').encode()
        row = {"featureId": "X/north/1", "levelMeters": 150.4, "uncertaintyMeters": 0.5,
               "method": bl.METHOD_CONNECTED}
        out = bl.make_kml_v3(v2, [row])
        root = ET.fromstring(out)
        pm = next(root.iter(f"{{{NS}}}Placemark"))
        data = {d.get("name"): d.find(f"{{{NS}}}value").text for d in pm.iter(f"{{{NS}}}Data")}
        self.assertEqual(list(data), list(bl.KML_FIELDS) + ["waterDepthMeters", "waterDepthSource"])
        self.assertEqual(data["waterLevelMeters"], "150.4")
        self.assertEqual(data["waterLevelUncertaintyMeters"], "0.5")
        self.assertEqual(data["waterLevelMethod"], bl.METHOD_CONNECTED)
        self.assertEqual(data["waterLevelEvidence"], "body-levels.json#X/north/1")
        self.assertEqual(data["waterDepthMeters"], "2.2")
        self.assertTrue(data["waterDepthSource"].isascii())
        coords = next(root.iter(f"{{{NS}}}coordinates")).text
        self.assertEqual(coords, "4.0,49.0,150.400 4.1,49.0,150.400 4.1,49.1,150.400 4.0,49.0,150.400")
        check = bl.kml_check(v2, out, [row])
        self.assertEqual(check["placemarkCount"], 1)
        self.assertTrue(check["zSetToLevel"])

    def test_kml_check_rejects_changed_xy(self):
        v2 = (f'<kml xmlns="{NS}"><Document><Folder>'
              '<Placemark id="X/north/1"><Polygon><outerBoundaryIs><LinearRing><coordinates>'
              '4.0,49.0,149.630 4.1,49.0,149.630'
              '</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>'
              '</Folder></Document></kml>').encode()
        v3 = v2.replace(b"4.1,49.0", b"4.2,49.0").replace(b"149.630", b"150.400")
        row = {"featureId": "X/north/1", "levelMeters": 150.4}
        with self.assertRaisesRegex(ValueError, "XY"):
            bl.kml_check(v2, v3, [row])

    def test_native_z_and_shift_formula(self):
        self.assertEqual(bl.native_z(150.4, 149.381), 3)
        self.assertEqual(bl.native_z(150.99, 149.381), 5)
        # Exact ties (ratio representable): half to even. 3.5 * 0.3048 / 0.3048 is 3.4999... in float,
        # so it is not used as a tie case.
        self.assertEqual(bl.native_z(1.5 * bl.METERS_PER_UNIT, 0.0), 2)
        self.assertEqual(bl.native_z(4.5 * bl.METERS_PER_UNIT, 0.0), 4)
        self.assertEqual(bl.native_z(5.5 * bl.METERS_PER_UNIT, 0.0), 6)
        self.assertEqual(np.rint(2.5), 2.0)

    def test_shift_formula(self):
        self.assertEqual(bl.shift_for_min_bed(1 - 2.2 / 0.3048), 10)
        self.assertEqual(bl.shift_for_min_bed(0.0), 0)
        self.assertEqual(bl.shift_for_min_bed(3.0), 0)
        self.assertEqual(bl.shift_for_min_bed(-0.5), 5)

    def test_origin_shift_arithmetic_matches_v2_origin(self):
        self.assertLess(abs((149.381 - 10 * 0.3048) - 146.333), 1e-9)

    def test_depth_source_is_ascii_and_names_the_section(self):
        self.assertTrue(bl.DEPTH_SOURCE_ASCII.isascii())
        for token in ("2,20 m", "PK 7.100", "PK 204.370", "sha256 3d5b0a5a"):
            self.assertIn(token, bl.DEPTH_SOURCE_ASCII)
        self.assertFalse(bl.DEPTH_SOURCE_ACCENTED.isascii())

    def test_guards_refuse_existing_paths(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with self.assertRaisesRegex(ValueError, "refusing existing path"):
                bl.check_absent(root)
            bl.check_absent(root / "missing")
            (root / "reach-features.json").write_text("{}")
            with self.assertRaisesRegex(ValueError, "refusing to overwrite"):
                bl.check_outputs(root, ["reach-features.json"], force=False)
            bl.check_outputs(root, ["reach-features.json"], force=True)

    def test_extract_refuses_existing_root_before_importing_laspy(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaisesRegex(ValueError, "refusing existing path"):
                bl.extract_class9(tmp)
        self.assertNotIn("laspy", sys.modules)


if __name__ == "__main__":
    unittest.main()
