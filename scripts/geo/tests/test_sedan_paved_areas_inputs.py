import hashlib
import json
import math
import struct
import tempfile
import unittest
import urllib.error
import urllib.parse
import xml.etree.ElementTree as ET
from pathlib import Path
from unittest import mock

import numpy as np

from scripts.geo.sedan_bridges_inputs import to_utm
from scripts.geo.sedan_lot_road_clipping import Road, write_roads
from scripts.geo.sedan_paved_areas_inputs import (
    AOI,
    KML_NS,
    PARKING_TEXTURES,
    PEDESTRIAN_TEXTURES,
    Candidate,
    Ortho,
    big_entries,
    build,
    class_selection,
    collect_candidates,
    derive,
    evaluate_area,
    inventory_class,
    overpass_bbox,
    overpass_query,
    parking_justification,
    parse_expect,
    polygons_kml,
    read_big_entry,
    NAMED_KEEP_ROADS,
    rules_record,
    terrain_texture_bindings,
    texture_candidates,
    wfs_url,
)
from scripts.geo.sedan_trees_inputs import to_wgs84

X0, Y0, X1, Y1 = AOI
KML = {"k": KML_NS}


def square(xa, ya, xb, yb):
    return [(xa, ya), (xb, ya), (xb, yb), (xa, yb), (xa, ya)]


def bdtopo_rings(ring):
    return [[[(x, y, -1000.0) for x, y in ring]]]


def bdtopo_feature(cleabs, rings, nature="Parking", fictif=False):
    return {"type": "Feature", "geometry": {"type": "MultiPolygon", "coordinates": rings},
            "properties": {"cleabs": cleabs, "nature": nature, "fictif": fictif, "toponyme": "Place de test"}}


def osm_points(ring):
    return [{"lat": lat, "lon": lon} for lon, lat in (to_wgs84(x, y) for x, y in ring)]


def osm_way(osm_id, ring, **tags):
    return {"type": "way", "id": osm_id, "tags": tags, "geometry": osm_points(ring)}


def osm_relation(osm_id, outers, inners, **tags):
    members = [{"type": "way", "role": "outer", "geometry": osm_points(ring)} for ring in outers]
    members += [{"type": "way", "role": "inner", "geometry": osm_points(ring)} for ring in inners]
    return {"type": "relation", "id": osm_id, "tags": tags, "members": members}


def grey_ortho(rgb=(120, 120, 120), shift=0.0):
    pixels = np.empty((1100, 1100, 3), dtype=np.uint8)
    pixels[:] = rgb
    return Ortho(pixels, X0 + shift, Y1, 1.0, 1.0)


ROAD_ID = "TRONROUT0000000000000001"


def coordinate_token(x, y, z=100.0):
    lon, lat = to_wgs84(x, y)
    return f"{lon:.8f},{lat:.8f},{z:.1f}"


BRIDGES_KML = (
    '<?xml version="1.0" encoding="UTF-8"?>\n'
    '<kml xmlns="http://www.opengis.net/kml/2.2">\n'
    '  <Document id="sedan-proof-bridges">\n'
    "    <Folder>\n"
    "      <name>bridges</name>\n"
    '      <Placemark id="TRONROUT0000000000000009">\n'
    "        <name>TRONROUT0000000000000009</name>\n"
    "        <LineString>\n"
    f"          <coordinates>{coordinate_token(X0 + 900, Y0 + 900)} {coordinate_token(X0 + 950, Y0 + 950)}</coordinates>\n"
    "        </LineString>\n"
    "      </Placemark>\n"
    "    </Folder>\n"
    "  </Document>\n"
    "</kml>\n"
)


def evaluate(candidate, ortho=None):
    return evaluate_area(candidate, ortho if ortho is not None else grey_ortho())


def parking_ways():
    return [
        osm_way(1, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), amenity="parking", parking="surface"),
        osm_way(2, square(X0 + 300, Y0 + 100, X0 + 400, Y0 + 200), amenity="parking", parking="surface"),
        osm_way(3, square(X0 + 500, Y0 + 100, X0 + 600, Y0 + 200), amenity="parking", parking="surface"),
    ]


def candidates_for(features=(), ways=(), elements=None):
    overpass = {"elements": elements if elements is not None else ways}
    return collect_candidates("parking", {"features": list(features)}, {"features": []}, overpass)


def candidates_text(features=(), elements=None):
    overpass = {"elements": elements if elements is not None else []}
    return collect_candidates("pedestrian", {"features": []}, {"features": list(features)}, overpass)


