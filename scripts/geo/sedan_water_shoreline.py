#!/usr/bin/env python3
"""Supervised, explicitly non-survey shoreline comparison for Sedan."""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

# The prescribed venv supplies laspy/numpy; system scipy is intentionally reused.
LOCAL_PYTHON = Path.home() / ".local/lib/python3.14/site-packages"
if LOCAL_PYTHON.exists():
    sys.path.insert(0, str(LOCAL_PYTHON))
SYSTEM_PYTHON = Path("/usr/lib/python3/dist-packages")
if SYSTEM_PYTHON.exists():
    sys.path.insert(0, str(SYSTEM_PYTHON))
import numpy as np
from scipy import ndimage

V1 = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v1")
FROZEN = Path("/mnt/pit2/panopticon/geo-proof/sedan")
ORTHO = Path("/mnt/pit2/panopticon/geo-proof/sedan/prepared/sedan-ortho-32631.tif")
ORTHO_SHA = "c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288"
SURFACES = V1 / "raw/water-surfaces.json"
SURFACES_SHA = "fd06e77c6f9345452dcb3992995a7dfd675664b39382915f2e927f87a1ff105f"
TILES = ("LHD_FXX_0839_6958_PTS_LAMB93_IGN69.copc.laz",
         "LHD_FXX_0840_6958_PTS_LAMB93_IGN69.copc.laz")
AOI = (639841.9969767919, 640941.9969767919, 5506768.178955606, 5507868.178955606)
NATURAL = ("SURF_EAU0000000026821991", "SURF_EAU0000000026821831",
           "SURF_EAU0000000026821990", "SURF_EAU0000000026821985")
EXCLUDED = "SURF_EAU0000002007232431"
PIXEL = 0.2


def verify_hash(path, expected):
    actual = hashlib.sha256(Path(path).read_bytes()).hexdigest() if not isinstance(path, bytes) else hashlib.sha256(path).hexdigest()
    if actual != expected:
        raise ValueError(f"hash mismatch: {path}")
    return actual


def select_natural(features):
    chosen = {f.get("properties", {}).get("cleabs"): f for f in features
              if f.get("properties", {}).get("cleabs") != EXCLUDED}
    if set(chosen) != set(NATURAL):
        raise ValueError("pinned hydro candidates incomplete or unexpected")
    return [chosen[k] for k in NATURAL]


def balanced_lda(water, land, shrinkage=.1):
    water, land = np.asarray(water, float), np.asarray(land, float)
    if water.ndim != 2 or land.ndim != 2 or water.shape[1:] != (3,) or land.shape[1:] != (3,) or not len(water) or not len(land):
        raise ValueError("LDA requires non-empty RGB classes")
    means = np.stack((water.mean(0), land.mean(0)))
    centered = np.concatenate((water - means[0], land - means[1]))
    cov = centered.T @ centered / max(1, len(centered) - 2)
    cov = (1 - shrinkage) * cov + shrinkage * np.diag(np.diag(cov))
    cov += np.eye(3) * max(np.trace(cov) * 1e-9, 1e-9)
    inv = np.linalg.inv(cov)
    coef = inv @ (means[0] - means[1])
    intercept = -.5 * (means[0] + means[1]) @ coef
    return {"means": means.tolist(), "covariance": cov.tolist(), "coef": coef.tolist(),
            "intercept": float(intercept), "priors": [.5, .5], "shrinkage": shrinkage,
            "positiveClass": "water"}


def lda_predict(model, rgb):
    return np.asarray(rgb, dtype=float) @ np.asarray(model["coef"]) + model["intercept"] > 0


def fold_ids(x, y):
    return (np.floor(np.asarray(x) / 100).astype(int) +
            3 * np.floor(np.asarray(y) / 100).astype(int)) % 4


def require_classifier_quality(folds):
    if not folds:
        raise ValueError("no classifier validation folds")
    recall = float(np.mean([f["waterRecall"] for f in folds]))
    fpr = float(np.mean([f["landFpr"] for f in folds]))
    if recall < .70 or fpr > .30:
        raise ValueError(f"classifier quality gate failed: mean water recall={recall:.4f}, land FPR={fpr:.4f}")
    return {"meanWaterRecall": recall, "meanLandFalsePositiveRate": fpr}


