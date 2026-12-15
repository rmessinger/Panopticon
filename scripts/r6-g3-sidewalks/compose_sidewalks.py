#!/usr/bin/env python3
"""Compose viewer panels for the Sedan sidewalks proof (WP1151, R6 group 3).

Plan panel (always written to the viewer top level): the 2022 BD ORTHO crop around
the plan centre, plain (left) and with clipped native roads, building footprints and derived
sidewalks (right).

Frame composites (only with --run, from receipts/renders.json): per shot a full
before/after composite, a 1:1 crop composite at the frame centre, and copies of the
four source frames. Full composites for --top-level shots go to the viewer directory;
all other outputs go under frames/r6-g3-sidewalks-<version>/.

The script refuses to overwrite any target and reads nothing it writes. --dry-run
prints the planned paths. Successful writes report each path and its SHA-256 digest.

Usage:
    python3 scripts/r6-g3-sidewalks/compose_sidewalks.py
        --inputs <derived inputs dir> --viewer-dir <dir> --date 20261210
        [--run <proof run dir>] [--ortho <tif>] [--version v1]
        [--top-level town-closeup,intersection] [--panel 1600] [--crop 760]
        [--plan-name intersection] [--plan-center x,y] [--plan-half-metres 90]
        [--plan-ppm 5] [--dry-run]
"""

import argparse
import hashlib
import json
import os
import shutil
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "geo"))
from sedan_bridges_inputs import to_utm  # noqa: E402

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
TRACK = "r6-g3-sidewalks"
TITLE = "Sedan sidewalks (WP1151)"
DEFAULT_TOP_LEVEL = "town-closeup,intersection"
DEFAULT_PLAN_NAME = "intersection"
DEFAULT_PLAN_CENTER = (1569.0, 347.0)
DEFAULT_ORTHO = "prepared/sedan-ortho-32631.tif"
NATIVE_ROADS_KML = "prepared/sedan-native-roads-clipped.kml"
BUILDINGS_KML = "prepared/sedan-proof-buildings.kml"
INVENTORY = "sidewalk-inventory.json"
GAME_UNIT_METRES = 0.3048
AOI_EASTING = 639841.9969767919
AOI_NORTHING = 5506768.178955606
TIEPOINT_TAG = 33922
SCALE_TAG = 33550
ROAD_COLOR = (255, 255, 255, 153)
ROAD_WIDTH = 2
BUILDING_COLOR = (0, 255, 255, 179)
BUILDING_WIDTH = 1
SIDEWALK_COLOR = (255, 140, 0, 255)
SIDEWALK_WIDTH = 3
CROSSHAIR_COLOR = (255, 0, 255, 255)
CROSSHAIR_ARM = 10
CROSSHAIR_WIDTH = 2
FRAME_COPIES = (
    ("before", "before"),
    ("after", "after"),
    ("sidewalks-hidden", "sidewalksHidden"),
    ("gate-masks", "gateMasks"),
)
PLAN_CAPTIONS = ("ortho", "ortho + sidewalks (orange)")
PLAN_HEADER_BODY = (
    "2022 BD ORTHO plain (left) and with clipped native roads, building footprints and derived sidewalks (right)"
)


def load_receipt(run_dir):
    with open(os.path.join(run_dir, "receipts", "renders.json")) as fh:
        return json.load(fh)


def frames_dir(viewer_dir, version):
    return os.path.join(viewer_dir, "frames", f"{TRACK}-{version}")


def plan_path(directory, plan_name, version, date):
    return os.path.join(directory, f"trackr-{TRACK}-{plan_name}-plan-{version}-{date}.png")


def composite_path(directory, name, version, date):
    return os.path.join(directory, f"trackr-{TRACK}-{name}-{version}-{date}.png")


def crop_path(directory, name, version, date):
    return os.path.join(directory, f"trackr-{TRACK}-{name}-crop-{version}-{date}.png")


def copy_path(directory, name, label, version, date):
    return os.path.join(directory, f"{name}-{label}-{version}-{date}.png")


def plan_targets(viewer_dir, version, date, plan_name, receipt, top_level):
    plan = [{"target": plan_path(viewer_dir, plan_name, version, date), "kind": "plan"}]
    if receipt is None:
        return plan
    frames = frames_dir(viewer_dir, version)
    for shot in receipt["shots"]:
        name = shot["shot"]
        full_directory = viewer_dir if name in top_level else frames
        plan.append({"target": composite_path(full_directory, name, version, date),
                     "kind": "composite", "shot": shot})
        plan.append({"target": crop_path(frames, name, version, date),
                     "kind": "crop", "shot": shot})
        for label, key in FRAME_COPIES:
            plan.append({"target": copy_path(frames, name, label, version, date),
                         "kind": "copy", "source": shot["frames"][key]["path"]})
    return plan


