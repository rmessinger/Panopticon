import json
import re
import unittest
from dataclasses import asdict

from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_trees_inputs import to_wgs84
from scripts.geo.sedan_lot_road_clipping import (
    Lot,
    Road,
    clip_roads,
    parse_coordinate,
    read_bridge_endpoints,
    read_lots,
    read_roads,
    receipt_record,
    road_runs,
    write_roads,
)

BASE_X, BASE_Y = to_utm(4.95, 49.70)
TOKEN = re.compile(r"^-?\d+\.\d{8},-?\d+\.\d{8},-?\d+\.\d$")

HEADER = (
    '<?xml version="1.0" encoding="UTF-8"?>\n'
    '<kml xmlns="http://www.opengis.net/kml/2.2">\n'
    '  <Document id="sedan-proof-roads">\n'
    "    <Folder>\n"
    "      <name>roads</name>\n"
)
FOOTER = "    </Folder>\n  </Document>\n</kml>\n"


def P(x, y):
    return (BASE_X + x, BASE_Y + y)


def token_for(x, y, z=100.0):
    lon, lat = to_wgs84(x, y)
    return f"{lon:.8f},{lat:.8f},{z:.1f}"


def placemark(road_id, points, importance="5", z=100.0, nature="Route à 1 chaussée"):
    attributes = {
        "cleabs": road_id,
        "nature": nature,
        "importance": importance,
        "nombre_de_voies": "2",
        "largeur_de_chaussee": "4",
        "roadTemplate": "TwoLaneDarkDotted",
    }
    heights = z if isinstance(z, list) else [z] * len(points)
    tokens = [token_for(*P(x, y), z=height) for (x, y), height in zip(points, heights)]
    data = "\n".join(
        f'          <Data name="{name}">\n            <value>{value}</value>\n          </Data>'
        for name, value in attributes.items())
    return (
        f'      <Placemark id="{road_id}">\n'
        f"        <name>{road_id}</name>\n"
        "        <ExtendedData>\n"
        + data + "\n"
        "        </ExtendedData>\n"
        "        <MultiGeometry>\n"
        "          <LineString>\n"
        "            <tessellate>1</tessellate>\n"
        f"            <coordinates>{' '.join(tokens)}</coordinates>\n"
        "          </LineString>\n"
        "        </MultiGeometry>\n"
        "      </Placemark>\n"
    )


def kml(*blocks):
    return HEADER + "".join(blocks) + FOOTER


def square_lot(lot_id, x0, y0, x1, y1, holes=()):
    outer = [P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]
    return Lot(lot_id, outer, [[P(*point) for point in hole] for hole in holes])


def decision_for(result, road_id):
    return next(d for d in result.decisions if d.id == road_id)


class RoadReadWriteTests(unittest.TestCase):
    def test_round_trip_is_identity_on_real_format(self):
        text = kml(placemark("TRONROUT0000000000000001", [(0, 0), (10, 0)]),
                   placemark("TRONROUT0000000000000002", [(0, 5), (10, 5)], importance="3"))
        self.assertEqual(write_roads(read_roads(text)), text)

    def test_read_exposes_attributes_and_coordinates(self):
        text = kml(placemark("TRONROUT0000000000000001", [(0, 0), (10, 0)], importance="5", z=12.5))
        (road,) = read_roads(text)
        self.assertEqual(road.id, "TRONROUT0000000000000001")
        self.assertEqual(road.attributes["nature"], "Route à 1 chaussée")
        self.assertEqual(road.attributes["importance"], "5")
        self.assertEqual(len(road.coordinates), 2)
        self.assertEqual(road.coordinates[0], token_for(*P(0, 0), z=12.5))

    def test_points_utm_matches_projection(self):
        text = kml(placemark("TRONROUT0000000000000001", [(0, 0), (10, 0)]))
        (road,) = read_roads(text)
        x, y, z = road.points_utm[0]
        self.assertAlmostEqual(x, P(0, 0)[0], places=3)
        self.assertAlmostEqual(y, P(0, 0)[1], places=2)
        self.assertAlmostEqual(z, 100.0)

    def test_parse_coordinate_reads_lon_lat_z(self):
        self.assertEqual(parse_coordinate("4.95,49.7,190.5"), (4.95, 49.7, 190.5))

    def test_untouched_placemarks_stay_byte_identical_when_neighbour_is_clipped(self):
        crossing = placemark("TRONROUT0000000000000001", [(-50, 50), (150, 50)])
        far = placemark("TRONROUT0000000000000002", [(500, 500), (600, 500)])
        text = kml(crossing, far)
        result = clip_roads(read_roads(text), [square_lot("lot", 0, 0, 100, 100)])
        output = write_roads(result.roads)
        self.assertIn(far, output)
        self.assertNotIn('<Placemark id="TRONROUT0000000000000001">', output)

    def test_read_rejects_unexpected_layout(self):
        text = kml(placemark("TRONROUT0000000000000001", [(0, 0), (10, 0)])).replace(
            "    </Folder>", "    <Extra/>\n    </Folder>")
        with self.assertRaises(ValueError):
            read_roads(text)


