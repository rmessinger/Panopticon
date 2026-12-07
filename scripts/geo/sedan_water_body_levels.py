#!/usr/bin/env python3
"""Per-water-body levels, depths, and KML for the Sedan v3 proof (r5-g6).

extract-class9 runs under the LiDAR venv (laspy, no GDAL).
build runs under /usr/bin/python3 (GDAL/OGR, no laspy).
"""

from __future__ import annotations

import argparse
import csv
import datetime as dt
import json
import math
import shutil
import sys
from pathlib import Path
import xml.etree.ElementTree as ET

import numpy as np

import sedan_water_calibrate as cal

V2 = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v2")
VNF_PDF = Path("/home/rmessinger/log/track-r/20261207T022800Z-lidar-shoreline-crosscheck-v1/part-b/"
               "vnf-rpp-liaison-meuse-saone-2017.pdf")
VNF_NAME = "vnf-rpp-liaison-meuse-saone-2017.pdf"
VNF_SHA256 = "3d5b0a5a7c96ddc334fc2af929e46a8292bd470ab9ffe532d82eb55c5e32067f"
VNF_URL = "https://www.vnf.fr/vnf/app/uploads/2019/09/RPPi_12_Liaison_Meuse_Saone_20170907091512.pdf"

ORIGIN_V2 = 149.381
METERS_PER_UNIT = 0.3048
MIN_EVIDENCE_POINTS = 100
NORTH_MIN_NORTHING = 5507500.0
JUNCTION_RADIUS_M = 40.0
MIN_SHARED_BOUNDARY_M = 0.001
DEPTH_M = 2.2
L93_BOX = (839974.454092014, 841076.702241943, 6957065.37541426, 6958167.62355853)

LIDAR = "lidar-class-9"
CONNECTED = "connected-pool"
METHOD_LIDAR = "LiDAR class-9 median inside this water body (IGN_AUTO_V5, acquisition 2024-11-30)"
METHOD_CONNECTED = "Level of the connected main-channel pool it joins; no LiDAR water evidence in this body"
DATUM = "NGF-IGN69"
KML_FIELDS = ("waterLevelMeters", "waterLevelDatum", "waterLevelUncertaintyMeters",
              "waterLevelMethod", "waterLevelEvidence")
KML_NS = "http://www.opengis.net/kml/2.2"
ET.register_namespace("", KML_NS)

DEPTH_SOURCE_ASCII = (
    "VNF, arrete inter-prefectoral du 7 septembre 2017 (reglement particulier de police, "
    "liaison Meuse-Saone), article 5, 'Mouillage des ouvrages ou du chenal' = 2,20 m for "
    "'De 200 m en aval de l'ecluse n58 des Trois Fontaines (PK 7.100) jusqu'en aval de "
    "l'ecluse n19 de Verdun (PK 204.370)', which contains Sedan lock 37 at PK 107.0; "
    f"{VNF_URL} (sha256 {VNF_SHA256}, page 3)")
DEPTH_SOURCE_ACCENTED = (
    "VNF, arrêté inter-préfectoral du 7 septembre 2017 (règlement particulier de police, "
    "liaison Meuse-Saône), article 5, 'Mouillage des ouvrages ou du chenal' = 2,20 m for "
    "'De 200 m en aval de l'écluse n°58 des Trois Fontaines (PK 7.100) jusqu'en aval de "
    "l'écluse n°19 de Verdun (PK 204.370)', which contains Sedan lock 37 at PK 107.0; "
    f"{VNF_URL} (sha256 {VNF_SHA256}, page 3)")

V2_COPIES = ("manifest-water.json", "reach-features.json", "textures-water.json", "raw/water-surfaces.json",
             "raw/gauge-observation.json", "raw/gauge-station.json",
             "prepared/sedan-extent.kml", "prepared/sedan-dem-32631.tif",
             "prepared/sedan-ortho-32631.tif", "prepared/sedan-proof-buildings.kml",
             "prepared/sedan-proof-roads.kml")
