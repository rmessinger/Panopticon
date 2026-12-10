#!/usr/bin/env python3
"""Compose viewer panels and evidence images from a paved-areas proof run (version 2).

Reads receipts/renders.json. For every ordinary shot it writes an off-versus-on composite, a 1:1
changed-area composite, and copies of the off, on, bare-off, bare-on and gate-mask frames.

Every top-down shot (name starts with "topdown-", one per overlay) gets only the raw frame copies,
under frames/r6-g2-paved-areas-<version>/topdown/, plus an ortho triptych (overlay off, overlay on,
the 2022 BD ORTHO warped to the frame through the shot's ground control points). The triptychs are
also laid out on one contact sheet. lot-topdown gets a top-level ortho compare when named in
--top-level.

The occlusion diagnostic (<run>/frames/occlusion-diagnostic.png) is copied into the frames
directory, never to top level. A missing diagnostic refuses the job.

Placement: --top-level names go to the viewer directory, everything else to
frames/r6-g2-paved-areas-<version>/.

The script refuses to overwrite any target (exit 2, lists the existing paths), refuses a missing
diagnostic or a shot without ground control points (exit 2, nothing written), and refuses a fit whose
residual exceeds 2 px RMS. --dry-run prints the plan. Successful writes report each path and SHA-256.

Usage:
    python3 scripts/r6-g2-paved-areas/compose_paved_areas.py
        --run <run dir> --viewer-dir <dir> --date 20261210 [--version v2]
        [--top-level aerial,parking-closeup,pedestrian-closeup,ortho-compare]
        [--inputs <inputs-v2 dir>] [--panel 1600] [--ortho-panel 1200] [--crop 760] [--dry-run]
"""

import argparse
import hashlib
import json
import math
import os
import shutil
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "geo"))
from sedan_paved_areas_inputs import read_ortho  # noqa: E402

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
DEFAULT_VERSION = "v2"
DEFAULT_TOP_LEVEL = "aerial,parking-closeup,pedestrian-closeup,ortho-compare"
ORTHO_COMPARE = "ortho-compare"
LOT_TOP_SHOT = "lot-topdown"
TOPDOWN_PREFIX = "topdown-"
ORTHO_PATH = "prepared/sedan-ortho-32631.tif"
ORTHO_RMS_LIMIT_PX = 2.0
OCCLUSION_SOURCE = "occlusion-diagnostic.png"
FRAME_KINDS = (("paved-off", "off"), ("paved-on", "on"), ("bare-off", "bareOff"), ("bare-on", "bareOn"))
CELL_WIDTH = 600
PANEL_GAP = 3
PANEL_WIDTH = (CELL_WIDTH - 2 * PANEL_GAP) // 3
SHEET_COLUMNS = 3
SHEET_MARGIN = 8
SHEET_GUTTER = 8
SHEET_HEADER = 56
LABEL_HEIGHT = 22


class ComposeError(Exception):
    pass


def load_receipt(run_dir):
    with open(os.path.join(run_dir, "receipts", "renders.json"), encoding="utf-8") as fh:
        return json.load(fh)


def default_inputs(run_dir):
    return os.path.join(os.path.dirname(os.path.abspath(run_dir)), "inputs-v2")


def composite_path(target_dir, name, version, date, crop):
    middle = f"{name}-crop-{version}" if crop else f"{name}-{version}"
    return os.path.join(target_dir, f"trackr-{TRACK}-{middle}-{date}.png")


def frames_dir(viewer_dir, version):
    return os.path.join(viewer_dir, "frames", f"{TRACK}-{version}")


def triptych_name(shot_name, version, date):
    return f"trackr-{TRACK}-{shot_name}-ortho-{version}-{date}.png"


def sheet_name(version, date):
    return f"trackr-{TRACK}-topdown-ortho-sheet-{version}-{date}.png"


def normalisation(points):
    mean = points.mean(axis=0)
    spread = np.sqrt(((points - mean) ** 2).sum(axis=1)).mean()
    if spread == 0:
        raise ComposeError("ground control points are all identical")
    scale = np.sqrt(2.0) / spread
    return np.array([[scale, 0.0, -scale * mean[0]], [0.0, scale, -scale * mean[1]], [0.0, 0.0, 1.0]])


