import hashlib
import json
import tempfile
import unittest
import urllib.error
import xml.etree.ElementTree as ET
from pathlib import Path
from unittest import mock

import numpy as np

from scripts.geo import sedan_sidewalks_inputs as module
from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_sidewalks_inputs import (
    BlockerIndex,
    Capsule,
    MANIFEST,
    METERS_PER_GAME_UNIT,
    MAP_RECTANGLE,
    MIN_PIECE_LENGTH_M,
    OSM_MAP_URL,
    PAVED_TEMPLATE,
    PATH_TEMPLATE,
    SIDEWALK_TEMPLATE,
    SIDEWALKS_KML,
    SIDEWALKS_SOURCE,
    TEMPLATE_WIDTH_UNITS,
    OsmLine,
    Road,
    SideContext,
    build,
    build_blockers,
    derive_manifest,
    derive_side,
    fetch,
    parse_expect,
    select_sides,
    sidewalk_kml,
    validate_emitted,
)
from scripts.geo.sedan_trees_inputs import to_wgs84

OFFSET = (TEMPLATE_WIDTH_UNITS[PAVED_TEMPLATE] + TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE]) / 2 * METERS_PER_GAME_UNIT
CORRIDOR = OFFSET - 0.01
SIDEWALK_HALF = TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE] / 2 * METERS_PER_GAME_UNIT
ALL_SIDES = ("left", "right")
X0 = 639841.9969767919
Y0 = 5506768.178955606


def line(points):
    return np.array(points, dtype=float)


def rect(x0, y0, x1, y1):
    return np.array([[x0, y0], [x1, y0], [x1, y1], [x0, y1]], dtype=float)


def road(cleabs, points, template=PAVED_TEMPLATE):
    return Road(cleabs, "Route à 1 chaussée", template, line(points))


def extension_for(roads=(), buildings=(), water=(), bridges=(), paved=(), delta=0.0):
    return module.build_extension_blockers(list(roads), list(buildings), list(water), list(bridges), list(paved),
                                           delta=delta)


def blockers_for(roads=(), buildings=(), water=(), bridges=(), paved=(), delta=0.0):
    return build_blockers(list(roads), list(buildings), list(water), list(bridges), list(paved), delta=delta)


def lonlat(points):
    return " ".join(f"{lon:.9f},{lat:.9f},0" for lon, lat in (to_wgs84(x, y) for x, y in points))


def placemark_line(pid, data, points):
    values = "".join(f'<Data name="{k}"><value>{v}</value></Data>' for k, v in data.items())
    return (f'<Placemark id="{pid}"><name>{pid}</name><ExtendedData>{values}</ExtendedData>'
            f'<MultiGeometry><LineString><tessellate>1</tessellate>'
            f'<coordinates>{lonlat(points)}</coordinates></LineString></MultiGeometry></Placemark>')


def placemark_polygon(pid, data, rings):
    outer, holes = rings[0], rings[1:]
    boundaries = f'<outerBoundaryIs><LinearRing><coordinates>{lonlat(list(outer) + [outer[0]])}' \
                 f'</coordinates></LinearRing></outerBoundaryIs>'
    for hole in holes:
        boundaries += f'<innerBoundaryIs><LinearRing><coordinates>{lonlat(list(hole) + [hole[0]])}' \
                      f'</coordinates></LinearRing></innerBoundaryIs>'
    values = "".join(f'<Data name="{k}"><value>{v}</value></Data>' for k, v in data.items())
    return (f'<Placemark id="{pid}"><name>{pid}</name><ExtendedData>{values}</ExtendedData>'
            f'<MultiGeometry><Polygon>{boundaries}</Polygon></MultiGeometry></Placemark>')


def kml_document(document_id, placemarks):
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">'
            f'<Document id="{document_id}"><Folder><name>f</name>{"".join(placemarks)}</Folder></Document></kml>')


def ledger_identity_holds(accounting, tolerance=1e-6):
    emitted = accounting["emitted"]["lengthMeters"]
    trimmed = accounting["trimmedCrossings"]["lengthMeters"]
    clipped = sum(accounting["clipped"][name]["lengthMeters"]
                  for name in ("building", "water", "bridgeDeck", "pavedArea", "mapExtent"))
    dropped = accounting["droppedShort"]["lengthMeters"]
    return abs(accounting["candidates"]["lengthMeters"] - (emitted + trimmed + clipped + dropped)) <= tolerance


def min_distance_to_segments(points, segments):
    best = np.full(len(points), np.inf)
    for a, b in segments:
        a, b = np.array(a, float), np.array(b, float)
        e = b - a
        ee = float(e @ e)
        t = np.clip(((points - a) @ e) / ee, 0.0, 1.0) if ee > 0 else np.zeros(len(points))
        best = np.minimum(best, np.hypot(*(points - (a + t[:, None] * e)).T))
    return best


class SideSelectionTests(unittest.TestCase):
    EAST = line([[0, 0], [100, 0]])
    WEST = line([[100, 0], [0, 0]])

    def context(self, tagged=(), footways=(), buildings=()):
        return SideContext.build(list(tagged), list(footways), list(buildings))

    def test_osm_both_gives_both_sides(self):
        ctx = self.context(tagged=[OsmLine(11, "Rue", "both", line([[0, 2], [100, 2]]))])
        decision = select_sides(self.EAST, PAVED_TEMPLATE, ctx)
        self.assertEqual(ALL_SIDES, decision.sides)
        self.assertEqual("osm-sidewalk-tag", decision.side_source)
        self.assertEqual((11, "Rue", "both"), (decision.osm_way, decision.osm_name, decision.sidewalk_tag))
        self.assertEqual(1.0, decision.matched_share)

    def test_osm_left_follows_the_digitising_direction(self):
        ctx = self.context(tagged=[OsmLine(12, None, "left", line([[0, 2], [100, 2]]))])
        self.assertEqual(("left",), select_sides(self.EAST, PAVED_TEMPLATE, ctx).sides)
        self.assertEqual(("right",), select_sides(self.WEST, PAVED_TEMPLATE, ctx).sides)

    def test_osm_no_gives_none(self):
        ctx = self.context(tagged=[OsmLine(13, None, "no", line([[0, 2], [100, 2]]))])
        decision = select_sides(self.EAST, PAVED_TEMPLATE, ctx)
        self.assertEqual((), decision.sides)
        self.assertEqual("osm-sidewalk-tag", decision.side_source)

    def test_unmatched_troncon_takes_footway_line_on_its_right(self):
        ctx = self.context(footways=[line([[0, -6.5], [100, -6.5]])])
        decision = select_sides(self.EAST, PAVED_TEMPLATE, ctx)
        self.assertEqual(("right",), decision.sides)
        self.assertEqual("osm-footway-line", decision.side_source)
        self.assertIsNone(decision.urban)

    def test_no_evidence_with_buildings_alongside_gives_both_by_rule(self):
        ctx = self.context(buildings=[rect(0, 8, 100, 20)])
        decision = select_sides(self.EAST, PAVED_TEMPLATE, ctx)
        self.assertEqual(ALL_SIDES, decision.sides)
        self.assertEqual(("rule", True), (decision.side_source, decision.urban))

    def test_no_evidence_and_no_buildings_gives_none_by_rule(self):
        decision = select_sides(self.EAST, PAVED_TEMPLATE, self.context())
        self.assertEqual((), decision.sides)
        self.assertEqual(("rule", False), (decision.side_source, decision.urban))

    def test_dirt_path_never_gets_sidewalks(self):
        ctx = self.context(buildings=[rect(0, 8, 100, 20)])
        decision = select_sides(self.EAST, PATH_TEMPLATE, ctx)
        self.assertEqual(((), "path"), (decision.sides, decision.side_source))


