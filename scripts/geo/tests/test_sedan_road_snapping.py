import json
import math
import os
import unittest
from xml.etree import ElementTree

from scripts.geo import sedan_road_snapping as snap
from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_lot_road_clipping import Road
from scripts.geo.sedan_trees_inputs import to_wgs84
from scripts.geo.tests import test_sedan_edge_extension_vectors as edge

BASE_X, BASE_Y = to_utm(4.95, 49.70)
KML_NS = "{http://www.opengis.net/kml/2.2}"
KML_NS_URI = "http://www.opengis.net/kml/2.2"
WIDTHS_KML = "/mnt/pit2/panopticon/geo-proof/r6-double-extent-v1/inputs-v5/prepared/sedan-native-roads-widths.kml"
EXTENT_1X = (639841.997, 5506768.179, 640941.997, 5507868.179)
EXTENT_2X = (639292, 5506218, 641492, 5508418)


def token(dx, dy, z=10.0):
    lon, lat = to_wgs84(BASE_X + dx, BASE_Y + dy)
    return f"{lon:.8f},{lat:.8f},{z:.1f}"


def road(rid, points, z=10.0, **attributes):
    attrs = {"nature": "Route à 1 chaussée", "importance": "5", "roadTemplate": "TwoLaneDarkDotted"}
    attrs.update(attributes)
    return Road(rid, attrs, [token(x, y, z) for x, y in points], block="")


def xy(road_obj):
    return [(round(x - BASE_X, 6), round(y - BASE_Y, 6)) for x, y, _ in road_obj.points_utm]


def index_of(road_obj, point, eps=0.02):
    for i, (x, y) in enumerate(xy(road_obj)):
        if math.hypot(x - point[0], y - point[1]) < eps:
            return i
    return None


class SnapSynthetic(unittest.TestCase):
    def test_t_junction_gap_joins_and_shares_vertex(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 3)])
        out, records = snap.snap_dangling_ends([target, dangling])
        new_t, new_d = out
        self.assertEqual(len(records), 1)
        self.assertEqual(records[0]["cleabs"], "D")
        self.assertEqual(records[0]["target"], "T")
        self.assertEqual(new_d.id, "D")
        self.assertIsNotNone(index_of(new_t, (50, 0)), "target must gain a vertex at the foot point")
        self.assertEqual(new_d.coordinates[-1], new_t.coordinates[index_of(new_t, (50, 0))],
                         "dangling end and target vertex must be the same token")
        self.assertEqual(new_d.coordinates[0], dangling.coordinates[0], "far end must stay put")

    def test_gap_beyond_tolerance_is_untouched(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 9.0)])
        out, records = snap.snap_dangling_ends([target, dangling])
        self.assertEqual(records, [])
        self.assertEqual(out[0].coordinates, target.coordinates)
        self.assertEqual(out[1].coordinates, dangling.coordinates)

    def test_dead_end_with_no_road_is_untouched(self):
        lone = road("L", [(0, 0), (10, 0), (10, 10)])
        out, records = snap.snap_dangling_ends([lone])
        self.assertEqual(records, [])
        self.assertEqual(out[0].coordinates, lone.coordinates)

    def test_idempotent_second_pass_changes_nothing(self):
        roads = [road("T", [(0, 0), (100, 0)]), road("D", [(50, 40), (50, 3)]),
                 road("E", [(20, -30), (20, -2.5)])]
        first, first_records = snap.snap_dangling_ends(roads)
        self.assertEqual(len(first_records), 2)
        second, second_records = snap.snap_dangling_ends(first)
        self.assertEqual(second_records, [])
        self.assertEqual([r.coordinates for r in second], [r.coordinates for r in first])

    def test_own_line_is_never_a_snap_target(self):
        # Hook whose free end (17, 3) sits 3 m from its own segment (20, 50)-(20, 3), and no other road.
        loop = road("U", [(0, 0), (0, 50), (20, 50), (20, 3), (17, 3)])
        out, records = snap.snap_dangling_ends([loop])
        self.assertEqual(records, [])
        self.assertEqual(out[0].coordinates, loop.coordinates)

    def test_attributes_and_ids_preserved(self):
        target = road("T", [(0, 0), (100, 0)], width="x", roadWidthScale="1.2")
        dangling = road("D", [(50, 40), (50, 3)], roadTemplate="DirtPath1", importance="4")
        out, _ = snap.snap_dangling_ends([target, dangling])
        self.assertEqual([r.id for r in out], ["T", "D"])
        self.assertEqual(out[0].attributes, target.attributes)
        self.assertEqual(out[1].attributes, dangling.attributes)

    def test_existing_vertices_never_moved(self):
        target = road("T", [(0, 0), (30, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 3)])
        out, _ = snap.snap_dangling_ends([target, dangling])
        self.assertEqual(out[0].coordinates[0], target.coordinates[0])
        self.assertEqual(out[0].coordinates[-1], target.coordinates[-1])
        remaining = [c for c in out[0].coordinates if c in target.coordinates]
        self.assertEqual(remaining, target.coordinates)
        self.assertEqual(out[1].coordinates[0], dangling.coordinates[0])

    def test_existing_vertex_near_foot_is_reused(self):
        target = road("T", [(0, 0), (50, 0), (100, 0)])
        dangling = road("D", [(50.01, 40), (50.01, 3)])
        out, records = snap.snap_dangling_ends([target, dangling])
        self.assertEqual(records[0]["mode"], "existing-vertex")
        self.assertEqual(len(out[0].coordinates), len(target.coordinates))
        self.assertEqual(out[1].coordinates[-1], target.coordinates[1])

    def test_start_end_is_snapped_too(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 3), (50, 40)])
        out, records = snap.snap_dangling_ends([target, dangling])
        self.assertEqual(records[0]["end"], "start")
        self.assertEqual(out[1].coordinates[0], out[0].coordinates[index_of(out[0], (50, 0))])

    def test_end_inside_boundary_margin_is_untouched(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 3)])
        boundary = (BASE_X + 50 - 0.2, BASE_Y - 100, BASE_X + 200, BASE_Y + 100)
        # The end sits at x = 50 and the boundary's west edge is 50.2 m from the origin, 0.2 m away.
        out, records = snap.snap_dangling_ends([target, dangling], boundary=boundary)
        self.assertEqual(records, [])
        self.assertEqual(out[1].coordinates, dangling.coordinates)

    def test_end_outside_boundary_is_untouched_and_inside_is_snapped(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 3)])
        far = (BASE_X + 500, BASE_Y - 500, BASE_X + 800, BASE_Y + 500)
        out, records = snap.snap_dangling_ends([target, dangling], boundary=far)
        self.assertEqual(records, [])
        inside = (BASE_X - 500, BASE_Y - 500, BASE_X + 500, BASE_Y + 500)
        _, records = snap.snap_dangling_ends([target, dangling], boundary=inside)
        self.assertEqual(len(records), 1)

    def test_very_close_end_is_joined_without_a_short_segment(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 0.03)])
        out, records = snap.snap_dangling_ends([target, dangling])
        self.assertEqual(records[0]["mode"], "touch")
        self.assertIsNotNone(index_of(out[0], (50, 0.03), eps=0.02))
        self.assertEqual(out[1].coordinates, dangling.coordinates)

    def test_no_segment_shorter_than_minimum_is_created(self):
        target = road("T", [(0, 0), (100, 0)])
        dangling = road("D", [(50, 40), (50, 3)])
        out, _ = snap.snap_dangling_ends([target, dangling])
        for line in out:
            pts = line.points_utm
            for a, b in zip(pts, pts[1:]):
                self.assertGreaterEqual(math.hypot(b[0] - a[0], b[1] - a[1]), snap.VERTEX_EPSILON_M)


