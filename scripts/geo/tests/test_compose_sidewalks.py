"""Pure-helper and synthetic end-to-end contracts for the WP1151 viewer composite. No network, no real data."""

import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import tempfile
import unittest

from PIL import Image, ImageDraw
from PIL.TiffImagePlugin import ImageFileDirectory_v2

SCRIPT = Path(__file__).resolve().parents[2] / "r6-g3-sidewalks" / "compose_sidewalks.py"
SPEC = importlib.util.spec_from_file_location("compose_sidewalks_under_test", SCRIPT)
compose = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(compose)

TIE = (1000.0, 2000.0, 0.2, 0.2)


class OrthoGeometryTests(unittest.TestCase):
    def test_box_is_centred_on_point_in_pixels(self):
        self.assertEqual(compose.ortho_box(TIE, 1100.0, 1900.0, 10.0), (450, 450, 550, 550))

    def test_rows_increase_southward(self):
        north = compose.ortho_pixel(TIE, 1100.0, 1960.0)[1]
        south = compose.ortho_pixel(TIE, 1100.0, 1940.0)[1]
        self.assertLess(north, south)
        self.assertEqual(compose.ortho_box(TIE, 1100.0, 1950.0, 10.0), (450, 200, 550, 300))

    def test_panel_point_maps_centre_to_middle(self):
        box = compose.ortho_box(TIE, 1100.0, 1900.0, 10.0)
        self.assertEqual(compose.panel_point(TIE, box, 100, 1100.0, 1900.0), (50.0, 50.0))
        self.assertEqual(compose.panel_point(TIE, box, 100, 1090.0, 1910.0), (0.0, 0.0))

    def test_georef_reads_tags(self):
        tags = {compose.TIEPOINT_TAG: (0.0, 0.0, 0.0, 639837.4, 5507943.2, 0.0), compose.SCALE_TAG: (0.2, 0.2, 0.0)}
        self.assertEqual(compose.ortho_georef(tags), (639837.4, 5507943.2, 0.2, 0.2))


class UnitTests(unittest.TestCase):
    def test_plan_reads_the_clipped_native_roads(self):
        self.assertEqual("prepared/sedan-native-roads-clipped.kml", compose.NATIVE_ROADS_KML)

    def test_game_units_to_utm(self):
        self.assertEqual(compose.game_to_utm(0, 0), (compose.AOI_EASTING, compose.AOI_NORTHING))
        east, north = compose.game_to_utm(1000, 500)
        self.assertAlmostEqual(east - compose.AOI_EASTING, 304.8)
        self.assertAlmostEqual(north - compose.AOI_NORTHING, 152.4)

    def test_target_names(self):
        receipt = {"shots": [
            {"shot": "town-closeup", "frames": {k: {"path": f"/run/{k}.png"} for k in
                                                ("before", "after", "sidewalksHidden", "gateMasks")}},
            {"shot": "intersection", "frames": {k: {"path": f"/run/{k}.png"} for k in
                                                ("before", "after", "sidewalksHidden", "gateMasks")}},
        ]}
        plan = compose.plan_targets("/viewer", "v1", "20261210", "intersection", receipt, ("town-closeup",))
        targets = [entry["target"] for entry in plan]
        frames = os.path.join("/viewer", "frames", "r6-g3-sidewalks-v1")
        self.assertEqual(targets[0], "/viewer/trackr-r6-g3-sidewalks-intersection-plan-v1-20261210.png")
        self.assertIn("/viewer/trackr-r6-g3-sidewalks-town-closeup-v1-20261210.png", targets)
        self.assertIn(os.path.join(frames, "trackr-r6-g3-sidewalks-intersection-v1-20261210.png"), targets)
        self.assertIn(os.path.join(frames, "trackr-r6-g3-sidewalks-intersection-crop-v1-20261210.png"), targets)
        for label in ("before", "after", "sidewalks-hidden", "gate-masks"):
            self.assertIn(os.path.join(frames, f"intersection-{label}-v1-20261210.png"), targets)
        self.assertEqual(len(targets), 1 + 2 * 6)

    def test_overlay_strokes_touch_only_line_and_ring(self):
        overlay = Image.new("RGBA", (40, 40), (0, 0, 0, 0))
        draw = ImageDraw.Draw(overlay)
        compose.stroke(draw, [(2, 10), (37, 10)], (255, 0, 0, 255), 1)
        square = [(5, 20), (15, 20), (15, 30), (5, 30), (5, 20)]
        compose.stroke(draw, square, (0, 255, 255, 179), 1)
        painted = {(x, y) for x in range(40) for y in range(40) if overlay.getpixel((x, y))[3] > 0}
        expected_line = {(x, 10) for x in range(2, 38)}
        expected_ring = {(x, y) for x in range(5, 16) for y in (20, 30)} | {(x, y) for y in range(20, 31) for x in (5, 15)}
        self.assertEqual(painted, expected_line | expected_ring)
        self.assertEqual(overlay.getpixel((10, 10))[:3], (255, 0, 0))
        self.assertEqual(overlay.getpixel((10, 20))[3], 179)


def write_tiff(path, size, tie, scale):
    info = ImageFileDirectory_v2()
    info[compose.TIEPOINT_TAG] = tie
    info.tagtype[compose.TIEPOINT_TAG] = 12
    info[compose.SCALE_TAG] = scale
    info.tagtype[compose.SCALE_TAG] = 12
    Image.new("RGB", (size, size), (90, 120, 80)).save(path, tiffinfo=info)


def write_png(path, colour):
    Image.new("RGB", (64, 48), colour).save(path)


class EndToEndTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = Path(self.tmp.name)
        self.inputs = root / "inputs"
        (self.inputs / "prepared").mkdir(parents=True)
        east, north = compose.AOI_EASTING, compose.AOI_NORTHING
        write_tiff(self.inputs / "prepared" / "sedan-ortho-32631.tif", 1000,
                   (0.0, 0.0, 0.0, east - 50.0, north + 150.0, 0.0), (0.2, 0.2, 0.0))
        (self.inputs / "prepared" / "sedan-native-roads-clipped.kml").write_text(
            '<kml xmlns="http://www.opengis.net/kml/2.2"><Document><Placemark><LineString>'
            "<coordinates>4.95,49.70,0 4.951,49.701,0</coordinates></LineString></Placemark></Document></kml>")
        (self.inputs / "prepared" / "sedan-native-roads.kml").write_text(
            '<kml xmlns="http://www.opengis.net/kml/2.2"><Document><Placemark><LineString>'
            "<coordinates>4.9,49.70,0 4.901,49.701,0</coordinates></LineString></Placemark></Document></kml>")
        (self.inputs / "prepared" / "sedan-proof-buildings.kml").write_text(
            '<kml xmlns="http://www.opengis.net/kml/2.2"><Document><Placemark><Polygon><outerBoundaryIs>'
            "<LinearRing><coordinates>4.95,49.70,0 4.951,49.70,0 4.951,49.701,0 4.95,49.70,0</coordinates>"
            "</LinearRing></outerBoundaryIs></Polygon></Placemark></Document></kml>")
        (self.inputs / "sidewalk-inventory.json").write_text(json.dumps({"polylines": [
            {"points": [[east - 10.0, north], [east + 10.0, north]]}]}))
        self.run = root / "run"
        (self.run / "receipts").mkdir(parents=True)
        (self.run / "frames").mkdir()
        shots = []
        for name, look in (("town-closeup", [0.0, 0.0]), ("intersection", [0.0, 0.0])):
            frames = {}
            for key, colour in (("before", (10, 10, 10)), ("after", (200, 200, 200)),
                                ("sidewalksHidden", (50, 50, 50)), ("gateMasks", (255, 0, 0))):
                path = self.run / "frames" / f"{name}-{key}.png"
                write_png(path, colour)
                frames[key] = {"path": str(path), "sha256": "0"}
            shots.append({"shot": name, "height": 30, "pitch": -60, "lookAt": look, "frames": frames})
        (self.run / "receipts" / "renders.json").write_text(json.dumps({"shots": shots}))
        self.viewer = root / "viewer"

    def tearDown(self):
        self.tmp.cleanup()

    def argv(self, *extra):
        return ["--inputs", str(self.inputs), "--viewer-dir", str(self.viewer), "--date", "20261210",
                "--run", str(self.run), "--top-level", "town-closeup", "--panel", "32", "--crop", "24",
                "--plan-half-metres", "20", "--plan-ppm", "5", *extra]

    def run_main(self, *argv):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = compose.main(list(argv))
        return code, out.getvalue()

    def listing(self):
        return sorted(str(p.relative_to(self.viewer)) for p in self.viewer.rglob("*") if p.is_file())

    def test_end_to_end_writes_expected_names_and_refuses_overwrite(self):
        code, out = self.run_main(*self.argv())
        self.assertEqual(code, 0)
        frames = "frames/r6-g3-sidewalks-v1"
        expected = {
            "trackr-r6-g3-sidewalks-intersection-plan-v1-20261210.png",
            "trackr-r6-g3-sidewalks-town-closeup-v1-20261210.png",
            f"{frames}/trackr-r6-g3-sidewalks-intersection-v1-20261210.png",
            f"{frames}/trackr-r6-g3-sidewalks-intersection-crop-v1-20261210.png",
            f"{frames}/trackr-r6-g3-sidewalks-town-closeup-crop-v1-20261210.png",
            f"{frames}/town-closeup-before-v1-20261210.png",
        }
        for label in ("before", "after", "sidewalks-hidden", "gate-masks"):
            expected.add(f"{frames}/intersection-{label}-v1-20261210.png")
        self.assertTrue(expected.issubset(set(self.listing())), self.listing())
        self.assertEqual(len(out.strip().splitlines()), 1 + 2 * 6)
        self.assertTrue(all(len(line.rsplit(" ", 1)[-1]) == 64 for line in out.strip().splitlines()))

        before = self.listing()
        code, out = self.run_main(*self.argv())
        self.assertEqual(code, 2)
        self.assertEqual(self.listing(), before)
        self.assertIn("exists:", out)

    def test_dry_run_writes_nothing(self):
        code, out = self.run_main(*self.argv("--dry-run"))
        self.assertEqual(code, 0)
        self.assertEqual(len(out.strip().splitlines()), 1 + 2 * 6)
        self.assertTrue(all(line.startswith("would write: ") for line in out.strip().splitlines()))
        self.assertFalse(self.viewer.exists())

    def test_plan_loads_clipped_roads_not_unclipped(self):
        roads = compose.load_plan_inputs(str(self.inputs))["roads"]
        clipped = compose.kml_utm_paths(str(self.inputs / "prepared" / "sedan-native-roads-clipped.kml"), "LineString")
        unclipped = compose.kml_utm_paths(str(self.inputs / "prepared" / "sedan-native-roads.kml"), "LineString")
        self.assertEqual(clipped, roads)
        self.assertNotEqual(unclipped, roads)

    def test_plan_only_without_run(self):
        code, out = self.run_main("--inputs", str(self.inputs), "--viewer-dir", str(self.viewer),
                                  "--date", "20261210", "--dry-run")
        self.assertEqual(code, 0)
        self.assertEqual(len(out.strip().splitlines()), 1)
        self.assertIn("would write: ", out)


if __name__ == "__main__":
    unittest.main()
