import importlib.util
import io
import json
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

from PIL import Image, ImageChops

spec = importlib.util.spec_from_file_location(
    "compose_building_kit",
    Path(__file__).resolve().parents[1] / "r6-g1-building-kit" / "compose_building_kit.py")
composer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(composer)

DATE = "20261209"
OFF_COLOR = (220, 40, 40)
ON_COLOR = (40, 70, 220)
GATE_COLOR = (200, 10, 200)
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

    def add_shot(self, name, size=(200, 200), focus=None, gradient=False, gate_masks=False):
        off = self.frames_dir / f"{name}-off.png"
        on = self.frames_dir / f"{name}-on.png"
        if gradient:
            gradient_frame(size).save(off)
            gradient_frame(size, 80).save(on)
        else:
            Image.new("RGB", size, OFF_COLOR).save(off)
            Image.new("RGB", size, ON_COLOR).save(on)
        if gate_masks:
            Image.new("RGB", size, GATE_COLOR).save(self.frames_dir / f"{name}-gate-masks.png")
        shot = {"name": name,
                "off": {"path": str(off), "sha256": "0" * 64},
                "on": {"path": str(on), "sha256": "0" * 64}}
        if focus is not None:
            shot["focusBounds"] = focus
        self.shots.append(shot)

    def write_receipt(self):
        receipt = {"frameSize": 200, "shots": self.shots}
        (self.run_dir / "receipts").mkdir(parents=True, exist_ok=True)
        with open(self.run_dir / "receipts" / "renders.json", "w") as fh:
            json.dump(receipt, fh)

    def run_main(self, extra=(), top_level=None):
        argv = ["--run", str(self.run_dir), "--viewer-dir", str(self.viewer), "--date", DATE]
        if top_level is not None:
            argv += ["--top-level", top_level]
        argv += list(extra)
        buffer = io.StringIO()
        with redirect_stdout(buffer), redirect_stderr(buffer):
            status = composer.main(argv)
        return status, buffer.getvalue()

    def full_path(self, name):
        return self.viewer / f"trackr-r6-g1-building-kit-{name}-v1-{DATE}.png"

    def crop_path(self, name):
        return self.copies_dir() / f"trackr-r6-g1-building-kit-{name}-crop-v1-{DATE}.png"

    def frames_full_path(self, name):
        return self.copies_dir() / f"trackr-r6-g1-building-kit-{name}-v1-{DATE}.png"

    def reference_path(self, name="street-brick"):
        return self.viewer / f"trackr-r6-g1-building-kit-reference-vs-{name}-v1-{DATE}.png"

    def make_reference(self):
        path = self.root / "r3-01-reference.png"
        Image.new("RGB", (1024, 768), REFERENCE_COLOR).save(path)
        return path

    def copies_dir(self):
        return self.viewer / "frames" / "r6-g1-building-kit-v1"

    def top_level_files(self):
        return {path.name for path in self.viewer.iterdir() if path.is_file()} if self.viewer.exists() else set()

    def assert_panel_equals(self, composite, side, box, expected_image):
        origin = ((composer.MARGIN, PANEL_TOP) if side == "left"
                  else (composer.MARGIN + composer.PANEL + composer.GAP, PANEL_TOP))
        side_length = expected_image.size[0]
        region = composite.crop((origin[0], origin[1], origin[0] + side_length, origin[1] + side_length))
        self.assertIsNone(ImageChops.difference(region, expected_image.crop(box)).getbbox())

    def test_composite_layout_and_panel_sources(self):
        self.add_shot("aerial")
        self.write_receipt()
        status, output = self.run_main(top_level="aerial")
        self.assertEqual(0, status)
        self.assertIn(f"{self.full_path('aerial')} ", output)
        composite = Image.open(self.full_path("aerial"))
        self.assertEqual(CANVAS, composite.size)
        self.assertEqual((24, 24, 28), composite.getpixel((2, 2)))
        self.assertEqual(OFF_COLOR, composite.getpixel((16 + 380, PANEL_TOP + 380)))
        self.assertEqual(ON_COLOR, composite.getpixel((16 + 760 + 16 + 380, PANEL_TOP + 380)))
        crop = Image.open(self.crop_path("aerial"))
        self.assertEqual(CANVAS, crop.size)
        # 200 px frames: the largest square of at most 760 px is the full frame.
        self.assertEqual(OFF_COLOR, crop.getpixel((16 + 5, PANEL_TOP + 5)))
        self.assertEqual(ON_COLOR, crop.getpixel((16 + 760 + 16 + 5, PANEL_TOP + 5)))
        self.assertEqual({"aerial-off.png", "aerial-on.png", self.crop_path("aerial").name},
                         {path.name for path in self.copies_dir().iterdir()})

    def test_top_level_receives_only_selected_composites_and_reference(self):
        self.add_shot("street-brick")
        self.add_shot("town-closeup")
        self.add_shot("aerial")
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference)))
        self.assertEqual(0, status)
        self.assertEqual(
            {self.full_path("street-brick").name, self.full_path("town-closeup").name, self.reference_path().name},
            self.top_level_files())
        self.assertEqual(
            {self.frames_full_path("aerial").name,
             *(self.crop_path(name).name for name in ("street-brick", "town-closeup", "aerial")),
             *(f"{name}-{kind}.png" for name in ("street-brick", "town-closeup", "aerial") for kind in ("off", "on"))},
            {path.name for path in self.copies_dir().iterdir()})
        self.assertIn(f"{self.reference_path()} ", output)

    def test_custom_top_level_list_moves_composites(self):
        self.add_shot("aerial")
        self.add_shot("street-brick")
        self.write_receipt()
        status, _ = self.run_main(top_level="aerial")
        self.assertEqual(0, status)
        self.assertTrue(self.full_path("aerial").is_file())
        self.assertEqual(
            {self.full_path("aerial").name},
            self.top_level_files())
        self.assertTrue(self.frames_full_path("street-brick").is_file())
        self.assertTrue(self.crop_path("aerial").is_file())
        self.assertTrue(self.crop_path("street-brick").is_file())

    def test_unknown_top_level_shot_is_an_argparse_error(self):
        self.add_shot("aerial")
        self.write_receipt()
        with self.assertRaises(SystemExit) as raised:
            self.run_main(top_level="missing-shot")
        self.assertEqual(2, raised.exception.code)
        self.assertFalse(self.viewer.exists())

    def test_crop_is_centred_on_focus_bounds(self):
        self.add_shot("mid", size=(800, 800),
                      focus={"x0": 370, "y0": 370, "x1": 470, "y1": 470}, gradient=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main(top_level="mid")[0])
        composite = Image.open(self.crop_path("mid"))
        self.assert_panel_equals(composite, "left", (40, 40, 800, 800),
                                 Image.open(self.frames_dir / "mid-off.png"))
        self.assert_panel_equals(composite, "right", (40, 40, 800, 800),
                                 Image.open(self.frames_dir / "mid-on.png"))

    def test_crop_clamps_near_frame_edge(self):
        self.add_shot("edge", size=(800, 800),
                      focus={"x0": 0, "y0": 700, "x1": 40, "y1": 740}, gradient=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main(top_level="edge")[0])
        composite = Image.open(self.crop_path("edge"))
        self.assert_panel_equals(composite, "left", (0, 40, 760, 800),
                                 Image.open(self.frames_dir / "edge-off.png"))

    def test_crop_without_focus_bounds_centres_on_frame(self):
        self.add_shot("whole", size=(800, 800), gradient=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main(top_level="whole")[0])
        composite = Image.open(self.crop_path("whole"))
        self.assert_panel_equals(composite, "left", (20, 20, 780, 780),
                                 Image.open(self.frames_dir / "whole-off.png"))

    def test_existing_target_blocks_all_writes(self):
        self.add_shot("aerial")
        self.write_receipt()
        self.viewer.mkdir(parents=True)
        blocker = self.full_path("aerial")
        blocker.write_bytes(b"existing")
        before = sorted(path.name for path in self.viewer.rglob("*"))
        status, output = self.run_main(top_level="aerial")
        self.assertEqual(2, status)
        self.assertIn(f"exists: {blocker}", output)
        self.assertEqual(before, sorted(path.name for path in self.viewer.rglob("*")))

    def test_dry_run_writes_nothing(self):
        self.add_shot("aerial")
        self.write_receipt()
        status, output = self.run_main(extra=("--dry-run",), top_level="aerial")
        self.assertEqual(0, status)
        self.assertFalse(self.viewer.exists())
        self.assertIn(f"would write: {self.full_path('aerial')}", output)
        self.assertIn(f"would write: {self.crop_path('aerial')}", output)

    def test_reference_composite_uses_reference_and_on_frame_panels(self):
        self.add_shot("street-brick", gradient=True)
        self.add_shot("town-closeup")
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
        on = Image.open(self.frames_dir / "street-brick-on.png")
        expected = on.crop((0, 0, 200, 150)).resize((760, 570), Image.LANCZOS)
        actual = composite.crop((right_x, PANEL_TOP, right_x + 760, PANEL_TOP + 570))
        self.assertIsNone(ImageChops.difference(expected, actual).getbbox())
        self.assertEqual({self.full_path("street-brick").name, self.full_path("town-closeup").name,
                          self.reference_path().name}, self.top_level_files())

    def test_existing_reference_target_blocks_every_write(self):
        self.add_shot("street-brick")
        self.add_shot("town-closeup")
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
        self.add_shot("town-closeup")
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference), "--reference-only"))
        self.assertEqual(0, status)
        self.assertIn(f"{self.reference_path()} ", output)
        self.assertEqual([self.reference_path()], [path for path in self.viewer.rglob("*") if path.is_file()])

    def test_reference_only_dry_run_lists_only_the_reference_composite(self):
        self.add_shot("street-brick")
        self.add_shot("town-closeup")
        self.write_receipt()
        reference = self.make_reference()
        status, output = self.run_main(extra=("--reference", str(reference), "--reference-only", "--dry-run"))
        self.assertEqual(0, status)
        self.assertEqual([f"would write: {self.reference_path()}"], output.strip().splitlines())
        self.assertFalse(self.viewer.exists())

    def test_gate_masks_frame_copied_when_present(self):
        self.add_shot("aerial", gate_masks=True)
        self.write_receipt()
        self.assertEqual(0, self.run_main(top_level="aerial")[0])
        self.assertEqual({"aerial-off.png", "aerial-on.png", "aerial-gate-masks.png", self.crop_path("aerial").name},
                         {path.name for path in self.copies_dir().iterdir()})

    def test_gate_masks_frame_skipped_when_absent(self):
        self.add_shot("aerial")
        self.write_receipt()
        self.assertEqual(0, self.run_main(top_level="aerial")[0])
        self.assertEqual({"aerial-off.png", "aerial-on.png", self.crop_path("aerial").name},
                         {path.name for path in self.copies_dir().iterdir()})

    def test_unknown_reference_shot_is_an_argparse_error(self):
        self.add_shot("aerial")
        self.write_receipt()
        reference = self.make_reference()
        with self.assertRaises(SystemExit) as raised:
            self.run_main(extra=("--reference", str(reference), "--reference-shot", "missing-shot"),
                          top_level="aerial")
        self.assertEqual(2, raised.exception.code)
        self.assertFalse(self.viewer.exists())


if __name__ == "__main__":
    unittest.main()
