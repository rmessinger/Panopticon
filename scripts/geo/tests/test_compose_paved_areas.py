"""Contracts for the v2 paved-areas compose script: homography, targets, triptychs, sheet, refusals.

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
TOPDOWN_A = "topdown-osm-way-560300500"
TOPDOWN_B = "topdown-osm-relation-6932649-1"
DEFAULT_SHOTS = ("aerial", "parking-closeup", "pedestrian-closeup", "lot-topdown", TOPDOWN_A, TOPDOWN_B)
TOP = ("aerial", "parking-closeup", "pedestrian-closeup", compose.ORTHO_COMPARE)
DATE = "20261210"


def similarity_world(u, v):
    scale, angle, tx, ty = 0.5, 0.3, 1000.0, 2000.0
    cos, sin = math.cos(angle), math.sin(angle)
    return (scale * (cos * u - sin * v) + tx, scale * (sin * u + cos * v) + ty)


def control_points(noise_px=0.0):
    points = []
    for index, (u, v) in enumerate(GROUND_POINTS):
        x, y = similarity_world(u, v)
        if index == 0 and noise_px:
            x += noise_px
        points.append({"x": x, "y": y, "u": u, "v": v})
    return points


def write_frame(path, rgb):
    path.parent.mkdir(parents=True, exist_ok=True)
    Image.new("RGB", (FRAME, FRAME), rgb).save(path)


def needs_control_points(name):
    return name == compose.LOT_TOP_SHOT or name.startswith(compose.TOPDOWN_PREFIX)


def synthetic_run(root, shots=DEFAULT_SHOTS, noisy=None, drop_points=None):
    run = root / "run-1"
    records = []
    for name in shots:
        frames = {}
        for key, rgb in (("off", (40, 40, 40)), ("on", (200, 200, 200)),
                         ("bareOff", (10, 10, 10)), ("bareOn", (20, 20, 20))):
            path = run / "frames" / f"{name}-{key}.png"
            write_frame(path, rgb)
            frames[key] = {"path": str(path), "sha256": ""}
        write_frame(run / "frames" / f"{name}-gate-masks.png", (255, 0, 0))
        record = {"shot": name, "frames": frames}
        if needs_control_points(name):
            record["groundControlPoints"] = control_points(noise_px=10.0 if noisy == name else 0.0)
            record["topDown"] = True
        records.append(record)
    if drop_points:
        for record in records:
            if record["shot"] == drop_points:
                del record["groundControlPoints"]
    write_frame(run / "frames" / "occlusion-diagnostic.png", (7, 7, 7))
    receipt = {"frameSize": FRAME, "shots": records, "geospatialTransform": GEO,
               "occlusionDiagnostics": [{"lot": "osm-way-560300500", "shot": TOPDOWN_A, "insideChanged": 0,
                                         "evaluatedSamples": 0, "topdownInsideShare": None,
                                         "reason": "no evaluated samples"}]}
    (run / "receipts").mkdir(parents=True, exist_ok=True)
    (run / "receipts" / "renders.json").write_text(json.dumps(receipt), encoding="utf-8")
    return run, receipt


def ortho_stub():
    pixels = np.full((400, 400, 3), 90, dtype=np.uint8)
    return Ortho(pixels, GEO["originEasting"] - 60.0, GEO["originNorthing"] + 60.0, 0.5, 0.5)


def run_main(argv):
    out = io.StringIO()
    err = io.StringIO()
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        code = compose.main(argv)
    return code, out.getvalue(), err.getvalue()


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
    def test_default_placement_with_topdown_shots(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            viewer = root / "viewer"
            plan = compose.plan_targets(receipt, str(run), str(viewer), "v2", DATE, TOP)
            targets = [entry["target"] for entry in plan]
            frames = viewer / "frames" / "r6-g2-paved-areas-v2"
            top_level = {Path(t).name for t in targets if os.path.dirname(t) == str(viewer)}
            self.assertEqual({f"trackr-r6-g2-paved-areas-aerial-v2-{DATE}.png",
                              f"trackr-r6-g2-paved-areas-parking-closeup-v2-{DATE}.png",
                              f"trackr-r6-g2-paved-areas-pedestrian-closeup-v2-{DATE}.png",
                              f"trackr-r6-g2-paved-areas-ortho-compare-v2-{DATE}.png"}, top_level)
            self.assertIn(str(frames / f"trackr-r6-g2-paved-areas-{TOPDOWN_A}-ortho-v2-{DATE}.png"), targets)
            self.assertIn(str(frames / f"trackr-r6-g2-paved-areas-{TOPDOWN_B}-ortho-v2-{DATE}.png"), targets)
            self.assertIn(str(frames / f"trackr-r6-g2-paved-areas-topdown-ortho-sheet-v2-{DATE}.png"), targets)
            self.assertIn(str(frames / f"trackr-r6-g2-paved-areas-lot-topdown-v2-{DATE}.png"), targets)
            self.assertFalse(any("castle" in t for t in targets))

    def test_topdown_copies_go_to_the_topdown_subdirectory_without_composites(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            viewer = root / "viewer"
            plan = compose.plan_targets(receipt, str(run), str(viewer), "v2", DATE, TOP)
            targets = [entry["target"] for entry in plan]
            topdown = viewer / "frames" / "r6-g2-paved-areas-v2" / "topdown"
            for shot in (TOPDOWN_A, TOPDOWN_B):
                for kind in ("paved-off", "paved-on", "bare-off", "bare-on", "gate-masks"):
                    self.assertIn(str(topdown / f"{shot}-{kind}-v2-{DATE}.png"), targets)
                self.assertFalse(any(f"-{shot}-v2-{DATE}.png" in t and "/topdown/" not in t for t in targets))
                self.assertFalse(any(f"-{shot}-crop-v2" in t for t in targets))

    def test_one_triptych_per_topdown_shot_plus_top_level_ortho_compare(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            plan = compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE, TOP)
            ortho = [entry for entry in plan if entry["kind"] == "ortho"]
            self.assertEqual({"lot-topdown", TOPDOWN_A, TOPDOWN_B}, {entry["shot"] for entry in ortho})
            self.assertEqual(3, len(ortho))
            sheets = [entry for entry in plan if entry["kind"] == "sheet"]
            self.assertEqual([[TOPDOWN_A, TOPDOWN_B]], [entry["shots"] for entry in sheets])

    def test_occlusion_diagnostic_is_copied_into_frames_and_never_top_level(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            viewer = root / "viewer"
            plan = compose.plan_targets(receipt, str(run), str(viewer), "v2", DATE, TOP)
            occlusion = [entry for entry in plan if entry["kind"] == "copy" and
                         entry["target"].endswith(f"occlusion-diagnostic-v2-{DATE}.png")]
            self.assertEqual(1, len(occlusion))
            self.assertEqual(str(viewer / "frames" / "r6-g2-paved-areas-v2"),
                             os.path.dirname(occlusion[0]["target"]))
            self.assertEqual(str(run / "frames" / "occlusion-diagnostic.png"), occlusion[0]["source"])
            self.assertFalse(any(os.path.dirname(entry["target"]) == str(viewer)
                                 and "occlusion" in entry["target"] for entry in plan))

    def test_missing_occlusion_diagnostic_is_refused_with_a_clear_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, _ = synthetic_run(root)
            (run / "frames" / "occlusion-diagnostic.png").unlink()
            viewer = root / "viewer"
            code, _, err = run_main(["--run", str(run), "--viewer-dir", str(viewer), "--date", DATE])
            self.assertEqual(2, code)
            self.assertIn("occlusion-diagnostic.png", err)
            self.assertFalse(viewer.exists())

    def test_without_ortho_compare_top_level_lot_topdown_has_no_top_level_triptych(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            plan = compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE,
                                        ("aerial", "parking-closeup", "pedestrian-closeup"))
            ortho_targets = [entry["target"] for entry in plan if entry["kind"] == "ortho"]
            self.assertFalse(any(os.path.dirname(t) == str(root / "viewer") for t in ortho_targets))

    def test_existing_triptych_target_is_refused_with_exit_two(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, _ = synthetic_run(root)
            viewer = root / "viewer"
            existing = viewer / "frames" / "r6-g2-paved-areas-v2" / f"trackr-r6-g2-paved-areas-{TOPDOWN_A}-ortho-v2-{DATE}.png"
            existing.parent.mkdir(parents=True)
            existing.write_bytes(b"keep")
            code, out, _ = run_main(["--run", str(run), "--viewer-dir", str(viewer), "--date", DATE])
            self.assertEqual(2, code)
            self.assertIn(str(existing), out)
            self.assertEqual(b"keep", existing.read_bytes())
            self.assertFalse((viewer / "frames" / "r6-g2-paved-areas-v2" / "topdown").exists())

    def test_existing_target_is_refused_with_exit_two(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, _ = synthetic_run(root)
            viewer = root / "viewer"
            viewer.mkdir()
            existing = viewer / f"trackr-r6-g2-paved-areas-aerial-v2-{DATE}.png"
            existing.write_bytes(b"keep")
            code, out, _ = run_main(["--run", str(run), "--viewer-dir", str(viewer), "--date", DATE])
            self.assertEqual(2, code)
            self.assertIn(str(existing), out)
            self.assertEqual(b"keep", existing.read_bytes())
            self.assertFalse((viewer / "frames").exists())

    def test_dry_run_writes_nothing_and_prints_the_plan(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            viewer = root / "viewer"
            code, out, _ = run_main(["--run", str(run), "--viewer-dir", str(viewer), "--date", DATE, "--dry-run"])
            self.assertEqual(0, code)
            lines = [line for line in out.splitlines() if line.startswith("would write: ")]
            expected = compose.plan_targets(receipt, str(run), str(viewer), "v2", DATE, TOP)
            self.assertEqual(len(expected), len(lines))
            self.assertFalse(viewer.exists())

    def test_topdown_shot_without_control_points_is_refused_with_a_clear_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, _ = synthetic_run(root, drop_points=TOPDOWN_B)
            viewer = root / "viewer"
            code, _, err = run_main(["--run", str(run), "--viewer-dir", str(viewer), "--date", DATE])
            self.assertEqual(2, code)
            self.assertIn(f"shot {TOPDOWN_B} has no groundControlPoints", err)
            self.assertFalse(viewer.exists())

    def test_shot_without_control_points_is_refused(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            for shot in receipt["shots"]:
                if shot["shot"] == TOPDOWN_A:
                    del shot["groundControlPoints"]
            (run / "receipts" / "renders.json").write_text(json.dumps(receipt), encoding="utf-8")
            with self.assertRaises(compose.ComposeError):
                compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE, TOP)

    def test_control_points_with_capitalised_keys_plan_like_lower_case(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            lower = compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE, TOP)
            for shot in receipt["shots"]:
                if "groundControlPoints" in shot:
                    shot["groundControlPoints"] = [{key.upper(): value for key, value in point.items()}
                                                   for point in shot["groundControlPoints"]]
            (run / "receipts" / "renders.json").write_text(json.dumps(receipt), encoding="utf-8")
            upper = compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE, TOP)
            self.assertEqual([entry["target"] for entry in lower], [entry["target"] for entry in upper])
            for before, after in zip(lower, upper):
                if before["kind"] == "ortho":
                    self.assertTrue(np.allclose(before["homography"], after["homography"], atol=1e-9))

    def test_control_point_missing_a_key_is_refused_with_its_name(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            for shot in receipt["shots"]:
                if shot["shot"] == TOPDOWN_A:
                    for point in shot["groundControlPoints"]:
                        del point["v"]
            with self.assertRaises(compose.ComposeError) as raised:
                compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE, TOP)
            self.assertIn("missing v", str(raised.exception))

    def test_fit_residual_above_two_pixels_is_refused(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root, noisy="lot-topdown")
            with self.assertRaises(compose.ComposeError) as raised:
                compose.plan_targets(receipt, str(run), str(root / "viewer"), "v2", DATE, TOP)
            self.assertIn("RMS", str(raised.exception))


class TriptychAndSheetTests(unittest.TestCase):
    def entry_for(self, receipt, name):
        shot = next(s for s in receipt["shots"] if s["shot"] == name)
        return {"kind": "ortho", "shot": name, "date": DATE,
                "off": shot["frames"]["off"]["path"], "on": shot["frames"]["on"]["path"],
                "homography": compose.fit_homography([(u, v) for u, v in GROUND_POINTS],
                                                     [similarity_world(u, v) for u, v in GROUND_POINTS]),
                "geo": GEO}

    def test_three_panel_triptych_has_expected_width_and_middle_panel(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            entry = self.entry_for(receipt, "lot-topdown")
            panel = 120
            canvas = compose.build_ortho_compare(entry, ortho_stub(), panel)
            self.assertEqual(compose.MARGIN + 3 * panel + 2 * compose.GAP + compose.MARGIN, canvas.size[0])
            top = compose.HEADER_HEIGHT + compose.HEADER_GAP
            middle = canvas.crop((compose.MARGIN + panel + compose.GAP, top,
                                  compose.MARGIN + 2 * panel + compose.GAP, top + panel))
            expected = Image.open(entry["on"]).convert("RGB").resize((panel, panel), Image.LANCZOS)
            self.assertEqual(expected.tobytes(), middle.tobytes())

    def test_cell_is_600_px_wide_with_three_panels(self):
        self.assertEqual(600, compose.CELL_WIDTH)
        self.assertEqual(600, 3 * compose.PANEL_WIDTH + 2 * compose.PANEL_GAP)

    def test_sheet_has_three_cells_per_row_and_as_many_rows_as_needed(self):
        cells = []
        for index in range(5):
            thumbnails = [Image.new("RGB", (compose.PANEL_WIDTH, compose.PANEL_WIDTH), (index, 2, 3))
                          for _ in range(3)]
            cells.append((f"overlay-{index}", thumbnails))
        width, rows, height = compose.sheet_layout(5)
        self.assertEqual(8 + 3 * 600 + 2 * 8 + 8, width)
        self.assertEqual(2, rows)
        sheet = compose.build_sheet(cells, DATE)
        self.assertEqual((width, height), sheet.size)

    def test_sheet_for_one_cell_has_one_row(self):
        width, rows, height = compose.sheet_layout(1)
        self.assertEqual(1, rows)
        self.assertEqual(width, compose.build_sheet(
            [("overlay-0", [Image.new("RGB", (compose.PANEL_WIDTH,) * 2, (1, 1, 1))] * 3)], DATE).size[0])


class ScriptTests(unittest.TestCase):
    def test_top_level_names_must_exist(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, _ = synthetic_run(root)
            with contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as raised:
                    compose.main(["--run", str(run), "--viewer-dir", str(root / "v"), "--date", DATE,
                                  "--top-level", "nonexistent", "--dry-run"])
            self.assertEqual(2, raised.exception.code)


if __name__ == "__main__":
    unittest.main()
