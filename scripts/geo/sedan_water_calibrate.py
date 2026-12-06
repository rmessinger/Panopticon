#!/usr/bin/env python3
"""Bounded Sedan water-level calibration from frozen LiDAR class-9 points."""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import urllib.parse
import urllib.request
import shutil

FROZEN = Path("/mnt/pit2/panopticon/geo-proof/sedan")
LAZ_DIR = FROZEN / "lidarhd/NUALHD_1-0__LAZ_LAMB93_OD_2026-04-29"
MANIFEST = FROZEN / "freeze/lidar-integrity-manifest.json"
TILES = ("LHD_FXX_0839_6958_PTS_LAMB93_IGN69.copc.laz",
         "LHD_FXX_0840_6958_PTS_LAMB93_IGN69.copc.laz")
WFS = "https://data.geopf.fr/wfs/ows"
AOI = (639841.9969767919, 640941.9969767919, 5506768.178955606, 5507868.178955606)
HUBEAU = "https://hubeau.eaufrance.fr/api/v2/hydrometrie"
GAUGE_URL = HUBEAU + "/obs_elab?" + urllib.parse.urlencode({
    "format": "json", "code_entite": "B502001001", "grandeur_hydro_elab": "HIXnJ",
    "date_debut_obs_elab": "2024-11-30", "date_fin_obs_elab": "2024-11-30", "size": 10})
STATION_URL = HUBEAU + "/referentiel/stations?" + urllib.parse.urlencode({
    "format": "json", "code_station": "B502001001", "size": 1})
REACHES = (("south", None, 5506925), ("weir", 5506925, 5507050),
           ("central", 5507050, 5507325), ("lower", 5507325, 5507500),
           ("north", 5507500, None))
NATURAL = ("SURF_EAU0000000026821991", "SURF_EAU0000000026821831",
           "SURF_EAU0000000026821990", "SURF_EAU0000000026821985")
EXCLUDED = "SURF_EAU0000002007232431"
LIDAR_METADATA_LAYER = "IGNF_LIDAR-HD_METADONNEE:metadata"
WATER_BBOX = (639800, 5506700, 641000, 5507950)
WATER_BBOX_CRS = "EPSG:32631"


def fail(message):
    raise ValueError(message)