def apply_homography(matrix, points):
    homogeneous = np.column_stack([points, np.ones(len(points))]) @ matrix.T
    return homogeneous[:, :2] / homogeneous[:, 2:3]


def fit_homography(frame_points, world_points):
    """Least-squares homography from frame pixels to world XY, with Hartley normalisation."""
    uv = np.asarray(frame_points, dtype=float)
    xy = np.asarray(world_points, dtype=float)
    if len(uv) < 4:
        raise ComposeError("at least four ground control points are required")
    tu, tx = normalisation(uv), normalisation(xy)
    pu, px = apply_homography(tu, uv), apply_homography(tx, xy)
    rows, rhs = [], []
    for (u, v), (x, y) in zip(pu, px):
        rows.append([u, v, 1, 0, 0, 0, -x * u, -x * v])
        rhs.append(x)
        rows.append([0, 0, 0, u, v, 1, -y * u, -y * v])
        rhs.append(y)
    matrix = np.asarray(rows)
    if np.linalg.matrix_rank(matrix) < 8:
        raise ComposeError("ground control points are degenerate")
    solution = np.linalg.lstsq(matrix, np.asarray(rhs), rcond=None)[0]
    normalised = np.append(solution, 1.0).reshape(3, 3)
    homography = np.linalg.inv(tx) @ normalised @ tu
    return homography / homography[2, 2]


def residual_px_rms(homography, frame_points, world_points):
    predicted = apply_homography(np.linalg.inv(homography), np.asarray(world_points, dtype=float))
    error = predicted - np.asarray(frame_points, dtype=float)
    return float(np.sqrt((error ** 2).sum(axis=1).mean()))


CONTROL_KEYS = ("x", "y", "u", "v")


def control_point_values(point):
    """Control point values keyed by lower-case name; the proof may write X, Y, U, V in capitals."""
    lowered = {str(key).lower(): value for key, value in point.items()}
    missing = [key for key in CONTROL_KEYS if key not in lowered]
    if missing:
        raise ComposeError(f"control point {point} is missing {', '.join(missing)}")
    return lowered


def shot_homography(shot):
    points = shot.get("groundControlPoints")
    if not points:
        raise ComposeError(f"shot {shot['shot']} has no groundControlPoints")
    values = [control_point_values(point) for point in points]
    frame = [(value["u"], value["v"]) for value in values]
    world = [(value["x"], value["y"]) for value in values]
    homography = fit_homography(frame, world)
    rms = residual_px_rms(homography, frame, world)
    if rms > ORTHO_RMS_LIMIT_PX:
        raise ComposeError(f"shot {shot['shot']} ground control fit residual {rms:.3f} px RMS exceeds "
                           f"{ORTHO_RMS_LIMIT_PX} px")
    return homography


def frame_to_ortho(homography, geo, ortho):
    """Frame pixels to ortho pixels: world to UTM (geo), then UTM to the ortho georeference."""
    origin_e, origin_n = geo["originEasting"], geo["originNorthing"]
    scale = geo["metersPerGameUnit"]
    world_to_utm = np.array([[scale, 0.0, origin_e], [0.0, scale, origin_n], [0.0, 0.0, 1.0]])
    utm_to_ortho = np.array([[1.0 / ortho.dx, 0.0, -ortho.x0 / ortho.dx],
                             [0.0, -1.0 / ortho.dy, ortho.y0 / ortho.dy],
                             [0.0, 0.0, 1.0]])
    return utm_to_ortho @ world_to_utm @ homography


def perspective_coefficients(frame_to_ortho_matrix, panel, frame):
    """PIL PERSPECTIVE coefficients mapping output (panel) pixels to ortho pixels."""
    scale = frame / panel
    matrix = frame_to_ortho_matrix @ np.diag([scale, scale, 1.0])
    matrix = matrix / matrix[2, 2]
    return tuple(float(value) for value in (matrix[0, 0], matrix[0, 1], matrix[0, 2],
                                            matrix[1, 0], matrix[1, 1], matrix[1, 2],
                                            matrix[2, 0], matrix[2, 1]))


