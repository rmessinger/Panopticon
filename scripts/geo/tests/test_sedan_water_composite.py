import argparse
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.append("/usr/lib/python3/dist-packages")
import numpy as np
from PIL import Image

from scripts.geo.sedan_water_composite import create


class WaterCompositeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.n = 3
        points = []
        for j in range(self.n):
            for i in range(self.n):
                points.append([i / 2, 1 - j / 2, i * 3 + 1, j * 3 + 1, 0])
        self.points = points
        self._grid("off.json", points)
        self._grid("on.json", points)
        Image.fromarray(np.full((7, 7, 3), 50, dtype=np.uint8)).save(self.root / "off.png")
        on = np.full((7, 7, 3), 60, dtype=np.uint8)
        Image.fromarray(on).save(self.root / "on.png")
        self._ortho()

    def tearDown(self):
        self.tmp.cleanup()

    def _grid(self, name, points):
        (self.root / name).write_text(json.dumps({"n": self.n, "points": points}))

    def _ortho(self):
        from osgeo import gdal
        data = np.stack([np.full((5875, 5523), c, dtype=np.uint8) for c in (40, 80, 120)])
        ds = gdal.GetDriverByName("GTiff").Create(str(self.root / "ortho.tif"), 5523, 5875, 3, gdal.GDT_Byte)
        ds.SetGeoTransform((0, .2, 0, 1100, 0, -.2))
        for band in range(3):
            ds.GetRasterBand(band + 1).WriteArray(data[band])
        ds = None

    def args(self, out):
        return argparse.Namespace(off_frame=str(self.root / "off.png"), on_frame=str(self.root / "on.png"),
                                  off_grid=str(self.root / "off.json"), on_grid=str(self.root / "on.json"),
                                  ortho=str(self.root / "ortho.tif"), out=str(out))

    def test_rejects_mismatched_grids(self):
        changed = [row[:] for row in self.points]
        changed[0][2] += 1
        self._grid("on.json", changed)
        with self.assertRaisesRegex(ValueError, "grid points differ"):
            create(self.args(self.root / "out"))

    def test_matching_geometry_and_amplified_difference_are_recorded(self):
        out = self.root / "out"
        receipt = json.loads(create(self.args(out)).read_text())
        self.assertTrue(receipt["cameraGrid"]["offOnDimensionsEqual"])
        self.assertTrue(receipt["cameraGrid"]["gridPointsEqual"])
        self.assertEqual(receipt["difference"]["factor"], 8)
        self.assertTrue(receipt["difference"]["amplified"])
        self.assertIn("amplified x8", receipt["difference"]["panelLabel"])
        self.assertTrue(all(item["bytes"] < 20_000_000 for item in receipt["outputs"].values()))

    def test_refuses_existing_root(self):
        out = self.root / "exists"
        out.mkdir()
        with self.assertRaisesRegex(ValueError, "existing output root"):
            create(self.args(out))

    def test_output_is_deterministic(self):
        one, two = self.root / "one", self.root / "two"
        r1 = json.loads(create(self.args(one)).read_text())
        r2 = json.loads(create(self.args(two)).read_text())
        for name in ("off-on.png", "aerial-on.png"):
            self.assertEqual(r1["outputs"][name]["sha256"], r2["outputs"][name]["sha256"])

    def test_aerial_mapping_preserves_north_top_and_south_bottom(self):
        frame = np.zeros((7, 7, 3), dtype=np.uint8)
        frame[:3, :, 0] = 220
        frame[4:, :, 2] = 220
        Image.fromarray(frame).save(self.root / "on.png")
        out = self.root / "asymmetric"
        create(self.args(out))
        with Image.open(out / "candidate/aerial-on.png") as result:
            size, header, gap = 256, 100, 10
            x = size + gap + size // 2
            north = result.getpixel((x, header + 20))
            south = result.getpixel((x, header + size - 20))
        self.assertGreater(north[0], north[2], f"north/top should sample red frame top, got {north}")
        self.assertGreater(south[2], south[0], f"south/bottom should sample blue frame bottom, got {south}")


if __name__ == "__main__":
    unittest.main()
