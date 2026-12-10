#!/usr/bin/env python3
"""Measure generated Sedan package load impact across repeated samples.

Usage:
    python3 scripts/r6-g1-building-kit/measure_load_impact.py --run <dir>
        [--repeats 5] [--output <json>] [--samples-dir <dir>]
        [--test-project <csproj>] [--extra name=<package dir>] [--dry-run]
"""

import argparse
import datetime
import json
import os
import statistics
import subprocess
import sys

SCALAR_METRICS = (
    "packageBytes", "packageFileCount", "buildingsBytes", "segmentCount", "triangles", "vertices",
    "buildingTriangles", "surfaceTriangles", "kitTriangles", "buildingSegmentCount", "textureBytes",
    "textureGpuBytesWithMips", "packageReadMedianMs", "mapLoadMs", "gameBootMs", "managedDeltaBytes",
    "allocatedDuringLoadBytes", "gpuDeltaBytes", "peakWorkingSetBytes",
)
CAMERA_METRICS = ("medianFrameMs", "p95FrameMs", "minFrameMs", "maxFrameMs",
                  "drawCalls", "itemsOpaque", "itemsShadow")
THRESHOLDS = {
    "mapLoadMs": 0.10, "medianFrameMs": 0.10, "gpuDeltaBytes": 0.10,
    "managedDeltaBytes": 0.10, "packageBytes": 0.10, "triangles": 0.25,
    "packageReadMedianMs": 0.10,
}
MEASUREMENT = {
    "packageReadWarmupReads": 2, "packageReads": 5, "warmupFrames": 30,
    "measuredFrames": 120, "frameSize": 1600,
}


def percentile(values, fraction):
    ordered = sorted(values)
    position = (len(ordered) - 1) * fraction
    lower = int(position)
    upper = min(lower + 1, len(ordered) - 1)
    return ordered[lower] + (ordered[upper] - ordered[lower]) * (position - lower)


def metric_summary(values):
    median = statistics.median(values)
    return {
        "n": len(values), "median": median, "min": min(values), "max": max(values),
        "iqr": percentile(values, 0.75) - percentile(values, 0.25),
        "mad": statistics.median([abs(value - median) for value in values]),
        "relativeSpread": (max(values) - min(values)) / median if median else None,
    }


def aggregate(samples, paired_samples=None):
    paired_samples = paired_samples or {}
    packages = {}
    for name, entries in samples.items():
        metrics = {metric: metric_summary([sample[metric] for sample in entries])
                   for metric in SCALAR_METRICS}
        cameras = {}
        for camera in entries[0]["cameras"]:
            cameras[camera["name"]] = {
                metric: metric_summary([sample_camera[metric]
                                        for sample in entries
                                        for sample_camera in [next(c for c in sample["cameras"]
                                                                   if c["name"] == camera["name"]) ]])
                for metric in CAMERA_METRICS
            }
        packages[name] = {"metrics": metrics, "cameras": cameras}

    comparisons = []
    names = list(samples)
    pairs = [("plain", "textured", "building textures off vs on"),
             ("textured", "kit", "building kit off vs on")]
    pairs.extend(("textured", extra, f"{extra} vs kit off") for extra in names
                 if extra not in ("plain", "textured", "kit"))
    for source, target, title in pairs:
        combined = {}
        for metric in SCALAR_METRICS:
            combined[metric] = comparison_metric(packages[source]["metrics"][metric]["median"],
                                                  packages[target]["metrics"][metric]["median"])
        for camera, values in packages[source]["cameras"].items():
            for metric in CAMERA_METRICS:
                key = f"{camera}.{metric}"
                combined[key] = comparison_metric(values[metric]["median"],
                                                   packages[target]["cameras"][camera][metric]["median"])
        paired = summarize_paired([sample for _, sample in paired_samples.get(title, [])])
        if paired:
            combined["mapLoadMs"] = {
                **combined["mapLoadMs"], "relativeChange": paired["loads"]["relativeChange"],
                "basis": "paired",
            }
            for camera, values in paired["cameras"].items():
                key = f"{camera}.medianFrameMs"
                combined[key] = {
                    **combined[key], "relativeChange": values["relativeChange"], "basis": "paired",
                }
        for metric, item in combined.items():
            item.setdefault("basis", "single")
        material = [{"metric": metric, "relativeChange": item["relativeChange"],
                     "threshold": THRESHOLDS[metric if metric in THRESHOLDS else "medianFrameMs"]}
                    for metric, item in combined.items()
                    if (metric in THRESHOLDS or metric.endswith(".medianFrameMs"))
                    and item["relativeChange"] is not None
                    and item["relativeChange"] >= THRESHOLDS[
                        metric if metric in THRESHOLDS else "medianFrameMs"]]
        material.sort(key=lambda item: item["relativeChange"], reverse=True)
        comparisons.append({"name": title, "from": source, "to": target,
                            "metrics": combined, "material": material})
    return packages, comparisons, {
        title: {"samples": [path for path, _ in entries], **summary}
        for title, entries in paired_samples.items()
        if (summary := summarize_paired([sample for _, sample in entries]))
    }


