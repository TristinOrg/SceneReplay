import argparse
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
from unittest.mock import patch

from tools import scenereplay


class FakeDocumentClient:
    def __init__(self, _instance):
        pass

    def call(self, name, _arguments):
        if name == "execute_menu_item":
            (scenereplay.WORK / "result.json").write_text(
                json.dumps({"success": True, "data": {"isValid": True}}), encoding="utf-8")
        return {"success": True}


class FakeVerifyClient:
    filters = []

    def __init__(self, instance):
        self.instance = instance or "SceneReplay@test"

    def call(self, name, arguments):
        if name in ("read_console", "execute_menu_item", "set_active_instance"):
            return {"success": True, "data": []}
        if name == "run_tests":
            key = "assembly_names" if "assembly_names" in arguments else "test_names"
            self.filters.append((key, arguments[key]))
            return {"success": True, "data": {"job_id": str(len(self.filters))}}
        if name == "get_test_job":
            return {
                "success": True,
                "data": {
                    "status": "succeeded",
                    "result": {"summary": {"total": 2, "passed": 2}},
                    "progress": {"failures_so_far": []},
                },
            }
        raise AssertionError(name)


class FakeVerifyClientWithStaleFailure(FakeVerifyClient):
    def call(self, name, arguments):
        result = super().call(name, arguments)
        if name == "get_test_job":
            result["data"]["progress"]["failures_so_far"] = [{"full_name": "Old.Test", "message": "old"}]
        return result


