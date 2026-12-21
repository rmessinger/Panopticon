import contextlib
import csv
import hashlib
import json
import os
import re
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import scripts.geo.sedan_edge_extension_trees as tool
from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_trees_inputs import to_wgs84

detection = tool.detection

ORTHO_TRANSFORM = [0.2, 0.0, 640000.0, 0.0, -0.2, 5507000.0]
CANDIDATE_FIELDS = ["scale", "xmin", "ymin", "xmax", "ymax", "score", "core_r", "core_g", "core_b"]
GREEN = {"core_r": 50, "core_g": 120, "core_b": 50}

# Pixel boxes on the 0.2 m synthetic grid; centres map to the UTM points in the comments.
CANDIDATES = [
    # tree A: placed, 4 m crown -> TreeMaple1, centre E640020 N5506980
    {"scale": 1, "xmin": 90, "ymin": 90, "xmax": 110, "ymax": 110, "score": 0.9, **GREEN},
    # tree B: centre inside the building footprint -> excluded over-building
    {"scale": 1, "xmin": 290, "ymin": 90, "xmax": 310, "ymax": 110, "score": 0.7, **GREEN},
    # tree C: centre inside the water polygon -> excluded in-water
    {"scale": 1, "xmin": 90, "ymin": 290, "xmax": 110, "ymax": 310, "score": 0.6, **GREEN},
    # tree D: centre on the road axis -> excluded roadside-ambiguous
    {"scale": 1, "xmin": 390, "ymin": 90, "xmax": 410, "ymax": 110, "score": 0.8, **GREEN},
    # below the 1x threshold 0.25
    {"scale": 1, "xmin": 190, "ymin": 290, "xmax": 210, "ymax": 310, "score": 0.1, **GREEN},
    # 0.4 m from tree A, lower score -> duplicate
    {"scale": 1, "xmin": 92, "ymin": 90, "xmax": 112, "ymax": 110, "score": 0.5, **GREEN},
    # 2x crown whose centre lies inside native crown A -> inside-native-crown
    {"scale": 2, "xmin": 95, "ymin": 95, "xmax": 105, "ymax": 105, "score": 0.9, **GREEN},
]
PLACED_ID = "sedan-tree-E03200100-N27534900"
PLACED_HEADING = 90
ROOT_FILES = {
    "ortho": "prepared/sedan-ortho-32631.tif",
    "extent": "derivation/sedan-search-extent.kml",
    "buildings": "prepared/sedan-proof-buildings.kml",
    "roads": "prepared/sedan-proof-roads.kml",
    "water": "prepared/sedan-proof-water.kml",
    "vegetation": "derivation/zone_de_vegetation-expanded.json",
}


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_path(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def coords_text(ring_utm):
    closed = list(ring_utm) + [ring_utm[0]]
    return " ".join("{!r},{!r},0".format(*to_wgs84(e, n)) for e, n in closed)


def polygon_kml(ring_utm, attributes=None):
    data = "".join(
        f'<SimpleData name="{k}">{v}</SimpleData>' for k, v in (attributes or {}).items()
    )
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n<kml><Document><Placemark>'
        f"<ExtendedData><SchemaData>{data}</SchemaData></ExtendedData>"
        "<Polygon><outerBoundaryIs><LinearRing><coordinates>"
        f"{coords_text(ring_utm)}"
        "</coordinates></LinearRing></outerBoundaryIs></Polygon>"
        "</Placemark></Document></kml>\n"
    )


def road_kml(line_utm, cleabs):
    coords = " ".join("{!r},{!r},0".format(*to_wgs84(e, n)) for e, n in line_utm)
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n<kml><Document><Placemark>'
        f'<ExtendedData><SchemaData><SimpleData name="cleabs">{cleabs}</SimpleData></SchemaData></ExtendedData>'
        f"<LineString><coordinates>{coords}</coordinates></LineString>"
        "</Placemark></Document></kml>\n"
    )