class ClipTests(unittest.TestCase):
    def test_polygon_inside_is_kept(self):
        inside = Candidate("p1", "parking", "osm", None, {}, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), [])
        item = evaluate(inside)
        self.assertEqual("kept", item.status)
        self.assertEqual(10000.0, round(item.area_square_meters, 6))
        self.assertEqual(10000, len(item.samples))
        self.assertEqual([120.0, 120.0, 120.0], item.median)
        self.assertIsNone(item.reason)

    def test_polygon_crossing_the_edge_is_clipped(self):
        crossing = Candidate("p2", "parking", "osm", None, {}, square(X1 - 50, Y0 + 100, X1 + 50, Y0 + 200), [])
        item = evaluate(crossing)
        self.assertEqual("clipped", item.status)
        self.assertEqual(5000.0, round(item.area_square_meters, 6))

    def test_polygon_outside_is_dropped(self):
        outside = Candidate("p3", "parking", "osm", None, {}, square(X1 + 100, Y0 + 100, X1 + 200, Y0 + 200), [])
        item = evaluate(outside)
        self.assertEqual(("dropped", "outside-aoi"), (item.status, item.reason))
        self.assertIsNone(item.area_square_meters)

    def test_sliver_overlap_is_degenerate(self):
        sliver = Candidate("p4", "parking", "osm", None, {}, square(X1 - 0.5, Y0 + 100, X1 + 0.5, Y0 + 101), [])
        item = evaluate(sliver)
        self.assertEqual(("dropped", "degenerate"), (item.status, item.reason))
        self.assertEqual(0.5, item.area_square_meters)


class DropReasonTests(unittest.TestCase):
    def test_bdtopo_fictive_placeholder(self):
        candidates = candidates_for(features=[bdtopo_feature("EQ_1", bdtopo_rings(square(X0 + 1, Y0 + 1, X0 + 6, Y0 + 6)), fictif=True)])
        self.assertIsNone(candidates[0].outer)
        self.assertEqual("fictive-placeholder", candidates[0].reason)

    def test_osm_non_surface_parking(self):
        candidates = candidates_for(elements=[osm_way(9, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), amenity="parking", parking="underground")])
        self.assertEqual("non-surface-parking", candidates[0].reason)

    def test_osm_node_is_not_an_area(self):
        candidates = candidates_for(elements=[{"type": "node", "id": 5, "tags": {"amenity": "parking"}}])
        self.assertEqual("not-an-area", candidates[0].reason)

    def test_osm_open_way_is_not_an_area(self):
        open_ring = square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200)[:-1]
        candidates = candidates_for(elements=[osm_way(6, open_ring, amenity="parking")])
        self.assertEqual("not-an-area", candidates[0].reason)

    def test_relation_with_unclosed_member_is_unsupported(self):
        open_ring = square(X0 + 100, Y0 + 100, X0 + 130, Y0 + 130)[:-1]
        candidates = candidates_for(elements=[osm_relation(7, [open_ring], [], amenity="parking")])
        self.assertEqual("unsupported-ring", candidates[0].reason)

    def test_no_ortho_samples(self):
        inside = Candidate("p5", "parking", "osm", None, {}, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), [])
        item = evaluate(inside, Ortho(np.zeros((3, 3, 3), dtype=np.uint8), X0 + 50000, Y1, 1.0, 1.0))
        self.assertEqual(("dropped", "no-ortho-samples"), (item.status, item.reason))

    def test_vegetation_gate_is_pedestrian_only(self):
        green = grey_ortho((40, 140, 60))
        pedestrian = Candidate("w1", "pedestrian", "osm", None, {}, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), [])
        parking = Candidate("p6", "parking", "osm", None, {}, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), [])
        self.assertEqual(("dropped", "vegetation-in-ortho"),
                         (evaluate(pedestrian, green).status, evaluate(pedestrian, green).reason))
        self.assertEqual("kept", evaluate(parking, green).status)


class RelationHoleTests(unittest.TestCase):
    def test_inner_ring_becomes_a_hole(self):
        outer = square(X0 + 100, Y0 + 100, X0 + 130, Y0 + 130)
        inner = square(X0 + 110, Y0 + 110, X0 + 120, Y0 + 120)
        candidates = candidates_for(elements=[osm_relation(8, [outer], [inner], amenity="parking")])
        self.assertEqual(1, len(candidates))
        self.assertEqual("osm-relation-8-1", candidates[0].id)
        item = evaluate(candidates[0])
        self.assertEqual("kept", item.status)
        self.assertAlmostEqual(800.0, item.area_square_meters, delta=0.01)
        self.assertEqual(800, len(item.samples))
        self.assertEqual(1, len(item.holes))


