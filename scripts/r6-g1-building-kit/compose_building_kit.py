#!/usr/bin/env python3
"""Compose side-by-side viewer panels from a building-kit proof run.

Reads receipts/renders.json from a proof run directory and writes, for every
shot, a full-frame composite (building kit off left, kit on right) plus a 1:1
crop composite centred on the shot's focus bounds. The run's frame PNGs are
copied into the screenshot viewer's frame directory. With --reference, one
composite puts an R3-01 kit reference image on the left and the kit-on frame,
top-cropped to the reference aspect, on the right.

Placement: only the full composites of the shots named by --top-level (default
"street-brick,town-closeup") and the reference composite go to the viewer
directory's top level, so it receives at most one file per selected shot plus
the reference. Every crop composite, every other shot's full composite and the
raw frame copies go under frames/<track>-<version>/.

The script refuses to overwrite: if any target path already exists, every
existing path is printed with an "exists:" prefix and the script exits with
status 2 before writing anything. --dry-run prints all target paths prefixed
with "would write:" and exits 0 without creating anything. On success each
written file is reported as "<path> <sha256>".

Usage:
    python3 scripts/r6-g1-building-kit/compose_building_kit.py
        --run <run dir> --viewer-dir <dir> --date 20261209 [--version v1]
        [--top-level street-brick,town-closeup]
        [--reference <image> [--reference-shot street-brick] [--reference-only]]
        [--dry-run]
"""

import argparse
import hashlib
import json
import os
import shutil
import sys

from PIL import Image, ImageDraw, ImageFont

BACKGROUND = (24, 24, 28)
HEADER_HEIGHT = 48
HEADER_GAP = 8
PANEL = 760
GAP = 16
MARGIN = 16
CAPTION_GAP = 4
CAPTION_HEIGHT = 24
BOTTOM_MARGIN = 8
PANEL_TOP = HEADER_HEIGHT + HEADER_GAP
CANVAS_SIZE = (MARGIN + PANEL + GAP + PANEL + MARGIN,
               PANEL_TOP + PANEL + CAPTION_GAP + CAPTION_HEIGHT + BOTTOM_MARGIN)
HEADER_COLOR = (225, 240, 250)
CAPTION_COLOR = (200, 210, 220)
TRACK = "r6-g1-building-kit"
GATE_MASKS_SUFFIX = "gate-masks"


def load_receipt(run_dir):
    with open(os.path.join(run_dir, "receipts", "renders.json")) as fh:
        return json.load(fh)


DEFAULT_TOP_LEVEL = "street-brick,town-closeup"


def composite_path(target_dir, name, version, date, crop):
    middle = f"{name}-crop-{version}" if crop else f"{name}-{version}"
    return os.path.join(target_dir, f"trackr-{TRACK}-{middle}-{date}.png")


def frames_dir(viewer_dir, version):
    return os.path.join(viewer_dir, "frames", f"{TRACK}-{version}")


def shot_sources(shot):
    # Paths come from the receipt as given; the optional gate-masks frame sits next to the off frame.
    off = shot["off"]["path"]
    sources = [off, shot["on"]["path"]]
    candidate = os.path.join(os.path.dirname(off), f"{shot['name']}-{GATE_MASKS_SUFFIX}.png")
    if os.path.exists(candidate):
        sources.append(candidate)
    return sources


def reference_path(viewer_dir, shot_name, version, date):
    return os.path.join(viewer_dir, f"trackr-{TRACK}-reference-vs-{shot_name}-{version}-{date}.png")


def plan_targets(receipt, viewer_dir, version, date, reference=None, reference_shot="street-brick",
                 reference_only=False, top_level=("street-brick", "town-closeup")):
    plan = []
    frame_directory = frames_dir(viewer_dir, version)
    if not reference_only:
        for shot in receipt["shots"]:
            name = shot["name"]
            full_directory = viewer_dir if name in top_level else frame_directory
            plan.append({"target": composite_path(full_directory, name, version, date, False),
                         "kind": "composite", "shot": shot, "date": date})
            plan.append({"target": composite_path(frame_directory, name, version, date, True),
                         "kind": "crop", "shot": shot, "date": date})
            for source in shot_sources(shot):
                plan.append({"target": os.path.join(frame_directory, os.path.basename(source)),
                             "kind": "copy", "source": source})
    if reference:
        shot = next((shot for shot in receipt["shots"] if shot["name"] == reference_shot), None)
        if shot is None:
            raise ValueError(f"reference shot not found in proof receipt: {reference_shot}")
        plan.append({"target": reference_path(viewer_dir, shot["name"], version, date),
                     "kind": "reference-composite", "shot": shot, "date": date,
                     "reference": reference})
    return plan