def classifier_quality_result(folds):
    if not folds:
        raise ValueError("no classifier validation folds")
    recall = float(np.mean([f["waterRecall"] for f in folds]))
    fpr = float(np.mean([f["landFpr"] for f in folds]))
    return {"meanWaterRecall": recall, "meanLandFalsePositiveRate": fpr,
            "limits": {"waterRecallMin": .70, "landFprMax": .30},
            "passed": recall >= .70 and fpr <= .30}


def overall_gate_passed(classifier, offset_metrics):
    offset_passed = offset_metrics.get("offsetGatePassed")
    if offset_passed is None:
        offset_passed = (offset_metrics["gatePassed"] if "gatePassed" in offset_metrics
                         else all(v["gatePassed"] for v in offset_metrics.values()))
    return bool(classifier["passed"] and offset_passed)


def boundary_offsets(a, b, pixel_size=PIXEL):
    a, b = np.asarray(a, bool), np.asarray(b, bool)
    structure = np.ones((3, 3), bool)
    ab = a & ~ndimage.binary_erosion(a, structure=structure, border_value=0)
    bb = b & ~ndimage.binary_erosion(b, structure=structure, border_value=0)
    if not ab.any() or not bb.any():
        raise ValueError("empty eroded boundary")
    da = ndimage.distance_transform_edt(~bb, sampling=pixel_size)[ab]
    db = ndimage.distance_transform_edt(~ab, sampling=pixel_size)[bb]
    def stats(v):
        return {"pixels": int(v.size), "medianMeters": float(np.median(v)),
                "p05Meters": float(np.percentile(v, 5)), "p95Meters": float(np.percentile(v, 95)),
                "maxMeters": float(np.max(v))}
    return {"aToB": stats(da), "bToA": stats(db)}


def shoreline_offsets(source_masks, predicted, pixel_size=PIXEL):
    gate = {"medianMetersMax": 10, "p95MetersMax": 25}
    per_feature = {}
    for cleab, mask in source_masks.items():
        directed = boundary_offsets(mask, predicted, pixel_size)["aToB"]
        passed = directed["medianMeters"] <= gate["medianMetersMax"] and directed["p95Meters"] <= gate["p95MetersMax"]
        per_feature[cleab] = {"sourceBoundaryToPrediction": directed,
                              "engineeringGate": gate, "gatePassed": passed}
    union = np.logical_or.reduce([np.asarray(mask, bool) for mask in source_masks.values()])
    symmetric = boundary_offsets(union, predicted, pixel_size)
    union_offsets = {"sourceUnionToPrediction": symmetric["aToB"],
                     "predictionToSourceUnion": symmetric["bToA"],
                     "engineeringGate": gate}
    union_offsets["gatePassed"] = all(
        value["medianMeters"] <= gate["medianMetersMax"] and
        value["p95Meters"] <= gate["p95MetersMax"]
        for value in (union_offsets["sourceUnionToPrediction"],
                      union_offsets["predictionToSourceUnion"]))
    return {"perFeature": per_feature, "union": union_offsets,
            "offsetGatePassed": (all(v["gatePassed"] for v in per_feature.values())
                                 and union_offsets["gatePassed"])}


def _display_boundary(mask):
    mask = np.asarray(mask, dtype=bool)
    edge = mask & ~ndimage.binary_erosion(mask, structure=np.ones((3, 3)), border_value=0)
    return ndimage.binary_dilation(edge, structure=np.ones((3, 3)), iterations=1)


