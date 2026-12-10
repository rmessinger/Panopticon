#!/usr/bin/env python3
"""Plan-over-ortho evidence: native roads coloured by their clipping decision, one panel per parking lot.

Each panel is a 2022 BD ORTHO crop with a 40 m margin at 5 px per metre (downscaled with LANCZOS when a
side would exceed 1400 px). Parking lots are white outlined with a dark edge; squares are cyan dashed
outlines. Native roads are coloured by decision:
  untouched                     thin grey
  kept-edge                     green
  kept-bridge                   blue
  kept-importance               purple
  clipped, removed inside part  red
  clipped, retained outside     orange (a run of at least minPieceMeters that survives as a piece)
Kept and decision roads are 5 px wide with a 1 px dark outline.

Outputs in --out-dir: one PNG per lot, a contact sheet with a legend, and a JSON listing each panel with
its lengths. Lengths are inside the panel's own lot: removed (roads with decision removed), clipped (roads
with decision clipped), kept inside (kept-* roads). Refuses to overwrite any output (exit 2).

Usage:
    python3 scripts/r6-g2-paved-areas/plot_lot_roads_over_ortho.py
        --inputs <inputs-v2 dir> --out-dir <dir> --date 20261210 [--version v2] [--lot <id> ...]
"""

import argparse
import hashlib
import json
import math
import os
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "geo"))
from sedan_lot_road_clipping import DECISIONS, read_lots, read_roads, road_runs  # noqa: E402
from sedan_paved_areas_inputs import polygon_area, read_ortho  # noqa: E402

SCALE_PX_PER_METRE = 5.0
MARGIN_METRES = 40.0
MAX_SIDE_PX = 1400
SHEET_CELL_WIDTH = 520
SHEET_COLUMNS = 4
SHEET_GAP = 12
SHEET_MARGIN = 8
LEGEND_HEIGHT = 96
TITLE_HEIGHT = 56
TITLE_START_SIZE = 18
TITLE_FLOOR_SIZE = 8
TITLE_INSET = 10
TITLE_LINE_PAD = 6
ORTHO_PATH = "prepared/sedan-ortho-32631.tif"
PARKING_PATH = "prepared/sedan-proof-parking.kml"
SQUARES_PATH = "prepared/sedan-proof-pedestrian.kml"
ROADS_PATH = "prepared/sedan-native-roads.kml"
RECEIPT_PATH = "road-clipping.json"
DEFAULT_VERSION = "v2"

BACKGROUND = (24, 24, 28)
WHITE = (255, 255, 255)
DARK = (20, 20, 20)
CYAN = (0, 230, 230)
GREY = (150, 150, 150)
GREEN = (40, 200, 60)
BLUE = (40, 110, 255)
PURPLE = (170, 60, 220)
RED = (230, 30, 30)
ORANGE = (255, 140, 0)
TEXT = (235, 240, 245)

ROAD_COLOURS = {
    "untouched": GREY,
    "kept-bridge": BLUE,
    "kept-importance": PURPLE,
    "kept-edge": GREEN,
    "clipped": ORANGE,
    "removed": RED,
}
LEGEND = (
    ("untouched road", GREY),
    ("kept-edge", GREEN),
    ("kept-bridge", BLUE),
    ("kept-importance", PURPLE),
    ("clipped: inside part removed (red), retained outside part (orange)", ORANGE),
    ("removed", RED),
    ("parking lot outline (white)", WHITE),
    ("square outline (cyan, dashed)", CYAN),
)


def decision_colour(decision):
    return ROAD_COLOURS["untouched" if decision is None else decision]


def run_colour(decision, inside, length, min_piece_metres):
    """Colour of one run of a road with the given decision (None means untouched)."""
    if decision is None:
        return GREY
    if decision in ("clipped", "removed"):
        if inside:
            return RED
        return ORANGE if length >= min_piece_metres else RED
    return ROAD_COLOURS[decision]


def run_colours(decision, runs, min_piece_metres):
    """Colours of a road's runs in line order, for runs given as (inside, points)."""
    return [run_colour(decision, inside, polyline_length(points), min_piece_metres) for inside, points in runs]


def polyline_length(points):
    return sum(math.hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(points, points[1:]))


def ring_extent(rings):
    xs = [x for ring in rings for x, _ in ring]
    ys = [y for ring in rings for _, y in ring]
    return min(xs), min(ys), max(xs), max(ys)


