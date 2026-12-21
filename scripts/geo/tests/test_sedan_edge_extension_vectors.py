"""Offline tests for the Sedan edge-extension vector derivation (WP1231).

No network, no GDAL, no DeepForest. The OGR clip and connectivity scripts run only through the
injected run seam, which these tests replace with a pure-Python stand-in for the same JSON contract.
"""

import copy
import hashlib
import json
import os
import shutil
import tempfile
import unittest
import warnings
import xml.etree.ElementTree as ET
from collections import namedtuple
from unittest import mock

import numpy as np
from PIL import Image

from scripts.geo import sedan_edge_extension_vectors as vec
from scripts.geo import sedan_edge_extension_inputs as main
from scripts.geo.sedan_trees_inputs import to_wgs84

# The module imports its helpers by bare name, so the aliases below are the objects it uses.
paved = vec.paved
prep = vec.prep
sidewalks = vec.sidewalks
lots = vec.lots
widths = vec.widths
native = vec.native
water = vec.water

Superset = namedtuple("Superset", "west south east north")
SUP = Superset(639441.9969767919, 5506368.178955606, 641341.9969767919, 5508268.178955606)
AOI = (639841.9969767919, 5506768.178955606, 640941.9969767919, 5507868.178955606)
ToolRun = namedtuple("ToolRun", "returncode stdout stderr timed_out")
KML_NS = "{http://www.opengis.net/kml/2.2}"

NATURAL = water.NATURAL
EXCLUDED = water.EXCLUDED
MAIN = "SURF_EAU0000000026821990"
WEIR = "CONSLINE0000000026835668"
EXTRA_SOUTH = "SURF_EAU_EXTRA_SOUTH"
FICTIVE = "SURF_EAU_FICTIVE"
BRIDGE = "TRONROUT_BRIDGE"
GROUND = "TRONROUT_GROUND"
SURFACE = "BDTOPO_V3:surface_hydrographique"
TRON_HYDRO = "BDTOPO_V3:troncon_hydrographique"
CONSTR = "BDTOPO_V3:construction_lineaire"
ROADS = "BDTOPO_V3:troncon_de_route"
EQUIP = "BDTOPO_V3:equipement_de_transport"
ZONE = "BDTOPO_V3:zone_d_activite_ou_d_interet"
VEG = "BDTOPO_V3:zone_de_vegetation"
WFS_TYPES = ("BDTOPO_V3:batiment", ROADS, SURFACE, CONSTR, TRON_HYDRO, EQUIP, ZONE, VEG)


def sq(x0, y0, x1, y1):
    return [(x0, y0), (x1, y0), (x1, y1), (x0, y1), (x0, y0)]


def _text(path):
    with open(path, encoding="utf-8") as handle:
        return handle.read()


def sha(path):
    with open(path, "rb") as handle:
        return hashlib.sha256(handle.read()).hexdigest()


LONLAT = "EPSG:4326"
UTM = "EPSG:32631"


def ll_ring(ring):
    return [list(to_wgs84(x, y)) for x, y in ring]


def wfs_polygon(props, *rings):
    """UTM 32N polygon feature, as the six EPSG:32631 layers deliver it (coordinates unchanged)."""
    return {"type": "Feature", "properties": props,
            "geometry": {"type": "MultiPolygon", "coordinates": [[[list(p) for p in r] for r in rings]]}}


def wfs_line(props, points):
    """UTM 32N line feature (coordinates unchanged)."""
    return {"type": "Feature", "properties": props,
            "geometry": {"type": "LineString", "coordinates": [list(p) for p in points]}}


def lonlat_line(props, points):
    """EPSG:4326 line feature, as troncon_de_route is delivered."""
    return {"type": "Feature", "properties": props,
            "geometry": {"type": "LineString", "coordinates": [list(to_wgs84(x, y)) for x, y in points]}}


def block(features, crs=UTM):
    return {"features": features, "crs": crs,
            "pages": [{"pageIndex": 0, "url": "fixture", "sha256": "0" * 64}]}


def roads_block(features):
    return block(features, crs=LONLAT)


def water_features():
    return [
        wfs_polygon({"cleabs": NATURAL[0], "nature": "Ecoulement naturel", "fictif": False},
                    sq(640000, 5506800, 640100, 5506900)),
        wfs_polygon({"cleabs": NATURAL[1], "nature": "Ecoulement naturel", "fictif": False},
                    sq(640200, 5507100, 640300, 5507200)),
        wfs_polygon({"cleabs": NATURAL[2], "nature": "Ecoulement naturel", "fictif": False},
                    sq(640400, 5507100, 640700, 5507200), sq(640450, 5507120, 640500, 5507140)),
        wfs_polygon({"cleabs": NATURAL[3], "nature": "Ecoulement naturel", "fictif": False},
                    sq(640800, 5507600, 640850, 5507650)),
        wfs_polygon({"cleabs": EXTRA_SOUTH, "nature": "Ecoulement naturel", "fictif": False},
                    sq(639500, 5506400, 639600, 5506450)),
        wfs_polygon({"cleabs": EXCLUDED, "nature": "Retenue", "fictif": False},
                    sq(640900, 5507600, 640950, 5507650)),
        wfs_polygon({"cleabs": FICTIVE, "nature": "Ecoulement naturel", "fictif": True},
                    sq(640000, 5507600, 640050, 5507650)),
    ]


def water_lines():
    centres = [wfs_line({"cleabs": f"TRON_M{i}", "cpx_toponyme_de_cours_d_eau": "la Meuse"},
                        [(640000 + i, 5506400), (640000 + i, 5508000)]) for i in range(4)]
    other = wfs_line({"cleabs": "TRON_R", "cpx_toponyme_de_cours_d_eau": "le Ruisseau"},
                     [(639900, 5506500), (639900, 5506600)])
    return centres + [other]


def weir_line():
    return wfs_line({"cleabs": WEIR, "nature": "Barrage"}, [(640250, 5507000), (640250, 5507300)])


def calibration_fixture():
    reaches = {"south": 150.99, "weir": 150.4, "central": 150.27, "lower": 149.7, "north": 149.63}
    clipped = {NATURAL[0]: 10000.0, NATURAL[1]: 10000.0, NATURAL[2]: 29000.0, NATURAL[3]: 2500.0}
    return {
        "reaches": {name: {"median": value, "residual": {"p05": -0.1, "p95": 0.1}}
                    for name, value in reaches.items()},
        "hydroConnectivity": {"aoiClippedAreasAndHoles": [
            {"cleabs": cleab, "sourceAreaM2": area, "clippedAreaM2": area, "parts": 1,
             "holes": 1 if cleab == NATURAL[2] else 0} for cleab, area in clipped.items()]},
    }


EXTRA_LINKED = "SURF_EAU_EXTRA_LINKED"


def make_fake_run(distances=None, weir_distance=3.0, calls=None, shared=None, pinned_links=None):
    distances = dict(distances or {NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0,
                                   NATURAL[3]: 4.0, EXTRA_SOUTH: 2.0})

    def fake(argv, input_bytes=None, cwd=None, timeout_seconds=None, cap_bytes=None):
        assert argv[:2] == ["/usr/bin/python3", "-c"] and "osgeo" in argv[2], argv
        payload = json.loads(input_bytes.decode("utf-8"))
        if calls is not None:
            calls.append(payload["op"])
        if payload["op"] == "clip":
            body = fake_clip(payload)
        elif payload["op"] == "connectivity":
            ids = {f["cleab"] for f in payload["surfaces"]}
            pinned = [c for c in payload.get("pinned", []) if c in ids]
            body = {"candidates": [{"cleab": f["cleab"], "minDistanceMeters": distances[f["cleab"]],
                                    "sharedAreaM2": (shared or {}).get(f["cleab"], 1.0 if f["cleab"] == MAIN else 0.0),
                                    "sharedBoundaryMeters": 0.0,
                                    "pinnedLinks": [
                                        {"pinnedCleab": p,
                                         "distanceMeters": (pinned_links or {}).get(f["cleab"], {}).get(p, (1000.0, 0.0, 0.0))[0],
                                         "sharedAreaM2": (pinned_links or {}).get(f["cleab"], {}).get(p, (1000.0, 0.0, 0.0))[1],
                                         "sharedBoundaryMeters": (pinned_links or {}).get(f["cleab"], {}).get(p, (1000.0, 0.0, 0.0))[2]}
                                        for p in pinned if p != f["cleab"]]}
                                   for f in payload["surfaces"]],
                    "weirDistanceMeters": weir_distance}
        else:
            raise AssertionError(payload["op"])
        return ToolRun(0, json.dumps(body).encode("utf-8"), b"", False)

    return fake


def ring_area(ring):
    total = 0.0
    for (x0, y0), (x1, y1) in zip(ring, ring[1:] + ring[:1]):
        total += x0 * y1 - x1 * y0
    return abs(total) / 2


def fake_clip(payload):
    """Stand-in for the OGR clip: each fixture polygon lies inside one band and the superset."""
    sup = payload["superset"]
    aoi = payload["aoi"]
    parts = []
    areas = {}
    for feature in payload["features"]:
        geometry = feature["geometry"]
        polygons = [geometry["coordinates"]] if geometry["type"] == "Polygon" else geometry["coordinates"]
        areas[feature["cleab"]] = sum(ring_area(r[0]) - sum(ring_area(h) for h in r[1:]) for r in polygons)
        for index, rings in enumerate(polygons, 1):
            xs = [p[0] for p in rings[0]]
            ys = [p[1] for p in rings[0]]
            assert sup[0] <= min(xs) and max(xs) <= sup[2] and sup[1] <= min(ys) and max(ys) <= sup[3]
            inside_aoi = aoi[0] <= min(xs) and max(xs) <= aoi[2] and aoi[1] <= min(ys) and max(ys) <= aoi[3]
            net = ring_area(rings[0]) - sum(ring_area(h) for h in rings[1:])
            band = next(b for b in payload["bands"]
                        if b["rect"][1] <= min(ys) and max(ys) <= b["rect"][3])
            parts.append({"cleab": feature["cleab"], "reach": band["reach"], "part": index,
                          "areaM2": net, "aoiAreaM2": net if inside_aoi else 0.0,
                          "minNorthingM": min(ys), "maxNorthingM": max(ys),
                          "utmGeometry": {"type": "Polygon", "coordinates": rings}})
    return {"parts": parts, "sourceAreas": areas}