class JustificationTests(unittest.TestCase):
    def test_counts(self):
        features = [bdtopo_feature("EQ_1", bdtopo_rings(square(X0 + 1, Y0 + 1, X0 + 6, Y0 + 6)), fictif=True),
                    bdtopo_feature("EQ_2", bdtopo_rings(square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200)))]
        elements = parking_ways() + [{"type": "node", "id": 5, "tags": {"amenity": "parking"}}]
        candidates = candidates_for(features=features, elements=elements)
        evaluated = [evaluate_area(candidate, grey_ortho()) for candidate in candidates]
        self.assertEqual({"bdTopoCandidates": 2, "bdTopoFictive": 1, "bdTopoKept": 1, "osmKept": 3},
                         parking_justification(candidates, evaluated))
        counts = inventory_class("parking", evaluated)["counts"]
        self.assertEqual({"candidates": 6, "kept": 4, "clipped": 0, "dropped": 2}, counts)
        self.assertEqual({"not-an-area": 1, "fictive-placeholder": 1},
                         inventory_class("parking", evaluated)["droppedByReason"])
        self.assertEqual({"bdtopo": 1, "osm": 3}, inventory_class("parking", evaluated)["keptBySource"])


class SelectionTests(unittest.TestCase):
    def candidate(self, name, rgb):
        return {"terrainName": name, "textureFile": f"{name}.tga", "sizePx": 8, "meanRGB": list(rgb)}

    def test_nearest_by_euclidean_distance(self):
        candidates = [self.candidate("A", (100, 100, 100)), self.candidate("B", (150, 150, 150))]
        self.assertEqual("A", class_selection([90.0, 90.0, 90.0], 10, candidates)["selected"])

    def test_tie_keeps_the_earlier_candidate(self):
        candidates = [self.candidate("A", (100, 100, 100)), self.candidate("B", (100, 100, 100))]
        selection = class_selection([110.0, 110.0, 110.0], 10, candidates)
        self.assertEqual("A", selection["selected"])
        self.assertEqual([selection["candidates"][0]["distance"], selection["candidates"][1]["distance"]],
                         [selection["candidates"][0]["distance"]] * 2)

    def test_pedestrian_candidates_include_cobblestone(self):
        self.assertEqual("CobblestoneType1", PEDESTRIAN_TEXTURES[0])
        self.assertEqual(list(PARKING_TEXTURES), list(PEDESTRIAN_TEXTURES[1:]))


class NamedKeepInputsTests(unittest.TestCase):
    def test_castle_through_street_is_the_only_named_keep(self):
        self.assertEqual({"TRONROUT0000002011702354": "through street, ortho shows road"}, NAMED_KEEP_ROADS)