def panel_extent(lot):
    xmin, ymin, xmax, ymax = ring_extent([lot.outer])
    return xmin - MARGIN_METRES, ymin - MARGIN_METRES, xmax + MARGIN_METRES, ymax + MARGIN_METRES


def boxes_overlap(a, b):
    return a[0] <= b[2] and b[0] <= a[2] and a[1] <= b[3] and b[1] <= a[3]


def panel_sizes(extent):
    """Full-scale size at 5 px per metre, and the final size after LANCZOS downscaling when needed."""
    width = round((extent[2] - extent[0]) * SCALE_PX_PER_METRE)
    height = round((extent[3] - extent[1]) * SCALE_PX_PER_METRE)
    largest = max(width, height)
    if largest <= MAX_SIDE_PX:
        return (width, height), (width, height)
    factor = MAX_SIDE_PX / largest
    return (width, height), (round(width * factor), round(height * factor))


def ortho_panel(ortho, extent, full_size):
    xmin, ymin, xmax, ymax = extent
    sx = full_size[0] / (xmax - xmin)
    sy = full_size[1] / (ymax - ymin)
    coefficients = (1.0 / (sx * ortho.dx), 0.0, (xmin - ortho.x0) / ortho.dx,
                    0.0, 1.0 / (sy * ortho.dy), (ortho.y0 - ymax) / ortho.dy)
    image = Image.fromarray(ortho.pixels)
    return image.transform(full_size, Image.Transform.AFFINE, coefficients, resample=Image.Resampling.BICUBIC)


def to_pixels(points, extent, size):
    xmin, _, _, ymax = extent
    sx = size[0] / (extent[2] - xmin)
    sy = size[1] / (ymax - extent[1])
    return [((x - xmin) * sx, (ymax - y) * sy) for x, y in points]


def dashed(draw, points, colour, width, dash=10.0, gap=6.0):
    for a, b in zip(points, points[1:]):
        length = math.hypot(b[0] - a[0], b[1] - a[1])
        if length == 0:
            continue
        t = 0.0
        while t < length:
            end = min(t + dash, length)
            f0, f1 = t / length, end / length
            draw.line([(a[0] + (b[0] - a[0]) * f0, a[1] + (b[1] - a[1]) * f0),
                       (a[0] + (b[0] - a[0]) * f1, a[1] + (b[1] - a[1]) * f1)], fill=colour, width=width)
            t += dash + gap


def closed(ring):
    return list(ring) + [ring[0]]


def road_entries(roads, all_lots, decisions, min_piece):
    """Per road: decision, and its runs against all parking lots as (inside, 2-D points) with colours."""
    entries = []
    for road in roads:
        record = decisions.get(road.id)
        decision = record["decision"] if record else None
        runs = [(inside, [(x, y) for x, y, _ in points]) for inside, points in road_runs(road, all_lots)]
        entries.append({"id": road.id, "road": road, "decision": decision, "runs": runs,
                        "colours": run_colours(decision, runs, min_piece)})
    return entries


def draw_panel(lot, all_lots, squares, entries, ortho, full_size, final_size):
    extent = panel_extent(lot)
    image = ortho_panel(ortho, extent, full_size)
    if final_size != full_size:
        image = image.resize(final_size, Image.LANCZOS)
    draw = ImageDraw.Draw(image)
    visible = [entry for entry in entries if any(
        boxes_overlap(ring_extent([points]), extent) for _, points in entry["runs"])]
    for entry in visible:
        if entry["decision"] is None:
            for (inside, points), colour in zip(entry["runs"], entry["colours"]):
                draw.line(to_pixels(points, extent, final_size), fill=colour, width=1)
    for other in all_lots:
        if boxes_overlap(ring_extent([other.outer]), extent):
            for ring in [other.outer, *other.holes]:
                pixels = to_pixels(closed(ring), extent, final_size)
                draw.line(pixels, fill=DARK, width=4)
                draw.line(pixels, fill=WHITE, width=2)
    for square in squares:
        if boxes_overlap(ring_extent([square.outer]), extent):
            for ring in [square.outer, *square.holes]:
                dashed(draw, to_pixels(closed(ring), extent, final_size), CYAN, 2)
    coloured = []
    for entry in visible:
        if entry["decision"] is None:
            continue
        for (inside, points), colour in zip(entry["runs"], entry["colours"]):
            coloured.append((to_pixels(points, extent, final_size), colour))
    for pixels, _ in coloured:
        draw.line(pixels, fill=DARK, width=7)
    for pixels, colour in coloured:
        draw.line(pixels, fill=colour, width=5)
    return image