def ortho_stub(path, max_pixels=None):
    """Uniform grey 2 m raster covering the superset (950 x 2 m = 1900 m). The cap is ignored here."""
    return paved.Ortho(np.full((950, 950, 3), 128, dtype=np.uint8), SUP.west, SUP.north, 2.0, 2.0)


def write_text(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        handle.write(text)


def roads_kml(*rows):
    placemarks = []
    for cleabs, nature, width, points in rows:
        coords = " ".join(f"{lon:.9f},{lat:.9f},0" for lon, lat in (to_wgs84(x, y) for x, y in points))
        placemarks.append(
            f'      <Placemark id="{cleabs}">\n        <name>{cleabs}</name>\n        <ExtendedData>\n'
            f'          <Data name="nature"><value>{nature}</value></Data>\n'
            f'          <Data name="largeur_de_chaussee"><value>{width}</value></Data>\n'
            f'          <Data name="nombre_de_voies"><value>2</value></Data>\n'
            f'        </ExtendedData>\n        <LineString><coordinates>{coords}</coordinates></LineString>\n'
            "      </Placemark>\n")
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">\n'
            '  <Document id="sedan-proof-roads">\n    <Folder>\n      <name>roads</name>\n'
            + "".join(placemarks) + "    </Folder>\n  </Document>\n</kml>\n")


def lot_kml(*rows):
    placemarks = []
    for lot_id, ring in rows:
        coords = " ".join(f"{lon:.9f},{lat:.9f},0" for lon, lat in (to_wgs84(x, y) for x, y in ring))
        placemarks.append(f'<Placemark id="{lot_id}"><Polygon><outerBoundaryIs><LinearRing><coordinates>'
                          f"{coords}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>")
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">'
            "<Document>" + "".join(placemarks) + "</Document></kml>\n")


def buildings_kml(ring):
    coords = " ".join(f"{lon:.9f},{lat:.9f},0" for lon, lat in (to_wgs84(x, y) for x, y in ring))
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">'
            f'<Document><Folder><Placemark id="B1"><Polygon><outerBoundaryIs><LinearRing><coordinates>'
            f"{coords}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark></Folder></Document></kml>\n")


def wfs_fixture():
    wfs = {name: block([]) for name in WFS_TYPES}
    wfs[SURFACE] = block(water_features())
    wfs[TRON_HYDRO] = block(water_lines())
    wfs[CONSTR] = block([weir_line()])
    wfs[ROADS] = roads_block([
        lonlat_line({"cleabs": BRIDGE, "position_par_rapport_au_sol": "1", "nature": "Route à 1 chaussée",
                  "largeur_de_chaussee": "7", "nombre_de_voies": "2"}, [(640300, 5507150), (640500, 5507150)]),
        lonlat_line({"cleabs": GROUND, "position_par_rapport_au_sol": "2", "nature": "Route à 1 chaussée",
                  "largeur_de_chaussee": "6", "nombre_de_voies": "2"}, [(640000, 5507400), (640100, 5507400)]),
    ])
    wfs[EQUIP] = block([wfs_polygon({"cleabs": "PARK1", "nature": "Parking", "fictif": False},
                                    sq(640200, 5507000, 640260, 5507060))])
    wfs[ZONE] = block([wfs_polygon({"cleabs": "PED1", "nature": "Espace public", "fictif": False},
                                   sq(640600, 5507300, 640650, 5507350))])
    wfs[VEG] = block([])
    return wfs


def lonlat3_line(props, points):
    """EPSG:4326 line with a third ordinate, as the pinned original carries (points are (x, y, z))."""
    return {"type": "Feature", "properties": props,
            "geometry": {"type": "LineString",
                         "coordinates": [[*to_wgs84(x, y), z] for x, y, z in points]}}


def original_bridges_kml(placemarks):
    """Synthetic stand-in for the pinned r5-g9 bridges KML: (id, span) pairs.

    A span point is (x, y) UTM, or (x, y, z) with z written as the third ordinate (lon, lat, z).
    """
    def token(point):
        lon, lat = to_wgs84(point[0], point[1])
        return ",".join(repr(v) for v in (lon, lat, *point[2:]))

    body = "".join(
        f'<Placemark id="{cleab}"><name>{cleab}</name><LineString><coordinates>'
        + " ".join(token(point) for point in points)
        + "</coordinates></LineString></Placemark>"
        for cleab, points in placemarks)
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<kml xmlns="http://www.opengis.net/kml/2.2">'
            '<Document id="sedan-proof-bridges"><Folder><name>bridges</name>' + body
            + "</Folder></Document></kml>\n")


def pins_fixture(root):
    """Pinned inputs redirected to temp fixtures with matching receipts."""
    original = os.path.join(root, "original-bridges.kml")
    write_text(original, original_bridges_kml([(BRIDGE, [(640300, 5507150), (640500, 5507150)])]))
    cal = os.path.join(root, "calibration.json")
    with open(cal, "w", encoding="utf-8") as handle:
        json.dump(calibration_fixture(), handle)
    paved_root = os.path.join(root, "paved-inputs")
    os.makedirs(os.path.join(paved_root, "raw"))
    files = {
        "bdtopo-equipement-de-transport": ("bdtopo-equipement-de-transport.geojson",
                                           {"type": "FeatureCollection", "features": []}),
        "bdtopo-zone-d-activite-ou-d-interet": ("bdtopo-zone-d-activite-ou-d-interet.geojson",
                                                {"type": "FeatureCollection", "features": []}),
        "osm-overpass": ("osm-overpass.json", {"elements": []}),
    }
    sources = []
    for name, (filename, body) in files.items():
        path = os.path.join(paved_root, "raw", filename)
        with open(path, "w", encoding="utf-8") as handle:
            json.dump(body, handle)
        sources.append({"name": name, "file": f"raw/{filename}", "sha256": sha(path)})
    with open(os.path.join(paved_root, "raw", "fetch-receipt.json"), "w", encoding="utf-8") as handle:
        json.dump({"sources": sources}, handle)
    textures = os.path.join(root, "textures-paved.json")
    selection = os.path.join(root, "texture-selection.json")
    with open(textures, "w", encoding="utf-8") as handle:
        json.dump({"parking": "ConcreteType1"}, handle)
    with open(selection, "w", encoding="utf-8") as handle:
        json.dump({"method": "fixture"}, handle)
    return {"water_calibration": cal, "paved_inputs": paved_root,
            "textures_paved": textures, "texture_selection": selection,
            "original_bridges": original, "original_bridges_sha256": sha(original)}


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.pins = pins_fixture(self.tmp)
        self.out = os.path.join(self.tmp, "derivation-root")
        self.wfs = wfs_fixture()
        self.run = make_fake_run()

    def water_out(self):
        vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)
        return self.out


class WaterStageTests(Base):
    def test_selection_excludes_retenue_and_fictive(self):
        selected, counts = vec.select_water_features(self.wfs[SURFACE]["features"])
        ids = [f["properties"]["cleabs"] for f in selected]
        self.assertEqual(ids, list(NATURAL) + [EXTRA_SOUTH])
        self.assertEqual(counts["excludedRetenue"], 1)
        self.assertEqual(counts["fictive"], 1)
        self.assertEqual(counts["selected"], 5)

    def test_holes_preserved_and_levels_from_calibration(self):
        record = vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)
        root = ET.parse(os.path.join(self.out, "prepared", "sedan-proof-water.kml")).getroot()
        placemarks = {p.get("id"): p for p in root.iter(f"{KML_NS}Placemark")}
        holed = [k for k in placemarks if k.startswith(NATURAL[2] + "/")]
        self.assertEqual(len(holed), 1)
        self.assertEqual(len(placemarks[holed[0]].findall(f".//{KML_NS}innerBoundaryIs")), 1)
        self.assertTrue(all(not k.startswith(EXCLUDED) and not k.startswith(FICTIVE) for k in placemarks))

        def level(prefix):
            key = next(k for k in placemarks if k.startswith(prefix))
            values = {d.get("name"): d.findtext(f"{KML_NS}value") for d in placemarks[key].iter(f"{KML_NS}Data")}
            return values["waterLevelMeters"]

        self.assertEqual(level(EXTRA_SOUTH), "150.99")
        self.assertEqual(level(NATURAL[3]), "149.63")
        self.assertEqual(record["endpointExtrapolation"]["south"]["partsBeyondLimit"], 1)
        self.assertEqual(record["endpointExtrapolation"]["north"]["partsBeyondLimit"], 0)

    def test_missing_named_meuse_centreline_fails(self):
        self.wfs[TRON_HYDRO] = block([f for f in water_lines()
                                      if f["properties"].get("cpx_toponyme_de_cours_d_eau") != "la Meuse"])
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)

    def test_missing_pinned_natural_surface_fails(self):
        self.wfs[SURFACE] = block([f for f in water_features() if f["properties"]["cleabs"] != NATURAL[3]])
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)

    def test_missing_weir_line_fails(self):
        self.wfs[CONSTR] = block([])
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)

    def test_connectivity_gate_failure_surfaces(self):
        self.run = make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0,
                                            NATURAL[3]: 40.0, EXTRA_SOUTH: 2.0})
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)

    def test_aoi_area_mismatch_against_pinned_calibration_fails(self):
        cal = calibration_fixture()
        cal["hydroConnectivity"]["aoiClippedAreasAndHoles"][0]["clippedAreaM2"] = 9000.0
        with open(self.pins["water_calibration"], "w", encoding="utf-8") as handle:
            json.dump(cal, handle)
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)