class DeriveTests(unittest.TestCase):
    def manifest(self):
        return {
            "defaultMaterial": "grass",
            "sources": [{"id": "sedan-extent"}, {"id": "sedan-proof-buildings"},
                        {"id": "sedan-proof-roads", "kind": "kml", "path": "prepared/sedan-proof-roads.kml",
                         "role": "vector", "label": "Native roads", "attribution": "IGN"}],
            "featureMappings": [{"sourceId": "sedan-proof-buildings", "target": "passability"}],
            "materialRules": [{"material": "dirt", "attribute": "paletteEntry"}],
        }

    def test_both_variants_share_the_dormant_palette(self):
        expected = [{"material": "dirt", "attribute": "paletteEntry"},
                    {"material": "parking", "attribute": "paletteEntry"},
                    {"material": "pedestrian", "attribute": "paletteEntry"}]
        variants = derive(self.manifest())
        self.assertEqual(expected, variants["paved-off"]["materialRules"])
        self.assertEqual(expected, variants["paved-on"]["materialRules"])

    def test_both_variants_carry_the_two_sources(self):
        for name, variant in derive(self.manifest()).items():
            with self.subTest(name):
                sources = {source["id"]: source for source in variant["sources"][-2:]}
                self.assertEqual({"sedan-proof-parking", "sedan-proof-pedestrian"}, set(sources))
                self.assertEqual("prepared/sedan-proof-parking.kml", sources["sedan-proof-parking"]["path"])
                self.assertEqual("kml", sources["sedan-proof-parking"]["kind"])
                self.assertEqual("vector", sources["sedan-proof-parking"]["role"])
                self.assertEqual("IGN, Licence Ouverte 2.0; (c) OpenStreetMap contributors, ODbL 1.0",
                                 sources["sedan-proof-parking"]["attribution"])

    def test_on_points_roads_at_the_clipped_file_and_adds_no_material_mappings(self):
        variants = derive(self.manifest())
        roads = next(s for s in variants["paved-on"]["sources"] if s["id"] == "sedan-proof-roads")
        self.assertEqual("prepared/sedan-native-roads-clipped.kml", roads["path"])
        self.assertTrue(roads["label"].endswith(
            "; parking-lot derivative (WP1149): lot interiors clipped at kept parking polygon boundaries, "
            "every keep recorded in road-clipping.json"), roads["label"])
        mapped = {rule["sourceId"] for rule in variants["paved-on"]["featureMappings"]}
        self.assertEqual({"sedan-proof-buildings"}, mapped)
        self.assertEqual([{"sourceId": "sedan-proof-buildings", "target": "passability"}],
                         variants["paved-off"]["featureMappings"])

    def test_on_equals_off_except_the_roads_source(self):
        variants = derive(self.manifest())

        def without_roads(manifest):
            trimmed = dict(manifest)
            trimmed["sources"] = [s for s in manifest["sources"] if s["id"] != "sedan-proof-roads"]
            return trimmed

        self.assertEqual(without_roads(variants["paved-off"]), without_roads(variants["paved-on"]))
        off_roads = next(s for s in variants["paved-off"]["sources"] if s["id"] == "sedan-proof-roads")
        self.assertEqual("prepared/sedan-proof-roads.kml", off_roads["path"])
        self.assertEqual("Native roads", off_roads["label"])

    def test_rejects_a_base_without_the_roads_source(self):
        base = self.manifest()
        base["sources"] = [s for s in base["sources"] if s["id"] != "sedan-proof-roads"]
        with self.assertRaises(ValueError):
            derive(base)

    def test_rejects_a_base_that_already_carries_the_rule(self):
        base = self.manifest()
        base["sources"].append({"id": "sedan-proof-parking"})
        with self.assertRaises(ValueError):
            derive(base)
        base = self.manifest()
        base["materialRules"].append({"material": "pedestrian", "attribute": "paletteEntry"})
        with self.assertRaises(ValueError):
            derive(base)
        base = self.manifest()
        base["featureMappings"].append({"sourceId": "sedan-proof-parking"})
        with self.assertRaises(ValueError):
            derive(base)
        with self.assertRaises(ValueError):
            derive(derive(self.manifest())["paved-on"])

    def test_parse_expect_requires_exactly_the_three_names(self):
        names = ("bdtopo-equipement-de-transport", "bdtopo-zone-d-activite-ou-d-interet", "osm-overpass")
        expect = parse_expect([f"{name}=a{x}" for x, name in enumerate(names)])
        self.assertEqual(set(names), set(expect))
        with self.assertRaises(ValueError):
            parse_expect(["a=x"])
        with self.assertRaises(ValueError):
            parse_expect([f"{name}=x" for name in names[:2]])
        with self.assertRaises(ValueError):
            parse_expect([f"{name}=x" for name in names] + ["extra=x"])


class BindingsTests(unittest.TestCase):
    INI = """
; comment
Terrain ConcreteType3
  Texture = TXConc03a.tga
End

terrain cobblestonetype1
  texture = TXCobb01a.tga
end
"""

    def test_bindings_are_case_insensitive(self):
        bindings = terrain_texture_bindings(self.INI)
        self.assertEqual("TXConc03a.tga", bindings["ConcreteType3"])
        self.assertEqual("TXCobb01a.tga", bindings["cobblestonetype1"])


def big_blob(named_payloads):
    count = len(named_payloads)
    table = b"".join(name.encode("latin1") + b"\0" for name, _ in named_payloads)
    header_size = 16 + 8 * count + len(table)
    rows = b""
    body = b""
    offset = header_size
    for name, payload in named_payloads:
        rows += struct.pack(">II", offset, len(payload)) + name.encode("latin1") + b"\0"
        body += payload
        offset += len(payload)
    return struct.pack(">4sIII", b"BIGF", 0, count, header_size) + rows + body