def lot_lengths(lot, entries):
    """Inside-lot lengths for roads touching this lot, by decision group."""
    totals = {"removed": 0.0, "clipped": 0.0, "keptInside": 0.0}
    touching = {}
    for entry in entries:
        if entry["decision"] is None:
            continue
        inside = sum(polyline_length(points) for flag, points in road_runs_for(entry, [lot]) if flag)
        if inside == 0:
            continue
        group = "keptInside" if entry["decision"].startswith("kept-") else entry["decision"]
        totals[group] += inside
        touching[entry["decision"]] = touching.get(entry["decision"], 0) + 1
    return totals, touching


def road_runs_for(entry, lots):
    return road_runs(entry["road"], lots)


def title_lines(lot, area, totals):
    return [f"{lot.id}    area {area:,.0f} m2",
            f"removed {totals['removed']:.1f} m    kept inside {totals['keptInside']:.1f} m    "
            f"clipped {totals['clipped']:.1f} m"]


def fitted_size(lines, max_width):
    """Largest title font size, stepping down one size at a time, at which every line fits max_width."""
    size = TITLE_START_SIZE
    while size > TITLE_FLOOR_SIZE and any(
            ImageFont.load_default(size).getlength(line) > max_width for line in lines):
        size -= 1
    return size


def compose_panel(lines, image):
    size = fitted_size(lines, image.width - 2 * TITLE_INSET)
    font = ImageFont.load_default(size)
    canvas = Image.new("RGB", (image.width, image.height + TITLE_HEIGHT), BACKGROUND)
    canvas.paste(image, (0, TITLE_HEIGHT))
    draw = ImageDraw.Draw(canvas)
    draw.text((TITLE_INSET, TITLE_LINE_PAD), lines[0], fill=TEXT, font=font)
    draw.text((TITLE_INSET, TITLE_LINE_PAD + size + TITLE_LINE_PAD), lines[1], fill=TEXT, font=font)
    return canvas


def contact_sheet(cells):
    """Cells are (title lines, untitled panel image). Titles share one font size that fits every cell."""
    size = min(fitted_size(lines, SHEET_CELL_WIDTH) for lines, _ in cells)
    font = ImageFont.load_default(size)
    line_step = size + TITLE_LINE_PAD
    header = line_step + size + TITLE_LINE_PAD
    scaled = []
    for lines, image in cells:
        if image.width > SHEET_CELL_WIDTH:
            factor = SHEET_CELL_WIDTH / image.width
            image = image.resize((SHEET_CELL_WIDTH, round(image.height * factor)), Image.LANCZOS)
        scaled.append((lines, image))
    rows = [scaled[index:index + SHEET_COLUMNS] for index in range(0, len(scaled), SHEET_COLUMNS)]
    row_heights = [header + max(image.height for _, image in row) for row in rows]
    width = 2 * SHEET_MARGIN + SHEET_COLUMNS * SHEET_CELL_WIDTH + (SHEET_COLUMNS - 1) * SHEET_GAP
    rows_height = sum(row_heights) + (len(rows) - 1) * SHEET_GAP
    legend_y = SHEET_MARGIN + rows_height + SHEET_GAP
    height = legend_y + LEGEND_HEIGHT + SHEET_MARGIN
    sheet = Image.new("RGB", (width, height), BACKGROUND)
    draw = ImageDraw.Draw(sheet)
    y = SHEET_MARGIN
    for row, row_height in zip(rows, row_heights):
        for column, (lines, image) in enumerate(row):
            x = SHEET_MARGIN + column * (SHEET_CELL_WIDTH + SHEET_GAP)
            draw.text((x, y), lines[0], fill=TEXT, font=font)
            draw.text((x, y + line_step), lines[1], fill=TEXT, font=font)
            sheet.paste(image, (x, y + header))
        y += row_height + SHEET_GAP
    legend_font = ImageFont.load_default(14)
    column_width = (width - 2 * SHEET_MARGIN) // 2
    for index, (label, colour) in enumerate(LEGEND):
        column, row = index % 2, index // 2
        x = SHEET_MARGIN + column * column_width
        ly = legend_y + row * 22
        draw.rectangle([x, ly + 4, x + 14, ly + 18], fill=colour)
        draw.text((x + 22, ly + 3), label, fill=TEXT, font=legend_font)
    return sheet


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def load_decisions(path):
    with open(path, encoding="utf-8") as fh:
        receipt = json.load(fh)
    return {record["id"]: record for record in receipt["decisions"]}, receipt["rules"]["minPieceMeters"]


