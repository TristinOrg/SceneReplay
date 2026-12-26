import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

from tools.scenereplay_doctor import COMPONENTS, MCP, ROOT, TAG, diagnose


class DoctorTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.project = Path(scratch.name)

        def copy(relative):
            target = self.project / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / relative, target)
            return target

        self.manifest = copy("Packages/manifest.json")
        self.lock = copy("Packages/packages-lock.json")
        self.version = copy("ProjectSettings/ProjectVersion.txt")
        self.bridge = copy("Assets/Editor/SceneReplayNativeTools.cs")
        copy("Packages/com.scenereplay.unity/Editor/UnityModelAgent.cs")
        for component in COMPONENTS:
            directory = "Packages/com.scenereplay." + component.lower()
            copy(f"{directory}/package.json")
            copy(f"{directory}/Runtime/SceneReplay.{component}.asmdef")

    def issues(self, **kwargs):
        return {i["code"] for i in diagnose(self.project, **kwargs)["issues"]}

    def test_embedded_checkout_is_read_only(self):
        def state():
            return {p: p.read_bytes() for p in self.project.rglob("*") if p.is_file()}
        before = state()
        result = diagnose(self.project, require_mcp=True)
        self.assertTrue(result["ok"], result["issues"])
        self.assertEqual(4, len(result["packages"]))
        self.assertEqual(before, state())

    def test_bad_manifest_cli_reports_machine_readable_failure(self):
        self.manifest.write_text('{"dependencies":[]}', encoding="utf-8")
        check = subprocess.run([sys.executable, "-B", str(ROOT / "tools/scenereplay_doctor.py"),
                                "--project", str(self.project)], text=True, capture_output=True)
        self.assertEqual(1, check.returncode)
        result = json.loads(check.stdout)
        self.assertFalse(result["ok"])
        self.assertIn("manifest.invalid", {x["code"] for x in result["issues"]})
        self.assertTrue(all(i["fix"] for i in result["issues"]))

    def test_mcp_is_optional_without_bridge(self):
        self.bridge.unlink()
        self.assertTrue(diagnose(self.project)["ok"])
        self.assertIn("mcp.bridge", self.issues(require_mcp=True))

    def test_provider_metadata_and_resolution(self):
        provider = self.project / "Provider"
        provider.mkdir()
        meta = provider / "package.json"
        meta.write_text(json.dumps({"name": MCP, "version": TAG}), encoding="utf-8")
        self.assertTrue(diagnose(self.project, provider=provider)["ok"])
        meta.write_text(json.dumps({"name": MCP, "version": "0.0.1"}), encoding="utf-8")
        lock = json.loads(self.lock.read_text(encoding="utf-8"))
        lock["dependencies"][MCP]["hash"] = ""
        self.lock.write_text(json.dumps(lock), encoding="utf-8")
        self.assertTrue({"mcp.local", "mcp.lock"} <= self.issues(provider=provider))

    def test_missing_editor_and_incompatible_project(self):
        self.version.write_text("m_EditorVersion: 2020.3.1f1\n", encoding="utf-8")
        self.assertTrue({"unity.editor", "package.unity"} <= self.issues(editor=self.project / "Unity.exe"))

    def test_bad_dependency_version_and_missing_assembly(self):
        package = self.project / "Packages/com.scenereplay.unity"
        (package / "Runtime/SceneReplay.Unity.asmdef").unlink()
        manifest = json.loads((package / "package.json").read_text(encoding="utf-8"))
        manifest["dependencies"]["com.scenereplay.core"] = "9.9.9"
        (package / "package.json").write_text(json.dumps(manifest), encoding="utf-8")
        self.assertTrue({"dependency.version", "lock.stale", "package.assembly"} <= self.issues())


if __name__ == "__main__":
    unittest.main()
