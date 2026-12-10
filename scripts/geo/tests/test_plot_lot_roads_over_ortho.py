"""Contracts for the lot road plan: colour map, run colouring, and the script's outputs and refusal.

Synthetic ortho, roads and lots in a temporary directory. No real data, no network.
"""

import contextlib
import importlib.util
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import numpy as np
from PIL import Image, ImageFont

from scripts.geo.sedan_lot_road_clipping import DECISIONS, Lot, Road, clip_roads, read_lots, receipt_record, \
    road_runs, write_roads
from scripts.geo.sedan_paved_areas_inputs import Ortho
from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_trees_inputs import to_wgs84

SCRIPT = Path(__file__).resolve().parents[2] / "r6-g2-paved-areas" / "plot_lot_roads_over_ortho.py"
SPEC = importlib.util.spec_from_file_location("plot_lot_roads_under_test", SCRIPT)
plot = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(plot)

BASE_X, BASE_Y = to_utm(4.95, 49.70)


def P(x, y):
    return (BASE_X + x, BASE_Y + y)


def token(x, y, z=100.0):
    lon, lat = to_wgs84(x, y)
    return f"{lon:.8f},{lat:.8f},{z:.1f}"


def road(road_id, points, importance="5"):
    tokens = [token(*P(x, y)) for x, y in points]
    return Road(road_id, {"cleabs": road_id, "importance": importance, "nature": "Route à 1 chaussée",
                          "roadTemplate": "TwoLaneDarkDotted"}, tokens)


def square(lot_id, x0, y0, x1, y1):
    return Lot(lot_id, [P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)], [])


def polygon_kml(items):
    placemarks = []
    for lot_id, ring in items:
        coordinates = " ".join(token(x, y, 0.0) for x, y in [P(*p) for p in ring])
        placemarks.append(
            f'    <Placemark id="{lot_id}"><name>{lot_id}</name><Polygon><outerBoundaryIs><LinearRing>'
            f"<coordinates>{coordinates}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>\n")
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">\n'
            "  <Document><Folder>\n" + "".join(placemarks) + "  </Folder></Document>\n</kml>\n")


def synthetic_ortho():
    pixels = np.full((500, 500, 3), 100, dtype=np.uint8)
    return Ortho(pixels, BASE_X - 100.0, BASE_Y + 300.0, 1.0, 1.0)


class ColourTests(unittest.TestCase):
    def test_colour_map_is_total_over_the_decision_names(self):
        for name in DECISIONS + ("untouched",):
            with self.subTest(name):
                colour = plot.decision_colour(None if name == "untouched" else name)
                self.assertEqual(3, len(colour))
        self.assertEqual(plot.decision_colour(None), plot.GREY)

    def test_crossing_road_has_one_red_inside_run_and_orange_outside_runs(self):
        lot = square("lot", 0, 0, 100, 100)
        crossing = road("crossing", [(-50, 50), (150, 50)])
        colours = plot.run_colours("clipped", road_runs(crossing, [lot]), 1.0)
        self.assertEqual([plot.ORANGE, plot.RED, plot.ORANGE], colours)
        self.assertEqual(1, colours.count(plot.RED))

    def test_kept_edge_road_is_green_and_unbroken(self):
        lot = square("lot", 0, 0, 200, 36)
        edge = road("edge", [(20, 3), (180, 3)])
        runs = road_runs(edge, [lot])
        colours = plot.run_colours("kept-edge", runs, 1.0)
        self.assertEqual([plot.GREEN], colours)
        self.assertEqual(1, len(runs))
        self.assertEqual(2, len(runs[0][1]))

    def test_removed_and_short_outside_stubs_are_red(self):
        lot = square("lot", 0, 0, 100, 100)
        stub = road("stub", [(-0.5, 50), (50, 50), (100.5, 50)])
        colours = plot.run_colours("clipped", road_runs(stub, [lot]), 1.0)
        self.assertEqual([plot.RED, plot.RED, plot.RED], colours)