V2_TEMPLATES = ("prepared/sedan-proof-water.kml",)
V2_INPUTS = V2_COPIES + V2_TEMPLATES
EXTRACT_CSV = "evidence/class9-utm31n.csv"
EXTRACT_JSON = "evidence/extraction.json"
OUTPUTS = V2_COPIES + ("prepared/sedan-proof-water.kml", "body-levels.json",
                       "water-receipt.json", "source-hashes.json", f"evidence/{VNF_NAME}",
                       "run-log.json", "output-manifest.json")

RULES = [
    "Water body = one clipped trigger part (cleab, reach, part) from reach-features.json.",
    "basis lidar-class-9 when the part holds at least 100 class-9 points inside its polygon: "
    "level = median; uncertainty = max(|p05 - median|, |p95 - median|).",
    "basis connected-pool otherwise. A feature without evidence takes the level of the evidence-bearing "
    "part of another feature sharing the longest boundary (more than 1 mm) with any of its pieces. A piece "
    "of a feature with evidence takes the level of the evidence-bearing part (siblings included) sharing "
    "its longest boundary. Uncertainty is inherited from that part. Fails when no such neighbour exists.",
    "Junction statistics: class-9 points inside the neighbour part within 40 m of the junction piece.",
    "Gauge: north-band lidar parts must agree with Hub'eau B502001001 HIXnJ on 2024-11-30 within 0.05 m. "
    "gaugeResidualMeters = median - gauge absolute for every part with a median.",
    "Depth: 2.2 m for every part.",
    "V3 manifest-water.json is a byte copy of V2 (originMeters 149.381). The package converter lowers the "
    "origin only under --water-source, by expectedShift.shiftGameUnits.",
    "previous.nativeZ = numpy.rint((bandLevel - 149.381) / 0.3048); expectedV3.nativeZ = previous.nativeZ + "
    "shiftGameUnits; storedMeters = (149.381 - shiftGameUnits x 0.3048) + nativeZ x 0.3048.",
]

CARVE_CONTRACT = (
    "The package step lowers lattice samples inside each part polygon to the water plane minus "
    "depthMeters (2.2 m), where the plane is the part's levelMeters as stored at expectedV3 nativeZ on "
    "the origin the converter applies under --water-source (149.381 m minus expectedShift.shiftGameUnits "
    "x 0.3048 m), with 0.3048 m per game unit. The lowering is tapered across a two-cell bank band "
    "at the polygon edge, so each part is carved independently and connected parts carry their neighbour's "
    "plane. Parts with basis connected-pool carry the plane of the evidence-bearing neighbour."
)


def fail(message):
    raise ValueError(message)


def now_iso():
    return dt.datetime.now().astimezone().isoformat()


def r6(value):
    return round(float(value), 6)


def write_json(path, obj):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes((json.dumps(obj, indent=2, ensure_ascii=False) + "\n").encode("utf-8"))


def check_absent(path):
    if Path(path).exists():
        fail(f"refusing existing path: {path}")


def check_outputs(out, rels, force):
    existing = [rel for rel in rels if (Path(out) / rel).exists()]
    if existing and not force:
        fail(f"refusing to overwrite existing outputs (pass --force to replace): {existing}")


def native_z(level, origin=ORIGIN_V2):
    return int(np.rint((level - origin) / METERS_PER_UNIT))


def stored(z, origin=ORIGIN_V2):
    return r6(origin + z * METERS_PER_UNIT)


def shift_for_min_bed(min_bed):
    """Whole-game-unit origin drop, a multiple of 5 units, that lifts the lowest bed to native z >= 0."""
    if min_bed >= 0:
        return 0
    return int(5 * math.ceil(-min_bed / 5))


def summarize_points(values):
    if values.size == 0:
        return None
    if not np.isfinite(values).all():
        fail("non-finite class-9 elevation")
    median = float(np.median(values))
    p05 = float(np.percentile(values, 5))
    p95 = float(np.percentile(values, 95))
    return {"n": int(values.size), "median": r6(median), "p05": r6(p05), "p95": r6(p95)}


def uncertainty(stats):
    return r6(max(abs(stats["p05"] - stats["median"]), abs(stats["p95"] - stats["median"])))


