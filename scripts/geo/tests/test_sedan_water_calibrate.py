import unittest
import json
from unittest import mock

from scripts.geo.sedan_water_calibrate import (
    EXCLUDED, NATURAL, select_hydro, summarize, verify_lineage, wfs_url,
    LIDAR_METADATA_LAYER, hash_matches, require_reaches, require_gauge_agreement,
    check_root, provider_json, transform_points, lidar_metadata_url,
    clip_hydro, GAUGE_URL, STATION_URL, fetch,
)


class WaterCalibrationTests(unittest.TestCase):
    def test_water_wfs_contract(self):
        url = wfs_url("BDTOPO_V3:surface_hydrographique", (639800, 5506700, 641000, 5507950),
                      "EPSG:32631")
        self.assertIn("srsName=EPSG%3A32631", url)
        self.assertIn("bbox=639800%2C5506700%2C641000%2C5507950%2CEPSG%3A32631", url)
        self.assertEqual(LIDAR_METADATA_LAYER, "IGNF_LIDAR-HD_METADONNEE:metadata")

    def test_lidar_metadata_url_has_no_bbox_and_cql_filter_together(self):
        from urllib.parse import parse_qs, urlparse
        params = parse_qs(urlparse(lidar_metadata_url()).query)
        self.assertFalse("bbox" in params and "CQL_FILTER" in params)

    def test_clipped_area_hole_fixture_measurements(self):
        def polygon(cleab, x, y, w, h, hole=None):
            exterior = [[x, y], [x+w, y], [x+w, y+h], [x, y+h], [x, y]]
            rings = [exterior]
            if hole:
                hx, hy, hw, hh = hole
                rings.append([[hx, hy], [hx, hy+hh], [hx+hw, hy+hh], [hx+hw, hy], [hx, hy]])
            return {"type": "Feature", "properties": {"cleabs": cleab},
                    "geometry": {"type": "Polygon", "coordinates": rings}}
        x, y = 639900, 5507000
        features = [
            polygon(NATURAL[0], x, y, 100, 18.14651),
            polygon(NATURAL[1], x+150, y, 100, 3.2357),
            polygon(NATURAL[2], x+300, y, 220, 220,
                    (x+350, y+50, 23.58932, 25)),
            polygon(NATURAL[3], x+600, y, 100, 59.9834),
        ]
        measured = clip_hydro(features)
        self.assertEqual([round(item["clippedAreaM2"], 3) for item in measured],
                         [1814.651, 323.570, 47810.267, 5998.340])
        self.assertEqual([item["holes"] for item in measured], [0, 0, 1, 0])

    def test_gauge_endpoints_and_real_altitude_fields(self):
        self.assertIn("/obs_elab?", GAUGE_URL)
        self.assertIn("date_debut_obs_elab=2024-11-30", GAUGE_URL)
        self.assertIn("/referentiel/stations?", STATION_URL)
        from scripts.geo.sedan_water_calibrate import gauge_measurement
        station = {"data": [{"altitude_ref_alti_station": 146.26,
                             "code_systeme_alti_site": 3, "code_station": "B502001001"}]}
        observation = {"data": [{"grandeur_hydro_elab": "HIXnJ", "resultat_obs_elab": 3386}]}
        result = gauge_measurement(json.dumps(station).encode(), json.dumps(observation).encode())
        self.assertEqual(result["absolute_m"], 149.646)
        self.assertEqual(result["station"]["code_systeme_alti_site"], 3)

    def test_fetch_error_reports_url_status_and_body(self):
        error = __import__("urllib.error", fromlist=["HTTPError"]).HTTPError(
            "https://example.test/query", 500, "failure", {}, __import__("io").BytesIO(b"provider detail"))
        with mock.patch("scripts.geo.sedan_water_calibrate.urllib.request.urlopen", side_effect=error):
            with self.assertRaisesRegex(RuntimeError, "HTTP 500.*https://example.test/query.*provider detail"):
                fetch("https://example.test/query")

    def test_statistics_and_residual_inputs_are_measured(self):
        result = summarize([1, 2, 3, 4, 5])
        self.assertEqual(result["n"], 5)
        self.assertEqual(result["median"], 3)
        self.assertEqual(result["mad"], 1)
        self.assertAlmostEqual(result["p05"], 1.2)

    def test_provider_lineage_mismatch_rejected(self):
        with self.assertRaisesRegex(ValueError, "lineage mismatch"):
            verify_lineage(
                b'{"features":[{"properties":{"coordonnees_nw":"0839-6958","code_mission":"wrong"}}]}',
                "LHD_FXX_0839_6958_PTS_LAMB93_IGN69.copc.laz")

    def test_hydro_selection_excludes_unrelated_retenue(self):
        features = [{"properties": {"cleabs": item}} for item in (*NATURAL, EXCLUDED)]
        selected = select_hydro(features)
        self.assertEqual([f["properties"]["cleabs"] for f in selected], list(NATURAL))

    def test_missing_candidate_rejected(self):
        features = [{"properties": {"cleabs": item}} for item in NATURAL[:-1]]
        with self.assertRaisesRegex(ValueError, "missing natural"):
            select_hydro(features)

    def test_duplicate_candidate_rejected(self):
        features = [{"properties": {"cleabs": item}} for item in NATURAL]
        features.append({"properties": {"cleabs": NATURAL[0]}})
        with self.assertRaisesRegex(ValueError, "duplicate"):
            select_hydro(features)

    def test_unexpected_candidate_rejected(self):
        features = [{"properties": {"cleabs": item}} for item in NATURAL]
        features.append({"properties": {"cleabs": "other"}})
        with self.assertRaisesRegex(ValueError, "unexpected"):
            select_hydro(features)

    def test_hash_mismatch(self):
        with self.assertRaises(AssertionError):
            self.assertTrue(hash_matches(__file__, "0" * 64))

    def test_sparse_reach_rejected(self):
        with self.assertRaisesRegex(ValueError, "minimum failed"):
            require_reaches({"north": [1]})

    def test_gauge_mismatch_rejected(self):
        with self.assertRaisesRegex(ValueError, "does not agree"):
            require_gauge_agreement(150.0, 149.646)

    def test_existing_root_rejected(self):
        with self.assertRaisesRegex(ValueError, "refusing existing"):
            check_root(__file__)

    def test_malformed_provider_payload_rejected(self):
        with self.assertRaisesRegex(ValueError, "malformed provider"):
            provider_json(b"<xml>oops</xml>", "fixture")

    def test_cs2cs_failure_propagates(self):
        with mock.patch("scripts.geo.sedan_water_calibrate.subprocess.run",
                        side_effect=__import__("subprocess").CalledProcessError(1, ["cs2cs"])):
            with self.assertRaises(__import__("subprocess").CalledProcessError):
                transform_points([1], [2])

    def test_median_and_residuals_with_fixture_values(self):
        result = summarize([149.6, 149.7, 149.8])
        residuals = {key: result[key] - 149.646 for key in ("median", "p05", "p95", "mean")}
        self.assertAlmostEqual(result["median"], 149.7)
        self.assertAlmostEqual(residuals["median"], .054)
        self.assertAlmostEqual(residuals["mean"], .054)


if __name__ == "__main__":
    unittest.main()
