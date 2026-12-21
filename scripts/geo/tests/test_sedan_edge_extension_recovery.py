import ast
import contextlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

GEO_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
if GEO_DIR not in sys.path:
    sys.path.insert(0, GEO_DIR)

import sedan_edge_extension_inputs as ext  # noqa: E402
import sedan_edge_extension_recovery as rec  # noqa: E402
import sedan_prepare_inputs as prep  # noqa: E402

IMPORT_UTM = ext.Rect(640000.0, 5507000.0, 641100.0, 5508100.0)
BUFFER_M = 600.0
TREE_BYTES = b"<kml>trees</kml>\n"

MANIFEST_PATHS = {
    "sedan-extent": "prepared/sedan-extent.kml",
    "sedan-dem-32631": "prepared/sedan-dem-32631.tif",
    "sedan-ortho-32631": "prepared/sedan-ortho-32631.tif",
    "sedan-proof-buildings": "prepared/sedan-proof-buildings.kml",
    "sedan-proof-roads": "prepared/sedan-native-roads-widths.kml",
    "sedan-proof-water": "prepared/sedan-proof-water.kml",
    "sedan-proof-bridges": "prepared/sedan-proof-bridges.kml",
    "sedan-proof-trees": ext.TREE_KML_REL,
    "sedan-proof-parking": "prepared/sedan-proof-parking.kml",
    "sedan-proof-pedestrian": "prepared/sedan-proof-pedestrian.kml",
    "sedan-proof-sidewalks": "prepared/sedan-native-sidewalks-widths.kml",
}


def pinned_manifest_bytes():
    sources = [{"id": source_id, "path": path, "label": f"label of {source_id}"}
               for source_id, path in MANIFEST_PATHS.items()]
    return json.dumps({"sources": sources, "controlPoints": []}).encode("utf-8")


def read(path, mode="rb"):
    with open(path, mode, encoding="utf-8" if "b" not in mode else None) as handle:
        return handle.read()


def load_json(path):
    return json.loads(read(path, "r"))


def write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as handle:
        handle.write(data)


def make_partial(root):
    """A synthetic partial holding every pre-tree file, and no tree or final artifacts."""
    relatives = set(ext.TREE_INPUT_PATHS)
    relatives |= {path for path in MANIFEST_PATHS.values() if path != ext.TREE_KML_REL}
    for rel in sorted(relatives):
        write(os.path.join(root, rel), f"content of {rel}\n".encode("utf-8"))
    write(os.path.join(root, "raw", "wfs", "buildings", "page-0000.json"), b"{}")
    return root


def fake_tree_run(record_calls=None):
    """Stands in for the tree process: writes the tree KML under --root, returns success."""
    def run(argv, cwd=None, timeout_seconds=None, **_kw):
        if record_calls is not None:
            record_calls.append(list(argv))
        root = argv[argv.index("--root") + 1]
        write(os.path.join(root, ext.TREE_KML_REL), TREE_BYTES)
        return ext.ToolRun(0, b"", b"", False)
    return run