def warp_ortho(ortho, frame_to_ortho_matrix, panel, frame):
    image = Image.fromarray(ortho.pixels)
    coefficients = perspective_coefficients(frame_to_ortho_matrix, panel, frame)
    return image.transform((panel, panel), Image.Transform.PERSPECTIVE, coefficients,
                           resample=Image.Resampling.BICUBIC)


def copy_entries(shot, run, target_dir, version, date):
    name = shot["shot"]
    sources = [(kind, shot["frames"][key]["path"]) for kind, key in FRAME_KINDS]
    sources.append(("gate-masks", os.path.join(run, "frames", f"{name}-gate-masks.png")))
    return [{"kind": "copy", "source": source, "target": os.path.join(target_dir, f"{name}-{kind}-{version}-{date}.png")}
            for kind, source in sources]


def shot_entries(shot, run, viewer_dir, version, date, top_level):
    name = shot["shot"]
    off = shot["frames"]["off"]["path"]
    on = shot["frames"]["on"]["path"]
    directory = frames_dir(viewer_dir, version)
    composite_directory = viewer_dir if name in top_level else directory
    entries = [
        {"kind": "composite", "target": composite_path(composite_directory, name, version, date, False),
         "shot": name, "off": off, "on": on, "date": date, "crop": False},
        {"kind": "crop", "target": composite_path(directory, name, version, date, True),
         "shot": name, "off": off, "on": on, "date": date, "crop": True},
    ]
    return entries + copy_entries(shot, run, directory, version, date)


def find_shot(receipt, name):
    for shot in receipt["shots"]:
        if shot["shot"] == name:
            return shot
    raise ComposeError(f"shot {name} is missing from the proof receipt")


def ortho_plan(shot, geo, target, date):
    return {"kind": "ortho", "shot": shot["shot"], "off": shot["frames"]["off"]["path"],
            "on": shot["frames"]["on"]["path"], "date": date, "target": target,
            "homography": shot_homography(shot), "geo": geo}


def plan_targets(receipt, run, viewer_dir, version, date, top_level):
    if "geospatialTransform" not in receipt:
        raise ComposeError("proof receipt has no geospatialTransform")
    geo = receipt["geospatialTransform"]
    directory = frames_dir(viewer_dir, version)
    topdown_directory = os.path.join(directory, "topdown")
    plan = []
    topdown_shots = []
    for shot in receipt["shots"]:
        name = shot["shot"]
        if name.startswith(TOPDOWN_PREFIX):
            plan.extend(copy_entries(shot, run, topdown_directory, version, date))
            plan.append(ortho_plan(shot, geo, os.path.join(directory, triptych_name(name, version, date)), date))
            topdown_shots.append(name)
        else:
            plan.extend(shot_entries(shot, run, viewer_dir, version, date, top_level))
    if ORTHO_COMPARE in top_level:
        lot = find_shot(receipt, LOT_TOP_SHOT)
        target = os.path.join(viewer_dir, f"trackr-{TRACK}-{ORTHO_COMPARE}-{version}-{date}.png")
        plan.append(ortho_plan(lot, geo, target, date))
    if topdown_shots:
        plan.append({"kind": "sheet", "shots": topdown_shots, "date": date,
                     "target": os.path.join(directory, sheet_name(version, date))})
    occlusion = os.path.join(run, "frames", OCCLUSION_SOURCE)
    if not os.path.exists(occlusion):
        raise ComposeError(f"occlusion diagnostic missing: {occlusion}")
    plan.append({"kind": "copy", "source": occlusion,
                 "target": os.path.join(directory, f"occlusion-diagnostic-{version}-{date}.png")})
    return plan