def output_names(lots, version, date, out_dir):
    sheet = f"trackr-r6-g2-paved-areas-lot-roads-plan-{version}-{date}.png"
    json_name = f"lot-roads-plan-{version}-{date}.json"
    panels = {lot.id: f"lot-roads-plan-{lot.id}-{version}-{date}.png" for lot in lots}
    targets = [os.path.join(out_dir, name) for name in panels.values()]
    targets += [os.path.join(out_dir, sheet), os.path.join(out_dir, json_name)]
    return panels, sheet, json_name, targets


def render(all_lots, selected, squares, roads, decisions, min_piece, ortho, out_dir, panel_names,
           sheet_name, json_name, version, date):
    entries = road_entries(roads, all_lots, decisions, min_piece)
    panels, records = [], []
    for lot in selected:
        extent = panel_extent(lot)
        full_size, final_size = panel_sizes(extent)
        image = draw_panel(lot, all_lots, squares, entries, ortho, full_size, final_size)
        area = polygon_area(lot.outer, lot.holes)
        totals, touching = lot_lengths(lot, entries)
        lines = title_lines(lot, area, totals)
        composed = compose_panel(lines, image)
        path = os.path.join(out_dir, panel_names[lot.id])
        composed.save(path)
        panels.append((lines, image))
        records.append({"lot": lot.id, "file": panel_names[lot.id], "areaSquareMeters": round(area, 1),
                        "widthPx": composed.width, "heightPx": composed.height,
                        "removedMeters": round(totals["removed"], 1),
                        "clippedMeters": round(totals["clipped"], 1),
                        "keptInsideMeters": round(totals["keptInside"], 1),
                        "roadsTouching": dict(sorted(touching.items()))})
    sheet = contact_sheet(panels)
    sheet.save(os.path.join(out_dir, sheet_name))
    with open(os.path.join(out_dir, json_name), "w", encoding="utf-8") as fh:
        json.dump({"version": version, "date": date, "scalePxPerMetre": SCALE_PX_PER_METRE,
                   "marginMetres": MARGIN_METRES, "sheet": sheet_name, "panels": records}, fh, indent=2)
        fh.write("\n")
    return [os.path.join(out_dir, name) for name in panel_names.values()] + [
        os.path.join(out_dir, sheet_name), os.path.join(out_dir, json_name)]


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--inputs", required=True, type=Path)
    parser.add_argument("--out-dir", required=True, type=Path)
    parser.add_argument("--date", required=True)
    parser.add_argument("--version", default=DEFAULT_VERSION)
    parser.add_argument("--lot", action="append", default=[], help="restrict to this parking lot id (repeatable)")
    args = parser.parse_args(argv)
    inputs, out_dir = args.inputs, args.out_dir
    lots = read_lots((inputs / PARKING_PATH).read_text(encoding="utf-8"))
    squares = read_lots((inputs / SQUARES_PATH).read_text(encoding="utf-8"))
    roads = read_roads((inputs / ROADS_PATH).read_text(encoding="utf-8"))
    decisions, min_piece = load_decisions(inputs / RECEIPT_PATH)
    known = {lot.id for lot in lots}
    for lot_id in args.lot:
        if lot_id not in known:
            parser.error(f"unknown parking lot id: {lot_id}")
    selected = [lot for lot in lots if not args.lot or lot.id in args.lot]
    panel_names, sheet_name, json_name, targets = output_names(selected, args.version, args.date, str(out_dir))
    existing = [path for path in targets if os.path.exists(path)]
    if existing:
        for path in existing:
            print(f"exists: {path}")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    ortho = read_ortho(inputs / ORTHO_PATH)
    written = render(lots, selected, squares, roads, decisions, min_piece, ortho, str(out_dir),
                     panel_names, sheet_name, json_name, args.version, args.date)
    for path in written:
        print(f"{path} {sha256_file(path)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