class DerivationTests(unittest.TestCase):
    def setUp(self):
        # Fixtures use local coordinates near the origin, outside the real import rectangle.
        patcher = mock.patch.object(module, "MAP_RECTANGLE", (-1e9, -1e9, 1e9, 1e9))
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_straight_paved_road_gives_two_offsets_at_the_offset_distance(self):
        pts = line([[0, 0], [100, 0]])
        blockers = blockers_for(roads=[road("R1", [[0, 0], [100, 0]])])
        for side, sign in (("left", 1), ("right", -1)):
            with self.subTest(side):
                pieces, accounting = derive_side(pts, side, blockers)
                self.assertEqual(1, len(pieces))
                self.assertTrue(np.allclose(pieces[0][:, 1], sign * OFFSET, atol=1e-9))
                self.assertAlmostEqual(0.0, pieces[0][0, 0], places=9)
                self.assertAlmostEqual(100.0, pieces[0][-1, 0], places=9)
                self.assertEqual(1, accounting["emitted"]["polylines"])
                self.assertEqual(100.0, round(accounting["candidates"]["lengthMeters"], 6))

    def test_crossing_road_cuts_at_its_corridor_boundary(self):
        roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]])]
        pieces, accounting = derive_side(line([[-50, 0], [50, 0]]), "left", blockers_for(roads=roads))
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(CORRIDOR, abs(pieces[0][-1, 0]), places=6)
        self.assertAlmostEqual(CORRIDOR, abs(pieces[1][0, 0]), places=6)
        self.assertEqual(1, accounting["trimmedCrossings"]["cuts"])
        self.assertTrue(ledger_identity_holds(accounting))

    def test_building_clips_the_offset(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        buildings = [rect(-5, 5, 5, 20)]
        pieces, accounting = derive_side(line([[-50, 0], [50, 0]]), "left",
                                         blockers_for(roads=roads, buildings=buildings))
        self.assertEqual(2, len(pieces))
        margin = SIDEWALK_HALF + 0.05
        self.assertAlmostEqual(5 + margin, abs(pieces[0][-1, 0]), places=6)
        self.assertEqual(1, accounting["clipped"]["building"]["cuts"])
        self.assertTrue(ledger_identity_holds(accounting))

    def test_water_clips_the_offset(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        water = [rect(-5, -5, 5, 10)]
        pieces, accounting = derive_side(line([[-50, 0], [50, 0]]), "left",
                                         blockers_for(roads=roads, water=water))
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(5 + SIDEWALK_HALF, abs(pieces[0][-1, 0]), places=6)
        self.assertEqual(1, accounting["clipped"]["water"]["cuts"])

    def test_parking_polygon_clips_the_offset(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        paved = [rect(-5, -5, 5, 10)]
        pieces, accounting = derive_side(line([[-50, 0], [50, 0]]), "left",
                                         blockers_for(roads=roads, paved=paved))
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(5 + SIDEWALK_HALF, abs(pieces[0][-1, 0]), places=6)
        self.assertEqual(1, accounting["clipped"]["pavedArea"]["cuts"])
        self.assertTrue(ledger_identity_holds(accounting))

    def test_bridge_span_corridor_clips_the_offset(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        bridges = [line([[0, -20], [0, 20]])]
        pieces, accounting = derive_side(line([[-50, 0], [50, 0]]), "left",
                                         blockers_for(roads=roads, bridges=bridges))
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(CORRIDOR, abs(pieces[0][-1, 0]), places=6)
        self.assertEqual(1, accounting["clipped"]["bridgeDeck"]["cuts"])

    def test_sliver_shorter_than_the_minimum_is_dropped_and_counted(self):
        roads = [road("E", [[0, 0], [10, 0]])]
        bridges = [line([[7, -20], [7, 20]])]
        pieces, accounting = derive_side(line([[0, 0], [10, 0]]), "left",
                                         blockers_for(roads=roads, bridges=bridges))
        self.assertEqual([], pieces)
        self.assertLess(0.4568, MIN_PIECE_LENGTH_M)
        self.assertEqual(1, accounting["droppedShort"]["polylines"])
        self.assertTrue(ledger_identity_holds(accounting))

    def test_hairpin_keeps_every_point_out_of_its_own_corridor(self):
        hairpin = [[0, 0], [0, 30], [8, 30], [8, 0]]
        roads = [road("H", hairpin)]
        blockers = blockers_for(roads=roads)
        segments = list(zip(hairpin[:-1], hairpin[1:]))
        for side in ALL_SIDES:
            with self.subTest(side):
                pieces, accounting = derive_side(line(hairpin), side, blockers)
                for piece in pieces:
                    distances = min_distance_to_segments(piece, segments)
                    self.assertTrue(np.all(distances >= CORRIDOR - 1e-9), distances.min())
                self.assertTrue(ledger_identity_holds(accounting))


class MapExtentTests(unittest.TestCase):
    def test_map_extent_clips_the_offset(self):
        roads = [road("E", [[X0 + 1100, Y0 + 500], [X0 + 1200, Y0 + 500]])]
        pieces, accounting = derive_side(line([[X0 + 1100, Y0 + 500], [X0 + 1200, Y0 + 500]]), "left",
                                         blockers_for(roads=roads))
        self.assertEqual(1, len(pieces))
        self.assertAlmostEqual(X0 + 1100, pieces[0][0, 0], places=6)
        self.assertAlmostEqual(MAP_RECTANGLE[2], pieces[0][-1, 0], places=9)
        self.assertAlmostEqual(X0 + 1170.432 - 0.01, MAP_RECTANGLE[2], places=6)
        self.assertEqual(1, accounting["clipped"]["mapExtent"]["cuts"])
        self.assertTrue(ledger_identity_holds(accounting))


class ValidationTests(unittest.TestCase):
    def test_vertex_inside_a_blocker_is_rejected(self):
        blockers = {"road": BlockerIndex([Capsule((0, -1), (0, 1), 1.0)])}
        with self.assertRaises(ValueError):
            validate_emitted([{"id": "SW-x-L-1", "points": line([[0, 0], [10, 0]])}], blockers)

    def test_self_intersection_is_rejected(self):
        with self.assertRaises(ValueError):
            validate_emitted([{"id": "SW-x-L-1", "points": line([[0, 0], [10, 10], [10, 0], [0, 10]])}], {})

    def test_clean_polyline_is_accepted(self):
        validate_emitted([{"id": "SW-x-L-1", "points": line([[0, 0], [10, 0]])}], {})


class KmlTests(unittest.TestCase):
    NS = {"k": "http://www.opengis.net/kml/2.2"}

    def test_placemarks_carry_ids_data_template_and_round_trip_coordinates(self):
        pieces = [
            {"id": "SW-TRONROUT1-L-1", "cleabs": "TRONROUT1", "side": "left", "sidewalkSource": "rule",
             "lengthMeters": 12.345, "points": line([[X0, Y0], [X0 + 10, Y0 + 0.5]])},
            {"id": "SW-TRONROUT1-R-1", "cleabs": "TRONROUT1", "side": "right", "sidewalkSource": "osm-sidewalk-tag",
             "lengthMeters": 3.0, "points": line([[X0, Y0 - 1], [X0 + 3, Y0 - 1]])},
        ]
        root = ET.fromstring(sidewalk_kml(pieces))
        self.assertEqual(SIDEWALKS_SOURCE, root.find("k:Document", self.NS).get("id"))
        placemarks = root.findall("k:Document/k:Folder/k:Placemark", self.NS)
        self.assertEqual([p["id"] for p in pieces], [p.get("id") for p in placemarks])
        self.assertEqual(len(set(p.get("id") for p in placemarks)), len(placemarks))
        data = {node.get("name"): node.findtext("k:value", namespaces=self.NS)
                for node in placemarks[0].findall("k:ExtendedData/k:Data", self.NS)}
        self.assertEqual({"cleabs": "TRONROUT1", "side": "left", "sidewalkSource": "rule",
                          "lengthMeters": "12.345", "roadTemplate": SIDEWALK_TEMPLATE}, data)
        coordinates = placemarks[0].findtext("k:MultiGeometry/k:LineString/k:coordinates", namespaces=self.NS)
        tessellate = placemarks[0].findtext("k:MultiGeometry/k:LineString/k:tessellate", namespaces=self.NS)
        self.assertEqual("1", tessellate)
        for pair, point in zip(coordinates.split(" "), pieces[0]["points"]):
            lon, lat = map(float, pair.split(","))
            easting, northing = to_utm(lon, lat)
            self.assertLessEqual(np.hypot(easting - point[0], northing - point[1]), 0.002)


class ManifestTests(unittest.TestCase):
    def base(self):
        return {"defaultMaterial": "grass",
                "sources": [{"id": "sedan-extent"}, {"id": "sedan-proof-roads"}],
                "featureMappings": [{"sourceId": "sedan-proof-roads"}],
                "materialRules": [{"material": "asphalt", "attribute": "paletteEntry"}]}

    def test_adds_exactly_one_source(self):
        base = self.base()
        derived = derive_manifest(base)
        added = derived["sources"][-1]
        self.assertEqual(SIDEWALKS_SOURCE, added["id"])
        self.assertEqual("kml", added["kind"])
        self.assertEqual(SIDEWALKS_KML, added["path"])
        self.assertEqual("vector", added["role"])
        self.assertTrue(added["label"].startswith("Derived Sedan sidewalks (WP1151)"))
        self.assertIn("roadTemplate", added["label"])
        self.assertEqual("IGN, Licence Ouverte 2.0; (c) OpenStreetMap contributors, ODbL 1.0", added["attribution"])
        derived["sources"] = derived["sources"][:-1]
        self.assertEqual(base, derived)

    def test_refuses_a_base_that_already_carries_the_source(self):
        base = derive_manifest(self.base())
        with self.assertRaises(ValueError):
            derive_manifest(base)

    def test_manifest_name_and_sidewalk_path_are_pinned(self):
        self.assertEqual("manifest-sidewalks.json", MANIFEST)
        self.assertEqual("prepared/sedan-native-sidewalks.kml", SIDEWALKS_KML)

    def test_g2_inputs_are_the_clipped_v3_pin(self):
        self.assertEqual(Path("/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/inputs-v3"), module.G2)
        self.assertEqual("1667e5028f821f12e8272bed4da51eabb6499d090c0ac801c82f9901198993e1",
                         module.G2_OUTPUT_MANIFEST_SHA256)
        self.assertEqual("prepared/sedan-native-roads-clipped.kml", module.G2_ROADS)


class UrlAndExpectTests(unittest.TestCase):
    def test_osm_map_url_uses_the_g2_bbox(self):
        self.assertEqual("https://api.openstreetmap.org/api/0.6/map.json?bbox=", OSM_MAP_URL.split("{")[0])
        self.assertEqual("https://api.openstreetmap.org/api/0.6/map.json?bbox=4.938680,49.696684,4.955321,49.707316",
                         module.osm_map_url())

    def test_parse_expect_requires_exactly_osm_map(self):
        self.assertEqual({"osm-map": "ab"}, parse_expect(["osm-map=ab"]))
        with self.assertRaises(ValueError):
            parse_expect(["other=ab"])
        with self.assertRaises(ValueError):
            parse_expect([])
        with self.assertRaises(ValueError):
            parse_expect(["osm-map"])


class FakeResponse:
    def __init__(self, payload):
        self.payload = payload

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False

    def read(self):
        return self.payload


def osm_payload():
    nodes = [{"type": "node", "id": n, "lat": 49.70 + n / 1e4, "lon": 4.94 + n / 1e4} for n in (1, 2)]
    ways = [
        {"type": "way", "id": 11, "nodes": [1, 2], "tags": {"highway": "primary", "sidewalk": "both", "name": "Rue"}},
        {"type": "way", "id": 12, "nodes": [1, 2], "tags": {"highway": "footway", "footway": "sidewalk"}},
    ]
    relations = [{"type": "relation", "id": 13, "members": [], "tags": {"type": "route"}}]
    return json.dumps({"version": "0.6", "elements": nodes + ways + relations}).encode()


class FetchTests(unittest.TestCase):
    def test_writes_raw_map_and_receipt_with_counts_and_hashes(self):
        payload = osm_payload()
        out = Path(tempfile.mkdtemp(prefix="sidewalks-fetch-")) / "out"
        with mock.patch("urllib.request.urlopen", return_value=FakeResponse(payload)) as urlopen, \
                mock.patch("scripts.geo.sedan_sidewalks_inputs.time.sleep") as sleep:
            fetch(out)
        self.assertEqual(1, urlopen.call_count)
        self.assertEqual(0, sleep.call_count)
        self.assertEqual(payload, (out / "raw" / "osm-map.json").read_bytes())
        receipt = json.loads((out / "raw" / "fetch-receipt.json").read_text(encoding="utf-8"))
        self.assertEqual(["generated", "sources"], sorted(receipt))
        source = receipt["sources"][0]
        self.assertEqual("osm-map", source["name"])
        self.assertEqual("raw/osm-map.json", source["file"])
        self.assertEqual(module.osm_map_url(), source["url"])
        self.assertEqual(hashlib.sha256(payload).hexdigest(), source["sha256"])
        self.assertEqual(len(payload), source["bytes"])
        self.assertEqual({"elements": 5, "nodes": 2, "ways": 2, "relations": 1, "highwayWays": 2,
                          "sidewalkTaggedWays": 1, "footwaySidewalkWays": 1},
                         {key: source[key] for key in ("elements", "nodes", "ways", "relations", "highwayWays",
                                                       "sidewalkTaggedWays", "footwaySidewalkWays")})
        self.assertIn("selection: highway ways carrying a sidewalk tag; highway=footway ways with footway=sidewalk",
                      source["query"])
        self.assertIn("fetchedAt", source)

    def test_failing_download_writes_nothing(self):
        out = Path(tempfile.mkdtemp(prefix="sidewalks-fail-")) / "out"
        with mock.patch("urllib.request.urlopen", side_effect=urllib.error.URLError("down")) as urlopen, \
                mock.patch("scripts.geo.sedan_sidewalks_inputs.time.sleep") as sleep:
            with self.assertRaises(ValueError):
                fetch(out)
        self.assertEqual(3, urlopen.call_count)
        self.assertEqual(2, sleep.call_count)
        self.assertFalse(out.exists())

    def test_response_without_elements_is_retried_then_refused(self):
        out = Path(tempfile.mkdtemp(prefix="sidewalks-noel-")) / "out"
        bad = json.dumps({"remark": "runtime error"}).encode()
        with mock.patch("urllib.request.urlopen", return_value=FakeResponse(bad)), \
                mock.patch("scripts.geo.sedan_sidewalks_inputs.time.sleep"):
            with self.assertRaises(ValueError):
                fetch(out)
        self.assertFalse(out.exists())

    def test_existing_raw_map_is_refused(self):
        out = Path(tempfile.mkdtemp(prefix="sidewalks-exists-")) / "out"
        (out / "raw").mkdir(parents=True)
        (out / "raw" / "osm-map.json").write_text("{}", encoding="utf-8")
        with mock.patch("urllib.request.urlopen") as urlopen:
            with self.assertRaises(FileExistsError):
                fetch(out)
        self.assertEqual(0, urlopen.call_count)


def sample_road_kml():
    straight = [[X0 + 100, Y0 + 100], [X0 + 200, Y0 + 100]]
    path = [[X0 + 100, Y0 + 300], [X0 + 200, Y0 + 300]]
    return kml_document("sedan-proof-roads", [
        placemark_line("TRONROUT1", {"cleabs": "TRONROUT1", "nature": "Route à 1 chaussée",
                                     "roadTemplate": PAVED_TEMPLATE}, straight),
        placemark_line("TRONROUT2", {"cleabs": "TRONROUT2", "nature": "Sentier",
                                     "roadTemplate": PATH_TEMPLATE}, path),
    ])


def unclipped_road_kml():
    # Stands in for the unclipped native roads: a road the clipped set does not carry, so any
    # derivation that reads this file shows TRONROUT9 in its inventory.
    extra = [[X0 + 100, Y0 + 700], [X0 + 200, Y0 + 700]]
    return kml_document("sedan-proof-roads", [
        placemark_line("TRONROUT9", {"cleabs": "TRONROUT9", "nature": "Route à 1 chaussée",
                                     "roadTemplate": PAVED_TEMPLATE}, extra),
    ])


class BuildEndToEndTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="sidewalks-e2e-"))
        self.g2 = self.root / "g2"
        prepared = self.g2 / "prepared"
        prepared.mkdir(parents=True)
        (prepared / "sedan-native-roads-clipped.kml").write_text(sample_road_kml(), encoding="utf-8")
        (prepared / "sedan-native-roads.kml").write_text(unclipped_road_kml(), encoding="utf-8")
        (prepared / "sedan-proof-buildings.kml").write_text(kml_document("sedan-proof-buildings", [
            placemark_polygon("BAT1", {"cleabs": "BAT1"}, [rect(X0 + 100, Y0 + 108, X0 + 200, Y0 + 130)]),
        ]), encoding="utf-8")
        (prepared / "sedan-proof-water.kml").write_text(kml_document("sedan-proof-water", [
            placemark_polygon("WATER1", {}, [rect(X0 + 900, Y0 + 900, X0 + 950, Y0 + 950)]),
        ]), encoding="utf-8")
        (prepared / "sedan-proof-bridges.kml").write_text(kml_document("sedan-proof-bridges", [
            placemark_line("SPAN1", {"cleabs": "SPAN1"}, [[X0 + 900, Y0 + 500], [X0 + 950, Y0 + 500]]),
        ]), encoding="utf-8")
        (prepared / "sedan-extent.kml").write_bytes(b"extent")
        (prepared / "sedan-proof-parking.kml").write_text(kml_document("sedan-proof-parking", [
            placemark_polygon("PARK1", {}, [rect(X0 + 400, Y0 + 400, X0 + 450, Y0 + 450)]),
        ]), encoding="utf-8")
        (prepared / "sedan-proof-pedestrian.kml").write_text(kml_document("sedan-proof-pedestrian", [
            placemark_polygon("PED1", {}, [rect(X0 + 600, Y0 + 600, X0 + 650, Y0 + 650)]),
        ]), encoding="utf-8")
        (self.g2 / "textures-paved.json").write_text(json.dumps({"grass": "GrassType1"}), encoding="utf-8")
        (self.g2 / "manifest-paved-on.json").write_text(json.dumps({
            "defaultMaterial": "grass",
            "sources": [{"id": "sedan-extent", "kind": "kml", "path": "prepared/sedan-extent.kml",
                         "role": "extent", "label": "extent", "attribution": "IGN"}],
            "featureMappings": [],
            "materialRules": [{"material": "grass", "attribute": "paletteEntry"}],
        }), encoding="utf-8")
        listed = ["manifest-paved-on.json", "textures-paved.json", "prepared/sedan-extent.kml",
                  "prepared/sedan-native-roads.kml", "prepared/sedan-native-roads-clipped.kml",
                  "prepared/sedan-proof-buildings.kml",
                  "prepared/sedan-proof-water.kml", "prepared/sedan-proof-bridges.kml",
                  "prepared/sedan-proof-parking.kml", "prepared/sedan-proof-pedestrian.kml"]
        output = {"derivedFrom": {}, "files": {name: sha(self.g2 / name) for name in listed},
                  "manifestExcludesItself": True}
        (self.g2 / "output-manifest.json").write_text(json.dumps(output), encoding="utf-8")
        self.g2_sha = sha(self.g2 / "output-manifest.json")
        self.osm = self.make_raw(self.root / "inputs")

    def make_raw(self, inputs):
        raw = inputs / "raw"
        raw.mkdir(parents=True)
        payload = json.dumps({"version": "0.6", "elements": [
            {"type": "node", "id": 1, "lat": to_wgs84(X0 + 100, Y0 + 90)[1], "lon": to_wgs84(X0 + 100, Y0 + 90)[0]},
            {"type": "node", "id": 2, "lat": to_wgs84(X0 + 200, Y0 + 90)[1], "lon": to_wgs84(X0 + 200, Y0 + 90)[0]},
            {"type": "way", "id": 21, "nodes": [1, 2], "tags": {"highway": "residential", "sidewalk": "both"}},
        ]}).encode()
        (raw / "osm-map.json").write_bytes(payload)
        (raw / "fetch-receipt.json").write_text(json.dumps({"generated": "2026-12-10T00:00:00+01:00", "sources": [
            {"name": "osm-map", "file": "raw/osm-map.json", "sha256": hashlib.sha256(payload).hexdigest()}]}),
            encoding="utf-8")
        return hashlib.sha256(payload).hexdigest()

    def run_build(self, inputs, expect=None):
        expect = {"osm-map": self.osm} if expect is None else expect
        with mock.patch.multiple(module, G2=self.g2, G2_OUTPUT_MANIFEST_SHA256=self.g2_sha):
            return build(inputs, expect)

    def test_build_writes_every_output_and_a_complete_output_manifest(self):
        inputs = self.root / "inputs"
        summary = self.run_build(inputs)
        self.assertEqual(1, len(summary.splitlines()))
        for name in ("prepared/sedan-native-sidewalks.kml", "manifest-sidewalks.json", "sidewalk-inventory.json",
                     "output-manifest.json", "prepared/sedan-extent.kml", "prepared/sedan-native-roads.kml",
                     "prepared/sedan-native-roads-clipped.kml", "textures-paved.json"):
            self.assertTrue((inputs / name).exists(), name)
        self.assertEqual((self.g2 / "prepared" / "sedan-native-roads-clipped.kml").read_bytes(),
                         (inputs / "prepared" / "sedan-native-roads-clipped.kml").read_bytes())
        inventory = json.loads((inputs / "sidewalk-inventory.json").read_text(encoding="utf-8"))
        self.assertEqual(["aoi", "counts", "generated", "polylines", "roads", "rules", "sources"], sorted(inventory))
        self.assertEqual(8.0, inventory["rules"]["templateWidths"]["Sidewalk"]["gameUnits"])
        self.assertEqual(round(8.0 * 0.3048, 4), inventory["rules"]["templateWidths"]["Sidewalk"]["meters"])
        self.assertEqual(["TRONROUT1", "TRONROUT2"], [record["cleabs"] for record in inventory["roads"]])
        self.assertNotIn("TRONROUT9", json.dumps(inventory))
        self.assertEqual("osm-sidewalk-tag", inventory["roads"][0]["sideSource"])
        self.assertEqual(["left", "right"], inventory["roads"][0]["sides"])
        self.assertEqual(2, inventory["counts"]["emitted"]["polylines"])
        self.assertEqual({"osm": 2, "rule": 0}, {key: value["polylines"]
                                                 for key, value in inventory["counts"]["emitted"]["bySource"].items()})
        self.assertEqual("path", inventory["roads"][1]["sideSource"])
        self.assertEqual([], inventory["roads"][1]["sides"])
        self.assertEqual({"paved": 1, "path": 1}, inventory["counts"]["roads"])
        self.assertEqual(inventory["counts"]["emitted"]["segments"],
                         sum(len(polyline["points"]) - 1 for polyline in inventory["polylines"]))
        self.assertEqual(set(inventory["counts"]["emitted"]["bySource"]), {"osm", "rule"})
        output = json.loads((inputs / "output-manifest.json").read_text(encoding="utf-8"))
        self.assertTrue(output["manifestExcludesItself"])
        self.assertNotIn("output-manifest.json", output["files"])
        self.assertEqual(self.osm, output["derivedFrom"]["raw"]["osm-map"])
        self.assertEqual(self.g2_sha, output["derivedFrom"]["pavedAreasOutputManifestSha256"])
        on_disk = sorted(p.relative_to(inputs).as_posix() for p in inputs.rglob("*")
                         if p.is_file() and p.name != "output-manifest.json")
        self.assertEqual(on_disk, sorted(output["files"]))
        for name, digest in output["files"].items():
            self.assertEqual(digest, sha(inputs / name), name)

    def test_second_build_is_identical_apart_from_generated_fields(self):
        first = self.root / "first"
        second = self.root / "second"
        self.make_raw(first)
        self.run_build(first)
        (second / "raw").mkdir(parents=True)
        for name in ("osm-map.json", "fetch-receipt.json"):
            (second / "raw" / name).write_bytes((first / "raw" / name).read_bytes())
        self.run_build(second)
        files_first = {p.relative_to(first).as_posix() for p in first.rglob("*") if p.is_file()}
        files_second = {p.relative_to(second).as_posix() for p in second.rglob("*") if p.is_file()}
        self.assertEqual(files_first, files_second)
        for name in sorted(files_first - {"sidewalk-inventory.json", "output-manifest.json"}):
            self.assertEqual((first / name).read_bytes(), (second / name).read_bytes(), name)
        inv_first = json.loads((first / "sidewalk-inventory.json").read_text(encoding="utf-8"))
        inv_second = json.loads((second / "sidewalk-inventory.json").read_text(encoding="utf-8"))
        inv_first.pop("generated")
        inv_second.pop("generated")
        self.assertEqual(inv_first, inv_second)
        out_first = json.loads((first / "output-manifest.json").read_text(encoding="utf-8"))
        out_second = json.loads((second / "output-manifest.json").read_text(encoding="utf-8"))
        out_first["files"].pop("sidewalk-inventory.json")
        out_second["files"].pop("sidewalk-inventory.json")
        self.assertEqual(out_first, out_second)

    def test_rebuilding_into_the_same_directory_is_refused(self):
        inputs = self.root / "inputs"
        self.run_build(inputs)
        with self.assertRaises(FileExistsError):
            self.run_build(inputs)

    def test_wrong_expect_sha256_is_refused(self):
        inputs = self.root / "wrong"
        self.make_raw(inputs)
        with self.assertRaises(ValueError):
            self.run_build(inputs, {"osm-map": "0" * 64})
        self.assertFalse((inputs / "prepared" / "sedan-native-sidewalks.kml").exists())

    def test_wrong_g2_pin_is_refused(self):
        inputs = self.root / "pin"
        self.make_raw(inputs)
        with mock.patch.multiple(module, G2=self.g2, G2_OUTPUT_MANIFEST_SHA256="0" * 64):
            with self.assertRaises(ValueError):
                build(inputs, {"osm-map": self.osm})


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


# Drawn edges: RoadWidth x InTexture / 2, the ribbon the engine draws.
DRAWN_ROAD_HALF = TEMPLATE_WIDTH_UNITS[PAVED_TEMPLATE] * module.TEMPLATE_WIDTH_IN_TEXTURE[PAVED_TEMPLATE] / 2 \
    * METERS_PER_GAME_UNIT
RIBBON_HALF = TEMPLATE_WIDTH_UNITS[SIDEWALK_TEMPLATE] * module.TEMPLATE_WIDTH_IN_TEXTURE[SIDEWALK_TEMPLATE] / 2 \
    * METERS_PER_GAME_UNIT
# Extended ends stop one EXTENSION_STOP_BACKOFF_M short of the blocker edge; this bounds that offset.
EXTENSION_TOLERANCE_M = 2e-4
# Slanted fixture: the offset at y = OFFSET crosses both slanted edges, away from any axis-aligned bounds.
TRIANGLE = np.array([[-8.0, 3.0], [8.0, 3.0], [0.0, 9.0]])
TRIANGLE_EDGES = [((0.0, 9.0), (8.0, 3.0)), ((-8.0, 3.0), (0.0, 9.0))]
# Centreline ends stop at the drawn road or deck edge, then back off by the stop backoff.
ROAD_STOP_M = DRAWN_ROAD_HALF + module.EXTENSION_STOP_BACKOFF_M
# The stop set shrinks capsules by ORIGIN_TOLERANCE_M (1e-6); stop checks allow that plus rounding.
STOP_TOL_M = 1e-5
# Ribbon corners beside a road or deck edge clear it by at least this much.
CORNER_ROAD_TOLERANCE_M = 1e-3
CORNER_POLYGON_TOLERANCE_M = 1e-3
GOLDEN_UNEXTENDED_DIGEST = "417eedeccdff903a98e9fef89088b8e7f61afcb56d3d5c6129815e3a5ee69bd0"


def derive_all_digest(**options):
    roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]]), road("W", [[30, 60], [90, 60]])]
    tagged = [OsmLine(1, "E", "both", line([[-50, 0], [50, 0]])),
              OsmLine(2, "N", "left", line([[0, -50], [0, 50]])),
              OsmLine(3, "W", "no", line([[30, 60], [90, 60]]))]
    buildings = [rect(-5, 5, 5, 20)]
    ctx = SideContext.build(tagged, [], buildings)
    blockers = blockers_for(roads=roads, buildings=buildings, water=[rect(20, -5, 30, 10)],
                            bridges=[line([[-20, -20], [-20, 20]])], paved=[rect(40, -5, 45, 10)])
    with mock.patch.object(module, "MAP_RECTANGLE", (-1e9, -1e9, 1e9, 1e9)):
        records, polylines, total = module.derive_all(roads, ctx, blockers, **options)
    payload = json.dumps({"records": records, "total": total,
                          "polylines": [{**p, "points": p["points"].tolist()} for p in polylines]}, sort_keys=True)
    return hashlib.sha256(payload.encode()).hexdigest()


