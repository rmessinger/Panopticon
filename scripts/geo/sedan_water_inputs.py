#!/usr/bin/env python3
"""Build deterministic, pinned derived water inputs for the Sedan proof."""

from __future__ import annotations

import argparse
import copy
import datetime as dt
import hashlib
import json
import shutil
import sys
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

V1 = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v1")
OUT_DEFAULT = Path("/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v2")
EVIDENCE = Path("/home/rmessinger/log/track-r/20261205T0316Z-sedan-r5-buildings-roads-evidence")
AOI = (639841.9969767919, 640941.9969767919, 5506768.178955606, 5507868.178955606)
BANDS = (("south", None, 5506925), ("weir", 5506925, 5507050),
         ("central", 5507050, 5507325), ("lower", 5507325, 5507500),
         ("north", 5507500, None))
NATURAL = ("SURF_EAU0000000026821991", "SURF_EAU0000000026821831",
           "SURF_EAU0000000026821990", "SURF_EAU0000000026821985")
EXCLUDED = "SURF_EAU0000002007232431"
NS = "http://www.opengis.net/kml/2.2"
ET.register_namespace("", NS)


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def verify_hash(path, expected):
    if sha(path) != expected:
        raise ValueError(f"hash mismatch: {path}")


def check_root(root):
    if Path(root).exists():
        raise ValueError(f"refusing existing output root: {root}")


def named_meuse_centerlines(payload):
    features = payload.get("features", [])
    if not features:
        return []
    required = "cpx_toponyme_de_cours_d_eau"
    if required not in features[0].get("properties", {}):
        raise ValueError(f"centerline property missing: {sorted(features[0].get('properties', {}))}")
    return [f for f in features
            if f.get("properties", {}).get(required) == "la Meuse"]


def enforce_connectivity_gate(measured, gate=25.0):
    over = [x for x in measured if x["minDistanceMeters"] > gate]
    if over:
        raise ValueError(f"centerline distance gate {gate} m exceeded: {over}")


def evaluate_connectivity(candidates, main_cleab, gate=25.0):
    main = next(x for x in candidates if x["cleab"] == main_cleab)
    if main["minDistanceMeters"] > gate:
        raise ValueError(f"topological alternative requires directly connected main surface: {main}")
    results = []
    failures = []
    for candidate in candidates:
        direct = candidate["minDistanceMeters"] <= gate
        contact = candidate["sharedAreaM2"] > 0 or candidate["sharedBoundaryMeters"] > 0
        accepted = direct or candidate["cleab"] == main_cleab or contact
        results.append({**candidate, "directConnected": direct, "topologicallyConnected": contact,
                        "accepted": accepted})
        if not accepted:
            failures.append(candidate)
    if failures:
        raise ValueError(f"no direct or positive topological contact within selected water surfaces: {failures}")
    return {"accepted": True, "gateMeters": gate, "mainSurface": main_cleab, "candidates": results}


def validate_area_sums(parts, expected, tolerance=0.01):
    for cleab, area in expected.items():
        actual = sum(p["areaM2"] for p in parts if p["cleab"] == cleab)
        if abs(actual - area) > tolerance:
            raise ValueError(f"AOI area mismatch for {cleab}: {actual} vs {area}")


def validate_reach_sums(parts, expected_total, expected_counts, tolerance=0.01):
    missing = [name for name, count in expected_counts.items()
               if sum(p["reach"] == name for p in parts) < count]
    if missing:
        raise ValueError(f"reach features missing: {missing}")
    total = sum(p["areaM2"] for p in parts)
    if abs(total - expected_total) > tolerance:
        raise ValueError(f"reach area total mismatch: {total} vs {expected_total}")


def add_water_manifest(base):
    manifest = copy.deepcopy(base)
    manifest["sources"].append({"id":"sedan-proof-water","kind":"kml","path":"prepared/sedan-proof-water.kml",
        "role":"vector","label":"Derived Sedan water surfaces from pinned BD TOPO and provisional LiDAR reach medians",
        "attribution":"IGN, Licence Ouverte 2.0"})
    manifest["featureMappings"].append({"sourceId":"sedan-proof-water","layerName":"water","geometry":"polygon","target":"water"})
    return manifest