def _load_kml(path):
    roads = []
    for placemark in ElementTree.parse(path).getroot().iter(KML_NS + "Placemark"):
        attributes = {item.get("name"): item.findtext(KML_NS + "value", default="")
                      for item in placemark.iterfind(f"{KML_NS}ExtendedData/{KML_NS}Data")}
        text = placemark.find(f".//{KML_NS}LineString/{KML_NS}coordinates").text
        roads.append(Road(placemark.get("id"), attributes, text.split(), block=""))
    return roads


def _utm_pts(roads):
    return [[(x, y) for x, y, _ in r.points_utm] for r in roads]


def _degree_one_ends(roads, boundary):
    """Free ends with no other vertex within 0.05 m, away from the boundary (brute force)."""
    pts = _utm_pts(roads)
    vertices = [(fi, k, p) for fi, line in enumerate(pts) for k, p in enumerate(line)]
    ends = []
    for fi, line in enumerate(pts):
        for k in (0, len(line) - 1):
            p = line[k]
            if any((gi, gk) != (fi, k) and math.hypot(p[0] - q[0], p[1] - q[1]) < 0.05
                   for gi, gk, q in vertices):
                continue
            if boundary and (not (boundary[0] <= p[0] <= boundary[2] and boundary[1] <= p[1] <= boundary[3])
                             or min(abs(p[0] - boundary[0]), abs(p[0] - boundary[2]),
                                    abs(p[1] - boundary[1]), abs(p[1] - boundary[3])) < 0.5):
                continue
            ends.append((fi, k, p))
    return ends


def _nearest_other(p, pts, own):
    best = 1e18
    for fi, line in enumerate(pts):
        if fi == own:
            continue
        for a, b in zip(line, line[1:]):
            dx, dy = b[0] - a[0], b[1] - a[1]
            L = dx * dx + dy * dy
            t = 0.0 if L == 0 else max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / L))
            best = min(best, math.hypot(p[0] - a[0] - t * dx, p[1] - a[1] - t * dy))
    return best


