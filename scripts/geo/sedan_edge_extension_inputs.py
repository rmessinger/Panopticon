#!/usr/bin/env python3
"""Opt-in Sedan edge-extension input derivation (WP1231).

Derives the edge-extension inputs over a superset of the import extent: the import extent
expanded by the derivation buffer on every side. Defaults: the pinned 1100 m AOI as the import
extent (--import-extent-utm selects a custom square extent) and DERIVATION_BUFFER_METERS
(500 m; --derivation-buffer-m overrides it). Sources are the same frozen IGN raw tiles and the
same IGN WFS and OSM families as the pinned Sedan inputs. Outputs go to a new, empty output
directory. The frozen sedan and r6-g4 inputs are only read.

Pipeline (each step fails closed):
  1. Coverage: exhaustive check over 0..49 lattice steps per side (2500 combinations).
  2. Derivation extent: derivation/sedan-search-extent.kml (detectors only). With the default
     import extent, prepared/sedan-extent.kml is copied byte-for-byte from the pinned input;
     a custom import extent writes its own KML.
  3. Rasters: sedan_prepare_inputs' pinned gdalwarp recipes on the superset plus margin,
     outward-aligned to the native GSD. Post-write headers must cover the window.
  4. WFS: buildings and troncon_de_route in EPSG:4326 (old-query merge semantics); the
     other six layers in EPSG:32631 over the superset UTM bbox.
  5. Buildings and raw roads: frozen features keep precedence by cleabs; only new IDs wholly
     outside the old query rectangle are added. Identity gate: old-only regeneration must
     reproduce the pinned KML bytes.
  6. Vectors: sedan_edge_extension_vectors.stage_vectors(out, superset, wfs, run). OSM data
     comes from Overpass by default, or from the four OSM API calls with --osm-api. This
     module is a real integration dependency; the run refuses before any write if absent.
  7. Trees: sedan_edge_extension_trees.py in the DeepForest interpreter. Failure or a missing
     tree KML blocks finalization.
  8. manifest-widths-on.json, derivation receipt, then output-manifest.json over every file.

Exit codes follow sedan_prepare_inputs: 0 success, 2 guard refusal, 3 subprocess or fetch
failure, 4 state or drift failure. --plan is read-only and spawns nothing.
"""

from __future__ import annotations

import argparse
import copy
import hashlib
import importlib
import importlib.util
import json
import math
import os
import re
import stat
import subprocess
import sys
import urllib.parse
from collections import namedtuple
from datetime import datetime
from types import SimpleNamespace

_HERE = os.path.dirname(os.path.abspath(__file__))
if _HERE not in sys.path:
    sys.path.insert(0, _HERE)

import footprints  # noqa: E402  (same-directory helper, no edits)
import roads  # noqa: E402  (same-directory helper, no edits)
import sedan_prepare_inputs as prep  # noqa: E402  (grid, warp and header helpers, no edits)

REPO_ROOT = os.path.abspath(os.path.join(_HERE, "..", ".."))
Rect = namedtuple("Rect", "west south east north")

# Original AOI in EPSG:32631 (sedan-extent.kml import extent; unchanged).
ORIGINAL_UTM = Rect(639841.9969767919, 5506768.178955606, 640941.9969767919, 5507868.178955606)
AOI_SIZE_M = 1100.0
SQUARE_TOLERANCE_M = 1e-6
DERIVATION_BUFFER_METERS = 500.0
EDGE_RESULT_MAX_M = 150.0
EDGE_STEP_M = prep.groundtruth.LATTICE  # 3.048
MAX_EDGE_STEPS = 49  # 49 * 3.048 = 149.352 m <= 150 m; 50 steps exceed it
SOURCE_MARGIN_M = prep.groundtruth.HALF_FOOTPRINT + prep.SOURCE_KERNEL_REACH_M  # 4.572
MIN_BUILDING_AREA_M2 = 20.0
BUILDINGS_ATTRIBUTES = ["cleabs", "nature", "usage_1", "usage_2", "hauteur"]
BUILDINGS_NAME = "sedan-proof"
LABEL_SUFFIX = "; WP1231 500 m edge-extension superset"

FROZEN_FILES_ROOT = ("/mnt/pit2/panopticon/geo-proof/sedan/extracted/"
                     "sedan-extract-2026-11-03T14.10.35.950-05.00/files")
R6G4_INPUTS = "/mnt/pit2/panopticon/geo-proof/r6-g4-road-widths-v1/inputs-v2"
PINNED_WIDTHS_ON = os.path.join(R6G4_INPUTS, "manifest-widths-on.json")
PINNED_EXTENT_KML = os.path.join(R6G4_INPUTS, "prepared", "sedan-extent.kml")
PINNED_EXTENT_SHA256 = "cfa7beaec9bbf89339093cf6ce2933f8306dcc8a723cf0e6854cf1f568418102"
R2_DIR = "/mnt/pit2/panopticon/geo-proof/r2-03-footprints-v3"
PINNED_BUILDINGS_KML = os.path.join(R2_DIR, "prepared", "sedan-proof-buildings.kml")
R3_DIR = "/mnt/pit2/panopticon/geo-proof/r3-g6-roads-v1"
PINNED_ROADS_KML = os.path.join(R3_DIR, "prepared", "sedan-proof-roads.kml")

# Old query rectangles (lon/lat, the pinned WFS bbox values).
OLD_BUILDINGS_RECT = Rect(4.939100, 49.696800, 4.955900, 49.707800)
OLD_ROADS_RECT = Rect(4.939000, 49.697000, 4.956000, 49.707600)

WFS_URL = "https://data.geopf.fr/wfs/ows"
CRS_WGS84 = "EPSG:4326"
CRS_UTM = "EPSG:32631"
WFS_LAYER_CRS = {
    "BDTOPO_V3:batiment": CRS_WGS84,
    "BDTOPO_V3:troncon_de_route": CRS_WGS84,
}
WFS_TYPES = (
    "BDTOPO_V3:batiment",
    "BDTOPO_V3:troncon_de_route",
    "BDTOPO_V3:surface_hydrographique",
    "BDTOPO_V3:construction_lineaire",
    "BDTOPO_V3:troncon_hydrographique",
    "BDTOPO_V3:equipement_de_transport",
    "BDTOPO_V3:zone_d_activite_ou_d_interet",
    "BDTOPO_V3:zone_de_vegetation",
)
BUILDINGS_TYPE = "BDTOPO_V3:batiment"
ROADS_TYPE = "BDTOPO_V3:troncon_de_route"
WFS_PAGE_SIZE = 1000
WFS_PAGE_CAP = 10
WFS_FEATURE_CAP = 20000
WFS_RESPONSE_CAP_BYTES = 64 * 1024 * 1024
WFS_TOTAL_CAP_BYTES = 256 * 1024 * 1024
WFS_USER_AGENT = "Panopticon-geo-edge-extension/1.0 (IGN Licence Ouverte 2.0)"
WFS_CORNER_DENSIFY = 32
WFS_BBOX_PAD_DEG = 0.0005

VECTOR_MODULE = "sedan_edge_extension_vectors"
VECTOR_FUNCTION = "stage_vectors"
# Expected vector outputs (relative to the output root), checked against the returned record.
VECTOR_OUTPUTS = {
    "native-roads-widths": "prepared/sedan-native-roads-widths.kml",
    "water": "prepared/sedan-proof-water.kml",
    "bridges": "prepared/sedan-proof-bridges.kml",
    "parking": "prepared/sedan-proof-parking.kml",
    "pedestrian": "prepared/sedan-proof-pedestrian.kml",
    "sidewalks": "prepared/sedan-native-sidewalks-widths.kml",
    "vegetation-expanded": "derivation/zone_de_vegetation-expanded.json",
    "textures-paved": "textures-paved.json",
}
TREE_SCRIPT_REL = "scripts/geo/sedan_edge_extension_trees.py"
TREE_PYTHON = "/home/rmessinger/venvs/deepforest/bin/python"
TREE_KML_REL = "prepared/sedan-proof-trees.kml"
TREE_INPUT_PATHS = (
    "prepared/sedan-ortho-32631.tif",
    "derivation/sedan-search-extent.kml",
    "prepared/sedan-proof-buildings.kml",
    "prepared/sedan-proof-roads.kml",
    "prepared/sedan-proof-water.kml",
    "derivation/zone_de_vegetation-expanded.json",
)
TREE_TIMEOUT_SECONDS = 4 * 60 * 60
TOOL_TIMEOUT_SECONDS = 600