def centerline_url():
    params = [("service", "WFS"), ("version", "2.0.0"), ("request", "GetFeature"),
              ("typeNames", "BDTOPO_V3:troncon_hydrographique"), ("srsName", "EPSG:32631"),
              ("bbox", "639800,5506700,641000,5507950,EPSG:32631"),
              ("count", "100"), ("outputFormat", "application/json")]
    return "https://data.geopf.fr/wfs/ows?" + urllib.parse.urlencode(params)


def fetch_centerlines():
    url = centerline_url()
    req = urllib.request.Request(url, headers={"User-Agent": "Panopticon-Sedan-water-inputs/1.0"})
    with urllib.request.urlopen(req, timeout=180) as response:
        payload = response.read()
    return url, dt.datetime.now().astimezone().isoformat(), payload


def load_centerlines(pinned_path=None, retrieved_at=None):
    if pinned_path is None:
        return fetch_centerlines()
    return centerline_url(), retrieved_at, Path(pinned_path).read_bytes()


def clip_geojson(features, calibration):
    """Clip in UTM, measure there, then serialize both UTM and WGS84 geometry."""
    code = r'''
import json,sys
from osgeo import ogr,osr
p=json.load(sys.stdin); out=[]
clip=ogr.CreateGeometryFromJson(json.dumps({"type":"Polygon","coordinates":[[[639841.9969767919,5506768.178955606],[640941.9969767919,5506768.178955606],[640941.9969767919,5507868.178955606],[639841.9969767919,5507868.178955606],[639841.9969767919,5506768.178955606]]]}))
for f in p:
 g=ogr.CreateGeometryFromJson(json.dumps(f["geometry"])); cid=f["properties"]["cleabs"]
 for name,lo,hi in (("south",None,5506925),("weir",5506925,5507050),("central",5507050,5507325),("lower",5507325,5507500),("north",5507500,None)):
  band=ogr.CreateGeometryFromJson(json.dumps({"type":"Polygon","coordinates":[[[639000,lo or 5506768],[642000,lo or 5506768],[642000,hi or 5507868],[639000,hi or 5507868],[639000,lo or 5506768]]]}))
  g2=g.Intersection(clip).Intersection(band)
  if g2.IsEmpty(): continue
  parts=[]
  def walk(x):
   if x.GetGeometryName().upper() in ("POLYGON","TRIANGLE"): parts.append(x.Clone())
   else:
    for i in range(x.GetGeometryCount()): walk(x.GetGeometryRef(i))
  walk(g2)
  for i,q in enumerate(parts):
   area=q.GetArea()
   utm=json.loads(q.ExportToJson())
   dst=osr.SpatialReference(); dst.ImportFromEPSG(4326); src=osr.SpatialReference(); src.ImportFromEPSG(32631)
   tr=osr.CoordinateTransformation(src,dst); wgs=q.Clone(); wgs.Transform(tr)
   out.append({"cleab":cid,"reach":name,"part":i+1,"areaM2":area,"utmGeometry":utm,"geometry":json.loads(wgs.ExportToJson())})
print(json.dumps(out))
'''
    import subprocess
    result = subprocess.run(["/usr/bin/python3", "-c", code],
        input=json.dumps(features), text=True, capture_output=True, check=True)
    return json.loads(result.stdout)