def sha256_hex(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def tga_bytes(rgb, size=8):
    blue, green, red = rgb
    header = struct.pack("<BBB5x4HBB", 0, 0, 2, 0, 0, size, size, 24, 0x00)
    return header + bytes((blue, green, red)) * (size * size)


class BigTests(unittest.TestCase):
    def test_entries_and_reads(self):
        payloads = [("Data\\INI\\Terrain.ini", b"Terrain X\nEnd"), ("Art\\Terrain\\A.tga", b"\x01\x02\x03")]
        path = Path(tempfile.mkdtemp(prefix="paved-big-")) / "test.big"
        path.write_bytes(big_blob(payloads))
        entries = big_entries(path)
        self.assertEqual(["Data\\INI\\Terrain.ini", "Art\\Terrain\\A.tga"], [name for name, _, _ in entries])
        self.assertEqual(b"\x01\x02\x03", read_big_entry(path, "art/terrain/a.tga"))
        self.assertEqual(b"Terrain X\nEnd", read_big_entry(path, "Data/INI/Terrain.ini"))
        with self.assertRaises(ValueError):
            read_big_entry(path, "missing.tga")


class KmlTests(unittest.TestCase):
    def test_document_folder_and_ring_orientation(self):
        inside = Candidate("p1", "parking", "osm", "Yard", {"surface": "asphalt"},
                           square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), [])
        dropped = Candidate("p2", "parking", "osm", None, {}, None, [], "not-an-area")
        text = polygons_kml("parking", [evaluate(item) for item in (dropped, inside)])
        root = ET.fromstring(text)
        self.assertEqual("sedan-proof-parking", root.find("k:Document", KML).get("id"))
        self.assertEqual("parking", root.findtext("k:Document/k:Folder/k:name", namespaces=KML))
        placemark = root.find("k:Document/k:Folder/k:Placemark", KML)
        self.assertEqual("p1", placemark.get("id"))
        data = {node.get("name"): node.findtext("k:value", namespaces=KML)
                for node in placemark.findall("k:ExtendedData/k:Data", KML)}
        self.assertEqual({"source": "osm", "sourceName": "Yard", "areaSquareMeters": "10000.000",
                          "terrainOverlay": "parking"}, data)
        self.assertEqual(["outerBoundaryIs"], [node.tag.rsplit('}', 1)[-1]
                                               for node in placemark.find("k:Polygon", KML)])
        coordinates = placemark.findtext("k:Polygon/k:outerBoundaryIs/k:LinearRing/k:coordinates", namespaces=KML)
        points = [tuple(map(float, pair.split(","))) for pair in coordinates.split(" ")]
        self.assertEqual(points[0], points[-1])
        utm_points = [to_utm(lon, lat) for lon, lat in points]
        xs = [p[0] for p in utm_points]
        ys = [p[1] for p in utm_points]
        area = sum(xs[i] * ys[(i + 1) % len(xs)] - xs[(i + 1) % len(xs)] * ys[i] for i in range(len(xs))) / 2
        self.assertGreater(area, 0)


class OverlayAttributeTests(unittest.TestCase):
    def test_every_placemark_carries_its_class_material_and_dropped_ones_are_absent(self):
        for cls in ("parking", "pedestrian"):
            with self.subTest(cls):
                kept = Candidate("k-" + cls, cls, "osm", None, {}, square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200), [])
                dropped = Candidate("d-" + cls, cls, "osm", None, {}, None, [], "not-an-area")
                root = ET.fromstring(polygons_kml(cls, [evaluate(item) for item in (dropped, kept)]))
                placemarks = root.findall("k:Document/k:Folder/k:Placemark", KML)
                self.assertEqual(["k-" + cls], [node.get("id") for node in placemarks])
                values = {node.get("name"): node.findtext("k:value", namespaces=KML)
                          for node in placemarks[0].findall("k:ExtendedData/k:Data", KML)}
                self.assertEqual(cls, values["terrainOverlay"])

    def test_rules_record_names_the_overlay_attribute(self):
        self.assertEqual("terrainOverlay", rules_record()["terrainOverlayAttribute"])


class FakeResponse:
    def __init__(self, payload):
        self.payload = payload

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False

    def read(self):
        return self.payload


class FetchTests(unittest.TestCase):
    def test_fetch_leaves_no_raw_directory_when_overpass_fails(self):
        module = __import__("scripts.geo.sedan_paved_areas_inputs", fromlist=["fetch"])
        out = Path(tempfile.mkdtemp(prefix="paved-fetch-")) / "out"

        def wfs_payload(url):
            features = [] if "equipement_de_transport" in url else []
            return json.dumps({"type": "FeatureCollection", "features": features,
                               "numberReturned": len(features), "numberMatched": len(features)}).encode()

        def fake_urlopen(request, timeout=0):
            url = request.get_full_url()
            if "overpass" in url:
                raise urllib.error.URLError("overpass down")
            return FakeResponse(wfs_payload(url))

        with mock.patch("scripts.geo.sedan_paved_areas_inputs.time.sleep"), \
                mock.patch("urllib.request.urlopen", side_effect=fake_urlopen):
            with self.assertRaises(ValueError):
                module.fetch(out)
        self.assertFalse(out.exists())