class RoadRunsTests(unittest.TestCase):
    def test_crossing_square_gives_out_in_out_runs_with_chord_inside(self):
        road = Road("crossing", {}, [token_for(*P(-50, 50)), token_for(*P(150, 50))])
        runs = road_runs(road, [square_lot("lot", 0, 0, 100, 100)])
        self.assertEqual([False, True, False], [inside for inside, _ in runs])
        inside_length = sum(
            sum(((b[0] - a[0]) ** 2 + (b[1] - a[1]) ** 2) ** 0.5 for a, b in zip(points, points[1:]))
            for inside, points in runs if inside)
        self.assertAlmostEqual(100.0, inside_length, delta=0.2)
        self.assertEqual(3, len(runs[1][1][0]))


class NamedKeepTests(unittest.TestCase):
    """Named exceptions keep one road intact and leave every other decision unchanged."""

    @staticmethod
    def roads():
        return [Road("named", {"importance": "5"}, [token_for(*P(-50, 50)), token_for(*P(150, 50))]),
                Road("other", {"importance": "5"}, [token_for(*P(-50, 80)), token_for(*P(150, 80))]),
                Road("aisle", {"importance": "5"}, [token_for(*P(20, 50)), token_for(*P(80, 50))])]

    def test_named_road_is_kept_intact_with_its_reason(self):
        roads = self.roads()
        result = clip_roads(roads, [square_lot("lot", 0, 0, 100, 100)], (),
                            named_keeps={"named": "through street, ortho shows road"})
        decision = decision_for(result, "named")
        self.assertEqual("kept-named", decision.decision)
        self.assertEqual("through street, ortho shows road", decision.reason)
        self.assertEqual(["named"], decision.output_ids)
        kept = next(road for road in result.roads if road.id == "named")
        self.assertEqual(roads[0].coordinates, kept.coordinates)

    def test_every_other_decision_is_unchanged_by_a_named_keep(self):
        lots = [square_lot("lot", 0, 0, 100, 100)]
        without = clip_roads(self.roads(), lots, ())
        with_named = clip_roads(self.roads(), lots, (), named_keeps={"named": "through street"})
        compared = 0
        for decision in without.decisions:
            if decision.id == "named":
                continue
            compared += 1
            self.assertEqual(asdict(decision), asdict(decision_for(with_named, decision.id)), decision.id)
        self.assertEqual(2, compared)
        self.assertEqual([(road.id, road.coordinates) for road in without.roads if not road.id.startswith("named")],
                         [(road.id, road.coordinates) for road in with_named.roads if not road.id.startswith("named")])

    def test_receipt_records_named_keeps_and_counts_them(self):
        result = clip_roads(self.roads(), [square_lot("lot", 0, 0, 100, 100)], (),
                            named_keeps={"named": "through street"})
        record = receipt_record(result)
        self.assertEqual({"named": "through street"}, record["rules"]["namedKeeps"])
        self.assertEqual(1, record["totals"]["byDecision"]["kept-named"])
        self.assertEqual("through street", record["decisions"][0]["reason"])
        self.assertIsNone(record["decisions"][1]["reason"])