@unittest.skipUnless(os.path.isfile(WIDTHS_KML), "real r6 road KML not present")
class SnapRealRoads(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.roads = _load_kml(WIDTHS_KML)

    def test_1x_near_misses_join_and_no_stubs_are_added(self):
        before = _degree_one_ends(self.roads, EXTENT_2X)
        pts = _utm_pts(self.roads)
        near = [(fi, k, p) for fi, k, p in before
                if EXTENT_1X[0] <= p[0] <= EXTENT_1X[2] and EXTENT_1X[1] <= p[1] <= EXTENT_1X[3]
                and _nearest_other(p, pts, fi) <= snap.SNAP_TOLERANCE_M]
        self.assertGreater(len(near), 0, "the 1x extent must contain measurable near-misses")

        out, records = snap.snap_dangling_ends(self.roads, boundary=EXTENT_2X)
        after = _degree_one_ends(out, EXTENT_2X)
        after_pts = _utm_pts(out)
        still = [(fi, k, p) for fi, k, p in after
                 if EXTENT_1X[0] <= p[0] <= EXTENT_1X[2] and EXTENT_1X[1] <= p[1] <= EXTENT_1X[3]
                 and _nearest_other(p, after_pts, fi) <= snap.SNAP_TOLERANCE_M]
        self.assertEqual(still, [], "no 1x near-miss may remain within tolerance")

        before_keys = {(round(p[0], 2), round(p[1], 2)) for _, _, p in before}
        new_keys = {(round(p[0], 2), round(p[1], 2)) for _, _, p in after} - before_keys
        self.assertEqual(new_keys, set(), "snapping must not create new free ends")

        inside_1x = [r for r in records if EXTENT_1X[0] <= r["point"][0] <= EXTENT_1X[2]
                     and EXTENT_1X[1] <= r["point"][1] <= EXTENT_1X[3]]
        self.assertEqual(len(inside_1x), len(near))

    def test_second_pass_on_real_roads_changes_nothing(self):
        out, _ = snap.snap_dangling_ends(self.roads, boundary=EXTENT_2X)
        again, records = snap.snap_dangling_ends(out, boundary=EXTENT_2X)
        self.assertEqual(records, [])
        self.assertEqual([r.coordinates for r in again], [r.coordinates for r in out])


class SnapWiringTests(edge.Base):
    def setUp(self):
        super().setUp()
        self.water_out()
        edge.vec.stage_bridges(self.out, self.wfs)
        edge.write_text(os.path.join(self.out, edge.vec.REL["roads_raw"]), edge.roads_kml(
            (edge.BRIDGE, "Route à 1 chaussée", "7", [(640300, 5507150), (640500, 5507150)]),
            ("TRONROUT_PAVED", "Route à 1 chaussée", "7", [(640000, 5507000), (640300, 5507000)]),
            ("TRONROUT_NEAR", "Route à 1 chaussée", "7", [(640300, 5507040), (640300, 5507003)]),
        ))
        # Far from the roads, so the lot clip leaves them whole.
        edge.write_text(os.path.join(self.out, edge.vec.REL["parking"]),
                        edge.lot_kml(("PARK1", edge.sq(641000, 5506000, 641010, 5506010))))

    def _last_token(self, text, cleabs):
        root = ElementTree.fromstring(text)
        for placemark in root.iter(f"{{{KML_NS_URI}}}Placemark"):
            if placemark.get("id") == cleabs:
                coords = placemark.find(f".//{{{KML_NS_URI}}}coordinates").text.split()
                return coords[-1]
        raise AssertionError(f"{cleabs} not in widths roads")

    def test_snapped_source_end_reaches_widths_roads(self):
        edge.vec.stage_native_and_widths(self.out, {edge.BRIDGE})
        receipt = json.loads(edge._text(os.path.join(self.out, edge.vec.DERIVATION, "road-widths.json")))
        self.assertEqual(receipt["snapping"]["snapped"], 1)
        self.assertEqual(receipt["snapping"]["byMode"], {"existing-vertex": 1})
        widths_text = edge._text(os.path.join(self.out, edge.vec.REL["widths_roads"]))
        self.assertEqual(self._last_token(widths_text, "TRONROUT_PAVED"), self._last_token(widths_text, "TRONROUT_NEAR"))

    def test_boundary_passed_by_stage_skips_edge_ends(self):
        edge.vec.stage_native_and_widths(self.out, {edge.BRIDGE}, boundary=(639000.0, 5506000.0, 640300.2, 5508000.0))
        receipt = json.loads(edge._text(os.path.join(self.out, edge.vec.DERIVATION, "road-widths.json")))
        self.assertEqual(receipt["snapping"]["snapped"], 0)
        self.assertEqual(receipt["snapping"]["boundary"], [639000.0, 5506000.0, 640300.2, 5508000.0])


if __name__ == "__main__":
    unittest.main()