class UrlTests(unittest.TestCase):
    def test_wfs_url(self):
        params = dict(urllib.parse.parse_qsl(urllib.parse.urlsplit(wfs_url("BDTOPO_V3:equipement_de_transport")).query))
        self.assertEqual("https://data.geopf.fr/wfs/ows", wfs_url("x").split("?")[0])
        self.assertEqual({"service": "WFS", "version": "2.0.0", "request": "GetFeature",
                          "typeNames": "BDTOPO_V3:equipement_de_transport", "srsName": "EPSG:32631",
                          "bbox": f"{X0},{Y0},{X1},{Y1},EPSG:32631", "count": "5000",
                          "outputFormat": "application/json"}, params)

    def test_overpass_query(self):
        self.assertEqual("49.696684,4.938680,49.707316,4.955321", overpass_bbox())
        self.assertEqual(
            "[out:json][timeout:120];\n"
            "(\n"
            '  nwr["amenity"="parking"](49.696684,4.938680,49.707316,4.955321);\n'
            '  nwr["highway"="pedestrian"](49.696684,4.938680,49.707316,4.955321);\n'
            '  nwr["place"="square"](49.696684,4.938680,49.707316,4.955321);\n'
            ");\n"
            "out body geom;\n",
            overpass_query())


class BuildEndToEndTests(unittest.TestCase):
    TEXTURES = {
        "ConcreteType1": ("TXConcA.tga", (200, 10, 10)),
        "ConcreteType2": ("TXConcB.tga", (0, 200, 0)),
        "ConcreteType3": ("TXConcC.tga", (120, 120, 120)),
        "ConcreteType4": ("TXConcD.tga", (120, 120, 120)),
        "ConcreteType5": ("TXConcE.tga", (10, 10, 10)),
        "ConcreteType6": ("TXConcF.tga", (250, 250, 250)),
        "ConcreteMediumType1": ("TMConcA.tga", (80, 80, 80)),
        "CobblestoneType1": ("TXCobb.tga", (40, 40, 40)),
    }

    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="paved-e2e-"))
        showcase = self.root / "showcase"
        (showcase / "prepared").mkdir(parents=True)
        manifest = {"defaultMaterial": "grass",
                    "sources": [{"id": "sedan-extent", "kind": "kml", "path": "prepared/sedan-extent.kml",
                                 "role": "vector", "label": "extent", "attribution": "IGN"}],
                    "featureMappings": [{"sourceId": "sedan-extent", "target": "passability"}],
                    "materialRules": [{"material": "grass", "attribute": "paletteEntry"}]}
        manifest["sources"].append({"id": "sedan-proof-roads", "kind": "kml", "path": "prepared/sedan-proof-roads.kml",
                                    "role": "vector", "label": "Native roads", "attribution": "IGN"})
        (showcase / "manifest-showcase.json").write_text(json.dumps(manifest), encoding="utf-8")
        (showcase / "textures-roads.json").write_text(json.dumps({"grass": "GrassType1"}), encoding="utf-8")
        (showcase / "prepared" / "sedan-ortho-32631.tif").write_bytes(b"ortho")
        (showcase / "prepared" / "sedan-extent.kml").write_bytes(b"extent")
        roads_bytes = write_roads([Road(ROAD_ID, {"cleabs": ROAD_ID, "importance": "5", "nature": "Route à 1 chaussée"},
                                        [coordinate_token(X0 + 50, Y0 + 150), coordinate_token(X0 + 250, Y0 + 150)])
                                   ]).encode("utf-8")
        bridges_bytes = BRIDGES_KML.encode("utf-8")
        (showcase / "prepared" / "sedan-native-roads.kml").write_bytes(roads_bytes)
        (showcase / "prepared" / "sedan-proof-bridges.kml").write_bytes(bridges_bytes)
        self.showcase = showcase
        self.roads_sha = hashlib.sha256(roads_bytes).hexdigest()
        self.manifest_sha = hashlib.sha256((showcase / "manifest-showcase.json").read_bytes()).hexdigest()
        self.textures_sha = hashlib.sha256((showcase / "textures-roads.json").read_bytes()).hexdigest()
        self.prepared_pins = (
            ("prepared/sedan-ortho-32631.tif", hashlib.sha256(b"ortho").hexdigest()),
            ("prepared/sedan-extent.kml", hashlib.sha256(b"extent").hexdigest()),
            ("prepared/sedan-native-roads.kml", self.roads_sha),
            ("prepared/sedan-proof-bridges.kml", hashlib.sha256(bridges_bytes).hexdigest()),
        )
        self.game = self.build_game()
        self.inputs = self.build_raw_inputs()

    def build_game(self):
        game = self.root / "game"
        game.mkdir()
        ini_lines = []
        payloads = []
        for name, (file, rgb) in self.TEXTURES.items():
            ini_lines += [f"Terrain {name}", f"  Texture = {file}", "End"]
            payloads.append((f"Art\\Terrain\\{file}", tga_bytes(rgb)))
        (game / "INI.big").write_bytes(big_blob([("Data\\INI\\Terrain.ini", "\n".join(ini_lines).encode("latin1"))]))
        (game / "Terrain.big").write_bytes(big_blob(payloads))
        return game

    def build_raw_inputs(self):
        inputs = self.root / "inputs"
        raw = inputs / "raw"
        raw.mkdir(parents=True)
        equipement = {"type": "FeatureCollection", "features": [
            bdtopo_feature("EQ_1", bdtopo_rings(square(X0 + 100, Y0 + 100, X0 + 200, Y0 + 200)))]}
        zone = {"type": "FeatureCollection", "features": [
            bdtopo_feature("SURF_1", bdtopo_rings(square(X0 + 100, Y0 + 300, X0 + 200, Y0 + 400)),
                           nature="Espace public")]}
        overpass = {"elements": [osm_way(700, square(X0 + 300, Y0 + 100, X0 + 400, Y0 + 200),
                                         amenity="parking", parking="surface", surface="asphalt")]}
        files = {"bdtopo-equipement-de-transport": (raw / "bdtopo-equipement-de-transport.geojson",
                                                    json.dumps(equipement).encode()),
                 "bdtopo-zone-d-activite-ou-d-interet": (raw / "bdtopo-zone-d-activite-ou-d-interet.geojson",
                                                         json.dumps(zone).encode()),
                 "osm-overpass": (raw / "osm-overpass.json", json.dumps(overpass).encode())}
        sources = []
        expect = {}
        for name, (path, payload) in files.items():
            path.write_bytes(payload)
            digest = hashlib.sha256(payload).hexdigest()
            expect[name] = digest
            sources.append({"name": name, "file": f"raw/{path.name}", "sha256": digest})
        (raw / "fetch-receipt.json").write_text(json.dumps({"generated": "2026-12-10T00:00:00+01:00",
                                                            "sources": sources}), encoding="utf-8")
        self.expect = expect
        return inputs

    def fake_read_ortho(self, path):
        return grey_ortho()

    def test_build(self):
        module = __import__("scripts.geo.sedan_paved_areas_inputs", fromlist=["build"])
        with mock.patch.multiple(module, SHOWCASE=self.showcase, SHOWCASE_MANIFEST_SHA256=self.manifest_sha,
                                 SHOWCASE_TEXTURES_SHA256=self.textures_sha, PREPARED=self.prepared_pins,
                                 read_ortho=self.fake_read_ortho):
            summary = build(self.inputs, self.expect, game_path=self.game)
        self.assertEqual(1, len(summary.splitlines()))
        self.assertTrue(summary.startswith("parking: "), summary)
        self.assertTrue(summary.endswith("texture ConcreteType3; roads: kept-named 0, kept-bridge 0, "
                                         "kept-importance 0, kept-edge 0, clipped 1, removed 0"), summary)
        road_record = json.loads((self.inputs / "road-clipping.json").read_text())
        self.assertEqual(NAMED_KEEP_ROADS, road_record["rules"]["namedKeeps"])
        inventory = json.loads((self.inputs / "paved-inventory.json").read_text())
        classes = inventory["classes"]
        self.assertEqual({"candidates": 2, "kept": 2, "clipped": 0, "dropped": 0}, classes["parking"]["counts"])
        self.assertEqual({"candidates": 1, "kept": 1, "clipped": 0, "dropped": 0}, classes["pedestrian"]["counts"])
        self.assertEqual({"bdTopoCandidates": 1, "bdTopoFictive": 0, "bdTopoKept": 1, "osmKept": 1},
                         inventory["osmParkingJustification"])
        selection = json.loads((self.inputs / "texture-selection.json").read_text())
        self.assertEqual({"parking": "ConcreteType3", "pedestrian": "ConcreteType3"},
                         {key: value["selected"] for key, value in selection.items() if key != "method"})
        self.assertTrue(selection["method"].startswith("Euclidean RGB distance from the pooled in-polygon median"),
                        selection["method"])
        textures = json.loads((self.inputs / "textures-paved.json").read_text())
        self.assertEqual({"grass": "GrassType1", "parking": "ConcreteType3", "pedestrian": "ConcreteType3"}, textures)
        entries = selection["parking"]["candidates"]
        self.assertEqual(["ConcreteType3", "ConcreteType4", "ConcreteMediumType1"],
                         [entry["terrainName"] for entry in sorted(entries, key=lambda e: e["distance"])[:3]])
        on = json.loads((self.inputs / "manifest-paved-on.json").read_text())
        roads_source = next(s for s in on["sources"] if s["id"] == "sedan-proof-roads")
        self.assertEqual("prepared/sedan-native-roads-clipped.kml", roads_source["path"])
        mapped = [rule.get("sourceId") for rule in on["featureMappings"]]
        self.assertNotIn("sedan-proof-parking", mapped)
        self.assertNotIn("sedan-proof-pedestrian", mapped)
        off = json.loads((self.inputs / "manifest-paved-off.json").read_text())
        self.assertNotIn("sedan-proof-parking", [rule.get("sourceId") for rule in off["featureMappings"]])
        for name in ("prepared/sedan-proof-parking.kml", "prepared/sedan-proof-pedestrian.kml",
                     "prepared/sedan-ortho-32631.tif", "prepared/sedan-extent.kml"):
            self.assertTrue((self.inputs / name).exists(), name)
        parking_kml = ET.parse(self.inputs / "prepared/sedan-proof-parking.kml").getroot()
        self.assertEqual({"bdtopo-EQ_1", "osm-way-700"},
                         {node.get("id") for node in parking_kml.iter(f"{{{KML_NS}}}Placemark")})
        self.assertEqual(self.roads_sha,
                         hashlib.sha256((self.inputs / "prepared/sedan-native-roads.kml").read_bytes()).hexdigest())
        clipped_path = self.inputs / "prepared/sedan-native-roads-clipped.kml"
        clipped = ET.parse(clipped_path).getroot()
        self.assertEqual({f"{ROAD_ID}_a", f"{ROAD_ID}_b"},
                         {node.get("id") for node in clipped.iter(f"{{{KML_NS}}}Placemark")})
        receipt = json.loads((self.inputs / "road-clipping.json").read_text())
        self.assertEqual(self.roads_sha, receipt["inputs"]["roads"]["sha256"])
        self.assertEqual("prepared/sedan-native-roads-clipped.kml", receipt["output"]["file"])
        self.assertEqual(sha256_hex(clipped_path), receipt["output"]["sha256"])
        self.assertEqual(1, len(receipt["decisions"]))
        self.assertEqual("clipped", receipt["decisions"][0]["decision"])
        self.assertEqual([f"{ROAD_ID}_a", f"{ROAD_ID}_b"], receipt["decisions"][0]["outputIds"])
        self.assertEqual(100.0, receipt["totals"]["insideLengthBeforeMeters"])
        self.assertEqual(0.0, receipt["totals"]["insideLengthAfterMeters"])
        self.assertEqual(100.0, receipt["totals"]["removedLengthMeters"])
        output = json.loads((self.inputs / "output-manifest.json").read_text())
        self.assertEqual(sha256_hex(clipped_path), output["files"]["prepared/sedan-native-roads-clipped.kml"])
        self.assertEqual(sha256_hex(self.inputs / "road-clipping.json"), output["files"]["road-clipping.json"])
        self.assertTrue(output["manifestExcludesItself"])
        self.assertEqual(self.expect, output["derivedFrom"]["raw"])
        for name, digest in output["files"].items():
            self.assertEqual(digest, hashlib.sha256((self.inputs / name).read_bytes()).hexdigest(), name)
        self.assertNotIn("output-manifest.json", output["files"])

    def test_texture_candidates_read_the_install(self):
        candidates = texture_candidates(self.game, PARKING_TEXTURES)
        by_name = {entry["terrainName"]: entry for entry in candidates}
        self.assertEqual([120.0, 120.0, 120.0], by_name["ConcreteType3"]["meanRGB"])
        self.assertEqual(8, by_name["ConcreteType3"]["sizePx"])
        self.assertEqual("TMConcA.tga", by_name["ConcreteMediumType1"]["textureFile"])
        self.assertEqual(8, by_name["ConcreteMediumType1"]["sizePx"])


if __name__ == "__main__":
    unittest.main()
