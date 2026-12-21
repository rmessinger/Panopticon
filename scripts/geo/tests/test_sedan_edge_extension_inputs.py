import contextlib
import hashlib
import io
import json
import os
import re
import shutil
import sys
import tempfile
import types
import unittest
import urllib.parse
from types import SimpleNamespace
from unittest import mock

GEO_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
if GEO_DIR not in sys.path:
    sys.path.insert(0, GEO_DIR)

import sedan_edge_extension_inputs as ext  # noqa: E402
import sedan_prepare_inputs as prep  # noqa: E402
import footprints  # noqa: E402
import roads  # noqa: E402


def load_json(path):
    with open(path, "rb") as handle:
        return json.loads(handle.read().decode("utf-8"))


def load_bytes(path):
    with open(path, "rb") as handle:
        return handle.read()


def sha(data):
    return hashlib.sha256(data).hexdigest()


def square_feature(cleabs, west, south, east, north):
    ring = [[west, south], [east, south], [east, north], [west, north], [west, south]]
    return {"type": "Feature",
            "properties": {"cleabs": cleabs, "nature": "Indifferenciee", "usage_1": "Indiffer",
                           "usage_2": "", "hauteur": "8.8"},
            "geometry": {"type": "MultiPolygon", "coordinates": [[ring]]}}


def line_feature(cleabs, coords):
    props = {attr: "" for attr in roads.KEPT_ATTRIBUTES}
    props["cleabs"] = cleabs
    coords3d = [[x, y, 0.0] for x, y in coords]
    return {"type": "Feature", "properties": props,
            "geometry": {"type": "LineString", "coordinates": coords3d}}


def page_bytes(features, number_matched=None, number_returned=None):
    body = {"type": "FeatureCollection", "features": features,
            "numberMatched": len(features) if number_matched is None else number_matched,
            "numberReturned": len(features) if number_returned is None else number_returned}
    return json.dumps(body).encode("utf-8")


# ---------------------------------------------------------------------------
# Coverage: exhaustive over 0..49 steps per side, 500 m buffer.
# ---------------------------------------------------------------------------


class ExhaustiveCoverageTests(unittest.TestCase):
    def test_buffer_is_500_m(self):
        self.assertEqual(ext.DERIVATION_BUFFER_METERS, 500.0)
        superset = ext.derived_superset()
        self.assertAlmostEqual(superset.west, 639841.9969767919 - 500.0, places=6)
        self.assertAlmostEqual(superset.north, 5507868.178955606 + 500.0, places=6)

    def test_checks_all_2500_combinations(self):
        report = ext.exhaustive_axis_report()
        self.assertEqual(report["combinations"], 2500)
        self.assertEqual(len(report["rows"]), 2500)

    def test_measured_worst_case_is_low_0_high_1(self):
        worst = ext.exhaustive_axis_report()["worstEast"]
        self.assertEqual((worst["low"], worst["high"]), (0, 1))
        self.assertAlmostEqual(worst["overrunM"], 460.576, places=6)
        self.assertAlmostEqual(worst["eastNeedM"], 468.196, places=6)

    def test_every_combination_fits_inside_500_m(self):
        rows = ext.exhaustive_axis_report()["rows"]
        self.assertLessEqual(max(r["eastNeedM"] for r in rows), 500.0)
        self.assertLessEqual(max(r["westNeedM"] for r in rows), 500.0)
        self.assertLess(max(r["westNeedM"] for r in rows), 157.0)

    def test_edge_step_limit_is_149_352_m(self):
        self.assertAlmostEqual(ext.MAX_EDGE_STEPS * ext.EDGE_STEP_M, 149.352, places=6)
        self.assertLessEqual(ext.MAX_EDGE_STEPS * ext.EDGE_STEP_M, ext.EDGE_RESULT_MAX_M)
        self.assertGreater(50 * ext.EDGE_STEP_M, ext.EDGE_RESULT_MAX_M)

    def test_no_extension_and_full_extension_rows(self):
        self.assertAlmostEqual(ext.axis_need(0, 0)["overrunM"], 70.432, places=6)
        full = ext.axis_need(49, 49)
        self.assertEqual(full["intervals"], 482)
        self.assertEqual(full["chunks"], 4)
        self.assertAlmostEqual(full["overrunM"], 1560.576 - 149.352 - 1100.0, places=6)

    def test_coverage_report_fits_500_and_records_worst_case(self):
        report = ext.coverage_math(500.0)
        self.assertEqual(report["combinationsChecked"], 2500)
        self.assertEqual(report["worstEastCase"]["lowSteps"], 0)
        self.assertEqual(report["worstEastCase"]["highSteps"], 1)
        self.assertAlmostEqual(report["requiredM"], 468.196, places=6)
        self.assertGreaterEqual(report["bufferM"], report["requiredM"])

    def test_former_400_m_buffer_is_now_refused(self):
        with self.assertRaises(prep.Failure):
            ext.coverage_math(400.0)

    def test_source_margin_is_the_existing_4_572_m(self):
        self.assertAlmostEqual(ext.SOURCE_MARGIN_M, 4.572, places=9)


class RasterRecipeTests(unittest.TestCase):
    def test_dem_argv_matches_pinned_recipe(self):
        window = ext.derived_window(ext.derived_superset(), 1.0)
        argv = ext.dem_argv(window, ["a.tif", "b.tif"], "out/dem.tif")
        self.assertEqual(argv, [
            "gdalwarp", "-t_srs", "EPSG:32631",
            "-te", f"{window.x_min:.3f}", f"{window.y_min:.3f}",
            f"{window.x_max:.3f}", f"{window.y_max:.3f}",
            "-tr", "1.0", "1.0",
            "-r", "bilinear", "-ot", "Float32", "-of", "GTiff",
            "-co", "COMPRESS=NONE", "-dstnodata", "-9999.0",
            "a.tif", "b.tif", "out/dem.tif",
        ])

    def test_ortho_argv_matches_pinned_recipe(self):
        window = ext.derived_window(ext.derived_superset(), 0.2)
        argv = ext.ortho_argv(window, ["j.jp2"], "out/ortho.tif")
        self.assertEqual(argv, [
            "gdalwarp", "-t_srs", "EPSG:32631",
            "-te", f"{window.x_min:.3f}", f"{window.y_min:.3f}",
            f"{window.x_max:.3f}", f"{window.y_max:.3f}",
            "-tr", "0.2", "0.2",
            "-r", "average", "-ot", "Byte", "-of", "GTiff",
            "-co", "COMPRESS=NONE", "j.jp2", "out/ortho.tif",
        ])

    def test_derived_window_covers_superset_plus_margin_and_apron(self):
        superset = ext.derived_superset()
        window = ext.derived_window(superset, 1.0)
        self.assertLessEqual(window.x_min, superset.west - ext.SOURCE_MARGIN_M)
        self.assertGreaterEqual(window.y_max, superset.north + ext.SOURCE_MARGIN_M)
        grid = ext.original_grid()
        prep.assert_extent_covers_apron(window, grid, "derived DEM window")


class FrozenSourceTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp(prefix="edge-src-")
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_resolves_each_pinned_basename_exactly_once(self):
        for name in prep.ELEVATION_BASENAMES + prep.IMAGERY_BASENAMES:
            os.makedirs(os.path.join(self.root, "sub"), exist_ok=True)
            with open(os.path.join(self.root, "sub", name), "wb") as handle:
                handle.write(name.encode())
        elevation, imagery = ext.resolve_frozen_sources(self.root)
        self.assertEqual([os.path.basename(p) for p in elevation], list(prep.ELEVATION_BASENAMES))
        self.assertEqual([os.path.basename(p) for p in imagery], list(prep.IMAGERY_BASENAMES))

    def test_missing_source_refuses(self):
        with self.assertRaises(prep.Failure):
            ext.resolve_frozen_sources(self.root)


def write_sources(root):
    for name in prep.ELEVATION_BASENAMES + prep.IMAGERY_BASENAMES:
        with open(os.path.join(root, name), "wb") as handle:
            handle.write(name.encode())


class GdalRaster:
    """Fake gdalwarp/gdalinfo: writes the dest and reports a header from the warp window."""

    def __init__(self, cover=True):
        self.calls = []
        self.cover = cover

    def handle(self, argv):
        self.calls.append(list(argv))
        if argv[0] == "gdalwarp":
            with open(argv[-1], "wb") as handle:
                handle.write(b"prepared:" + argv[-2].encode())
            return ok()
        if argv[:2] == ["gdalinfo", "-json"]:
            warp = next(c for c in self.calls if c[0] == "gdalwarp" and c[-1] == argv[-1])
            te = warp[warp.index("-te") + 1: warp.index("-te") + 5]
            gsd = float(warp[warp.index("-tr") + 1])
            x0, y0, x1, y1 = (float(v) for v in te)
            if not self.cover:
                x0 += 10.0
            band = "Float32" if gsd == 1.0 else "Byte"
            info = {"size": [round((x1 - x0) / gsd), round((y1 - y0) / gsd)],
                    "geoTransform": [x0, gsd, 0.0, y1, 0.0, -gsd],
                    "bands": [{"type": band}],
                    "coordinateSystem": {"wkt": 'PROJCS["WGS 84 / UTM zone 31N",AUTHORITY["EPSG","32631"]]'}}
            return ok(json.dumps(info).encode())
        raise AssertionError(f"unexpected argv {argv}")


def ok(stdout=b""):
    return SimpleNamespace(returncode=0, stdout=stdout, stderr=b"", timed_out=False)


def write_south(out):
    """Stand-ins for the three extracted south tiles, in the pinned order."""
    directory = os.path.join(out, ext.SOUTH_MNT_DIR_REL)
    os.makedirs(directory, exist_ok=True)
    paths = []
    for name in ext.SOUTH_MNT_BASENAMES:
        path = os.path.join(directory, name)
        with open(path, "wb") as handle:
            handle.write(b"II*\x00" + name.encode())
        paths.append(path)
    return paths