def sha(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def summarize(values):
    import numpy as np
    a = np.asarray(values, dtype=np.float64)
    if a.size == 0 or not np.isfinite(a).all():
        fail("statistics require non-empty finite values")
    med = float(np.median(a))
    return {"n": int(a.size), "min": float(np.min(a)), "p05": float(np.percentile(a, 5)),
            "median": med, "mad": float(np.median(np.abs(a - med))), "mean": float(np.mean(a)),
            "p95": float(np.percentile(a, 95)), "max": float(np.max(a))}


def select_hydro(features):
    by_id = {}
    excluded_seen = False
    for feature in features:
        props = feature.get("properties", {})
        cleab = props.get("cleabs")
        if cleab == EXCLUDED:
            if excluded_seen:
                fail(f"duplicate excluded Retenue feature: {cleab}")
            excluded_seen = True
            continue
        if cleab not in NATURAL:
            fail(f"unexpected water candidate: {cleab}")
        if cleab in by_id:
            fail(f"duplicate natural water candidate: {cleab}")
        by_id[cleab] = feature
    missing = set(NATURAL) - set(by_id)
    if missing:
        fail(f"missing natural water candidates: {sorted(missing)}")
    return [by_id[cleab] for cleab in NATURAL]


def transform_points(xs, ys):
    text = "".join(f"{x:.8f} {y:.8f}\n" for x, y in zip(xs, ys))
    p = subprocess.run(["/usr/bin/cs2cs", "-f", "%.6f", "EPSG:2154", "EPSG:32631"],
                       input=text, capture_output=True, text=True, check=True)
    result = []
    for line in p.stdout.splitlines():
        fields = line.split()
        if len(fields) < 2:
            fail("cs2cs returned malformed coordinate")
        result.append((float(fields[0]), float(fields[1])))
    return result


def wfs_url(type_name, bbox, srs="EPSG:2154", filter_text=None):
    params = [("service", "WFS"), ("version", "2.0.0"), ("request", "GetFeature"),
              ("typeNames", type_name), ("outputFormat", "application/json"), ("srsName", srs),
              ("bbox", ",".join(map(str, (*bbox, srs))))]
    if filter_text:
        params.append(("CQL_FILTER", filter_text))
    return WFS + "?" + urllib.parse.urlencode(params)


def water_wfs_url(type_name):
    return wfs_url(type_name, WATER_BBOX, WATER_BBOX_CRS)


def lidar_metadata_url():
    return wfs_url(LIDAR_METADATA_LAYER, (839000, 6957000, 841000, 6958000), "EPSG:2154")


def provider_json(raw, label):
    try:
        result = json.loads(raw)
    except (ValueError, UnicodeDecodeError) as exc:
        fail(f"malformed provider payload for {label}: {exc}")
    if not isinstance(result, dict) or not isinstance(result.get("features", result.get("data")), list):
        fail(f"malformed provider payload for {label}: expected feature/data array")
    return result


def fetch(url):
    req = urllib.request.Request(url, headers={"User-Agent": "Panopticon-Sedan-water-calibration/1.0"})
    try:
        with urllib.request.urlopen(req, timeout=180) as response:
            return response.read()
    except urllib.error.HTTPError as exc:
        snippet = exc.read(1000).decode("utf-8", "replace")
        raise RuntimeError(f"HTTP {exc.code} for {url}: {snippet}") from exc
    except Exception as exc:
        raise RuntimeError(f"request failed for {url}: {exc}") from exc


def verify_lineage(raw, tile):
    obj = provider_json(raw, f"LiDAR metadata {tile}") if isinstance(raw, bytes) else raw
    if isinstance(obj, dict) and "features" in obj:
        features = obj["features"]
        coord = tile.removeprefix("LHD_FXX_").removesuffix("_PTS_LAMB93_IGN69.copc.laz").replace("_", "-")
        obj = next((f.get("properties", {}) for f in features if
                    f.get("properties", {}).get("coordonnees_nw") == coord), None)
    if not isinstance(obj, dict):
        fail(f"provider metadata missing for {tile}")
    expected = {"code_mission": "24LHDOD", "systeme_altimetrique": "IGN69",
                "procede_classement": "IGN_AUTO_V5"}
    for key, value in expected.items():
        if obj.get(key) != value:
            fail(f"{tile}: provider lineage mismatch for {key}")
    for key in ("date_debut_acquisition", "date_fin_acquisition"):
        if str(obj.get(key, "")).removesuffix("Z") != "2024-11-30":
            fail(f"{tile}: provider acquisition date mismatch")
    return obj


def hash_matches(path, expected):
    return sha(path) == expected


def require_reaches(per, minimum=1000):
    sparse = {name: len(values) for name, values in per.items() if len(values) < minimum}
    if sparse:
        fail(f"reach point-count minimum failed: {sparse}")


def require_gauge_agreement(north_median, gauge_absolute, tolerance=.05):
    if abs(north_median - gauge_absolute) > tolerance:
        fail("north LiDAR median does not agree with same-day gauge within 0.05 m")


def check_root(out):
    if Path(out).exists():
        fail(f"refusing existing output root: {out}")


def gauge_measurement(station_payload, observation_payload):
    station = provider_json(station_payload, "Hub'eau station")["data"]
    observations = provider_json(observation_payload, "Hub'eau observation")["data"]
    if len(station) != 1 or not observations:
        fail("Hub'eau response lacks the requested station or observation")
    zero = station[0].get("altitude_ref_alti_station")
    observation = next((o for o in observations if o.get("grandeur_hydro_elab") == "HIXnJ"), None)
    if observation is None:
        fail("Hub'eau response lacks HIXnJ observation")
    level_mm = observation.get("resultat_obs_elab")
    if zero is None or level_mm is None:
        fail("Hub'eau station/observation is missing elevation fields")
    absolute = float(zero) + float(level_mm) / 1000
    return {"station": station[0], "observation": observation, "zero_m": float(zero),
            "level_mm": float(level_mm), "absolute_m": absolute}


def clip_hydro(features):
    """Use system GDAL/OGR for deterministic AOI clipping and exact metric areas."""
    code = r'''
import json, sys
from osgeo import ogr, osr
payload=json.load(sys.stdin)
source=osr.SpatialReference(); source.ImportFromEPSG(32631)
clip=ogr.CreateGeometryFromJson(json.dumps({"type":"Polygon","coordinates":[[[639841.9969767919,5506768.178955606],[640941.9969767919,5506768.178955606],[640941.9969767919,5507868.178955606],[639841.9969767919,5507868.178955606],[639841.9969767919,5506768.178955606]]]}))
output=[]
for feature in payload:
    geom=ogr.CreateGeometryFromJson(json.dumps(feature["geometry"]))
    if geom is None: raise RuntimeError("invalid source geometry")
    source_area=geom.GetArea()
    clipped=geom.Intersection(clip)
    if clipped is None: raise RuntimeError("geometry intersection failed")
    rings=[]; parts=[]
    def walk(g):
        if g.GetGeometryName().upper() in ("POLYGON","TRIANGLE"):
            rings.append(max(0,g.GetGeometryCount()-1))
            parts.append(g.GetArea())
        else:
            for i in range(g.GetGeometryCount()): walk(g.GetGeometryRef(i))
    if not clipped.IsEmpty(): walk(clipped)
    output.append({"cleabs":feature["properties"]["cleabs"],"sourceAreaM2":source_area,
                   "clippedAreaM2":clipped.GetArea(),"parts":len(parts),"holes":sum(rings)})
json.dump(output,sys.stdout)
'''
    payload = [{"geometry": f["geometry"], "properties": f["properties"]} for f in features]
    proc = subprocess.run(["/usr/bin/python3", "-c", code], input=json.dumps(payload),
                          text=True, capture_output=True, check=True)
    return json.loads(proc.stdout)


def tile_points(path, numpy, laspy):
    with laspy.open(path) as reader:
        for chunk in reader.chunk_iterator(points_per_iteration=500_000):
            keep = numpy.asarray(chunk.classification) == 9
            if not numpy.any(keep):
                continue
            x, y, z = (numpy.asarray(getattr(chunk, axis), dtype=numpy.float64)[keep]
                       for axis in ("x", "y", "z"))
            inside = ((x >= 839974.454092014) & (x <= 841076.702241943) &
                      (y >= 6957065.37541426) & (y <= 6958167.62355853))
            if numpy.any(inside):
                yield x[inside], y[inside], z[inside]


def calibrate(out):
    out = Path(out)
    check_root(out)
    manifest = json.loads(MANIFEST.read_text())
    tiles = []
    for name in TILES:
        entry = manifest.get(name)
        if not entry:
            fail(f"frozen manifest lacks {name}")
        path = FROZEN / entry["rel_path"]
        if not hash_matches(path, entry["sha256"]):
            fail(f"frozen tile hash mismatch: {path}")
        tiles.append({"name": name, "path": str(path), "sha256": entry["sha256"]})
    out.mkdir(parents=True)
    try:
        import laspy
        import numpy as np
        rawdir = out / "raw"
        rawdir.mkdir()
        lineage = {}
        for tile, coord in zip(TILES, ("0839-6958", "0840-6958")):
            url = lidar_metadata_url()
            data = fetch(url)
            lineage_path = rawdir / f"lidar-lineage-{coord}.json"
            lineage_path.write_bytes(data)
            lineage[tile] = {"url": url, "retrievedAt": dt.datetime.now().astimezone().isoformat(),
                             "file": f"raw/{lineage_path.name}",
                             "sha256": hashlib.sha256(data).hexdigest(),
                             "metadata": verify_lineage(data, tile)}
        per = {name: [] for name, _, _ in REACHES}
        for tile in tiles:
            for xs, ys, zs in tile_points(tile["path"], np, laspy):
                points = transform_points(xs, ys)
                for (e, n), z in zip(points, zs):
                    if AOI[0] <= e <= AOI[1] and AOI[2] <= n <= AOI[3]:
                        for name, lo, hi in REACHES:
                            if (lo is None or n >= lo) and (hi is None or n < hi):
                                per[name].append(float(z))
                                break
        results = {}
        require_reaches(per)
        for name, values in per.items():
            stats = summarize(values)
            results[name] = stats
        # Acquire and preserve the raw same-day gauge and BD TOPO source payloads.
        raw_sources = {}
        urls = {"gauge-observation": GAUGE_URL, "gauge-station": STATION_URL}
        for label, type_name in (("water-surfaces", "BDTOPO_V3:surface_hydrographique"),
                                 ("water-lines", "BDTOPO_V3:construction_lineaire")):
            urls[label] = water_wfs_url(type_name)
        for label, url in urls.items():
            data = fetch(url)
            filename = f"{label}.json"
            (rawdir / filename).write_bytes(data)
            raw_sources[label] = {"url": url, "file": f"raw/{filename}",
                                  "sha256": hashlib.sha256(data).hexdigest(),
                                  "retrievedAt": dt.datetime.now().astimezone().isoformat()}
        surfaces = provider_json((rawdir / "water-surfaces.json").read_bytes(), "BD TOPO water surfaces")
        selected = select_hydro(surfaces["features"])
        hydro_areas = clip_hydro(selected)
        station = provider_json((rawdir / "gauge-station.json").read_bytes(), "Hub'eau station")
        observation = provider_json((rawdir / "gauge-observation.json").read_bytes(), "Hub'eau observation")
        gauge = gauge_measurement(json.dumps(station).encode(), json.dumps(observation).encode())
        for stats in results.values():
            stats["residual"] = {key: float(stats[key] - gauge["absolute_m"])
                                 for key in ("median", "p05", "p95", "mean")}
        require_gauge_agreement(results["north"]["median"], gauge["absolute_m"])
        hydro = {"naturalFlowCandidateCleabs": list(NATURAL), "excludedRetenueCleab": EXCLUDED,
                 "matchedCandidates": [f["properties"]["cleabs"] for f in selected],
                 "aoiClippedAreasAndHoles": hydro_areas,
                 "directSurfaceToMeuseAttributeLinks": False,
                 "weirConstructionLine": "CONSLINE0000000026835668",
                 "namedMeuseCenterlines": True,
                 "endpointElevationsArePoolLevels": False}
        calibration = {
            "proof": "r5-g6-meuse-water-v1",
            "method": "Class-9 LiDAR point medians by Sedan-specific UTM northing bands",
            "crs": "EPSG:32631", "verticalDatum": "IGN69", "waterClass": 9,
            "aoiUtmBounds": AOI, "minimumPointsPerReach": 1000, "reaches": results,
            "gaugeCrossCheck": {"station": "B502001001", "parameter": "HIXnJ",
                                "date": "2024-11-30", **gauge,
                                "sandreCode": gauge["station"].get("code_systeme_alti_site"),
                                "sandreDatum": "IGN 1969",
                                "northResidualMeters": results["north"]["median"] - gauge["absolute_m"]},
            "classificationUncertainty": "IGN_AUTO_V5 automatic classification; class-9 points may contain misclassified returns.",
            "dateMismatch": "LiDAR acquisition 2024-11-30; comparison orthophoto is 2022 and is not contemporaneous.",
            "providerLineage": lineage, "frozenTiles": tiles, "hydroConnectivity": hydro,
            "licence": "Licence Ouverte 2.0"}
        (out / "calibration.json").write_text(json.dumps(calibration, indent=2) + "\n")
        sources = {"retrievedAt": dt.datetime.now().astimezone().isoformat(),
                   "licence": "Licence Ouverte 2.0", "sources": raw_sources,
                   "providerMetadata": lineage, "hydroConnectivity": hydro}
        (out / "sources.json").write_text(json.dumps(sources, indent=2) + "\n")
        hashes = {str(p.relative_to(out)): sha(p) for p in sorted(out.rglob("*")) if p.is_file()}
        (out / "output-manifest.json").write_text(json.dumps(
            {"files": hashes, "manifestExcludesItself": True}, indent=2) + "\n")
        print_levels(results)
        print("hydro areas/holes: " + json.dumps(hydro_areas, separators=(",", ":")))
    except Exception:
        # A failed run is not a publishable proof.
        import shutil
        shutil.rmtree(out, ignore_errors=True)
        raise


def print_levels(results):
    for name, _lo, _hi in REACHES:
        r = results[name]
        print(f"{name}: level={r['median']:.3f} m n={r['n']} residual={r['residual']}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", required=True)
    args = parser.parse_args()
    try:
        calibrate(args.out)
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