class OgrContractTests(unittest.TestCase):
    def test_ogr_scripts_are_valid_python(self):
        compile(vec.OGR_CODE, "sedan_edge_extension_vectors.OGR_CODE", "exec")


class PinnedLinkedExtraTests(Base):
    """An extra natural surface within the gate of a pinned surface is connected through that surface."""

    def setUp(self):
        super().setUp()
        self.wfs[SURFACE] = block(water_features() + [
            wfs_polygon({"cleabs": EXTRA_LINKED, "nature": "Ecoulement naturel", "fictif": False},
                        sq(640110, 5506800, 640150, 5506850))])

    def linked_run(self, link_distance=6.430729905433917, pinned_links=None):
        links = {EXTRA_LINKED: {NATURAL[0]: (link_distance, 0.0, 0.0)}} if pinned_links is None else pinned_links
        return make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0, NATURAL[3]: 4.0,
                                        EXTRA_SOUTH: 2.0, EXTRA_LINKED: 55.941648},
                             pinned_links=links)

    def kml_ids(self):
        root = ET.parse(os.path.join(self.out, "prepared", "sedan-proof-water.kml")).getroot()
        return {p.get("id").split("/")[0] for p in root.iter(f"{KML_NS}Placemark")}

    def test_pinned_linked_extra_is_included_and_receipted_with_its_pinned_id(self):
        record = vec.stage_water(self.out, SUP, self.wfs, self.linked_run(), self.pins)
        self.assertIn(EXTRA_LINKED, self.kml_ids())
        self.assertEqual(record["excludedDisconnected"], [])
        receipt = json.loads(_text(os.path.join(self.out, "derivation", "water-receipt.json")))
        row = next(r for r in receipt["connectivity"]["candidates"] if r["cleab"] == EXTRA_LINKED)
        self.assertTrue(row["accepted"])
        self.assertEqual(row["acceptedVia"], "pinned-link")
        self.assertTrue(row["linkedToPinned"])
        self.assertEqual(row["nearestPinned"]["pinnedCleab"], NATURAL[0])
        self.assertAlmostEqual(row["nearestPinned"]["distanceMeters"], 6.430729905433917)
        self.assertEqual(row["minDistanceMeters"], 55.941648)
        self.assertEqual(receipt["connectivity"]["counts"]["viaPinnedLink"], 1)

    def test_truly_disconnected_extra_stays_excluded_with_nearest_pinned_evidence(self):
        far = {EXTRA_LINKED: {NATURAL[0]: (60.0, 0.0, 0.0), NATURAL[1]: (70.0, 0.0, 0.0)}}
        record = vec.stage_water(self.out, SUP, self.wfs, self.linked_run(pinned_links=far), self.pins)
        self.assertNotIn(EXTRA_LINKED, self.kml_ids())
        self.assertEqual([e["cleabs"] for e in record["excludedDisconnected"]], [EXTRA_LINKED])
        row = record["excludedDisconnected"][0]
        self.assertEqual(row["reason"], "disconnected-from-meuse")
        self.assertEqual(row["nearestPinned"]["pinnedCleab"], NATURAL[0])
        self.assertEqual(row["nearestPinned"]["distanceMeters"], 60.0)

    def test_pinned_surface_disconnected_is_still_fatal_even_with_linked_extra(self):
        links = {EXTRA_LINKED: {NATURAL[3]: (3.0, 0.0, 0.0)}}
        run = make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0, NATURAL[3]: 55.9,
                                       EXTRA_SOUTH: 2.0, EXTRA_LINKED: 55.9}, pinned_links=links)
        with self.assertRaises(prep.Failure) as caught:
            vec.stage_water(self.out, SUP, self.wfs, run, self.pins)
        self.assertIn(NATURAL[3], str(caught.exception))

    def test_bridge_over_pinned_linked_extra_is_selected_by_the_generic_rule(self):
        vec.stage_water(self.out, SUP, self.wfs, self.linked_run(), self.pins)
        self.wfs[ROADS] = roads_block([lonlat_line({"cleabs": "SPANS_LINKED", "position_par_rapport_au_sol": "1"},
                                                   [(640105, 5506825), (640145, 5506825)])])
        result = vec.stage_bridges(self.out, self.wfs)
        self.assertEqual(result["selectedIds"], ["SPANS_LINKED"])


class WaterConnectivityExclusionTests(Base):
    """Disconnected extra surfaces are excluded with evidence; pinned surfaces stay mandatory."""

    def disconnected_run(self, sent=None):
        run = make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0,
                                       NATURAL[3]: 4.0, EXTRA_SOUTH: 55.941648})
        return capturing(run, sent) if sent is not None else run

    def kml_ids(self):
        root = ET.parse(os.path.join(self.out, "prepared", "sedan-proof-water.kml")).getroot()
        return {p.get("id").split("/")[0] for p in root.iter(f"{KML_NS}Placemark")}

    def test_disconnected_extra_is_excluded_not_fatal(self):
        sent = []
        record = vec.stage_water(self.out, SUP, self.wfs, self.disconnected_run(sent), self.pins)
        self.assertNotIn(EXTRA_SOUTH, self.kml_ids())
        self.assertEqual(self.kml_ids(), set(NATURAL))
        clip = next(p for p in sent if p["op"] == "clip")
        self.assertEqual(sorted(f["cleab"] for f in clip["features"]), sorted(NATURAL))
        self.assertEqual(record["counts"]["selected"], 5)
        self.assertEqual(record["counts"]["connected"], 4)
        self.assertEqual(record["counts"]["excludedDisconnected"], 1)

    def test_excluded_extra_evidence_is_receipted(self):
        vec.stage_water(self.out, SUP, self.wfs, self.disconnected_run(), self.pins)
        receipt = json.loads(_text(os.path.join(self.out, "derivation", "water-receipt.json")))
        self.assertEqual(len(receipt["connectivity"]["excluded"]), 1)
        row = receipt["connectivity"]["excluded"][0]
        self.assertEqual(row["cleabs"], EXTRA_SOUTH)
        self.assertEqual(row["reason"], "disconnected-from-meuse")
        self.assertAlmostEqual(row["minDistanceMeters"], 55.941648)
        self.assertEqual(row["sharedAreaM2"], 0.0)
        self.assertEqual(row["sharedBoundaryMeters"], 0.0)
        self.assertEqual(receipt["connectivity"]["counts"],
                         {"measured": 5, "connected": 4, "excludedDisconnected": 1, "pinnedConnected": 4,
                          "viaPinnedLink": 0})

    def test_connected_extra_remains_in_kml(self):
        record = vec.stage_water(self.out, SUP, self.wfs, make_fake_run(), self.pins)
        self.assertIn(EXTRA_SOUTH, self.kml_ids())
        self.assertEqual(record["counts"]["connected"], 5)
        self.assertEqual(record["excludedDisconnected"], [])

    def test_positive_boundary_contact_with_main_keeps_distant_extra(self):
        run = make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0,
                                       NATURAL[3]: 4.0, EXTRA_SOUTH: 55.9},
                            shared={EXTRA_SOUTH: 0.5})
        record = vec.stage_water(self.out, SUP, self.wfs, run, self.pins)
        self.assertIn(EXTRA_SOUTH, self.kml_ids())
        self.assertEqual(record["excludedDisconnected"], [])

    def test_disconnected_pinned_surface_still_fails_with_evidence(self):
        run = make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 0.0,
                                       NATURAL[3]: 55.9, EXTRA_SOUTH: 2.0})
        with self.assertRaises(prep.Failure) as caught:
            vec.stage_water(self.out, SUP, self.wfs, run, self.pins)
        self.assertIn(NATURAL[3], str(caught.exception))
        self.assertFalse(os.path.exists(os.path.join(self.out, "prepared", "sedan-proof-water.kml")))

    def test_disconnected_main_surface_still_fails(self):
        run = make_fake_run(distances={NATURAL[0]: 0.0, NATURAL[1]: 0.0, MAIN: 60.0,
                                       NATURAL[3]: 4.0, EXTRA_SOUTH: 2.0})
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, run, self.pins)


def with_clip_z(run, z, seen_3d):
    """Wraps the seam so each clipped OGR position carries a third value, as OGR emits it.

    z is deliberately not a calibrated level, so any use of it as a level would show in the KML.
    seen_3d records the number of 3D positions handed back to the stage.
    """
    def fake(argv, input_bytes=None, **kwargs):
        result = run(argv, input_bytes=input_bytes, **kwargs)
        if json.loads(input_bytes.decode("utf-8"))["op"] != "clip":
            return result
        body = json.loads(result.stdout.decode("utf-8"))
        for part in body["parts"]:
            part["utmGeometry"]["coordinates"] = [[[x, y, z] for x, y in ring]
                                                  for ring in part["utmGeometry"]["coordinates"]]
            seen_3d.append(len(part["utmGeometry"]["coordinates"][0][0]))
        return ToolRun(result.returncode, json.dumps(body).encode("utf-8"), result.stderr, result.timed_out)
    return fake