class TitleFitTests(unittest.TestCase):
    TOTALS = {"removed": 1234.5, "keptInside": 987.6, "clipped": 456.7}

    def setUp(self):
        self.lot = Lot("osm-relation-6932649-1-with-a-long-identifier", [P(0, 0), P(10, 0), P(10, 10)], [])
        self.lines = plot.title_lines(self.lot, 123456.0, self.TOTALS)

    def test_cell_title_lines_fit_the_cell_width(self):
        size = plot.fitted_size(self.lines, plot.SHEET_CELL_WIDTH)
        font = ImageFont.load_default(size)
        for line in self.lines:
            self.assertLessEqual(font.getlength(line), plot.SHEET_CELL_WIDTH, line)
        self.assertLess(size, plot.TITLE_START_SIZE)

    def test_panel_title_lines_fit_the_panel_width(self):
        width = 633
        composed = plot.compose_panel(self.lines, Image.new("RGB", (width, 400), (9, 9, 9)))
        self.assertEqual((width, 400 + plot.TITLE_HEIGHT), composed.size)
        available = width - 2 * plot.TITLE_INSET
        font = ImageFont.load_default(plot.fitted_size(self.lines, available))
        for line in self.lines:
            self.assertLessEqual(font.getlength(line), available, line)

    def test_sheet_keeps_an_eight_pixel_margin_and_fits_titles(self):
        self.assertEqual(8, plot.SHEET_MARGIN)
        cells = [(self.lines, Image.new("RGB", (633, 859), (1, 2, 3))) for _ in range(5)]
        sheet = plot.contact_sheet(cells)
        width = 2 * plot.SHEET_MARGIN + plot.SHEET_COLUMNS * plot.SHEET_CELL_WIDTH + \
            (plot.SHEET_COLUMNS - 1) * plot.SHEET_GAP
        self.assertEqual(width, sheet.width)
        column = [sheet.getpixel((plot.SHEET_MARGIN - 1, y)) for y in range(sheet.height)]
        self.assertTrue(all(pixel == plot.BACKGROUND for pixel in column))
        self.assertIn((1, 2, 3), [sheet.getpixel((plot.SHEET_MARGIN, y)) for y in range(sheet.height)])


def decisions_for(roads, lots, named=None):
    result = clip_roads(roads, lots, (), named_keeps=named)
    return {d.id: {"id": d.id, "decision": d.decision} for d in result.decisions}


class NamedKeepPlotTests(unittest.TestCase):
    def test_kept_named_is_magenta_and_one_whole_run(self):
        self.assertEqual(plot.MAGENTA, plot.decision_colour("kept-named"))
        lots = [square("lot-1", 0, 0, 100, 100)]
        named = road("named", [(-50, 50), (150, 50)])
        colours = plot.run_colours("kept-named", road_runs(named, lots), 1.0)
        self.assertEqual([plot.MAGENTA] * 3, colours)

    def test_legend_names_the_named_keep(self):
        self.assertIn("kept-named (operator decision)", [label for label, _ in plot.LEGEND])

    def test_named_keep_road_draws_magenta_in_its_parking_panel(self):
        lots = [square("lot-1", 0, 0, 100, 100)]
        roads = [road("named", [(-50, 50), (150, 50)])]
        decisions = decisions_for(roads, lots, {"named": "through street"})
        panel = plot.build_panels(lots, lots, [], roads, decisions, 1.0, synthetic_ortho(),
                                  include_squares=False)[0]
        pixels = np.asarray(panel["image"].convert("RGB")).astype(int)
        magenta = int((np.abs(pixels - np.array(plot.MAGENTA)).sum(axis=2) < 6).sum())
        orange = int((np.abs(pixels - np.array(plot.ORANGE)).sum(axis=2) < 6).sum())
        self.assertGreater(magenta, 0)
        self.assertEqual(0, orange)


class PanelTests(unittest.TestCase):
    def setUp(self):
        self.lots = [square("lot-1", 0, 0, 100, 100)]
        self.squares = [square("square-1", 200, 0, 240, 40)]
        self.roads = [road("crossing", [(-50, 50), (150, 50)]), road("sq-road", [(150, 20), (300, 20)])]
        self.decisions = decisions_for(self.roads, self.lots)
        self.ortho = synthetic_ortho()

    def panels(self):
        return plot.build_panels(self.lots, self.lots, self.squares, self.roads, self.decisions, 1.0, self.ortho)

    @staticmethod
    def colour_counts(image):
        pixels = np.asarray(image.convert("RGB")).astype(int)
        return {name: int((np.abs(pixels - np.array(colour)).sum(axis=2) < 6).sum())
                for name, colour in (("grey", plot.GREY), ("red", plot.RED), ("green", plot.GREEN),
                                     ("orange", plot.ORANGE), ("blue", plot.BLUE), ("purple", plot.PURPLE))}

    def test_square_panel_has_untouched_roads_and_ribbon_edges(self):
        panels = self.panels()
        self.assertEqual(["parking", "square"], [panel["kind"] for panel in panels])
        square_panel = panels[1]
        self.assertEqual("square-1", square_panel["id"])
        counts = self.colour_counts(square_panel["image"])
        self.assertGreater(counts["grey"], 0)
        self.assertGreater(counts["red"], 0)
        self.assertEqual(0, counts["green"] + counts["orange"] + counts["blue"] + counts["purple"])

    def test_parking_panel_keeps_its_clipping_colours_and_gains_ribbon_edges(self):
        parking = self.panels()[0]
        counts = self.colour_counts(parking["image"])
        self.assertGreater(counts["orange"], 0)
        self.assertGreater(counts["red"], 0)

    def test_square_record_reports_ribbon_coverage(self):
        record = self.panels()[1]["record"]
        self.assertIn("ribbonCoveredSquareMeters", record)
        self.assertGreater(record["ribbonCoveredSquareMeters"], 0.0)