def build_root(root: Path) -> None:
    contents = {
        ROOT_FILES["ortho"]: b"synthetic ortho bytes",
        ROOT_FILES["extent"]: polygon_kml([(640000, 5506900), (640100, 5506900), (640100, 5507000), (640000, 5507000)]),
        # tree B centre E640060 N5506980 lies inside this footprint
        ROOT_FILES["buildings"]: polygon_kml([(640050, 5506970), (640070, 5506970), (640070, 5506990), (640050, 5506990)]),
        # tree D centre E640080 lies on this road axis; default width 4 m
        ROOT_FILES["roads"]: road_kml([(640080, 5506900), (640080, 5507000)], "TRONCON1"),
        # tree C centre E640020 N5506940 lies inside this water polygon
        ROOT_FILES["water"]: polygon_kml([(640010, 5506930), (640030, 5506930), (640030, 5506950), (640010, 5506950)]),
        ROOT_FILES["vegetation"]: b'{"features": []}',
    }
    for relative, data in contents.items():
        path = root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data.encode("utf-8") if isinstance(data, str) else data)


def fake_run_detect_factory(calls):
    """Stands in for DeepForest inference: writes candidates.csv and a detect receipt in the same shape."""

    def fake_run_detect(out: Path) -> None:
        calls.append(("detect", Path(out)))
        out = Path(out)
        with open(out / "candidates.csv", "w", newline="", encoding="utf-8") as handle:
            writer = csv.DictWriter(handle, fieldnames=CANDIDATE_FIELDS)
            writer.writeheader()
            writer.writerows(CANDIDATES)
        receipt = {
            "ortho": {"path": str(detection.ORTHO[0]), "sha256": detection.ORTHO[1],
                      "crs": "EPSG:32631", "transform": ORTHO_TRANSFORM, "size": [500, 500]},
            "candidates": len(CANDIDATES),
            "candidatesSha256": sha256_path(out / "candidates.csv"),
        }
        (out / "detect-receipt.json").write_text(json.dumps(receipt), encoding="utf-8")

    return fake_run_detect


class TempRootTestCase(unittest.TestCase):
    def setUp(self):
        base = "/tmp/opencode" if os.path.isdir("/tmp/opencode") else None
        self.tmp = Path(tempfile.mkdtemp(prefix="r6-g7-tree-", dir=base))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.root = self.tmp / "derived"
        self.root.mkdir()
        build_root(self.root)
        self.work = self.root / "tree-detection"
        self.calls: list = []

    def run_tool(self, run_points_spy=None):
        patches = [mock.patch.object(detection, "run_detect", side_effect=fake_run_detect_factory(self.calls))]
        if run_points_spy is not None:
            patches.append(mock.patch.object(detection, "run_points", side_effect=run_points_spy))
        with contextlib.ExitStack() as stack:
            for patch in patches:
                stack.enter_context(patch)
            return tool.run(self.root, self.work)


class PathValidationTests(TempRootTestCase):
    def test_accepts_work_named_tree_detection_under_root(self):
        root, work = tool.validate_paths(self.root, self.work)
        self.assertEqual(root, self.root.resolve())
        self.assertEqual(work, (self.root / "tree-detection").resolve())

    def test_rejects_other_work_directory(self):
        with self.assertRaises(SystemExit):
            tool.validate_paths(self.root, self.root / "elsewhere")

    def test_rejects_nested_work_directory(self):
        with self.assertRaises(SystemExit):
            tool.validate_paths(self.root, self.work / "nested")

    def test_rejects_missing_root(self):
        with self.assertRaises(SystemExit):
            tool.validate_paths(self.tmp / "missing", self.tmp / "missing" / "tree-detection")

    def test_rejects_work_equal_to_root(self):
        with self.assertRaises(SystemExit):
            tool.validate_paths(self.root, self.root)