class Water3DPositionTests(Base):
    """OGR 3D polygon positions convert to WGS84 exactly as 2D ones and keep calibrated levels."""

    def test_3d_clip_output_converts_identically_and_levels_stay_calibrated(self):
        out2d = os.path.join(self.tmp, "out2d")
        out3d = os.path.join(self.tmp, "out3d")
        seen = []
        record2d = vec.stage_water(out2d, SUP, self.wfs, make_fake_run(), self.pins)
        record3d = vec.stage_water(out3d, SUP, self.wfs, with_clip_z(make_fake_run(), 999.0, seen),
                                  self.pins)
        self.assertTrue(seen and all(n == 3 for n in seen), "clip output was not 3D")
        kml2d = _text(os.path.join(out2d, "prepared", "sedan-proof-water.kml"))
        kml3d = _text(os.path.join(out3d, "prepared", "sedan-proof-water.kml"))
        self.assertEqual(kml3d, kml2d)
        self.assertNotIn(",999.000", kml3d)  # the source Z never becomes a level
        root = ET.fromstring(kml3d)
        levels = {d.findtext(f"{KML_NS}value") for d in root.iter(f"{KML_NS}Data")
                  if d.get("name") == "waterLevelMeters"}
        calibrated = {"150.99", "150.4", "150.27", "149.7", "149.63"}
        self.assertTrue(levels and levels <= calibrated, levels)
        placemark = next(p for p in root.iter(f"{KML_NS}Placemark") if p.get("id").startswith(EXTRA_SOUTH))
        first = placemark.find(f".//{KML_NS}outerBoundaryIs//{KML_NS}coordinates").text.split()[0]
        lon, lat, level = (float(v) for v in first.split(","))
        expected_lon, expected_lat = to_wgs84(639500, 5506400)
        self.assertAlmostEqual(lon, expected_lon, places=8)
        self.assertAlmostEqual(lat, expected_lat, places=8)
        self.assertEqual(level, 150.99)
        self.assertEqual(record3d["counts"], record2d["counts"])
        self.assertEqual(record3d["aoiChecks"], record2d["aoiChecks"])

    def test_converter_accepts_2d_and_3d_positions(self):
        ring3 = [[639500, 5506400, 999.0], [639600, 5506400, 999.0], [639600, 5506450, 999.0]]
        ring2 = [[x, y] for x, y, _ in ring3]
        expected = [list(to_wgs84(x, y)) for x, y in ring2]
        for ring in (ring2, ring3):
            converted = [list(to_wgs84(x, y)) for x, y, *_ in ring]
            self.assertEqual(converted, expected)


class BridgeStageTests(Base):
    def test_above_ground_crossing_troncon_selected_and_recorded(self):
        self.water_out()
        ids = vec.stage_bridges(self.out, self.wfs)["selectedIds"]
        self.assertEqual(ids, [BRIDGE])
        text = _text(os.path.join(self.out, "prepared", "sedan-proof-bridges.kml"))
        self.assertIn(f'<Placemark id="{BRIDGE}">', text)
        self.assertNotIn(GROUND, text)

    def test_ground_level_troncon_crossing_water_fails(self):
        self.water_out()
        self.wfs[ROADS] = roads_block([lonlat_line({"cleabs": "BAD", "position_par_rapport_au_sol": "2",
                                           "nature": "Route à 1 chaussée"}, [(640300, 5507150), (640500, 5507150)])])
        with self.assertRaises(prep.Failure):
            vec.stage_bridges(self.out, self.wfs)

    def test_above_ground_no_water_troncon_excluded_receipted_and_not_fatal(self):
        self.water_out()
        self.wfs[ROADS] = roads_block([
            lonlat_line({"cleabs": BRIDGE, "position_par_rapport_au_sol": "1"}, [(640300, 5507150), (640500, 5507150)]),
            # Above ground, crosses no water, chord deviation 20 m: excluded, and the chord is not checked.
            lonlat_line({"cleabs": "FLOAT", "position_par_rapport_au_sol": "1", "nature": "Route à 1 chaussée",
                         "largeur_de_chaussee": "6", "nombre_de_voies": "2"},
                        [(640000, 5507400), (640050, 5507420), (640100, 5507400)]),
        ])
        result = vec.stage_bridges(self.out, self.wfs)
        self.assertEqual(result["selectedIds"], [BRIDGE])
        self.assertNotIn('id="FLOAT"', _text(os.path.join(self.out, "prepared", "sedan-proof-bridges.kml")))
        receipt = json.loads(_text(os.path.join(self.out, "derivation", "bridge-inventory.json")))
        self.assertEqual(receipt["selectedIds"], [BRIDGE])
        self.assertEqual(receipt["excludedIds"], ["FLOAT"])
        self.assertEqual(len(receipt["excluded"]), 1)
        row = receipt["excluded"][0]
        self.assertEqual(row["cleabs"], "FLOAT")
        self.assertEqual(row["reason"], "above-ground-no-water")
        self.assertTrue(row["aboveGround"])
        self.assertEqual(row["water"], [])
        self.assertGreater(row["chordDeviationMeters"], vec.bridges.MAX_CHORD_DEVIATION_M)
        self.assertEqual(result["counts"]["excluded"], 1)
        self.assertEqual(result["counts"]["aboveGround"], 1)
        self.assertEqual(result["counts"]["inventoried"], 2)

    def test_above_ground_water_crossing_chord_failure_still_fails(self):
        self.water_out()
        self.wfs[ROADS] = roads_block([lonlat_line({"cleabs": "KINK", "position_par_rapport_au_sol": "1"},
                                          [(640350, 5507150), (640450, 5507190), (640550, 5507150)])])
        with self.assertRaises(prep.Failure):
            vec.stage_bridges(self.out, self.wfs)


BRIDGE_3D = "TRONROUT_3D"

THREE_ORIGINAL = (
    ("TRONROUT0000000026975205", [(640300, 5507150), (640500, 5507150)]),
    ("TRONROUT0000000026976784", [(640150, 5507150), (640250, 5507150)]),
    ("TRONROUT0000000246261613", [(640600, 5507120), (640650, 5507120)]),
)


class OriginalBridgePinTests(Base):
    """The three pinned water bridges keep their IDs and spans; a missing or changed one fails."""

    def roads_three(self, spans=THREE_ORIGINAL):
        self.wfs[ROADS] = roads_block([lonlat_line({"cleabs": cleab, "position_par_rapport_au_sol": "1"}, pts)
                                       for cleab, pts in spans])

    def write_original(self, placemarks, name="three.kml"):
        path = os.path.join(self.tmp, name)
        write_text(path, original_bridges_kml(placemarks))
        return path, sha(path)

    def test_pinned_read_only_entry_matches_real_r5_g9_file(self):
        self.assertEqual(vec.PINS["original_bridges"],
                         "/mnt/pit2/panopticon/geo-proof/r5-g9-meuse-bridges-v1/prepared/sedan-proof-bridges.kml")
        self.assertEqual(vec.PINS["original_bridges_sha256"],
                         "982397facdfd27975edcc78a7527ce0d8296d2662060fa82d038ca4a08260e00")

    def test_three_original_spans_preserved(self):
        self.water_out()
        self.roads_three()
        path, digest = self.write_original(THREE_ORIGINAL)
        result = vec.stage_bridges(self.out, self.wfs, original=(path, digest))
        self.assertEqual(sorted(result["selectedIds"]), sorted(c for c, _ in THREE_ORIGINAL))
        self.assertEqual(result["originalCheck"]["matched"], 3)
        self.assertEqual(result["originalCheck"]["sha256"], digest)

    def test_missing_original_bridge_fails(self):
        self.water_out()
        self.roads_three(THREE_ORIGINAL[:2])
        path, digest = self.write_original(THREE_ORIGINAL)
        with self.assertRaises(prep.Failure) as caught:
            vec.stage_bridges(self.out, self.wfs, original=(path, digest))
        self.assertIn("TRONROUT0000000246261613", str(caught.exception))

    def test_changed_original_geometry_fails(self):
        self.water_out()
        self.roads_three()
        changed = [(c, pts) if c != THREE_ORIGINAL[1][0] else (c, [(640150, 5507150), (640260, 5507150)])
                   for c, pts in THREE_ORIGINAL]
        path, digest = self.write_original(changed, name="changed.kml")
        with self.assertRaises(prep.Failure):
            vec.stage_bridges(self.out, self.wfs, original=(path, digest))

    def test_identical_3d_spans_pass(self):
        self.water_out()
        self.wfs[ROADS] = roads_block([lonlat3_line({"cleabs": BRIDGE_3D, "position_par_rapport_au_sol": "1"},
                                                    [(640300, 5507150, 155.5), (640500, 5507150, 155.5)])])
        path, digest = self.write_original([(BRIDGE_3D, [(640300, 5507150, 155.5), (640500, 5507150, 155.5)])],
                                           name="three-d.kml")
        result = vec.stage_bridges(self.out, self.wfs, original=(path, digest))
        self.assertEqual(result["originalCheck"]["matched"], 1)

    def test_z_only_change_fails(self):
        self.water_out()
        self.wfs[ROADS] = roads_block([lonlat3_line({"cleabs": BRIDGE_3D, "position_par_rapport_au_sol": "1"},
                                                    [(640300, 5507150, 155.6), (640500, 5507150, 155.6)])])
        path, digest = self.write_original([(BRIDGE_3D, [(640300, 5507150, 155.5), (640500, 5507150, 155.5)])],
                                           name="z-changed.kml")
        with self.assertRaises(prep.Failure) as caught:
            vec.stage_bridges(self.out, self.wfs, original=(path, digest))
        self.assertIn(BRIDGE_3D, str(caught.exception))

    def test_original_hash_mismatch_fails(self):
        self.water_out()
        self.roads_three()
        path, _ = self.write_original(THREE_ORIGINAL)
        with self.assertRaises(prep.Failure):
            vec.stage_bridges(self.out, self.wfs, original=(path, "0" * 64))


