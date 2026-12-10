#!/usr/bin/env python3
"""Compose viewer panels and evidence images from a paved-areas proof run (version 2).

Reads receipts/renders.json. For every ordinary shot it writes an off-versus-on composite, a 1:1
changed-area composite, and copies of the off, on, bare-off, bare-on and gate-mask frames.

Every top-down shot (name starts with "topdown-", one per overlay) gets only the raw frame copies,
under frames/r6-g2-paved-areas-<version>/topdown/, plus an ortho triptych: overlay off, overlay on,
and the 2022 BD ORTHO. The triptychs are also laid out on one contact sheet. lot-topdown gets a
top-level ortho compare when named in --top-level.

The ortho is warped piecewise affine over the proof's control lattice. The proof projects ground points
on a regular lattice (the step is detected per shot from the control points) at their terrain height, so
one homography cannot describe the frame. Each lattice
cell gives two triangles; each triangle maps frame pixels to world X, Y affinely, and the world point
goes to ortho pixels through the UTM georeference. Frame pixels that no triangle covers stay black.
A cell whose triangle flips or degenerates is skipped and reported (parallax folds on steep terrain);
a shot whose skipped cells exceed 2 percent of its complete cells is refused, and so is a shot with no
complete cell.

The occlusion diagnostic (<run>/frames/occlusion-diagnostic.png) is copied into the frames
directory, never to top level. A missing diagnostic refuses the job.

Placement: --top-level names go to the viewer directory, everything else to
frames/r6-g2-paved-areas-<version>/.

The script refuses to overwrite any target (exit 2, lists the existing paths) and refuses any
job whose plan fails validation (exit 2, nothing written). --dry-run prints the plan. Successful
writes report each path and its SHA-256, and each triptych prints its cells and frame coverage.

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
LATTICE_TOLERANCE = 1e-3
STEP_TOLERANCE = 1e-6
UV_CONFLICT_PX = 0.5
DEGENERATE_AREA_PX = 1e-6
SKIPPED_SHARE_LIMIT = 0.02
INSIDE_EPSILON = 1e-9
CONTROL_KEYS = ("x", "y", "u", "v")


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


def control_point_values(point):
    """Control point values keyed by lower-case name; the proof may write X, Y, U, V in capitals."""
    lowered = {str(key).lower(): value for key, value in point.items()}
    missing = [key for key in CONTROL_KEYS if key not in lowered]
    if missing:
        raise ComposeError(f"control point {point} is missing {', '.join(missing)}")
    return lowered


def signed_area(points):
    (x1, y1), (x2, y2), (x3, y3) = points
    return 0.5 * ((x2 - x1) * (y3 - y1) - (x3 - x1) * (y2 - y1))


def smallest_step(values):
    distinct = sorted({round(value, 6) for value in values})
    gaps = [later - earlier for earlier, later in zip(distinct, distinct[1:]) if later - earlier > STEP_TOLERANCE]
    return min(gaps) if gaps else None


def detect_lattice_step(shot, override=None):
    """The control lattice step of a shot: the smallest gap between distinct X values, which must equal the
    smallest gap between distinct Y values. An explicit override replaces detection."""
    if override is not None:
        return float(override)
    values = [control_point_values(point) for point in shot["groundControlPoints"]]
    step_x = smallest_step([float(value["x"]) for value in values])
    step_y = smallest_step([float(value["y"]) for value in values])
    if step_x is None or step_y is None:
        raise ComposeError(f"shot {shot['shot']}: no lattice step found in the control points")
    if abs(step_x - step_y) > STEP_TOLERANCE:
        raise ComposeError(f"shot {shot['shot']}: lattice step differs between X ({step_x:g}) and Y ({step_y:g})")
    return step_x


def lattice_grid(shot, step):
    """Control points indexed by lattice cell: (i, j) -> (u, v), with i = X / step and j = Y / step."""
    grid = {}
    for point in shot["groundControlPoints"]:
        values = control_point_values(point)
        x, y = float(values["x"]), float(values["y"])
        i, j = round(x / step), round(y / step)
        if abs(x / step - i) > LATTICE_TOLERANCE or abs(y / step - j) > LATTICE_TOLERANCE:
            raise ComposeError(f"shot {shot['shot']}: control point ({x}, {y}) is off the {step:g} unit lattice")
        uv = (float(values["u"]), float(values["v"]))
        previous = grid.get((i, j))
        if previous is not None and math.hypot(previous[0] - uv[0], previous[1] - uv[1]) > UV_CONFLICT_PX:
            raise ComposeError(f"shot {shot['shot']}: lattice point at ({i * step:g}, {j * step:g}) "
                               f"has two frame positions")
        grid[(i, j)] = uv
    return grid


def lattice_plan(shot, step=None):
    """Triangles for the complete lattice cells that project upright, with the skipped-cell count.

    A cell is skipped when either of its triangles is degenerate or flipped against the shot's majority
    orientation (parallax folds on steep terrain seen from above). A skipped cell's frame area is left
    unwarped. Refuses a shot with no complete cell, or whose skipped cells exceed SKIPPED_SHARE_LIMIT of
    its complete cells.
    """
    step = detect_lattice_step(shot, step)
    grid = lattice_grid(shot, step)
    cells = []
    for i, j in sorted(grid):
        quad = [(i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1)]
        if not all(corner in grid for corner in quad):
            continue
        triangles = []
        for indices in (quad[0:3], [quad[0], quad[2], quad[3]]):
            frame = np.array([grid[index] for index in indices], dtype=float)
            world = np.array([(index[0] * step, index[1] * step) for index in indices], dtype=float)
            triangles.append((frame, world, signed_area(frame), signed_area(world)))
        cells.append(((i * step, j * step), triangles))
    if not cells:
        raise ComposeError(f"shot {shot['shot']}: no complete lattice cell (needs four control points "
                           f"on a {step:g} unit cell)")
    signs = [1 if frame_area * world_area > 0 else -1
             for _, triangles in cells
             for _, _, frame_area, world_area in triangles
             if abs(frame_area) >= DEGENERATE_AREA_PX]
    reference = 1 if signs.count(1) >= signs.count(-1) else -1
    kept = []
    skipped = 0
    for origin, triangles in cells:
        upright = all(abs(frame_area) >= DEGENERATE_AREA_PX
                      and (1 if frame_area * world_area > 0 else -1) == reference
                      for _, _, frame_area, world_area in triangles)
        if not upright:
            skipped += 1
            continue
        for frame, world, _, _ in triangles:
            affine = np.linalg.solve(np.column_stack([frame, np.ones(3)]), world)
            kept.append({"frame": frame, "affine": affine, "cell": origin})
    share = skipped / len(cells)
    if share > SKIPPED_SHARE_LIMIT:
        raise ComposeError(f"shot {shot['shot']}: {skipped} of {len(cells)} complete cells ({100 * share:.1f}%) "
                           f"are flipped or degenerate, above the {100 * SKIPPED_SHARE_LIMIT:g}% limit")
    return {"triangles": kept, "cells": len(cells), "skipped": skipped, "step": step}


def lattice_triangles(shot, step=None):
    """(triangles, complete cells) for a shot; see lattice_plan for the skipped-cell rule."""
    plan = lattice_plan(shot, step)
    return plan["triangles"], plan["cells"]


def barycentric_inside(gx, gy, frame):
    (x1, y1), (x2, y2), (x3, y3) = frame
    determinant = (y2 - y3) * (x1 - x3) + (x3 - x2) * (y1 - y3)
    l1 = ((y2 - y3) * (gx - x3) + (x3 - x2) * (gy - y3)) / determinant
    l2 = ((y3 - y1) * (gx - x3) + (x1 - x3) * (gy - y3)) / determinant
    l3 = 1.0 - l1 - l2
    return (l1 >= -INSIDE_EPSILON) & (l2 >= -INSIDE_EPSILON) & (l3 >= -INSIDE_EPSILON)


def locate_world(triangles, u, v):
    """World (X, Y) of a frame point through the triangle that contains it, or None."""
    for triangle in triangles:
        if barycentric_inside(np.asarray(u, float), np.asarray(v, float), triangle["frame"]):
            world = np.array([u, v, 1.0]) @ triangle["affine"]
            return float(world[0]), float(world[1])
    return None


def sample_ortho(ortho, geo, world):
    """Bilinear ortho colours for world (X, Y) rows, through the UTM georeference. Outside is black."""
    easting = geo["originEasting"] + world[:, 0] * geo["metersPerGameUnit"]
    northing = geo["originNorthing"] + world[:, 1] * geo["metersPerGameUnit"]
    height, width = ortho.pixels.shape[:2]
    col = (easting - ortho.x0) / ortho.dx - 0.5
    row = (ortho.y0 - northing) / ortho.dy - 0.5
    valid = (col >= 0) & (col <= width - 1) & (row >= 0) & (row <= height - 1)
    col = np.clip(col, 0, width - 1)
    row = np.clip(row, 0, height - 1)
    c0 = np.floor(col).astype(int)
    r0 = np.floor(row).astype(int)
    c1 = np.minimum(c0 + 1, width - 1)
    r1 = np.minimum(r0 + 1, height - 1)
    fc = (col - c0)[:, None]
    fr = (row - r0)[:, None]
    pixels = ortho.pixels
    top = pixels[r0, c0] * (1 - fc) + pixels[r0, c1] * fc
    bottom = pixels[r1, c0] * (1 - fc) + pixels[r1, c1] * fc
    colours = top * (1 - fr) + bottom * fr
    colours[~valid] = 0
    return colours


def warp_ortho(triangles, geo, ortho, frame_size):
    """Frame-sized ortho warp, piecewise affine over the triangles. Returns (image, covered share)."""
    rgb = np.zeros((frame_size, frame_size, 3), dtype=np.float32)
    covered = np.zeros((frame_size, frame_size), dtype=bool)
    for triangle in triangles:
        frame = triangle["frame"]
        x0 = max(int(math.floor(frame[:, 0].min())), 0)
        x1 = min(int(math.ceil(frame[:, 0].max())), frame_size - 1)
        y0 = max(int(math.floor(frame[:, 1].min())), 0)
        y1 = min(int(math.ceil(frame[:, 1].max())), frame_size - 1)
        if x1 < x0 or y1 < y0:
            continue
        gx, gy = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
        inside = barycentric_inside(gx, gy, frame)
        if not inside.any():
            continue
        px, py = gx[inside], gy[inside]
        world = np.column_stack([px, py, np.ones_like(px)]) @ triangle["affine"]
        rows = np.rint(py - 0.5).astype(int)
        cols = np.rint(px - 0.5).astype(int)
        rgb[rows, cols] = sample_ortho(ortho, geo, world)
        covered[rows, cols] = True
    image = Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8))
    return image, float(covered.mean())


def copy_entries(shot, run, target_dir, version, date):
    name = shot["shot"]
    sources = [(kind, shot["frames"][key]["path"]) for kind, key in FRAME_KINDS]
    sources.append(("gate-masks", os.path.join(run, "frames", f"{name}-gate-masks.png")))
    return [{"kind": "copy", "source": source,
             "target": os.path.join(target_dir, f"{name}-{kind}-{version}-{date}.png")}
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


def ortho_plan(shot, geo, target, date, lattice_step=None):
    if not shot.get("groundControlPoints"):
        raise ComposeError(f"shot {shot['shot']} has no groundControlPoints")
    plan = lattice_plan(shot, lattice_step)
    return {"kind": "ortho", "shot": shot["shot"], "off": shot["frames"]["off"]["path"],
            "on": shot["frames"]["on"]["path"], "date": date, "target": target,
            "triangles": plan["triangles"], "cells": plan["cells"], "skipped": plan["skipped"],
            "step": plan["step"], "geo": geo}


def plan_targets(receipt, run, viewer_dir, version, date, top_level, lattice_step=None):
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
            plan.append(ortho_plan(shot, geo, os.path.join(directory, triptych_name(name, version, date)), date,
                                   lattice_step))
            topdown_shots.append(name)
        else:
            plan.extend(shot_entries(shot, run, viewer_dir, version, date, top_level))
    if ORTHO_COMPARE in top_level:
        lot = find_shot(receipt, LOT_TOP_SHOT)
        target = os.path.join(viewer_dir, f"trackr-{TRACK}-{ORTHO_COMPARE}-{version}-{date}.png")
        plan.append(ortho_plan(lot, geo, target, date, lattice_step))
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
    """The three panels of a triptych and the frame coverage share of the warped ortho."""
    off = Image.open(entry["off"]).convert("RGB")
    on = Image.open(entry["on"]).convert("RGB")
    warped, share = warp_ortho(entry["triangles"], entry["geo"], ortho, off.size[0])
    panels = [off.resize((panel, panel), Image.LANCZOS), on.resize((panel, panel), Image.LANCZOS),
              warped.resize((panel, panel), Image.LANCZOS)]
    return panels, share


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
    panels, _ = ortho_panels(entry, ortho, panel)
    return triptych(panels, entry["shot"], entry["date"], panel)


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
            panels, share = ortho_panels(entry, ortho, ortho_panel)
            skipped_share = 100 * entry["skipped"] / entry["cells"]
            print(f"coverage {entry['shot']}: step {entry['step']:g}, cells {entry['cells']}, "
                  f"skipped {entry['skipped']} ({skipped_share:.2f}%), frame coverage {100 * share:.1f}%")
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
    parser.add_argument("--lattice-step", type=float, default=None,
                        help="control lattice step in game units (default: detected from each shot)")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)
    receipt = load_receipt(args.run)
    top_level = tuple(name.strip() for name in args.top_level.split(",") if name.strip())
    known = {shot["shot"] for shot in receipt["shots"]} | {ORTHO_COMPARE}
    for name in top_level:
        if name not in known:
            parser.error(f"top-level shot not found in proof receipt: {name}")
    try:
        plan = plan_targets(receipt, args.run, args.viewer_dir, args.version, args.date, top_level,
                            args.lattice_step)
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