class RasterStageTests(unittest.TestCase):
    def setUp(self):
        self.src = tempfile.mkdtemp(prefix="edge-src-")
        self.out = tempfile.mkdtemp(prefix="edge-out-")
        self.addCleanup(shutil.rmtree, self.src, True)
        self.addCleanup(shutil.rmtree, self.out, True)
        write_sources(self.src)
        os.makedirs(os.path.join(self.out, "prepared"))
        self.south = write_south(self.out)

    def test_records_argv_hashes_and_post_write_bounds(self):
        raster = GdalRaster()
        records = ext.stage_rasters(self.out, raster.handle, self.src, ext.derived_superset(),
                                    self.south)
        dem = next(r for r in records if r["id"] == "sedan-dem-32631")
        self.assertEqual(dem["path"], "prepared/sedan-dem-32631.tif")
        self.assertEqual(len(dem["rawSources"]), 9)
        ortho = next(r for r in records if r["id"] == "sedan-ortho-32631")
        self.assertEqual(len(ortho["rawSources"]), 2)
        self.assertEqual(dem["outputSha256"], sha(load_bytes(os.path.join(self.out, dem["path"]))))
        self.assertEqual(dem["argv"][0], "gdalwarp")

    def test_header_not_covering_window_fails(self):
        with self.assertRaises(prep.Failure):
            ext.stage_rasters(self.out, GdalRaster(cover=False).handle, self.src,
                              ext.derived_superset(), self.south)

    def test_dem_sources_are_nine_in_pinned_order_and_ortho_two(self):
        raster = GdalRaster()
        ext.stage_rasters(self.out, raster.handle, self.src, ext.derived_superset(), self.south)
        dem_warp = next(c for c in raster.calls if c[0] == "gdalwarp" and c[-1].endswith("sedan-dem-32631.tif"))
        ortho_warp = next(c for c in raster.calls if c[0] == "gdalwarp" and c[-1].endswith("sedan-ortho-32631.tif"))
        dem_sources = dem_warp[dem_warp.index("-dstnodata") + 2:-1]
        ortho_sources = ortho_warp[ortho_warp.index("-co") + 2:-1]
        expected = [os.path.join(self.src, n) for n in prep.ELEVATION_BASENAMES] + self.south
        self.assertEqual(dem_sources, expected)
        self.assertEqual(len(dem_sources), 9)
        self.assertEqual(ortho_sources, [os.path.join(self.src, n) for n in prep.IMAGERY_BASENAMES])
        self.assertEqual(len(ortho_sources), 2)

    def test_south_members_must_be_exactly_the_three_pinned_tiles(self):
        with self.assertRaises(prep.Failure):
            ext.stage_rasters(self.out, GdalRaster().handle, self.src, ext.derived_superset(),
                              self.south[:2])
        with self.assertRaises(prep.Failure):
            ext.stage_rasters(self.out, GdalRaster().handle, self.src, ext.derived_superset(),
                              list(reversed(self.south)))


class WfsRequestTests(unittest.TestCase):
    BBOX_LONLAT = (4.9, 49.69, 4.97, 49.71)
    BBOX_UTM = (639341.997, 5506268.179, 641441.997, 5508368.179)

    def capture(self, body):
        seen = []

        def fetch(url):
            seen.append(url)
            return body

        return fetch, seen

    def test_buildings_and_roads_query_wgs84_with_old_bbox_semantics(self):
        for type_name in (ext.BUILDINGS_TYPE, ext.ROADS_TYPE):
            fetch, seen = self.capture(page_bytes([]))
            result = ext.fetch_paged(fetch, type_name, self.BBOX_LONLAT)
            query = urllib.parse.parse_qs(urllib.parse.urlsplit(seen[0]).query)
            self.assertEqual(result["crs"], "EPSG:4326")
            self.assertEqual(query["srsName"], ["EPSG:4326"])
            self.assertEqual(query["bbox"], ["4.900000,49.690000,4.970000,49.710000,EPSG:4326"])

    def test_hydro_overlay_and_vegetation_query_utm_superset(self):
        others = [t for t in ext.WFS_TYPES if t not in (ext.BUILDINGS_TYPE, ext.ROADS_TYPE)]
        self.assertEqual(len(others), 6)
        for type_name in others:
            fetch, seen = self.capture(page_bytes([]))
            result = ext.fetch_paged(fetch, type_name, self.BBOX_UTM)
            query = urllib.parse.parse_qs(urllib.parse.urlsplit(seen[0]).query)
            self.assertEqual(result["crs"], "EPSG:32631", type_name)
            self.assertEqual(query["srsName"], ["EPSG:32631"])
            self.assertEqual(query["bbox"], ["639341.997,5506268.179,641441.997,5508368.179,EPSG:32631"])

    def test_paged_result_records_counts_pages_and_hashes(self):
        first = [line_feature("A1", [[0, 0], [1, 1]]), line_feature("A2", [[2, 2], [3, 3]])]
        second = [line_feature("A3", [[4, 4], [5, 5]])]
        bodies = [page_bytes(first, 3, 2), page_bytes(second, 3, 1)]
        seen = []

        def fetch(url):
            seen.append(url)
            return bodies[len(seen) - 1]

        result = ext.fetch_paged(fetch, "BDTOPO_V3:surface_hydrographique", self.BBOX_UTM,
                                 page_size=2)
        self.assertEqual(result["numberMatched"], 3)
        self.assertEqual(result["featureCount"], 3)
        self.assertEqual([p["sha256"] for p in result["pages"]], [sha(b) for b in bodies])
        self.assertTrue(all(p["crs"] == "EPSG:32631" for p in result["pages"]))
        self.assertIn("STARTINDEX=2", seen[1])

    def test_number_matched_changing_between_pages_fails(self):
        pages = [page_bytes([line_feature("B1", [[0, 0], [1, 1]])], 2, 1),
                 page_bytes([line_feature("B2", [[2, 2], [3, 3]])], 5, 1)]
        calls = iter(pages)
        with self.assertRaises(prep.Failure):
            ext.fetch_paged(lambda url: next(calls), "BDTOPO_V3:batiment", self.BBOX_LONLAT,
                            page_size=1)

    def test_number_returned_mismatch_fails(self):
        with self.assertRaises(prep.Failure):
            ext.fetch_paged(lambda url: page_bytes([line_feature("C1", [[0, 0], [1, 1]])], 1, 4),
                            "BDTOPO_V3:batiment", self.BBOX_LONLAT)

    def test_page_cap_is_enforced(self):
        counter = iter(range(100))

        def fetch(url):
            return page_bytes([line_feature(f"D{next(counter)}", [[0, 0], [1, 1]])], 10, 1)

        with self.assertRaises(prep.Failure) as caught:
            ext.fetch_paged(fetch, "BDTOPO_V3:batiment", self.BBOX_LONLAT, page_size=1, page_cap=3)
        self.assertIn("page cap", caught.exception.message)

    def test_expected_page_hash_mismatch_fails(self):
        with self.assertRaises(prep.Failure):
            ext.fetch_paged(lambda url: page_bytes([]), "BDTOPO_V3:batiment", self.BBOX_LONLAT,
                            expected_sha256=["0" * 64])

    def test_duplicate_cleabs_fails(self):
        body = page_bytes([line_feature("E1", [[0, 0], [1, 1]]), line_feature("E1", [[0, 0], [1, 1]])], 2, 2)
        with self.assertRaises(prep.Failure):
            ext.fetch_paged(lambda url: body, "BDTOPO_V3:batiment", self.BBOX_LONLAT)

    def test_unknown_crs_is_refused(self):
        with self.assertRaises(prep.Failure):
            ext.wfs_request_url("BDTOPO_V3:batiment", self.BBOX_LONLAT, 0, 10, "EPSG:2154")


class StageVectorsWrapperTests(unittest.TestCase):
    def fake_wfs(self):
        return {t: {"crs": ext.layer_crs(t), "features": []} for t in ext.WFS_TYPES}

    def test_wrong_layer_crs_is_refused_before_the_sibling_runs(self):
        wfs = self.fake_wfs()
        wfs["BDTOPO_V3:zone_de_vegetation"]["crs"] = "EPSG:4326"
        module = mock.Mock()
        out = tempfile.mkdtemp(prefix="edge-vec-")
        self.addCleanup(shutil.rmtree, out, True)
        with self.assertRaises(prep.Failure):
            ext.stage_vectors(module, out, ext.derived_superset(), wfs, lambda *a, **k: None)
        module.stage_vectors.assert_not_called()

    def test_returned_record_must_name_expected_paths_and_hashes(self):
        out = tempfile.mkdtemp(prefix="edge-vec-")
        self.addCleanup(shutil.rmtree, out, True)
        for rel in ext.VECTOR_OUTPUTS.values():
            os.makedirs(os.path.dirname(os.path.join(out, rel)), exist_ok=True)
            with open(os.path.join(out, rel), "wb") as handle:
                handle.write(b"x")
        stages = {name: {"path": rel, "sha256": sha(b"x"), "bytes": 1, "count": 1,
                         "coverage": "full superset"} for name, rel in ext.VECTOR_OUTPUTS.items()}
        ext.validate_vector_result(out, {"stages": stages})
        bad = dict(stages)
        bad["water"] = dict(stages["water"], path="prepared/other.kml")
        with self.assertRaises(prep.Failure):
            ext.validate_vector_result(out, {"stages": bad})
        wrong_hash = dict(stages)
        wrong_hash["water"] = dict(stages["water"], sha256="0" * 64)
        with self.assertRaises(prep.Failure):
            ext.validate_vector_result(out, {"stages": wrong_hash})