class RibbonTests(unittest.TestCase):
    def test_ribbon_edges_sit_half_a_ribbon_either_side(self):
        left, right = plot.ribbon_edges([(0.0, 0.0), (100.0, 0.0)], plot.RIBBON_HALF_WIDTH_METRES)
        self.assertAlmostEqual(plot.RIBBON_HALF_WIDTH_METRES, left[0][1], places=6)
        self.assertAlmostEqual(-plot.RIBBON_HALF_WIDTH_METRES, right[0][1], places=6)

    def test_narrow_strip_beside_a_road_is_mostly_covered_by_the_ribbon(self):
        strip = square("strip", 0, 1, 50, 4.7)
        polyline = [(x, y) for x, y in [P(-10, 0), P(60, 0)]]
        covered = plot.ribbon_covered_area(strip.outer, strip.holes, [polyline], plot.RIBBON_HALF_WIDTH_METRES)
        area = plot.polygon_area(strip.outer, strip.holes)
        self.assertGreater(covered, 0.5 * area)


class ScriptTests(unittest.TestCase):
    def build_inputs(self, root):
        inputs = root / "inputs-v2"
        (inputs / "prepared").mkdir(parents=True)
        parking = [("lot-1", [(0, 0), (100, 0), (100, 100), (0, 100)])]
        (inputs / plot.PARKING_PATH).write_text(polygon_kml(parking), encoding="utf-8")
        (inputs / plot.SQUARES_PATH).write_text(polygon_kml([("square-1", [(200, 0), (240, 0), (240, 40), (200, 40)])]),
                                                encoding="utf-8")
        roads = [road("crossing", [(-50, 50), (150, 50)]),
                 road("edge", [(20, 3), (80, 3)]),
                 road("centre", [(20, 50), (80, 50)])]
        (inputs / plot.ROADS_PATH).write_text(write_roads(roads), encoding="utf-8")
        lots = read_lots((inputs / plot.PARKING_PATH).read_text(encoding="utf-8"))
        result = clip_roads(roads, lots, ())
        receipt = receipt_record(result, source="synthetic")
        (inputs / plot.RECEIPT_PATH).write_text(json.dumps(receipt), encoding="utf-8")
        return inputs

    def test_writes_three_outputs_and_refuses_a_second_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            inputs = self.build_inputs(root)
            out = root / "out"
            with mock.patch.object(plot, "read_ortho", return_value=synthetic_ortho()):
                with contextlib.redirect_stdout(io.StringIO()) as first:
                    code = plot.main(["--inputs", str(inputs), "--out-dir", str(out), "--date", "20261210"])
                self.assertEqual(0, code)
                names = sorted(path.name for path in out.iterdir())
                self.assertEqual(["lot-roads-plan-lot-1-v2-20261210.png",
                                  "lot-roads-plan-square-1-v2-20261210.png",
                                  "lot-roads-plan-v2-20261210.json",
                                  "trackr-r6-g2-paved-areas-lot-roads-plan-v2-20261210.png"], names)
                self.assertEqual(4, first.getvalue().count("\n"))
                with contextlib.redirect_stdout(io.StringIO()) as second:
                    code = plot.main(["--inputs", str(inputs), "--out-dir", str(out), "--date", "20261210"])
                self.assertEqual(2, code)
                self.assertIn("exists:", second.getvalue())
            report = json.loads((out / "lot-roads-plan-v2-20261210.json").read_text(encoding="utf-8"))
            self.assertEqual("lot-1", report["panels"][0]["lot"])
            self.assertGreater(report["panels"][0]["clippedMeters"], 0.0)


if __name__ == "__main__":
    unittest.main()
