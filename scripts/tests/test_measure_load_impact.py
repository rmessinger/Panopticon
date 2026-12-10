import importlib.util
import io
import json
import os
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    "measure_load_impact",
    Path(__file__).resolve().parents[1] / "r6-g1-building-kit" / "measure_load_impact.py")
measure = importlib.util.module_from_spec(spec)
spec.loader.exec_module(measure)


def sample(offset=0):
    value = {key: 100 + offset for key in measure.SCALAR_METRICS}
    value["triangles"] = 100 + offset
    value["mapLoadMs"] = 10 + offset
    value["gpuDeltaBytes"] = 1000 + offset
    value["cameras"] = [{
        "name": "aerial",
        **{key: 10 + offset for key in measure.CAMERA_METRICS},
    }]
    return value


class MeasureLoadImpactTests(unittest.TestCase):
    def test_statistics(self):
        result = measure.metric_summary([1, 2, 3, 4, 5])
        self.assertEqual(result["median"], 3)
        self.assertEqual(result["iqr"], 2)
        self.assertEqual(result["mad"], 1)
        self.assertEqual(result["relativeSpread"], 4 / 3)

    def test_rotation_and_comparison_material(self):
        packages, comparisons = measure.aggregate({
            "plain": [sample(), sample()],
            "textured": [sample(), sample()],
            "kit": [sample(348), sample(348)],
        })
        self.assertEqual(list(packages), ["plain", "textured", "kit"])
        kit_change = comparisons[1]["metrics"]["triangles"]["ratio"]
        self.assertEqual(kit_change, 4.48)
        self.assertIn("triangles", [item["metric"] for item in comparisons[1]["material"]])
        self.assertNotIn("aerial.medianFrameMs",
                         [item["metric"] for item in comparisons[1]["material"]])
        order = [name for repeat in range(3)
                 for name in (["plain", "textured", "kit"][repeat % 3:] +
                              ["plain", "textured", "kit"][:repeat % 3])]
        self.assertEqual(order, ["plain", "textured", "kit", "textured", "kit", "plain",
                                 "kit", "plain", "textured"])

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.run = self.root / "run"
        for name in ("plain", "textured", "kit"):
            (self.run / f"package-{name}").mkdir(parents=True, exist_ok=True)
        self.env = patch.dict(os.environ, {"CNC_GENERALS_PATH": "/game"})
        self.env.start()

    def tearDown(self):
        self.env.stop()
        self.temp.cleanup()

    def invoke(self, extra_args=()):
        return measure.main(["--run", str(self.run), "--repeats", "1", *extra_args])

    def test_existing_path_and_dry_run_do_not_launch(self):
        out = io.StringIO()
        with patch.object(measure, "run_sample") as runner, redirect_stdout(out):
            self.assertEqual(self.invoke(["--dry-run"]), 0)
        self.assertIn("would run:", out.getvalue())
        runner.assert_not_called()
        occupied = self.run / "receipts" / "load-samples" / "plain-1.json"
        occupied.parent.mkdir(parents=True)
        occupied.touch()
        with patch.object(measure, "run_sample") as runner, redirect_stdout(io.StringIO()) as output:
            self.assertEqual(self.invoke(), 2)
        self.assertIn("exists:", output.getvalue())
        runner.assert_not_called()

    def test_dry_run_rotates_three_packages(self):
        output = io.StringIO()
        with patch.object(measure, "run_sample") as runner, redirect_stdout(output):
            self.assertEqual(measure.main(["--run", str(self.run), "--repeats", "3", "--dry-run"]), 0)
        labels = [Path(line.split("would run: ", 1)[1]).name.split("-")[0]
                  for line in output.getvalue().splitlines()]
        self.assertEqual(labels, ["plain", "textured", "kit", "textured", "kit", "plain",
                                  "kit", "plain", "textured"])
        runner.assert_not_called()

    def test_blank_install_fails(self):
        with patch.dict(os.environ, {"CNC_GENERALS_PATH": ""}), redirect_stdout(io.StringIO()):
            self.assertEqual(self.invoke(), 2)

    def test_child_failure_names_sample(self):
        output = io.StringIO()
        with patch.object(measure, "run_sample", return_value=1), redirect_stdout(output):
            self.assertEqual(self.invoke(), 1)
        self.assertIn("plain-1.json", output.getvalue())

    def test_end_to_end_and_extra(self):
        extra = self.root / "extra"
        extra.mkdir()

        def fake_run(project, package, label, output):
            with open(output, "w", encoding="utf-8") as stream:
                json.dump(sample(), stream)
            return 0

        with patch.object(measure, "run_sample", side_effect=fake_run):
            self.assertEqual(self.invoke(["--extra", f"alt={extra}"]), 0)
        receipt = json.loads((self.run / "receipts" / "load-impact.json").read_text())
        self.assertIn("alt", receipt["packages"])
        self.assertEqual(receipt["comparisons"][-1]["name"], "alt vs kit off")


if __name__ == "__main__":
    unittest.main()