class InputTests(TempRootTestCase):
    def test_hashes_are_actual_file_digests(self):
        inputs = tool.verify_inputs(self.root)
        self.assertEqual(set(inputs), set(ROOT_FILES))
        for name, relative in ROOT_FILES.items():
            self.assertEqual(inputs[name]["sha256"], sha256_path(self.root / relative))
            self.assertEqual(inputs[name]["relative"], relative)

    def test_missing_input_refused(self):
        (self.root / ROOT_FILES["water"]).unlink()
        with self.assertRaises(SystemExit):
            tool.verify_inputs(self.root)

    def test_symlink_input_refused(self):
        target = self.tmp / "elsewhere.kml"
        target.write_bytes((self.root / ROOT_FILES["buildings"]).read_bytes())
        link = self.root / ROOT_FILES["buildings"]
        link.unlink()
        os.symlink(target, link)
        with self.assertRaises(SystemExit):
            tool.verify_inputs(self.root)

    def test_directory_in_place_of_input_refused(self):
        path = self.root / ROOT_FILES["roads"]
        path.unlink()
        path.mkdir()
        with self.assertRaises(SystemExit):
            tool.verify_inputs(self.root)


class RefusalTests(TempRootTestCase):
    def test_non_empty_work_refused_before_detection(self):
        self.work.mkdir()
        (self.work / "candidates.csv").write_text("stale", encoding="utf-8")
        with mock.patch.object(detection, "run_detect") as run_detect:
            with self.assertRaises(SystemExit):
                tool.run(self.root, self.work)
        run_detect.assert_not_called()

    def test_existing_tree_kml_refused_before_detection(self):
        kml = self.root / tool.TREES_KML_RELATIVE
        kml.parent.mkdir(parents=True, exist_ok=True)
        kml.write_text("existing", encoding="utf-8")
        with mock.patch.object(detection, "run_detect") as run_detect:
            with self.assertRaises(SystemExit):
                tool.run(self.root, self.work)
        run_detect.assert_not_called()
        self.assertEqual(kml.read_text(encoding="utf-8"), "existing")

    def test_empty_existing_work_accepted(self):
        self.work.mkdir()
        receipt = self.run_tool()
        self.assertEqual(receipt["placement"]["placed"], 1)


class BindingTests(TempRootTestCase):
    def test_detect_sees_actual_ortho_hash_and_path(self):
        seen = {}

        def capture(out):
            seen["ortho"] = tuple(detection.ORTHO)
            seen["vegetation_sha"] = detection.VEGETATION_SHA256
            fake_run_detect_factory(self.calls)(out)

        with mock.patch.object(detection, "run_detect", side_effect=capture):
            tool.run(self.root, self.work)
        self.assertEqual(seen["ortho"], (self.root / ROOT_FILES["ortho"], sha256_path(self.root / ROOT_FILES["ortho"])))
        self.assertEqual(seen["vegetation_sha"], sha256_path(self.root / ROOT_FILES["vegetation"]))

    def test_points_receipt_records_actual_extent_buildings_roads_vegetation_hashes(self):
        self.run_tool()
        receipt = json.loads((self.work / "points" / "points-receipt.json").read_text(encoding="utf-8"))
        inputs = receipt["inputs"]
        self.assertEqual(inputs["extent"]["sha256"], sha256_path(self.root / ROOT_FILES["extent"]))
        self.assertEqual(inputs["buildings"]["sha256"], sha256_path(self.root / ROOT_FILES["buildings"]))
        self.assertEqual(inputs["roads"]["sha256"], sha256_path(self.root / ROOT_FILES["roads"]))
        self.assertEqual(inputs["vegetation"]["sha256"], sha256_path(self.root / ROOT_FILES["vegetation"]))
        self.assertEqual(inputs["extent"]["path"], str(self.root / ROOT_FILES["extent"]))

    def test_module_globals_restored_after_run(self):
        originals = {name: getattr(detection, name) for name in ("ORTHO", "EXTENT", "BUILDINGS", "ROADS",
                                                                  "VEGETATION_SHA256", "VEGETATION_URL")}
        self.run_tool()
        for name, value in originals.items():
            self.assertEqual(getattr(detection, name), value, name)

    def test_reviewed_model_constants_unchanged(self):
        self.assertEqual(detection.MODEL_REVISION, "cc21436bc5d572dde8ff5f93c1e71a32f563cace")
        self.assertEqual(detection.SCALES, (1, 2))
        self.assertEqual(detection.IOU_THRESHOLD, 0.15)
        self.assertEqual(detection.SCORE_FLOOR, 0.10)