def render_preview(base_rgb, source_mask, predicted_mask, size=1600):
    """Render display-only boundaries after independently resizing base and masks."""
    from PIL import Image, ImageDraw, ImageFont

    base_rgb = np.asarray(base_rgb, dtype=np.uint8)
    source_mask = np.asarray(source_mask, dtype=bool)
    predicted_mask = np.asarray(predicted_mask, dtype=bool)
    height, width = source_mask.shape
    if predicted_mask.shape != (height, width) or base_rgb.shape != (height, width, 3):
        raise ValueError("preview base and masks must share their raster dimensions")
    base = Image.fromarray(base_rgb, "RGB").resize((size, size), Image.Resampling.LANCZOS)
    resampling = Image.Resampling.NEAREST
    source_small = np.asarray(Image.fromarray(source_mask).resize((size, size), resampling), dtype=bool)
    predicted_small = np.asarray(Image.fromarray(predicted_mask).resize((size, size), resampling), dtype=bool)
    pixels = np.asarray(base).copy()
    pixels[_display_boundary(source_small)] = (255, 0, 0)
    pixels[_display_boundary(predicted_small)] = (0, 255, 255)
    preview = Image.fromarray(pixels, "RGB")
    draw = ImageDraw.Draw(preview)
    try:
        font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", max(18, size // 62))
    except OSError:
        font = ImageFont.load_default()
    title = "2022 ortho | red: source | cyan: prediction | classifier gate FAILED"
    draw.rectangle((0, 0, size - 1, max(38, size // 25)), fill=(0, 0, 0))
    draw.text((12, 8), title, fill=(255, 255, 255), font=font)
    return preview


def _transform(xs, ys):
    import subprocess
    inp = "".join(f"{x:.4f} {y:.4f}\n" for x, y in zip(xs, ys))
    result = subprocess.run(["/usr/bin/cs2cs", "-f", "%.4f", "EPSG:2154", "EPSG:32631"],
                            input=inp, text=True, capture_output=True, check=True)
    arr = np.array([[float(p) for p in line.split()[:2]] for line in result.stdout.splitlines()])
    return arr[:, 0], arr[:, 1]


def run(out):
    from osgeo import gdal, ogr
    # Keep system GDAL as the runtime, while using the pinned venv's laspy.
    venv = FROZEN / "tools/lidar-venv/lib/python3.14/site-packages"
    if venv.exists():
        sys.path.insert(0, str(venv))
    import laspy
    manifest = json.loads((FROZEN / "freeze/lidar-integrity-manifest.json").read_text())
    tiles = []
    for name in TILES:
        entry = manifest[name]
        path = FROZEN / entry["rel_path"]
        verify_hash(path, entry["sha256"])
        tiles.append({"name": name, "sha256": entry["sha256"], "path": str(path)})
    verify_hash(ORTHO, ORTHO_SHA)
    surfaces_sha = verify_hash(SURFACES, SURFACES_SHA)
    # The AOI lies within these source tiles in L93. Class 2 is bounded by a
    # deterministic reservoir; every class-9 point in the AOI is retained.
    rng = np.random.default_rng(502001)
    samples = {2: [], 9: []}
    seen = {2: 0, 9: 0}
    bound = 30000
    for tile in tiles:
        with laspy.open(tile["path"]) as reader:
            for chunk in reader.chunk_iterator(500000):
                cls = np.asarray(chunk.classification)
                x, y = np.asarray(chunk.x), np.asarray(chunk.y)
                inside = ((x >= 839841) & (x <= 841000) & (y >= 6956768) & (y <= 6957869))
                for klass in (2, 9):
                    idx = np.flatnonzero(inside & (cls == klass))
                    for i in idx:
                        seen[klass] += 1
                        item = (float(x[i]), float(y[i]))
                        if klass == 9:
                            samples[9].append(item)
                        elif len(samples[2]) < bound:
                            samples[2].append(item)
                        else:
                            j = int(rng.integers(seen[2]))
                            if j < bound:
                                samples[2][j] = item
    point_rgb, point_xy = {}, {}
    ds = gdal.Open(str(ORTHO))
    win_x, win_y, width, height = 23, 375, 5500, 5500
    rgb = np.stack([ds.GetRasterBand(i).ReadAsArray(win_x, win_y, width, height) for i in (1, 2, 3)], axis=-1)
    gt = ds.GetGeoTransform()
    for klass in (2, 9):
        p = np.asarray(samples[klass], float)
        xx, yy = _transform(p[:, 0], p[:, 1])
        col = np.floor((xx - (gt[0] + win_x * gt[1])) / PIXEL).astype(int)
        row = np.floor(((gt[3] + win_y * gt[5]) - yy) / PIXEL).astype(int)
        valid = (col >= 0) & (col < width) & (row >= 0) & (row < height)
        point_rgb[klass] = rgb[row[valid], col[valid]].astype(float)
        point_xy[klass] = np.column_stack((xx[valid], yy[valid]))
    # Keep folds spatially exclusive at 100 m grid-cell granularity.
    all_xy = np.vstack((point_xy[9], point_xy[2]))
    all_rgb = np.vstack((point_rgb[9], point_rgb[2]))
    labels = np.r_[np.ones(len(point_xy[9]), bool), np.zeros(len(point_xy[2]), bool)]
    folds = fold_ids(all_xy[:, 0], all_xy[:, 1])
    fold_metrics = []
    for fold in range(4):
        test = folds == fold
        train = ~test
        model = balanced_lda(all_rgb[train & labels], all_rgb[train & ~labels])
        pred = lda_predict(model, all_rgb[test])
        truth = labels[test]
        water_n, land_n = int(truth.sum()), int((~truth).sum())
        fold_metrics.append({"fold": fold, "waterTestPoints": water_n, "landTestPoints": land_n,
            "waterRecall": float((pred & truth).sum() / max(water_n, 1)),
            "landFpr": float((pred & ~truth).sum() / max(land_n, 1))})
    quality = classifier_quality_result(fold_metrics)
    model = balanced_lda(point_rgb[9], point_rgb[2])
    water = lda_predict(model, rgb.reshape(-1, 3)).reshape(height, width)
    # Rasterize natural polygons with OGR using AOI-pixel geotransform.
    raw = json.loads(SURFACES.read_text())
    chosen = select_natural(raw["features"])
    masks = {}
    for feature in chosen:
        mask_ds = gdal.GetDriverByName("MEM").Create("", width, height, 1, gdal.GDT_Byte)
        mask_ds.SetGeoTransform((gt[0] + win_x*gt[1], PIXEL, 0, gt[3] + win_y*gt[5], 0, -PIXEL))
        srs = ogr.osr.SpatialReference(); srs.ImportFromEPSG(32631)
        lyr = ogr.GetDriverByName("Memory").CreateDataSource("one")
        lay = lyr.CreateLayer("p", srs=srs, geom_type=ogr.wkbUnknown)
        geom = ogr.CreateGeometryFromJson(json.dumps(feature["geometry"]))
        geom.AssignSpatialReference(srs)
        f = ogr.Feature(lay.GetLayerDefn()); f.SetGeometry(geom); lay.CreateFeature(f)
        gdal.RasterizeLayer(mask_ds, [1], lay, burn_values=[1])
        masks[feature["properties"]["cleabs"]] = mask_ds.ReadAsArray().astype(bool)
    out = Path(out)
    if out.exists():
        raise ValueError(f"refusing existing shoreline output root: {out}")
    out.mkdir(parents=True)
    metrics = shoreline_offsets(masks, water)
    for feature_metrics in metrics["perFeature"].values():
        feature_metrics["accepted"] = bool(quality["passed"] and feature_metrics["gatePassed"])
        feature_metrics["status"] = "accepted" if feature_metrics["accepted"] else "exploratory"
    metrics["union"]["accepted"] = bool(quality["passed"] and metrics["union"]["gatePassed"])
    metrics["union"]["status"] = "accepted" if metrics["union"]["accepted"] else "exploratory"
    offsets_passed = metrics["offsetGatePassed"]
    overall_passed = overall_gate_passed(quality, metrics)
    report = {"proof": "r5-g6-meuse-water-shoreline-v3",
        "presentation": {"version": "v3", "displayBoundaryDilation": "one 3x3 binary dilation, display only",
          "preview": "1600x1600 base ortho and binary source/prediction masks resized independently; continuous boundaries rasterized after resizing; display only"},
        "method": "balanced-prior shared-covariance RGB LDA, 0.1 diagonal shrinkage",
        "notSurveyTruth": True, "orthoDate": "2022", "lidarAcquisitionDate": "2024-11-30",
        "crs": "EPSG:32631", "verticalDatum": "IGN69", "orthoSha256": ORTHO_SHA,
        "frozenTiles": tiles, "sourceHashes": {"ortho": ORTHO_SHA, "waterSurfaces": surfaces_sha,
          **{tile["name"]: tile["sha256"] for tile in tiles}},
        "sampleCounts": {"class9Available": seen[9], "class2Available": seen[2],
          "class9Used": len(samples[9]), "class2Used": len(samples[2])},
        "classifierGatePassed": quality["passed"],
        "classifierGate": quality,
        "offsetGatePassed": offsets_passed, "overallAccepted": overall_passed,
        "spatialCrossValidation": {"blockMeters": 100, "folds": fold_metrics,
          "accuracyClaim": "spatially blocked internal validation only; not independent accuracy"},
        "classifier": model, "aoiPixelWindow": {"x": win_x, "y": win_y, "width": width, "height": height, "pixelMeters": PIXEL},
        "excludedRetenueCleab": EXCLUDED, "naturalCleabs": list(NATURAL), "offsets": metrics,
         "distanceSemantics": "Masks are binary AOI rasters; boundary pixels are mask AND NOT 3x3 binary erosion (border_value=0). Euclidean distance_transform_edt to the opposite boundary, sampled at boundary pixels, sampling=0.2m. Each per-cleab metric is sourceBoundaryToPrediction only, avoiding repeated global prediction distances to small polygons. Symmetric directions are reported once against the union of all four natural source masks; this is the only interpretation of predictionToSourceUnion. Dry-island holes remain dry in rasterized polygon masks; Retenue is excluded.",
        "dateMismatchUncertainty": "2022 orthophoto predates 2024-11-30 LiDAR; classifier and shoreline position are not survey truth."}
    (out / "shoreline.json").write_text(json.dumps(report, indent=2) + "\n")
    from PIL import Image, ImageDraw
    # Display dilation increases line legibility without changing metric masks.
    image_pixels = rgb.astype(np.uint8).copy()
    hydro_union = np.logical_or.reduce([masks[cid] for cid in NATURAL])
    classifier_label = "PASSED" if quality["passed"] else "FAILED"
    title = f"2022 ortho | red=BD TOPO source | cyan=LDA prediction | classifier gate {classifier_label}"
    image_pixels[_display_boundary(hydro_union)] = (255, 0, 0)
    image_pixels[_display_boundary(water)] = (0, 255, 255)
    image = Image.fromarray(image_pixels, "RGB")
    draw = ImageDraw.Draw(image)
    draw.rectangle((0, 0, 1250, 28), fill=(0, 0, 0))
    draw.text((8, 6), title, fill=(255, 255, 255))
    image.save(out / "shoreline-overlay.png")
    preview = render_preview(rgb, hydro_union, water, size=1600)
    preview.save(out / "shoreline-preview.png")
    output_hashes = {name: hashlib.sha256((out / name).read_bytes()).hexdigest()
                     for name in ("shoreline.json", "shoreline-overlay.png", "shoreline-preview.png")}
    (out / "output-hashes.json").write_text(json.dumps({
        "sourceHashes": report["sourceHashes"], "outputs": output_hashes,
        "manifestExcludesItself": True}, indent=2) + "\n")
    return report


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", required=True)
    args = parser.parse_args()
    try:
        report = run(args.out)
        for fold in report["spatialCrossValidation"]["folds"]:
            print("fold", fold)
        for cleab, offsets in report["offsets"]["perFeature"].items():
            print(cleab, json.dumps(offsets, separators=(",", ":")))
        print("symmetricUnion", json.dumps(report["offsets"]["union"], separators=(",", ":")))
        print("sampleCounts", json.dumps(report["sampleCounts"], separators=(",", ":")))
        print("sourceHashes", json.dumps(report["sourceHashes"], separators=(",", ":")))
        print("classifierGatePassed", report["classifierGatePassed"],
              "overallAccepted", report["overallAccepted"])
        if not report["overallAccepted"]:
            print("FAILURE RECEIPT: classifier and/or shoreline offset engineering gate failed; no level adjustment or acceptance claimed.")
            return 3
        return 0
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
