#!/usr/bin/env python3
"""Vector derivations for the Sedan edge extension (WP1231).

Entry point: stage_vectors(out, superset, wfs, run, ...). The caller supplies the superset
rectangle (EPSG:32631 west/south/east/north), the eight BD TOPO WFS responses keyed by type
name (each with "features" and "pages"), and the bounded process seam run(argv, input_bytes=...).

Stages, in dependency order:
  1. OSM refetch over the superset: Overpass by default, or four OSM API 0.6 quadrant calls with
     use_osm_api=True (shared by the overlay and sidewalk stages). Old r6-g2 elements keep
     precedence by type and id.
  2. Water: non-fictive "Ecoulement naturel" surfaces, clipped to the superset in OGR, levels from
     the pinned calibration by northing band (open-ended bands use the endpoint reach).
  3. Bridges: sedan_bridges_inputs over the expanded roads and water.
  4. Parking and pedestrian overlays: sedan_paved_areas_inputs over the superset, new ortho.
  5. Native roads: native_kml, bridge removal, lot clip, then annotate_roads for widths.
  6. Sidewalks: OSM map.json (fetched here, or preloaded from the shared OSM API merge), then
     sedan_sidewalks_inputs over the final width roads, with the
     module AOI and MAP_RECTANGLE bound to the superset for the stage only.
  7. Textures and the expanded vegetation response.

Every output is written once under a new directory. Frozen inputs are read only. Shapely is not
used; OGR runs only through the run seam, so no test imports GDAL.
"""

from __future__ import annotations

import contextlib
import hashlib
import json
import math
import os
import sys
from pathlib import Path
from xml.etree import ElementTree

_HERE = os.path.dirname(os.path.abspath(__file__))
if _HERE not in sys.path:
    sys.path.insert(0, _HERE)

import sedan_bridges_inputs as bridges  # noqa: E402
import sedan_lot_road_clipping as lots  # noqa: E402
import sedan_native_roads_inputs as native  # noqa: E402
import sedan_paved_areas_inputs as paved  # noqa: E402
import sedan_prepare_inputs as prep  # noqa: E402
import sedan_road_widths_inputs as widths  # noqa: E402
import sedan_sidewalks_inputs as sidewalks  # noqa: E402
import sedan_water_inputs as water  # noqa: E402
from sedan_trees_inputs import to_wgs84  # noqa: E402

# Original AOI as (west, south, east, north), EPSG:32631.
AOI_ORIGINAL = (639841.9969767919, 5506768.178955606, 640941.9969767919, 5507868.178955606)
MAP_EXTENT_INSET_M = 0.01
AREA_TOLERANCE_M2 = 0.5
CONNECTIVITY_GATE_M = 25.0
CRS_UTM = "EPSG:32631"
UTM_EASTING_RANGE = (100000.0, 900000.0)
UTM_NORTHING_RANGE = (1000000.0, 10000000.0)
VERTEX_TOLERANCE_M = 0.01
BIG_M = 1.0e6
BBOX_PAD_DEG = 0.0005
BBOX_STEPS = 32

NATURAL_SURFACE_NATURE = "Ecoulement naturel"
RETENUE_NATURE = "Retenue"
MEUSE_NAME = "la Meuse"
WEIR_CLEABS = "CONSLINE0000000026835668"
MAIN_SURFACE = "SURF_EAU0000000026821990"
NATURAL_SURFACES = water.NATURAL

WFS_SURFACE = "BDTOPO_V3:surface_hydrographique"
WFS_TRON_HYDRO = "BDTOPO_V3:troncon_hydrographique"
WFS_CONSTRUCTION = "BDTOPO_V3:construction_lineaire"
WFS_ROADS = "BDTOPO_V3:troncon_de_route"
WFS_EQUIPEMENT = "BDTOPO_V3:equipement_de_transport"
WFS_ZONE = "BDTOPO_V3:zone_d_activite_ou_d_interet"
WFS_VEGETATION = "BDTOPO_V3:zone_de_vegetation"
WFS_REQUIRED = ("BDTOPO_V3:batiment", WFS_ROADS, WFS_SURFACE, WFS_CONSTRUCTION, WFS_TRON_HYDRO,
                WFS_EQUIPEMENT, WFS_ZONE, WFS_VEGETATION)

REL = {
    "buildings": "prepared/sedan-proof-buildings.kml",
    "roads_raw": "prepared/sedan-proof-roads.kml",  # written by the main preparer (ROADS_RAW_REL)
    "ortho": "prepared/sedan-ortho-32631.tif",
    "water": "prepared/sedan-proof-water.kml",
    "bridges": "prepared/sedan-proof-bridges.kml",
    "native": "intermediate/sedan-native-roads-superset.kml",
    "clipped": "intermediate/sedan-native-roads-clipped-superset.kml",
    "widths_roads": "prepared/sedan-native-roads-widths.kml",
    "widths_sidewalks": "prepared/sedan-native-sidewalks-widths.kml",
    "parking": paved.CLASSES["parking"]["file"],
    "pedestrian": paved.CLASSES["pedestrian"]["file"],
}
DERIVATION = "derivation"
VEGETATION_REL = "derivation/zone_de_vegetation-expanded.json"

# Frozen inputs (read only). Paths are pinned by the r5, r6-g2 and r6-g4 receipts.
PINS = {
    "water_calibration": "/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v1/calibration.json",
    "paved_inputs": "/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/inputs-v3",
    "textures_paved": "/mnt/pit2/panopticon/geo-proof/r6-g4-road-widths-v1/inputs-v2/textures-paved.json",
    "texture_selection": "/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/inputs-v3/texture-selection.json",
    # Read-only reference for the three pinned water bridges; the expanded bridges must reproduce them.
    "original_bridges": "/mnt/pit2/panopticon/geo-proof/r5-g9-meuse-bridges-v1/prepared/sedan-proof-bridges.kml",
    "original_bridges_sha256": "982397facdfd27975edcc78a7527ce0d8296d2662060fa82d038ca4a08260e00",
}
ABOVE_GROUND_NO_WATER = "above-ground-no-water"
KML_NS = "http://www.opengis.net/kml/2.2"
ORIGINAL_SPAN_TOLERANCE_DEG = 1e-9

OGR_ARGV_PREFIX = ["/usr/bin/python3", "-c"]
OGR_CODE = r'''
import json, sys
from osgeo import ogr
payload = json.load(sys.stdin)
def geometry(obj):
    g = ogr.CreateGeometryFromJson(json.dumps(obj))
    if g is None:
        raise SystemExit("invalid geometry")
    return g
def box(w, s, e, n):
    return geometry({"type": "Polygon", "coordinates": [[[w, s], [e, s], [e, n], [w, n], [w, s]]]})
def flatten(g, out):
    if g.GetGeometryName().upper() in ("POLYGON", "TRIANGLE", "CURVEPOLYGON"):
        out.append(g.Clone())
    else:
        for i in range(g.GetGeometryCount()):
            flatten(g.GetGeometryRef(i), out)
    return out
if payload["op"] == "clip":
    sup = box(*payload["superset"])
    aoi = box(*payload["aoi"])
    result = {"parts": [], "sourceAreas": {}}
    for feature in payload["features"]:
        g = geometry(feature["geometry"])
        result["sourceAreas"][feature["cleab"]] = g.GetArea()
        clipped = g.Intersection(sup)
        for band in payload["bands"]:
            piece = clipped.Intersection(box(*band["rect"]))
            if piece.IsEmpty():
                continue
            for index, poly in enumerate(flatten(piece, []), 1):
                if poly.GetArea() <= 0:
                    continue
                min_x, max_x, min_y, max_y = poly.GetEnvelope()
                result["parts"].append({"cleab": feature["cleab"], "reach": band["reach"], "part": index,
                                        "areaM2": poly.GetArea(), "aoiAreaM2": poly.Intersection(aoi).GetArea(),
                                        "minNorthingM": min_y, "maxNorthingM": max_y,
                                        "utmGeometry": json.loads(poly.ExportToJson())})
    json.dump(result, sys.stdout)
elif payload["op"] == "connectivity":
    surfaces = {f["cleab"]: geometry(f["geometry"]) for f in payload["surfaces"]}
    union = None
    for f in payload["centers"]:
        g = geometry(f["geometry"])
        union = g if union is None else union.Union(g)
    if union is None:
        raise SystemExit("no named centerlines")
    main = surfaces[payload["main"]]
    weir = geometry(payload["weir"]["geometry"])
    candidates = []
    pinned = [c for c in payload.get("pinned", []) if c in surfaces]
    for f in payload["surfaces"]:
        g = surfaces[f["cleab"]]
        contact = g.Intersection(main)
        boundary = g.Boundary().Intersection(main.Boundary())
        links = []
        for pid in pinned:
            if pid != f["cleab"]:
                pg = surfaces[pid]
                links.append({"pinnedCleab": pid, "distanceMeters": g.Distance(pg),
                              "sharedAreaM2": g.Intersection(pg).GetArea(),
                              "sharedBoundaryMeters": g.Boundary().Intersection(pg.Boundary()).Length()})
        candidates.append({"cleab": f["cleab"], "minDistanceMeters": g.Distance(union),
                           "sharedAreaM2": contact.GetArea(), "sharedBoundaryMeters": boundary.Length(),
                           "pinnedLinks": links})
    json.dump({"candidates": candidates, "weirDistanceMeters": main.Distance(weir)}, sys.stdout)
else:
    raise SystemExit("unknown op")
'''