def points_in_ring(xs, ys, ring):
    """Even-odd (crossing-number) test, vectorised over points."""
    inside = np.zeros(xs.shape, dtype=bool)
    x2 = np.roll(ring[:, 0], -1)
    y2 = np.roll(ring[:, 1], -1)
    for ax, ay, bx, by in zip(ring[:, 0], ring[:, 1], x2, y2):
        if ay == by:
            continue
        crosses = (ay > ys) != (by > ys)
        x_cross = ax + (ys - ay) * (bx - ax) / (by - ay)
        inside ^= crosses & (xs < x_cross)
    return inside


def distance_to_ring(xs, ys, ring, inside):
    """Planar distance from points to the ring boundary; 0 for points inside the ring."""
    best = np.full(xs.shape, np.inf)
    x2 = np.roll(ring[:, 0], -1)
    y2 = np.roll(ring[:, 1], -1)
    for ax, ay, bx, by in zip(ring[:, 0], ring[:, 1], x2, y2):
        dx, dy = bx - ax, by - ay
        length2 = dx * dx + dy * dy
        if length2 == 0:
            t = 0.0
        else:
            t = np.clip(((xs - ax) * dx + (ys - ay) * dy) / length2, 0.0, 1.0)
        best = np.minimum(best, np.hypot(xs - (ax + t * dx), ys - (ay + t * dy)))
    return np.where(inside, 0.0, best)


def piece_ring(geometry):
    if geometry.get("type") != "Polygon" or len(geometry["coordinates"]) != 1:
        fail("expected one outer ring without holes")
    ring = [(float(c[0]), float(c[1])) for c in geometry["coordinates"][0]]
    if ring[0] == ring[-1]:
        ring = ring[:-1]
    if len(ring) < 3:
        fail("degenerate piece ring")
    return np.array(ring, dtype=np.float64)


def ogr_polygon(ring):
    from osgeo import ogr
    linear = ogr.Geometry(ogr.wkbLinearRing)
    for x, y in np.vstack([ring, ring[:1]]):
        linear.AddPoint_2D(float(x), float(y))
    poly = ogr.Geometry(ogr.wkbPolygon)
    poly.AddGeometry(linear)
    return poly


def curve_length(geom):
    name = geom.GetGeometryName().upper()
    if "LINESTRING" in name:
        return float(geom.Length())
    if "POINT" in name:
        return 0.0
    return sum(curve_length(geom.GetGeometryRef(i)) for i in range(geom.GetGeometryCount()))


def shared_boundary(a, b):
    """Length and envelope [minx, miny, maxx, maxy] of the shared boundary of two polygons."""
    inter = a.Boundary().Intersection(b.Boundary())
    if inter is None or inter.IsEmpty():
        return 0.0, None
    minx, maxx, miny, maxy = inter.GetEnvelope()
    return curve_length(inter), [float(minx), float(miny), float(maxx), float(maxy)]


def connected_record(scope, junction_piece, neighbour, length, env, xs, ys, zs):
    idx = np.nonzero(neighbour["inside"])[0]
    dist = distance_to_ring(xs[idx], ys[idx], junction_piece["ring"], junction_piece["inside"][idx])
    junction = summarize_points(zs[idx][dist <= JUNCTION_RADIUS_M])
    return {"scope": scope,
            "neighbourFeatureId": neighbour["featureId"],
            "neighbourCleab": neighbour["cleab"],
            "neighbourLevelMeters": neighbour["level"],
            "neighbourLidar": neighbour["lidar"],
            "junctionPieceFeatureId": junction_piece["featureId"],
            "sharedBoundaryMeters": r6(length),
            "sharedBoundaryEnvelopeUtm31n": [round(v, 3) for v in env],
            "junctionRadiusMeters": JUNCTION_RADIUS_M,
            "junctionNeighbourPoints": junction}