def game_to_utm(x, y):
    return AOI_EASTING + x * GAME_UNIT_METRES, AOI_NORTHING + y * GAME_UNIT_METRES


def ortho_georef(tags):
    """Return (tie_easting, tie_northing, scale_x, scale_y) from TIFF tags 33922 and 33550."""
    tie = tags[TIEPOINT_TAG]
    scale = tags[SCALE_TAG]
    return float(tie[3]), float(tie[4]), float(scale[0]), float(scale[1])


def ortho_pixel(georef, easting, northing):
    """Column and row of a UTM point in the ortho. Row 0 is north."""
    tie_x, tie_y, scale_x, scale_y = georef
    return (easting - tie_x) / scale_x, (tie_y - northing) / scale_y


def ortho_box(georef, easting, northing, half_metres):
    """Integer pixel box (x0, y0, x1, y1) of a square centred on the UTM point."""
    tie_x, tie_y, scale_x, scale_y = georef
    x0 = round((easting - half_metres - tie_x) / scale_x)
    y0 = round((tie_y - (northing + half_metres)) / scale_y)
    return x0, y0, x0 + round(2 * half_metres / scale_x), y0 + round(2 * half_metres / scale_y)


def panel_point(georef, box, side, easting, northing):
    col, row = ortho_pixel(georef, easting, northing)
    x0, y0, x1, y1 = box
    return (col - x0) * side / (x1 - x0), (row - y0) * side / (y1 - y0)


def centre_box(size, crop_side):
    width, height = size
    side = min(crop_side, width, height)
    x0 = (width - side) // 2
    y0 = (height - side) // 2
    return x0, y0, x0 + side, y0 + side


def stroke(draw, points, colour, width):
    if len(points) < 2:
        return
    draw.line(points, fill=colour, width=width, joint="curve")


def draw_crosshair(image, x, y):
    draw = ImageDraw.Draw(image)
    draw.line([(x - CROSSHAIR_ARM, y), (x + CROSSHAIR_ARM, y)], fill=CROSSHAIR_COLOR, width=CROSSHAIR_WIDTH)
    draw.line([(x, y - CROSSHAIR_ARM), (x, y + CROSSHAIR_ARM)], fill=CROSSHAIR_COLOR, width=CROSSHAIR_WIDTH)


def _local(tag):
    return tag.rsplit("}", 1)[-1]


def kml_utm_paths(path, element_name):
    """UTM point lists of every element_name (LineString or LinearRing) in a KML file."""
    paths = []
    for element in ET.parse(path).getroot().iter():
        if _local(element.tag) != element_name:
            continue
        text = next((child.text for child in element.iter() if _local(child.tag) == "coordinates"), None)
        if not text:
            continue
        points = []
        for token in text.split():
            lon, lat = (float(value) for value in token.split(",")[:2])
            points.append(to_utm(lon, lat))
        paths.append(points)
    return paths


def load_plan_inputs(inputs_dir):
    with open(os.path.join(inputs_dir, INVENTORY)) as fh:
        inventory = json.load(fh)
    return {
        "roads": kml_utm_paths(os.path.join(inputs_dir, NATIVE_ROADS_KML), "LineString"),
        "rings": kml_utm_paths(os.path.join(inputs_dir, BUILDINGS_KML), "LinearRing"),
        "sidewalks": [[tuple(point) for point in entry["points"]] for entry in inventory["polylines"]],
    }


def render_plan(ortho, plan_inputs, centre, half_metres, ppm, plan_name, date):
    georef = ortho_georef(ortho.tag_v2)
    easting, northing = centre
    box = ortho_box(georef, easting, northing, half_metres)
    side = round(2 * half_metres * ppm)
    plain = ortho.convert("RGB").crop(box).resize((side, side), Image.LANCZOS)

    def to_panel(point):
        return panel_point(georef, box, side, point[0], point[1])

    overlay = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    for points in plan_inputs["roads"]:
        stroke(draw, [to_panel(p) for p in points], ROAD_COLOR, ROAD_WIDTH)
    for ring in plan_inputs["rings"]:
        stroke(draw, [to_panel(p) for p in ring + ring[:1]], BUILDING_COLOR, BUILDING_WIDTH)
    for points in plan_inputs["sidewalks"]:
        stroke(draw, [to_panel(p) for p in points], SIDEWALK_COLOR, SIDEWALK_WIDTH)
    overlaid = Image.alpha_composite(plain.convert("RGBA"), overlay).convert("RGB")
    centre_panel = to_panel((easting, northing))
    draw_crosshair(plain, *centre_panel)
    draw_crosshair(overlaid, *centre_panel)
    header = f"{TITLE}, {plan_name}: {PLAN_HEADER_BODY}, {date}"
    return compose_panels(header, PLAN_CAPTIONS, plain, overlaid)