def connectivity_distances(surfaces, lines, centerlines, gate=25.0):
    """Measure planar UTM distances from source polygons to pinned line geometry."""
    code = r'''
import json,sys
from osgeo import ogr
p=json.load(sys.stdin); surfaces=p["surfaces"]; lines=p["lines"]; centers=p["centers"]
def geom(f):
 g=ogr.CreateGeometryFromJson(json.dumps(f["geometry"]))
 if g is None: raise ValueError("invalid geometry")
 return g
union=None; surface_geoms={}
main="SURF_EAU0000000026821990"
for f in surfaces: surface_geoms[f["properties"]["cleabs"]]=geom(f)
for f in centers:
 g=geom(f); union=g if union is None else union.Union(g)
if union is None: raise ValueError("no named Meuse centerlines")
weir=[f for f in lines if f.get("properties",{}).get("cleabs")=="CONSLINE0000000026835668"]
if len(weir)!=1: raise ValueError("expected exactly one weir construction line")
wg=geom(weir[0]); out=[]
for f in surfaces:
 g=surface_geoms[f["properties"]["cleabs"]]
 contact=g.Intersection(surface_geoms[main])
 boundary=g.Boundary().Intersection(surface_geoms[main].Boundary())
 out.append({"cleab":f["properties"]["cleabs"],"minDistanceMeters":g.Distance(union),
             "sharedAreaM2":contact.GetArea(),"sharedBoundaryMeters":boundary.Length()})
print(json.dumps({"candidates":out,"weirDistanceMeters":geom(surfaces[2]).Distance(wg)}))
'''
    import subprocess
    result = subprocess.run(["/usr/bin/python3", "-c", code],
        input=json.dumps({"surfaces":surfaces,"lines":lines,"centers":centerlines}),
        text=True, capture_output=True, check=True)
    measured = json.loads(result.stdout)
    measured["maxDistanceMeters"] = gate
    measured["topologicalDecision"] = evaluate_connectivity(measured["candidates"], "SURF_EAU0000000026821990", gate)
    measured["candidates"] = measured["topologicalDecision"]["candidates"]
    if measured["weirDistanceMeters"] > gate:
        raise ValueError(f"weir distance gate {gate} m exceeded: {measured['weirDistanceMeters']}")
    return measured


def make_kml(parts, calibration):
    root = ET.Element(f"{{{NS}}}kml")
    doc = ET.SubElement(root, f"{{{NS}}}Document", {"id":"sedan-proof-water"})
    folder = ET.SubElement(doc, f"{{{NS}}}Folder")
    ET.SubElement(folder, f"{{{NS}}}name").text = "water"
    counts = {}
    levels = calibration["reaches"]
    for p in parts:
        name = p["reach"]; level = levels[name]["median"]
        unc = max(abs(levels[name]["residual"][k]) for k in ("p05", "p95"))
        geom = p["geometry"]
        pm = ET.SubElement(folder, f"{{{NS}}}Placemark", {"id": f'{p["cleab"]}/{name}/{p["part"]}'})
        ET.SubElement(pm, f"{{{NS}}}name").text = pm.attrib["id"]
        ext = ET.SubElement(pm, f"{{{NS}}}ExtendedData")
        props = {"waterLevelMeters": level, "waterLevelDatum": "NGF-IGN69",
                 "waterLevelUncertaintyMeters": unc,
                 "waterLevelMethod": "Provisional class-9 LiDAR reach-median estimate; acquisition 2024-11-30; not survey truth",
                 "waterLevelEvidence": f"/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v1/calibration.json#reaches.{name}"}
        for k, v in props.items():
            d = ET.SubElement(ext, f"{{{NS}}}Data", {"name": k})
            ET.SubElement(d, f"{{{NS}}}value").text = str(v)
        pol = ET.SubElement(pm, f"{{{NS}}}Polygon")
        polygon = geom["coordinates"] if geom["type"] == "Polygon" else geom["coordinates"][0]
        for ri, ring in enumerate(polygon):
            tag = "outerBoundaryIs" if ri == 0 else "innerBoundaryIs"
            b = ET.SubElement(pol, f"{{{NS}}}{tag}")
            lr = ET.SubElement(b, f"{{{NS}}}LinearRing")
            coords = [f"{x:.9f},{y:.9f},{level:.3f}" for x, y, *_ in ring]
            if coords[0] != coords[-1]: coords.append(coords[0])
            ET.SubElement(lr, f"{{{NS}}}coordinates").text = " ".join(coords)
        counts[name] = counts.get(name, 0) + 1
    return ET.tostring(root, encoding="utf-8", xml_declaration=True), counts


