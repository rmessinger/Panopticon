import unittest

import numpy as np

from scripts.geo.sedan_water_shoreline import (
    balanced_lda, boundary_offsets, classifier_quality_result, fold_ids,
    overall_gate_passed, require_classifier_quality, shoreline_offsets,
    render_preview, select_natural, verify_hash,
)


class ShorelineTests(unittest.TestCase):
    def test_balanced_lda(self):
        model = balanced_lda(np.array([[0, 0, 0], [1, 0, 0]]),
                             np.array([[10, 10, 10], [11, 10, 10]]))
        self.assertEqual(model["priors"], [0.5, 0.5])
        self.assertEqual(model["shrinkage"], 0.1)

    def test_spatial_folds(self):
        folds = fold_ids(np.array([0, 100, 200, 300]), np.zeros(4))
        self.assertEqual(set(folds), {0, 1, 2, 3})

    def test_reject_bad_classifier(self):
        with self.assertRaises(ValueError):
            require_classifier_quality([{"waterRecall": .69, "landFpr": .1}])

    def test_classifier_failure_is_recorded_and_overall_fails(self):
        result = classifier_quality_result([
            {"waterRecall": .8736, "landFpr": .3788},
        ])
        self.assertFalse(result["passed"])
        self.assertEqual(result["limits"], {"waterRecallMin": .70, "landFprMax": .30})
        self.assertFalse(overall_gate_passed(result, {"gatePassed": True}))

    def test_per_feature_directed_and_union_symmetric_offsets(self):
        first = np.zeros((30, 30), bool)
        first[3:8, 3:8] = True
        second = np.zeros_like(first)
        second[20:25, 20:25] = True
        predicted = np.zeros_like(first)
        predicted[4:9, 3:8] = True
        predicted[20:25, 21:26] = True
        result = shoreline_offsets({"first": first, "second": second}, predicted, .2)
        self.assertEqual(set(result["perFeature"]), {"first", "second"})
        self.assertIn("sourceBoundaryToPrediction", result["perFeature"]["first"])
        self.assertNotIn("predictionToSource", result["perFeature"]["first"])
        self.assertTrue({"sourceUnionToPrediction", "predictionToSourceUnion"} <= set(result["union"]))
        self.assertTrue(result["offsetGatePassed"])
        self.assertFalse(overall_gate_passed({"passed": True}, {"offsetGatePassed": False}))

    def test_preview_draws_continuous_colors_without_mutating_masks(self):
        ortho = np.full((32, 32, 3), 100, dtype=np.uint8)
        source = np.zeros((32, 32), dtype=bool)
        source[4:12, 4:12] = True
        prediction = np.zeros_like(source)
        prediction[18:27, 18:27] = True
        source_before, prediction_before = source.copy(), prediction.copy()
        image = np.asarray(render_preview(ortho, source, prediction, size=160))
        self.assertGreater(np.count_nonzero(np.all(image == (255, 0, 0), axis=2)), 0)
        self.assertGreater(np.count_nonzero(np.all(image == (0, 255, 255), axis=2)), 0)
        self.assertTrue(np.array_equal(source, source_before))
        self.assertTrue(np.array_equal(prediction, prediction_before))
        for color in ((255, 0, 0), (0, 255, 255)):
            colored = np.all(image == color, axis=2)
            self.assertTrue(np.any(colored[:, 1:] & colored[:, :-1]) or
                            np.any(colored[1:, :] & colored[:-1, :]))

    def test_boundary_distances(self):
        a = np.zeros((12, 12), bool)
        a[3:9, 3:9] = True
        b = np.zeros_like(a)
        b[4:10, 3:9] = True
        result = boundary_offsets(a, b, .2)
        self.assertAlmostEqual(result["aToB"]["medianMeters"], .1)
        self.assertAlmostEqual(result["bToA"]["medianMeters"], .1)

    def test_retenue_excluded(self):
        selected = select_natural([
            {"properties": {"cleabs": "SURF_EAU0000000026821991"}},
            {"properties": {"cleabs": "SURF_EAU0000002007232431"}},
            {"properties": {"cleabs": "SURF_EAU0000000026821831"}},
            {"properties": {"cleabs": "SURF_EAU0000000026821990"}},
            {"properties": {"cleabs": "SURF_EAU0000000026821985"}},
        ])
        self.assertEqual(len(selected), 4)

    def test_hash_mismatch(self):
        with self.assertRaises(ValueError):
            verify_hash(b"not source", "0" * 64)


if __name__ == "__main__":
    unittest.main()