class OrderTests(TempRootTestCase):
    def test_detect_then_points_with_reviewed_thresholds_and_paths(self):
        original_points = detection.run_points
        spy_calls = []

        def spy(out, candidates, detect_receipt, vegetation, thresholds):
            spy_calls.append({"out": out, "candidates": candidates, "detect_receipt": detect_receipt,
                              "vegetation": vegetation, "thresholds": dict(thresholds)})
            return original_points(out, candidates, detect_receipt, vegetation, thresholds)

        self.run_tool(run_points_spy=spy)
        self.assertEqual([name for name, _ in self.calls], ["detect"])
        self.assertEqual(len(spy_calls), 1)
        call = spy_calls[0]
        self.assertEqual(call["thresholds"], {1: 0.25, 2: 0.25})
        self.assertEqual(call["candidates"], self.work / "candidates.csv")
        self.assertEqual(call["detect_receipt"], self.work / "detect-receipt.json")
        self.assertEqual(call["out"], self.work / "points")

    def test_points_not_called_when_detect_fails(self):
        with mock.patch.object(detection, "run_detect", side_effect=RuntimeError("no gpu")), \
                mock.patch.object(detection, "run_points") as run_points:
            with self.assertRaises(RuntimeError):
                tool.run(self.root, self.work)
        run_points.assert_not_called()


class PlacementTests(TempRootTestCase):
    def setUp(self):
        super().setUp()
        self.receipt = self.run_tool()
        self.kml = (self.root / tool.TREES_KML_RELATIVE).read_text(encoding="utf-8")

    def test_only_unexcluded_tree_is_placed(self):
        self.assertEqual(self.receipt["placement"]["placed"], 1)
        self.assertEqual(self.receipt["placement"]["placedIds"], [PLACED_ID])
        self.assertEqual(self.kml.count("<Placemark "), 1)
        self.assertIn(f'<Placemark id="{PLACED_ID}">', self.kml)

    def test_placement_value_and_stable_id(self):
        self.assertIn(f"<value>TreeMaple1@{PLACED_HEADING}</value>", self.kml)
        self.assertIn(f"<name>{PLACED_ID}</name>", self.kml)

    def test_placed_coordinates_round_trip_to_utm(self):
        coordinates = re.search(r"<coordinates>(.*?)</coordinates>", self.kml).group(1)
        longitude, latitude = (float(v) for v in coordinates.split(","))
        easting, northing = to_utm(longitude, latitude)
        self.assertAlmostEqual(easting, 640020.0, delta=0.01)
        self.assertAlmostEqual(northing, 5506980.0, delta=0.01)

    def test_excluded_counts_by_reason(self):
        self.assertEqual(self.receipt["placement"]["excludedCounts"],
                         {"over-building": 1, "in-water": 1, "roadside-ambiguous": 1})

    def test_placed_plus_excluded_equals_points_features(self):
        placement = self.receipt["placement"]
        self.assertEqual(placement["placed"] + sum(placement["excludedCounts"].values()), placement["features"])
        self.assertEqual(placement["features"], self.receipt["points"]["counts"]["accepted"])


class PointsReceiptTests(TempRootTestCase):
    def test_decision_counts_match_hand_derivation(self):
        self.run_tool()
        receipt = json.loads((self.work / "points" / "points-receipt.json").read_text(encoding="utf-8"))
        counts = receipt["counts"]
        self.assertEqual(counts["candidates"], 7)
        self.assertEqual(counts["accepted"], 4)
        self.assertEqual(counts["below-threshold"], 1)
        self.assertEqual(counts["duplicate"], 1)
        self.assertEqual(counts["inside-native-crown"], 1)


