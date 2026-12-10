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
    return Road(road_id, {"cleabs": road_id, "importance": importance, "nature": "Route à 1 chaussée"}, tokens)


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
                                  "lot-roads-plan-v2-20261210.json",
                                  "trackr-r6-g2-paved-areas-lot-roads-plan-v2-20261210.png"], names)
                self.assertEqual(3, first.getvalue().count("\n"))
                with contextlib.redirect_stdout(io.StringIO()) as second:
                    code = plot.main(["--inputs", str(inputs), "--out-dir", str(out), "--date", "20261210"])
                self.assertEqual(2, code)
                self.assertIn("exists:", second.getvalue())
            report = json.loads((out / "lot-roads-plan-v2-20261210.json").read_text(encoding="utf-8"))
            self.assertEqual("lot-1", report["panels"][0]["lot"])
            self.assertGreater(report["panels"][0]["clippedMeters"], 0.0)


if __name__ == "__main__":
    unittest.main()