# ---------------------------------------------------------------------------
# Helpers: process seam, module binding, files.
# ---------------------------------------------------------------------------


@contextlib.contextmanager
def _bind(module, **values):
    """Sets module globals for the duration of a stage and restores them afterwards."""
    saved = {name: getattr(module, name) for name in values}
    try:
        for name, value in values.items():
            setattr(module, name, value)
        yield module
    finally:
        for name, value in saved.items():
            setattr(module, name, value)


def _check_process(result, label):
    if result.timed_out:
        prep.fail_worker(f"{label} timed out")
    if result.returncode != 0:
        excerpt = (result.stderr or b"").decode("utf-8", "replace")[-500:]
        prep.fail_worker(f"{label} failed (rc {result.returncode}): {excerpt}")


def _ogr(run, payload, label):
    result = run(OGR_ARGV_PREFIX + [OGR_CODE], input_bytes=json.dumps(payload).encode("utf-8"))
    _check_process(result, label)
    return json.loads(result.stdout.decode("utf-8"))


def _read(path):
    with open(path, "rb") as handle:
        return handle.read()


def _read_json(path):
    return json.loads(_read(path).decode("utf-8"))


def _sha(data):
    return hashlib.sha256(data).hexdigest()


def write_new(out, rel, data):
    """Writes one file under out. Refuses to overwrite an existing path."""
    path = os.path.join(out, rel)
    if os.path.lexists(path):
        prep.fail_guard(f"refusing to overwrite {path}")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    prep.write_bytes_atomic(path, data)


def _write_json(out, rel, value):
    write_new(out, rel, (json.dumps(value, indent=2, ensure_ascii=False) + "\n").encode("utf-8"))


def _file_record(out, rel):
    path = os.path.join(out, rel)
    return {"path": rel, "sha256": prep.sha256_file(path), "bytes": os.path.getsize(path)}


OVERPASS_TARGETS = ("derivation/raw/osm-overpass.json", "derivation/raw/osm-overpass.overpassql",
                    "derivation/raw/overpass-receipt.json")
OSM_API_TARGETS = ("derivation/raw/osm-api-overlays.json", "derivation/raw/osm-api-receipt.json")


def _target_rels(use_osm_api=False):
    """Every path this stage set writes. The main preparer's own outputs are not listed here."""
    rels = [REL[key] for key in ("native", "clipped", "widths_roads", "widths_sidewalks", "water",
                                 "bridges", "parking", "pedestrian")]
    rels += [VEGETATION_REL]
    rels += list(OSM_API_TARGETS if use_osm_api else OVERPASS_TARGETS)
    rels += ["derivation/raw/osm-map.json",
             "derivation/raw/osm-map-receipt.json", "derivation/water-receipt.json",
             "derivation/bridge-inventory.json", "derivation/paved-inventory.json",
             "textures-paved.json", "derivation/texture-selection.json",
             "derivation/road-clipping.json", "derivation/road-widths.json",
             "derivation/sidewalk-inventory.json"]
    return rels


def _preflight_targets(out, use_osm_api=False):
    """Refuses before any write when out is not a directory or a target path already exists."""
    if os.path.lexists(out) and not os.path.isdir(out):
        prep.fail_guard(f"output path {out} exists and is not a directory")
    for rel in _target_rels(use_osm_api):
        if os.path.lexists(os.path.join(out, rel)):
            prep.fail_guard(f"refusing to overwrite existing {os.path.join(out, rel)}")


def _check_superset(superset):
    values = [superset.west, superset.south, superset.east, superset.north]
    if not all(isinstance(v, (int, float)) and math.isfinite(v) for v in values):
        prep.fail_state("superset bounds are not finite numbers")
    if not (superset.west < superset.east and superset.south < superset.north):
        prep.fail_state("superset is degenerate")


def _check_wfs(wfs):
    for name in WFS_REQUIRED:
        entry = wfs.get(name) if isinstance(wfs, dict) else None
        if not isinstance(entry, dict) or not isinstance(entry.get("features"), list):
            prep.fail_state(f"WFS response missing for {name}")


def _features(wfs, name):
    return wfs[name]["features"]


def _aoi_tuple(superset):
    return (superset.west, superset.south, superset.east, superset.north)


def map_rectangle(superset):
    """Import map rectangle bound to the superset, inset by the existing 0.01 m."""
    return (superset.west + MAP_EXTENT_INSET_M, superset.south + MAP_EXTENT_INSET_M,
            superset.east - MAP_EXTENT_INSET_M, superset.north - MAP_EXTENT_INSET_M)


def lonlat_bbox(superset, pad=BBOX_PAD_DEG, steps=BBOX_STEPS):
    """WGS84 (west, south, east, north) of the superset with edges densified and a fixed pad."""
    lons, lats = [], []
    for i in range(steps + 1):
        t = i / steps
        x = superset.west + (superset.east - superset.west) * t
        y = superset.south + (superset.north - superset.south) * t
        for easting, northing in ((x, superset.south), (x, superset.north),
                                  (superset.west, y), (superset.east, y)):
            lon, lat = to_wgs84(easting, northing)
            lons.append(lon)
            lats.append(lat)
    return (min(lons) - pad, min(lats) - pad, max(lons) + pad, max(lats) + pad)


def _check_utm_geometry(name, geometry):
    """Fails loudly when a layer read as EPSG:32631 carries lon/lat or other non-UTM values."""
    def walk(node):
        if isinstance(node[0], (int, float)):
            easting, northing = node[0], node[1]
            if not (UTM_EASTING_RANGE[0] <= easting <= UTM_EASTING_RANGE[1]
                    and UTM_NORTHING_RANGE[0] <= northing <= UTM_NORTHING_RANGE[1]):
                prep.fail_state(f"{name} coordinate ({easting}, {northing}) is outside EPSG:32631 "
                                f"ranges; the layer is not UTM as declared")
            return
        for child in node:
            walk(child)

    walk(geometry["coordinates"])


def _utm_layer(wfs, name):
    """Features of a layer declared EPSG:32631. Coordinates pass through unchanged."""
    entry = wfs[name]
    crs = entry.get("crs", CRS_UTM)
    if crs != CRS_UTM:
        prep.fail_state(f"{name} was fetched as {crs}; the vector stages read it as {CRS_UTM} unchanged")
    for feature in entry["features"]:
        _check_utm_geometry(name, feature["geometry"])
    return entry["features"]