def assign_levels(pieces, xs, ys, zs):
    """Resolve a basis and level for every piece. Mutates and returns the piece dicts."""
    for p in pieces:
        p["inside"] = points_in_ring(xs, ys, p["ring"])
        p["lidar"] = summarize_points(zs[p["inside"]])
        p["ogr"] = ogr_polygon(p["ring"])
        p["basis"] = None
        p["connected"] = None
        if p["lidar"] is not None and p["lidar"]["n"] >= MIN_EVIDENCE_POINTS:
            p["basis"] = LIDAR
            p["level"] = p["lidar"]["median"]
            p["unc"] = uncertainty(p["lidar"])
    evidence = [p for p in pieces if p["basis"] == LIDAR]
    cleabs = []
    for p in pieces:
        if p["cleab"] not in cleabs:
            cleabs.append(p["cleab"])
    for cleab in cleabs:
        group = [p for p in pieces if p["cleab"] == cleab]
        pending = [p for p in group if p["basis"] is None]
        if not pending:
            continue
        feature_scope = not any(p["basis"] == LIDAR for p in group)
        if feature_scope:
            candidates = [q for q in evidence if q["cleab"] != cleab]
            best = None
            for piece in pending:
                for q in candidates:
                    length, env = shared_boundary(piece["ogr"], q["ogr"])
                    if length > MIN_SHARED_BOUNDARY_M and (best is None or length > best[0]):
                        best = (length, env, piece, q)
            if best is None:
                fail(f"no evidence-bearing neighbour shares a boundary with {cleab}")
            length, env, junction_piece, neighbour = best
            for piece in group:
                piece_length, _ = shared_boundary(piece["ogr"], neighbour["ogr"])
                record = connected_record("feature", junction_piece, neighbour, length, env, xs, ys, zs)
                record["boundaryToNeighbourMeters"] = {p["featureId"]: r6(shared_boundary(p["ogr"], neighbour["ogr"])[0])
                                                       for p in group}
                piece.update(basis=CONNECTED, level=neighbour["level"], unc=neighbour["unc"],
                             connected=record)
                del piece_length
        else:
            for piece in pending:
                best = None
                for q in evidence:
                    length, env = shared_boundary(piece["ogr"], q["ogr"])
                    if length > MIN_SHARED_BOUNDARY_M and (best is None or length > best[0]):
                        best = (length, env, q)
                if best is None:
                    fail(f"no evidence-bearing neighbour shares a boundary with {piece['featureId']}")
                length, env, neighbour = best
                record = connected_record("piece", piece, neighbour, length, env, xs, ys, zs)
                piece.update(basis=CONNECTED, level=neighbour["level"], unc=neighbour["unc"],
                             connected=record)
    return pieces


def part_row(p):
    connected = p["basis"] == CONNECTED
    return {"featureId": p["featureId"], "cleab": p["cleab"], "reach": p["reach"], "part": p["part"],
            "basis": p["basis"], "levelMeters": r6(p["level"]), "uncertaintyMeters": r6(p["unc"]),
            "method": METHOD_CONNECTED if connected else METHOD_LIDAR,
            "lidar": p["lidar"], "connected": p["connected"] if connected else None}


def make_kml_v3(v2_bytes, rows):
    by_id = {r["featureId"]: r for r in rows}
    root = ET.fromstring(v2_bytes)
    seen = []
    for pm in root.iter(f"{{{KML_NS}}}Placemark"):
        pid = pm.get("id")
        row = by_id.get(pid)
        if row is None:
            fail(f"no computed level for placemark {pid}")
        seen.append(pid)
        ext = pm.find(f"{{{KML_NS}}}ExtendedData")
        if ext is None:
            fail(f"ExtendedData missing for {pid}")
        names = [d.get("name") for d in ext.findall(f"{{{KML_NS}}}Data")]
        if tuple(names) != KML_FIELDS:
            fail(f"unexpected ExtendedData for {pid}: {names}")
        for child in list(ext):
            ext.remove(child)
        values = [("waterLevelMeters", str(row["levelMeters"])),
                  ("waterLevelDatum", DATUM),
                  ("waterLevelUncertaintyMeters", str(row["uncertaintyMeters"])),
                  ("waterLevelMethod", row["method"]),
                  ("waterLevelEvidence", f"body-levels.json#{pid}"),
                  ("waterDepthMeters", str(DEPTH_M)),
                  ("waterDepthSource", DEPTH_SOURCE_ASCII)]
        for name, value in values:
            data = ET.SubElement(ext, f"{{{KML_NS}}}Data", {"name": name})
            ET.SubElement(data, f"{{{KML_NS}}}value").text = value
        for coords in pm.iter(f"{{{KML_NS}}}coordinates"):
            tokens = []
            for token in coords.text.split():
                x, y, _z = token.split(",")
                tokens.append(f"{x},{y},{row['levelMeters']:.3f}")
            coords.text = " ".join(tokens)
    if len(seen) != len(rows) or len(set(seen)) != len(seen):
        fail("placemark set does not match computed parts")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


