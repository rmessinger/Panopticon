"""Contracts for the v2 paved-areas compose script: homography, targets, refusals, three-panel layout.

Synthetic frames and a synthetic renders.json in a temporary directory. No real ortho, no network.
"""

import contextlib
import importlib.util
import io
import json
import math
import os
import tempfile
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

from scripts.geo.sedan_paved_areas_inputs import Ortho

SCRIPT = Path(__file__).resolve().parents[2] / "r6-g2-paved-areas" / "compose_paved_areas.py"
SPEC = importlib.util.spec_from_file_location("compose_paved_areas_under_test", SCRIPT)
compose = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(compose)

FRAME = 200
GEO = {"originEasting": 639841.9969767919, "originNorthing": 5506768.178955606, "metersPerGameUnit": 0.3048}
GROUND_POINTS = [(0, 0), (FRAME, 0), (0, FRAME), (FRAME, FRAME), (100, 50), (40, 160)]


def similarity_world(u, v):
    scale, angle, tx, ty = 0.5, 0.3, 1000.0, 2000.0
    cos, sin = math.cos(angle), math.sin(angle)
    return (scale * (cos * u - sin * v) + tx, scale * (sin * u + cos * v) + ty)


def control_points(world=similarity_world, noise_px=0.0):
    points = []
    for index, (u, v) in enumerate(GROUND_POINTS):
        x, y = world(u, v)
        if index == 0 and noise_px:
            x += noise_px
        points.append({"x": x, "y": y, "u": u, "v": v})
    return points


def write_frame(path, rgb):
    path.parent.mkdir(parents=True, exist_ok=True)
    Image.new("RGB", (FRAME, FRAME), rgb).save(path)


def synthetic_run(root, shots=("aerial", "parking-closeup", "pedestrian-closeup", "lot-topdown",
                               "castle-strip-topdown"), noisy=None):
    run = root / "run-1"
    shot_records = []
    for index, name in enumerate(shots):
        frames = {}
        for key, rgb in (("off", (40, 40, 40)), ("on", (200, 200, 200)),
                         ("bareOff", (10, 10, 10)), ("bareOn", (20, 20, 20))):
            path = run / "frames" / f"{name}-{key}.png"
            write_frame(path, rgb)
            frames[key] = {"path": str(path), "sha256": ""}
        write_frame(run / "frames" / f"{name}-gate-masks.png", (255, 0, 0))
        record = {"shot": name, "frames": frames}
        if name in ("lot-topdown", "castle-strip-topdown"):
            record["groundControlPoints"] = control_points(noise_px=10.0 if noisy == name else 0.0)
        shot_records.append(record)
    receipt = {"frameSize": FRAME, "shots": shot_records, "geospatialTransform": GEO}
    (run / "receipts").mkdir(parents=True, exist_ok=True)
    (run / "receipts" / "renders.json").write_text(json.dumps(receipt), encoding="utf-8")
    return run, receipt


def ortho_stub():
    pixels = np.full((400, 400, 3), 90, dtype=np.uint8)
    return Ortho(pixels, GEO["originEasting"] - 60.0, GEO["originNorthing"] + 60.0, 0.5, 0.5)


class HomographyTests(unittest.TestCase):
    def test_similarity_is_recovered_and_maps_corners(self):
        frame = [(u, v) for u, v in GROUND_POINTS]
        world = [similarity_world(u, v) for u, v in GROUND_POINTS]
        homography = compose.fit_homography(frame, world)
        corners = np.array([(0, 0), (FRAME, 0), (0, FRAME), (FRAME, FRAME)], dtype=float)
        mapped = compose.apply_homography(homography, corners)
        expected = np.array([similarity_world(u, v) for u, v in corners])
        self.assertLess(float(np.max(np.abs(mapped - expected))), 1e-6)

    def test_residual_is_zero_for_exact_control_points(self):
        frame = [(u, v) for u, v in GROUND_POINTS]
        world = [similarity_world(u, v) for u, v in GROUND_POINTS]
        homography = compose.fit_homography(frame, world)
        self.assertLess(compose.residual_px_rms(homography, frame, world), 1e-6)