def summarize_paired(samples):
    if not samples:
        return None
    load_baseline = [value for sample in samples for value in sample["loads"]["baselineMs"]]
    load_target = [value for sample in samples for value in sample["loads"]["targetMs"]]
    load_deltas = [target - baseline for sample in samples
                   for baseline, target in zip(sample["loads"]["baselineMs"], sample["loads"]["targetMs"])]
    loads = paired_summary(load_baseline, load_target, load_deltas, "MedianMs")
    cameras = {}
    for camera in samples[0]["cameras"]:
        name = camera["name"]
        baseline = [value for sample in samples
                    for value in next(item for item in sample["cameras"] if item["name"] == name)["baselineMedianFrameMs"]]
        target = [value for sample in samples
                  for value in next(item for item in sample["cameras"] if item["name"] == name)["targetMedianFrameMs"]]
        deltas = [to - from_ for from_, to in zip(baseline, target)]
        cameras[name] = paired_summary(baseline, target, deltas, "MedianFrameMs")
    return {"alternations": len(load_deltas), "loads": loads, "cameras": cameras}


def paired_summary(baseline, target, deltas, suffix="Ms"):
    baseline_median = statistics.median(baseline)
    delta_median = statistics.median(deltas)
    return {
        "n": len(deltas), f"baseline{suffix}": baseline_median, f"target{suffix}": statistics.median(target),
        "pairedDeltaMedianMs": delta_median,
        "pairedDeltaIqrMs": percentile(deltas, 0.75) - percentile(deltas, 0.25),
        "pairedDeltaMinMs": min(deltas), "pairedDeltaMaxMs": max(deltas),
        "relativeChange": delta_median / baseline_median if baseline_median else None,
    }


def comparison_metric(from_median, to_median):
    ratio = to_median / from_median if from_median else None
    return {"fromMedian": from_median, "toMedian": to_median, "delta": to_median - from_median,
            "ratio": ratio, "relativeChange": ratio - 1 if ratio is not None else None}


def run_sample(test_project, package, label, output, baseline=None):
    environment = os.environ.copy()
    environment.update({
        "PANOPTICON_R6_LOAD_MEASURE_PACKAGE": package,
        "PANOPTICON_R6_LOAD_MEASURE_LABEL": label,
        "PANOPTICON_R6_LOAD_MEASURE_OUTPUT": output,
    })
    if baseline is not None:
        environment["PANOPTICON_R6_LOAD_MEASURE_BASELINE"] = baseline
    else:
        environment.pop("PANOPTICON_R6_LOAD_MEASURE_BASELINE", None)
    return subprocess.run(
        ["dotnet", "test", test_project, "--no-build", "--nologo", "--filter",
         "FullyQualifiedName~BuildingKitLoadMeasureTests"],
        env=environment, check=False,
    ).returncode


def timestamp():
    return datetime.datetime.now().astimezone().isoformat(timespec="milliseconds")