class ReceiptTests(TempRootTestCase):
    def setUp(self):
        super().setUp()
        self.receipt = self.run_tool()
        self.path = self.work / tool.RECEIPT_NAME
        self.saved = json.loads(self.path.read_text(encoding="utf-8"))

    def test_receipt_written_under_work(self):
        self.assertTrue(self.path.is_file())
        self.assertEqual(self.saved, self.receipt)

    def test_input_hashes_are_actual(self):
        for name, relative in ROOT_FILES.items():
            entry = self.saved["inputs"][name]
            self.assertEqual(entry["path"], relative)
            self.assertEqual(entry["sha256"], sha256_path(self.root / relative), name)

    def test_output_and_stage_hashes_are_actual(self):
        self.assertEqual(self.saved["output"]["path"], tool.TREES_KML_RELATIVE)
        self.assertEqual(self.saved["output"]["sha256"], sha256_path(self.root / tool.TREES_KML_RELATIVE))
        self.assertEqual(self.saved["trees"]["sha256"], sha256_path(self.work / "points" / "trees.geojson"))
        self.assertEqual(self.saved["points"]["sha256"],
                         sha256_path(self.work / "points" / "points-receipt.json"))
        self.assertEqual(self.saved["detect"]["sha256"], sha256_path(self.work / "detect-receipt.json"))
        self.assertEqual(self.saved["detect"]["candidatesSha256"],
                         sha256_path(self.work / "candidates.csv"))

    def test_output_placed_count_matches_kml(self):
        kml = (self.root / tool.TREES_KML_RELATIVE).read_text(encoding="utf-8")
        self.assertEqual(kml.count("<Placemark "), self.saved["placement"]["placed"])
        self.assertEqual(self.saved["output"]["placed"], self.saved["placement"]["placed"])

    def test_receipt_records_tool_and_limitations(self):
        self.assertEqual(self.saved["tool"]["sha256"], sha256_path(Path(tool.__file__)))
        limits = " ".join(self.saved["limitations"])
        self.assertIn("estimated crown centres", limits)
        self.assertIn("not re-labelled", limits)
        self.assertIn("not surveyed trunks", limits)

    def test_thresholds_recorded_as_reviewed(self):
        self.assertEqual(self.saved["model"]["scoreThresholds"], {"1": 0.25, "2": 0.25})


class FailureTests(TempRootTestCase):
    def test_detect_failure_leaves_no_receipt_or_kml(self):
        with mock.patch.object(detection, "run_detect", side_effect=RuntimeError("cuda out of memory")):
            with self.assertRaises(RuntimeError):
                tool.run(self.root, self.work)
        self.assertFalse((self.work / tool.RECEIPT_NAME).exists())
        self.assertFalse((self.root / tool.TREES_KML_RELATIVE).exists())

    def test_points_failure_leaves_no_receipt_or_kml(self):
        with mock.patch.object(detection, "run_points", side_effect=SystemExit("candidates.csv does not match")):
            with self.assertRaises(SystemExit):
                self.run_tool()
        self.assertFalse((self.work / tool.RECEIPT_NAME).exists())
        self.assertFalse((self.root / tool.TREES_KML_RELATIVE).exists())


class CliTests(TempRootTestCase):
    def test_main_runs_with_contract_arguments(self):
        with mock.patch.object(detection, "run_detect", side_effect=fake_run_detect_factory(self.calls)):
            status = tool.main(["--root", str(self.root), "--work", str(self.work)])
        self.assertEqual(status, 0)
        self.assertTrue((self.work / tool.RECEIPT_NAME).is_file())

    def test_main_rejects_wrong_work_path(self):
        with mock.patch.object(detection, "run_detect") as run_detect:
            with self.assertRaises(SystemExit):
                tool.main(["--root", str(self.root), "--work", str(self.tmp / "other")])
        run_detect.assert_not_called()


if __name__ == "__main__":
    unittest.main()