class LotAndBridgeReadingTests(unittest.TestCase):
    def test_read_lots_drops_closing_point_and_reads_holes(self):
        text = (
            '<?xml version="1.0" encoding="UTF-8"?>\n'
            '<kml xmlns="http://www.opengis.net/kml/2.2">\n'
            '  <Document id="lots">\n'
            '    <Placemark id="lot-1">\n'
            "      <Polygon>\n"
            "        <outerBoundaryIs><LinearRing><coordinates>"
            "4.95,49.70,0 4.951,49.70,0 4.951,49.701,0 4.95,49.701,0 4.95,49.70,0"
            "</coordinates></LinearRing></outerBoundaryIs>\n"
            "        <innerBoundaryIs><LinearRing><coordinates>"
            "4.9502,49.7002,0 4.9503,49.7002,0 4.9503,49.7003,0 4.9502,49.7002,0"
            "</coordinates></LinearRing></innerBoundaryIs>\n"
            "      </Polygon>\n"
            "    </Placemark>\n"
            "  </Document>\n"
            "</kml>\n"
        )
        (lot,) = read_lots(text)
        self.assertEqual(lot.id, "lot-1")
        self.assertEqual(len(lot.outer), 4)
        self.assertEqual(len(lot.holes), 1)
        self.assertEqual(len(lot.holes[0]), 3)
        self.assertAlmostEqual(lot.outer[0][0], to_utm(4.95, 49.70)[0])

    def test_read_bridge_endpoints_returns_first_and_last_vertex(self):
        text = (
            '<?xml version="1.0" encoding="UTF-8"?>\n'
            '<kml xmlns="http://www.opengis.net/kml/2.2">\n'
            '  <Document id="bridges">\n'
            '    <Placemark id="TRONROUT0000000026975205">\n'
            "      <LineString><coordinates>4.94,49.70,1 4.945,49.701,1 4.95,49.702,1</coordinates></LineString>\n"
            "    </Placemark>\n"
            "  </Document>\n"
            "</kml>\n"
        )
        endpoints = read_bridge_endpoints(text)
        self.assertEqual(len(endpoints), 2)
        self.assertAlmostEqual(endpoints[0][0], to_utm(4.94, 49.70)[0])
        self.assertAlmostEqual(endpoints[1][1], to_utm(4.95, 49.702)[1])