SEARCH_EXTENT_REL = "derivation/sedan-search-extent.kml"
EXTENT_REL = "prepared/sedan-extent.kml"
DEM_REL = "prepared/sedan-dem-32631.tif"
ORTHO_REL = "prepared/sedan-ortho-32631.tif"
BUILDINGS_REL = "prepared/sedan-proof-buildings.kml"
ROADS_RAW_REL = "prepared/sedan-proof-roads.kml"
DERIVATION_RECEIPT_REL = os.path.join("provenance", "derivation-receipt.json")
WIDTHS_ON_NAME = "manifest-widths-on.json"
OUTPUT_MANIFEST_NAME = "output-manifest.json"

# Three south MNT tiles (row 6957) from the same RGE ALTI 2019 livraison, first archive part.
# The original six tiles (rows 6958/6959) do not cover the default 500 m south buffer.
RGE_6957_ARCHIVE = ("/mnt/pit2/panopticon/geo-proof/sedan/archives/RGEALTI/"
                    "RGEALTI_2-0_1M_TIF_LAMB93-IGN69_D008_2019-10-14/"
                    "RGEALTI_2-0_1M_TIF_LAMB93-IGN69_D008_2019-10-14.7z.001")
RGE_6957_ARCHIVE_SIZE = 4_294_967_296
RGE_MNT_MEMBER_DIR = ("RGEALTI_2-0_1M_TIF_LAMB93-IGN69_D008_2019-10-14/RGEALTI/"
                      "1_DONNEES_LIVRAISON_2021-01-00150/RGEALTI_MNT_1M_TIF_LAMB93_IGN69_D008_20210118")
SOUTH_MNT_BASENAMES = (
    "RGEALTI_FXX_0839_6957_MNT_LAMB93_IGN69.tif",
    "RGEALTI_FXX_0840_6957_MNT_LAMB93_IGN69.tif",
    "RGEALTI_FXX_0841_6957_MNT_LAMB93_IGN69.tif",
)
SOUTH_MNT_DIR_REL = os.path.join("raw", "rge-alti-6957")
TIFF_MAGICS = (b"II*\x00", b"MM\x00*")
MEMBER_CAP_BYTES = 256 * 1024 * 1024

REQUIRED_SOURCE_IDS = (
    "sedan-extent", "sedan-dem-32631", "sedan-ortho-32631", "sedan-proof-buildings",
    "sedan-proof-roads", "sedan-proof-water", "sedan-proof-bridges", "sedan-proof-trees",
    "sedan-proof-parking", "sedan-proof-pedestrian", "sedan-proof-sidewalks",
)


# ---------------------------------------------------------------------------
# Process seam. Every external command goes through run(argv, ...); tests replace it.
# ---------------------------------------------------------------------------


ToolRun = namedtuple("ToolRun", "returncode stdout stderr timed_out")


def run_external(argv, input_bytes=None, cwd=None, timeout_seconds=TOOL_TIMEOUT_SECONDS,
                 cap_bytes=64 * 1024 * 1024):
    try:
        proc = subprocess.run(argv, input=input_bytes, cwd=cwd, capture_output=True,
                              timeout=timeout_seconds, check=False)
    except subprocess.TimeoutExpired as error:
        return ToolRun(None, error.stdout or b"", error.stderr or b"", True)
    except OSError as error:
        raise prep.Failure(prep.EXIT_WORKER, f"tool failed to start ({argv[0]}): {error}")
    if len(proc.stdout) > cap_bytes or len(proc.stderr) > cap_bytes:
        raise prep.Failure(prep.EXIT_WORKER, f"{argv[0]} output exceeded {cap_bytes} bytes")
    return ToolRun(proc.returncode, proc.stdout, proc.stderr, False)


def check_tool(result, name):
    if result.timed_out:
        prep.fail_worker(f"{name} timed out")
    if result.returncode != 0:
        excerpt = (result.stderr or b"").decode("utf-8", "replace")[-500:]
        prep.fail_worker(f"{name} failed (rc {result.returncode}): {excerpt}")


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def _read_bytes(path):
    with open(path, "rb") as handle:
        return handle.read()


def write_new(path, data):
    if os.path.exists(path):
        prep.fail_guard(f"refusing to overwrite {path}")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    prep.write_bytes_atomic(path, data)


def now_iso():
    return datetime.now().astimezone().isoformat(timespec="milliseconds")


# ---------------------------------------------------------------------------
# Bounds and exhaustive coverage.
# ---------------------------------------------------------------------------


def selected_import_rect(import_utm=None):
    """The pinned import extent by default; an explicit square rectangle otherwise."""
    return ORIGINAL_UTM if import_utm is None else import_utm


def square_import_size(rect):
    """Edge length in metres of a square import extent; refuses anything else."""
    values = (rect.west, rect.south, rect.east, rect.north)
    if not all(_is_finite_number(v) for v in values):
        prep.fail_guard(f"import extent {tuple(values)} has a non-finite bound")
    width = rect.east - rect.west
    height = rect.north - rect.south
    if width <= 0 or height <= 0:
        prep.fail_guard(f"import extent {tuple(values)} is not a positive rectangle")
    if abs(width - height) > SQUARE_TOLERANCE_M:
        prep.fail_guard(f"import extent is {width} m by {height} m; only square extents are "
                        f"supported")
    return width


def _is_finite_number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def derived_superset(buffer_m=DERIVATION_BUFFER_METERS, import_utm=None):
    rect = selected_import_rect(import_utm)
    return Rect(rect.west - buffer_m, rect.south - buffer_m,
                rect.east + buffer_m, rect.north + buffer_m)


def _rect_dict(rect):
    return {"west": rect.west, "south": rect.south, "east": rect.east, "north": rect.north}


def original_grid(import_utm=None):
    """Chunk grid over the selected import extent (the pinned 1100 m AOI when None)."""
    rect = selected_import_rect(import_utm)
    size = AOI_SIZE_M if import_utm is None else square_import_size(rect)
    return prep.compute_chunk_grid(rect.west, rect.south, size, prep.groundtruth.LATTICE)


def axis_need(low, high, grid=None):
    """One axis, low/high lattice-step extensions beyond the import grid (384 intervals for
    the pinned 1100 m AOI).

    Storage intervals = base + low + high; chunks = ceil(intervals / 128). The overrun past
    the import AOI's positive edge is chunks * chunk_m - low * step - AOI. The low side
    needs low * step beyond the origin. Both sides add one apron sample and the source margin.
    """
    grid = grid or original_grid()
    aoi_size = grid["aoi_size_m"]
    base = grid["n_chunks"] * prep.CHUNK_SAMPLE_INTERVALS
    intervals = base + low + high
    chunks = math.ceil(intervals / prep.CHUNK_SAMPLE_INTERVALS)
    overrun = chunks * grid["chunk_m"] - low * EDGE_STEP_M - aoi_size
    apron_and_margin = grid["apron_m"] + SOURCE_MARGIN_M
    east_need = overrun + apron_and_margin
    west_need = low * EDGE_STEP_M + apron_and_margin
    return {"low": low, "high": high, "intervals": intervals, "chunks": chunks,
            "overrunM": overrun, "eastNeedM": east_need, "westNeedM": west_need}


def exhaustive_axis_report(grid=None):
    grid = grid or original_grid()
    rows = [axis_need(low, high, grid)
            for low in range(MAX_EDGE_STEPS + 1) for high in range(MAX_EDGE_STEPS + 1)]
    worst_east = max(rows, key=lambda r: (r["eastNeedM"], -r["low"], -r["high"]))
    worst_west = max(rows, key=lambda r: (r["westNeedM"], -r["low"], -r["high"]))
    return {"combinations": len(rows), "worstEast": worst_east, "worstWest": worst_west,
            "rows": rows}