def crop_box(frame_size, focus_bounds):
    width, height = frame_size
    side = min(PANEL, width, height)
    if focus_bounds:
        cx = (focus_bounds["x0"] + focus_bounds["x1"]) // 2
        cy = (focus_bounds["y0"] + focus_bounds["y1"]) // 2
    else:
        cx, cy = width // 2, height // 2
    x0 = min(max(cx - side // 2, 0), width - side)
    y0 = min(max(cy - side // 2, 0), height - side)
    return (x0, y0, x0 + side, y0 + side)


def build_composite(shot, date, crop):
    canvas = Image.new("RGB", CANVAS_SIZE, BACKGROUND)
    draw = ImageDraw.Draw(canvas)
    header = f"Sedan buildings, {shot['name']}: building kit off (left) versus on (right), {date}"
    draw.text((MARGIN, 14), header, fill=HEADER_COLOR, font=ImageFont.load_default(20))
    off = Image.open(shot["off"]["path"]).convert("RGB")
    on = Image.open(shot["on"]["path"]).convert("RGB")
    if crop:
        left = off.crop(crop_box(off.size, shot.get("focusBounds")))
        right = on.crop(crop_box(on.size, shot.get("focusBounds")))
    else:
        left = off.resize((PANEL, PANEL), Image.LANCZOS)
        right = on.resize((PANEL, PANEL), Image.LANCZOS)
    canvas.paste(left, (MARGIN, PANEL_TOP))
    canvas.paste(right, (MARGIN + PANEL + GAP, PANEL_TOP))
    caption_y = PANEL_TOP + PANEL + CAPTION_GAP
    font = ImageFont.load_default(16)
    draw.text((MARGIN, caption_y), "kit off", fill=CAPTION_COLOR, font=font)
    draw.text((MARGIN + PANEL + GAP, caption_y), "kit on", fill=CAPTION_COLOR, font=font)
    return canvas


def reference_panel_size(reference):
    width, height = reference.size
    panel_height = round(PANEL * height / width)
    return PANEL, panel_height


def top_crop_aspect(image, aspect):
    width, height = image.size
    cropped_height = round(width / aspect)
    return image.crop((0, 0, width, min(height, cropped_height)))


def build_reference_composite(shot, date, reference_path):
    reference = Image.open(reference_path).convert("RGB")
    reference_aspect = reference.width / reference.height
    panel_size = reference_panel_size(reference)
    reference = reference.resize(panel_size, Image.LANCZOS)
    on = Image.open(shot["on"]["path"]).convert("RGB")
    on = top_crop_aspect(on, reference_aspect).resize(panel_size, Image.LANCZOS)
    canvas_height = PANEL_TOP + panel_size[1] + CAPTION_GAP + CAPTION_HEIGHT + BOTTOM_MARGIN
    canvas = Image.new("RGB", (CANVAS_SIZE[0], canvas_height), BACKGROUND)
    draw = ImageDraw.Draw(canvas)
    header = f"Sedan buildings, {shot['name']}: R3-01 kit reference (left) versus Panopticon with kit (right), {date}"
    draw.text((MARGIN, 14), header, fill=HEADER_COLOR, font=ImageFont.load_default(20))
    canvas.paste(reference, (MARGIN, PANEL_TOP))
    right_x = MARGIN + PANEL + GAP
    canvas.paste(on, (right_x, PANEL_TOP))
    caption_y = PANEL_TOP + panel_size[1] + CAPTION_GAP
    font = ImageFont.load_default(16)
    draw.text((MARGIN, caption_y), "R3-01 reference", fill=CAPTION_COLOR, font=font)
    draw.text((right_x, caption_y), f"Panopticon {shot['name']}", fill=CAPTION_COLOR, font=font)
    return canvas


def execute_plan(plan):
    for directory in sorted({os.path.dirname(entry["target"]) for entry in plan}):
        os.makedirs(directory, exist_ok=True)
    written = []
    for entry in plan:
        if entry["kind"] == "copy":
            shutil.copyfile(entry["source"], entry["target"])
        elif entry["kind"] == "reference-composite":
            build_reference_composite(entry["shot"], entry["date"], entry["reference"]).save(entry["target"])
        else:
            build_composite(entry["shot"], entry["date"], entry["kind"] == "crop").save(entry["target"])
        written.append(entry["target"])
    return written


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True,
                        help="proof run directory containing receipts/renders.json and frames")
    parser.add_argument("--viewer-dir", required=True,
                        help="screenshot viewer directory receiving composites and frame copies")
    parser.add_argument("--date", required=True,
                        help="date stamp in output file names, for example 20261209")
    parser.add_argument("--version", default="v1",
                        help="version token in output file names (default: v1)")
    parser.add_argument("--top-level", default=DEFAULT_TOP_LEVEL,
                        help="comma-separated shot names whose full composites stay at the viewer top level "
                             f"(default: {DEFAULT_TOP_LEVEL})")
    parser.add_argument("--reference",
                        help="optional R3-01 reference image for a reference-versus-Panopticon composite")
    parser.add_argument("--reference-shot", default="street-brick",
                        help="shot name paired with --reference (default: street-brick)")
    parser.add_argument("--reference-only", action="store_true",
                        help="write only the reference composite (requires --reference)")
    parser.add_argument("--dry-run", action="store_true",
                        help="print target paths without writing anything")
    args = parser.parse_args(argv)

    receipt = load_receipt(args.run)
    if args.reference and not os.path.isfile(args.reference):
        parser.error(f"reference image not found: {args.reference}")
    if args.reference_only and not args.reference:
        parser.error("--reference-only requires --reference")
    top_level = tuple(name.strip() for name in args.top_level.split(",") if name.strip())
    known = {shot["name"] for shot in receipt["shots"]}
    for name in top_level:
        if name not in known:
            parser.error(f"top-level shot not found in proof receipt: {name}")
    try:
        plan = plan_targets(receipt, args.viewer_dir, args.version, args.date, args.reference, args.reference_shot,
                            args.reference_only, top_level)
    except ValueError as error:
        parser.error(str(error))

    if args.dry_run:
        for entry in plan:
            print(f"would write: {entry['target']}")
        return 0

    existing = [entry["target"] for entry in plan if os.path.exists(entry["target"])]
    if existing:
        for path in existing:
            print(f"exists: {path}")
        return 2

    for target in execute_plan(plan):
        print(f"{target} {sha256_file(target)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