class TreeContractTests(unittest.TestCase):
    def test_tree_inputs_match_the_sibling_input_contract(self):
        text = load_bytes(os.path.join(GEO_DIR, "sedan_edge_extension_trees.py")).decode("utf-8")
        block = re.search(r"INPUT_PATHS = \{(.*?)\}", text, re.S).group(1)
        sibling = set(re.findall(r'"\w+": "([^"]+)"', block))
        self.assertEqual(sibling, set(ext.TREE_INPUT_PATHS))
        self.assertIn("derivation/sedan-search-extent.kml", sibling)
        self.assertIn("derivation/zone_de_vegetation-expanded.json", sibling)
        self.assertIn("prepared/sedan-proof-roads.kml", sibling)

    def test_tree_inputs_are_produced_by_the_pipeline(self):
        produced = {ext.ORTHO_REL, ext.SEARCH_EXTENT_REL, ext.BUILDINGS_REL, ext.ROADS_RAW_REL,
                    ext.VECTOR_OUTPUTS["water"], ext.VECTOR_OUTPUTS["vegetation-expanded"]}
        self.assertTrue(set(ext.TREE_INPUT_PATHS) <= produced)

    def test_tree_argv_uses_deepforest_python_and_relative_script(self):
        argv = ext.tree_argv("/x/out")
        self.assertEqual(argv[:3], [ext.TREE_PYTHON, "-I", "scripts/geo/sedan_edge_extension_trees.py"])
        self.assertEqual(argv[3:], ["--root", "/x/out", "--work", os.path.join("/x/out", "tree-detection")])

    def test_tree_failure_and_missing_kml_refuse(self):
        out = tempfile.mkdtemp(prefix="edge-tree-")
        self.addCleanup(shutil.rmtree, out, True)
        with self.assertRaises(prep.Failure):
            ext.stage_trees(out, lambda argv, **kw: SimpleNamespace(returncode=1, stderr=b"x", stdout=b"", timed_out=False))
        with self.assertRaises(prep.Failure):
            ext.stage_trees(out, lambda argv, **kw: ok())


class MergeAndIdentityTests(unittest.TestCase):
    OLD_RECT = ext.Rect(west=10.0, south=10.0, east=20.0, north=20.0)

    def test_old_feature_takes_precedence(self):
        old = [square_feature("OLD1", 12, 12, 13, 13)]
        new = [square_feature("OLD1", 12.5, 12.5, 13.5, 13.5)]
        merged, counts = ext.merge_old_precedence(old, new, self.OLD_RECT)
        self.assertEqual(merged, old)
        self.assertEqual(counts["newIdsAlreadyInOld"], 1)

    def test_only_new_ids_wholly_outside_old_rectangle_are_added(self):
        old = [square_feature("OLD1", 12, 12, 13, 13)]
        new = [square_feature("INSIDE", 14, 14, 15, 15),
               square_feature("STRADDLE", 19, 19, 21, 21),
               square_feature("OUTER", 25, 25, 26, 26),
               square_feature("OUTER2", 0, 0, 1, 1)]
        merged, counts = ext.merge_old_precedence(old, new, self.OLD_RECT)
        self.assertEqual([f["properties"]["cleabs"] for f in merged], ["OLD1", "OUTER", "OUTER2"])
        self.assertEqual(counts["newIdsInsideOldRect"], 1)
        self.assertEqual(counts["newIdsStraddlingOldRect"], 1)
        self.assertEqual(counts["newIdsOutsideAdded"], 2)

    def test_area_filter_applies_to_new_outer_features_only(self):
        old = [square_feature("OLD1", 12, 12, 13, 13)]
        new = [square_feature("TINY", 25, 25, 25.1, 25.1), square_feature("BIG", 30, 30, 31, 31)]
        merged, counts = ext.merge_old_precedence(
            old, new, self.OLD_RECT, area_filter=lambda f: f["properties"]["cleabs"] == "BIG")
        self.assertEqual([f["properties"]["cleabs"] for f in merged], ["BIG", "OLD1"])
        self.assertEqual(counts["newIdsOutsideRejectedByArea"], 1)

    def test_identity_gate_passes_on_exact_bytes_and_refuses_changes(self):
        old = [square_feature("B1", 0, 0, 1, 1), square_feature("B2", 2, 2, 3, 3)]
        pinned = footprints.generate_buildings_kml("sedan-proof", old, ext.BUILDINGS_ATTRIBUTES)
        render = lambda feats: footprints.generate_buildings_kml("sedan-proof", feats, ext.BUILDINGS_ATTRIBUTES)
        self.assertTrue(ext.assert_old_only_identity("buildings", old, pinned, render)["identity"])
        changed = [square_feature("B1", 0, 0, 1, 1), square_feature("B2", 2, 2, 3, 3.5)]
        with self.assertRaises(prep.Failure):
            ext.assert_old_only_identity("buildings", changed, pinned, render)

    def test_buildings_attributes_and_threshold(self):
        self.assertEqual(ext.BUILDINGS_ATTRIBUTES, ["cleabs", "nature", "usage_1", "usage_2", "hauteur"])
        self.assertEqual(ext.MIN_BUILDING_AREA_M2, 20.0)


class CsToCsTests(unittest.TestCase):
    def test_batched_conversion_parses_lat_lon(self):
        calls = []

        def run(argv, input_bytes=None, **_kw):
            calls.append(argv)
            return ok(b"49.000001 4.000001 0\n49.000002 4.000002 0\n")

        converted = ext.convert_utm_to_lonlat(run, [(1.0, 2.0), (3.0, 4.0)])
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0], prep.cs2cs_argv())
        self.assertEqual(len(converted), 2)

    def test_error_line_fails(self):
        with self.assertRaises(prep.Failure):
            ext.convert_utm_to_lonlat(lambda argv, **kw: ok(b"*\n"), [(1.0, 2.0)])


class OutputRefusalTests(unittest.TestCase):
    def test_non_empty_output_directory_is_refused_with_guard_code(self):
        out = tempfile.mkdtemp(prefix="edge-nonempty-")
        self.addCleanup(shutil.rmtree, out, True)
        with open(os.path.join(out, "existing.txt"), "w") as handle:
            handle.write("x")
        with self.assertRaises(prep.Failure) as caught:
            ext.refuse_non_empty_output(out)
        self.assertEqual(caught.exception.code, prep.EXIT_GUARD)

    def test_empty_or_absent_directory_is_accepted(self):
        out = tempfile.mkdtemp(prefix="edge-empty-")
        self.addCleanup(shutil.rmtree, out, True)
        ext.refuse_non_empty_output(out)
        ext.refuse_non_empty_output(os.path.join(out, "absent"))