class TargetPlanTests(unittest.TestCase):
    def test_default_placement(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            viewer = root / "viewer"
            top = ("aerial", "parking-closeup", "pedestrian-closeup", compose.ORTHO_COMPARE)
            plan = compose.plan_targets(receipt, str(run), str(viewer), "v2", "20261210", top)
            targets = [entry["target"] for entry in plan]
            top_level = {Path(t).name for t in targets if os.path.dirname(t) == str(viewer)}
            self.assertEqual({"trackr-r6-g2-paved-areas-aerial-v2-20261210.png",
                              "trackr-r6-g2-paved-areas-parking-closeup-v2-20261210.png",
                              "trackr-r6-g2-paved-areas-pedestrian-closeup-v2-20261210.png",
                              "trackr-r6-g2-paved-areas-ortho-compare-v2-20261210.png"}, top_level)
            frames = viewer / "frames" / "r6-g2-paved-areas-v2"
            for target in targets:
                if os.path.dirname(target) != str(viewer):
                    self.assertEqual(str(frames), os.path.dirname(target), target)
            self.assertIn(str(frames / "trackr-r6-g2-paved-areas-castle-strip-ortho-v2-20261210.png"), targets)
            self.assertIn(str(frames / "lot-topdown-paved-on-v2-20261210.png"), targets)
            self.assertIn(str(frames / "castle-strip-topdown-gate-masks-v2-20261210.png"), targets)
            self.assertIn(str(frames / "lot-topdown-bare-off-v2-20261210.png"), targets)
            self.assertIn(str(frames / "trackr-r6-g2-paved-areas-lot-topdown-crop-v2-20261210.png"), targets)

    def test_existing_target_is_refused_with_exit_two(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, _ = synthetic_run(root)
            viewer = root / "viewer"
            viewer.mkdir()
            existing = viewer / "trackr-r6-g2-paved-areas-aerial-v2-20261210.png"
            existing.write_bytes(b"keep")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = compose.main(["--run", str(run), "--viewer-dir", str(viewer), "--date", "20261210"])
            self.assertEqual(2, code)
            self.assertIn(str(existing), out.getvalue())
            self.assertEqual(b"keep", existing.read_bytes())
            self.assertFalse((viewer / "frames").exists())

    def test_dry_run_writes_nothing_and_prints_the_plan(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            viewer = root / "viewer"
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = compose.main(["--run", str(run), "--viewer-dir", str(viewer), "--date", "20261210",
                                     "--dry-run"])
            self.assertEqual(0, code)
            lines = [line for line in out.getvalue().splitlines() if line.startswith("would write: ")]
            expected = compose.plan_targets(receipt, str(run), str(viewer), "v2", "20261210",
                                            ("aerial", "parking-closeup", "pedestrian-closeup", "ortho-compare"))
            self.assertEqual(len(expected), len(lines))
            self.assertFalse(viewer.exists())

    def test_shot_without_control_points_is_refused(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            for shot in receipt["shots"]:
                if shot["shot"] == "castle-strip-topdown":
                    del shot["groundControlPoints"]
            (run / "receipts" / "renders.json").write_text(json.dumps(receipt), encoding="utf-8")
            with self.assertRaises(compose.ComposeError):
                compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", "20261210",
                                     ("aerial", "ortho-compare"))

    def test_fit_residual_above_two_pixels_is_refused(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root, noisy="lot-topdown")
            with self.assertRaises(compose.ComposeError) as raised:
                compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", "20261210",
                                     ("aerial", "ortho-compare"))
            self.assertIn("RMS", str(raised.exception))


class ThreePanelTests(unittest.TestCase):
    def test_width_and_middle_panel_equal_the_resized_on_frame(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            entry = {"kind": "ortho", "shot": "lot-topdown", "date": "20261210",
                     "off": receipt["shots"][3]["frames"]["off"]["path"],
                     "on": receipt["shots"][3]["frames"]["on"]["path"],
                     "homography": compose.fit_homography([(u, v) for u, v in GROUND_POINTS],
                                                          [similarity_world(u, v) for u, v in GROUND_POINTS]),
                     "geo": GEO}
            panel = 120
            canvas = compose.build_ortho_compare(entry, ortho_stub(), panel)
            self.assertEqual(compose.MARGIN + 3 * panel + 2 * compose.GAP + compose.MARGIN, canvas.size[0])
            top = compose.HEADER_HEIGHT + compose.HEADER_GAP
            middle = canvas.crop((compose.MARGIN + panel + compose.GAP, top,
                                  compose.MARGIN + 2 * panel + compose.GAP, top + panel))
            expected = Image.open(entry["on"]).convert("RGB").resize((panel, panel), Image.LANCZOS)
            self.assertEqual(expected.tobytes(), middle.tobytes())


if __name__ == "__main__":
    unittest.main()