def coverage_math(buffer_m=DERIVATION_BUFFER_METERS, import_utm=None):
    """Refuses unless the superset covers every combination and the 150 m edge result."""
    if not _is_finite_number(buffer_m):
        prep.fail_state("derivation buffer is not a finite number")
    rect = selected_import_rect(import_utm)
    grid = original_grid(import_utm)
    report = exhaustive_axis_report(grid)
    if report["combinations"] != (MAX_EDGE_STEPS + 1) ** 2:
        prep.fail_state("exhaustive coverage did not enumerate every combination")
    needed = max(EDGE_RESULT_MAX_M,
                 report["worstEast"]["eastNeedM"], report["worstWest"]["westNeedM"])
    if buffer_m < needed:
        prep.fail_state(f"derivation buffer {buffer_m} m is below the required {needed:.3f} m")
    superset = derived_superset(buffer_m, import_utm)
    worst = report["worstEast"]
    return {
        "bufferM": buffer_m,
        "requiredM": needed,
        "edgeResultMaxM": EDGE_RESULT_MAX_M,
        "edgeStepM": EDGE_STEP_M,
        "maxEdgeSteps": MAX_EDGE_STEPS,
        "combinationsChecked": report["combinations"],
        "chunkM": grid["chunk_m"],
        "baseIntervals": grid["n_chunks"] * prep.CHUNK_SAMPLE_INTERVALS,
        "apronM": grid["apron_m"],
        "sourceMarginM": SOURCE_MARGIN_M,
        "worstEastCase": {"lowSteps": worst["low"], "highSteps": worst["high"],
                          "storageOverrunM": worst["overrunM"], "neededM": worst["eastNeedM"]},
        "worstWestNeedM": report["worstWest"]["westNeedM"],
        "importExtentSource": "custom" if import_utm is not None else "pinned",
        "originalBoundsUtm": _rect_dict(rect),
        "supersetBoundsUtm": _rect_dict(superset),
    }


def derived_window(superset, gsd_m):
    minimal = SimpleNamespace(x_min=superset.west - SOURCE_MARGIN_M,
                              y_min=superset.south - SOURCE_MARGIN_M,
                              x_max=superset.east + SOURCE_MARGIN_M,
                              y_max=superset.north + SOURCE_MARGIN_M)
    return prep.outward_aligned_window(minimal, gsd_m)


def window_bounds(window):
    return {"west": window.x_min, "south": window.y_min, "east": window.x_max,
            "north": window.y_max}


# ---------------------------------------------------------------------------
# Rasters.
# ---------------------------------------------------------------------------


def dem_argv(window, sources, destination):
    return prep.dem_warp_argv(window, prep.DEM_GSD_EXPECTED_M, sources, destination)


def ortho_argv(window, sources, destination):
    return prep.rgb_warp_argv(window, prep.RGB_GSD_EXPECTED_M, sources, destination)


def resolve_frozen_sources(files_root):
    """One extracted file per pinned basename; ambiguous or absent sources refuse."""
    disk = {}
    for dirpath, _dirnames, filenames in os.walk(files_root):
        for name in filenames:
            disk.setdefault(name, []).append(os.path.join(dirpath, name))
    resolved = {}
    for name in prep.ELEVATION_BASENAMES + prep.IMAGERY_BASENAMES:
        candidates = disk.get(name, [])
        if len(candidates) != 1:
            prep.fail_state(f"pinned source {name} matches {len(candidates)} files under "
                            f"{files_root}; refusing an ambiguous or absent source")
        resolved[name] = candidates[0]
    return ([resolved[n] for n in prep.ELEVATION_BASENAMES],
            [resolved[n] for n in prep.IMAGERY_BASENAMES])


def raw_source_record(path):
    return {"basename": os.path.basename(path), "bytes": os.path.getsize(path),
            "sha256": prep.sha256_file(path)}


def check_archive(path, expected_size):
    """The first archive part must be a regular non-symlink file at the pinned size.

    The 30 GB archive set is not rehashed here; per-member SHA-256 is recorded for the outputs.
    """
    if not path.endswith(".7z.001"):
        prep.fail_guard(f"archive {path} is not a 7z first part (.7z.001)")
    if not os.path.lexists(path):
        prep.fail_guard(f"archive {path} is absent")
    info = os.lstat(path)
    if os.path.islink(path) or not stat.S_ISREG(info.st_mode):
        prep.fail_guard(f"archive {path} is not a regular non-symlink file")
    if info.st_size != expected_size:
        prep.fail_state(f"archive {path} is {info.st_size} bytes, pinned {expected_size}")


def validate_extra_dem_basenames(names):
    """Extra DEM members: bare file names, no duplicates, none already in the DEM list."""
    checked = []
    taken = set(prep.ELEVATION_BASENAMES) | set(SOUTH_MNT_BASENAMES)
    for name in names or ():
        if not isinstance(name, str) or not name:
            prep.fail_guard(f"extra DEM basename {name!r} is not a non-empty string")
        if name in (".", "..") or "/" in name or "\\" in name or "\x00" in name \
                or os.path.basename(name) != name:
            prep.fail_guard(f"extra DEM basename {name!r} must be a bare file name")
        if name in taken:
            prep.fail_guard(f"extra DEM basename {name} duplicates a DEM source already listed")
        taken.add(name)
        checked.append(name)
    return tuple(checked)


def extract_south_mnt_members(out, run, archive=RGE_6957_ARCHIVE, archive_size=RGE_6957_ARCHIVE_SIZE,
                              extra_basenames=()):
    """One bounded `7z x -so <archive> <member>` per south tile, then per extra tile in argument
    order; each output written once. Same product and livraison as the six original MNT tiles.
    The archive is read only.
    """
    extras = validate_extra_dem_basenames(extra_basenames)
    check_archive(archive, archive_size)
    records = []
    for basename in tuple(SOUTH_MNT_BASENAMES) + extras:
        member = f"{RGE_MNT_MEMBER_DIR}/{basename}"
        argv = ["7z", "x", "-so", archive, member]
        result = run(argv, cap_bytes=MEMBER_CAP_BYTES)
        check_tool(result, f"7z x -so {basename}")
        data = result.stdout
        if not data or data[:4] not in TIFF_MAGICS:
            prep.fail_state(f"extracted {basename} is not a TIFF (size {len(data)})")
        rel = os.path.join(SOUTH_MNT_DIR_REL, basename)
        write_new(os.path.join(out, rel), data)
        records.append({
            "member": member,
            "archive": archive,
            "basename": basename,
            "role": "extra" if basename in extras else "south",
            "path": rel,
            "argv": argv,
            "bytes": len(data),
            "sha256": sha256_bytes(data),
            "product": "RGE ALTI 1 m MNT, same livraison as the original six tiles",
        })
    return records


def stage_rasters(out, run, files_root, superset, south_members, extra_basenames=(), grid=None):
    """DEM: the six frozen tiles, then the three south tiles, then each extra tile in argument
    order. Ortho: the two frozen JP2 tiles only. south_members must be the extracted paths.
    grid is the import grid used for the apron checks (the pinned grid when None)."""
    extras = validate_extra_dem_basenames(extra_basenames)
    expected_south = list(SOUTH_MNT_BASENAMES) + list(extras)
    elevation, imagery = resolve_frozen_sources(files_root)
    south = list(south_members)
    if [os.path.basename(p) for p in south] != expected_south:
        prep.fail_state(f"south DEM members must be exactly {expected_south}, "
                        f"got {[os.path.basename(p) for p in south]}")
    elevation = elevation + south
    expected_dem = len(prep.ELEVATION_BASENAMES) + len(expected_south)
    if len(elevation) != expected_dem or len(imagery) != 2:
        prep.fail_state(f"DEM must have {expected_dem} sources and ortho exactly two")
    grid = grid or original_grid()
    specs = (
        ("sedan-dem-32631", prep.DEM_GSD_EXPECTED_M, elevation, "Float32", DEM_REL, dem_argv,
         "IGN RGE ALTI derived DEM"),
        ("sedan-ortho-32631", prep.RGB_GSD_EXPECTED_M, imagery, "Byte", ORTHO_REL, ortho_argv,
         "IGN BD ORTHO derived imagery"),
    )
    records = []
    for source_id, gsd, sources, band_type, rel, argv_fn, label in specs:
        window = derived_window(superset, gsd)
        prep.assert_extent_covers_apron(window, grid, f"{source_id} derived window")
        destination = os.path.join(out, rel)
        if os.path.exists(destination):
            prep.fail_guard(f"refusing to overwrite {destination}")
        raw = [raw_source_record(path) for path in sources]
        argv = argv_fn(window, sources, destination)
        check_tool(run(argv), "gdalwarp")
        info_argv = prep.gdalinfo_argv(destination)
        info_run = run(info_argv)
        check_tool(info_run, "gdalinfo")
        header = prep.raster_header_info(prep.parse_gdalinfo_json(info_run, label), label,
                                         "32631")
        if header["band_type"] != band_type:
            prep.fail_state(f"{source_id} band type {header['band_type']} != {band_type}")
        if abs(header["geoTransform"][1] - gsd) > prep.GSD_EPSILON_M:
            prep.fail_state(f"{source_id} GSD {header['geoTransform'][1]} != {gsd}")
        extent = prep.actual_extent(header, label)
        if not (extent.x_min <= window.x_min + 1e-6 and extent.y_min <= window.y_min + 1e-6
                and extent.x_max >= window.x_max - 1e-6 and extent.y_max >= window.y_max - 1e-6):
            prep.fail_state(f"{source_id} post-write header does not cover the derived window")
        records.append({
            "id": source_id,
            "path": rel,
            "gsdM": gsd,
            "bandType": band_type,
            "argv": argv,
            "gdalinfoArgv": info_argv,
            "boundsUtm": window_bounds(window),
            "headerBoundsUtm": {"west": extent.x_min, "south": extent.y_min,
                                "east": extent.x_max, "north": extent.y_max},
            "width": header["width"],
            "height": header["height"],
            "bytes": os.path.getsize(destination),
            "outputSha256": prep.sha256_file(destination),
            "rawSources": raw,
            "coverage": "rederived from the frozen raw tiles over the superset",
        })
    return records