# ---------------------------------------------------------------------------
# 1. OSM refetch (Overpass or OSM API) and precedence.
# ---------------------------------------------------------------------------


def overpass_query(superset):
    west, south, east, north = lonlat_bbox(superset)
    return paved.OVERPASS_QUERY.format(bbox=f"{south:.6f},{west:.6f},{north:.6f},{east:.6f}")


def check_map_references(elements):
    """Every way node of a map.json response has a node element in the same response."""
    nodes = {element.get("id") for element in elements if element.get("type") == "node"}
    for element in elements:
        if element.get("type") != "way":
            continue
        missing = [node for node in element.get("nodes", []) if node not in nodes]
        if missing:
            prep.fail_state(f"way {element.get('id')} references nodes absent from the response: {missing[:5]}")


def check_relation_members(elements):
    """Every way member of a relation carries its inline geometry (out body geom)."""
    for element in elements:
        if element.get("type") != "relation":
            continue
        for member in element.get("members") or []:
            if member.get("type") == "way" and not member.get("geometry"):
                prep.fail_state(f"relation {element.get('id')} member way {member.get('ref')} has no geometry")


def merge_overpass_elements(old, new):
    """Old elements keep precedence by (type, id). Relation members stay complete after the merge."""
    def key(element):
        return (element.get("type"), element.get("id"))

    old_by_key = {key(element): element for element in old}
    added, changed = [], []
    for element in new:
        prior = old_by_key.get(key(element))
        if prior is None:
            added.append(element)
        elif json.dumps(prior, sort_keys=True) != json.dumps(element, sort_keys=True):
            changed.append(key(element))
    merged = list(old) + added
    check_relation_members(merged)
    return merged, {"oldElements": len(old), "newElements": len(new), "addedFromNew": len(added),
                    "sameKeyChanged": len(changed), "precedence": "old element kept for shared keys"}


OSM_API_ENDPOINT = "https://api.openstreetmap.org/api/0.6/map.json"
OSM_API_FILTER = ("amenity=parking", "highway=pedestrian", "place=square")


def osm_api_quadrants(superset):
    """Four map calls over the 2x2 split of the lon/lat superset bbox, in south-west, south-east,
    north-west, north-east order."""
    west, south, east, north = lonlat_bbox(superset)
    mid_x, mid_y = (west + east) / 2, (south + north) / 2
    boxes = [(west, south, mid_x, mid_y), (mid_x, south, east, mid_y),
             (west, mid_y, mid_x, north), (mid_x, mid_y, east, north)]
    quadrants = []
    for index, (w, s, e, n) in enumerate(boxes):
        url = sidewalks.OSM_MAP_URL.format(west=f"{w:.6f}", south=f"{s:.6f}", east=f"{e:.6f}", north=f"{n:.6f}")
        quadrants.append({"index": index, "url": url, "bbox": [round(v, 6) for v in (w, s, e, n)]})
    return quadrants


def merge_map_responses(responses):
    """Merges (index, elements) responses by (type, id). Identical duplicates dedupe; conflicting
    duplicates fail instead of choosing one version."""
    by_key, order = {}, []
    requested = duplicates = 0
    for index, elements in responses:
        for element in elements:
            requested += 1
            key = (element.get("type"), element.get("id"))
            canonical = json.dumps(element, sort_keys=True)
            if key in by_key:
                first_index, first_canonical, _ = by_key[key]
                if first_canonical != canonical:
                    prep.fail_state(f"conflicting duplicate {key[0]} {key[1]} in OSM API requests "
                                    f"{first_index} and {index}")
                duplicates += 1
                continue
            by_key[key] = (index, canonical, element)
            order.append(key)
    merged = [by_key[key][2] for key in order]
    return merged, {"requestedElements": requested, "uniqueElements": len(merged),
                    "identicalDuplicates": duplicates, "conflictingDuplicates": 0,
                    "precedence": "identical duplicates deduplicated; conflicting duplicates fail"}


def _osm_point(node):
    if "lat" not in node or "lon" not in node:
        prep.fail_state(f"node {node.get('id')} carries no coordinates in the response")
    return {"lat": node["lat"], "lon": node["lon"]}


def overlay_elements(elements):
    """Tagged candidates in the inline-geometry shape paved.collect_candidates reads.

    Nodes keep their coordinates, ways get geometry from their node ids, and way members of
    relations get geometry from the resolved ways. Missing references fail.
    """
    nodes = {element["id"]: element for element in elements if element.get("type") == "node"}
    ways = {element["id"]: element for element in elements if element.get("type") == "way"}

    def way_geometry(way_id, context):
        way = ways.get(way_id)
        if way is None:
            prep.fail_state(f"{context} references way {way_id} absent from the response")
        points = []
        for node_id in way.get("nodes", []):
            node = nodes.get(node_id)
            if node is None:
                prep.fail_state(f"way {way_id} references node {node_id} absent from the response")
            points.append(_osm_point(node))
        return points

    selected = []
    for element in elements:
        tags = element.get("tags") or {}
        if not any(tags.get(key) == value for key, value in
                   (("amenity", "parking"), ("highway", "pedestrian"), ("place", "square"))):
            continue
        kind, identifier = element.get("type"), element["id"]
        if kind == "node":
            selected.append({"type": "node", "id": identifier, "tags": tags, **_osm_point(element)})
        elif kind == "way":
            selected.append({"type": "way", "id": identifier, "tags": tags,
                             "geometry": way_geometry(identifier, f"way {identifier}")})
        elif kind == "relation":
            members = []
            for member in element.get("members") or []:
                entry = {"type": member.get("type"), "ref": member.get("ref"), "role": member.get("role")}
                if member.get("type") == "way":
                    entry["geometry"] = way_geometry(member.get("ref"), f"relation {identifier} member")
                members.append(entry)
            selected.append({"type": "relation", "id": identifier, "tags": tags, "members": members})
    return selected