def log(message):
    print(f"{timestamp()} {message}")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--repeats", type=int, default=5)
    parser.add_argument("--output")
    parser.add_argument("--samples-dir")
    parser.add_argument("--test-project", default="test/Panopticon.Simulation.Tests/Panopticon.Simulation.Tests.csproj")
    parser.add_argument("--extra", action="append", default=[])
    parser.add_argument("--paired-repeats", type=int, default=0)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)
    if args.repeats < 1:
        parser.error("--repeats must be positive")
    if not os.environ.get("CNC_GENERALS_PATH", "").strip():
        log("CNC_GENERALS_PATH must be set")
        return 2
    run_dir = os.path.abspath(args.run)
    output = os.path.abspath(args.output or os.path.join(run_dir, "receipts", "load-impact.json"))
    samples_dir = os.path.abspath(args.samples_dir or os.path.join(run_dir, "receipts", "load-samples"))
    packages = [("plain", os.path.join(run_dir, "package-plain")),
                ("textured", os.path.join(run_dir, "package-textured")),
                ("kit", os.path.join(run_dir, "package-kit"))]
    for extra in args.extra:
        if "=" not in extra:
            parser.error("--extra must be name=<package dir>")
        name, path = extra.split("=", 1)
        packages.append((name, os.path.abspath(path)))
    missing = [path for _, path in packages if not os.path.isdir(path)]
    if missing:
        for path in missing:
            log(f"missing package directory: {path}")
        return 2
    plans = [(name, package, os.path.join(samples_dir, f"{name}-{repeat}.json"))
             for repeat in range(1, args.repeats + 1)
             for name, package in packages[repeat - 1:] + packages[:repeat - 1]]
    pair_specs = [("plain", "textured", "building textures off vs on"),
                  ("textured", "kit", "building kit off vs on")]
    pair_specs.extend(("textured", name, f"{name} vs kit off") for name, _ in packages
                      if name not in ("plain", "textured", "kit"))
    package_paths = dict(packages)
    paired_plans = [
        (source, target, title, os.path.join(
            samples_dir, f"paired-{source}-to-{target}-{repeat}.json"))
        for repeat in range(1, args.paired_repeats + 1)
        for source, target, title in pair_specs[repeat - 1:] + pair_specs[:repeat - 1]
    ]
    existing = [path for path in [*(entry[2] for entry in plans),
                                  *(entry[3] for entry in paired_plans), output] if os.path.exists(path)]
    if existing:
        for path in existing:
            log(f"exists: {path}")
        return 2
    if args.dry_run:
        for _, _, path in plans:
            log(f"would run: {path}")
        for _, _, _, path in paired_plans:
            log(f"would run: {path}")
        return 0

    collected = {name: [] for name, _ in packages}
    sample_paths = {name: [] for name, _ in packages}
    for name, package, path in plans:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        code = run_sample(args.test_project, package, name, path)
        if code or not os.path.isfile(path):
            log(f"sample failed: {path} (exit {code})")
            return 1
        with open(path, encoding="utf-8") as stream:
            collected[name].append(json.load(stream))
        sample_paths[name].append(path)

    paired_collected = {title: [] for _, _, title in pair_specs}
    for source, target, title, path in paired_plans:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        label = f"{source}-to-{target}"
        code = run_sample(args.test_project, package_paths[target], label, path, package_paths[source])
        if code or not os.path.isfile(path):
            log(f"sample failed: {path} (exit {code})")
            return 1
        with open(path, encoding="utf-8") as stream:
            paired_collected[title].append((path, json.load(stream)))

    package_results, comparisons, paired_results = aggregate(collected, paired_collected)
    receipt = {
        "generatedAtLocal": timestamp(), "repeats": args.repeats, "measurement": MEASUREMENT,
        "samples": sample_paths, "packages": package_results, "comparisons": comparisons,
        "paired": paired_results,
        "thresholds": THRESHOLDS,
    }
    os.makedirs(os.path.dirname(output), exist_ok=True)
    with open(output, "x", encoding="utf-8") as stream:
        json.dump(receipt, stream, indent=2)
        stream.write("\n")
    for comparison in comparisons:
        log(f"{comparison['name']}: " +
            (", ".join(f"{item['metric']} ({item['relativeChange']:.4f})"
                       for item in comparison["material"]) or "none"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