def ledger_parts(accounting):
    clipped = sum(accounting["clipped"][name]["lengthMeters"]
                  for name in ("building", "water", "bridgeDeck", "pavedArea", "mapExtent"))
    return (accounting["emitted"]["lengthMeters"] + accounting["trimmedCrossings"]["lengthMeters"]
            + clipped + accounting["droppedShort"]["lengthMeters"])


def clearance_to_polygon(point, ring) -> float:
    """Distance from point to the ring edges: positive outside, negative inside."""
    edges = list(zip(ring, np.roll(ring, -1, axis=0)))
    distance = float(min_distance_to_segments(point[None, :], edges)[0])
    inside = bool(module.blocked_mask(point[None, :], [module.Polygon([ring], 0.0)]).any())
    return -distance if inside else distance


class ExtensionTests(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.object(module, "MAP_RECTANGLE", (-1e9, -1e9, 1e9, 1e9))
        patcher.start()
        self.addCleanup(patcher.stop)

    def derive(self, points, side="left", extend=True, **fixtures):
        blockers = blockers_for(**fixtures)
        stops = extension_for(**fixtures) if extend else None
        return derive_side(line(points), side, blockers, extend_blockers=stops)

    def derive_validated(self, points, **fixtures):
        """Extended left side, accepted by validate_emitted against the stage's validation blockers."""
        pieces, accounting = self.derive(points, **fixtures)
        self.assertGreater(accounting["extended"]["ends"], 0)
        items = [{"id": f"SW-TEST-{number}", "points": piece} for number, piece in enumerate(pieces, 1)]
        validate_emitted(items, extension_for(delta=-module.VALIDATION_DELTA_M, **fixtures))
        return pieces

    def test_building_extended_end_passes_validation(self):
        pieces = self.derive_validated([[-50, 0], [50, 0]], roads=[road("E", [[-50, 0], [50, 0]])],
                                       buildings=[rect(-5, 5, 5, 20)])
        self.assertAlmostEqual(5 + module.CLIP_MARGIN_M, abs(pieces[0][-1, 0]), delta=EXTENSION_TOLERANCE_M)

    def test_water_extended_end_passes_validation(self):
        pieces = self.derive_validated([[-50, 0], [50, 0]], roads=[road("E", [[-50, 0], [50, 0]])],
                                       water=[rect(-5, -5, 5, 10)])
        self.assertAlmostEqual(5, abs(pieces[0][-1, 0]), delta=EXTENSION_TOLERANCE_M)

    def test_paved_area_extended_end_passes_validation(self):
        pieces = self.derive_validated([[-50, 0], [50, 0]], roads=[road("E", [[-50, 0], [50, 0]])],
                                       paved=[rect(-5, -5, 5, 10)])
        self.assertAlmostEqual(5, abs(pieces[0][-1, 0]), delta=EXTENSION_TOLERANCE_M)

    def test_crossing_road_extended_end_passes_validation(self):
        roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]])]
        pieces = self.derive_validated([[-50, 0], [50, 0]], roads=roads)
        self.assertAlmostEqual(ROAD_STOP_M, abs(pieces[0][-1, 0]), delta=STOP_TOL_M)

    def check_slanted_corners(self, points, polygon, margin, **fixtures):
        """Validated extension whose centreline moves toward the slanted edge and whose ribbon corners clear it."""
        pieces = self.derive_validated(points, **fixtures)
        baseline, _ = self.derive(points, extend=False, **fixtures)
        self.assertEqual(2, len(pieces))
        for piece, before, end_index in ((pieces[0], baseline[0], -1), (pieces[1], baseline[1], 0)):
            self.assertGreaterEqual(np.hypot(*(piece[end_index] - before[end_index])), module.MIN_EXTENSION_M)
            for corner in self.ribbon_corners(piece, end_index):
                self.assertGreaterEqual(clearance_to_polygon(corner, polygon), margin - CORNER_POLYGON_TOLERANCE_M,
                                        corner)

    def test_slanted_water_edge_end_clears_corners_and_validates(self):
        self.check_slanted_corners([[-50, 0], [50, 0]], TRIANGLE, 0.0, roads=[road("E", [[-50, 0], [50, 0]])],
                                   water=[TRIANGLE])

    def test_slanted_paved_edge_end_clears_corners_and_validates(self):
        self.check_slanted_corners([[-50, 0], [50, 0]], TRIANGLE, 0.0, roads=[road("E", [[-50, 0], [50, 0]])],
                                   paved=[TRIANGLE])

    def test_slanted_building_edge_end_clears_corners_and_validates(self):
        self.check_slanted_corners([[-50, 0], [50, 0]], TRIANGLE, module.CLIP_MARGIN_M,
                                   roads=[road("E", [[-50, 0], [50, 0]])], buildings=[TRIANGLE])

    def test_bridge_deck_extended_end_passes_validation(self):
        pieces = self.derive_validated([[-50, 0], [50, 0]], roads=[road("E", [[-50, 0], [50, 0]])],
                                       bridges=[line([[0, -20], [0, 20]])])
        self.assertAlmostEqual(ROAD_STOP_M, abs(pieces[0][-1, 0]), delta=STOP_TOL_M)

    def assert_extended_ledger(self, accounting, tolerance=1e-6):
        extended = accounting.get("extended", {}).get("lengthMeters", 0.0)
        self.assertLessEqual(abs(accounting["candidates"]["lengthMeters"] + extended - ledger_parts(accounting)),
                             tolerance)

    def test_crossing_road_end_extends_to_the_reduced_corridor(self):
        roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads)
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(ROAD_STOP_M, abs(pieces[0][-1, 0]), delta=STOP_TOL_M)
        self.assertAlmostEqual(ROAD_STOP_M, abs(pieces[1][0, 0]), delta=STOP_TOL_M)
        # The reduced stop set sits one trim tolerance inside the road half width.
        self.assertAlmostEqual(module.EXTENSION_STOP_BACKOFF_M, abs(pieces[0][-1, 0]) - DRAWN_ROAD_HALF, delta=STOP_TOL_M)
        self.assertAlmostEqual(-50, pieces[0][0, 0], places=9)
        self.assertAlmostEqual(50, pieces[1][-1, 0], places=9)
        self.assertEqual(2, accounting["extended"]["ends"])
        per_end = CORRIDOR - DRAWN_ROAD_HALF - module.EXTENSION_STOP_BACKOFF_M
        self.assertAlmostEqual(2 * per_end, accounting["extended"]["lengthMeters"], delta=2 * STOP_TOL_M)
        self.assertEqual(1, accounting["trimmedCrossings"]["cuts"])
        self.assert_extended_ledger(accounting)
        module.check_ledger(accounting)

    def test_building_end_extends_to_the_wall(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads, buildings=[rect(-5, 5, 5, 20)])
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(5 + module.CLIP_MARGIN_M, abs(pieces[0][-1, 0]), delta=EXTENSION_TOLERANCE_M)
        self.assertNotAlmostEqual(5 + SIDEWALK_HALF + 0.05, abs(pieces[0][-1, 0]), places=3)
        self.assert_extended_ledger(accounting)

    def test_parallel_run_beside_a_building_is_not_extended(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads, buildings=[rect(-100, 7.9, 100, 20)])
        self.assertEqual(1, len(pieces))
        self.assertAlmostEqual(-50, pieces[0][0, 0], places=9)
        self.assertAlmostEqual(50, pieces[0][-1, 0], places=9)
        self.assertEqual(0, accounting["extended"]["ends"])
        self.assertEqual(0.0, accounting["extended"]["lengthMeters"])

    def test_water_end_reaches_the_shore(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads, water=[rect(-5, -5, 5, 10)])
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(5, abs(pieces[0][-1, 0]), delta=EXTENSION_TOLERANCE_M)
        self.assertAlmostEqual(5, abs(pieces[1][0, 0]), delta=EXTENSION_TOLERANCE_M)
        self.assert_extended_ledger(accounting)

    def test_paved_area_end_reaches_the_polygon_edge(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads, paved=[rect(-5, -5, 5, 10)])
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(5, abs(pieces[0][-1, 0]), delta=EXTENSION_TOLERANCE_M)
        self.assert_extended_ledger(accounting)

    def test_bridge_deck_end_reaches_the_reduced_deck_corridor(self):
        roads = [road("E", [[-50, 0], [50, 0]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads, bridges=[line([[0, -20], [0, 20]])])
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(ROAD_STOP_M, abs(pieces[0][-1, 0]), delta=STOP_TOL_M)
        self.assert_extended_ledger(accounting)

    def ribbon_corners(self, piece, end_index):
        """Both drawn ribbon corners (end +/- RIBBON_HALF along the normal) of a piece end."""
        end = piece[end_index]
        toward = piece[1] if end_index == 0 else piece[-2]
        heading = end - toward
        unit = heading / np.hypot(*heading)
        normal = np.array([-unit[1], unit[0]]) * RIBBON_HALF
        return [end + normal, end - normal]

    def test_oblique_crossing_keeps_both_ribbon_corners_off_the_road(self):
        roads = [road("E", [[-50, 0], [50, 0]]), road("C", [[-50, -50], [50, 50]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=roads)
        self.assertEqual(2, len(pieces))
        self.assertEqual(2, accounting["extended"]["ends"])
        crossing = [((-50.0, -50.0), (50.0, 50.0))]
        for piece, end_index in ((pieces[0], -1), (pieces[1], 0)):
            for corner in self.ribbon_corners(piece, end_index):
                distance = min_distance_to_segments(corner[None, :], crossing)[0]
                self.assertGreaterEqual(distance, DRAWN_ROAD_HALF - CORNER_ROAD_TOLERANCE_M, corner)

    def test_oblique_bridge_keeps_both_ribbon_corners_off_the_deck(self):
        deck = [[-20, -20], [20, 20]]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], roads=[road("E", [[-50, 0], [50, 0]])],
                                         bridges=[line(deck)])
        self.assertEqual(2, len(pieces))
        segment = [((-20.0, -20.0), (20.0, 20.0))]
        for piece, end_index in ((pieces[0], -1), (pieces[1], 0)):
            for corner in self.ribbon_corners(piece, end_index):
                distance = min_distance_to_segments(corner[None, :], segment)[0]
                self.assertGreaterEqual(distance, DRAWN_ROAD_HALF - CORNER_ROAD_TOLERANCE_M, corner)

    def test_width_scaled_crossing_ends_stop_at_the_drawn_ribbon_edge(self):
        # Width-scaled road (roadWidthScale 0.4166): the drawn ribbon half width is 1.9999 m, not the offset.
        scale = 0.4166
        east, north = [[-50, 0], [50, 0]], [[0, -50], [0, 50]]
        roads = [Road("E", "Route", PAVED_TEMPLATE, line(east), scale),
                 Road("N", "Route", PAVED_TEMPLATE, line(north), scale)]
        ctx = SideContext.build([OsmLine(1, "E", "both", line(east))], [], [])
        _, polylines, total = module.derive_all(roads, ctx, blockers_for(roads=roads),
                                                extend_blockers=extension_for(roads=roads))
        drawn = module.drawn_half_width(PAVED_TEMPLATE, scale)
        self.assertEqual(4, total["extended"]["ends"])
        for polyline in polylines:
            (near,) = [end for end in (polyline["points"][0], polyline["points"][-1]) if abs(end[0]) < 10]
            self.assertGreaterEqual(abs(near[0]), drawn - 1e-3)
            self.assertLessEqual(abs(near[0]), drawn + 3e-4)

    def test_bridge_deck_crossing_stops_at_the_drawn_deck_edge_plus_backoff(self):
        pieces, _ = self.derive([[-50, 0], [50, 0]], roads=[road("E", [[-50, 0], [50, 0]])],
                                bridges=[line([[0, -20], [0, 20]])])
        self.assertEqual(2, len(pieces))
        self.assertAlmostEqual(DRAWN_ROAD_HALF + module.EXTENSION_STOP_BACKOFF_M, abs(pieces[0][-1, 0]), delta=STOP_TOL_M)
        self.assertAlmostEqual(DRAWN_ROAD_HALF + module.EXTENSION_STOP_BACKOFF_M, abs(pieces[1][0, 0]), delta=STOP_TOL_M)

    def test_perpendicular_crossing_stops_at_the_reduced_corridor(self):
        # The centreline stops at the drawn road edge and backs off, so the gap to that edge is the backoff.
        roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]])]
        pieces, _ = self.derive([[-50, 0], [50, 0]], roads=roads)
        gap = module.EXTENSION_STOP_BACKOFF_M
        for piece, end_index in ((pieces[0], -1), (pieces[1], 0)):
            self.assertAlmostEqual(ROAD_STOP_M, abs(piece[end_index, 0]), delta=STOP_TOL_M)
            self.assertAlmostEqual(gap, abs(piece[end_index, 0]) - DRAWN_ROAD_HALF, delta=STOP_TOL_M)

    def test_oblique_building_wall_keeps_both_ribbon_corners_clear(self):
        # Road D runs at 45 degrees into the wall x = 6, so the sidewalk meets it obliquely.
        wall = rect(6, -20, 20, 20)
        roads = [road("D", [[-30, -30], [30, 30]])]
        pieces, accounting = self.derive([[-30, -30], [30, 30]], roads=roads, buildings=[wall])
        self.assertGreater(accounting["extended"]["ends"], 0)
        # Blocked at a margin of CLIP_MARGIN_M - 1e-3: a corner inside the wall or closer than that is blocked.
        clearance = list(blockers_for(buildings=[wall], delta=-SIDEWALK_HALF - 1e-3)["building"])
        for piece in pieces:
            for end_index in (0, -1):
                for corner in self.ribbon_corners(piece, end_index):
                    self.assertFalse(module.blocked_mask(corner[None, :], clearance).any(), corner)

    def test_map_rectangle_end_is_not_extended(self):
        roads = [road("E", [[X0 + 1100, Y0 + 500], [X0 + 1200, Y0 + 500]])]
        with mock.patch.object(module, "MAP_RECTANGLE", MAP_RECTANGLE):
            blockers = blockers_for(roads=roads)
            stops = extension_for(roads=roads)
            pieces, accounting = derive_side(line([[X0 + 1100, Y0 + 500], [X0 + 1200, Y0 + 500]]), "left",
                                             blockers, extend_blockers=stops)
        self.assertEqual(1, len(pieces))
        self.assertAlmostEqual(MAP_RECTANGLE[2], pieces[0][-1, 0], delta=1e-9)
        self.assertEqual(0, accounting["extended"]["ends"])

    def test_extension_off_keeps_the_accounting_shape_and_ledger(self):
        roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]])]
        pieces, accounting = self.derive([[-50, 0], [50, 0]], extend=False, roads=roads)
        self.assertNotIn("extended", accounting)
        self.assertEqual({"candidates", "trimmedCrossings", "clipped", "droppedShort", "emitted"},
                         set(module.empty_accounting()))
        self.assertEqual({"ends": 0, "lengthMeters": 0.0}, module.empty_accounting(extend=True)["extended"])
        self.assertAlmostEqual(CORRIDOR, abs(pieces[0][-1, 0]), places=6)
        module.check_ledger(accounting)

    def test_probe_past_the_maximum_extends_only_the_maximum(self):
        self.assertAlmostEqual(2 * SIDEWALK_HALF, module.MAX_EXTENSION_M, places=12)
        grown, ends, added = module.extend_blocked_ends(line([[0, 0], [10, 0]]), BlockerIndex([]), False, True)
        self.assertEqual(1, ends)
        self.assertAlmostEqual(2 * SIDEWALK_HALF, added, places=9)
        self.assertAlmostEqual(10 + 2 * SIDEWALK_HALF, grown[-1, 0], places=9)
        grown, ends, added = module.extend_blocked_ends(line([[0, 0], [10, 0]]), BlockerIndex([]), True, False)
        self.assertAlmostEqual(-2 * SIDEWALK_HALF, grown[0, 0], places=9)
        self.assertAlmostEqual(2 * SIDEWALK_HALF, added, places=9)

    def test_derive_all_with_extension_reports_extended_totals(self):
        roads = [road("E", [[-50, 0], [50, 0]]), road("N", [[0, -50], [0, 50]])]
        tagged = [OsmLine(1, "E", "both", line([[-50, 0], [50, 0]]))]
        ctx = SideContext.build(tagged, [], [])
        blockers = blockers_for(roads=roads)
        stops = extension_for(roads=roads)
        _, polylines, total = module.derive_all(roads, ctx, blockers, extend_blockers=stops)
        self.assertEqual(4, len(polylines))
        self.assertEqual(4, total["extended"]["ends"])
        self.assertAlmostEqual(4 * (CORRIDOR - DRAWN_ROAD_HALF - module.EXTENSION_STOP_BACKOFF_M),
                               total["extended"]["lengthMeters"], delta=4 * STOP_TOL_M)
        module.check_ledger(total)
        self.assert_extended_ledger(total)

    def test_derive_all_without_extension_matches_the_unextended_output(self):
        self.assertEqual(GOLDEN_UNEXTENDED_DIGEST, derive_all_digest(extend_blockers=None))


if __name__ == "__main__":
    unittest.main()