class NativeRoadOrderTests(Base):
    def setUp(self):
        super().setUp()
        self.water_out()
        vec.stage_bridges(self.out, self.wfs)
        write_text(os.path.join(self.out, vec.REL["roads_raw"]), roads_kml(
            (BRIDGE, "Route à 1 chaussée", "7", [(640300, 5507150), (640500, 5507150)]),
            ("TRONROUT_PAVED", "Route à 1 chaussée", "7", [(640000, 5507000), (640300, 5507000)]),
            ("TRONROUT_PATH", "Sentier", "2", [(640000, 5507600), (640300, 5507600)]),
        ))
        write_text(os.path.join(self.out, vec.REL["parking"]), lot_kml(("PARK1", sq(640100, 5506990, 640200, 5507010))))
        self.bridge_ids = {BRIDGE}

    def test_lot_clip_runs_before_width_annotation(self):
        order = []
        real_clip, real_annotate = lots.clip_roads, widths.annotate_roads

        def clip(*args, **kwargs):
            order.append("clip")
            return real_clip(*args, **kwargs)

        def annotate(text):
            order.append("annotate")
            return real_annotate(text)

        with mock.patch.object(lots, "clip_roads", side_effect=clip), \
                mock.patch.object(widths, "annotate_roads", side_effect=annotate):
            record = vec.stage_native_and_widths(self.out, self.bridge_ids)
        self.assertEqual(order, ["clip", "annotate"])
        self.assertIn("pavedByBand", record["counts"])
        self.assertTrue(os.path.isfile(os.path.join(self.out, vec.REL["widths_roads"])))

    def test_bridge_troncon_removed_before_clip(self):
        vec.stage_native_and_widths(self.out, {BRIDGE})
        native_text = _text(os.path.join(self.out, vec.REL["native"]))
        self.assertNotIn(BRIDGE, native_text)
        self.assertIn("TRONROUT_PATH", native_text)

    def test_clip_layout_round_trip_is_accepted_by_lot_reader(self):
        native_text, _ = native.native_kml(roads_kml(("R1", "Route à 1 chaussée", "7",
                                                      [(640000, 5507000), (640300, 5507000)])), set())
        clip_input = vec.native_clip_layout(native_text)
        self.assertEqual([r.id for r in lots.read_roads(clip_input)], ["R1"])


class OverlayTests(Base):
    def setUp(self):
        super().setUp()
        self.water_out()
        vec.stage_bridges(self.out, self.wfs)
        ortho = os.path.join(self.out, vec.REL["ortho"])
        write_text(ortho, "")

    def test_overlay_uses_new_ortho_and_superset_aoi(self):
        ortho_paths, aoi_seen = [], []
        real_eval = paved.evaluate_area

        def read(path):
            ortho_paths.append(path)
            return ortho_stub(path)

        def evaluate(candidate, ortho):
            aoi_seen.append(tuple(paved.AOI))
            return real_eval(candidate, ortho)

        with mock.patch.object(paved, "evaluate_area", side_effect=evaluate):
            records = vec.stage_overlays(self.out, SUP, self.wfs, {"elements": []}, vec.load_old_paved_raw(
                self.pins["paved_inputs"]), read)
        self.assertEqual(ortho_paths, [os.path.join(self.out, vec.REL["ortho"])])
        self.assertTrue(aoi_seen)
        self.assertTrue(all(a == (SUP.west, SUP.south, SUP.east, SUP.north) for a in aoi_seen))
        self.assertEqual(tuple(paved.AOI), AOI_PAVED)
        self.assertEqual(records["parking"]["counts"]["kept"] + records["parking"]["counts"]["clipped"], 1)

    def test_textures_copied_byte_identical(self):
        record = vec.stage_textures(self.out, self.pins)
        for rel, source in (("textures-paved.json", self.pins["textures_paved"]),
                            ("derivation/texture-selection.json", self.pins["texture_selection"])):
            self.assertEqual(sha(os.path.join(self.out, rel)), sha(source))
        self.assertEqual(record["files"][0]["sha256"], sha(self.pins["textures_paved"]))

    def test_same_id_geometry_change_keeps_old_and_is_recorded(self):
        old = [paved.Candidate("bdtopo-PARK1", "parking", "bdtopo", None, {},
                               [(640200.0, 5507000.0), (640260.0, 5507000.0), (640260.0, 5507060.0)], [])]
        new = [paved.Candidate("bdtopo-PARK1", "parking", "bdtopo", None, {},
                               [(640201.0, 5507000.0), (640260.0, 5507000.0), (640260.0, 5507060.0)], [])]
        merged, counts = vec.merge_candidates(old, new)
        self.assertIs(merged[0], old[0])
        self.assertEqual(counts["sameIdGeometryChanged"], ["bdtopo-PARK1"])


AOI_PAVED = (AOI[0], AOI[1], AOI[2], AOI[3])


class SidewalkGlobalTests(Base):
    def test_module_globals_restored_after_bound_call(self):
        before = (sidewalks.AOI, sidewalks.MAP_RECTANGLE)
        with self.assertRaises(RuntimeError):
            with vec._bind(sidewalks, AOI=(1, 2, 3, 4), MAP_RECTANGLE=(0, 0, 1, 1)):
                raise RuntimeError("boom")
        self.assertEqual((sidewalks.AOI, sidewalks.MAP_RECTANGLE), before)

    def test_map_rectangle_is_superset_with_inset(self):
        self.assertEqual(vec.map_rectangle(SUP), (SUP.west + 0.01, SUP.south + 0.01,
                                                  SUP.east - 0.01, SUP.north - 0.01))


class OsmReferenceTests(unittest.TestCase):
    def test_way_with_missing_node_fails(self):
        elements = [{"type": "node", "id": 1, "lon": 4.9, "lat": 49.7},
                    {"type": "way", "id": 9, "nodes": [1, 2], "tags": {"highway": "footway"}}]
        with self.assertRaises(prep.Failure):
            vec.check_map_references(elements)

    def test_relation_member_without_geometry_fails(self):
        elements = [{"type": "relation", "id": 5, "members": [{"type": "way", "ref": 7}]}]
        with self.assertRaises(prep.Failure):
            vec.check_relation_members(elements)

    def test_merge_keeps_old_precedence_and_complete_references(self):
        old = [{"type": "way", "id": 1, "nodes": [], "geometry": []}]
        new = [{"type": "way", "id": 1, "nodes": [], "geometry": [{"lat": 1, "lon": 1}]},
               {"type": "relation", "id": 2, "members": [{"type": "way", "ref": 3,
                                                          "geometry": [{"lat": 1, "lon": 1}]}]}]
        merged, counts = vec.merge_overpass_elements(old, new)
        self.assertEqual(counts["sameKeyChanged"], 1)
        self.assertEqual(counts["addedFromNew"], 1)
        self.assertEqual(len(merged), 2)
        self.assertEqual(merged[0]["geometry"], [])


class NoOverwriteTests(Base):
    def test_existing_target_refused_before_any_write(self):
        write_text(os.path.join(self.out, vec.REL["roads_raw"]), "roads")
        write_text(os.path.join(self.out, vec.REL["buildings"]), "buildings")
        write_text(os.path.join(self.out, vec.REL["ortho"]), "")
        target = os.path.join(self.out, vec.REL["water"])
        write_text(target, "original")
        with self.assertRaises(prep.Failure):
            vec.stage_vectors(self.out, SUP, self.wfs, self.run, pins=self.pins)
        self.assertEqual(_text(target), "original")
        self.assertFalse(os.path.exists(os.path.join(self.out, vec.REL["bridges"])))

    def test_missing_main_preparer_output_refused_before_any_write(self):
        with self.assertRaises(prep.Failure):
            vec.stage_vectors(self.out, SUP, self.wfs, self.run, pins=self.pins)
        self.assertFalse(os.path.exists(os.path.join(self.out, vec.REL["water"])))

    def test_existing_target_is_not_overwritten(self):
        target = os.path.join(self.out, "prepared", "sedan-proof-water.kml")
        write_text(target, "original")
        with self.assertRaises(prep.Failure):
            vec.write_new(self.out, "prepared/sedan-proof-water.kml", b"new")
        self.assertEqual(_text(target), "original")


class EndToEndBase(Base):
    def setUp(self):
        super().setUp()
        write_text(os.path.join(self.out, vec.REL["roads_raw"]), roads_kml(
            (BRIDGE, "Route à 1 chaussée", "7", [(640300, 5507150), (640500, 5507150)]),
            (GROUND, "Route à 1 chaussée", "6", [(640000, 5507400), (640100, 5507400)]),
        ))
        write_text(os.path.join(self.out, vec.REL["buildings"]), buildings_kml(sq(641200, 5507000, 641210, 5507010)))
        write_text(os.path.join(self.out, vec.REL["ortho"]), "")

    def run_stage_vectors(self, calls=None):
        overpass_doc = {"elements": [{"type": "way", "id": 77, "tags": {"amenity": "parking"},
                                      "geometry": [{"lat": 49.7, "lon": 4.94}, {"lat": 49.7, "lon": 4.95},
                                                   {"lat": 49.71, "lon": 4.95}, {"lat": 49.7, "lon": 4.94}]}]}
        overpass_bytes = json.dumps(overpass_doc).encode("utf-8")
        osm_doc = {"elements": []}
        return vec.stage_vectors(
            self.out, SUP, self.wfs, make_fake_run(calls=calls),
            fetch_overpass=lambda query: ("https://fixture.invalid/interpreter", overpass_bytes, overpass_doc),
            fetch_osm_map=lambda url: (json.dumps(osm_doc).encode("utf-8"), osm_doc),
            read_ortho_fn=ortho_stub,
            pins=self.pins,
        )