class SceneReplayCliTests(unittest.TestCase):
    def test_parser_exposes_all_commands(self):
        help_text = scenereplay.parser().format_help()
        for command in (
            "validate", "diff", "patch", "quality", "inventory", "game",
            "plan", "step", "export-glb", "validate-glb", "export-external", "discover",
            "repository", "verify", "scene-query", "scene-preview", "scene-apply"
        ):
            self.assertIn(command, help_text)

    def test_scene_preview_and_apply_use_distinct_request_types(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            source = work / "changes.json"
            with patch.object(scenereplay, "WORK", work), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ), redirect_stdout(StringIO()):
                for command, value, field in (("scene-geometry", str(source), "source"), ("scene-select", str(source), "source"), ("scene-preview", str(source), "source"), ("scene-apply", "abc", "argument")):
                    args = scenereplay.parser().parse_args([command, value])
                    self.assertEqual(args.handler(args), 0)
                    request = json.loads((work / "request.json").read_text(encoding="utf-8"))
                    self.assertEqual(request, {"command": command, field: value})

    def test_checkpoint_commands_forward_revision_and_paging(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            with patch.object(scenereplay, "WORK", work), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ), redirect_stdout(StringIO()):
                for argv, extra in [
                    (["scene-create", "model.json"], {"source": str(Path("model.json").resolve())}),
                    (["scene-export", "model.glb"], {"argument": str(Path("model.glb").resolve())}),
                    (["scene-bind", "--asset", "Assets/Chair.fbx"], {"argument": "Assets/Chair.fbx"}),
                    (["scene-unbind"], {}),
                    (["scene-recognize"], {"offset": 0, "limit": 32}),
                    (["scene-contacts", "--focus", "a"], {"argument": "a", "tolerance": 0.00001}),
                    (["template", "house", "--height", "8", "--rows", "2"], {"argument": "house",
                        "width": 0, "height": 8, "modelDepth": 0, "rows": 2, "bays": 0}),
                    (["scene-review", "check.png"], {"argument": str(Path("check.png").resolve()),
                        "passes": 0, "resolution": 384, "groundY": 0, "maxCorrection": 0.25}),
                    (["library-add", "a.json", "--label", "Home"], {"source": str(Path("a.json").resolve()), "argument": "Home"}),
                    (["library-link", "Assets/a.fbx", "--label", "A"], {"asset": "Assets/a.fbx", "argument": "A"}),
                    (["library-list", "--filter", "A"], {"argument": "A", "offset": 0, "limit": 32}),
                    (["library-get", "id"], {"argument": "id"}),
                    (["library-place", "id"], {"argument": "id"}),
                    (["scene-import-fbx", "seat.fbx"], {"source": str(Path("seat.fbx").resolve())}),
                    (["scene-annotate", "roles.json"], {"source": str(Path("roles.json").resolve())}),
                    (["scene-regions", "--focus", "id"], {"argument": "id"}),
                    (["scene-split", "--focus", "id"], {"argument": "id"}),
                    (["scene-vertices", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-fit-report", "--focus", "id"], {"argument": "id"}),
                    (["scene-reconstruct", "--focus", "id"], {"argument": "id"}),
                    (["scene-symmetry", "--focus", "id"], {"argument": "id"}),
                    (["scene-plan", "move seat up 5cm", "--focus", "chair"], {"argument": "move seat up 5cm", "focus": "chair"}),
                    (["scene-refine", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-score"], {}),
                    (["scene-regress", "base.json"], {"source": str(Path("base.json").resolve())}),
                    (["scene-persist"], {}),
                    (["scene-surfaces", "--focus", "id"], {"argument": "id"}),
                    (["scene-topology", "--focus", "id"], {"argument": "id"}),
                    (["scene-boolean", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-surface-edit", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-hybrid"], {}),
                    (["scene-task", "job.json"], {"source": str(Path("job.json").resolve())}),
                    (["scene-cage", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-graph", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-graph-read"], {}),
                    (["scene-optimize", "goals.json"], {"source": str(Path("goals.json").resolve())}),
                    (["scene-segments", "--focus", "id"], {"argument": "id"}),
                    (["scene-infer"], {}),
                    (["scene-seam", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-compare", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-curvature", "--focus", "id"], {"argument": "id"}),
                    (["scene-stitch", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-intent", "seat wider 5%"], {"argument": "seat wider 5%"}),
                    (["scene-model", "seat wider 5%"], {"argument": "seat wider 5%"}),
                    (["scene-deform", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-field", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-patch-fit", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-joint", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-search", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-agent", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-features", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-feature", "edit.json"], {"source": str(Path("edit.json").resolve())}),
                    (["scene-repeat-parts"], {}),
                    (["scene-mechanical-assembly"], {}),
                    (["scene-assembly"], {"tolerance": 0.001}),
                    (["scene-fit", "links.json", "--anchor", "top"], {
                        "source": str(Path("links.json").resolve()), "argument": "top", "maxCorrection": 1.0}),
                    (["scene-save", "--label", "First"], {"argument": "First"}),
                    (["scene-history", "--offset", "1"], {"offset": 1, "limit": 32}),
                    (["scene-restore", "abc"], {"argument": "abc"}),
                ]:
                    args = scenereplay.parser().parse_args(argv)
                    self.assertEqual(args.handler(args), 0)
                    self.assertEqual(json.loads((work / "request.json").read_text()), {"command": argv[0], **extra})

    def test_context_uses_compact_output_and_forwards_scope(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            args = scenereplay.parser().parse_args(["scene-context", "--focus", "house", "--depth", "2",
                "--budget", "768", "--filter", "tile", "--offset", "4"])
            with patch.object(scenereplay, "WORK", work), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ), redirect_stdout(StringIO()) as out:
                self.assertEqual(args.handler(args), 0)
            self.assertEqual(out.getvalue().strip(), '{"isValid":true}')
            request = json.loads((work / "request.json").read_text(encoding="utf-8"))
            self.assertEqual(request, {"command": "scene-context", "argument": "tile", "focus": "house",
                                       "depth": 2, "budget": 768, "offset": 4})

    def test_scene_quality_is_read_only_by_default(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            with patch.object(scenereplay, "WORK", work), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ), redirect_stdout(StringIO()):
                for repair in (False, True):
                    args = scenereplay.parser().parse_args(["scene-quality", "--ground-y", "-2",
                        "--max-correction", "0.1"] + (["--repair"] if repair else []))
                    self.assertEqual(args.handler(args), 0)
                    request = json.loads((work / "request.json").read_text(encoding="utf-8"))
                    self.assertEqual(request, {"command": "scene-quality", "groundY": -2, "maxCorrection": 0.1,
                                               "repair": repair, "maxAspect": 20, "tolerance": 0.001})

    def test_scene_relation_keeps_ids_and_tolerance(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            args = scenereplay.parser().parse_args(["scene-relate", "a", "b", "--tolerance", "0.05"])
            with patch.object(scenereplay, "WORK", work), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ), redirect_stdout(StringIO()):
                self.assertEqual(args.handler(args), 0)
            request = json.loads((work / "request.json").read_text(encoding="utf-8"))
            self.assertEqual(request, {"command": "scene-relate", "argument": "a", "reference": "b", "tolerance": 0.05})

    def test_scene_query_forwards_filter_and_page(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            args = scenereplay.parser().parse_args(["scene-query", "--filter", "roof", "--limit", "3", "--offset", "2"])
            with patch.object(scenereplay, "WORK", work), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ), redirect_stdout(StringIO()):
                self.assertEqual(args.handler(args), 0)
            request = json.loads((work / "request.json").read_text(encoding="utf-8"))
            self.assertEqual(request, {"command": "scene-query", "argument": "roof", "offset": 2, "limit": 3})

    def test_document_command_writes_requested_output(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "shape.json"
            output = root / "out" / "result.json"
            source.write_text("{}", encoding="utf-8")
            args = argparse.Namespace(
                command="validate", source=str(source), other=None,
                output=str(output), instance=None,
            )
            with patch.object(scenereplay, "WORK", root / "work"), patch.object(
                scenereplay, "McpClient", FakeDocumentClient
            ):
                self.assertEqual(scenereplay.run_document(args), 0)
            self.assertEqual(json.loads(output.read_text(encoding="utf-8")), {"isValid": True})

    def test_verify_runs_each_scenereplay_test_assembly_and_aggregates(self):
        FakeVerifyClient.filters.clear()
        args = argparse.Namespace(instance=None, tests=None, timeout=30, settle=0)
        output = StringIO()
        with patch.object(scenereplay, "McpClient", FakeVerifyClient), redirect_stdout(output):
            self.assertEqual(scenereplay.run_verify(args), 0)
        self.assertEqual(len(FakeVerifyClient.filters), 3)
        self.assertIn("EditMode: 6/6 passed", output.getvalue())

    def test_verify_ignores_stale_failures_for_successful_job(self):
        FakeVerifyClient.filters.clear()
        args = argparse.Namespace(instance=None, tests=["Current.Test"], timeout=30, settle=0)
        with patch.object(scenereplay, "McpClient", FakeVerifyClientWithStaleFailure):
            self.assertEqual(scenereplay.run_verify(args), 0)

    def test_verify_rejects_zero_test_false_positive(self):
        class EmptyClient(FakeVerifyClient):
            def call(self, name, arguments):
                result = super().call(name, arguments)
                if name == "get_test_job":
                    result["data"]["result"]["summary"] = {"total": 0, "passed": 0}
                return result

        args = argparse.Namespace(instance=None, tests=["Missing.Tests"], timeout=30, settle=0)
        with patch.object(scenereplay, "McpClient", EmptyClient):
            self.assertEqual(scenereplay.run_verify(args), 1)


if __name__ == "__main__":
    unittest.main()
