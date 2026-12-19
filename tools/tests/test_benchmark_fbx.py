import argparse
import unittest
from pathlib import Path

from tools.benchmark_fbx import INDUSTRIAL, asset_floor, evaluate, ratio, sample_groups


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

    def test_default_groups_do_not_change_industrial_denominator_or_external_inputs(self):
        groups = sample_groups(Path("Packages"), None)
        self.assertEqual(6, len(INDUSTRIAL))
        self.assertEqual(set(p.name for p in groups["industrial"]), {
            "ConstructionLight_Low.fbx", "ConstructionLight.fbx", "SamplesSpotlightModel.fbx",
            "platform_Turntable.fbx", "m_PillarsBLD_pillarRND_01.fbx", "CeilingLamp_Lamp_01.fbx"})
        self.assertEqual(8, len(groups["display"]))
        self.assertEqual(3, len(groups["materials"]))
        names = [p.name.lower() for files in groups.values() for p in files]
        self.assertEqual(len(names), len(set(names)))
        own = [Path("assets/Valve.FBX")]
        self.assertEqual({"fixtures": groups["fixtures"], "external": own}, sample_groups(Path("unused"), own))

    def test_zero_edit_assets_are_included_in_distribution_and_per_model_gates(self):
        rows = [dict(result("big.fbx", 1000, 0, 1000), probes=1, probeTriangles=1000),
                result("small.fbx", 10, 0, 10), result("raw.fbx", 0, 5, 5),
                dict(result("mid.fbx", 8, 2, 10), probes=1, probeTriangles=5),
                result("stand.fbx", 0, 10000, 10000)]
        groups = {row["name"]: "industrial" for row in rows}
        groups["stand.fbx"] = "display"
        totals, failures = evaluate(rows, groups, min_probe_coverage=0.95,
                                   asset_floors=dict([asset_floor("Small.FBX=0.05")]))
        total = totals["industrial"]
        self.assertAlmostEqual(1005 / 1025, total["probeCoverage"])
        self.assertEqual(0, total["minAssetProbe"])
        self.assertEqual(0.25, total["medianAssetProbe"])
        self.assertEqual(2, total["editedAssets"])
        self.assertEqual(["raw.fbx", "small.fbx"], total["worstAssets"])
        self.assertEqual(0.5, total["probeByAsset"]["mid.fbx"])
        self.assertEqual(1, len(failures))
        self.assertIn("small.fbx", failures[0])

    def test_external_probe_floor_and_per_algorithm_consistency(self):
        row = dict(result("prop.fbx", 80, 20, 100), probes=1, probeTriangles=60,
                   verifiedAlgorithms={"lowpoly/cube": 60})
        groups = {"prop.fbx": "external"}
        _, failures = evaluate([row], groups, min_probe_coverage=0.61)
        self.assertEqual(1, len(failures))
        with self.assertRaises(ValueError):
            evaluate([row], groups, asset_floors={"missing.fbx": 0.1})
        for bad in (dict(row, probes=0), dict(row, verifiedAlgorithms={"lowpoly/frustum": 60}),
                    dict(row, verifiedAlgorithms={"lowpoly/cube": 59})):
            with self.assertRaises(ValueError):
                evaluate([bad], groups)

    def test_fraction_validation(self):
        for value in ("nan", "inf", "1.2", "-0.1"):
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                ratio(value)
        self.assertEqual(0.5, ratio("0.5"))


if __name__ == "__main__":
    unittest.main()