class ManifestAndReceiptTests(unittest.TestCase):
    def setUp(self):
        self.out = tempfile.mkdtemp(prefix="edge-manifest-")
        self.addCleanup(shutil.rmtree, self.out, True)

    def write(self, rel, data):
        path = os.path.join(self.out, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as handle:
            handle.write(data)

    def test_output_manifest_covers_every_file_except_itself(self):
        self.write("prepared/a.kml", b"a")
        self.write("provenance/derivation-receipt.json", b"{}")
        self.write("tree-detection/log.txt", b"t")
        ext.write_output_manifest(self.out)
        manifest = load_json(os.path.join(self.out, ext.OUTPUT_MANIFEST_NAME))
        self.assertEqual(sorted(manifest["files"]), ["prepared/a.kml",
                                                     "provenance/derivation-receipt.json",
                                                     "tree-detection/log.txt"])
        ext.verify_output_manifest(self.out)
        self.write("prepared/a.kml", b"changed")
        with self.assertRaises(prep.Failure):
            ext.verify_output_manifest(self.out)

    def test_widths_on_keeps_rules_paths_and_control_points_and_suffixes_labels(self):
        pinned = load_json(ext.PINNED_WIDTHS_ON)
        built = ext.build_widths_on_manifest(pinned)
        for key in ("featureMappings", "materialRules", "rasterPolicy", "controlPoints",
                    "tolerances", "verticalPolicy", "metersPerGameUnit", "defaultMaterial"):
            self.assertEqual(built[key], pinned[key], key)
        self.assertEqual([s["path"] for s in built["sources"]], [s["path"] for s in pinned["sources"]])
        by_id = {s["id"]: s for s in built["sources"]}
        self.assertEqual(by_id["sedan-extent"]["label"], pinned["sources"][0]["label"])
        for source, original in zip(built["sources"][1:], pinned["sources"][1:]):
            self.assertTrue(source["label"].endswith(ext.LABEL_SUFFIX), source["id"])
            self.assertEqual(source["label"], original["label"] + ext.LABEL_SUFFIX)

    def test_widths_on_refuses_missing_required_source(self):
        pinned = {"sources": [{"id": "sedan-extent", "path": "prepared/sedan-extent.kml", "label": "x"}],
                  "featureMappings": [], "materialRules": [], "rasterPolicy": {}, "controlPoints": []}
        with self.assertRaises(prep.Failure):
            ext.build_widths_on_manifest(pinned)

    def test_verify_sources_refuses_missing_file(self):
        manifest = ext.build_widths_on_manifest(load_json(ext.PINNED_WIDTHS_ON))
        with self.assertRaises(prep.Failure):
            ext.verify_manifest_sources_present(self.out, manifest)

    def test_receipt_keeps_wall_clock_only_in_fetch_receipt(self):
        receipt = ext.build_receipt(buffer_m=500.0, coverage={"bufferM": 500.0}, sources=[],
                                    merge={}, vectors={"stages": {}}, trees={}, commands=[],
                                    fetch_receipt={"acquiredAt": "2026-12-20T10:00:00.000-05:00"})
        self.assertEqual(receipt["fetchReceipt"]["acquiredAt"], "2026-12-20T10:00:00.000-05:00")
        stripped = {k: v for k, v in receipt.items() if k != "fetchReceipt"}
        self.assertNotIn("acquiredAt", json.dumps(stripped))
        self.assertIn("vectors", receipt)
        self.assertIn("trees", receipt)


class PlanTests(unittest.TestCase):
    def test_plan_reports_500_m_and_required_modules_not_missing_stages(self):
        plan = ext.build_plan(ext.FROZEN_FILES_ROOT)
        self.assertEqual(plan["derivedBufferMeters"], 500.0)
        self.assertEqual(plan["supersetBoundsUtm"]["west"], ext.ORIGINAL_UTM.west - 500.0)
        self.assertNotIn("missingVectorStages", plan)
        self.assertEqual(plan["requiredModules"]["vectors"], "sedan_edge_extension_vectors.stage_vectors")
        self.assertEqual(plan["requiredModules"]["trees"], ext.TREE_SCRIPT_REL)
        self.assertEqual(plan["wfsLayers"]["BDTOPO_V3:batiment"], "EPSG:4326")
        self.assertEqual(plan["wfsLayers"]["BDTOPO_V3:zone_de_vegetation"], "EPSG:32631")


# ---------------------------------------------------------------------------
# Fully mocked default prepare: reaches finalization through every stage.
# ---------------------------------------------------------------------------


class World:
    """Process/network seam for the whole default pipeline; no real command runs."""

    def __init__(self, old_buildings, old_roads, new_buildings, tree_fail=False, sevenz_fail=False):
        self.calls = []
        self.old_buildings = old_buildings
        self.old_roads = old_roads
        self.new_buildings = new_buildings
        self.tree_fail = tree_fail
        self.sevenz_fail = sevenz_fail
        self.gdal = GdalRaster()

    def __call__(self, argv, input_bytes=None, cwd=None, timeout_seconds=None, **_kw):
        self.calls.append(list(argv))
        if argv[0] == "7z":
            if self.sevenz_fail:
                return SimpleNamespace(returncode=2, stdout=b"", stderr=b"7z: bad archive", timed_out=False)
            return ok(b"II*\x00" + argv[-1].encode())
        if argv[0] == "cs2cs":
            if "+to" in argv and argv[argv.index("+to") + 1] == ext.CRS_UTM:
                raise AssertionError("area projection must use footprints.compute_feature_area, not cs2cs")
            return self.cs2cs(argv, input_bytes)
        if argv[0] == "curl":
            return self.curl(argv[-1])
        if argv[0] in ("gdalwarp",) or argv[:2] == ["gdalinfo", "-json"]:
            return self.gdal.handle(argv)
        if argv[0] == ext.TREE_PYTHON:
            if self.tree_fail:
                return SimpleNamespace(returncode=3, stdout=b"", stderr=b"deepforest failed", timed_out=False)
            root = argv[argv.index("--root") + 1]
            os.makedirs(os.path.join(root, "prepared"), exist_ok=True)
            with open(os.path.join(root, ext.TREE_KML_REL), "wb") as handle:
                handle.write(b"<kml>trees</kml>")
            return ok()
        raise AssertionError(f"unexpected command {argv}")

    def cs2cs(self, argv, input_bytes):
        lines = input_bytes.decode("ascii").splitlines()
        target = argv[argv.index("+to") + 1]
        out = []
        for line in lines:
            a, b = (float(v) for v in line.split())
            if target == ext.CRS_WGS84:
                out.append(f"{a / 1e5!r} {b / 1e5!r} 0")
            else:
                out.append(f"{b * 1e5:.9f} {a * 1e5:.9f}")
        return ok("\n".join(out).encode("ascii") + b"\n")

    def curl(self, url):
        query = urllib.parse.parse_qs(urllib.parse.urlsplit(url).query)
        type_name = query["typeNames"][0]
        start, count = int(query["STARTINDEX"][0]), int(query["COUNT"][0])
        if type_name == ext.BUILDINGS_TYPE:
            features = self.old_buildings + self.new_buildings
        elif type_name == ext.ROADS_TYPE:
            features = self.old_roads
        else:
            features = []
        page = features[start:start + count]
        body = {"type": "FeatureCollection", "features": page,
                "numberMatched": len(features), "numberReturned": len(page)}
        return ok(json.dumps(body).encode("utf-8"))


def fake_vector_module(calls):
    module = types.ModuleType("fake_vectors")

    def stage_vectors(out, superset, wfs, run):
        calls.append({"out": out, "superset": superset, "wfs": wfs, "run": run})
        stages = {}
        for name, rel in ext.VECTOR_OUTPUTS.items():
            path = os.path.join(out, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            data = f"{name} output".encode()
            with open(path, "wb") as handle:
                handle.write(data)
            stages[name] = {"path": rel, "sha256": sha(data), "bytes": len(data),
                            "count": 1, "coverage": "derived over the 500 m superset"}
        return {"stages": stages}

    module.stage_vectors = stage_vectors
    return module


class DefaultPrepareTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp(prefix="edge-prep-src-")
        self.base = tempfile.mkdtemp(prefix="edge-prep-")
        self.addCleanup(shutil.rmtree, self.root, True)
        self.addCleanup(shutil.rmtree, self.base, True)
        write_sources(self.root)
        self.out = os.path.join(self.base, "out")
        self.old_buildings = [square_feature("BAT-OLD", 4.9450, 49.7000, 4.9455, 49.7005)]
        self.old_roads = [line_feature("TRON-OLD", [[4.945, 49.700], [4.946, 49.700]])]
        self.inputs = {
            "oldBuildings": self.old_buildings,
            "oldRoads": self.old_roads,
            "pinnedBuildingsKml": footprints.generate_buildings_kml(
                ext.BUILDINGS_NAME, self.old_buildings, ext.BUILDINGS_ATTRIBUTES),
            "pinnedRoadsKml": roads.features_to_kml(self.old_roads).encode("utf-8"),
            "seams": FakeSeams(),
            "rgeAltiArchive": self.archive_stub(),
            "rgeAltiArchiveSize": 8,
        }

    def archive_stub(self):
        path = os.path.join(self.base, "stub.7z.001")
        with open(path, "wb") as handle:
            handle.write(b"x" * 8)
        return path

    def world(self, **kw):
        new = [square_feature("BAT-OUTER", 4.9570, 49.7000, 4.9575, 49.7005),
               square_feature("BAT-INSIDE", 4.9400, 49.6990, 4.9401, 49.6991)]
        return World(self.old_buildings, self.old_roads, new, **kw)

    def test_default_prepare_reaches_finalization_with_every_stage(self):
        world = self.world()
        vec_calls = []
        vectors = fake_vector_module(vec_calls)
        ext.prepare(self.out, run=world, files_root=self.root, vector_module=vectors,
                    inputs=self.inputs)
        # Vector stage invoked once, after buildings/roads, with the superset and WFS layers.
        self.assertEqual(len(vec_calls), 1)
        call = vec_calls[0]
        self.assertEqual(call["out"], self.out)
        self.assertEqual(call["superset"], ext.derived_superset())
        self.assertEqual(sorted(call["wfs"]), sorted(ext.WFS_TYPES))
        self.assertIs(call["run"], world)
        self.assertEqual(call["wfs"]["BDTOPO_V3:zone_de_vegetation"]["crs"], "EPSG:32631")
        self.assertEqual(call["wfs"]["BDTOPO_V3:batiment"]["crs"], "EPSG:4326")
        # Finalization outputs.
        for rel in (ext.EXTENT_REL, ext.SEARCH_EXTENT_REL, ext.DEM_REL, ext.ORTHO_REL,
                    ext.BUILDINGS_REL, ext.ROADS_RAW_REL, ext.TREE_KML_REL,
                    ext.WIDTHS_ON_NAME, ext.DERIVATION_RECEIPT_REL, ext.OUTPUT_MANIFEST_NAME,
                    "textures-paved.json", "derivation/zone_de_vegetation-expanded.json"):
            self.assertTrue(os.path.isfile(os.path.join(self.out, rel)), rel)
        receipt = load_json(os.path.join(self.out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(receipt["derivedBufferMeters"], 500.0)
        self.assertEqual(sorted(receipt["vectors"]["stages"]), sorted(ext.VECTOR_OUTPUTS))
        self.assertIn("trees", receipt)
        self.assertEqual(receipt["merge"]["buildings"]["newIdsOutsideAdded"], 1)
        self.assertEqual(receipt["merge"]["buildings"]["newIdsInsideOldRect"], 1)
        self.assertEqual(receipt["fetchReceipt"]["wfs"]["BDTOPO_V3:zone_de_vegetation"]["crs"], "EPSG:32631")
        manifest = load_json(os.path.join(self.out, ext.WIDTHS_ON_NAME))
        self.assertEqual(sorted(s["id"] for s in manifest["sources"]), sorted(ext.REQUIRED_SOURCE_IDS))
        for source in manifest["sources"]:
            self.assertTrue(os.path.isfile(os.path.join(self.out, source["path"])), source["id"])
        output = load_json(os.path.join(self.out, ext.OUTPUT_MANIFEST_NAME))
        self.assertIn(ext.TREE_KML_REL, output["files"])
        self.assertIn(ext.WIDTHS_ON_NAME, output["files"])
        self.assertNotIn(ext.OUTPUT_MANIFEST_NAME, output["files"])
        ext.verify_output_manifest(self.out)
        # Tree command ran in the DeepForest interpreter with the sibling script.
        tree_calls = [c for c in world.calls if c[0] == ext.TREE_PYTHON]
        self.assertEqual(len(tree_calls), 1)
        self.assertEqual(tree_calls[0][2], ext.TREE_SCRIPT_REL)

    def test_default_invocation_uses_the_vector_sibling_signature(self):
        vec_calls = []
        ext.prepare(self.out, run=self.world(), files_root=self.root,
                    vector_module=fake_vector_module(vec_calls), inputs=self.inputs)
        self.assertEqual(len(vec_calls), 1)

    def test_tree_failure_blocks_finalization(self):
        with self.assertRaises(prep.Failure):
            ext.prepare(self.out, run=self.world(tree_fail=True), files_root=self.root,
                        vector_module=fake_vector_module([]), inputs=self.inputs)
        self.assertFalse(os.path.exists(os.path.join(self.out, ext.WIDTHS_ON_NAME)))
        self.assertFalse(os.path.exists(os.path.join(self.out, ext.OUTPUT_MANIFEST_NAME)))

    def test_absent_vector_module_refuses_before_any_write(self):
        with mock.patch.object(ext, "VECTOR_MODULE", "no_such_sedan_edge_extension_vectors"):
            with self.assertRaises(prep.Failure) as caught:
                ext.prepare(self.out, run=self.world(), files_root=self.root, inputs=self.inputs)
        self.assertEqual(caught.exception.code, prep.EXIT_STATE)
        self.assertFalse(os.path.exists(self.out))

    def test_bad_vector_record_blocks_finalization(self):
        module = fake_vector_module([])
        original = module.stage_vectors

        def broken(out, superset, wfs, run):
            result = original(out, superset, wfs, run)
            result["stages"]["water"]["path"] = "prepared/elsewhere.kml"
            return result

        module.stage_vectors = broken
        with self.assertRaises(prep.Failure):
            ext.prepare(self.out, run=self.world(), files_root=self.root, vector_module=module,
                        inputs=self.inputs)
        self.assertFalse(os.path.exists(os.path.join(self.out, ext.WIDTHS_ON_NAME)))

    def test_non_empty_output_is_refused_before_anything_runs(self):
        os.makedirs(self.out)
        with open(os.path.join(self.out, "x"), "w") as handle:
            handle.write("x")
        world = self.world()
        with self.assertRaises(prep.Failure):
            ext.prepare(self.out, run=world, files_root=self.root, vector_module=fake_vector_module([]),
                        inputs=self.inputs)
        self.assertEqual(world.calls, [])


class FakeSeams:
    """Deterministic stand-in for prepare_area seams: projects lon/lat by a fixed scale (no cs2cs)."""

    DEFAULT_MIN_FOOTPRINT_M2 = 20.0

    def __init__(self):
        self.batches = []

    def lonlat_to_utm(self, points, epsg):
        self.batches.append((list(points), epsg))
        return [(lon * 1e5, lat * 1e5) for lon, lat in points]


def square_coords(west, south, east, north):
    return [[[[west, south], [east, south], [east, north], [west, north], [west, south]]]]


class ExactAreaFilterTests(unittest.TestCase):
    def setUp(self):
        self.out = tempfile.mkdtemp(prefix="edge-area-")
        self.addCleanup(shutil.rmtree, self.out, True)

    def test_filter_is_footprints_compute_feature_area_for_old_and_outer_new_features(self):
        seams = FakeSeams()
        old = [square_feature("OLD-A", 4.9450, 49.7000, 4.9455, 49.7005)]
        new = [square_feature("NEW-OUT", 4.9570, 49.7000, 4.9575, 49.7005),
               square_feature("NEW-IN", 4.9400, 49.6990, 4.9401, 49.6991)]
        pinned = footprints.generate_buildings_kml(ext.BUILDINGS_NAME, old, ext.BUILDINGS_ATTRIBUTES)
        with mock.patch.object(ext.footprints, "compute_feature_area", wraps=footprints.compute_feature_area) as helper:
            ext.stage_buildings(self.out, new, old_features=old, pinned_kml=pinned, seams=seams)
        called = [c.args for c in helper.call_args_list]
        # Old feature and the outer new feature are measured by the exact helper, in UTM 32631.
        self.assertIn((seams, old[0]["geometry"]["coordinates"], 32631), called)
        self.assertIn((seams, new[0]["geometry"]["coordinates"], 32631), called)
        # The inside-old-rectangle new feature is excluded before any area is measured.
        self.assertNotIn((seams, new[1]["geometry"]["coordinates"], 32631), called)
        self.assertTrue(all(c[2] == 32631 for c in called))

    def test_no_cs2cs_area_process_is_started(self):
        seams = FakeSeams()
        old = [square_feature("OLD-A", 4.9450, 49.7000, 4.9455, 49.7005)]
        new = [square_feature("NEW-OUT", 4.9570, 49.7000, 4.9575, 49.7005)]
        pinned = footprints.generate_buildings_kml(ext.BUILDINGS_NAME, old, ext.BUILDINGS_ATTRIBUTES)
        with mock.patch.object(ext.subprocess, "run", side_effect=AssertionError("no process")), \
                mock.patch.object(ext, "run_external", side_effect=AssertionError("no process")):
            report = ext.stage_buildings(self.out, new, old_features=old, pinned_kml=pinned, seams=seams)
        self.assertTrue(report["identity"]["identity"])
        self.assertFalse(hasattr(ext, "make_utm_projector"))
        self.assertGreater(len(seams.batches), 0)
        self.assertTrue(all(epsg == 32631 for _pts, epsg in seams.batches))

    def test_threshold_uses_the_helper_area_not_an_approximation(self):
        seams = FakeSeams()
        small = [square_feature("TINY", 4.9500, 49.7000, 4.95001, 49.70001)]   # about 1 m2
        big = [square_feature("BIG", 4.9500, 49.7000, 4.9505, 49.7005)]       # about 2500 m2
        with mock.patch.object(ext.footprints, "compute_feature_area", side_effect=[19.999, 20.0]):
            keep = ext.building_area_filter(seams)
            self.assertFalse(keep(small[0]))
            self.assertTrue(keep(big[0]))
        real_keep = ext.building_area_filter(seams)
        self.assertFalse(real_keep(small[0]))
        self.assertTrue(real_keep(big[0]))

    def test_identity_gate_uses_the_same_helper_for_old_features(self):
        seams = FakeSeams()
        old = [square_feature("OLD-A", 4.9450, 49.7000, 4.9455, 49.7005),
               square_feature("OLD-TINY", 4.9500, 49.7000, 4.95001, 49.70001)]
        pinned = footprints.generate_buildings_kml(
            ext.BUILDINGS_NAME, [old[0]], ext.BUILDINGS_ATTRIBUTES)
        report = ext.stage_buildings(self.out, [], old_features=old, pinned_kml=pinned, seams=seams)
        self.assertEqual(report["identity"]["featureCount"], 1)
        self.assertEqual(report["merge"]["oldFeaturesKept"], 1)
        self.assertEqual(report["merge"]["oldFeaturesRawBeforeFilter"], 2)


class SouthExtractionTests(unittest.TestCase):
    def setUp(self):
        self.base = tempfile.mkdtemp(prefix="edge-7z-")
        self.addCleanup(shutil.rmtree, self.base, True)
        self.out = os.path.join(self.base, "out")
        os.makedirs(self.out)
        self.archive = os.path.join(self.base, "a.7z.001")
        with open(self.archive, "wb") as handle:
            handle.write(b"x" * 8)

    def fake_7z(self, fail_on=None):
        calls = []

        def run(argv, cap_bytes=None, **_kw):
            calls.append(list(argv))
            if fail_on is not None and argv[-1].endswith(fail_on):
                return SimpleNamespace(returncode=2, stdout=b"", stderr=b"boom", timed_out=False)
            return ok(b"II*\x00" + argv[-1].encode())

        return run, calls

    def test_exact_three_member_argv_and_paths(self):
        run, calls = self.fake_7z()
        records = ext.extract_south_mnt_members(self.out, run, archive=self.archive, archive_size=8)
        self.assertEqual(len(calls), 3)
        for call, name in zip(calls, ext.SOUTH_MNT_BASENAMES):
            self.assertEqual(call, ["7z", "x", "-so", self.archive,
                                    f"{ext.RGE_MNT_MEMBER_DIR}/{name}"])
        self.assertEqual([r["basename"] for r in records], list(ext.SOUTH_MNT_BASENAMES))
        for record in records:
            self.assertEqual(record["path"], os.path.join("raw", "rge-alti-6957", record["basename"]))
            self.assertTrue(os.path.isfile(os.path.join(self.out, record["path"])))

    def test_pinned_member_set_is_the_three_6957_tiles_in_the_first_part_livraison(self):
        self.assertEqual(ext.SOUTH_MNT_BASENAMES, (
            "RGEALTI_FXX_0839_6957_MNT_LAMB93_IGN69.tif",
            "RGEALTI_FXX_0840_6957_MNT_LAMB93_IGN69.tif",
            "RGEALTI_FXX_0841_6957_MNT_LAMB93_IGN69.tif"))
        self.assertEqual(ext.RGE_6957_ARCHIVE_SIZE, 4294967296)
        self.assertTrue(ext.RGE_6957_ARCHIVE.endswith("D008_2019-10-14.7z.001"))
        self.assertTrue(ext.RGE_MNT_MEMBER_DIR.endswith("RGEALTI_MNT_1M_TIF_LAMB93_IGN69_D008_20210118"))

    def test_receipt_fields_hash_and_bytes_per_output(self):
        run, _ = self.fake_7z()
        records = ext.extract_south_mnt_members(self.out, run, archive=self.archive, archive_size=8)
        for record in records:
            data = load_bytes(os.path.join(self.out, record["path"]))
            self.assertEqual(record["bytes"], len(data))
            self.assertEqual(record["sha256"], sha(data))
            self.assertEqual(record["archive"], self.archive)
            self.assertIn("argv", record)

    def test_non_zero_7z_exit_blocks(self):
        run, _ = self.fake_7z(fail_on="0840_6957_MNT_LAMB93_IGN69.tif")
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(self.out, run, archive=self.archive, archive_size=8)

    def test_non_tiff_member_blocks(self):
        def run(argv, **_kw):
            return ok(b"NOTATIFF")
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(self.out, run, archive=self.archive, archive_size=8)

    def test_no_overwrite_of_an_existing_extracted_member(self):
        run, _ = self.fake_7z()
        os.makedirs(os.path.join(self.out, ext.SOUTH_MNT_DIR_REL))
        with open(os.path.join(self.out, ext.SOUTH_MNT_DIR_REL, ext.SOUTH_MNT_BASENAMES[0]), "wb") as h:
            h.write(b"old")
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(self.out, run, archive=self.archive, archive_size=8)

    def test_archive_guards(self):
        run, calls = self.fake_7z()
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(self.out, run, archive=self.archive, archive_size=9)
        link = os.path.join(self.base, "link.7z.001")
        os.symlink(self.archive, link)
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(self.out, run, archive=link, archive_size=8)
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(self.out, run, archive=self.archive + ".zip", archive_size=8)
        self.assertEqual(calls, [])

    def test_extraction_is_bounded_by_the_member_cap(self):
        run, calls = self.fake_7z()
        seen = []

        def capped(argv, cap_bytes=None, **kw):
            seen.append(cap_bytes)
            return run(argv, cap_bytes=cap_bytes, **kw)

        ext.extract_south_mnt_members(self.out, capped, archive=self.archive, archive_size=8)
        self.assertEqual(seen, [ext.MEMBER_CAP_BYTES] * 3)


class DefaultOrderingTests(unittest.TestCase):
    def test_extraction_runs_before_the_first_warp(self):
        base = tempfile.mkdtemp(prefix="edge-order-")
        self.addCleanup(shutil.rmtree, base, True)
        src = os.path.join(base, "src")
        os.makedirs(src)
        write_sources(src)
        archive = os.path.join(base, "stub.7z.001")
        with open(archive, "wb") as handle:
            handle.write(b"x" * 8)
        out = os.path.join(base, "out")
        world = World(
            [square_feature("BAT-OLD", 4.9450, 49.7000, 4.9455, 49.7005)],
            [line_feature("TRON-OLD", [[4.945, 49.700], [4.946, 49.700]])],
            [])
        old = world.old_buildings
        inputs = {
            "oldBuildings": old, "oldRoads": world.old_roads,
            "pinnedBuildingsKml": footprints.generate_buildings_kml(ext.BUILDINGS_NAME, old, ext.BUILDINGS_ATTRIBUTES),
            "pinnedRoadsKml": roads.features_to_kml(world.old_roads).encode("utf-8"),
            "seams": FakeSeams(), "rgeAltiArchive": archive, "rgeAltiArchiveSize": 8,
        }
        ext.prepare(out, run=world, files_root=src, vector_module=fake_vector_module([]), inputs=inputs)
        sevenz = [i for i, c in enumerate(world.calls) if c[0] == "7z"]
        warps = [i for i, c in enumerate(world.calls) if c[0] == "gdalwarp"]
        self.assertEqual(len(sevenz), 3)
        self.assertLess(max(sevenz), min(warps))
        receipt = load_json(os.path.join(out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(len(receipt["extraction"]["southMnt"]), 3)
        self.assertEqual(receipt["extraction"]["rgeAltiArchive"]["path"], archive)
        self.assertEqual(len(receipt["sources"][0]["rawSources"]), 9)

    def test_archive_missing_refuses_before_any_write(self):
        base = tempfile.mkdtemp(prefix="edge-order2-")
        self.addCleanup(shutil.rmtree, base, True)
        out = os.path.join(base, "out")
        world = World([], [], [])
        with self.assertRaises(prep.Failure):
            ext.prepare(out, run=world, files_root=base, vector_module=fake_vector_module([]),
                        inputs={"oldBuildings": [], "oldRoads": [], "seams": FakeSeams(),
                                "pinnedBuildingsKml": b"",
                                "pinnedRoadsKml": b"",
                                "rgeAltiArchive": os.path.join(base, "missing.7z.001"),
                                "rgeAltiArchiveSize": 8})
        self.assertFalse(os.path.exists(out))
        self.assertEqual(world.calls, [])


# ---------------------------------------------------------------------------
# Custom import extent (2200 m square), options, extra DEM tiles, caps, osm flag.
# ---------------------------------------------------------------------------

CUSTOM_IMPORT = ext.Rect(639292.0, 5506218.0, 641492.0, 5508418.0)


class CustomCoverageTests(unittest.TestCase):
    def test_default_plan_and_coverage_keep_the_pinned_extent_and_500_m(self):
        plan = ext.build_plan(ext.FROZEN_FILES_ROOT)
        self.assertEqual(plan["importExtentSource"], "pinned")
        self.assertEqual(plan["originalBoundsUtm"], ext._rect_dict(ext.ORIGINAL_UTM))
        self.assertEqual(plan["coverage"]["baseIntervals"], 384)
        self.assertAlmostEqual(plan["coverage"]["requiredM"], 468.196, places=6)
        self.assertEqual(plan["derivedBufferMeters"], 500.0)

    def test_custom_2200_600_plan_bounds_intervals_and_coverage(self):
        plan = ext.build_plan(ext.FROZEN_FILES_ROOT, import_utm=CUSTOM_IMPORT,
                              derivation_buffer_m=600.0)
        self.assertEqual(plan["importExtentSource"], "custom")
        self.assertEqual(plan["importExtentUtm"],
                         {"west": 639292.0, "south": 5506218.0, "east": 641492.0, "north": 5508418.0})
        self.assertEqual(plan["supersetBoundsUtm"],
                         {"west": 638692.0, "south": 5505618.0, "east": 642092.0, "north": 5509018.0})
        self.assertEqual(plan["coverage"]["baseIntervals"], 768)
        self.assertEqual(plan["coverage"]["combinationsChecked"], 2500)
        self.assertAlmostEqual(plan["coverage"]["requiredM"], 538.628, places=6)
        self.assertGreaterEqual(plan["coverage"]["bufferM"], plan["coverage"]["requiredM"])

    def test_custom_worst_east_storage_overrun_and_tie_rows(self):
        grid = ext.original_grid(CUSTOM_IMPORT)
        self.assertEqual(grid["n_chunks"] * prep.CHUNK_SAMPLE_INTERVALS, 768)
        report = ext.exhaustive_axis_report(grid)
        self.assertAlmostEqual(report["worstEast"]["eastNeedM"], 538.628, places=6)
        self.assertAlmostEqual(report["worstEast"]["overrunM"], 531.008, places=6)
        # Brief cites low=0, high=49. Every row with low=0 and high 1..49 needs the same 538.628 m;
        # the tie-break keeps the existing 1100 m expectation (high=1), so both rows are checked.
        full = ext.axis_need(0, 49, grid)
        self.assertAlmostEqual(full["overrunM"], 531.008, places=6)
        self.assertAlmostEqual(full["eastNeedM"], 538.628, places=6)

    def test_custom_2200_500_fails_closed_with_the_required_buffer(self):
        with self.assertRaises(prep.Failure) as caught:
            ext.coverage_math(500.0, CUSTOM_IMPORT)
        self.assertEqual(caught.exception.code, prep.EXIT_STATE)
        self.assertIn("538.628", caught.exception.message)

    def test_default_1100_still_needs_468_196_and_refuses_400(self):
        self.assertAlmostEqual(ext.coverage_math(500.0)["requiredM"], 468.196, places=6)
        with self.assertRaises(prep.Failure):
            ext.coverage_math(400.0)

    def test_non_square_import_extent_is_refused(self):
        with self.assertRaises(prep.Failure) as caught:
            ext.coverage_math(600.0, ext.Rect(639292.0, 5506218.0, 641492.0, 5507000.0))
        self.assertEqual(caught.exception.code, prep.EXIT_GUARD)
        self.assertIn("square", caught.exception.message)

    def test_parse_import_extent_accepts_four_numbers_only(self):
        self.assertEqual(ext.parse_import_extent("639292,5506218,641492,5508418"), CUSTOM_IMPORT)
        for bad in ("1,2,3", "a,b,c,d", "639292,5506218,641492,5507000"):
            with self.assertRaises(prep.Failure):
                ext.parse_import_extent(bad)

    def test_custom_grid_does_not_change_the_pinned_default(self):
        ext.original_grid(CUSTOM_IMPORT)
        self.assertEqual(ext.ORIGINAL_UTM.west, 639841.9969767919)
        self.assertEqual(ext.original_grid()["aoi_size_m"], 1100.0)


class CustomLabelAndRasterTests(unittest.TestCase):
    def test_default_label_is_unchanged_and_custom_label_states_its_bounds(self):
        self.assertEqual(ext.label_suffix(), ext.LABEL_SUFFIX)
        label = ext.label_suffix(600.0, CUSTOM_IMPORT)
        self.assertIn("600 m", label)
        self.assertIn("W=639292.000", label)
        self.assertNotIn("500 m", label)
        manifest = ext.build_widths_on_manifest(load_json(ext.PINNED_WIDTHS_ON), suffix=label)
        for source in manifest["sources"][1:]:
            self.assertTrue(source["label"].endswith(label), source["id"])

    def test_raster_apron_check_uses_the_selected_grid(self):
        src = tempfile.mkdtemp(prefix="edge-custom-src-")
        out = tempfile.mkdtemp(prefix="edge-custom-out-")
        self.addCleanup(shutil.rmtree, src, True)
        self.addCleanup(shutil.rmtree, out, True)
        write_sources(src)
        os.makedirs(os.path.join(out, "prepared"))
        south = write_south(out)
        superset = ext.derived_superset(600.0, CUSTOM_IMPORT)
        records = ext.stage_rasters(out, GdalRaster().handle, src, superset, south,
                                    grid=ext.original_grid(CUSTOM_IMPORT))
        self.assertEqual(len(records), 2)
        self.assertLessEqual(records[0]["boundsUtm"]["west"], superset.west - ext.SOURCE_MARGIN_M)
        self.assertGreaterEqual(records[0]["boundsUtm"]["east"], superset.east + ext.SOURCE_MARGIN_M)
        prep.assert_extent_covers_apron(ext.derived_window(superset, 1.0), ext.original_grid(CUSTOM_IMPORT), "custom DEM window")


class ExtraDemBasenameTests(unittest.TestCase):
    def test_validation_refuses_traversal_empty_and_duplicates(self):
        for bad in (["../x.tif"], ["sub/x.tif"], ["sub\\x.tif"], ["."], [".."], [""],
                    ["x\x00.tif"], ["RGEALTI_FXX_0839_6957_MNT_LAMB93_IGN69.tif"],
                    ["extra.tif", "extra.tif"]):
            with self.assertRaises(prep.Failure, msg=repr(bad)) as caught:
                ext.validate_extra_dem_basenames(bad)
            self.assertEqual(caught.exception.code, prep.EXIT_GUARD)

    def test_valid_names_keep_argument_order(self):
        self.assertEqual(ext.validate_extra_dem_basenames(["b.tif", "a.tif"]), ("b.tif", "a.tif"))
        self.assertEqual(ext.validate_extra_dem_basenames([]), ())

    def test_plan_exposes_the_selected_dem_basenames_in_order(self):
        plan = ext.build_plan(ext.FROZEN_FILES_ROOT, extra_dem_basenames=["EXTRA_A.tif"])
        self.assertEqual(plan["extraDemBasenames"], ["EXTRA_A.tif"])
        self.assertEqual(plan["demSourceBasenames"][-1], "EXTRA_A.tif")
        self.assertEqual(len(plan["demSourceBasenames"]), 10)

    def test_stage_rasters_dem_sources_order_with_one_extra(self):
        src = tempfile.mkdtemp(prefix="edge-extra-src-")
        out = tempfile.mkdtemp(prefix="edge-extra-out-")
        self.addCleanup(shutil.rmtree, src, True)
        self.addCleanup(shutil.rmtree, out, True)
        write_sources(src)
        os.makedirs(os.path.join(out, "prepared"))
        south = write_south(out)
        extra_dir = os.path.join(out, ext.SOUTH_MNT_DIR_REL)
        extra_path = os.path.join(extra_dir, "EXTRA_A.tif")
        with open(extra_path, "wb") as handle:
            handle.write(b"II*\x00extra")
        raster = GdalRaster()
        records = ext.stage_rasters(out, raster.handle, src, ext.derived_superset(), south + [extra_path],
                                    extra_basenames=["EXTRA_A.tif"])
        dem = next(r for r in records if r["id"] == "sedan-dem-32631")
        self.assertEqual(len(dem["rawSources"]), 10)
        self.assertEqual([s["basename"] for s in dem["rawSources"]][-1], "EXTRA_A.tif")
        dem_warp = next(c for c in raster.calls if c[0] == "gdalwarp" and c[-1].endswith("sedan-dem-32631.tif"))
        dem_sources = dem_warp[dem_warp.index("-dstnodata") + 2:-1]
        expected = ([os.path.join(src, n) for n in prep.ELEVATION_BASENAMES] + south + [extra_path])
        self.assertEqual(dem_sources, expected)
        ortho_warp = next(c for c in raster.calls if c[0] == "gdalwarp" and c[-1].endswith("sedan-ortho-32631.tif"))
        self.assertEqual(len(ortho_warp[ortho_warp.index("-co") + 2:-1]), 2)

    def test_stage_rasters_refuses_extra_not_listed(self):
        src = tempfile.mkdtemp(prefix="edge-extra2-src-")
        out = tempfile.mkdtemp(prefix="edge-extra2-out-")
        self.addCleanup(shutil.rmtree, src, True)
        self.addCleanup(shutil.rmtree, out, True)
        write_sources(src)
        os.makedirs(os.path.join(out, "prepared"))
        south = write_south(out)
        with self.assertRaises(prep.Failure):
            ext.stage_rasters(out, GdalRaster().handle, src, ext.derived_superset(), south,
                              extra_basenames=["EXTRA_A.tif"])

    def test_extraction_runs_one_bounded_7z_per_extra_in_argument_order(self):
        base = tempfile.mkdtemp(prefix="edge-extra-7z-")
        self.addCleanup(shutil.rmtree, base, True)
        out = os.path.join(base, "out")
        os.makedirs(out)
        archive = os.path.join(base, "a.7z.001")
        with open(archive, "wb") as handle:
            handle.write(b"x" * 8)
        calls, caps = [], []

        def run(argv, cap_bytes=None, **_kw):
            calls.append(list(argv))
            caps.append(cap_bytes)
            return ok(b"II*\x00" + argv[-1].encode())

        records = ext.extract_south_mnt_members(out, run, archive=archive, archive_size=8,
                                                extra_basenames=["EXTRA_B.tif", "EXTRA_A.tif"])
        self.assertEqual([r["basename"] for r in records],
                         list(ext.SOUTH_MNT_BASENAMES) + ["EXTRA_B.tif", "EXTRA_A.tif"])
        self.assertEqual([r["role"] for r in records], ["south"] * 3 + ["extra"] * 2)
        self.assertEqual(calls[-1], ["7z", "x", "-so", archive,
                                     f"{ext.RGE_MNT_MEMBER_DIR}/EXTRA_A.tif"])
        self.assertEqual(caps, [ext.MEMBER_CAP_BYTES] * 5)
        for record in records:
            self.assertTrue(os.path.isfile(os.path.join(out, record["path"])))
            self.assertEqual(record["sha256"], sha(load_bytes(os.path.join(out, record["path"]))))

    def test_extra_member_non_tiff_or_failed_7z_blocks(self):
        base = tempfile.mkdtemp(prefix="edge-extra3-")
        self.addCleanup(shutil.rmtree, base, True)
        out = os.path.join(base, "out")
        os.makedirs(out)
        archive = os.path.join(base, "a.7z.001")
        with open(archive, "wb") as handle:
            handle.write(b"x" * 8)
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(
                out, lambda argv, **kw: ok(b"NOTATIFF") if argv[-1].endswith("EXTRA.tif") else ok(b"II*\x00"),
                archive=archive, archive_size=8, extra_basenames=["EXTRA.tif"])
        with self.assertRaises(prep.Failure):
            ext.extract_south_mnt_members(
                out, lambda argv, **kw: SimpleNamespace(returncode=2, stdout=b"", stderr=b"no", timed_out=False),
                archive=archive, archive_size=8, extra_basenames=["EXTRA.tif"])


class WfsCapAndOsmTests(unittest.TestCase):
    def test_positive_integer_caps_are_validated(self):
        for bad in (0, -1, True, "5", 1.5):
            with self.assertRaises(prep.Failure):
                ext.validate_positive_int(bad, "cap")
        self.assertEqual(ext.validate_positive_int(50, "cap"), 50)

    def test_custom_caps_reach_every_fetch_paged_call(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        world = helper.world()
        vec_calls = []
        with mock.patch.object(ext, "fetch_paged", wraps=ext.fetch_paged) as spy:
            ext.prepare(helper.out, run=world, files_root=helper.root,
                        vector_module=fake_vector_module(vec_calls), inputs=helper.inputs,
                        wfs_page_cap=50, wfs_feature_cap=50000)
        self.assertEqual(spy.call_count, len(ext.WFS_TYPES))
        for call in spy.call_args_list:
            self.assertEqual(call.kwargs["page_cap"], 50)
            self.assertEqual(call.kwargs["feature_cap"], 50000)

    def test_default_caps_are_10_pages_and_20000_features(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        with mock.patch.object(ext, "fetch_paged", wraps=ext.fetch_paged) as spy:
            ext.prepare(helper.out, run=helper.world(), files_root=helper.root,
                        vector_module=fake_vector_module([]), inputs=helper.inputs)
        for call in spy.call_args_list:
            self.assertEqual(call.kwargs["page_cap"], 10)
            self.assertEqual(call.kwargs["feature_cap"], 20000)

    def test_osm_api_true_reaches_stage_vectors_as_keyword(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        seen = []
        base = fake_vector_module([])

        def stage_vectors(out, superset, wfs, run, use_osm_api=False, ortho_max_pixels=None):
            seen.append((use_osm_api, ortho_max_pixels))
            return base.stage_vectors(out, superset, wfs, run)

        module = types.ModuleType("fake_osm_vectors")
        module.stage_vectors = stage_vectors
        ext.prepare(helper.out, run=helper.world(), files_root=helper.root, vector_module=module,
                    inputs=helper.inputs, osm_api=True)
        self.assertEqual(seen, [(True, None)])

    def test_default_call_form_has_no_osm_keyword(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        calls = []
        base = fake_vector_module([])

        def strict(out, superset, wfs, run):
            calls.append((out, superset))
            return base.stage_vectors(out, superset, wfs, run)

        module = types.ModuleType("fake_strict_vectors")
        module.stage_vectors = strict
        ext.prepare(helper.out, run=helper.world(), files_root=helper.root, vector_module=module,
                    inputs=helper.inputs)
        self.assertEqual(len(calls), 1)


class CustomPrepareTests(unittest.TestCase):
    def setUp(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        self.helper = helper
        self.out = helper.out
        self.root = helper.root

    def test_custom_extent_kml_goes_through_conversion_and_skips_the_old_hash(self):
        world = self.helper.world()
        with mock.patch.object(ext, "PINNED_EXTENT_KML", "/nonexistent/sedan-extent.kml"), \
                mock.patch.object(ext, "PINNED_EXTENT_SHA256", "0" * 64):
            ext.prepare(self.out, run=world, files_root=self.root,
                        vector_module=fake_vector_module([]), inputs=self.helper.inputs,
                        import_utm=CUSTOM_IMPORT, derivation_buffer_m=600.0)
        corners = [(639292.0, 5506218.0), (641492.0, 5506218.0),
                   (641492.0, 5508418.0), (639292.0, 5508418.0)]
        cs = [c for c in world.calls if c[0] == "cs2cs"]
        self.assertTrue(cs)
        expected_lonlat = [(e / 1e5, n / 1e5) for e, n in corners]
        written = load_bytes(os.path.join(self.out, ext.EXTENT_REL))
        self.assertEqual(written, prep.extent_kml_bytes(expected_lonlat))

    def test_default_extent_still_copies_pinned_bytes_and_refuses_a_changed_pin(self):
        with mock.patch.object(ext, "PINNED_EXTENT_SHA256", "0" * 64):
            with self.assertRaises(prep.Failure):
                ext.prepare(self.out, run=self.helper.world(), files_root=self.root,
                            vector_module=fake_vector_module([]), inputs=self.helper.inputs)
        self.assertFalse(os.path.exists(self.out))

    def test_custom_receipt_states_actual_bounds_buffer_and_basenames(self):
        ext.prepare(self.out, run=self.helper.world(), files_root=self.root,
                    vector_module=fake_vector_module([]), inputs=self.helper.inputs,
                    import_utm=CUSTOM_IMPORT, derivation_buffer_m=600.0,
                    extra_dem_basenames=["EXTRA_A.tif"])
        receipt = load_json(os.path.join(self.out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(receipt["derivedBufferMeters"], 600.0)
        self.assertEqual(receipt["importExtent"]["utm"]["west"], 639292.0)
        self.assertEqual(receipt["importExtent"]["source"], "custom")
        self.assertAlmostEqual(receipt["coverage"]["requiredM"], 538.628, places=6)
        self.assertEqual(receipt["extraction"]["extraDemBasenames"], ["EXTRA_A.tif"])
        self.assertEqual(len(receipt["extraction"]["demSourceBasenames"]), 10)
        self.assertEqual(len(receipt["extraction"]["southMnt"]), 4)
        self.assertEqual(len(receipt["sources"][0]["rawSources"]), 10)
        manifest = load_json(os.path.join(self.out, ext.WIDTHS_ON_NAME))
        self.assertIn("600 m", manifest["sources"][1]["label"])
        self.assertNotIn(ext.LABEL_SUFFIX, manifest["sources"][1]["label"])
        ext.verify_output_manifest(self.out)

    def test_default_receipt_keeps_the_500_m_label_and_pinned_import(self):
        ext.prepare(self.out, run=self.helper.world(), files_root=self.root,
                    vector_module=fake_vector_module([]), inputs=self.helper.inputs)
        receipt = load_json(os.path.join(self.out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(receipt["importExtent"]["source"], "pinned")
        self.assertEqual(receipt["extraction"]["extraDemBasenames"], [])
        manifest = load_json(os.path.join(self.out, ext.WIDTHS_ON_NAME))
        self.assertTrue(manifest["sources"][1]["label"].endswith(ext.LABEL_SUFFIX))

    def test_invalid_options_refuse_before_any_write_or_process(self):
        world = self.helper.world()
        with self.assertRaises(prep.Failure):
            ext.prepare(self.out, run=world, files_root=self.root,
                        vector_module=fake_vector_module([]), inputs=self.helper.inputs,
                        extra_dem_basenames=["../escape.tif"])
        with self.assertRaises(prep.Failure):
            ext.prepare(self.out, run=world, files_root=self.root,
                        vector_module=fake_vector_module([]), inputs=self.helper.inputs,
                        wfs_page_cap=0)
        self.assertEqual(world.calls, [])
        self.assertFalse(os.path.exists(self.out))

    def test_custom_output_guard_refuses_non_empty_directory_before_anything_runs(self):
        os.makedirs(self.out)
        with open(os.path.join(self.out, "x"), "w") as handle:
            handle.write("x")
        world = self.helper.world()
        with self.assertRaises(prep.Failure) as caught:
            ext.prepare(self.out, run=world, files_root=self.root,
                        vector_module=fake_vector_module([]), inputs=self.helper.inputs,
                        import_utm=CUSTOM_IMPORT, derivation_buffer_m=600.0)
        self.assertEqual(caught.exception.code, prep.EXIT_GUARD)
        self.assertEqual(world.calls, [])


class CliTests(unittest.TestCase):
    def test_plan_600_custom_prints_the_plan_and_makes_no_writes_or_processes(self):
        base = tempfile.mkdtemp(prefix="edge-cli-")
        self.addCleanup(shutil.rmtree, base, True)
        out = os.path.join(base, "inputs-v1")
        argv = ["--plan", "--out", out, "--import-extent-utm", "639292,5506218,641492,5508418",
                "--derivation-buffer-m", "600", "--osm-api", "--wfs-page-cap", "50",
                "--wfs-feature-cap", "50000"]
        buffer = io.StringIO()
        with mock.patch.object(ext.subprocess, "run", side_effect=AssertionError("no process")), \
                contextlib.redirect_stdout(buffer):
            rc = ext.main(argv)
        self.assertEqual(rc, prep.EXIT_OK)
        self.assertFalse(os.path.exists(out))
        plan = json.loads(buffer.getvalue())
        self.assertEqual(plan["derivedBufferMeters"], 600.0)
        self.assertEqual(plan["coverage"]["baseIntervals"], 768)
        self.assertEqual(plan["wfsCaps"], {"pageCap": 50, "featureCap": 50000})
        self.assertTrue(plan["requiredModules"]["vectorsUseOsmApi"])

    def test_plan_default_has_no_osm_and_pinned_extent(self):
        base = tempfile.mkdtemp(prefix="edge-cli2-")
        self.addCleanup(shutil.rmtree, base, True)
        buffer = io.StringIO()
        with contextlib.redirect_stdout(buffer):
            rc = ext.main(["--plan", "--out", os.path.join(base, "o")])
        self.assertEqual(rc, prep.EXIT_OK)
        plan = json.loads(buffer.getvalue())
        self.assertEqual(plan["importExtentSource"], "pinned")
        self.assertFalse(plan["requiredModules"]["vectorsUseOsmApi"])
        self.assertEqual(plan["wfsCaps"], {"pageCap": 10, "featureCap": 20000})

    def test_cli_refusals_exit_with_guard_or_state_codes(self):
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            self.assertEqual(ext.main(["--plan", "--out", "/tmp/opencode/x",
                                       "--wfs-page-cap", "0"]), prep.EXIT_GUARD)
            self.assertEqual(ext.main(["--plan", "--out", "/tmp/opencode/x",
                                       "--import-extent-utm", "639292,5506218,641492,5507000"]),
                             prep.EXIT_GUARD)
            self.assertEqual(ext.main(["--plan", "--out", "/tmp/opencode/x",
                                       "--derivation-buffer-m", "500",
                                       "--import-extent-utm", "639292,5506218,641492,5508418"]),
                             prep.EXIT_STATE)

    def test_extra_dem_flag_is_repeatable_in_order(self):
        args = ext.build_parser().parse_args(["--out", "o", "--extra-dem-basename", "B.tif",
                                              "--extra-dem-basename", "A.tif"])
        self.assertEqual(args.extra_dem_basenames, ["B.tif", "A.tif"])
        self.assertEqual(ext.build_parser().parse_args(["--out", "o"]).extra_dem_basenames, [])


class OrthoMaxPixelsTests(unittest.TestCase):
    PIXELS = 400000000

    def test_positive_integer_is_accepted_and_bool_zero_negative_are_refused(self):
        self.assertEqual(ext.validate_options(
            import_utm=None, derivation_buffer_m=500.0, osm_api=False, wfs_page_cap=10,
            wfs_feature_cap=20000, extra_dem_basenames=(), ortho_max_pixels=self.PIXELS)["ortho_max_pixels"],
            self.PIXELS)
        for bad in (0, -1, True, False, "400000000", 1.5):
            with self.assertRaises(prep.Failure, msg=repr(bad)) as caught:
                ext.validate_options(
                    import_utm=None, derivation_buffer_m=500.0, osm_api=False, wfs_page_cap=10,
                    wfs_feature_cap=20000, extra_dem_basenames=(), ortho_max_pixels=bad)
            self.assertEqual(caught.exception.code, prep.EXIT_GUARD)

    def test_default_is_none_in_plan_and_cli(self):
        plan = ext.build_plan(ext.FROZEN_FILES_ROOT)
        self.assertIsNone(plan["orthoMaxPixels"])
        self.assertIsNone(ext.build_parser().parse_args(["--out", "o"]).ortho_max_pixels)

    def test_plan_exposes_the_cap(self):
        plan = ext.build_plan(ext.FROZEN_FILES_ROOT, ortho_max_pixels=self.PIXELS)
        self.assertEqual(plan["orthoMaxPixels"], self.PIXELS)
        buffer = io.StringIO()
        with mock.patch.object(ext.subprocess, "run", side_effect=AssertionError("no process")), \
                contextlib.redirect_stdout(buffer):
            rc = ext.main(["--plan", "--out", os.path.join(tempfile.gettempdir(), "edge-ortho-none"),
                           "--ortho-max-pixels", str(self.PIXELS)])
        self.assertEqual(rc, prep.EXIT_OK)
        self.assertEqual(json.loads(buffer.getvalue())["orthoMaxPixels"], self.PIXELS)

    def test_zero_and_negative_cli_values_refuse_before_any_write(self):
        base = tempfile.mkdtemp(prefix="edge-ortho-cli-")
        self.addCleanup(shutil.rmtree, base, True)
        out = os.path.join(base, "out")
        err = io.StringIO()
        for bad in ("0", "-5"):
            with contextlib.redirect_stderr(err):
                rc = ext.main(["--out", out, "--ortho-max-pixels", bad, "--osm-api"])
            self.assertEqual(rc, prep.EXIT_GUARD)
        self.assertFalse(os.path.exists(out))

    def test_default_prepare_vector_call_has_no_new_keyword(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        calls = []
        base = fake_vector_module([])

        def strict(out, superset, wfs, run):
            calls.append(1)
            return base.stage_vectors(out, superset, wfs, run)

        module = types.ModuleType("fake_strict_vectors2")
        module.stage_vectors = strict
        ext.prepare(helper.out, run=helper.world(), files_root=helper.root, vector_module=module,
                    inputs=helper.inputs)
        self.assertEqual(calls, [1])
        receipt = load_json(os.path.join(helper.out, ext.DERIVATION_RECEIPT_REL))
        self.assertNotIn("orthoMaxPixels", receipt["extraction"])

    def test_400000000_reaches_the_vector_stage_in_osm_mode(self):
        helper = DefaultPrepareTests()
        helper.setUp()
        self.addCleanup(helper.doCleanups)
        seen = []
        base = fake_vector_module([])

        def stage_vectors(out, superset, wfs, run, use_osm_api=False, ortho_max_pixels=None):
            seen.append((use_osm_api, ortho_max_pixels))
            return base.stage_vectors(out, superset, wfs, run)

        module = types.ModuleType("fake_ortho_vectors")
        module.stage_vectors = stage_vectors
        ext.prepare(helper.out, run=helper.world(), files_root=helper.root, vector_module=module,
                    inputs=helper.inputs, osm_api=True, ortho_max_pixels=self.PIXELS)
        self.assertEqual(seen, [(True, self.PIXELS)])
        receipt = load_json(os.path.join(helper.out, ext.DERIVATION_RECEIPT_REL))
        self.assertEqual(receipt["extraction"]["orthoMaxPixels"], self.PIXELS)

    def test_explicit_cap_without_osm_mode_is_passed_through_not_ignored(self):
        seen = []

        def stage_vectors(out, superset, wfs, run, use_osm_api=False, ortho_max_pixels=None):
            seen.append((use_osm_api, ortho_max_pixels))
            return {"stages": {}}

        with self.assertRaises(prep.Failure):
            ext.stage_vectors(types.SimpleNamespace(stage_vectors=stage_vectors), "o",
                              ext.derived_superset(), {}, None, ortho_max_pixels=self.PIXELS)
        self.assertEqual(seen, [(False, self.PIXELS)])

    def test_osm_mode_without_cap_passes_explicit_none(self):
        seen = []

        def stage_vectors(out, superset, wfs, run, use_osm_api=False, ortho_max_pixels=None):
            seen.append((use_osm_api, ortho_max_pixels))
            return {"stages": {}}

        with self.assertRaises(prep.Failure):
            ext.stage_vectors(types.SimpleNamespace(stage_vectors=stage_vectors), "o",
                              ext.derived_superset(), {}, None, osm_api=True)
        self.assertEqual(seen, [(True, None)])


if __name__ == "__main__":
    unittest.main()