def kml_check(v2_bytes, v3_bytes, rows):
    by_id = {r["featureId"]: r for r in rows}

    def placemarks(blob):
        out = []
        for pm in ET.fromstring(blob).iter(f"{{{KML_NS}}}Placemark"):
            texts = [c.text for c in pm.iter(f"{{{KML_NS}}}coordinates")]
            out.append((pm.get("id"), texts))
        return out

    old, new = placemarks(v2_bytes), placemarks(v3_bytes)
    if [pid for pid, _ in old] != [pid for pid, _ in new]:
        fail("placemark ids or order differ between V2 and V3 KML")
    z_values = {}
    for (pid, old_texts), (_, new_texts) in zip(old, new):
        if len(old_texts) != len(new_texts):
            fail(f"coordinate element count differs for {pid}")
        for o, n in zip(old_texts, new_texts):
            o_xy = [t.rsplit(",", 1)[0] for t in o.split()]
            n_xy = [t.rsplit(",", 1)[0] for t in n.split()]
            if o_xy != n_xy:
                fail(f"XY coordinate text differs for {pid}")
            z_set = {t.rsplit(",", 1)[1] for t in n.split()}
            if z_set != {f"{by_id[pid]['levelMeters']:.3f}"}:
                fail(f"Z not set to level for {pid}")
        z_values[pid] = by_id[pid]["levelMeters"]
    return {"placemarkCount": len(old), "idsAndOrderIdentical": True, "xyTextIdentical": True,
            "zSetToLevel": True, "zByPlacemark": z_values}


def load_class9(path):
    with open(path, newline="", encoding="utf-8") as f:
        reader = csv.reader(f)
        header = next(reader, None)
        if header != ["easting", "northing", "z"]:
            fail(f"unexpected class-9 CSV header: {header}")
        rows = [(float(a), float(b), float(c)) for a, b, c in reader]
    if not rows:
        fail("class-9 CSV is empty")
    arr = np.array(rows, dtype=np.float64)
    return arr[:, 0].copy(), arr[:, 1].copy(), arr[:, 2].copy(), len(rows)


def load_pieces(payload):
    if payload.get("crs") != "EPSG:32631":
        fail("reach-features.json CRS must be EPSG:32631")
    pieces = []
    for f in payload["features"]:
        pieces.append({"featureId": f"{f['cleab']}/{f['reach']}/{f['part']}", "cleab": f["cleab"],
                       "reach": f["reach"], "part": f["part"], "ring": piece_ring(f["utmGeometry"]),
                       "bandLevelMeters": float(f["waterLevelMeters"])})
    if len({p["featureId"] for p in pieces}) != len(pieces):
        fail("duplicate featureId in reach-features.json")
    return pieces


def verify_v2_inputs():
    listed = json.loads((V2 / "output-manifest.json").read_text(encoding="utf-8"))["files"]
    hashes = {}
    for rel in V2_INPUTS:
        if rel not in listed:
            fail(f"V2 output manifest lacks {rel}")
        if cal.sha(V2 / rel) != listed[rel]:
            fail(f"V2 hash mismatch: {rel}")
        hashes[rel] = listed[rel]
    return hashes