class MainApiTests(EndToEndBase):
    def test_stage_vectors_end_to_end_with_synthetic_wfs(self):
        calls = []
        globals_before = (sidewalks.AOI, sidewalks.MAP_RECTANGLE)
        result = self.run_stage_vectors(calls)
        self.assertEqual(set(result), {"stages", "auxiliary"})
        self.assertEqual(set(result["stages"]), set(main.VECTOR_OUTPUTS))
        self.assertEqual(set(result["auxiliary"]), {"osm-overpass-refetch"})
        self.assertEqual(calls.count("clip"), 1)
        self.assertEqual(paved.AOI, AOI_PAVED)
        self.assertEqual((sidewalks.AOI, sidewalks.MAP_RECTANGLE), globals_before)
        stages = result["stages"]
        for name in ("water", "bridges", "parking", "pedestrian", "native-roads-widths", "sidewalks"):
            for item in stages[name]["files"]:
                path = os.path.join(self.out, item["path"])
                self.assertEqual(item["sha256"], sha(path), item["path"])
                self.assertEqual(item["bytes"], os.path.getsize(path), item["path"])
        self.assertTrue(os.path.isfile(os.path.join(self.out, "derivation", "zone_de_vegetation-expanded.json")))
        self.assertEqual(stages["bridges"]["selectedIds"], [BRIDGE])

    def test_primary_paths_hashes_and_coverage_for_every_stage(self):
        result = self.run_stage_vectors()
        for name, rel in main.VECTOR_OUTPUTS.items():
            record = result["stages"][name]
            self.assertEqual(record["path"], rel)
            self.assertEqual(record["sha256"], sha(os.path.join(self.out, rel)), name)
            self.assertTrue(record["coverage"].strip(), name)
        self.assertEqual(result["stages"]["textures-paved"]["path"], "textures-paved.json")
        self.assertIn("Byte-identical", result["stages"]["textures-paved"]["coverage"])
        self.assertIn("supplied superset", result["stages"]["water"]["coverage"])
        self.assertIn("import performs", result["stages"]["water"]["coverage"])
        for name, record in result["stages"].items():
            self.assertNotIn("min/max", record["coverage"], name)

    def test_bridge_stage_receipts_original_check_through_stage_vectors(self):
        result = self.run_stage_vectors()
        check = result["stages"]["bridges"]["originalCheck"]
        self.assertEqual(check["matched"], 1)
        self.assertEqual(check["ids"], [BRIDGE])

    def test_textures_are_copied_to_root_not_derivation(self):
        self.run_stage_vectors()
        self.assertFalse(os.path.exists(os.path.join(self.out, "derivation", "textures-paved.json")))
        self.assertEqual(sha(os.path.join(self.out, "textures-paved.json")), sha(self.pins["textures_paved"]))

    def test_sidewalks_read_final_width_roads_and_bound_extent(self):
        seen = {}
        real_load = sidewalks.load_roads
        real_derive = sidewalks.derive_all

        def load(path):
            seen["roads"] = os.path.basename(str(path))
            return real_load(path)

        def derive(roads, ctx, blockers):
            seen["map"] = sidewalks.MAP_RECTANGLE
            return real_derive(roads, ctx, blockers)

        osm_doc = {"elements": []}
        with mock.patch.object(sidewalks, "load_roads", side_effect=load), \
                mock.patch.object(sidewalks, "derive_all", side_effect=derive):
            vec.stage_vectors(
                self.out, SUP, self.wfs, make_fake_run(),
                fetch_overpass=lambda q: ("e", json.dumps({"elements": []}).encode(), {"elements": []}),
                fetch_osm_map=lambda url: (json.dumps(osm_doc).encode("utf-8"), osm_doc),
                read_ortho_fn=ortho_stub, pins=self.pins)
        self.assertEqual(seen["roads"], "sedan-native-roads-widths.kml")
        self.assertEqual(seen["map"], vec.map_rectangle(SUP))


def capturing(run, sink):
    """Wraps the process seam so each OGR payload is recorded as sent."""
    def fake(argv, input_bytes=None, **kwargs):
        sink.append(json.loads(input_bytes.decode("utf-8")))
        return run(argv, input_bytes=input_bytes, **kwargs)
    return fake


class UtmIdentityTests(Base):
    """The six EPSG:32631 layers reach the stages unchanged. A lon/lat value in one of them fails."""

    def test_water_payloads_carry_utm_coordinates_unchanged(self):
        sent = []
        vec.stage_water(self.out, SUP, self.wfs, capturing(make_fake_run(), sent), self.pins)
        clip = next(p for p in sent if p["op"] == "clip")
        connect = next(p for p in sent if p["op"] == "connectivity")
        surface = next(f for f in self.wfs[SURFACE]["features"]
                       if f["properties"]["cleabs"] == NATURAL[0])
        sent_surface = next(f for f in clip["features"] if f["cleab"] == NATURAL[0])
        self.assertEqual(sent_surface["geometry"]["coordinates"], surface["geometry"]["coordinates"])
        self.assertEqual(sent_surface["geometry"]["coordinates"][0][0][0], [640000, 5506800])
        centre = self.wfs[TRON_HYDRO]["features"][0]
        self.assertEqual(connect["centers"][0]["geometry"]["coordinates"],
                         centre["geometry"]["coordinates"])
        self.assertEqual(connect["centers"][0]["geometry"]["coordinates"][0], [640000, 5506400])
        weir = self.wfs[CONSTR]["features"][0]
        self.assertEqual(connect["weir"]["geometry"]["coordinates"], weir["geometry"]["coordinates"])

    def test_overlay_candidates_receive_utm_coordinates_unchanged(self):
        write_text(os.path.join(self.out, vec.REL["ortho"]), "")
        sent = []
        real = paved.collect_candidates

        def capture(cls, equipement, zone, overpass):
            sent.append((cls, equipement, zone))
            return real(cls, equipement, zone, overpass)

        with mock.patch.object(paved, "collect_candidates", side_effect=capture):
            vec.stage_overlays(self.out, SUP, self.wfs, {"elements": []},
                               vec.load_old_paved_raw(self.pins["paved_inputs"]), ortho_stub)
        # stage_overlays calls collect_candidates for the frozen raw first, then the new layers.
        parking = [item for item in sent if item[0] == "parking"][-1]
        pedestrian = [item for item in sent if item[0] == "pedestrian"][-1]
        self.assertEqual(parking[1]["features"][0]["geometry"]["coordinates"],
                         self.wfs[EQUIP]["features"][0]["geometry"]["coordinates"])
        self.assertEqual(parking[1]["features"][0]["geometry"]["coordinates"][0][0][0], [640200, 5507000])
        self.assertEqual(pedestrian[2]["features"][0]["geometry"]["coordinates"],
                         self.wfs[ZONE]["features"][0]["geometry"]["coordinates"])

    def test_lonlat_values_in_a_utm_layer_fail_loudly(self):
        lonlat = {"type": "Feature", "properties": {"cleabs": "BAD", "nature": "Ecoulement naturel",
                                                     "fictif": False},
                  "geometry": {"type": "MultiPolygon", "coordinates": [[[[4.94, 49.7], [4.95, 49.7],
                                                                          [4.95, 49.71], [4.94, 49.7]]]]}}
        self.wfs[SURFACE] = block([lonlat])
        with self.assertRaises(prep.Failure):
            vec.stage_water(self.out, SUP, self.wfs, self.run, self.pins)
        self.wfs = wfs_fixture()
        self.wfs[EQUIP] = block([lonlat])
        with self.assertRaises(prep.Failure):
            vec._utm_layer(self.wfs, EQUIP)

    def test_non_utm_declared_layer_refused(self):
        self.wfs[ZONE] = block(self.wfs[ZONE]["features"], crs=LONLAT)
        with self.assertRaises(prep.Failure):
            vec._utm_layer(self.wfs, ZONE)

    def test_roads_declared_utm_refused_by_bridge_inventory(self):
        self.water_out()
        self.wfs[ROADS] = block(self.wfs[ROADS]["features"], crs=UTM)
        with self.assertRaises(prep.Failure):
            vec.stage_bridges(self.out, self.wfs)


class RoadsRawContractTests(unittest.TestCase):
    """The vector module reads the same roads file the main preparer writes."""

    def test_roads_raw_path_matches_main_preparer_constant(self):
        self.assertEqual(vec.REL["roads_raw"], main.ROADS_RAW_REL)
        self.assertEqual(vec.REL["roads_raw"], "prepared/sedan-proof-roads.kml")

    def test_native_derivatives_keep_intermediate_paths(self):
        self.assertTrue(vec.REL["native"].startswith("intermediate/"))
        self.assertTrue(vec.REL["clipped"].startswith("intermediate/"))


class RealValidatorTests(EndToEndBase):
    """Runs the synthetic result through sedan_edge_extension_inputs.validate_vector_result unchanged."""

    def setUp(self):
        super().setUp()
        self.result = self.run_stage_vectors()

    def test_real_validator_accepts_synthetic_result(self):
        self.assertIs(main.validate_vector_result(self.out, self.result), self.result)

    def test_real_validator_rejects_flat_shape(self):
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, self.result["stages"])

    def test_real_validator_rejects_missing_stage(self):
        broken = copy.deepcopy(self.result)
        del broken["stages"]["sidewalks"]
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, broken)

    def test_real_validator_rejects_wrong_primary_path(self):
        broken = copy.deepcopy(self.result)
        broken["stages"]["water"]["path"] = "prepared/other.kml"
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, broken)

    def test_real_validator_rejects_textures_under_derivation(self):
        broken = copy.deepcopy(self.result)
        broken["stages"]["textures-paved"]["path"] = "derivation/textures-paved.json"
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, broken)

    def test_real_validator_rejects_tampered_output(self):
        path = os.path.join(self.out, main.VECTOR_OUTPUTS["bridges"])
        with open(path, "a", encoding="utf-8") as handle:
            handle.write("<!-- tampered -->\n")
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, self.result)

    def test_real_validator_rejects_empty_coverage(self):
        broken = copy.deepcopy(self.result)
        broken["stages"]["parking"]["coverage"] = ""
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, broken)

    def test_real_validator_rejects_missing_coverage(self):
        broken = copy.deepcopy(self.result)
        del broken["stages"]["pedestrian"]["coverage"]
        with self.assertRaises(main.prep.Failure):
            main.validate_vector_result(self.out, broken)