# ---------------------------------------------------------------------------
# WFS: bounded paging. CRS is per layer and recorded on every query.
# ---------------------------------------------------------------------------


def layer_crs(type_name):
    return WFS_LAYER_CRS.get(type_name, CRS_UTM)


def wfs_request_url(type_name, bbox, start_index, count, crs):
    if crs == CRS_WGS84:
        lonmin, latmin, lonmax, latmax = bbox
        bbox_param = f"{lonmin:.6f},{latmin:.6f},{lonmax:.6f},{latmax:.6f},{CRS_WGS84}"
    elif crs == CRS_UTM:
        west, south, east, north = bbox
        bbox_param = f"{west:.3f},{south:.3f},{east:.3f},{north:.3f},{CRS_UTM}"
    else:
        prep.fail_state(f"unsupported WFS CRS {crs!r}")
    params = [
        ("service", "WFS"),
        ("version", "2.0.0"),
        ("request", "GetFeature"),
        ("typeNames", type_name),
        ("outputFormat", "application/json"),
        ("srsName", crs),
        ("bbox", bbox_param),
        ("STARTINDEX", str(start_index)),
        ("COUNT", str(count)),
        ("SORTBY", "cleabs"),
    ]
    return f"{WFS_URL}?{urllib.parse.urlencode(params)}"


def fetch_paged(fetch, type_name, bbox, *, crs=None, page_size=WFS_PAGE_SIZE,
                page_cap=WFS_PAGE_CAP, feature_cap=WFS_FEATURE_CAP, expected_sha256=None):
    """Fetches every page of one WFS query. fetch(url) returns the raw response bytes.

    Fails on: page or feature cap breach, numberMatched changing between pages,
    numberReturned disagreeing with the features array, duplicate cleabs, an empty page
    before numberMatched, a page hash differing from expected_sha256, or byte caps.
    """
    crs = crs or layer_crs(type_name)
    pages, raw_pages, features, seen = [], [], [], set()
    matched = None
    start = 0
    total_bytes = 0
    while True:
        if len(pages) >= page_cap:
            prep.fail_worker(f"{type_name} exceeded page cap of {page_cap}")
        url = wfs_request_url(type_name, bbox, start, page_size, crs)
        raw = fetch(url)
        if not isinstance(raw, (bytes, bytearray)):
            prep.fail_worker(f"{type_name} fetch returned non-bytes")
        if len(raw) > WFS_RESPONSE_CAP_BYTES:
            prep.fail_worker(f"{type_name} response exceeded {WFS_RESPONSE_CAP_BYTES} bytes")
        total_bytes += len(raw)
        if total_bytes > WFS_TOTAL_CAP_BYTES:
            prep.fail_worker(f"{type_name} total bytes exceeded {WFS_TOTAL_CAP_BYTES}")
        digest = sha256_bytes(raw)
        index = len(pages)
        if expected_sha256 is not None and (index >= len(expected_sha256)
                                            or expected_sha256[index] != digest):
            prep.fail_state(f"{type_name} page {index} hash {digest} differs from the expected pin")
        try:
            body = json.loads(bytes(raw).decode("utf-8"))
        except (ValueError, UnicodeDecodeError) as error:
            prep.fail_worker(f"{type_name} page {index} is unparseable: {error}")
        page_features = body.get("features") if isinstance(body, dict) else None
        if not isinstance(page_features, list):
            prep.fail_worker(f"{type_name} page {index} has no features array")
        number_matched = body.get("numberMatched")
        number_returned = body.get("numberReturned")
        if not isinstance(number_matched, int) or isinstance(number_matched, bool) \
                or number_matched < 0:
            prep.fail_worker(f"{type_name} page {index} has no valid numberMatched")
        if matched is None:
            matched = number_matched
        elif number_matched != matched:
            prep.fail_state(f"{type_name} numberMatched changed from {matched} to "
                            f"{number_matched} at page {index}")
        if number_returned is not None and number_returned != len(page_features):
            prep.fail_state(f"{type_name} page {index} numberReturned {number_returned} != "
                            f"{len(page_features)} features")
        if len(page_features) > page_size:
            prep.fail_worker(f"{type_name} page {index} returned more than COUNT={page_size}")
        for feature in page_features:
            cleabs = (feature.get("properties") or {}).get("cleabs")
            if not isinstance(cleabs, str) or not cleabs:
                prep.fail_worker(f"{type_name} page {index} has a feature without cleabs")
            if cleabs in seen:
                prep.fail_state(f"{type_name} duplicate cleabs {cleabs}")
            seen.add(cleabs)
        features.extend(page_features)
        if len(features) > feature_cap:
            prep.fail_worker(f"{type_name} exceeded feature cap of {feature_cap}")
        pages.append({"pageIndex": index, "url": url, "crs": crs, "sha256": digest,
                      "bytes": len(raw), "numberMatched": number_matched,
                      "numberReturned": len(page_features)})
        raw_pages.append(bytes(raw))
        start += len(page_features)
        if start >= matched:
            break
        if not page_features:
            prep.fail_state(f"{type_name} returned an empty page before numberMatched {matched}")
    if len(features) != matched:
        prep.fail_state(f"{type_name} acquired {len(features)} features for numberMatched {matched}")
    return {"typeName": type_name, "crs": crs, "bbox": list(bbox),
            "numberMatched": matched, "featureCount": len(features), "features": features,
            "pages": pages, "rawPages": raw_pages}


def make_curl_fetch(run):
    def fetch(url):
        argv = ["curl", "-fsS", "--proto", "=https", "--max-time", str(TOOL_TIMEOUT_SECONDS),
                "-H", f"User-Agent: {WFS_USER_AGENT}", url]
        result = run(argv)
        check_tool(result, "WFS curl")
        return result.stdout
    return fetch


def superset_lonlat_bbox(run, superset):
    """WGS84 bbox of the superset (densified edges, one cs2cs batch, small fixed pad)."""
    points = []
    steps = WFS_CORNER_DENSIFY
    for i in range(steps + 1):
        t = i / steps
        x = superset.west + (superset.east - superset.west) * t
        y = superset.south + (superset.north - superset.south) * t
        points += [(x, superset.south), (x, superset.north), (superset.west, y), (superset.east, y)]
    lonlat = convert_utm_to_lonlat(run, points)
    lats = [p[0] for p in lonlat]
    lons = [p[1] for p in lonlat]
    return (min(lons) - WFS_BBOX_PAD_DEG, min(lats) - WFS_BBOX_PAD_DEG,
            max(lons) + WFS_BBOX_PAD_DEG, max(lats) + WFS_BBOX_PAD_DEG)