def crop_box(frame_size, changed, crop):
    width, height = frame_size
    side = min(crop, width, height)
    if changed:
        cx = (changed[0] + changed[2]) // 2
        cy = (changed[1] + changed[3]) // 2
    else:
        cx, cy = width // 2, height // 2
    x0 = min(max(cx - side // 2, 0), width - side)
    y0 = min(max(cy - side // 2, 0), height - side)
    return x0, y0, x0 + side, y0 + side


def changed_bounds(off, on):
    difference = ImageChops.difference(off, on)
    red, green, blue = difference.split()
    return ImageChops.lighter(ImageChops.lighter(red, green), blue).getbbox()


def build_composite(entry, panel, crop_side):
    off = Image.open(entry["off"]).convert("RGB")
    on = Image.open(entry["on"]).convert("RGB")
    is_crop = entry["crop"]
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
              f"Sedan paved areas (WP1149), {entry['shot']}: paving off (left) versus on (right), "
              f"{entry['date']}{suffix}",
              fill=HEADER_COLOR, font=ImageFont.load_default(20))
    canvas.paste(left, (MARGIN, panel_top))
    right_x = MARGIN + panel_size + GAP
    canvas.paste(right, (right_x, panel_top))
    caption_y = panel_top + panel_size + CAPTION_GAP
    font = ImageFont.load_default(16)
    draw.text((MARGIN, caption_y), "paving off", fill=CAPTION_COLOR, font=font)
    draw.text((right_x, caption_y), "paving on", fill=CAPTION_COLOR, font=font)
    return canvas


def ortho_panels(entry, ortho, panel):
    """The three panels of a triptych: overlay off, overlay on, and the warped BD ORTHO."""
    off = Image.open(entry["off"]).convert("RGB")
    on = Image.open(entry["on"]).convert("RGB")
    frame = off.size[0]
    warped = warp_ortho(ortho, frame_to_ortho(entry["homography"], entry["geo"], ortho), panel, frame)
    return [off.resize((panel, panel), Image.LANCZOS), on.resize((panel, panel), Image.LANCZOS), warped]


def triptych(panels, shot_name, date, panel):
    captions = ["overlay off", "overlay on", "BD ORTHO 2022 (IGN), warped to the ground plane"]
    panel_top = HEADER_HEIGHT + HEADER_GAP
    width = MARGIN + 3 * panel + 2 * GAP + MARGIN
    height = panel_top + panel + CAPTION_GAP + CAPTION_HEIGHT + BOTTOM_MARGIN
    canvas = Image.new("RGB", (width, height), BACKGROUND)
    draw = ImageDraw.Draw(canvas)
    draw.text((MARGIN, 14),
              f"Sedan parking overlay (WP1149), {shot_name}: overlay off | overlay on | "
              f"BD ORTHO 2022 (IGN), {date}",
              fill=HEADER_COLOR, font=ImageFont.load_default(20))
    font = ImageFont.load_default(16)
    for index, (image, caption) in enumerate(zip(panels, captions)):
        x = MARGIN + index * (panel + GAP)
        canvas.paste(image, (x, panel_top))
        draw.text((x, panel_top + panel + CAPTION_GAP), caption, fill=CAPTION_COLOR, font=font)
    return canvas


def build_ortho_compare(entry, ortho, panel):
    return triptych(ortho_panels(entry, ortho, panel), entry["shot"], entry["date"], panel)


def sheet_layout(count):
    """Sheet width, number of rows and height for count cells, three per row."""
    width = 2 * SHEET_MARGIN + SHEET_COLUMNS * CELL_WIDTH + (SHEET_COLUMNS - 1) * SHEET_GUTTER
    rows = max(1, math.ceil(count / SHEET_COLUMNS))
    cell_height = LABEL_HEIGHT + PANEL_WIDTH
    height = SHEET_MARGIN + SHEET_HEADER + rows * cell_height + (rows - 1) * SHEET_GUTTER + SHEET_MARGIN
    return width, rows, height


def build_sheet(cells, date):
    """Cells are (label, [overlay off, overlay on, warped ortho]) with PANEL_WIDTH square panels."""
    width, rows, height = sheet_layout(len(cells))
    canvas = Image.new("RGB", (width, height), BACKGROUND)
    draw = ImageDraw.Draw(canvas)
    draw.text((SHEET_MARGIN, SHEET_MARGIN),
              f"Sedan parking overlays (WP1149), top-down ortho compare, {date}",
              fill=HEADER_COLOR, font=ImageFont.load_default(20))
    draw.text((SHEET_MARGIN, SHEET_MARGIN + 30),
              "overlay off | overlay on | BD ORTHO 2022 (IGN), warped to the ground plane",
              fill=CAPTION_COLOR, font=ImageFont.load_default(14))
    label_font = ImageFont.load_default(14)
    cell_height = LABEL_HEIGHT + PANEL_WIDTH
    for index, (label, panels) in enumerate(cells):
        row, column = divmod(index, SHEET_COLUMNS)
        x0 = SHEET_MARGIN + column * (CELL_WIDTH + SHEET_GUTTER)
        y0 = SHEET_MARGIN + SHEET_HEADER + row * (cell_height + SHEET_GUTTER)
        draw.text((x0, y0 + 3), label, fill=HEADER_COLOR, font=label_font)
        for position, panel in enumerate(panels):
            canvas.paste(panel, (x0 + position * (PANEL_WIDTH + PANEL_GAP), y0 + LABEL_HEIGHT))
    return canvas


def execute_plan(plan, panel, crop, ortho_panel, inputs):
    for directory in sorted({os.path.dirname(entry["target"]) for entry in plan}):
        os.makedirs(directory, exist_ok=True)
    ortho = None
    thumbnails = {}
    for entry in plan:
        kind = entry["kind"]
        if kind == "copy":
            shutil.copyfile(entry["source"], entry["target"])
        elif kind == "ortho":
            if ortho is None:
                ortho = read_ortho(Path(inputs) / ORTHO_PATH)
            panels = ortho_panels(entry, ortho, ortho_panel)
            triptych(panels, entry["shot"], entry["date"], ortho_panel).save(entry["target"])
            if entry["shot"].startswith(TOPDOWN_PREFIX):
                thumbnails[entry["shot"]] = [image.resize((PANEL_WIDTH, PANEL_WIDTH), Image.LANCZOS)
                                             for image in panels]
        elif kind == "sheet":
            cells = [(shot[len(TOPDOWN_PREFIX):], thumbnails[shot]) for shot in entry["shots"]]
            build_sheet(cells, entry["date"]).save(entry["target"])
        else:
            build_composite(entry, panel, crop).save(entry["target"])
    return [entry["target"] for entry in plan]


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--run", required=True)
    parser.add_argument("--viewer-dir", required=True)
    parser.add_argument("--date", required=True)
    parser.add_argument("--version", default=DEFAULT_VERSION)
    parser.add_argument("--top-level", default=DEFAULT_TOP_LEVEL)
    parser.add_argument("--inputs", default=None, help="inputs-v2 directory (default: next to the run directory)")
    parser.add_argument("--panel", type=int, default=1600)
    parser.add_argument("--ortho-panel", type=int, default=1200)
    parser.add_argument("--crop", type=int, default=760)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)
    receipt = load_receipt(args.run)
    top_level = tuple(name.strip() for name in args.top_level.split(",") if name.strip())
    known = {shot["shot"] for shot in receipt["shots"]} | {ORTHO_COMPARE}
    for name in top_level:
        if name not in known:
            parser.error(f"top-level shot not found in proof receipt: {name}")
    try:
        plan = plan_targets(receipt, args.run, args.viewer_dir, args.version, args.date, top_level)
    except ComposeError as error:
        print(f"refused: {error}", file=sys.stderr)
        return 2
    if args.dry_run:
        for entry in plan:
            print(f"would write: {entry['target']}")
        return 0
    existing = [entry["target"] for entry in plan if os.path.exists(entry["target"])]
    if existing:
        for path in existing:
            print(f"exists: {path}")
        return 2
    inputs = args.inputs or default_inputs(args.run)
    if any(entry["kind"] == "ortho" for entry in plan) and not os.path.exists(Path(inputs) / ORTHO_PATH):
        print(f"refused: ortho not found: {Path(inputs) / ORTHO_PATH}", file=sys.stderr)
        return 2
    for target in execute_plan(plan, args.panel, args.crop, args.ortho_panel, inputs):
        print(f"{target} {sha256_file(target)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