def build(out, pinned_centerlines=None, pinned_centerlines_retrieved_at=None):
    out = Path(out); check_root(out)
    cal = json.loads((V1 / "calibration.json").read_text())
    sources = json.loads((V1 / "sources.json").read_text())
    out.mkdir(parents=True)
    try:
        rawdir = out / "raw"; rawdir.mkdir()
        inventory = {}
        for label, entry in sources["sources"].items():
            src = V1 / entry["file"]; verify_hash(src, entry["sha256"])
            dst = rawdir / src.name; shutil.copyfile(src, dst)
            inventory[str(dst.relative_to(out))] = {"sha256": sha(dst), "url": entry["url"],
                "retrievedAt":entry["retrievedAt"],"licence":sources["licence"]}
        center_url, center_retrieved, center_raw = load_centerlines(
            pinned_centerlines, pinned_centerlines_retrieved_at)
        center_path = rawdir / "hydro-centerlines.json"
        center_path.write_bytes(center_raw)
        center_payload = json.loads(center_raw)
        centers = named_meuse_centerlines(center_payload)
        if len(center_payload.get("features", [])) != 9 or len(centers) != 4:
            keys = sorted(center_payload["features"][0].get("properties", {})) if center_payload.get("features") else []
            raise ValueError(f"unexpected hydro-centerline payload: {len(center_payload.get('features', []))} features, {len(centers)} La Meuse; property keys={keys}")
        inventory[str(center_path.relative_to(out))] = {
            "sha256": sha(center_path), "url": center_url, "retrievedAt": center_retrieved}
        water = json.loads((rawdir / "water-surfaces.json").read_text())
        byid = {f.get("properties", {}).get("cleabs"): f for f in water["features"]}
        if any(x not in byid for x in NATURAL) or EXCLUDED not in byid:
            raise ValueError("pinned hydro candidates incomplete")
        selected = [byid[x] for x in NATURAL]
        line_payload = json.loads((rawdir / "water-lines.json").read_text())
        connectivity = connectivity_distances(selected, line_payload["features"], centers)
        for item in connectivity["candidates"]:
            print(f'{item["cleab"]}: direct={item["minDistanceMeters"]:.3f} m '
                  f'sharedBoundary={item["sharedBoundaryMeters"]:.3f} m '
                  f'sharedArea={item["sharedAreaM2"]:.3f} m2 '
                  f'accepted={item["accepted"]}')
        parts = clip_geojson(selected, cal)
        area_by_id = {x["cleabs"]: x for x in cal["hydroConnectivity"]["aoiClippedAreasAndHoles"]}
        for part in parts:
            stats = cal["reaches"][part["reach"]]
            part.update({"sourceAreaM2": area_by_id[part["cleab"]]["sourceAreaM2"],
                         "waterLevelMeters": stats["median"],
                         "waterLevelUncertaintyMeters": max(abs(stats["residual"][k]) for k in ("p05", "p95")),
                         "waterLevelEvidence": f"r5-g6-meuse-water-v1/calibration.json#reaches.{part['reach']}"})
        validate_area_sums(parts, {k:v["clippedAreaM2"] for k,v in area_by_id.items()})
        expected_total = sum(v["clippedAreaM2"] for v in area_by_id.values())
        validate_reach_sums(parts, expected_total, {name:1 for name, _, _ in BANDS})
        (out / "reach-features.json").write_text(json.dumps(
            {"crs":"EPSG:32631","features":parts}, indent=2) + "\n")
        kml, counts = make_kml(parts, cal)
        prepared = out / "prepared"; prepared.mkdir()
        water_path = prepared / "sedan-proof-water.kml"; water_path.write_bytes(kml)
        base = json.loads((EVIDENCE / "derived/manifest-roads-on.json").read_text())
        manifest = add_water_manifest(base)
        # Rewrite every base source to v2-relative copies, preserving the manifest's source semantics.
        for source in manifest["sources"]:
            if source["id"] == "sedan-proof-water": continue
            source_path = EVIDENCE / "inputs" / source["path"]
            if not source_path.exists():
                source_path = EVIDENCE / "inputs" / "prepared" / Path(source["path"]).name
            target = out / source["path"]
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source_path, target)
            inventory[str(target.relative_to(out))] = {"sha256": sha(target), "url": None}
        mp = out / "manifest-water.json"
        # Paths are relative to the root, while preserving all other fields.
        mp.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
        textures = {"grass":"GrassType1","dirt":"DirtMediumType1","rock":"RockType1","sand":"SandType1"}
        (out / "textures-water.json").write_text(json.dumps(textures, indent=2) + "\n")
        provenance = out / "provenance"; provenance.mkdir()
        calibration_path = provenance / "calibration.json"
        sources_v1_path = provenance / "sources-v1.json"
        shutil.copyfile(V1 / "calibration.json", calibration_path)
        shutil.copyfile(V1 / "sources.json", sources_v1_path)
        inventory[str(calibration_path.relative_to(out))] = {
            "sha256":sha(calibration_path),"url":None,"retrievedAt":None,"licence":sources["licence"]}
        inventory[str(sources_v1_path.relative_to(out))] = {
            "sha256":sha(sources_v1_path),"url":None,"retrievedAt":sources["retrievedAt"],"licence":sources["licence"]}
        (out / "source-hashes.json").write_text(json.dumps(inventory, indent=2) + "\n")
        receipt = {"calibration": "r5-g6-meuse-water-v1/calibration.json",
          "levelInterpretation": {
            "levelsAre":"provisional rendering estimates, not survey truth",
            "gaugeCrossCheck":"2024-11-30 B502001001 is a same-day cross-check for north only",
            "noIndependentSameDayGaugeLevel":["south","weir","central","lower"],
            "residualCaveat":"Residual ranges relative to the north gauge are not independent per-reach gauge validation"},
          "areasAndParts": cal["hydroConnectivity"]["aoiClippedAreasAndHoles"],
          "featureCountsByReach": counts,
          "connectivity": {"directAttributeLinks":False,
             "constructionLine":"CONSLINE0000000026835668","endpointElevationsUsedAsPoolLevels":False,
             **connectivity, "centerlineSource": {"url": center_url, "retrievedAt": center_retrieved,
                                                   "sha256": sha(center_path)}},
          "shorelineInputs":{"orthoSha256":"c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288",
             "orthoPath":"prepared/sedan-ortho-32631.tif",
             "aerialExtent":{"pixelWindow":[23,375,5500,5500],"gsdMeters":0.2},
             "rawSourcePolygonAreasM2":{x["cleabs"]:x["sourceAreaM2"] for x in cal["hydroConnectivity"]["aoiClippedAreasAndHoles"]},
             "reachMetadata":cal["reaches"],
             "date":"2022-01-01","comparisonDate":"2024-11-30; not contemporaneous"}}
        receipt["island"] = {"sourceCleab":"SURF_EAU0000000026821990",
            "holeCrossesBoundary":"central/lower at northing 5507325",
            "reachUnionPreservesIsland":True,
            "ringCaveat":"Do not claim an inner ring remains after splitting across reach bands."}
        (out / "water-receipt.json").write_text(json.dumps(receipt, indent=2) + "\n")
        files = {str(p.relative_to(out)):sha(p) for p in sorted(out.rglob("*")) if p.is_file() and p.name!="output-manifest.json"}
        (out / "output-manifest.json").write_text(json.dumps({"files":files,"manifestExcludesItself":True},indent=2)+"\n")
        for p in parts: print(f'{p["cleab"]}/{p["reach"]}/{p["part"]}: {p["areaM2"]:.3f} m2')
        for name in sorted(counts):
            print(f"{name}: features={counts[name]} area={sum(p['areaM2'] for p in parts if p['reach']==name):.3f} m2 level={cal['reaches'][name]['median']}")
        for item in connectivity["candidates"]:
            print(f'{item["cleab"]}: centerline distance={item["minDistanceMeters"]:.3f} m')
        print(f'CONSLINE0000000026835668: water distance={connectivity["weirDistanceMeters"]:.3f} m')
    except Exception:
        # Preserve pinned raw evidence and failed measurements for review.
        raise


def main():
    parser=argparse.ArgumentParser(); parser.add_argument("--out",default=str(OUT_DEFAULT))
    parser.add_argument("--pinned-centerlines")
    parser.add_argument("--pinned-centerlines-retrieved-at")
    args=parser.parse_args()
    try: build(args.out,args.pinned_centerlines,args.pinned_centerlines_retrieved_at)
    except Exception as exc: print(f"error: {exc}",file=sys.stderr); return 2
    return 0

if __name__=="__main__": raise SystemExit(main())