def convert_utm_to_lonlat(run, points_easting_northing):
    """Batched cs2cs EPSG:32631 -> EPSG:4326 (lat, lon out), one invocation."""
    if not points_easting_northing:
        prep.fail_state("empty cs2cs batch")
    stdin = "".join(f"{e!r} {n!r}\n" for e, n in points_easting_northing).encode("ascii")
    result = run(prep.cs2cs_argv(), input_bytes=stdin)
    check_tool(result, "cs2cs")
    converted = []
    for line in result.stdout.decode("utf-8", "replace").splitlines():
        if not line.strip():
            continue
        if "*" in line:
            prep.fail_guard(f"cs2cs failed to convert a point: {line.strip()!r}")
        fields = line.split()
        try:
            lat, lon = float(fields[0]), float(fields[1])
        except (IndexError, ValueError):
            prep.fail_guard(f"cs2cs output is not a lat/lon pair: {line.strip()!r}")
        if not (math.isfinite(lat) and math.isfinite(lon)):
            prep.fail_guard(f"cs2cs returned a non-finite coordinate: {line.strip()!r}")
        converted.append((lat, lon))
    if len(converted) != len(points_easting_northing):
        prep.fail_guard(f"cs2cs returned {len(converted)} points for "
                        f"{len(points_easting_northing)} inputs")
    return converted


# ---------------------------------------------------------------------------
# Buildings and roads: old precedence merge and the identity gate.
# ---------------------------------------------------------------------------


def coordinate_bbox(coordinates):
    xs, ys = [], []

    def walk(node):
        if isinstance(node, (list, tuple)) and node and isinstance(node[0], (int, float)):
            xs.append(node[0])
            ys.append(node[1])
        elif isinstance(node, (list, tuple)):
            for child in node:
                walk(child)

    walk(coordinates)
    if not xs:
        prep.fail_state("feature has no coordinates")
    return Rect(min(xs), min(ys), max(xs), max(ys))


def classify_against(bbox, rect):
    """'outside' (disjoint), 'inside' (wholly within), or 'straddling'."""
    if bbox.east < rect.west or bbox.west > rect.east or bbox.north < rect.south \
            or bbox.south > rect.north:
        return "outside"
    if bbox.west >= rect.west and bbox.east <= rect.east and bbox.south >= rect.south \
            and bbox.north <= rect.north:
        return "inside"
    return "straddling"


def feature_cleabs(feature):
    cleabs = (feature.get("properties") or {}).get("cleabs")
    if not isinstance(cleabs, str) or not cleabs:
        prep.fail_state("feature without cleabs in merge")
    return cleabs


def merge_old_precedence(old_features, new_features, old_rect, area_filter=None):
    """Old features (already filtered by the caller) keep precedence by cleabs.

    A new feature is added only when its ID is absent from the old set and its bbox is wholly
    outside old_rect. Inside or straddling features are counted and never added. The area
    filter applies to added features only.
    """
    old_ids = {feature_cleabs(f) for f in old_features}
    counts = {"oldFeatures": len(old_features), "newFeatures": len(new_features),
              "newIdsAlreadyInOld": 0, "newIdsInsideOldRect": 0,
              "newIdsStraddlingOldRect": 0, "newIdsOutsideAdded": 0,
              "newIdsOutsideRejectedByArea": 0}
    added = []
    for feature in new_features:
        cleabs = feature_cleabs(feature)
        if cleabs in old_ids:
            counts["newIdsAlreadyInOld"] += 1
            continue
        relation = classify_against(coordinate_bbox(feature["geometry"]["coordinates"]), old_rect)
        if relation == "inside":
            counts["newIdsInsideOldRect"] += 1
            continue
        if relation == "straddling":
            counts["newIdsStraddlingOldRect"] += 1
            continue
        if area_filter is not None and not area_filter(feature):
            counts["newIdsOutsideRejectedByArea"] += 1
            continue
        counts["newIdsOutsideAdded"] += 1
        added.append(feature)
    merged = sorted(list(old_features) + added, key=feature_cleabs)
    counts["mergedFeatures"] = len(merged)
    return merged, counts


AREA_EPSG = 32631


def building_area_filter(seams):
    """Exact footprint area: footprints.compute_feature_area on the same seams and EPSG as the
    frozen r2-03 run. A footprint is kept when its area is >= MIN_BUILDING_AREA_M2, matching
    footprints.run_stage (it drops only area < threshold)."""
    def keep(feature):
        geometry = feature.get("geometry", {})
        if geometry.get("type") != "MultiPolygon":
            prep.fail_state(f"building {feature_cleabs(feature)} is not a MultiPolygon")
        area = footprints.compute_feature_area(seams, geometry.get("coordinates", []), AREA_EPSG)
        return area >= MIN_BUILDING_AREA_M2
    return keep


def assert_old_only_identity(kind, old_kept, pinned_bytes, render):
    """Regenerating the old-ID-only KML through the same renderer must reproduce the pinned bytes."""
    rendered = render(old_kept)
    if isinstance(rendered, str):
        rendered = rendered.encode("utf-8")
    if rendered != pinned_bytes:
        first = next((i for i, (a, b) in enumerate(zip(rendered, pinned_bytes)) if a != b),
                     min(len(rendered), len(pinned_bytes)))
        prep.fail_state(f"{kind} old-ID-only KML does not reproduce the pinned bytes "
                        f"(rendered {len(rendered)} vs pinned {len(pinned_bytes)}; first "
                        f"difference at byte {first}); refusing to change old content")
    return {"kind": kind, "identity": True, "featureCount": len(old_kept),
            "bytes": len(pinned_bytes), "sha256": sha256_bytes(pinned_bytes)}


def load_pinned_pages(base_dir, pages_meta, name_for_index, expected_matched):
    features = []
    for meta in pages_meta:
        path = os.path.join(base_dir, name_for_index(meta["pageIndex"]))
        data = _read_bytes(path)
        if sha256_bytes(data) != meta["sha256"]:
            prep.fail_state(f"frozen page {path} hash differs from its pin")
        features.extend(json.loads(data.decode("utf-8"))["features"])
    if len(features) != expected_matched:
        prep.fail_state(f"frozen pages hold {len(features)} features, pinned {expected_matched}")
    return features


def load_old_buildings():
    provenance = json.loads(_read_bytes(
        os.path.join(R2_DIR, "provenance", "footprints-provenance.json")).decode("utf-8"))
    return load_pinned_pages(R2_DIR, provenance["pages"],
                             lambda i: f"provenance/pages/page-{i:04d}.json",
                             provenance["numberMatched"])


def load_old_roads():
    acquisition = json.loads(_read_bytes(
        os.path.join(R3_DIR, "provenance", "roads-receipt.json")).decode("utf-8"))["acquisition"]
    return load_pinned_pages(os.path.join(R3_DIR, "provenance"), acquisition["pages"],
                             lambda i: f"pages/page-{i:03d}.json", acquisition["featureCount"])


def stage_buildings(out, new_features, old_features=None, pinned_kml=None, seams=None):
    keep = building_area_filter(seams if seams is not None else footprints.get_seams())
    old_raw = old_features if old_features is not None else load_old_buildings()
    old_kept = [f for f in old_raw if keep(f)]
    pinned = pinned_kml if pinned_kml is not None else _read_bytes(PINNED_BUILDINGS_KML)
    identity = assert_old_only_identity(
        "buildings", old_kept, pinned,
        lambda feats: footprints.generate_buildings_kml(BUILDINGS_NAME, feats, BUILDINGS_ATTRIBUTES))
    merged, counts = merge_old_precedence(old_kept, new_features, OLD_BUILDINGS_RECT, area_filter=keep)
    kml = footprints.generate_buildings_kml(BUILDINGS_NAME, merged, BUILDINGS_ATTRIBUTES)
    write_new(os.path.join(out, BUILDINGS_REL), kml)
    counts["oldFeaturesRawBeforeFilter"] = len(old_raw)
    counts["oldFeaturesKept"] = len(old_kept)
    return {"path": BUILDINGS_REL, "sha256": sha256_bytes(kml), "bytes": len(kml),
            "crs": CRS_WGS84, "identity": identity, "merge": counts}