class ClipRoadTests(unittest.TestCase):
    def clip(self, blocks, lots, endpoints=(), **options):
        roads = read_roads(kml(*blocks))
        return clip_roads(roads, lots, endpoints, **options)

    def test_importance_five_crossing_square_is_clipped_into_two_pieces(self):
        result = self.clip([placemark("road", [(-50, 50), (150, 50)])],
                           [square_lot("lot", 0, 0, 100, 100)])
        decision = decision_for(result, "road")
        self.assertEqual(decision.decision, "clipped")
        self.assertEqual(decision.output_ids, ["road_a", "road_b"])
        self.assertEqual(decision.lots, ["lot"])
        ids = [road.id for road in result.roads]
        self.assertEqual(ids, ["road_a", "road_b"])
        self.assertAlmostEqual(decision.inside_meters, 100.0, delta=0.2)
        self.assertAlmostEqual(decision.total_meters, 200.0, delta=0.2)

    def test_road_entirely_inside_is_removed(self):
        result = self.clip([placemark("road", [(20, 50), (80, 50)])],
                           [square_lot("lot", 0, 0, 100, 100)])
        self.assertEqual(decision_for(result, "road").decision, "removed")
        self.assertEqual(result.roads, [])
        self.assertEqual(result.totals["outputPlacemarks"], 0)

    def test_importance_four_crossing_is_kept_intact(self):
        block = placemark("road", [(-50, 50), (150, 50)], importance="4")
        result = self.clip([block], [square_lot("lot", 0, 0, 100, 100)])
        self.assertEqual(decision_for(result, "road").decision, "kept-importance")
        self.assertEqual(write_roads(result.roads), kml(block))

    def test_edge_road_three_metres_inside_is_kept_edge(self):
        block = placemark("edge", [(20, 3), (180, 3)])
        result = self.clip([block], [square_lot("lot", 0, 0, 200, 36)])
        decision = decision_for(result, "edge")
        self.assertEqual(decision.decision, "kept-edge")
        self.assertAlmostEqual(decision.near_meters, 3.0, delta=0.5)
        self.assertAlmostEqual(decision.far_meters, 33.0, delta=0.5)
        self.assertEqual(decision.outer_share, 1.0)
        self.assertEqual(decision.tight_share, 1.0)
        self.assertEqual(write_roads(result.roads), kml(block))

    def test_weaving_street_with_low_tight_share_is_kept_when_outside_length_is_20m_or_more(self):
        points = [(10, 3), (20, -2), (30, 3), (40, -2), (50, 3), (60, -2), (70, 3), (80, 9), (150, 9), (160, 3)]
        block = placemark("weave", points)
        result = self.clip([block], [square_lot("lot", 0, 0, 200, 40)])
        decision = decision_for(result, "weave")
        self.assertEqual(decision.decision, "kept-edge")
        self.assertLess(decision.tight_share, 0.8)
        self.assertGreaterEqual(decision.outer_share, 0.8)
        self.assertGreaterEqual(decision.outside_meters, 20.0)
        self.assertEqual(write_roads(result.roads), kml(block))

    def test_weaving_street_with_short_outside_stub_is_clipped(self):
        points = [(10, 3), (70, 3), (80, 9), (150, 9), (160, 3), (160, -2)]
        result = self.clip([placemark("weave", points)], [square_lot("lot", 0, 0, 200, 40)])
        decision = decision_for(result, "weave")
        self.assertEqual(decision.decision, "clipped")
        self.assertEqual(decision.output_ids, ["weave_a"])

    def test_corridor_strip_is_clipped_even_when_tight_share_is_one(self):
        result = self.clip([placemark("aisle", [(-10, 3.5), (180, 3.5)])],
                           [square_lot("strip", 0, 0, 200, 11.5)])
        self.assertEqual(decision_for(result, "aisle").decision, "clipped")

    def test_detached_aisle_9_7_m_from_boundary_is_removed(self):
        result = self.clip([placemark("aisle", [(20, 9.7), (180, 9.7)])],
                           [square_lot("lot", 0, 0, 200, 40)])
        self.assertEqual(decision_for(result, "aisle").decision, "removed")

    def test_low_outer_share_is_clipped_even_with_outside_length(self):
        result = self.clip([placemark("road", [(-40, 12), (180, 12)])],
                           [square_lot("lot", 0, 0, 200, 40)])
        decision = decision_for(result, "road")
        self.assertEqual(decision.decision, "clipped")
        self.assertEqual(decision.output_ids, ["road_a"])

    def test_ring_road_in_annulus_is_not_kept_edge(self):
        ring = [(-10, -10), (10, -10), (10, 10), (-10, 10), (-10, -10)]
        lot = square_lot("annulus", -25, -25, 25, 25, holes=[[(-5, -5), (5, -5), (5, 5), (-5, 5)]])
        result = self.clip([placemark("ring", ring)], [lot])
        self.assertNotEqual(decision_for(result, "ring").decision, "kept-edge")

    def test_road_in_middle_of_narrow_strip_is_not_kept_edge(self):
        result = self.clip([placemark("mid", [(20, 3.5), (180, 3.5)])],
                           [square_lot("strip", 0, 0, 200, 11.5)])
        self.assertNotEqual(decision_for(result, "mid").decision, "kept-edge")

    def test_weaving_edge_road_is_kept_intact(self):
        points = [(10, 3), (20, -2), (30, 3), (40, -2), (50, 3), (60, -2)]
        block = placemark("weave", points)
        result = self.clip([block], [square_lot("lot", 0, 0, 200, 33)])
        decision = decision_for(result, "weave")
        self.assertEqual(decision.decision, "kept-edge")
        self.assertLessEqual(decision.near_meters, 4.0)
        self.assertGreaterEqual(decision.far_meters, 29.0)
        self.assertEqual(write_roads(result.roads), kml(block))

    def test_vertex_near_bridge_endpoint_is_kept_bridge(self):
        block = placemark("bridge", [(-50, 50), (150, 50)])
        result = self.clip([block], [square_lot("lot", 0, 0, 100, 100)],
                           endpoints=[P(-40, 50)])
        self.assertEqual(decision_for(result, "bridge").decision, "kept-bridge")
        self.assertEqual(write_roads(result.roads), kml(block))

    def test_dead_end_spur_keeps_only_outside_stub(self):
        result = self.clip([placemark("spur", [(-50, 50), (50, 50)])],
                           [square_lot("lot", 0, 0, 100, 100)])
        decision = decision_for(result, "spur")
        self.assertEqual(decision.decision, "clipped")
        self.assertEqual(decision.output_ids, ["spur_a"])
        self.assertAlmostEqual(result.roads[0].points_utm[-1][0], P(0, 50)[0], delta=0.01)

    def test_outside_piece_shorter_than_minimum_is_dropped(self):
        result = self.clip([placemark("stub", [(-40, 50), (50, 50), (100.5, 50)])],
                           [square_lot("lot", 0, 0, 100, 100)])
        decision = decision_for(result, "stub")
        self.assertEqual(decision.output_ids, ["stub_a"])
        self.assertNotIn(token_for(*P(100.5, 50)), result.roads[0].coordinates)

    def test_new_tokens_have_eight_decimals_and_interpolated_z(self):
        block = placemark("road", [(-50, 50), (150, 50)], z=[100.0, 200.0])
        result = self.clip([block], [square_lot("lot", 0, 0, 100, 100)])
        first_piece, second_piece = result.roads
        self.assertEqual(first_piece.coordinates[0], token_for(*P(-50, 50), z=100.0))
        self.assertEqual(second_piece.coordinates[-1], token_for(*P(150, 50), z=200.0))
        for token in (first_piece.coordinates[-1], second_piece.coordinates[0]):
            self.assertRegex(token, TOKEN)
        self.assertAlmostEqual(float(first_piece.coordinates[-1].split(",")[2]), 125.0, delta=0.2)
        self.assertAlmostEqual(float(second_piece.coordinates[0].split(",")[2]), 175.0, delta=0.2)

    def test_square_passed_as_lot_is_an_ordinary_lot(self):
        result = self.clip([placemark("road", [(-50, 50), (150, 50)])],
                           [square_lot("square-1", 0, 0, 100, 100)])
        self.assertEqual(decision_for(result, "road").lots, ["square-1"])

    def test_clipping_is_deterministic(self):
        blocks = [placemark("road", [(-50, 50), (150, 50)]),
                  placemark("weave", [(10, 3), (20, -2), (30, 3), (40, -2)])]
        lots = [square_lot("lot", 0, 0, 100, 100), square_lot("strip", 0, 0, 200, 33)]
        first = write_roads(self.clip(blocks, lots).roads)
        second = write_roads(self.clip(blocks, lots).roads)
        self.assertEqual(first, second)

    def test_totals_count_touching_roads_only(self):
        result = self.clip([placemark("road", [(-50, 50), (150, 50)]),
                            placemark("far", [(500, 500), (600, 500)])],
                           [square_lot("lot", 0, 0, 100, 100)])
        self.assertEqual(result.totals["inputPlacemarks"], 2)
        self.assertEqual(result.totals["roadsTouchingLots"], 1)
        self.assertEqual(result.totals["byDecision"]["clipped"], 1)

    def test_receipt_record_has_expected_shape_and_serialises(self):
        result = self.clip([placemark("road", [(-50, 50), (150, 50)])],
                           [square_lot("lot", 0, 0, 100, 100)])
        record = receipt_record(result, source="roads.kml", sha256="abc")
        self.assertEqual(set(record), {"inputs", "rules", "totals", "decisions"})
        self.assertEqual(record["inputs"], {"source": "roads.kml", "sha256": "abc"})
        self.assertEqual(record["decisions"][0]["decision"], "clipped")
        self.assertEqual(record["decisions"][0]["outputIds"], ["road_a", "road_b"])
        json.dumps(record)

    def test_kept_edge_record_carries_edge_statistics_and_rules(self):
        result = self.clip([placemark("edge", [(20, 3), (180, 3)])], [square_lot("lot", 0, 0, 200, 36)])
        record = receipt_record(result)
        entry = record["decisions"][0]
        self.assertEqual(entry["decision"], "kept-edge")
        for key in ("nearMeters", "farMeters", "outerShare", "tightShare", "outsideMeters"):
            self.assertIn(key, entry)
        self.assertIsNotNone(entry["outerShare"])
        self.assertEqual(
            {key for key in record["rules"] if key.startswith("edge")},
            {"edgeTightMeters", "edgeNearMeters", "edgeShare", "edgeFarMeters", "edgeOutsideMeters"})


if __name__ == "__main__":
    unittest.main()
