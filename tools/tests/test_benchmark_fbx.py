import argparse
import unittest

from tools.benchmark_fbx import evaluate, ratio


def result(name, fitted, residual, output, worst=1):
    return dict(name=name, triangles=fitted + residual, outputTriangles=output,
                algorithms={"lowpoly/cube": fitted}, reasons={"fit or topology": residual},
                views=[1, 1, worst, 1])


class FbxBenchmarkTests(unittest.TestCase):
    def test_coverage_uses_source_triangle_weights_and_separates_controls(self):
        records = [result("chair", 1000, 0, 1000), result("bracket", 10, 0, 100),
                   result("fan", 0, 90, 90), result("rock", 0, 2000, 2000)]
        totals, failures = evaluate(records, {"chair": "fixtures", "bracket": "industrial",
                                             "fan": "industrial", "rock": "reference"}, min_coverage=0.11)
        self.assertEqual(0.1, totals["industrial"]["coverage"])
        self.assertEqual(0, records[2]["coverage"])
        self.assertEqual(1, records[2]["minIoU"])
        self.assertEqual(1, len(failures))
        self.assertIn("industrial", failures[0])

    def test_external_worst_view_and_expansion_are_gated_independently(self):
        model = result("pump", 70, 30, 140, 0.94)
        _, failures = evaluate([model], {"pump": "external"}, min_coverage=0.7, min_iou=0.95, max_growth=1.2)
        self.assertEqual(2, len(failures))
        self.assertIn("worst view", failures[0])
        self.assertIn("triangle ratio", failures[1])
        _, failures = evaluate([model], {"pump": "external"}, min_coverage=0.71, min_iou=0.94, max_growth=1.4)
        self.assertEqual(1, len(failures))
        self.assertIn("coverage", failures[0])

    def test_incomplete_or_unaccounted_assets_fail_closed(self):
        model = result("fixture", 1, 1, 2)
        group = {"fixture": "industrial"}
        for records in ([], [model, model], [dict(model, triangles=3)], [dict(model, views=[1, 1, 1])],
                        [dict(model, views=[1, float("nan"), 1, 1])]):
            with self.subTest(records=records), self.assertRaises(ValueError):
                evaluate(records, group)

    def test_probe_coverage_is_separate_from_reconstruction(self):
        row = dict(result("part", 80, 20, 100), probeTriangles=60, probes=2)
        totals, _ = evaluate([row], {"part":"industrial"})
        self.assertEqual(60, totals["industrial"]["probeTriangles"])
        self.assertEqual(80, totals["industrial"]["editable"])
        with self.assertRaises(ValueError):
            evaluate([dict(row, probeTriangles=81)], {"part":"industrial"})

    def test_fraction_validation(self):
        for value in ("nan", "inf", "1.2", "-0.1"):
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                ratio(value)
        self.assertEqual(0.5, ratio("0.5"))


if __name__ == "__main__":
    unittest.main()