def stage_roads(out, new_features, old_features=None, pinned_kml=None):
    old_raw = old_features if old_features is not None else load_old_roads()
    pinned = pinned_kml if pinned_kml is not None else _read_bytes(PINNED_ROADS_KML)
    identity = assert_old_only_identity(
        "roads", old_raw, pinned, lambda feats: roads.features_to_kml(feats).encode("utf-8"))
    merged, counts = merge_old_precedence(old_raw, new_features, OLD_ROADS_RECT)
    kml = roads.features_to_kml(merged).encode("utf-8")
    write_new(os.path.join(out, ROADS_RAW_REL), kml)
    return {"path": ROADS_RAW_REL, "sha256": sha256_bytes(kml), "bytes": len(kml),
            "crs": CRS_WGS84, "identity": identity, "merge": counts}


# ---------------------------------------------------------------------------
# Vectors (sibling integration), trees, manifests, receipt, output hashes.
# ---------------------------------------------------------------------------


def resolve_vector_module(injected=None):
    """The sibling module is a real dependency. Absent module refuses before any write."""
    if injected is not None:
        return injected
    if importlib.util.find_spec(VECTOR_MODULE) is None:
        prep.fail_state(f"required module {VECTOR_MODULE}.py is absent; the WP1231 vector "
                        f"stage cannot run; no output was written")
    return importlib.import_module(VECTOR_MODULE)


def validate_vector_result(out, result):
    """The returned stages must name the expected paths and hash-bind each existing file."""
    if not isinstance(result, dict) or not isinstance(result.get("stages"), dict):
        prep.fail_state("stage_vectors must return a dict with a stages mapping")
    stages = result["stages"]
    missing = sorted(set(VECTOR_OUTPUTS) - set(stages))
    if missing:
        prep.fail_state(f"stage_vectors did not report stages: {missing}")
    for name, rel in VECTOR_OUTPUTS.items():
        record = stages[name]
        if record.get("path") != rel:
            prep.fail_state(f"stage {name} reported path {record.get('path')!r}, expected {rel!r}")
        path = os.path.join(out, rel)
        if not os.path.isfile(path) or os.path.getsize(path) == 0:
            prep.fail_state(f"stage {name} output {rel} is absent or empty")
        if prep.sha256_file(path) != record.get("sha256"):
            prep.fail_state(f"stage {name} sha256 does not match {rel}")
        if not isinstance(record.get("coverage"), str) or not record["coverage"]:
            prep.fail_state(f"stage {name} reports no coverage statement")
    return result


def stage_vectors(vectors, out, superset, wfs, run, *, osm_api=False, ortho_max_pixels=None):
    """Calls the sibling with the WFS layers, checking CRS per layer first.

    The default call form (osm_api=False, ortho_max_pixels=None) carries no keyword. OSM mode
    passes use_osm_api=True. An explicit pixel cap is passed through in either mode.
    """
    for type_name, result in wfs.items():
        expected = layer_crs(type_name)
        if result.get("crs") != expected:
            prep.fail_state(f"{type_name} was fetched as {result.get('crs')}, expected {expected}")
    if osm_api or ortho_max_pixels is not None:
        returned = vectors.stage_vectors(out, superset, wfs, run, use_osm_api=osm_api,
                                         ortho_max_pixels=ortho_max_pixels)
    else:
        returned = vectors.stage_vectors(out, superset, wfs, run)
    return validate_vector_result(out, returned)


def tree_argv(out):
    return [TREE_PYTHON, "-I", TREE_SCRIPT_REL, "--root", out, "--work",
            os.path.join(out, "tree-detection")]


def stage_trees(out, run):
    argv = tree_argv(out)
    result = run(argv, cwd=REPO_ROOT, timeout_seconds=TREE_TIMEOUT_SECONDS)
    if result.timed_out or result.returncode != 0:
        excerpt = (result.stderr or b"").decode("utf-8", "replace")[-500:]
        prep.fail_worker(f"tree detection failed (rc {result.returncode}): {excerpt}")
    kml = os.path.join(out, TREE_KML_REL)
    if not os.path.isfile(kml) or os.path.getsize(kml) == 0:
        prep.fail_worker(f"tree detection produced no KML at {TREE_KML_REL}")
    return {"argv": argv, "cwd": REPO_ROOT, "returnCode": 0, "path": TREE_KML_REL,
            "sha256": prep.sha256_file(kml), "bytes": os.path.getsize(kml)}


def label_suffix(buffer_m=DERIVATION_BUFFER_METERS, import_utm=None):
    """Default run: the WP1231 suffix unchanged. Custom run: states its own bounds and buffer."""
    if import_utm is None and buffer_m == DERIVATION_BUFFER_METERS:
        return LABEL_SUFFIX
    rect = selected_import_rect(import_utm)
    return (f"; WP1231 {buffer_m:g} m edge-extension superset over import extent EPSG:32631 "
            f"W={rect.west:.3f} S={rect.south:.3f} E={rect.east:.3f} N={rect.north:.3f}")


def build_widths_on_manifest(pinned, suffix=LABEL_SUFFIX):
    """The pinned manifest with the same rules, options, paths and control points; only
    each source label gains the superset suffix (the import extent label is unchanged)."""
    manifest = copy.deepcopy(pinned)
    sources = manifest.get("sources")
    if not isinstance(sources, list):
        prep.fail_state("pinned manifest has no sources list")
    ids = [source.get("id") for source in sources]
    missing = [source_id for source_id in REQUIRED_SOURCE_IDS if source_id not in ids]
    if missing:
        prep.fail_state(f"manifest is missing required sources: {missing}")
    for source in sources:
        path = source.get("path", "")
        if not isinstance(path, str) or os.path.isabs(path) or not path.startswith("prepared/"):
            prep.fail_state(f"source {source.get('id')} path is not a relative prepared/ path")
        if source.get("id") != "sedan-extent":
            source["label"] = f"{source['label']}{suffix}"
    return manifest


def verify_manifest_sources_present(out, manifest):
    for source in manifest["sources"]:
        path = os.path.join(out, source["path"])
        if not os.path.isfile(path) or os.path.getsize(path) == 0:
            prep.fail_state(f"manifest source {source['id']} is absent at {source['path']}")


def build_receipt(*, buffer_m, coverage, sources, merge, commands, vectors, trees,
                  fetch_receipt, extraction=None, import_extent=None):
    """Factual derivation record. Wall-clock values appear only under fetchReceipt."""
    receipt = {
        "schema": "sedan-edge-extension-derivation/1",
        "derivedBufferMeters": buffer_m,
        "coverage": coverage,
        "sources": sources,
        "merge": merge,
        "vectors": vectors,
        "trees": trees,
        "extraction": extraction or {},
        "commands": commands,
        "fetchReceipt": fetch_receipt,
    }
    if import_extent is not None:
        receipt["importExtent"] = import_extent
    return receipt


def write_output_manifest(out):
    files = {}
    for dirpath, _dirnames, filenames in os.walk(out):
        for name in filenames:
            full = os.path.join(dirpath, name)
            rel = os.path.relpath(full, out).replace(os.sep, "/")
            if rel != OUTPUT_MANIFEST_NAME:
                files[rel] = prep.sha256_file(full)
    manifest = {"files": dict(sorted(files.items())), "manifestExcludesItself": True}
    prep.write_bytes_atomic(os.path.join(out, OUTPUT_MANIFEST_NAME),
                            (json.dumps(manifest, indent=2) + "\n").encode("utf-8"))
    return manifest


def verify_output_manifest(out):
    listed = json.loads(_read_bytes(os.path.join(out, OUTPUT_MANIFEST_NAME)).decode("utf-8"))["files"]
    actual = set()
    for dirpath, _dirnames, filenames in os.walk(out):
        for name in filenames:
            rel = os.path.relpath(os.path.join(dirpath, name), out).replace(os.sep, "/")
            if rel != OUTPUT_MANIFEST_NAME:
                actual.add(rel)
    if set(listed) != actual:
        prep.fail_state(f"output manifest mismatch: missing {sorted(actual - set(listed))}, "
                        f"extra {sorted(set(listed) - actual)}")
    for rel, digest in listed.items():
        if prep.sha256_file(os.path.join(out, rel)) != digest:
            prep.fail_state(f"output manifest hash differs for {rel}")


# ---------------------------------------------------------------------------
# Plan, output guard, derivation extent, and entry points.
# ---------------------------------------------------------------------------


