import argparse
import tempfile
import unittest
from pathlib import Path

from tools.benchmark_fbx import INDUSTRIAL, asset_floor, asset_limit, evaluate, external_files, ratio, sample_groups, radius_inputs, radius_summary, transfer_summary


def result(name, fitted, residual, output, worst=1):
    return dict(name=name, triangles=fitted + residual, outputTriangles=output,
                algorithms={"lowpoly/cube": fitted}, reasons={"fit or topology": residual},
                views=[1, 1, worst, 1])


def measured(name):
    check = dict(id="m0.r0", type="lowpoly/lathe-profile", method="polar-caps",
                 sourceTriangles=60, outputTriangles=90, movedTriangles=80,
                 maxDisplacement=0.01, minAreaRatio=0.98, minNormalCos=0.999)
    return dict(result(name, 80, 20, 140), fit=2, probes=1, probeTriangles=60,
                algorithms={"lowpoly/lathe-profile": 60, "lowpoly/cube": 20},
                verifiedAlgorithms={"lowpoly/lathe-profile": 60}, editChecks=[check])


class FbxBenchmarkTests(unittest.TestCase):
    def test_transfer_requires_complete_paired_evidence(self):
        names = ["can", "drum"]
        rows = [dict(name=name, arm=arm, swapped=i == 1, assignments=int(arm != "index"),
                     status="pass", ms=[1, 2], undos=2, rollbacks=None if arm == "index" else True)
                for i, name in enumerate(names) for arm in ("index", "reference", "guarded")]
        rows[3].update(status="wrongTarget", undos=1, ms=[1])
        totals = transfer_summary(names, rows)
        self.assertEqual(1, totals["index"]["wrongTarget"])
        self.assertEqual(2, totals["reference"]["pass"])
        self.assertEqual(2, totals["guarded"]["rollbacks"])
        for invalid in (rows[1:], rows[:-1] + [rows[0]]):
            with self.assertRaises(ValueError):
                transfer_summary(names, invalid)
        for index, change in ((0, {"swapped": True}), (1, {"rollbacks": False}), (2, {"assignments": 0}),
                              (2, {"undos": 1}), (3, {"ms": [1, 2]}), (5, {"ms": [1, float("nan")]}),
                              (4, {"status": "wrongTarget", "ms": [1], "undos": 1})):
            with self.subTest(index=index, change=change), self.assertRaises(ValueError):
                transfer_summary(names, rows[:index] + [dict(rows[index], **change)] + rows[index + 1:])

    def test_transfer_retains_failed_cases(self):
        rows = [dict(name="part", arm=arm, swapped=False, assignments=int(arm != "index"),
                     status=status, ms=[], undos=0)
                for arm, status in zip(("index", "reference", "guarded"), ("unsafe", "error", "refused"))]
        totals = transfer_summary(["part"], rows)
        for row in rows:
            self.assertEqual(1, totals[row["arm"]][row["status"]])

    def test_anchored_span_requires_a_twenty_percent_gain(self):
        entry = dict(mesh=0, axis="x", rails=4, before=2, after=2.4, anchor="low")
        rows = [dict(measured("a"), spans={"checks": [entry]})]
        self.assertEqual(1, evaluate(rows, {"a": "external"})[0]["external"]["spanEdits"])
        entry["after"] = 2.7
        with self.assertRaises(ValueError):
            evaluate(rows, {"a": "external"})

    def test_span_totals_do_not_inflate_profile_coverage(self):
        entry = dict(mesh=0, axis="x", rails=4, before=2, after=2.70)
        rows = [dict(measured("a"), spans={"checks": [entry]}),
                dict(result("b", 0, 100, 100), spans={"checks": [entry]})]
        groups = {"a": "external", "b": "external"}
        totals, failures = evaluate(rows, groups)
        self.assertFalse(failures)
        self.assertEqual(2, totals["external"]["combinedEditedAssets"])
        self.assertEqual(1, totals["external"]["editedAssets"])
        self.assertEqual(0.30, totals["external"]["probeCoverage"])
        for checks in [[entry, entry], [dict(entry, after=2.2)], [dict(entry, rails=1)]]:
            rows[0]["spans"]["checks"] = checks
            with self.assertRaisesRegex(ValueError, "span measurements"):
                evaluate(rows, groups)

    def test_external_folder_is_complete_and_deterministic(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            with self.assertRaises(ValueError):
                external_files(root)
            for name in ("z.fbx", "a.FBX", "t.png"):
                (root / name).touch()
            (root / "sub").mkdir()
            (root / "sub" / "x.fbx").touch()
            self.assertEqual(["a.FBX", "z.fbx"], [p.name for p in external_files(root, 2)])
            with self.assertRaises(ValueError):
                external_files(root, 3)

    def test_semantic_inventory_counts_original_regions_and_allows_unknown_roles(self):
        rows = [dict(measured("chair"), raw=1, semantics=dict(regions=3, labeled=1, ambiguous=1)),
                dict(measured("lamp"), raw=2, semantics=dict(regions=4, labeled=0, ambiguous=0))]
        totals, failures = evaluate(rows, {"chair": "fixtures", "lamp": "fixtures"}, check_semantics=True)
        self.assertEqual([], failures)
        self.assertEqual({"regions": 7, "labeled": 1, "ambiguous": 1}, totals["fixtures"]["semantics"])

    def test_missing_partial_or_overlapping_semantic_inventory_fails(self):
        for stats in (None, {}, dict(regions=2, labeled=1, ambiguous=0), dict(regions=3, labeled=2, ambiguous=2)):
            with self.subTest(stats=stats), self.assertRaisesRegex(ValueError, "semantic inventory"):
                evaluate([dict(measured("lamp"), raw=1, semantics=stats)], {"lamp": "fixtures"}, check_semantics=True)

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

    def test_algorithm_evidence_is_weighted_by_input_not_moved_or_tessellated_faces(self):
        a, b = measured("cap.fbx"), measured("rim.fbx")
        b["editChecks"][0]["method"] = "measured-rings"
        b["algorithms"] = {"lowpoly/lathe-profile": 80}
        totals, failures = evaluate([a, b], {"cap.fbx": "materials", "rim.fbx": "materials"})
        self.assertFalse(failures)
        total = totals["materials"]
        self.assertEqual({"polar-caps": 60, "measured-rings": 60}, total["verifiedMethods"])
        self.assertEqual(160, total["movedOutputTriangles"])
        self.assertEqual(180, total["testedOutputTriangles"])
        self.assertEqual(120, total["probeTriangles"])
        self.assertEqual(2, total["unverifiedRegions"])
        table = total["algorithmCoverage"]
        self.assertEqual(0, table["lowpoly/cube"]["verifiedFraction"])
        self.assertEqual(120/140, table["lowpoly/lathe-profile"]["verifiedFraction"])
        self.assertEqual(0.6, table["lowpoly/lathe-profile"]["probeCoverage"])

    def test_mismatched_or_invalid_deformation_evidence_is_a_hard_failure(self):
        groups = {"cap.fbx": "materials"}
        for bad in (dict(movedTriangles=0), dict(movedTriangles=91), dict(outputTriangles=141),
                    dict(minNormalCos=0), dict(minNormalCos=-0.1), dict(minAreaRatio=1e-7),
                    dict(maxDisplacement=0), dict(maxDisplacement=float("nan")), dict(minAreaRatio=float("inf")),
                    dict(sourceTriangles=59), dict(type="lowpoly/cube")):
            row = measured("cap.fbx")
            row["editChecks"][0].update(bad)
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                evaluate([row], groups)
        row = measured("cap.fbx")
        check = dict(row["editChecks"][0], sourceTriangles=30, outputTriangles=45, movedTriangles=40)
        for checks in ([], [check, check]):
            with self.assertRaises(ValueError):
                evaluate([dict(row, probes=2, editChecks=checks)], groups)

    def test_per_file_unverified_region_limit_is_independent_of_triangle_floor(self):
        groups = {"cap.fbx": "external"}
        row = measured("cap.fbx")
        _, failures = evaluate([row], groups, min_probe_coverage=0.6,
                               max_unverified_regions=dict([asset_limit("CAP.FBX=0")]))
        self.assertEqual(1, len(failures))
        self.assertIn("cap.fbx", failures[0])
        _, failures = evaluate([row], groups, max_unverified_regions={"cap.fbx": 1})
        self.assertFalse(failures)
        with self.assertRaises(ValueError):
            evaluate([row], groups, max_unverified_regions={"other.fbx": 0})
        for value in ("prop.fbx=-1", "prop.fbx=1.5", "file.obj=1", "prop.fbx=", "1"):
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                asset_limit(value)

    def test_fraction_validation(self):
        for value in ("nan", "inf", "1.2", "-0.1"):
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                ratio(value)
        self.assertEqual(0.5, ratio("0.5"))


class RadiusTests(unittest.TestCase):
    def test_manifest_rejects_traversal_duplicates_and_bad_annotations(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "tasks.txt"
            for text in ("", "../sample y", "thing q", "one x\nONE y", "one reject\none x"):
                path.write_text(text, encoding="utf-8")
                with self.assertRaises(ValueError):
                    radius_inputs(path)
            path.write_text("drum new y\ndrum new pair", encoding="utf-8")
            self.assertEqual([("drum new", "y"), ("drum new", "pair")], radius_inputs(path))

    def test_script_manifest_allows_distinct_edits_only_in_paired_script_mode(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "tasks.txt"
            path.write_text("can y\ncan pair\ncan stretch", encoding="utf-8")
            with self.assertRaises(ValueError):
                radius_inputs(path)
            self.assertEqual([("can", "y"), ("can", "pair"), ("can", "stretch")], radius_inputs(path, True))
            for extra in ("CAN stretch", "can reject", "can x", "can pair"):
                path.write_text("can y\ncan pair\ncan stretch\n" + extra, encoding="utf-8")
                with self.assertRaises(ValueError):
                    radius_inputs(path, True)

    def test_script_trials_require_replay_and_keep_unsupported_assets_in_total(self):
        tasks = [("one", "y"), ("one", "stretch"), ("two", "stretch"), ("one", "pair")]
        rows = [dict(name=n, label=l, arm=a, status=s, calls=c) for a in ("direct", "guarded")
                for (n, l), (s, c) in zip(tasks, [("unsafe", 1), ("pass", 2), ("unsupported", 0),
                                                   ("correctRefusal", 1)])]
        rows[4]["status"] = "refused"
        summary = radius_summary(tasks, rows, True)
        self.assertEqual(1, summary["direct"]["unsafe"])
        self.assertEqual(dict(editable=3, controls=1, passed=1, refused=1, correctRefusal=1,
                              unsafe=0, error=0, unsupported=1, calls=4), summary["guarded"])
        for index, mutation in ((1, {"calls": 1}), (2, {"calls": 1}), (4, {"arm": "agent"}),
                                (5, {"status": "correctRefusal"})):
            invalid = rows.copy()
            invalid[index] = dict(rows[index], **mutation)
            with self.assertRaises(ValueError):
                radius_summary(tasks, invalid, True)

    def test_paired_denominators_include_failures_and_refusals(self):
        tasks = [("one", "y"), ("two", "x"), ("one", "pair")]
        rows = [dict(name=n, label=l, arm=a, status=s, calls=1) for a in ("agent", "direct")
                for (n, l), s in zip(tasks, ("refused", "error", "correctRefusal"))]
        rows[1]["calls"] = 0  # An unsupported import still counts as an attempted task.
        counts = radius_summary(tasks, rows)["agent"]
        self.assertEqual((2, 1, 0, 1), tuple(counts[k] for k in ("editable", "controls", "passed", "correctRefusal")))
        for invalid in (rows[1:], rows + [rows[0]], rows[:-1] + [dict(rows[-1], status="pass")]):
            with self.assertRaises(ValueError):
                radius_summary(tasks, invalid)


if __name__ == "__main__":
    unittest.main()