class RecoveryTestCase(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="sedan-recovery-test-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.source = make_partial(os.path.join(self.tmp, "inputs-v4"))
        self.out = os.path.join(self.tmp, "fresh")

    def recover(self, run=None, **kwargs):
        return rec.recover(self.source, self.out, import_utm=IMPORT_UTM, buffer_m=BUFFER_M,
                           run=run, pinned_widths_bytes=pinned_manifest_bytes(), **kwargs)

    def snapshot(self, root):
        found = {}
        for dirpath, _dirs, names in os.walk(root):
            for name in names:
                full = os.path.join(dirpath, name)
                with open(full, "rb") as handle:
                    found[os.path.relpath(full, root)] = handle.read()
        return found


# (1) Valid synthetic partial: hard-linked, tree mocked, manifest, label, receipt, hashes.
class ValidRecoveryTests(RecoveryTestCase):
    def test_hardlinks_sources_and_finalizes_with_mocked_tree(self):
        calls = []
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run(calls)):
            result = self.recover()
        self.assertEqual(result["tree"], ext.TREE_KML_REL)
        self.assertEqual(calls, [ext.tree_argv(os.path.abspath(self.out))])

        source_file = os.path.join(self.source, "prepared", "sedan-dem-32631.tif")
        linked = os.path.join(self.out, "prepared", "sedan-dem-32631.tif")
        self.assertEqual(os.stat(source_file).st_ino, os.stat(linked).st_ino)
        self.assertEqual(read(linked), f"content of prepared/sedan-dem-32631.tif\n".encode())

    def test_manifest_carries_recovery_label_and_verified_sources(self):
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run()):
            self.recover()
        manifest = load_json(os.path.join(self.out, ext.WIDTHS_ON_NAME))
        labels = {s["id"]: s["label"] for s in manifest["sources"]}
        suffix = ext.label_suffix(BUFFER_M, IMPORT_UTM)
        self.assertEqual(labels["sedan-extent"], "label of sedan-extent")
        self.assertEqual(labels["sedan-dem-32631"], f"label of sedan-dem-32631{suffix}")
        self.assertIn("W=640000.000", suffix)
        self.assertEqual(read(os.path.join(self.out, ext.TREE_KML_REL)), TREE_BYTES)

    def test_receipt_schema_provenance_and_copy_hashes(self):
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run()):
            self.recover()
        receipt = load_json(os.path.join(self.out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(receipt["schema"], "sedan-edge-extension-pre-tree-recovery/1")
        self.assertNotEqual(receipt["schema"], "sedan-edge-extension-derivation/1")
        self.assertEqual(receipt["sourcePartial"], os.path.abspath(self.source))
        self.assertEqual(receipt["derivedBufferMeters"], BUFFER_M)
        self.assertFalse(receipt["recovery"]["normalDerivation"])
        self.assertIn("not a normal uninterrupted derivation", receipt["recovery"]["statement"])
        self.assertIn("recoveredAt", receipt)
        self.assertEqual(receipt["tree"]["argv"], ext.tree_argv(os.path.abspath(self.out)))
        self.assertEqual(receipt["tree"]["sha256"], rec.prep.sha256_file(
            os.path.join(self.out, ext.TREE_KML_REL)))
        copied = receipt["copiedFiles"]
        expected_bytes = sum(e["bytes"] for e in copied["files"])
        self.assertEqual(copied["count"], len(copied["files"]))
        self.assertEqual(copied["bytes"], expected_bytes)
        self.assertEqual(copied["linkMethods"], {"hardlink": copied["count"]})
        for entry in copied["files"]:
            self.assertEqual(entry["sha256"], rec.prep.sha256_file(os.path.join(self.out, entry["path"])))

    def test_output_manifest_lists_every_file_and_verifies(self):
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run()):
            self.recover()
        listed = load_json(os.path.join(self.out, ext.OUTPUT_MANIFEST_NAME))["files"]
        self.assertIn(ext.WIDTHS_ON_NAME, listed)
        self.assertIn(ext.DERIVATION_RECEIPT_REL, listed)
        self.assertIn(ext.TREE_KML_REL, listed)
        self.assertIn("raw/wfs/buildings/page-0000.json", listed)
        ext.verify_output_manifest(self.out)

    def test_source_partial_is_unchanged(self):
        before = self.snapshot(self.source)
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run()):
            self.recover()
        self.assertEqual(self.snapshot(self.source), before)

    def test_copy_fallback_when_linking_is_not_possible(self):
        def no_link(src, dst):
            raise OSError(18, "Invalid cross-device link")
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run()), \
                mock.patch.object(rec.os, "link", side_effect=no_link):
            self.recover()
        receipt = load_json(os.path.join(self.out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(receipt["copiedFiles"]["linkMethods"], {"copy": receipt["copiedFiles"]["count"]})
        self.assertEqual(read(os.path.join(self.out, "raw", "wfs", "buildings", "page-0000.json")), b"{}")


# (2) Refusals before any write.
class PreflightRefusalTests(RecoveryTestCase):
    def assert_refused_before_writes(self, **kwargs):
        with mock.patch.object(ext, "run_external", side_effect=AssertionError("no tree run")):
            with self.assertRaises(prep.Failure) as caught:
                self.recover()
        self.assertEqual(caught.exception.code, prep.EXIT_GUARD)
        self.assertFalse(os.path.lexists(self.out))

    def test_non_empty_destination_is_refused_and_untouched(self):
        os.makedirs(self.out)
        write(os.path.join(self.out, "keep.txt"), b"prior attempt")
        with mock.patch.object(ext, "run_external", side_effect=AssertionError("no tree run")):
            with self.assertRaises(prep.Failure):
                self.recover()
        self.assertEqual(read(os.path.join(self.out, "keep.txt")), b"prior attempt")
        self.assertEqual(os.listdir(self.out), ["keep.txt"])

    def test_missing_required_input_is_refused(self):
        os.remove(os.path.join(self.source, "prepared", "sedan-proof-water.kml"))
        self.assert_refused_before_writes()

    def test_missing_manifest_source_is_refused(self):
        os.remove(os.path.join(self.source, "prepared", "sedan-proof-parking.kml"))
        self.assert_refused_before_writes()

    def test_symlink_in_source_is_refused(self):
        os.symlink(os.path.join(self.source, "raw", "wfs", "buildings", "page-0000.json"),
                   os.path.join(self.source, "raw", "wfs", "link.json"))
        self.assert_refused_before_writes()

    def test_symlinked_directory_in_source_is_refused(self):
        os.symlink(os.path.join(self.source, "raw"), os.path.join(self.source, "rawlink"))
        self.assert_refused_before_writes()

    def test_special_file_in_source_is_refused(self):
        os.mkfifo(os.path.join(self.source, "prepared", "pipe.kml"))
        self.assert_refused_before_writes()

    def test_existing_source_success_artifacts_are_refused(self):
        for rel in (ext.OUTPUT_MANIFEST_NAME, ext.WIDTHS_ON_NAME, ext.DERIVATION_RECEIPT_REL,
                    ext.TREE_KML_REL):
            with self.subTest(artifact=rel):
                path = os.path.join(self.source, rel)
                write(path, b"final")
                try:
                    self.assert_refused_before_writes()
                finally:
                    os.remove(path)

    def test_non_empty_source_tree_work_is_refused(self):
        write(os.path.join(self.source, "tree-detection", "x.csv"), b"a")
        self.assert_refused_before_writes()

    def test_empty_source_tree_work_directory_is_allowed(self):
        os.makedirs(os.path.join(self.source, "tree-detection"))
        with mock.patch.object(ext, "run_external", side_effect=fake_tree_run()):
            self.recover()
        self.assertTrue(os.path.isfile(os.path.join(self.out, ext.WIDTHS_ON_NAME)))

    def test_refusal_does_not_leave_a_partial_output(self):
        os.remove(os.path.join(self.source, "prepared", "sedan-proof-water.kml"))
        with self.assertRaises(prep.Failure):
            self.recover(run=fake_tree_run())
        self.assertFalse(os.path.lexists(self.out))


# (3) Source and destination identity and nesting.
class DirectoryIdentityTests(RecoveryTestCase):
    def test_same_directory_is_refused(self):
        with self.assertRaises(prep.Failure):
            rec.recover(self.source, self.source, import_utm=IMPORT_UTM, buffer_m=BUFFER_M,
                        run=fake_tree_run(), pinned_widths_bytes=pinned_manifest_bytes())

    def test_output_nested_inside_source_is_refused(self):
        with self.assertRaises(prep.Failure):
            rec.recover(self.source, os.path.join(self.source, "sub"), import_utm=IMPORT_UTM,
                        buffer_m=BUFFER_M, run=fake_tree_run(),
                        pinned_widths_bytes=pinned_manifest_bytes())
        self.assertFalse(os.path.lexists(os.path.join(self.source, "sub")))

    def test_source_nested_inside_output_is_refused(self):
        outer = os.path.join(self.tmp, "outer")
        self.source = make_partial(os.path.join(outer, "partial"))
        with self.assertRaises(prep.Failure):
            rec.recover(self.source, outer, import_utm=IMPORT_UTM, buffer_m=BUFFER_M,
                        run=fake_tree_run(), pinned_widths_bytes=pinned_manifest_bytes())

    def test_source_inside_empty_output_ancestor_is_refused_by_guard(self):
        outer = os.path.join(self.tmp, "outer")
        os.makedirs(outer)
        partial = os.path.join(outer, "partial")
        with self.assertRaises(prep.Failure):
            rec.check_distinct_dirs(partial, outer)

    def test_symlinked_output_path_is_refused(self):
        target = os.path.join(self.tmp, "elsewhere")
        os.makedirs(target)
        os.symlink(target, self.out)
        with self.assertRaises(prep.Failure):
            self.recover(run=fake_tree_run())
        self.assertEqual(os.listdir(target), [])


# (4) Tree failure leaves recovery partial.
class TreeFailureTests(RecoveryTestCase):
    def test_tree_failure_leaves_partial_without_receipt_or_manifest(self):
        failing = lambda argv, **kw: ext.ToolRun(1, b"", b"tree boom", False)
        with self.assertRaises(prep.Failure) as caught:
            self.recover(run=failing)
        self.assertEqual(caught.exception.code, prep.EXIT_WORKER)
        self.assertTrue(os.path.isfile(os.path.join(self.out, "prepared", "sedan-dem-32631.tif")))
        self.assertFalse(os.path.lexists(os.path.join(self.out, ext.DERIVATION_RECEIPT_REL)))
        self.assertFalse(os.path.lexists(os.path.join(self.out, ext.OUTPUT_MANIFEST_NAME)))
        self.assertFalse(os.path.lexists(os.path.join(self.out, ext.WIDTHS_ON_NAME)))
        self.assertFalse(os.path.lexists(os.path.join(self.out, ext.TREE_KML_REL)))

    def test_tree_timeout_is_a_failure(self):
        timed_out = lambda argv, **kw: ext.ToolRun(None, b"", b"", True)
        with self.assertRaises(prep.Failure):
            self.recover(run=timed_out)
        self.assertFalse(os.path.lexists(os.path.join(self.out, ext.OUTPUT_MANIFEST_NAME)))

    def test_tree_runner_refuses_any_argv_other_than_the_tree_stage(self):
        runner = rec.tree_only_runner(os.path.abspath(self.out))
        with mock.patch.object(ext, "run_external", side_effect=AssertionError("must not run")):
            with self.assertRaises(prep.Failure):
                runner(["gdalwarp", "-of", "GTiff"], cwd=None, timeout_seconds=1)


# (5) No network, GDAL or 7z calls can happen on the recovery path.
class NoExternalCallTests(RecoveryTestCase):
    def test_only_the_tree_process_runs_and_nothing_touches_the_network(self):
        spawned = []

        def fake_popen_run(argv, **kwargs):
            spawned.append(list(argv))
            if argv[0] != ext.TREE_PYTHON:
                raise AssertionError(f"unexpected process: {argv[:1]}")
            root = argv[argv.index("--root") + 1]
            write(os.path.join(root, ext.TREE_KML_REL), TREE_BYTES)
            return subprocess.CompletedProcess(argv, 0, b"", b"")

        with contextlib.ExitStack() as stack:
            for name in ("fetch_paged", "make_curl_fetch", "extract_south_mnt_members",
                         "stage_rasters", "stage_vectors", "stage_buildings", "stage_roads",
                         "superset_lonlat_bbox", "convert_utm_to_lonlat", "check_archive"):
                stack.enter_context(mock.patch.object(
                    ext, name, side_effect=AssertionError(f"{name} called")))
            stack.enter_context(mock.patch.object(ext.subprocess, "run", side_effect=fake_popen_run))
            stack.enter_context(mock.patch("socket.socket", side_effect=AssertionError("network")))
            self.recover()
        self.assertEqual(spawned, [ext.tree_argv(os.path.abspath(self.out))])

    def test_recovery_module_references_no_fetch_extract_or_gdal_names(self):
        path = os.path.join(GEO_DIR, "sedan_edge_extension_recovery.py")
        tree = ast.parse(read(path, "r"))
        imported = set()
        referenced = set()
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                imported |= {alias.name for alias in node.names}
            elif isinstance(node, ast.ImportFrom):
                imported.add(node.module or "")
            elif isinstance(node, ast.Attribute) and isinstance(node.value, ast.Name) \
                    and node.value.id in ("ext", "prep"):
                referenced.add(node.attr)
        self.assertEqual(imported - {"__future__", "argparse", "json", "os", "shutil", "sys",
                                     "sedan_edge_extension_inputs", "sedan_prepare_inputs"}, set())
        allowed = {"validate_options", "coverage_math", "label_suffix", "selected_import_rect",
                   "original_grid", "build_widths_on_manifest", "tree_argv", "run_external",
                   "stage_trees", "verify_manifest_sources_present", "write_new", "now_iso",
                   "write_output_manifest", "verify_output_manifest", "parse_import_extent",
                   "TREE_INPUT_PATHS", "TREE_KML_REL", "TREE_TIMEOUT_SECONDS", "PINNED_WIDTHS_ON",
                   "OUTPUT_MANIFEST_NAME", "WIDTHS_ON_NAME", "DERIVATION_RECEIPT_REL",
                   "WFS_PAGE_CAP", "WFS_FEATURE_CAP", "_rect_dict", "_read_bytes",
                   "EXIT_OK", "EXIT_GUARD", "EXIT_WORKER", "EXIT_STATE", "Failure",
                   "fail_guard", "sha256_file"}
        self.assertLessEqual(referenced, allowed, f"unexpected references: {referenced - allowed}")


if __name__ == "__main__":
    unittest.main()