def refuse_non_empty_output(out):
    if os.path.lexists(out):
        if not os.path.isdir(out):
            prep.fail_guard(f"output path {out} exists and is not a directory")
        if os.listdir(out):
            prep.fail_guard(f"output directory {out} is not empty; refusing to overwrite")


def derivation_extent_kml(corners_lonlat):
    if len(corners_lonlat) != 4:
        prep.fail_state("derivation extent needs exactly four corners")
    ring = list(corners_lonlat) + [corners_lonlat[0]]
    coordinates = " ".join(f"{lon:.9f},{lat:.9f},0" for lat, lon in ring)
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        '<kml xmlns="http://www.opengis.net/kml/2.2">\n'
        '  <Document id="sedan-derivation">\n'
        '    <Placemark id="sedan-search-extent">\n'
        "      <name>Sedan edge-extension search extent (detectors only)</name>\n"
        "      <Polygon><outerBoundaryIs><LinearRing><coordinates>\n"
        f"        {coordinates}\n"
        "      </coordinates></LinearRing></outerBoundaryIs></Polygon>\n"
        "    </Placemark>\n"
        "  </Document>\n"
        "</kml>\n"
    ).encode("utf-8")


def validate_positive_int(value, name):
    if not isinstance(value, int) or isinstance(value, bool) or value <= 0:
        prep.fail_guard(f"{name} must be a positive integer, got {value!r}")
    return value


def parse_import_extent(text):
    """'W,S,E,N' in EPSG:32631 metres. Squareness is checked where the grid is built."""
    parts = [p.strip() for p in str(text).split(",")]
    if len(parts) != 4:
        prep.fail_guard(f"--import-extent-utm expects W,S,E,N, got {text!r}")
    try:
        west, south, east, north = (float(p) for p in parts)
    except ValueError:
        prep.fail_guard(f"--import-extent-utm values must be numbers, got {text!r}")
    rect = Rect(west, south, east, north)
    square_import_size(rect)
    return rect


def validate_options(*, import_utm, derivation_buffer_m, osm_api, wfs_page_cap,
                     wfs_feature_cap, extra_dem_basenames, ortho_max_pixels=None):
    """Shared option checks for plan and prepare. Returns the normalised option set."""
    if import_utm is not None:
        square_import_size(import_utm)
    if not isinstance(osm_api, bool):
        prep.fail_guard("osm_api must be a boolean")
    return {
        "import_utm": import_utm,
        "derivation_buffer_m": derivation_buffer_m,
        "osm_api": osm_api,
        "wfs_page_cap": validate_positive_int(wfs_page_cap, "wfs page cap"),
        "wfs_feature_cap": validate_positive_int(wfs_feature_cap, "wfs feature cap"),
        "extra_dem_basenames": validate_extra_dem_basenames(extra_dem_basenames),
        "ortho_max_pixels": (None if ortho_max_pixels is None
                             else validate_positive_int(ortho_max_pixels, "ortho max pixels")),
    }


def dem_source_basenames(extra_basenames=()):
    return (list(prep.ELEVATION_BASENAMES) + list(SOUTH_MNT_BASENAMES)
            + list(validate_extra_dem_basenames(extra_basenames)))


def build_plan(files_root, out="<out>", *, import_utm=None,
               derivation_buffer_m=DERIVATION_BUFFER_METERS, osm_api=False,
               wfs_page_cap=WFS_PAGE_CAP, wfs_feature_cap=WFS_FEATURE_CAP,
               extra_dem_basenames=(), ortho_max_pixels=None):
    """Read-only: no reads from the frozen roots beyond the pinned manifest, no processes."""
    options = validate_options(import_utm=import_utm, derivation_buffer_m=derivation_buffer_m,
                               osm_api=osm_api, wfs_page_cap=wfs_page_cap,
                               wfs_feature_cap=wfs_feature_cap,
                               extra_dem_basenames=extra_dem_basenames,
                               ortho_max_pixels=ortho_max_pixels)
    rect = selected_import_rect(import_utm)
    coverage = coverage_math(derivation_buffer_m, import_utm)
    superset = derived_superset(derivation_buffer_m, import_utm)
    grid = original_grid(import_utm)
    return {
        "derivedBufferMeters": derivation_buffer_m,
        "importExtentSource": "custom" if import_utm is not None else "pinned",
        "importExtentUtm": _rect_dict(rect),
        "importSizeM": grid["aoi_size_m"],
        "importBaseIntervals": grid["n_chunks"] * prep.CHUNK_SAMPLE_INTERVALS,
        "originalBoundsUtm": _rect_dict(rect),
        "supersetBoundsUtm": _rect_dict(superset),
        "coverage": coverage,
        "frozenFilesRoot": files_root,
        "expectedElevationBasenames": list(prep.ELEVATION_BASENAMES),
        "expectedImageryBasenames": list(prep.IMAGERY_BASENAMES),
        "demSourceBasenames": dem_source_basenames(options["extra_dem_basenames"]),
        "extraDemBasenames": list(options["extra_dem_basenames"]),
        "demWindowUtm": window_bounds(derived_window(superset, prep.DEM_GSD_EXPECTED_M)),
        "orthoWindowUtm": window_bounds(derived_window(superset, prep.RGB_GSD_EXPECTED_M)),
        "wfsLayers": {name: layer_crs(name) for name in WFS_TYPES},
        "wfsCaps": {"pageCap": options["wfs_page_cap"], "featureCap": options["wfs_feature_cap"]},
        "orthoMaxPixels": options["ortho_max_pixels"],
        "requiredModules": {
            "vectors": f"{VECTOR_MODULE}.{VECTOR_FUNCTION}",
            "vectorsUseOsmApi": options["osm_api"],
            "vectorModuleAvailable": importlib.util.find_spec(VECTOR_MODULE) is not None,
            "trees": TREE_SCRIPT_REL,
            "treeScriptAvailable": os.path.isfile(os.path.join(REPO_ROOT, TREE_SCRIPT_REL)),
        },
        "outputDirectory": out,
    }