def _ll(x, y):
    lon, lat = to_wgs84(x, y)
    return {"lat": lat, "lon": lon}


def _node(identifier, x, y, tags=None):
    element = {"type": "node", "id": identifier, **_ll(x, y)}
    if tags:
        element["tags"] = tags
    return element


def osm_world(drop=()):
    """Synthetic map.json elements inside the superset. Ids in drop are omitted from the response."""
    elements = [
        _node(101, 640400, 5507000), _node(102, 640460, 5507000),
        _node(103, 640460, 5507060), _node(104, 640400, 5507060),
        _node(106, 640600, 5507100, {"amenity": "parking"}),
        _node(111, 640600, 5507300), _node(112, 640650, 5507300),
        _node(113, 640650, 5507350), _node(114, 640600, 5507350),
        _node(121, 640610, 5507310), _node(122, 640620, 5507310),
        _node(123, 640620, 5507320), _node(124, 640610, 5507320),
        {"type": "way", "id": 201, "nodes": [101, 102, 103, 104, 101], "tags": {"amenity": "parking"}},
        {"type": "way", "id": 203, "nodes": [101, 102, 103], "tags": {"highway": "pedestrian", "name": "Lane"}},
        {"type": "way", "id": 204, "nodes": [101, 102], "tags": {"highway": "residential"}},
        {"type": "way", "id": 210, "nodes": [111, 112, 113, 114, 111]},
        {"type": "way", "id": 211, "nodes": [121, 122, 123, 124, 121]},
        {"type": "relation", "id": 301, "tags": {"place": "square", "type": "multipolygon"},
         "members": [{"type": "way", "ref": 210, "role": "outer"}, {"type": "way", "ref": 211, "role": "inner"}]},
    ]
    return [element for element in elements if element["id"] not in drop]


def _read_json(path):
    return json.loads(_text(path))


def osm_api_url(west, south, east, north):
    return f"https://api.openstreetmap.org/api/0.6/map.json?bbox={west:.6f},{south:.6f},{east:.6f},{north:.6f}"


class FakeOsmApi:
    """Stands in for sidewalks.fetch_osm_map. Request i returns per_request[i] or the shared world."""

    def __init__(self, world=None, per_request=None):
        self.world = osm_world() if world is None else world
        self.per_request = per_request or {}
        self.urls, self.payloads = [], []

    def __call__(self, url):
        index = len(self.urls)
        self.urls.append(url)
        document = {"version": "0.6", "elements": copy.deepcopy(self.per_request.get(index, self.world))}
        payload = json.dumps(document).encode("utf-8")
        self.payloads.append(payload)
        return payload, document


def forbid_overpass(query):
    raise AssertionError("Overpass must not be called in OSM API mode")


class OsmApiQuadrantTests(Base):
    def test_four_deterministic_quadrant_urls(self):
        west, south, east, north = vec.lonlat_bbox(SUP)
        mid_x, mid_y = (west + east) / 2, (south + north) / 2
        expected = [osm_api_url(west, south, mid_x, mid_y), osm_api_url(mid_x, south, east, mid_y),
                    osm_api_url(west, mid_y, mid_x, north), osm_api_url(mid_x, mid_y, east, north)]
        quadrants = vec.osm_api_quadrants(SUP)
        self.assertEqual([q["url"] for q in quadrants], expected)
        self.assertEqual([q["index"] for q in quadrants], [0, 1, 2, 3])
        self.assertEqual(vec.osm_api_quadrants(SUP), quadrants)

    def test_quadrants_cover_the_padded_bbox(self):
        quadrants = vec.osm_api_quadrants(SUP)
        west, south, east, north = vec.lonlat_bbox(SUP)
        self.assertAlmostEqual(min(q["bbox"][0] for q in quadrants), west, places=6)
        self.assertAlmostEqual(max(q["bbox"][2] for q in quadrants), east, places=6)
        self.assertAlmostEqual(min(q["bbox"][1] for q in quadrants), south, places=6)
        self.assertAlmostEqual(max(q["bbox"][3] for q in quadrants), north, places=6)



class DefaultModeCompatTests(EndToEndBase):
    def test_default_mode_keeps_overpass_and_single_map_call(self):
        fake_osm = FakeOsmApi(world=[])
        result = vec.stage_vectors(
            self.out, SUP, self.wfs, make_fake_run(),
            fetch_overpass=lambda q: ("e", json.dumps({"elements": []}).encode(), {"elements": []}),
            fetch_osm_map=fake_osm, read_ortho_fn=ortho_stub, pins=self.pins)
        self.assertEqual(set(result["auxiliary"]), {"osm-overpass-refetch"})
        self.assertEqual(len(fake_osm.urls), 1)
        self.assertFalse(os.path.exists(os.path.join(self.out, "derivation/raw/osm-api-receipt.json")))


class OsmApiMergeTests(Base):
    def test_identical_duplicates_dedupe_and_are_counted(self):
        a = {"type": "node", "id": 1, "lat": 49.7, "lon": 4.9}
        b = {"type": "node", "id": 2, "lat": 49.7, "lon": 4.91}
        merged, counts = vec.merge_map_responses([(0, [a, b]), (1, [dict(a)])])
        self.assertEqual([(e["type"], e["id"]) for e in merged], [("node", 1), ("node", 2)])
        self.assertEqual(counts["identicalDuplicates"], 1)
        self.assertEqual(counts["conflictingDuplicates"], 0)
        self.assertEqual(counts["requestedElements"], 3)

    def test_conflicting_duplicate_fails(self):
        a = {"type": "way", "id": 9, "nodes": [1, 2], "tags": {"highway": "footway"}}
        b = dict(a, tags={"highway": "steps"})
        with self.assertRaises(prep.Failure):
            vec.merge_map_responses([(0, [a]), (1, [b])])

    def test_conflicting_duplicate_fails_through_refetch(self):
        changed = osm_world()
        for element in changed:
            if element["id"] == 201 and element["type"] == "way":
                element["tags"] = {"amenity": "parking", "name": "changed"}
        fake = FakeOsmApi(per_request={2: changed})
        old_raw = vec.load_old_paved_raw(self.pins["paved_inputs"])
        with self.assertRaises(prep.Failure):
            vec.refetch_osm_api(self.out, SUP, fake, old_raw)
        self.assertEqual(len(fake.urls), 4)
        self.assertFalse(os.path.exists(os.path.join(self.out, "derivation/raw/osm-api-receipt.json")))


class OsmApiGeometryTests(Base):
    def test_way_and_relation_member_geometry_resolved_from_nodes(self):
        merged = {e["id"]: e for e in vec.overlay_elements(osm_world()) if e["type"] in ("way", "relation")}
        way = merged[201]
        self.assertEqual(way["geometry"], [_ll(640400, 5507000), _ll(640460, 5507000), _ll(640460, 5507060),
                                           _ll(640400, 5507060), _ll(640400, 5507000)])
        outer = next(m for m in merged[301]["members"] if m["ref"] == 210)
        self.assertEqual(outer["geometry"][0], _ll(640600, 5507300))
        self.assertEqual(len(outer["geometry"]), 5)

    def test_overlay_keeps_only_matching_tags_and_nodes_as_candidates(self):
        kept = {(e["type"], e["id"]) for e in vec.overlay_elements(osm_world())}
        self.assertEqual(kept, {("node", 106), ("way", 201), ("way", 203), ("relation", 301)})

    def test_missing_way_node_fails(self):
        with self.assertRaises(prep.Failure):
            vec.check_map_references(osm_world(drop=(102,)))

    def test_missing_relation_member_way_fails(self):
        with self.assertRaises(prep.Failure):
            vec.overlay_elements(osm_world(drop=(210,)))


class OsmApiPrecedenceTests(Base):
    def test_old_overpass_element_keeps_precedence(self):
        old_raw = vec.load_old_paved_raw(self.pins["paved_inputs"])
        old_way = {"type": "way", "id": 201, "tags": {"amenity": "parking", "name": "old"},
                   "geometry": [_ll(640400, 5507000), _ll(640460, 5507000), _ll(640400, 5507000)]}
        old_raw["overpass"] = {"elements": [old_way]}
        _record, bundle = vec.refetch_osm_api(self.out, SUP, FakeOsmApi(), old_raw)
        elements = bundle["overlayDocument"]["elements"]
        self.assertIs(next(e for e in elements if e["id"] == 201), old_way)
        self.assertTrue(any(e["type"] == "node" and e["id"] == 106 for e in elements))
        self.assertEqual(_record["overlayMerge"]["sameKeyChanged"], 1)


