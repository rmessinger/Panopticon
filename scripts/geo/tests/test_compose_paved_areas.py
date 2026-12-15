"""Contracts for the v2 paved-areas compose script: piecewise warp, targets, triptychs, sheet, refusals.

Synthetic frames, a synthetic height-aware projection and a synthetic renders.json in a temporary
directory. No real ortho, no network.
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
TOPDOWN_A = "topdown-osm-way-560300500"
TOPDOWN_B = "topdown-osm-relation-6932649-1"
DEFAULT_SHOTS = ("aerial", "parking-closeup", "pedestrian-closeup", "lot-topdown", TOPDOWN_A, TOPDOWN_B)
TOP = ("aerial", "parking-closeup", "pedestrian-closeup", compose.ORTHO_COMPARE)
DATE = "20261210"

# Straight-down camera over a bumpy surface: each ground point projects at its own terrain height.
CAMERA_HEIGHT = 300.0
FOCAL = 300.0
CENTRE = 75.0
LATTICE_AXIS = (0.0, 50.0, 100.0, 150.0)
# A 12.5 unit lattice on a smooth bowl of terrain: a homography misses by more than 2 px, while the
# piecewise warp stays inside 0.5 px. At the proof's 50 unit spacing the two errors are not separable.
BOWL_STEP = 12.5
BOWL_AXIS = tuple(BOWL_STEP * k for k in range(13))


def bumpy_height(x, y):
    return 30.0 * ((x - CENTRE) / CENTRE) ** 2 - 15.0 * ((y - CENTRE) / CENTRE) ** 2


def projected(x, y):
    depth = CAMERA_HEIGHT - bumpy_height(x, y)
    return (FOCAL * (x - CENTRE) / depth + FRAME / 2, -FOCAL * (y - CENTRE) / depth + FRAME / 2)


def bumpy_points(axis=BOWL_AXIS):
    points = []
    for x in axis:
        for y in axis:
            u, v = projected(x, y)
            points.append({"x": x, "y": y, "u": u, "v": v})
    return points


def flat_points():
    """Affine stand-in for the synthetic fixture: u = 0.5 X + 10, v = 190 - 0.5 Y."""
    points = []
    for x in LATTICE_AXIS:
        for y in LATTICE_AXIS:
            points.append({"x": x, "y": y, "u": 0.5 * x + 10, "v": 190 - 0.5 * y})
    return points


def homography_rms(frame, world):
    """Test-only least-squares homography from world to frame, returning the RMS residual in frame pixels."""
    rows, rhs = [], []
    for (u, v), (x, y) in zip(frame, world):
        rows.append([x, y, 1, 0, 0, 0, -u * x, -u * y])
        rhs.append(u)
        rows.append([0, 0, 0, x, y, 1, -v * x, -v * y])
        rhs.append(v)
    solution = np.linalg.lstsq(np.asarray(rows, float), np.asarray(rhs, float), rcond=None)[0]
    a, b, c, d, e, f, g, h = solution
    errors = []
    for (u, v), (x, y) in zip(frame, world):
        w = g * x + h * y + 1
        errors.append(math.hypot((a * x + b * y + c) / w - u, (d * x + e * y + f) / w - v))
    return float(np.sqrt(np.mean(np.square(errors))))


def write_frame(path, rgb):
    path.parent.mkdir(parents=True, exist_ok=True)
    Image.new("RGB", (FRAME, FRAME), rgb).save(path)


def needs_control_points(name):
    return name == compose.LOT_TOP_SHOT or name.startswith(compose.TOPDOWN_PREFIX)


def synthetic_run(root, shots=DEFAULT_SHOTS, drop_points=None):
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
            record["groundControlPoints"] = flat_points()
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


def flat_frame(x, y):
    """Frame position of a world point on the affine stand-in fixture used with grid_points."""
    return 0.5 * x + 10, 190 - 0.5 * y


def grid_points(x_count=8, y_count=9, step=10.0, moved=None):
    """A 10 unit lattice of 8 by 9 points on the affine fixture; moved replaces (i, j) frame positions."""
    moved = moved or {}
    points = []
    for i in range(x_count):
        for j in range(y_count):
            x, y = step * i, step * j
            u, v = flat_frame(x, y)
            if (i, j) in moved:
                u, v = moved[(i, j)]
            points.append({"x": x, "y": y, "u": u, "v": v})
    return points


def triangles_for(points, name="synthetic", step=None):
    return compose.lattice_triangles({"shot": name, "groundControlPoints": points}, step)


class PiecewiseWarpTests(unittest.TestCase):
    def test_piecewise_warp_places_test_points_within_half_a_pixel_on_a_bumpy_surface(self):
        points = bumpy_points()
        frame = [(p["u"], p["v"]) for p in points]
        world = [(p["x"], p["y"]) for p in points]
        self.assertGreater(homography_rms(frame, world), 2.0)
        triangles, _ = triangles_for(points, step=BOWL_STEP)
        for x, y in ((30.0, 120.0), (77.3, 22.9), (141.0, 99.0), (12.5, 61.0)):
            true_frame = projected(x, y)
            located = compose.locate_world(triangles, *true_frame)
            self.assertIsNotNone(located)
            back = projected(*located)
            self.assertLess(math.hypot(back[0] - true_frame[0], back[1] - true_frame[1]), 0.5, (x, y))

    def test_cells_and_triangles_follow_the_lattice(self):
        triangles, cells = triangles_for(bumpy_points(), step=BOWL_STEP)
        self.assertEqual(144, cells)
        self.assertEqual(288, len(triangles))
        triangles, cells = triangles_for(flat_points())
        self.assertEqual(9, cells)
        self.assertEqual(18, len(triangles))

    def test_flipped_cell_is_refused(self):
        points = flat_points()
        points = [p for p in points if p["x"] in (0.0, 50.0) and p["y"] in (0.0, 50.0)]
        for p in points:
            if p["x"] == 50.0 and p["y"] == 0.0:
                p["u"] = -40.0
        with self.assertRaises(compose.ComposeError) as raised:
            triangles_for(points)
        self.assertIn("flipped", str(raised.exception))

    def test_incomplete_lattice_is_refused(self):
        points = [{"x": 0.0, "y": 0.0, "u": 10.0, "v": 190.0}, {"x": 50.0, "y": 0.0, "u": 60.0, "v": 190.0},
                  {"x": 0.0, "y": 50.0, "u": 10.0, "v": 140.0}, {"x": 100.0, "y": 100.0, "u": 110.0, "v": 90.0}]
        with self.assertRaises(compose.ComposeError) as raised:
            triangles_for(points)
        self.assertIn("no complete lattice cell", str(raised.exception))

    def test_off_lattice_point_is_refused(self):
        points = flat_points()
        points[0]["x"] = 12.0
        with self.assertRaises(compose.ComposeError) as raised:
            triangles_for(points, step=50.0)
        self.assertIn("off the 50 unit lattice", str(raised.exception))

    def test_lattice_with_step_ten_is_detected_and_warped(self):
        points = []
        for x in range(0, 60, 10):
            for y in range(0, 60, 10):
                points.append({"x": float(x), "y": float(y), "u": 0.5 * x + 10, "v": 190 - 0.5 * y})
        shot = {"shot": "ten", "groundControlPoints": points}
        self.assertEqual(10.0, compose.detect_lattice_step(shot))
        triangles, cells = compose.lattice_triangles(shot)
        self.assertEqual(25, cells)
        located = compose.locate_world(triangles, 0.5 * 23 + 10, 190 - 0.5 * 37)
        self.assertIsNotNone(located)
        self.assertLess(math.hypot(located[0] - 23.0, located[1] - 37.0), 1e-6)
        image, share = compose.warp_ortho(triangles, GEO, ortho_stub(), FRAME)
        self.assertGreater(share, 0.0)

    def test_twelve_thousand_point_lattice_warps_in_one_pass(self):
        points = []
        for i in range(110):
            for j in range(110):
                x, y = 10.0 * i, 10.0 * j
                points.append({"x": x, "y": y, "u": 1.4 * x + 50, "v": 1576 - 1.4 * y})
        shot = {"shot": "dense", "groundControlPoints": points}
        triangles, cells = compose.lattice_triangles(shot)
        self.assertEqual(11881, cells)
        image, share = compose.warp_ortho(triangles, GEO, ortho_stub(), 1600)
        self.assertEqual((1600, 1600), image.size)
        self.assertGreater(share, 0.8)

    def test_lattice_with_one_flipped_cell_is_warped_with_that_cell_skipped(self):
        plan = compose.lattice_plan({"shot": "flip", "groundControlPoints": grid_points(moved={(0, 0): (20.0, 190.0)})})
        self.assertEqual(56, plan["cells"])
        self.assertEqual(1, plan["skipped"])
        self.assertEqual(110, len(plan["triangles"]))
        self.assertIsNone(compose.locate_world(plan["triangles"], 11.0, 187.0))
        located = compose.locate_world(plan["triangles"], *flat_frame(35.0, 35.0))
        self.assertIsNotNone(located)
        self.assertLess(math.hypot(located[0] - 35.0, located[1] - 35.0), 1e-6)

    def test_shot_with_skipped_cells_above_two_percent_is_refused(self):
        points = grid_points(moved={(0, 0): (20.0, 190.0), (7, 8): (50.0, 160.0)})
        with self.assertRaises(compose.ComposeError) as raised:
            compose.lattice_plan({"shot": "flip2", "groundControlPoints": points})
        self.assertIn("2 of 56 complete cells", str(raised.exception))
        self.assertIn("2% limit", str(raised.exception))

    def test_mixed_steps_are_refused(self):
        points = [{"x": x, "y": y, "u": 0.0, "v": 0.0} for x in (0.0, 10.0, 20.0) for y in (0.0, 25.0, 50.0)]
        with self.assertRaises(compose.ComposeError) as raised:
            compose.detect_lattice_step({"shot": "mixed", "groundControlPoints": points})
        self.assertIn("lattice step differs between X (10) and Y (25)", str(raised.exception))

    def test_no_step_is_refused(self):
        points = [{"x": 5.0, "y": y, "u": 0.0, "v": 0.0} for y in (0.0, 10.0, 20.0, 30.0)]
        with self.assertRaises(compose.ComposeError) as raised:
            compose.detect_lattice_step({"shot": "line", "groundControlPoints": points})
        self.assertIn("no lattice step found", str(raised.exception))

    def test_explicit_step_overrides_detection(self):
        self.assertEqual(12.5, compose.detect_lattice_step({"shot": "x", "groundControlPoints": []}, 12.5))

    def test_warp_reports_cells_and_a_coverage_share(self):
        triangles, cells = triangles_for(flat_points())
        image, share = compose.warp_ortho(triangles, GEO, ortho_stub(), FRAME)
        self.assertEqual(9, cells)
        self.assertEqual((FRAME, FRAME), image.size)
        self.assertGreater(share, 0.0)
        self.assertLessEqual(share, 1.0)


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

    def test_flipped_topdown_cell_is_refused_before_any_write(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run, receipt = synthetic_run(root)
            for shot in receipt["shots"]:
                if shot["shot"] == TOPDOWN_A:
                    for point in shot["groundControlPoints"]:
                        if point["x"] == 50.0 and point["y"] == 50.0:
                            point["u"] = -40.0
            (run / "receipts" / "renders.json").write_text(json.dumps(receipt), encoding="utf-8")
            viewer = root / "viewer"
            code, _, err = run_main(["--run", str(run), "--viewer-dir", str(viewer), "--date", DATE])
            self.assertEqual(2, code)
            self.assertIn("flipped", err)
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
                    self.assertEqual(before["cells"], after["cells"])
                    for a, b in zip(before["triangles"], after["triangles"]):
                        self.assertTrue(np.allclose(a["affine"], b["affine"], atol=1e-9))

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


class TriptychAndSheetTests(unittest.TestCase):
    def entry_for(self, receipt, name):
        shot = next(s for s in receipt["shots"] if s["shot"] == name)
        return compose.ortho_plan(shot, GEO, "unused.png", DATE) | {
            "off": shot["frames"]["off"]["path"], "on": shot["frames"]["on"]["path"]}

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