def extract_class9(out):
    out = Path(out)
    check_absent(out)
    import laspy

    manifest = json.loads(cal.MANIFEST.read_text(encoding="utf-8"))
    tiles = []
    for name in cal.TILES:
        entry = manifest.get(name)
        if not entry:
            fail(f"frozen manifest lacks {name}")
        path = cal.FROZEN / entry["rel_path"]
        if not cal.hash_matches(path, entry["sha256"]):
            fail(f"frozen tile hash mismatch: {path}")
        tiles.append({"name": name, "path": str(path), "relPath": entry["rel_path"],
                      "expectedSha256": entry["sha256"], "actualSha256": cal.sha(path)})
    out.mkdir(parents=True)
    try:
        evidence = out / "evidence"
        evidence.mkdir()
        chunks = []
        for tile in tiles:
            with laspy.open(tile["path"]) as reader:
                tile["zScale"] = float(reader.header.scales[2])
                tile["pointCount"] = int(reader.header.point_count)
            tile["class9InBox"] = 0
            tile["class9InAoi"] = 0
            for xs, ys, zs in cal.tile_points(tile["path"], np, laspy):
                tile["class9InBox"] += len(xs)
                pts = cal.transform_points(xs, ys)
                if len(pts) != len(xs):
                    fail("cs2cs returned a different point count")
                e = np.array([p[0] for p in pts], dtype=np.float64)
                n = np.array([p[1] for p in pts], dtype=np.float64)
                keep = ((e >= cal.AOI[0]) & (e <= cal.AOI[1]) &
                        (n >= cal.AOI[2]) & (n <= cal.AOI[3]))
                tile["class9InAoi"] += int(keep.sum())
                if keep.any():
                    chunks.append((e[keep], n[keep], zs[keep]))
        if not chunks:
            fail("no class-9 points inside the AOI")
        e_all = np.concatenate([c[0] for c in chunks])
        n_all = np.concatenate([c[1] for c in chunks])
        z_all = np.concatenate([c[2] for c in chunks])
        order = np.lexsort((z_all, n_all, e_all))
        lines = ["easting,northing,z"]
        lines += [f"{a:.4f},{b:.4f},{c:.2f}" for a, b, c in zip(e_all[order], n_all[order], z_all[order])]
        csv_path = out / EXTRACT_CSV
        csv_path.write_bytes(("\n".join(lines) + "\n").encode("utf-8"))
        extraction = {
            "createdAt": now_iso(),
            "tiles": tiles,
            "class": 9,
            "box": {"aoiUtm31n": list(cal.AOI), "l93BoxFromTilePoints": list(L93_BOX)},
            "csv": {"path": EXTRACT_CSV, "sha256": cal.sha(csv_path), "rows": len(lines) - 1,
                    "columns": ["easting", "northing", "z"], "format": "%.4f,%.4f,%.2f",
                    "sort": "easting, northing, z"},
            "tools": {"python": sys.version.split()[0], "laspy": laspy.__version__,
                      "numpy": np.__version__,
                      "transform": "/usr/bin/cs2cs -f %.6f EPSG:2154 EPSG:32631"},
        }
        write_json(out / EXTRACT_JSON, extraction)
        print(f"class-9 points in AOI: {len(lines) - 1}")
        for tile in tiles:
            print(f"{tile['name']}: in box={tile['class9InBox']} in AOI={tile['class9InAoi']}")
    except Exception:
        shutil.rmtree(out, ignore_errors=True)
        raise