class OsmApiStageTests(EndToEndBase):
    def run_osm(self, fake, calls=None):
        return vec.stage_vectors(
            self.out, SUP, self.wfs, make_fake_run(calls=calls),
            fetch_overpass=forbid_overpass, fetch_osm_map=fake, read_ortho_fn=ortho_stub,
            pins=self.pins, use_osm_api=True)

    def test_exactly_four_quadrant_requests_and_no_overpass_artifacts(self):
        fake = FakeOsmApi()
        result = self.run_osm(fake)
        expected = [q["url"] for q in vec.osm_api_quadrants(SUP)]
        self.assertEqual(fake.urls, expected)
        self.assertEqual(set(result["auxiliary"]), {"osm-api-refetch"})
        self.assertEqual(result["auxiliary"]["osm-api-refetch"]["stage"], "osm-api-refetch")
        for rel in ("derivation/raw/osm-overpass.json", "derivation/raw/osm-overpass.overpassql",
                    "derivation/raw/overpass-receipt.json"):
            self.assertFalse(os.path.exists(os.path.join(self.out, rel)), rel)

    def test_sidewalks_consume_the_preloaded_map_without_refetch(self):
        fake = FakeOsmApi()
        result = self.run_osm(fake)
        self.assertEqual(len(fake.urls), 4)
        map_path = os.path.join(self.out, "derivation/raw/osm-map.json")
        receipt = _read_json(os.path.join(self.out, "derivation/raw/osm-map-receipt.json"))
        self.assertEqual(receipt["sources"][0]["sha256"], sha(map_path))
        self.assertEqual(len(receipt["sources"][0]["requests"]), 4)
        merged_keys = {(e["type"], e["id"]) for e in _read_json(map_path)["elements"]}
        self.assertEqual(merged_keys, {(e["type"], e["id"]) for e in osm_world()})
        self.assertEqual(result["stages"]["sidewalks"]["osmReceipt"]["sha256"], receipt["sources"][0]["sha256"])

    def test_overlay_file_is_filtered_with_geometry(self):
        self.run_osm(FakeOsmApi())
        overlay = _read_json(os.path.join(self.out, "derivation/raw/osm-api-overlays.json"))
        ids = {(e["type"], e["id"]) for e in overlay["elements"]}
        self.assertEqual(ids, {("node", 106), ("way", 201), ("way", 203), ("relation", 301)})
        way = next(e for e in overlay["elements"] if e["id"] == 201)
        self.assertEqual(len(way["geometry"]), 5)

    def test_receipt_records_all_four_requests(self):
        fake = FakeOsmApi()
        self.run_osm(fake)
        receipt = _read_json(os.path.join(self.out, "derivation/raw/osm-api-receipt.json"))
        requests = receipt["requests"]
        self.assertEqual([r["index"] for r in requests], [0, 1, 2, 3])
        self.assertEqual([r["url"] for r in requests], fake.urls)
        for request, payload in zip(requests, fake.payloads):
            self.assertEqual(request["sha256"], hashlib.sha256(payload).hexdigest())
            self.assertEqual(request["bytes"], len(payload))
            self.assertEqual(request["elements"], len(osm_world()))
            self.assertEqual(request["summary"]["ways"], 5)
        self.assertEqual(receipt["merge"]["identicalDuplicates"], 3 * len(osm_world()))
        self.assertEqual(receipt["merge"]["uniqueElements"], len(osm_world()))
        self.assertEqual(receipt["overlays"]["counts"]["elements"], 4)

    def test_existing_osm_api_target_refused_before_any_write(self):
        write_text(os.path.join(self.out, "derivation/raw/osm-api-receipt.json"), "original")
        with self.assertRaises(prep.Failure):
            self.run_osm(FakeOsmApi())
        self.assertFalse(os.path.exists(os.path.join(self.out, vec.REL["water"])))

    def test_preflight_targets_follow_the_mode(self):
        osm_targets = vec._target_rels(True)
        overpass_targets = vec._target_rels(False)
        self.assertIn("derivation/raw/osm-api-overlays.json", osm_targets)
        self.assertIn("derivation/raw/osm-api-receipt.json", osm_targets)
        self.assertNotIn("derivation/raw/osm-overpass.json", osm_targets)
        self.assertIn("derivation/raw/osm-overpass.json", overpass_targets)
        self.assertNotIn("derivation/raw/osm-api-receipt.json", overpass_targets)


def write_tif(path, size=8):
    """Small RGB GeoTIFF-style raster: tiepoint and pixel scale tags, as the pinned ortho carries."""
    pixels = np.full((size, size, 3), 200, dtype=np.uint8)
    Image.fromarray(pixels).save(path, tiffinfo={33550: (1.0, 1.0, 0.0),
                                                 33922: (0.0, 0.0, 0.0, 640000.0, 5507000.0, 0.0)})
    return path


class OrthoCapTests(Base):
    def setUp(self):
        super().setUp()
        self.tif = write_tif(os.path.join(self.tmp, "ortho.tif"))

    def test_default_none_leaves_pillow_limit_and_call_unchanged(self):
        before = Image.MAX_IMAGE_PIXELS
        default = vec.paved.read_ortho(self.tif)
        explicit_none = vec.paved.read_ortho(self.tif, max_pixels=None)
        self.assertEqual(Image.MAX_IMAGE_PIXELS, before)
        self.assertTrue(np.array_equal(default.pixels, explicit_none.pixels))
        calls = []

        def recorder(*args, **kwargs):
            calls.append((args, kwargs))
            return ortho_stub(*args, **kwargs)

        ortho_path = os.path.join(self.out, vec.REL["ortho"])
        write_text(ortho_path, "")
        vec.stage_overlays(self.out, SUP, self.wfs, {"elements": []},
                           vec.load_old_paved_raw(self.pins["paved_inputs"]), recorder)
        self.assertEqual(calls, [((ortho_path,), {})])
        inventory = _read_json(os.path.join(self.out, vec.DERIVATION, "paved-inventory.json"))
        self.assertNotIn("readerMaxPixels", inventory["ortho"])

    def test_explicit_cap_reaches_reader_and_is_recorded(self):
        calls = []

        def recorder(path, max_pixels=None):
            calls.append(max_pixels)
            return ortho_stub(path)

        write_text(os.path.join(self.out, vec.REL["roads_raw"]), "roads")
        write_text(os.path.join(self.out, vec.REL["buildings"]), "buildings")
        write_text(os.path.join(self.out, vec.REL["ortho"]), "")
        result = vec.stage_overlays(self.out, SUP, self.wfs, {"elements": []},
                                    vec.load_old_paved_raw(self.pins["paved_inputs"]), recorder,
                                    ortho_max_pixels=12345)
        self.assertEqual(calls, [12345])
        self.assertTrue(result["parking"]["ortho"]["readerMaxPixels"]["maxPixels"] == 12345)
        recorded = _read_json(os.path.join(self.out, vec.DERIVATION, "paved-inventory.json"))["ortho"]
        self.assertEqual(recorded["readerMaxPixels"]["maxPixels"], 12345)
        self.assertIs(recorded["readerMaxPixels"]["isSourceProperty"], False)

    def test_invalid_values_fail_in_reader_and_stage(self):
        for value in (0, -1, True, False, 1.5, "10"):
            before = Image.MAX_IMAGE_PIXELS
            with self.assertRaises(ValueError):
                vec.paved.read_ortho(self.tif, max_pixels=value)
            self.assertEqual(Image.MAX_IMAGE_PIXELS, before, repr(value))
            with self.assertRaises(prep.Failure):
                vec.stage_vectors(self.out, SUP, self.wfs, self.run, pins=self.pins,
                                  ortho_max_pixels=value)
        self.assertFalse(os.path.exists(os.path.join(self.out, vec.REL["water"])))

    def test_pillow_global_limit_restored_on_success_and_error(self):
        with mock.patch.object(Image, "MAX_IMAGE_PIXELS", 424242):
            vec.paved.read_ortho(self.tif, max_pixels=100000)
            self.assertEqual(Image.MAX_IMAGE_PIXELS, 424242)
            # 64 pixels: above the explicit cap of 40 (ValueError), below Pillow's 2x error threshold.
            with self.assertRaises(ValueError), warnings.catch_warnings():
                warnings.simplefilter("ignore")
                vec.paved.read_ortho(self.tif, max_pixels=40)
            self.assertEqual(Image.MAX_IMAGE_PIXELS, 424242)
            with self.assertRaises(FileNotFoundError):
                vec.paved.read_ortho(os.path.join(self.tmp, "missing.tif"), max_pixels=100000)
            self.assertEqual(Image.MAX_IMAGE_PIXELS, 424242)

    def test_small_synthetic_image_reads_with_explicit_cap(self):
        capped = vec.paved.read_ortho(self.tif, max_pixels=1000)
        default = vec.paved.read_ortho(self.tif)
        self.assertEqual(capped.pixels.shape, (8, 8, 3))
        self.assertTrue(np.array_equal(capped.pixels, default.pixels))
        self.assertEqual((capped.x0, capped.y0, capped.dx, capped.dy),
                         (640000.0, 5507000.0, 1.0, 1.0))


class OrthoCapStageTests(EndToEndBase):
    def test_stage_vectors_passes_cap_through_to_reader(self):
        calls = []

        def recorder(path, max_pixels=None):
            calls.append(max_pixels)
            return ortho_stub(path)

        vec.stage_vectors(self.out, SUP, self.wfs, make_fake_run(),
                          fetch_overpass=forbid_overpass,
                          fetch_osm_map=FakeOsmApi(), read_ortho_fn=recorder, pins=self.pins,
                          use_osm_api=True, ortho_max_pixels=99999)
        self.assertEqual(calls, [99999])
        recorded = _read_json(os.path.join(self.out, vec.DERIVATION, "paved-inventory.json"))["ortho"]
        self.assertEqual(recorded["readerMaxPixels"]["maxPixels"], 99999)

    def test_stage_vectors_default_keeps_one_argument_reader_call(self):
        calls = []

        def recorder(path, *args, **kwargs):
            calls.append((args, kwargs))
            return ortho_stub(path)

        vec.stage_vectors(self.out, SUP, self.wfs, make_fake_run(),
                          fetch_overpass=forbid_overpass,
                          fetch_osm_map=FakeOsmApi(), read_ortho_fn=recorder, pins=self.pins,
                          use_osm_api=True)
        self.assertEqual(calls, [((), {})])


if __name__ == "__main__":
    unittest.main()
