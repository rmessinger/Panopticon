import importlib.util
import io
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path

from PIL import Image, ImageChops

spec = importlib.util.spec_from_file_location(
    "compose_building_textures",
    Path(__file__).resolve().parents[1] / "r5-g15-building-textures" / "compose_building_textures.py")
composer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(composer)

DATE = "20261209"
PLAIN_COLOR = (220, 40, 40)
TEXTURED_COLOR = (40, 70, 220)
REFERENCE_COLOR = (180, 120, 60)
# Layout literals matching the script constants: 16 + 760 + 16 + 760 + 16 wide,
# 48 + 8 + 760 + 4 + 24 + 8 tall.
CANVAS = (1568, 852)
PANEL_TOP = 56


def gradient_pixel(x, y, offset=0):
    return ((x * 7) % 251, (y * 11) % 249, ((x + y + offset) % 256))


def gradient_frame(size, offset=0):
    width, height = size
    data = bytearray()
    for y in range(height):
        for x in range(width):
            data.extend(gradient_pixel(x, y, offset))
    return Image.frombytes("RGB", size, bytes(data))


class ComposerTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = Path(self._tmp.name)
        self.run_dir = self.root / "run"
        self.frames_dir = self.run_dir / "frames"
        self.frames_dir.mkdir(parents=True)
        self.viewer = self.root / "viewer"
        self.shots = []

    def tearDown(self):
        self._tmp.cleanup()

    def add_shot(self, name, size=(200, 200), focus=None, gradient=False, optional=False):
        plain = self.frames_dir / f"{name}-plain.png"
        textured = self.frames_dir / f"{name}-textured.png"
        if gradient:
            gradient_frame(size).save(plain)
            gradient_frame(size, 80).save(textured)
        else:
            Image.new("RGB", size, PLAIN_COLOR).save(plain)
            Image.new("RGB", size, TEXTURED_COLOR).save(textured)
        if optional:
            Image.new("RGB", size, (10, 200, 10)).save(self.frames_dir / f"{name}-surface-classes.png")
            Image.new("RGB", size, (200, 10, 200)).save(self.frames_dir / f"{name}-gate-masks.png")
        shot = {"name": name,
                "plain": {"path": str(plain), "sha256": "0" * 64},
                "textured": {"path": str(textured), "sha256": "0" * 64}}
        if focus is not None:
            shot["focusBounds"] = focus
        self.shots.append(shot)

    def write_receipt(self):
        receipt = {"frameSize": 200, "shots": self.shots}
        (self.run_dir / "receipts").mkdir(parents=True, exist_ok=True)
        with open(self.run_dir / "receipts" / "renders.json", "w") as fh:
            json.dump(receipt, fh)

    def run_main(self, extra=()):
        argv = ["--run", str(self.run_dir), "--viewer-dir", str(self.viewer),
                "--date", DATE, *extra]
        buffer = io.StringIO()
        with redirect_stdout(buffer):
            status = composer.main(argv)
        return status, buffer.getvalue()

    def full_path(self, name):
        return self.viewer / f"trackr-r5-g15-building-textures-{name}-v1-{DATE}.png"

    def crop_path(self, name):
        return self.viewer / f"trackr-r5-g15-building-textures-{name}-crop-v1-{DATE}.png"

    def reference_path(self, name="street-brick"):
        return self.viewer / f"trackr-r5-g15-building-textures-reference-vs-{name}-v1-{DATE}.png"

    def make_reference(self):
        path = self.root / "r3-01-reference.png"
        Image.new("RGB", (1024, 768), REFERENCE_COLOR).save(path)
        return path

    def copies_dir(self):
        return self.viewer / "frames" / "r5-g15-building-textures-v1"

    def assert_panel_equals(self, composite, side, box, expected_image):
        origin = ((composer.MARGIN, PANEL_TOP) if side == "left"
                  else (composer.MARGIN + composer.PANEL + composer.GAP, PANEL_TOP))
        side_length = expected_image.size[0]
        region = composite.crop((origin[0], origin[1], origin[0] + side_length, origin[1] + side_length))
        self.assertIsNone(ImageChops.difference(region, expected_image.crop(box)).getbbox())

    def test_composite_layout_and_panel_sources(self):
        self.add_shot("aerial")
        self.write_receipt()
        status, output = self.run_main()
        self.assertEqual(0, status)
        self.assertIn(f"{self.full_path('aerial')} ", output)
        composite = Image.open(self.full_path("aerial"))
        self.assertEqual(CANVAS, composite.size)
        self.assertEqual((24, 24, 28), composite.getpixel((2, 2)))
        self.assertEqual(PLAIN_COLOR, composite.getpixel((16 + 380, PANEL_TOP + 380)))
        self.assertEqual(TEXTURED_COLOR, composite.getpixel((16 + 760 + 16 + 380, PANEL_TOP + 380)))
        crop = Image.open(self.crop_path("aerial"))
        self.assertEqual(CANVAS, crop.size)
        # 200 px frames: the largest square of at most 760 px is the full frame.
        self.assertEqual(PLAIN_COLOR, crop.getpixel((16 + 5, PANEL_TOP + 5)))
        self.assertEqual(TEXTURED_COLOR, crop.getpixel((16 + 760 + 16 + 5, PANEL_TOP + 5)))

    def test_crop_is_centred_on_focus_bounds(self):
        self.add_shot("mid", size=(800, 800),
                      focus={"x0": 370, "y0": 370, "x1": 470, "y1": 470}, gradient=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main()[0])
        composite = Image.open(self.crop_path("mid"))
        self.assert_panel_equals(composite, "left", (40, 40, 800, 800),
                                 Image.open(self.frames_dir / "mid-plain.png"))
        self.assert_panel_equals(composite, "right", (40, 40, 800, 800),
                                 Image.open(self.frames_dir / "mid-textured.png"))

    def test_crop_clamps_near_frame_edge(self):
        self.add_shot("edge", size=(800, 800),
                      focus={"x0": 0, "y0": 700, "x1": 40, "y1": 740}, gradient=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main()[0])
        composite = Image.open(self.crop_path("edge"))
        self.assert_panel_equals(composite, "left", (0, 40, 760, 800),
                                 Image.open(self.frames_dir / "edge-plain.png"))

    def test_crop_without_focus_bounds_centres_on_frame(self):
        self.add_shot("whole", size=(800, 800), gradient=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main()[0])
        composite = Image.open(self.crop_path("whole"))
        self.assert_panel_equals(composite, "left", (20, 20, 780, 780),
                                 Image.open(self.frames_dir / "whole-plain.png"))

    def test_existing_target_blocks_all_writes(self):
        self.add_shot("aerial")
        self.write_receipt()
        self.viewer.mkdir(parents=True)
        blocker = self.full_path("aerial")
        blocker.write_bytes(b"existing")
        before = sorted(path.name for path in self.viewer.rglob("*"))
        status, output = self.run_main()
        self.assertEqual(2, status)
        self.assertIn(f"exists: {blocker}", output)
        self.assertEqual(before, sorted(path.name for path in self.viewer.rglob("*")))

    def test_dry_run_writes_nothing(self):
        self.add_shot("aerial")
        self.write_receipt()
        status, output = self.run_main(extra=("--dry-run",))
        self.assertEqual(0, status)
        self.assertFalse(self.viewer.exists())
        self.assertIn(f"would write: {self.full_path('aerial')}", output)
        self.assertIn(f"would write: {self.crop_path('aerial')}", output)

    def test_reference_composite_uses_reference_and_textured_panels(self):
        self.add_shot("street-brick", gradient=True)
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference)))
        self.assertEqual(0, status)
        target = self.reference_path()
        self.assertIn(f"{target} ", output)
        composite = Image.open(target)
        self.assertEqual((1568, 662), composite.size)
        self.assertEqual(REFERENCE_COLOR, composite.getpixel((composer.MARGIN, PANEL_TOP)))
        self.assertEqual(REFERENCE_COLOR, composite.getpixel((composer.MARGIN + 759, PANEL_TOP + 569)))
        right_x = composer.MARGIN + composer.PANEL + composer.GAP
        textured = Image.open(self.frames_dir / "street-brick-textured.png")
        expected = textured.crop((0, 0, 200, 150)).resize((760, 570), Image.LANCZOS)
        actual = composite.crop((right_x, PANEL_TOP, right_x + 760, PANEL_TOP + 570))
        self.assertIsNone(ImageChops.difference(expected, actual).getbbox())

    def test_existing_reference_target_blocks_every_write(self):
        self.add_shot("street-brick")
        self.write_receipt()
        reference = self.make_reference()
        self.viewer.mkdir(parents=True)
        blocker = self.reference_path()
        blocker.write_bytes(b"existing reference")
        before = sorted(str(path.relative_to(self.viewer)) for path in self.viewer.rglob("*"))
        status, output = self.run_main(extra=("--reference", str(reference), "--reference-only"))
        self.assertEqual(2, status)
        self.assertIn(f"exists: {blocker}", output)
        self.assertEqual(before, sorted(str(path.relative_to(self.viewer)) for path in self.viewer.rglob("*")))
        self.assertFalse(self.full_path("street-brick").exists())

    def test_reference_only_writes_exactly_one_file(self):
        self.add_shot("street-brick")
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference), "--reference-only"))
        self.assertEqual(0, status)
        self.assertIn(f"{self.reference_path()} ", output)
        self.assertEqual([self.reference_path()], [path for path in self.viewer.rglob("*") if path.is_file()])

    def test_reference_only_dry_run_lists_only_the_reference_composite(self):
        self.add_shot("street-brick")
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference), "--reference-only", "--dry-run"))
        self.assertEqual(0, status)
        self.assertEqual([f"would write: {self.reference_path()}"], output.strip().splitlines())
        self.assertFalse(self.viewer.exists())

    def test_reference_target_is_in_dry_run_plan(self):
        self.add_shot("street-brick")
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference), "--dry-run"))
        self.assertEqual(0, status)
        self.assertIn(f"would write: {self.reference_path()}", output)
        self.assertFalse(self.viewer.exists())

    def test_without_reference_no_reference_composite_is_written(self):
        self.add_shot("street-brick")
        self.write_receipt()
        status, _ = self.run_main()
        self.assertEqual(0, status)
        self.assertFalse(self.reference_path().exists())

    def test_optional_frames_copied_when_present(self):
        self.add_shot("aerial", optional=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main()[0])
        for name in ("aerial-plain.png", "aerial-textured.png",
                     "aerial-surface-classes.png", "aerial-gate-masks.png"):
            self.assertTrue((self.copies_dir() / name).is_file(), name)

    def test_optional_frames_skipped_when_absent(self):
        self.add_shot("aerial")
        self.write_receipt()
        self.assertEqual(0, self.run_main()[0])
        self.assertEqual({"aerial-plain.png", "aerial-textured.png"},
                         {path.name for path in self.copies_dir().iterdir()})


if __name__ == "__main__":
    unittest.main()