def refetch_osm_api(out, superset, fetch_osm_map, old_raw):
    """Four sequential OSM API map calls over the 2x2 grid of the superset's lon/lat bbox.

    Returns (record, bundle). bundle["overlayDocument"] holds the frozen old Overpass elements with
    the new overlay elements merged in (old precedence). bundle["preloaded"] is the merged full map
    for the sidewalk stage, so the sidewalk stage issues no request of its own.
    """
    requests, responses = [], []
    for quadrant in osm_api_quadrants(superset):
        payload, document = fetch_osm_map(quadrant["url"])
        if not isinstance(document, dict) or not isinstance(document.get("elements"), list):
            prep.fail_worker(f"OSM API request {quadrant['index']} returned no elements list")
        elements = document["elements"]
        requests.append({"index": quadrant["index"], "url": quadrant["url"], "bbox": quadrant["bbox"],
                         "sha256": _sha(payload), "bytes": len(payload), "elements": len(elements),
                         "summary": sidewalks.summarize_osm(elements)})
        responses.append((quadrant["index"], elements))

    full, full_merge = merge_map_responses(responses)
    check_map_references(full)
    overlay_new = overlay_elements(full)
    merged_overlay, overlay_merge = merge_overpass_elements(old_raw["overpass"]["elements"], overlay_new)

    overlay_payload = (json.dumps({"elements": overlay_new}, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    full_payload = json.dumps({"elements": full}, ensure_ascii=False).encode("utf-8")
    overlay_counts = {"elements": len(overlay_new),
                      "nodes": sum(1 for e in overlay_new if e["type"] == "node"),
                      "ways": sum(1 for e in overlay_new if e["type"] == "way"),
                      "relations": sum(1 for e in overlay_new if e["type"] == "relation")}
    write_new(out, "derivation/raw/osm-api-overlays.json", overlay_payload)
    west, south, east, north = lonlat_bbox(superset)
    receipt = {"name": "osm-api", "endpoint": OSM_API_ENDPOINT, "grid": "2x2 sequential",
               "bbox": {"west": west, "south": south, "east": east, "north": north},
               "requests": requests, "merge": full_merge,
               "overlays": {"file": "raw/osm-api-overlays.json", "sha256": _sha(overlay_payload),
                            "bytes": len(overlay_payload), "filter": list(OSM_API_FILTER),
                            "counts": overlay_counts, "merge": overlay_merge,
                            "precedence": "frozen r6-g2 Overpass elements keep precedence for shared keys"},
               "sidewalkMap": {"file": "raw/osm-map.json", "sha256": _sha(full_payload),
                               "bytes": len(full_payload), "elements": len(full)}}
    _write_json(out, "derivation/raw/osm-api-receipt.json", receipt)
    record = {"stage": "osm-api-refetch", "endpoint": OSM_API_ENDPOINT, "requests": requests,
              "merge": full_merge, "overlayMerge": overlay_merge,
              "files": [_file_record(out, "derivation/raw/osm-api-overlays.json"),
                        _file_record(out, "derivation/raw/osm-api-receipt.json")],
              "counts": {"requests": len(requests), "elements": len(full), "overlayElements": len(overlay_new)}}
    bundle = {"overlayDocument": {"elements": merged_overlay},
              "preloaded": {"payload": full_payload, "document": {"elements": full},
                            "provenance": {
                                "query": ("four OSM API map calls over the 2x2 grid of the lon/lat superset bbox, "
                                          "merged by (type, id); see derivation/raw/osm-api-receipt.json"),
                                "requests": [{"index": r["index"], "url": r["url"], "sha256": r["sha256"],
                                              "bytes": r["bytes"]} for r in requests]}}}
    return record, bundle


def refetch_overpass(out, superset, fetch, old_raw):
    query = overpass_query(superset)
    endpoint, payload, document = fetch(query)
    if not isinstance(document, dict) or not isinstance(document.get("elements"), list) \
            or "remark" in document:
        prep.fail_worker("Overpass refetch returned no elements list")
    check_relation_members(document["elements"])
    _merged, merge = merge_overpass_elements(old_raw["overpass"]["elements"], document["elements"])
    write_new(out, "derivation/raw/osm-overpass.json", payload)
    write_new(out, "derivation/raw/osm-overpass.overpassql", query.encode("utf-8"))
    receipt = {"name": "osm-overpass", "endpoint": endpoint, "query": query,
               "file": "raw/osm-overpass.json", "sha256": _sha(payload), "bytes": len(payload),
               "elements": len(document["elements"]), "merge": merge,
               "timestampOsmBase": (document.get("osm3s") or {}).get("timestamp_osm_base")}
    _write_json(out, "derivation/raw/overpass-receipt.json", receipt)
    record = {"stage": "osm-overpass-refetch", "endpoint": endpoint, "query": query, "merge": merge,
              "files": [_file_record(out, "derivation/raw/osm-overpass.json"),
                        _file_record(out, "derivation/raw/osm-overpass.overpassql"),
                        _file_record(out, "derivation/raw/overpass-receipt.json")],
              "counts": {"elements": len(document["elements"])}}
    return record, document


def load_old_paved_raw(root):
    """Frozen r6-g2 raw responses, each checked against its receipt hash."""
    receipt = _read_json(os.path.join(root, "raw", "fetch-receipt.json"))
    by_name = {source["name"]: source for source in receipt["sources"]}
    docs = {}
    for name in paved.RAW_NAMES:
        source = by_name.get(name)
        if source is None:
            prep.fail_state(f"frozen fetch receipt is missing {name}")
        raw = _read(os.path.join(root, source["file"]))
        if _sha(raw) != source["sha256"]:
            prep.fail_state(f"frozen raw {source['file']} differs from its receipt hash")
        docs[name] = json.loads(raw.decode("utf-8"))
    return {"equipement": docs["bdtopo-equipement-de-transport"],
            "zone": docs["bdtopo-zone-d-activite-ou-d-interet"],
            "overpass": docs["osm-overpass"]}


def _same_candidate_geometry(a, b):
    if (a.outer is None) != (b.outer is None):
        return False
    if a.outer is None:
        return a.reason == b.reason
    rings_a, rings_b = [a.outer, *a.holes], [b.outer, *b.holes]
    if len(rings_a) != len(rings_b):
        return False
    for ring_a, ring_b in zip(rings_a, rings_b):
        if len(ring_a) != len(ring_b):
            return False
        if any(max(abs(x1 - x2), abs(y1 - y2)) > VERTEX_TOLERANCE_M
               for (x1, y1), (x2, y2) in zip(ring_a, ring_b)):
            return False
    return True


def merge_candidates(old, new):
    """Old candidates keep precedence by id. Same-id geometry changes are recorded, not applied."""
    by_id = {candidate.id: candidate for candidate in old}
    merged = list(old)
    added, changed = [], []
    for candidate in new:
        prior = by_id.get(candidate.id)
        if prior is None:
            merged.append(candidate)
            added.append(candidate.id)
        elif not _same_candidate_geometry(prior, candidate):
            changed.append(candidate.id)
    return merged, {"oldCandidates": len(old), "newCandidates": len(new), "addedIds": sorted(added),
                    "sameIdGeometryChanged": sorted(changed),
                    "precedence": "frozen source geometry kept for shared ids"}


# ---------------------------------------------------------------------------
# 2. Water.
# ---------------------------------------------------------------------------


def select_water_features(features):
    """Non-fictive Ecoulement naturel surfaces. Retenue and fictive placeholders are excluded."""
    selected = []
    counts = {"features": len(features), "excludedRetenue": 0, "fictive": 0, "otherNature": 0}
    for feature in features:
        properties = feature.get("properties", {})
        nature = properties.get("nature")
        if nature == RETENUE_NATURE:
            counts["excludedRetenue"] += 1
        elif nature != NATURAL_SURFACE_NATURE:
            counts["otherNature"] += 1
        elif properties.get("fictif"):
            counts["fictive"] += 1
        else:
            selected.append(feature)
    counts["selected"] = len(selected)
    ids = [feature["properties"]["cleabs"] for feature in selected]
    missing = [cleab for cleab in NATURAL_SURFACES if cleab not in ids]
    if missing:
        prep.fail_state(f"pinned natural surfaces absent from the expanded selection: {missing}")
    if water.EXCLUDED in ids:
        prep.fail_state("excluded Retenue surface entered the selection")
    return selected, counts


def band_rects(superset):
    """Water reach bands as OGR rectangles. The first and last bands are open-ended."""
    rects = []
    for name, lower, upper in water.BANDS:
        south = lower if lower is not None else superset.south - BIG_M
        north = upper if upper is not None else superset.north + BIG_M
        rects.append({"reach": name, "rect": [superset.west - BIG_M, south, superset.east + BIG_M, north]})
    return rects


def _classify_candidate(cleab, measured):
    """Acceptance for one candidate, with the accepting criterion recorded.

    Criteria, in order: the main surface itself; within the gate of the Meuse centrelines; positive
    contact with the main surface; within the gate of, or in positive contact with, a pinned natural
    surface. Links are direct only: an extra accepted through a pinned surface is never a chain
    through another extra.
    """
    direct = measured["minDistanceMeters"] <= CONNECTIVITY_GATE_M
    contact = measured["sharedAreaM2"] > 0 or measured["sharedBoundaryMeters"] > 0
    links = measured.get("pinnedLinks", [])
    linked = [link for link in links
              if link["distanceMeters"] <= CONNECTIVITY_GATE_M
              or link["sharedAreaM2"] > 0 or link["sharedBoundaryMeters"] > 0]
    nearest = min(links, key=lambda link: link["distanceMeters"]) if links else None
    if cleab == MAIN_SURFACE:
        via = "main"
    elif direct:
        via = "meuse-direct"
    elif contact:
        via = "main-contact"
    elif linked:
        via = "pinned-link"
    else:
        via = None
    if cleab in NATURAL_SURFACES:
        via = via or "pinned-mandatory"
    return {"directConnected": direct, "topologicallyConnected": contact,
            "linkedToPinned": bool(linked), "nearestPinned": nearest,
            "acceptedVia": via, "accepted": via is not None}


def measure_connectivity(run, surfaces, centres, weir):
    """Measures every selected surface, then splits them. Pinned surfaces must be connected (fail
    otherwise). Extra surfaces that are disconnected are excluded with recorded evidence."""
    present = {surface["cleab"] for surface in surfaces}
    payload = {"op": "connectivity", "surfaces": surfaces, "centers": centres, "weir": weir,
               "main": MAIN_SURFACE, "pinned": [c for c in NATURAL_SURFACES if c in present]}
    result = _ogr(run, payload, "water connectivity")
    measured = {row["cleab"]: row for row in result["candidates"]}
    absent = [s["cleab"] for s in surfaces if s["cleab"] not in measured]
    if absent:
        prep.fail_state(f"connectivity returned no measurement for {absent}")
    try:
        water.evaluate_connectivity([measured[c] for c in NATURAL_SURFACES if c in measured],
                                    MAIN_SURFACE, CONNECTIVITY_GATE_M)
    except ValueError as error:
        prep.fail_state(f"pinned water surface is not connected to the Meuse: {error}")
    if any(c not in measured for c in NATURAL_SURFACES):
        prep.fail_state(f"pinned water surfaces were not measured: {[c for c in NATURAL_SURFACES if c not in measured]}")
    if result["weirDistanceMeters"] > CONNECTIVITY_GATE_M:
        prep.fail_state(f"weir distance {result['weirDistanceMeters']} m exceeds {CONNECTIVITY_GATE_M} m")
    rows, connected, excluded = [], [], []
    for surface in surfaces:
        cleab = surface["cleab"]
        classified = _classify_candidate(cleab, measured[cleab])
        row = {**measured[cleab], **classified, "pinned": cleab in NATURAL_SURFACES}
        rows.append(row)
        if classified["accepted"]:
            connected.append(cleab)
        else:
            excluded.append({"cleabs": cleab, "minDistanceMeters": measured[cleab]["minDistanceMeters"],
                             "sharedAreaM2": measured[cleab]["sharedAreaM2"],
                             "sharedBoundaryMeters": measured[cleab]["sharedBoundaryMeters"],
                             "nearestPinned": classified["nearestPinned"],
                             "reason": "disconnected-from-meuse"})
    return {"gateMeters": CONNECTIVITY_GATE_M, "mainSurface": MAIN_SURFACE,
            "weirDistanceMeters": result["weirDistanceMeters"], "accepted": True,
            "candidates": rows, "connectedCleabs": connected, "excluded": excluded,
            "counts": {"measured": len(rows), "connected": len(connected),
                       "excludedDisconnected": len(excluded), "pinnedConnected": len(NATURAL_SURFACES),
                       "viaPinnedLink": sum(1 for r in rows if r["acceptedVia"] == "pinned-link")}}


def stage_water(out, superset, wfs, run, pins):
    selected, selection = select_water_features(_utm_layer(wfs, WFS_SURFACE))
    calibration_path = pins["water_calibration"]
    calibration_bytes = _read(calibration_path)
    calibration = json.loads(calibration_bytes.decode("utf-8"))

    centres = water.named_meuse_centerlines({"features": _utm_layer(wfs, WFS_TRON_HYDRO)})
    if not centres:
        prep.fail_state(f"no named {MEUSE_NAME} centrelines in the expanded troncon_hydrographique response")
    weirs = [f for f in _utm_layer(wfs, WFS_CONSTRUCTION) if f["properties"].get("cleabs") == WEIR_CLEABS]
    if len(weirs) != 1:
        prep.fail_state(f"expected exactly one weir construction line {WEIR_CLEABS}, found {len(weirs)}")

    surfaces_utm = [{"cleab": f["properties"]["cleabs"], "geometry": f["geometry"]} for f in selected]
    connectivity = measure_connectivity(
        run, surfaces_utm,
        [{"geometry": f["geometry"]} for f in centres],
        {"geometry": weirs[0]["geometry"]})
    connected_ids = set(connectivity["connectedCleabs"])
    clip_surfaces = [s for s in surfaces_utm if s["cleab"] in connected_ids]
    selection["connected"] = len(clip_surfaces)
    selection["excludedDisconnected"] = len(connectivity["excluded"])

    payload = {"op": "clip", "superset": [superset.west, superset.south, superset.east, superset.north],
               "aoi": list(AOI_ORIGINAL), "bands": band_rects(superset), "features": clip_surfaces}
    clipped = _ogr(run, payload, "water clip")

    parts = []
    for part in clipped["parts"]:
        utm = part["utmGeometry"]
        wgs84 = {"type": "Polygon",
                 # OGR may emit [x, y, z]; the source Z is dropped here and never used as a water level.
                 "coordinates": [[list(to_wgs84(x, y)) for x, y, *_ in ring] for ring in utm["coordinates"]]}
        parts.append({"cleab": part["cleab"], "reach": part["reach"], "part": part["part"],
                      "areaM2": part["areaM2"], "aoiAreaM2": part["aoiAreaM2"],
                      "minNorthingM": part["minNorthingM"], "maxNorthingM": part["maxNorthingM"],
                      "geometry": wgs84})

    pinned = {entry["cleabs"]: entry for entry in calibration["hydroConnectivity"]["aoiClippedAreasAndHoles"]}
    aoi_checks = []
    for cleab in NATURAL_SURFACES:
        if cleab not in pinned:
            prep.fail_state(f"pinned calibration lacks AOI area for {cleab}")
        actual = sum(p["aoiAreaM2"] for p in parts if p["cleab"] == cleab)
        expected = pinned[cleab]["clippedAreaM2"]
        if abs(actual - expected) > AREA_TOLERANCE_M2:
            prep.fail_state(f"AOI area for {cleab} is {actual:.3f} m2, pinned {expected:.3f} m2")
        aoi_checks.append({"cleabs": cleab, "aoiAreaM2": round(actual, 3), "pinnedM2": expected})

    south_limit, north_limit = AOI_ORIGINAL[1], AOI_ORIGINAL[3]
    endpoint = {
        "south": {"reach": "south", "levelMeters": calibration["reaches"]["south"]["median"],
                  "limitNorthingUtm": south_limit,
                  "partsBeyondLimit": sum(1 for p in parts if p["reach"] == "south" and p["minNorthingM"] < south_limit)},
        "north": {"reach": "north", "levelMeters": calibration["reaches"]["north"]["median"],
                  "limitNorthingUtm": north_limit,
                  "partsBeyondLimit": sum(1 for p in parts if p["reach"] == "north" and p["maxNorthingM"] > north_limit)},
    }

    kml, counts = water.make_kml(parts, calibration)
    write_new(out, REL["water"], kml)
    receipt = {
        "calibration": {"path": calibration_path, "sha256": _sha(calibration_bytes)},
        "selection": selection,
        "centrelines": {"name": MEUSE_NAME, "count": len(centres)},
        "weir": {"cleabs": WEIR_CLEABS, "distanceMeters": connectivity["weirDistanceMeters"]},
        "connectivity": connectivity,
        "reachFeatureCounts": counts,
        "aoiChecks": aoi_checks,
        "endpointExtrapolation": endpoint,
        "levelsAre": "provisional LiDAR reach estimates, not survey truth",
        "parts": [{k: v for k, v in p.items() if k != "geometry"} for p in parts],
    }
    _write_json(out, f"{DERIVATION}/water-receipt.json", receipt)
    return {"stage": "water", "files": [_file_record(out, REL["water"]),
                                        _file_record(out, f"{DERIVATION}/water-receipt.json")],
            "counts": {"selected": selection["selected"], "connected": selection["connected"],
                       "excludedDisconnected": selection["excludedDisconnected"],
                       "parts": len(parts), "perReach": counts},
            "excludedDisconnected": connectivity["excluded"],
            "endpointExtrapolation": endpoint, "connectivity": connectivity, "aoiChecks": aoi_checks}


# ---------------------------------------------------------------------------
# 3. Bridges.
# ---------------------------------------------------------------------------


def _kml_spans(data):
    """Placemark id to its complete coordinate tuples (every ordinate, including Z). A repeated id fails."""
    root = ElementTree.fromstring(data)
    spans = {}
    for placemark in root.iter(f"{{{KML_NS}}}Placemark"):
        cleab = placemark.get("id")
        if cleab in spans:
            prep.fail_state(f"bridge id {cleab} appears twice")
        text = placemark.findtext(f".//{{{KML_NS}}}coordinates", default="")
        spans[cleab] = [tuple(float(v) for v in token.split(",")) for token in text.split()]
    return spans


def _same_span(expected, actual):
    """Same point count and dimension at every point, and every ordinate within the tolerance."""
    if len(expected) != len(actual):
        return False
    for point, other in zip(expected, actual):
        if len(point) != len(other):
            return False
        if any(abs(a - b) > ORIGINAL_SPAN_TOLERANCE_DEG for a, b in zip(point, other)):
            return False
    return True


def check_original_bridges(original, selected_kml):
    """Each placemark of the pinned original is present in the expanded bridges with the same span.

    original is (path, sha256). The hash pin fixes the original's content before it is compared.
    """
    path, expected_sha = original
    raw = _read(path)
    if _sha(raw) != expected_sha:
        prep.fail_state(f"original bridges {path} hash differs from the pin")
    originals = _kml_spans(raw)
    if not originals:
        prep.fail_state(f"original bridges {path} holds no placemarks")
    expanded = _kml_spans(selected_kml.encode("utf-8"))
    missing = sorted(cleab for cleab in originals if cleab not in expanded)
    if missing:
        prep.fail_state(f"original bridges absent from the expanded selection: {missing}")
    changed = [cleab for cleab, span in originals.items() if not _same_span(span, expanded[cleab])]
    if changed:
        prep.fail_state(f"original bridge geometry changed in the expanded selection: {sorted(changed)}")
    return {"path": path, "sha256": expected_sha, "ids": sorted(originals), "matched": len(originals)}


def stage_bridges(out, wfs, original=None):
    """Selects the water bridges. Above-ground troncons that cross no water are excluded and receipted.

    original, when given as (path, sha256), is the pinned original bridge KML that every placemark
    must reproduce. Ground-level water crossings and above-ground water crossings with a chord
    beyond the limit still fail through bridges.select.
    """
    # sedan_bridges_inputs.inventory converts lon/lat itself, so troncon_de_route stays EPSG:4326.
    if wfs[WFS_ROADS].get("crs", "EPSG:4326") != "EPSG:4326":
        prep.fail_state(f"{WFS_ROADS} must be fetched as EPSG:4326 for the bridge inventory")
    roads = _features(wfs, WFS_ROADS)
    water_rings = bridges.read_water(Path(os.path.join(out, REL["water"])))
    rows = bridges.inventory({"features": roads}, water_rings)
    no_water = [row for row in rows if row["aboveGround"] and not row["water"]]
    excluded_ids = {row["cleabs"] for row in no_water}
    kept = [row for row in rows if row["cleabs"] not in excluded_ids]
    try:
        selected = bridges.select(kept)
    except ValueError as error:
        prep.fail_state(f"bridge consistency: {error}")
    selected_ids = [row["cleabs"] for row in selected]
    kml = bridges.bridges_kml(selected)
    original_check = check_original_bridges(original, kml) if original is not None else None
    excluded = [{**row, "reason": ABOVE_GROUND_NO_WATER} for row in no_water]
    write_new(out, REL["bridges"], kml.encode("utf-8"))
    _write_json(out, f"{DERIVATION}/bridge-inventory.json", {
        "selection": (f"position_par_rapport_au_sol = 1 and crossing water; chord deviation <= "
                      f"{bridges.MAX_CHORD_DEVIATION_M} m; above-ground troncons crossing no water are "
                      f"excluded with reason {ABOVE_GROUND_NO_WATER} (chord not checked)"),
        "selectedIds": selected_ids,
        "excludedIds": [row["cleabs"] for row in excluded],
        "excluded": excluded,
        "originalCheck": original_check,
        "counts": {"candidates": len(roads), "inventoried": len(rows), "selected": len(selected),
                   "excluded": len(excluded)},
        "troncons": rows})
    return {"stage": "bridges", "selectedIds": selected_ids, "excludedIds": [row["cleabs"] for row in excluded],
            "excluded": excluded, "originalCheck": original_check,
            "files": [_file_record(out, REL["bridges"]), _file_record(out, f"{DERIVATION}/bridge-inventory.json")],
            "counts": {"candidates": len(roads), "inventoried": len(rows), "aboveGround": len(selected),
                       "excluded": len(excluded), "crossingGroundLevel": 0}}


# ---------------------------------------------------------------------------
# 4. Parking and pedestrian overlays, texture copies, vegetation response.
# ---------------------------------------------------------------------------


def stage_overlays(out, superset, wfs, overpass_doc, old_raw, read_ortho_fn, ortho_max_pixels=None):
    """ortho_max_pixels None calls read_ortho_fn(path), as before. A cap is passed as the keyword
    max_pixels and recorded in every overlay receipt as a reader limit."""
    cap = paved.check_max_pixels(ortho_max_pixels)
    ortho_path = os.path.join(out, REL["ortho"])
    if not os.path.isfile(ortho_path):
        prep.fail_state(f"new ortho absent at {REL['ortho']}; the raster stage must run first")
    ortho = read_ortho_fn(ortho_path) if cap is None else read_ortho_fn(ortho_path, max_pixels=cap)
    equipement = {"features": _utm_layer(wfs, WFS_EQUIPEMENT)}
    zone = {"features": _utm_layer(wfs, WFS_ZONE)}
    records, inventories = {}, {}
    ortho_record = {"path": REL["ortho"], "sha256": prep.sha256_file(ortho_path)}
    if cap is not None:
        ortho_record["readerMaxPixels"] = {
            "maxPixels": cap,
            "scope": "Pillow Image.MAX_IMAGE_PIXELS and an explicit pixel check, during open and decode of this file",
            "isSourceProperty": False}
    with _bind(paved, AOI=_aoi_tuple(superset)):
        for cls in ("parking", "pedestrian"):
            old = paved.collect_candidates(cls, old_raw["equipement"], old_raw["zone"], old_raw["overpass"])
            new = paved.collect_candidates(cls, equipement, zone, overpass_doc)
            merged, merge = merge_candidates(old, new)
            evaluated = [paved.evaluate_area(candidate, ortho) for candidate in merged]
            if not any(item.status in ("kept", "clipped") for item in evaluated):
                prep.fail_state(f"class {cls} ended with no kept polygons")
            write_new(out, paved.CLASSES[cls]["file"], paved.polygons_kml(cls, evaluated).encode("utf-8"))
            inventory = paved.inventory_class(cls, evaluated)
            inventories[cls] = inventory
            records[cls] = {"stage": cls, "files": [_file_record(out, paved.CLASSES[cls]["file"])],
                            "counts": inventory["counts"], "merge": merge,
                            "droppedByReason": inventory["droppedByReason"],
                            "keptBySource": inventory["keptBySource"], "ortho": ortho_record,
                            "aoi": list(_aoi_tuple(superset)), "textureSelection": "not reselected"}
    _write_json(out, f"{DERIVATION}/paved-inventory.json", {
        "aoi": list(_aoi_tuple(superset)), "ortho": ortho_record, "classes": inventories})
    records["parking"]["files"].append(_file_record(out, f"{DERIVATION}/paved-inventory.json"))
    return records


TEXTURES_REL = "textures-paved.json"


def stage_textures(out, pins):
    """Copies the pinned texture bindings unchanged. textures-paved.json is the primary output."""
    files, sources = [], []
    for rel, key in ((TEXTURES_REL, "textures_paved"),
                     (f"{DERIVATION}/texture-selection.json", "texture_selection")):
        data = _read(pins[key])
        write_new(out, rel, data)
        files.append(_file_record(out, rel))
        sources.append({"path": pins[key], "sha256": _sha(data)})
    return {"stage": "textures-paved", "files": files, "sources": sources, "reselected": False}


def _superset_coverage(superset):
    """Factual buffer of the supplied superset around the original AOI, from its own bounds."""
    west = AOI_ORIGINAL[0] - superset.west
    south = AOI_ORIGINAL[1] - superset.south
    east = superset.east - AOI_ORIGINAL[2]
    north = superset.north - AOI_ORIGINAL[3]
    return (f"Derived over the supplied superset: the original AOI expanded by {west:.1f} m west, "
            f"{south:.1f} m south, {east:.1f} m east, {north:.1f} m north. ")


IMPORT_CLIP = "The import performs the final clipping to the import extent where applicable."


def _coverage_statements(superset):
    prefix = _superset_coverage(superset)
    return {
        "native-roads-widths": prefix + "Native roads from the superset troncons: bridge troncons and "
                               "excluded natures removed, lot-clipped at the superset parking polygons, "
                               "then width-annotated. " + IMPORT_CLIP,
        "water": prefix + "Non-fictive Ecoulement naturel surfaces clipped to the superset in OGR, "
                 "levels from the pinned reach bands (open-ended bands use the endpoint reach). " + IMPORT_CLIP,
        "bridges": prefix + "Above-ground troncons crossing the superset water surfaces, as straight spans. "
                   + IMPORT_CLIP,
        "parking": prefix + "BD TOPO parking and OSM amenity=parking polygons over the superset, evaluated "
                   "against the superset ortho. " + IMPORT_CLIP,
        "pedestrian": prefix + "BD TOPO and OSM pedestrian squares over the superset, evaluated against the "
                      "superset ortho. " + IMPORT_CLIP,
        "sidewalks": prefix + "Sidewalks derived over the superset and clipped to the superset map rectangle "
                     "(0.01 m inset). " + IMPORT_CLIP,
        "vegetation-expanded": prefix + "Expanded BD TOPO zone_de_vegetation response over the superset, "
                               "assembled from the paged features; no geometric clipping.",
        "textures-paved": "Byte-identical reuse of the pinned textures-paved.json binding; no geometric "
                          "coverage. Geometric coverage is owned by the parking and pedestrian overlay stages.",
    }


def _finalize(out, record, rel, coverage):
    """Binds a stage record to its primary output: path, sha256, bytes and coverage."""
    primary = _file_record(out, rel)
    if rel not in [item["path"] for item in record["files"]]:
        record["files"].insert(0, primary)
    record.update({"path": rel, "sha256": primary["sha256"], "bytes": primary["bytes"],
                   "coverage": coverage})
    return record


def stage_vegetation(out, wfs):
    entry = wfs[WFS_VEGETATION]
    body = {"type": "FeatureCollection", "numberReturned": len(entry["features"]),
            "assembledFromPages": entry.get("pages", []), "features": entry["features"]}
    write_new(out, VEGETATION_REL, (json.dumps(body, ensure_ascii=False, indent=2) + "\n").encode("utf-8"))
    return {"stage": "vegetation", "files": [_file_record(out, VEGETATION_REL)],
            "counts": {"features": len(entry["features"])}}


# ---------------------------------------------------------------------------
# 5. Native roads, lot clip, widths.
# ---------------------------------------------------------------------------


def native_clip_layout(native_text):
    """Rewrites native_kml output into the layout sedan_lot_road_clipping.read_roads accepts.

    The placemark blocks pass through unchanged; only the header and footer are normalised.
    """
    blocks = lots.PLACEMARK.findall(native_text)
    return lots.HEADER + "".join(blocks) + lots.FOOTER


def stage_native_and_widths(out, bridge_ids):
    roads_text = _read(os.path.join(out, REL["roads_raw"])).decode("utf-8")
    native_text, native_records = native.native_kml(roads_text, set(bridge_ids))
    write_new(out, REL["native"], native_text.encode("utf-8"))

    parking_text = _read(os.path.join(out, REL["parking"])).decode("utf-8")
    bridges_text = _read(os.path.join(out, REL["bridges"])).decode("utf-8")
    result = lots.clip_roads(
        lots.read_roads(native_clip_layout(native_text)),
        lots.read_lots(parking_text),
        lots.read_bridge_endpoints(bridges_text),
        named_keeps=paved.NAMED_KEEP_ROADS)
    clipped_text = lots.write_roads(result.roads)
    write_new(out, REL["clipped"], clipped_text.encode("utf-8"))

    widths_text, width_records = widths.annotate_roads(clipped_text)
    write_new(out, REL["widths_roads"], widths_text.encode("utf-8"))

    clip_receipt = lots.receipt_record(
        result,
        roads={"file": REL["roads_raw"], "sha256": _sha(roads_text.encode("utf-8"))},
        parkingLots={"file": REL["parking"], "sha256": _sha(parking_text.encode("utf-8"))},
        bridges={"file": REL["bridges"], "sha256": _sha(bridges_text.encode("utf-8"))})
    clip_receipt["output"] = _file_record(out, REL["clipped"])
    _write_json(out, f"{DERIVATION}/road-clipping.json", clip_receipt)

    counts = widths.counts(width_records)
    native_counts = {}
    for record in native_records:
        key = record["template"] or f"excluded:{record['excluded']}"
        native_counts[key] = native_counts.get(key, 0) + 1
    _write_json(out, f"{DERIVATION}/road-widths.json", {
        "order": ["native_kml (bridge and excluded natures removed, template added)",
                  "lot clip (sedan_lot_road_clipping.clip_roads)",
                  "annotate_roads (roadWidthScale and audit attributes)"],
        "nativeTemplateCounts": dict(sorted(native_counts.items())),
        "clipDecisions": result.totals["byDecision"],
        "counts": counts,
        "troncons": [{k: v for k, v in row.items() if k != "ends"} for row in width_records],
    })
    return {"stage": "native-roads-widths",
            "files": [_file_record(out, REL[key]) for key in ("native", "clipped", "widths_roads")]
            + [_file_record(out, f"{DERIVATION}/road-clipping.json"),
               _file_record(out, f"{DERIVATION}/road-widths.json")],
            "counts": counts, "nativeTemplateCounts": dict(sorted(native_counts.items())),
            "clipDecisions": result.totals["byDecision"]}


# ---------------------------------------------------------------------------
# 6. Sidewalks.
# ---------------------------------------------------------------------------


def stage_sidewalks(out, superset, fetch_osm_map=None, preloaded=None):
    """Writes the sidewalks. preloaded, when given, is {"payload", "document", "provenance"} for the
    merged map; no request is issued then."""
    west, south, east, north = lonlat_bbox(superset)
    if preloaded is None:
        url = sidewalks.OSM_MAP_URL.format(west=f"{west:.6f}", south=f"{south:.6f}",
                                           east=f"{east:.6f}", north=f"{north:.6f}")
        payload, document = fetch_osm_map(url)
        provenance = {"url": url,
                      "query": f"map call bbox {west:.6f},{south:.6f},{east:.6f},{north:.6f} (west,south,east,north)"}
    else:
        payload, document = preloaded["payload"], preloaded["document"]
        provenance = preloaded["provenance"]
    if not isinstance(document, dict) or not isinstance(document.get("elements"), list):
        prep.fail_worker("OSM map response has no elements list")
    elements = document["elements"]
    check_map_references(elements)
    osm_rel = "derivation/raw/osm-map.json"
    write_new(out, osm_rel, payload)
    osm_source = {"name": sidewalks.OSM_SOURCE, "file": "raw/osm-map.json", **provenance,
                  "sha256": _sha(payload), "bytes": len(payload),
                  "oldBytesIdentityClaimed": False, "mergedWithFrozenResponse": False}
    osm_source.update(sidewalks.summarize_osm(elements))
    _write_json(out, "derivation/raw/osm-map-receipt.json", {"sources": [osm_source]})

    tuple_aoi = _aoi_tuple(superset)
    with _bind(sidewalks, AOI=tuple_aoi, MAP_RECTANGLE=map_rectangle(superset)):
        roads = sidewalks.load_roads(Path(os.path.join(out, REL["widths_roads"])))
        buildings = sidewalks.load_polygons(Path(os.path.join(out, REL["buildings"])))
        water_polygons = sidewalks.load_polygons(Path(os.path.join(out, REL["water"])))
        bridge_lines = sidewalks.load_lines(Path(os.path.join(out, REL["bridges"])))
        paved_polygons = (sidewalks.load_polygons(Path(os.path.join(out, REL["parking"])))
                          + sidewalks.load_polygons(Path(os.path.join(out, REL["pedestrian"]))))
        tagged, footways = sidewalks.load_osm(Path(os.path.join(out, osm_rel)))
        ctx = sidewalks.SideContext.build(tagged, footways, buildings)
        blockers = sidewalks.build_blockers(roads, buildings, water_polygons, bridge_lines, paved_polygons)
        records, polylines, total = sidewalks.derive_all(roads, ctx, blockers)
        sidewalks.check_ledger(total)
        items = [{"id": polyline["id"], "points": polyline["points"]} for polyline in polylines]
        sidewalks.validate_emitted(items, sidewalks.build_blockers(
            roads, buildings, water_polygons, bridge_lines, paved_polygons,
            delta=-sidewalks.VALIDATION_DELTA_M))
        for polyline in polylines:
            sidewalks.check_round_trip(polyline["points"])
        kml = sidewalks.sidewalk_kml(polylines).encode("utf-8")
        inventory = {
            "generated": sidewalks.now_iso(),
            "aoi": {"epsg": 32631, "xmin": tuple_aoi[0], "ymin": tuple_aoi[1],
                    "xmax": tuple_aoi[2], "ymax": tuple_aoi[3]},
            "mapRectangle": {"xmin": sidewalks.MAP_RECTANGLE[0], "ymin": sidewalks.MAP_RECTANGLE[1],
                             "xmax": sidewalks.MAP_RECTANGLE[2], "ymax": sidewalks.MAP_RECTANGLE[3]},
            "sources": {
                "osm-map": {"file": osm_rel, "sha256": _sha(payload)},
                "widthRoads": _file_record(out, REL["widths_roads"]),
                "buildings": _file_record(out, REL["buildings"]),
                "water": _file_record(out, REL["water"]),
                "bridges": _file_record(out, REL["bridges"]),
                "parking": _file_record(out, REL["parking"]),
                "pedestrian": _file_record(out, REL["pedestrian"]),
            },
            "rules": sidewalks.rules_record(),
            "counts": sidewalks.rounded(sidewalks.counts_record(records, total, polylines)),
            "roads": sidewalks.rounded(records),
            "polylines": [{"id": polyline["id"], "cleabs": polyline["cleabs"], "side": polyline["side"],
                           "sidewalkSource": polyline["sidewalkSource"], "source": polyline["source"],
                           "lengthMeters": round(polyline["lengthMeters"], sidewalks.ACCOUNTING_DIGITS),
                           "points": [[round(float(x), 4), round(float(y), 4)] for x, y in polyline["points"]]}
                          for polyline in polylines],
        }
    write_new(out, REL["widths_sidewalks"], kml)
    _write_json(out, f"{DERIVATION}/sidewalk-inventory.json", inventory)
    return {"stage": "sidewalks",
            "files": [_file_record(out, REL["widths_sidewalks"]),
                      _file_record(out, f"{DERIVATION}/sidewalk-inventory.json"),
                      _file_record(out, osm_rel)],
            "counts": inventory["counts"], "osmReceipt": osm_source}


# ---------------------------------------------------------------------------
# Entry point.
# ---------------------------------------------------------------------------


def stage_vectors(out, superset, wfs, run, *, fetch_overpass=None, fetch_osm_map=None,
                  read_ortho_fn=None, pins=None, use_osm_api=False, ortho_max_pixels=None):
    """Derives every vector stage under the new directory out.

    Returns {"stages": {name: record}, "auxiliary": {...}}. Each stage record has the primary
    path, its sha256 and bytes, a coverage statement, and the files it wrote.

    Seams: fetch_overpass(query) -> (endpoint, bytes, document); fetch_osm_map(url) -> (bytes,
    document); read_ortho_fn(path) -> paved.Ortho; run(argv, input_bytes=...) for OGR.
    The defaults are the production fetchers and the pinned paths.

    use_osm_api=True replaces the Overpass refetch with four OSM API map calls (see
    refetch_osm_api). That mode makes no Overpass call and shares one merged map between the
    overlay and sidewalk stages.

    ortho_max_pixels None leaves the ortho read unchanged. A positive int is passed to the reader
    as max_pixels (see paved.read_ortho) and recorded in the overlay receipts.
    """
    pins = dict(PINS if pins is None else pins)
    fetch_overpass = fetch_overpass or paved.fetch_overpass
    fetch_osm_map = fetch_osm_map or sidewalks.fetch_osm_map
    read_ortho_fn = read_ortho_fn or paved.read_ortho
    try:
        paved.check_max_pixels(ortho_max_pixels)
    except ValueError as error:
        prep.fail_guard(str(error))
    _check_superset(superset)
    _check_wfs(wfs)
    _preflight_targets(out, use_osm_api)
    for rel in (REL["roads_raw"], REL["buildings"], REL["ortho"]):
        if not os.path.isfile(os.path.join(out, rel)):
            prep.fail_state(f"main preparer output missing: {rel}")

    old_raw = load_old_paved_raw(pins["paved_inputs"])
    if use_osm_api:
        osm_record, osm_bundle = refetch_osm_api(out, superset, fetch_osm_map, old_raw)
        overlay_document = osm_bundle["overlayDocument"]
        sidewalk_preloaded = osm_bundle["preloaded"]
        auxiliary = {"osm-api-refetch": osm_record}
    else:
        overpass_record, overlay_document = refetch_overpass(out, superset, fetch_overpass, old_raw)
        sidewalk_preloaded = None
        auxiliary = {"osm-overpass-refetch": overpass_record}
    water_record = stage_water(out, superset, wfs, run, pins)
    bridge_record = stage_bridges(out, wfs, original=(pins["original_bridges"], pins["original_bridges_sha256"]))
    overlays = stage_overlays(out, superset, wfs, overlay_document, old_raw, read_ortho_fn,
                              ortho_max_pixels=ortho_max_pixels)
    native_record = stage_native_and_widths(out, bridge_record["selectedIds"])
    sidewalk_record = stage_sidewalks(out, superset, fetch_osm_map, preloaded=sidewalk_preloaded)
    textures_record = stage_textures(out, pins)
    vegetation_record = stage_vegetation(out, wfs)
    coverage = _coverage_statements(superset)
    stages = {
        "native-roads-widths": _finalize(out, native_record, REL["widths_roads"], coverage["native-roads-widths"]),
        "water": _finalize(out, water_record, REL["water"], coverage["water"]),
        "bridges": _finalize(out, bridge_record, REL["bridges"], coverage["bridges"]),
        "parking": _finalize(out, overlays["parking"], REL["parking"], coverage["parking"]),
        "pedestrian": _finalize(out, overlays["pedestrian"], REL["pedestrian"], coverage["pedestrian"]),
        "sidewalks": _finalize(out, sidewalk_record, REL["widths_sidewalks"], coverage["sidewalks"]),
        "vegetation-expanded": _finalize(out, vegetation_record, VEGETATION_REL,
                                         coverage["vegetation-expanded"]),
        "textures-paved": _finalize(out, textures_record, TEXTURES_REL, coverage["textures-paved"]),
    }
    return {"stages": stages, "auxiliary": auxiliary}