def build(out, force=False):
    import osgeo

    started = now_iso()
    out = Path(out)
    csv_path = out / EXTRACT_CSV
    extraction_path = out / EXTRACT_JSON
    if not csv_path.is_file() or not extraction_path.is_file():
        fail(f"missing extraction evidence under {out}; run extract-class9 first")
    check_outputs(out, OUTPUTS, force)
    extraction = json.loads(extraction_path.read_text(encoding="utf-8"))
    if cal.sha(csv_path) != extraction["csv"]["sha256"]:
        fail("class-9 CSV does not match extraction.json")
    v2_hashes = verify_v2_inputs()
    if cal.sha(VNF_PDF) != VNF_SHA256:
        fail("VNF PDF hash mismatch")

    gauge = cal.gauge_measurement((V2 / "raw/gauge-station.json").read_bytes(),
                                  (V2 / "raw/gauge-observation.json").read_bytes())
    xs, ys, zs, csv_rows = load_class9(csv_path)
    if csv_rows != extraction["csv"]["rows"]:
        fail("class-9 CSV row count does not match extraction.json")
    pieces = assign_levels(load_pieces(json.loads((V2 / "reach-features.json").read_bytes())), xs, ys, zs)

    north = [p for p in pieces if p["reach"] == "north" and p["basis"] == LIDAR]
    if not north:
        fail("no north-band lidar part for the gauge cross-check")
    for p in north:
        cal.require_gauge_agreement(p["lidar"]["median"], gauge["absolute_m"])

    if json.loads((V2 / "manifest-water.json").read_bytes())["verticalPolicy"]["originMeters"] != ORIGIN_V2:
        fail("V2 manifest origin is not 149.381")

    rows = [part_row(p) for p in pieces]
    depth_units = DEPTH_M / METERS_PER_UNIT
    native_old = [native_z(row["levelMeters"], ORIGIN_V2) for row in rows]
    min_bed = min(z - depth_units for z in native_old)
    shift = shift_for_min_bed(min_bed)
    expected_shift = {
        "basis": "expected; the converter applies the shift only under --water-source and records the actual value",
        "depthMeters": DEPTH_M,
        "depthUnits": depth_units,
        "originOldMeters": ORIGIN_V2,
        "minBedUnits": r6(min_bed),
        "shiftGameUnits": shift,
        "shiftMeters": r6(shift * METERS_PER_UNIT),
        "newOriginMeters": r6(ORIGIN_V2 - shift * METERS_PER_UNIT),
        "formula": "shiftGameUnits = 0 if minBed >= 0 else 5 * ceil(-minBed / 5); "
                   "minBed = min over parts of (previous.nativeZ - depthUnits)",
    }
    body_parts = []
    for p, row, z_old in zip(pieces, rows, native_old):
        residual = r6(p["lidar"]["median"] - gauge["absolute_m"]) if p["lidar"] else None
        z_new = z_old + shift
        body_parts.append({
            "featureId": row["featureId"], "cleab": row["cleab"], "reach": row["reach"],
            "part": row["part"], "basis": row["basis"], "levelMeters": row["levelMeters"],
            "uncertaintyMeters": row["uncertaintyMeters"], "method": row["method"],
            "lidar": row["lidar"], "connected": row["connected"],
            "depthMeters": DEPTH_M, "depthSource": DEPTH_SOURCE_ASCII,
            "gaugeResidualMeters": residual,
            "previous": {"bandLevelMeters": r6(p["bandLevelMeters"]),
                         "nativeZ": z_old,
                         "storedMeters": stored(z_old, ORIGIN_V2)},
            "expectedV3": {"basis": expected_shift["basis"],
                           "nativeZ": z_new,
                           "storedMeters": r6((ORIGIN_V2 - shift * METERS_PER_UNIT) + z_new * METERS_PER_UNIT)},
        })

    v2_kml = (V2 / "prepared/sedan-proof-water.kml").read_bytes()
    v3_kml = make_kml_v3(v2_kml, rows)
    kml_result = kml_check(v2_kml, v3_kml, rows)

    counts = {}
    for row in rows:
        counts[row["basis"]] = counts.get(row["basis"], 0) + 1
    body = {
        "schema": "r5-g6-body-levels-v3",
        "crs": "EPSG:32631",
        "verticalDatum": "IGN69",
        "minEvidencePoints": MIN_EVIDENCE_POINTS,
        "expectedShift": expected_shift,
        "rules": RULES,
        "depth": {"meters": DEPTH_M, "source": DEPTH_SOURCE_ASCII},
        "parts": body_parts,
    }
    receipt = {
        "proof": "r5-g6-meuse-water-v3",
        "summary": {"partCount": len(rows), "countsByBasis": dict(sorted(counts.items())),
                    "class9Csv": {"path": EXTRACT_CSV, "sha256": extraction["csv"]["sha256"],
                                  "rows": csv_rows}},
        "parts": [{"featureId": b["featureId"], "basis": b["basis"],
                   "lidarN": b["lidar"]["n"] if b["lidar"] else 0,
                   "levelMeters": b["levelMeters"],
                   "previousNativeZ": b["previous"]["nativeZ"],
                   "expectedNativeZ": b["expectedV3"]["nativeZ"],
                   "storedMetersV3": b["expectedV3"]["storedMeters"]} for b in body_parts],
        "originShift": {
            "manifest": "manifest-water.json is a byte copy of V2; originMeters stays 149.381 in V3",
            "effect": "the package converter applies the shift only under --water-source and records the actual value",
            "expectedShiftGameUnits": expected_shift["shiftGameUnits"],
            "expectedNewOriginMeters": expected_shift["newOriginMeters"],
            "formula": expected_shift["formula"],
        },
        "carveContract": CARVE_CONTRACT,
        "depth": {"meters": DEPTH_M, "sourceAccented": DEPTH_SOURCE_ACCENTED,
                  "sourceAsciiForKml": DEPTH_SOURCE_ASCII, "evidence": f"evidence/{VNF_NAME}",
                  "sha256": VNF_SHA256, "url": VNF_URL, "page": 3},
        "gaugeCheck": {"station": "B502001001", "parameter": "HIXnJ", "date": "2024-11-30",
                       "zeroMeters": gauge["zero_m"], "levelMm": gauge["level_mm"],
                       "absoluteMeters": r6(gauge["absolute_m"]), "toleranceMeters": 0.05,
                       "northResidualsMeters": {b["featureId"]: b["gaugeResidualMeters"]
                                                for b in body_parts if b["reach"] == "north"}},
        "connectivity": {"connectedParts": [{"featureId": b["featureId"], "justification": b["connected"]}
                                            for b in body_parts if b["basis"] == CONNECTED]},
        "kmlCheck": kml_result,
        "reachFeaturesNote": "reach-features.json is copied verbatim from V2 and still carries V2 band "
                             "levels and V1 evidence paths; body-levels.json is authoritative for V3.",
        "levelInterpretation": "Provisional per-body estimates from class-9 LiDAR, not survey truth.",
    }

    for rel in V2_COPIES:
        dst = out / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(V2 / rel, dst)
        if cal.sha(dst) != v2_hashes[rel]:
            fail(f"copy hash mismatch: {rel}")
    (out / "prepared").mkdir(parents=True, exist_ok=True)
    (out / "prepared/sedan-proof-water.kml").write_bytes(v3_kml)
    write_json(out / "body-levels.json", body)
    write_json(out / "water-receipt.json", receipt)
    pdf_dst = out / "evidence" / VNF_NAME
    shutil.copyfile(VNF_PDF, pdf_dst)
    if cal.sha(pdf_dst) != VNF_SHA256:
        fail("copied VNF PDF hash mismatch")

    source_hashes = {
        "v2": {rel: {"path": str(V2 / rel), "sha256": v2_hashes[rel]} for rel in V2_INPUTS},
        "frozenTiles": {t["name"]: {"relPath": t["relPath"], "sha256": t["expectedSha256"]}
                        for t in extraction["tiles"]},
        "class9Csv": extraction["csv"],
        "extractionJson": {"path": EXTRACT_JSON, "sha256": cal.sha(extraction_path)},
        "vnfPdf": {"path": str(VNF_PDF), "sha256": VNF_SHA256, "copy": f"evidence/{VNF_NAME}"},
    }
    write_json(out / "source-hashes.json", source_hashes)
    write_json(out / "run-log.json", {
        "command": "build", "force": force, "startedAt": started, "finishedAt": now_iso(),
        "python": sys.version.split()[0], "numpy": np.__version__, "gdal": osgeo.__version__,
        "cs2cs": "/usr/bin/cs2cs"})
    files = {str(p.relative_to(out)): cal.sha(p) for p in sorted(out.rglob("*"))
             if p.is_file() and p.name != "output-manifest.json"}
    write_json(out / "output-manifest.json", {"files": files, "manifestExcludesItself": True})

    print(f"gauge absolute={gauge['absolute_m']:.3f} m")
    for b in body_parts:
        n = b["lidar"]["n"] if b["lidar"] else 0
        print(f"{b['featureId']} basis={b['basis']} n={n} level={b['levelMeters']} "
              f"prevZ={b['previous']['nativeZ']} newZ={b['expectedV3']['nativeZ']} "
              f"stored={b['expectedV3']['storedMeters']}")
    print(f"counts: {dict(sorted(counts.items()))}")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    extract = sub.add_parser("extract-class9")
    extract.add_argument("--out", required=True)
    build_parser = sub.add_parser("build")
    build_parser.add_argument("--out", required=True)
    build_parser.add_argument("--force", action="store_true")
    args = parser.parse_args(argv)
    try:
        if args.command == "extract-class9":
            extract_class9(args.out)
        else:
            build(args.out, force=args.force)
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