def compose_panels(header, captions, left, right):
    panel_top = HEADER_HEIGHT + HEADER_GAP
    width = MARGIN + left.width + GAP + right.width + MARGIN
    height = panel_top + max(left.height, right.height) + CAPTION_GAP + CAPTION_HEIGHT + BOTTOM_MARGIN
    canvas = Image.new("RGB", (width, height), BACKGROUND)
    draw = ImageDraw.Draw(canvas)
    draw.text((MARGIN, 14), header, fill=HEADER_COLOR, font=ImageFont.load_default(20))
    right_x = MARGIN + left.width + GAP
    canvas.paste(left, (MARGIN, panel_top))
    canvas.paste(right, (right_x, panel_top))
    caption_y = panel_top + max(left.height, right.height) + CAPTION_GAP
    font = ImageFont.load_default(16)
    draw.text((MARGIN, caption_y), captions[0], fill=CAPTION_COLOR, font=font)
    draw.text((right_x, caption_y), captions[1], fill=CAPTION_COLOR, font=font)
    return canvas


def render_shot(shot, panel, date, crop_side=None):
    before = Image.open(shot["frames"]["before"]["path"]).convert("RGB")
    after = Image.open(shot["frames"]["after"]["path"]).convert("RGB")
    if crop_side is None:
        left = before.resize((panel, panel), Image.LANCZOS)
        right = after.resize((panel, panel), Image.LANCZOS)
        suffix = ""
    else:
        box = centre_box(before.size, crop_side)
        left, right = before.crop(box), after.crop(box)
        suffix = "  1:1 crop"
    header = f"{TITLE}, {shot['shot']}: before (left) versus sidewalks on (right), {date}{suffix}"
    captions = ("before: frozen kit and paved package", "after: sidewalks added")
    return compose_panels(header, captions, left, right)


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def parse_centre(text):
    values = [float(value) for value in text.split(",")]
    if len(values) != 2:
        raise argparse.ArgumentTypeError("expected x,y in game units")
    return values[0], values[1]


def resolve_centre(args, receipt, parser):
    if args.plan_center is not None:
        return args.plan_center
    if receipt is None:
        return DEFAULT_PLAN_CENTER
    for shot in receipt["shots"]:
        if shot["shot"] == args.plan_name:
            return float(shot["lookAt"][0]), float(shot["lookAt"][1])
    parser.error(f"plan shot not found in proof receipt: {args.plan_name}")


def write_entries(plan, args, plan_data, ortho):
    for entry in plan:
        os.makedirs(os.path.dirname(entry["target"]), exist_ok=True)
        kind = entry["kind"]
        if kind == "copy":
            shutil.copyfile(entry["source"], entry["target"])
        elif kind == "plan":
            centre = game_to_utm(*args.resolved_centre)
            render_plan(ortho, plan_data, centre, args.plan_half_metres, args.plan_ppm,
                        args.plan_name, args.date).save(entry["target"])
        elif kind == "crop":
            render_shot(entry["shot"], args.panel, args.date, args.crop).save(entry["target"])
        else:
            render_shot(entry["shot"], args.panel, args.date).save(entry["target"])
    return [entry["target"] for entry in plan]


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", required=True)
    parser.add_argument("--viewer-dir", required=True)
    parser.add_argument("--date", required=True)
    parser.add_argument("--run")
    parser.add_argument("--ortho")
    parser.add_argument("--version", default="v1")
    parser.add_argument("--top-level", default=DEFAULT_TOP_LEVEL)
    parser.add_argument("--panel", type=int, default=1600)
    parser.add_argument("--crop", type=int, default=760)
    parser.add_argument("--plan-name", default=DEFAULT_PLAN_NAME)
    parser.add_argument("--plan-center", type=parse_centre)
    parser.add_argument("--plan-half-metres", type=float, default=90.0)
    parser.add_argument("--plan-ppm", type=float, default=5.0)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)
    receipt = load_receipt(args.run) if args.run else None
    top_level = tuple(name.strip() for name in args.top_level.split(",") if name.strip())
    if receipt is not None:
        known = {shot["shot"] for shot in receipt["shots"]}
        for name in top_level:
            if name not in known:
                parser.error(f"top-level shot not found in proof receipt: {name}")
    args.resolved_centre = resolve_centre(args, receipt, parser)
    args.ortho = args.ortho or os.path.join(args.inputs, DEFAULT_ORTHO)
    plan = plan_targets(args.viewer_dir, args.version, args.date, args.plan_name, receipt, top_level)
    if args.dry_run:
        for entry in plan:
            print(f"would write: {entry['target']}")
        return 0
    existing = [entry["target"] for entry in plan if os.path.exists(entry["target"])]
    if existing:
        for path in existing:
            print(f"exists: {path}")
        return 2
    plan_data = load_plan_inputs(args.inputs)
    ortho = Image.open(args.ortho)
    for target in write_entries(plan, args, plan_data, ortho):
        print(f"{target} {sha256_file(target)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