def prepare(out, *, run=run_external, files_root=FROZEN_FILES_ROOT, vector_module=None,
            inputs=None, import_utm=None, derivation_buffer_m=DERIVATION_BUFFER_METERS,
            osm_api=False, wfs_page_cap=WFS_PAGE_CAP, wfs_feature_cap=WFS_FEATURE_CAP,
            extra_dem_basenames=(), ortho_max_pixels=None):
    """Derivation. Preflight (options, output guard, vector module, archive) runs before any write.

    import_utm=None keeps the pinned 1100 m import extent: its KML is copied byte-for-byte and
    hash-checked. A square (W, S, E, N) rectangle is converted from its four UTM corners
    instead. The derivation superset is the import extent plus derivation_buffer_m per side.

    inputs may override the frozen references for tests: extentKml, oldBuildings,
    oldRoads, pinnedBuildingsKml, pinnedRoadsKml, pinnedWidthsOn (bytes or None for the
    frozen files). Production runs pass none.
    """
    inputs = inputs or {}
    options = validate_options(import_utm=import_utm, derivation_buffer_m=derivation_buffer_m,
                               osm_api=osm_api, wfs_page_cap=wfs_page_cap,
                               wfs_feature_cap=wfs_feature_cap,
                               extra_dem_basenames=extra_dem_basenames,
                               ortho_max_pixels=ortho_max_pixels)
    extras = options["extra_dem_basenames"]
    buffer_m = derivation_buffer_m
    refuse_non_empty_output(out)
    vectors = resolve_vector_module(vector_module)
    coverage = coverage_math(buffer_m, import_utm)
    superset = derived_superset(buffer_m, import_utm)
    grid = original_grid(import_utm)
    rect = selected_import_rect(import_utm)
    import_corners = [(rect.west, rect.south), (rect.east, rect.south),
                      (rect.east, rect.north), (rect.west, rect.north)]
    if import_utm is None:
        extent_kml = inputs.get("extentKml") or _read_bytes(PINNED_EXTENT_KML)
        if inputs.get("extentKml") is None and sha256_bytes(extent_kml) != PINNED_EXTENT_SHA256:
            prep.fail_state("pinned import extent sedan-extent.kml differs from its pin")
    else:
        extent_kml = prep.extent_kml_bytes(convert_utm_to_lonlat(run, import_corners))
    widths_bytes = inputs.get("pinnedWidthsOn") or _read_bytes(PINNED_WIDTHS_ON)
    archive = inputs.get("rgeAltiArchive", RGE_6957_ARCHIVE)
    archive_size = inputs.get("rgeAltiArchiveSize", RGE_6957_ARCHIVE_SIZE)
    check_archive(archive, archive_size)
    os.makedirs(out, exist_ok=True)
    write_new(os.path.join(out, EXTENT_REL), extent_kml)
    corners = [(superset.west, superset.south), (superset.east, superset.south),
               (superset.east, superset.north), (superset.west, superset.north)]
    write_new(os.path.join(out, SEARCH_EXTENT_REL),
              derivation_extent_kml(convert_utm_to_lonlat(run, corners)))
    south = extract_south_mnt_members(out, run, archive=archive, archive_size=archive_size,
                                      extra_basenames=extras)
    south_paths = [os.path.join(out, r["path"]) for r in south]
    rasters = stage_rasters(out, run, files_root, superset, south_paths,
                            extra_basenames=extras, grid=grid)
    lonlat_bbox = superset_lonlat_bbox(run, superset)
    fetch = make_curl_fetch(run)
    wfs = {}
    for type_name in WFS_TYPES:
        crs = layer_crs(type_name)
        bbox = lonlat_bbox if crs == CRS_WGS84 else tuple(superset)
        result = fetch_paged(fetch, type_name, bbox, crs=crs,
                             page_cap=options["wfs_page_cap"],
                             feature_cap=options["wfs_feature_cap"])
        slug = type_name.split(":", 1)[1]
        raw_paths = []
        for index, raw in enumerate(result.pop("rawPages")):
            rel = f"raw/wfs/{slug}/page-{index:04d}.json"
            write_new(os.path.join(out, rel), raw)
            raw_paths.append(rel)
        result["rawPagePaths"] = raw_paths
        wfs[type_name] = result
    buildings = stage_buildings(out, wfs[BUILDINGS_TYPE]["features"],
                                old_features=inputs.get("oldBuildings"),
                                pinned_kml=inputs.get("pinnedBuildingsKml"),
                                seams=inputs.get("seams"))
    roads_stage = stage_roads(out, wfs[ROADS_TYPE]["features"],
                              old_features=inputs.get("oldRoads"),
                              pinned_kml=inputs.get("pinnedRoadsKml"))
    vector_result = stage_vectors(vectors, out, superset, wfs, run, osm_api=options["osm_api"],
                                  ortho_max_pixels=options["ortho_max_pixels"])
    tree = stage_trees(out, run)
    manifest = build_widths_on_manifest(json.loads(widths_bytes.decode("utf-8")),
                                        suffix=label_suffix(buffer_m, import_utm))
    verify_manifest_sources_present(out, manifest)
    write_new(os.path.join(out, WIDTHS_ON_NAME),
              (json.dumps(manifest, indent=2) + "\n").encode("utf-8"))
    receipt = build_receipt(
        buffer_m=buffer_m, coverage=coverage, sources=rasters,
        merge={"buildings": buildings["merge"], "roads": roads_stage["merge"]},
        vectors=vector_result, trees=tree,
        import_extent={"source": "custom" if import_utm is not None else "pinned",
                       "utm": _rect_dict(rect),
                       "sizeM": grid["aoi_size_m"],
                       "extentKml": ("cs2cs conversion of the four UTM corners"
                                     if import_utm is not None
                                     else "pinned prepared/sedan-extent.kml bytes, sha256 verified")},
        extraction={"rgeAltiArchive": {"path": archive, "pinnedBytes": archive_size,
                                       "regularNonSymlink": True},
                    "southMnt": south,
                    "demSourceBasenames": dem_source_basenames(extras),
                    "extraDemBasenames": list(extras),
                    "wfsCaps": {"pageCap": options["wfs_page_cap"],
                                "featureCap": options["wfs_feature_cap"]},
                    "vectorsUseOsmApi": options["osm_api"],
                    **({"orthoMaxPixels": options["ortho_max_pixels"]}
                       if options["ortho_max_pixels"] is not None else {}),
                    "note": ("same RGE ALTI product and livraison as the six original MNT "
                             f"tiles; newly extracted members needed for the {buffer_m:g} m "
                             "south buffer")},
        commands=[["7z", "x", "-so", archive, r["member"]] for r in south]
        + [r["argv"] for r in rasters] + [tree["argv"]],
        fetch_receipt={"acquiredAt": now_iso(),
                       "wfs": {k: {"crs": v["crs"], "bbox": v["bbox"],
                                   "numberMatched": v["numberMatched"],
                                   "featureCount": v["featureCount"], "pages": v["pages"],
                                   "rawPagePaths": v["rawPagePaths"]}
                               for k, v in wfs.items()}})
    write_new(os.path.join(out, DERIVATION_RECEIPT_REL),
              (json.dumps(receipt, indent=2) + "\n").encode("utf-8"))
    write_output_manifest(out)
    verify_output_manifest(out)
    return {"output": out, "manifest": WIDTHS_ON_NAME}


def build_parser():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--out", required=True, help="new empty output directory")
    parser.add_argument("--files-root", default=FROZEN_FILES_ROOT,
                        help="frozen extracted IGN files directory (read only)")
    parser.add_argument("--plan", action="store_true",
                        help="print the read-only plan and exit without writes or processes")
    parser.add_argument("--import-extent-utm", default=None, metavar="W,S,E,N",
                        help="square import extent in EPSG:32631 metres (default: pinned extent)")
    parser.add_argument("--derivation-buffer-m", type=float, default=DERIVATION_BUFFER_METERS,
                        help="derivation buffer per side in metres (default 500)")
    parser.add_argument("--osm-api", action="store_true",
                        help="ask the vector stage for the OSM API path (default off)")
    parser.add_argument("--wfs-page-cap", type=int, default=WFS_PAGE_CAP,
                        help="maximum WFS pages per query (default 10)")
    parser.add_argument("--wfs-feature-cap", type=int, default=WFS_FEATURE_CAP,
                        help="maximum WFS features per query (default 20000)")
    parser.add_argument("--ortho-max-pixels", type=int, default=None, metavar="N",
                        help="trusted-ortho pixel limit passed to the vector stage (default: none)")
    parser.add_argument("--extra-dem-basename", action="append", default=[], metavar="NAME",
                        dest="extra_dem_basenames",
                        help="extra RGE ALTI member basename to extract and add to the DEM "
                             "(repeatable, argument order)")
    return parser


def options_from_args(args):
    import_utm = None if args.import_extent_utm is None else parse_import_extent(args.import_extent_utm)
    return validate_options(import_utm=import_utm,
                            derivation_buffer_m=args.derivation_buffer_m,
                            osm_api=args.osm_api,
                            wfs_page_cap=args.wfs_page_cap,
                            wfs_feature_cap=args.wfs_feature_cap,
                            extra_dem_basenames=args.extra_dem_basenames,
                            ortho_max_pixels=args.ortho_max_pixels)


def main(argv=None):
    args = build_parser().parse_args(argv)
    try:
        options = options_from_args(args)
        if args.plan:
            print(json.dumps(build_plan(
                args.files_root, args.out, import_utm=options["import_utm"],
                derivation_buffer_m=options["derivation_buffer_m"], osm_api=options["osm_api"],
                wfs_page_cap=options["wfs_page_cap"], wfs_feature_cap=options["wfs_feature_cap"],
                extra_dem_basenames=options["extra_dem_basenames"],
                ortho_max_pixels=options["ortho_max_pixels"]), indent=2))
            return prep.EXIT_OK
        prepare(args.out, files_root=args.files_root, import_utm=options["import_utm"],
                derivation_buffer_m=options["derivation_buffer_m"], osm_api=options["osm_api"],
                wfs_page_cap=options["wfs_page_cap"], wfs_feature_cap=options["wfs_feature_cap"],
                extra_dem_basenames=options["extra_dem_basenames"],
                ortho_max_pixels=options["ortho_max_pixels"])
        return prep.EXIT_OK
    except prep.Failure as error:
        print(f"error: {error.message}", file=sys.stderr)
        return error.code


if __name__ == "__main__":
    sys.exit(main())
