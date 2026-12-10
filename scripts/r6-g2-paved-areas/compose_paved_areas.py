#!/usr/bin/env python3
"""Compose side-by-side viewer panels from a paved-areas proof run.

Reads receipts/renders.json, writes full-frame and 1:1 changed-area composites,
and copies the source frames into the viewer frame directory.

Placement: full composites for --top-level shots go to the viewer directory.
All other outputs go under frames/r6-g2-paved-areas-<version>/.

The script refuses to overwrite any target. --dry-run prints the planned paths.
Successful writes report each path and its SHA-256 digest.

Usage:
    python3 scripts/r6-g2-paved-areas/compose_paved_areas.py
        --run <run dir> --viewer-dir <dir> --date 20261210 [--version v1]
        [--top-level aerial,parking-closeup,pedestrian-closeup]
        [--panel 1600] [--crop 760] [--dry-run]
"""

import argparse
import hashlib
import json
import os
import shutil
import sys

from PIL import Image, ImageChops, ImageDraw, ImageFont

BACKGROUND = (24, 24, 28)
HEADER_HEIGHT = 48
HEADER_GAP = 8
GAP = 16
MARGIN = 16
CAPTION_GAP = 4
CAPTION_HEIGHT = 24
BOTTOM_MARGIN = 8
HEADER_COLOR = (225, 240, 250)
CAPTION_COLOR = (200, 210, 220)
TRACK = "r6-g2-paved-areas"
DEFAULT_TOP_LEVEL = "aerial,parking-closeup,pedestrian-closeup"


def load_receipt(run_dir):
    with open(os.path.join(run_dir, "receipts", "renders.json")) as fh:
        return json.load(fh)


def composite_path(target_dir, name, version, date, crop):
    middle = f"{name}-crop-{version}" if crop else f"{name}-{version}"
    return os.path.join(target_dir, f"trackr-{TRACK}-{middle}-{date}.png")


def frames_dir(viewer_dir, version):
    return os.path.join(viewer_dir, "frames", f"{TRACK}-{version}")


def shot_sources(shot):
    off = shot["frames"]["off"]["path"]
    sources = [off, shot["frames"]["on"]["path"]]
    sources.append(os.path.join(os.path.dirname(off), f"{shot['shot']}-gate-masks.png"))
    return sources


def plan_targets(receipt, viewer_dir, version, date, top_level):
    plan = []
    frame_directory = frames_dir(viewer_dir, version)
    for shot in receipt["shots"]:
        name = shot["shot"]
        full_directory = viewer_dir if name in top_level else frame_directory
        plan.append({"target": composite_path(full_directory, name, version, date, False),
                     "kind": "composite", "shot": shot, "date": date})
        plan.append({"target": composite_path(frame_directory, name, version, date, True),
                     "kind": "crop", "shot": shot, "date": date})
        for source in shot_sources(shot):
            plan.append({"target": os.path.join(frame_directory,
                                                f"{name}-{os.path.basename(source).split(name + '-', 1)[-1].removesuffix('.png')}-{version}-{date}.png"),
                         "kind": "copy", "source": source})
    return plan


def crop_box(frame_size, changed_bounds, crop):
    width, height = frame_size
    side = min(crop, width, height)
    if changed_bounds:
        cx = (changed_bounds[0] + changed_bounds[2]) // 2
        cy = (changed_bounds[1] + changed_bounds[3]) // 2
    else:
        cx, cy = width // 2, height // 2
    x0 = min(max(cx - side // 2, 0), width - side)
    y0 = min(max(cy - side // 2, 0), height - side)
    return x0, y0, x0 + side, y0 + side


def changed_bounds(off, on):
    difference = ImageChops.difference(off, on)
    red, green, blue = difference.split()
    return ImageChops.lighter(ImageChops.lighter(red, green), blue).getbbox()


def build_composite(shot, date, panel, crop_side, is_crop):
    off = Image.open(shot["frames"]["off"]["path"]).convert("RGB")
    on = Image.open(shot["frames"]["on"]["path"]).convert("RGB")
    if is_crop:
        box = crop_box(off.size, changed_bounds(off, on), crop_side)
        left, right = off.crop(box), on.crop(box)
        panel_size = min(crop_side, *off.size)
    else:
        left = off.resize((panel, panel), Image.LANCZOS)
        right = on.resize((panel, panel), Image.LANCZOS)
        panel_size = panel
    panel_top = HEADER_HEIGHT + HEADER_GAP
    canvas_size = (MARGIN + panel_size + GAP + panel_size + MARGIN,
                   panel_top + panel_size + CAPTION_GAP + CAPTION_HEIGHT + BOTTOM_MARGIN)
    canvas = Image.new("RGB", canvas_size, BACKGROUND)
    draw = ImageDraw.Draw(canvas)
    suffix = " 1:1 crop" if is_crop else ""
    draw.text((MARGIN, 14),
              f"Sedan paved areas (WP1149), {shot['shot']}: paving off (left) versus on (right), {date}{suffix}",
              fill=HEADER_COLOR, font=ImageFont.load_default(20))
    canvas.paste(left, (MARGIN, panel_top))
    right_x = MARGIN + panel_size + GAP
    canvas.paste(right, (right_x, panel_top))
    caption_y = panel_top + panel_size + CAPTION_GAP
    font = ImageFont.load_default(16)
    draw.text((MARGIN, caption_y), "paving off", fill=CAPTION_COLOR, font=font)
    draw.text((right_x, caption_y), "paving on", fill=CAPTION_COLOR, font=font)
    return canvas


def execute_plan(plan, panel, crop):
    for directory in sorted({os.path.dirname(entry["target"]) for entry in plan}):
        os.makedirs(directory, exist_ok=True)
    for entry in plan:
        if entry["kind"] == "copy":
            shutil.copyfile(entry["source"], entry["target"])
        else:
            build_composite(entry["shot"], entry["date"], panel, crop, entry["kind"] == "crop").save(entry["target"])
    return [entry["target"] for entry in plan]


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--viewer-dir", required=True)
    parser.add_argument("--date", required=True)
    parser.add_argument("--version", default="v1")
    parser.add_argument("--top-level", default=DEFAULT_TOP_LEVEL)
    parser.add_argument("--panel", type=int, default=1600)
    parser.add_argument("--crop", type=int, default=760)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)
    receipt = load_receipt(args.run)
    top_level = tuple(name.strip() for name in args.top_level.split(",") if name.strip())
    known = {shot["shot"] for shot in receipt["shots"]}
    for name in top_level:
        if name not in known:
            parser.error(f"top-level shot not found in proof receipt: {name}")
    plan = plan_targets(receipt, args.viewer_dir, args.version, args.date, top_level)
    if args.dry_run:
        for entry in plan:
            print(f"would write: {entry['target']}")
        return 0
    existing = [entry["target"] for entry in plan if os.path.exists(entry["target"])]
    if existing:
        for path in existing:
            print(f"exists: {path}")
        return 2
    for target in execute_plan(plan, args.panel, args.crop):
        print(f"{target} {sha256_file(target)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
