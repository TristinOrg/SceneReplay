"""Check a SceneReplay checkout or embedded installation offline. Never launches Unity or modifies assets."""

import argparse
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MCP = "com.coplaydev.unity-mcp"
TAG = "10.1.0"
PIN = f"https://github.com/CoplayDev/unity-mcp.git?path=/MCPForUnity#v{TAG}"
COMPONENTS = {"Schema": (), "Core": ("schema",), "Unity": ("schema", "core"),
              "LowPoly": ("schema", "core", "unity")}


def diagnose(project=ROOT, *, editor=None, provider=None, require_mcp=False):
    root = Path(project).resolve()
    packages = root / "Packages"
    issues = []

    def problem(code, path, fix, warning=False):
        issues.append({"code": code, "severity": "warning" if warning else "error",
                       "path": str(path), "fix": fix})

    def read(path):
        try:
            return path.read_text(encoding="utf-8-sig")
        except (OSError, UnicodeError):
            problem("file.unreadable", path, "Restore the missing or unreadable UTF-8 file.")
            return None

    def document(path):
        text = read(path)
        if text is not None:
            try:
                data = json.loads(text)
                if isinstance(data, dict) and isinstance(data.get("dependencies", {}), dict):
                    return data
            except (ValueError, RecursionError):
                pass
            problem("manifest.invalid", path, "Use a JSON object with an object-valued dependencies field.")
        return {}

    version_file = root / "ProjectSettings/ProjectVersion.txt"
    version = re.search(r"(?m)^m_EditorVersion:\s*((\d+)\.(\d+)\.\d+\w+)\s*$", read(version_file) or "")
    if not version:
        problem("unity.version", version_file, "Set the project Editor version in Unity Hub.")
    if editor:
        path = Path(editor).resolve()
        data = path.parent / "Data"
        if path.parent.name == "MacOS":
            data = path.parent.parent
        if not (path.is_file() and path.name.lower() in ("unity", "unity.exe")
                and (data / "Managed/UnityEngine/UnityEngine.CoreModule.dll").is_file()):
            problem("unity.editor", path, "Pass --editor pointing to the Unity executable in a complete Editor installation.")

    manifest = packages / "manifest.json"
    lock = packages / "packages-lock.json"
    deps = document(manifest).get("dependencies", {})
    locked = document(lock).get("dependencies", {})
    entries = {}
    for component in COMPONENTS:
        name = "com.scenereplay." + component.lower()
        path = packages / name
        package = document(path / "package.json")
        entries[name] = package
        if (package.get("name") != name or not re.fullmatch(r"\d+\.\d+\.\d+([+-][\w.-]+)?",
                                                           str(package.get("version", "")))):
            problem("package.identity", path, f"Restore the embedded {name} manifest with a valid version.")
        assembly = path / f"Runtime/SceneReplay.{component}.asmdef"
        if document(assembly).get("name") != f"SceneReplay.{component}":
            problem("package.assembly", assembly, "Copy the entire runtime assembly and its manifest.")
        minimum = re.fullmatch(r"(\d+)\.(\d+)", str(package.get("unity", "")))
        if minimum and version and tuple(map(int, version.groups()[1:])) < tuple(map(int, minimum.groups())):
            problem("package.unity", path, f"Use Unity {minimum.group()} or newer.")
        actual = package.get("dependencies", {})
        required = {"com.scenereplay." + key for key in COMPONENTS[component]}
        if component == "Unity":
            required.update(("com.unity.nuget.newtonsoft-json", "com.unity.modules.imageconversion"))
        for key in sorted(required - actual.keys()):
            problem("package.dependency", path, f"Restore the dependency declaration for {key}.")
        entry = locked.get(name)
        if not isinstance(entry, dict) or entry.get("source") != "embedded" or entry.get("dependencies") != actual:
            problem("lock.stale", lock, f"Resolve {name} in Unity Package Manager and review the lockfile.", True)

    for name, package in entries.items():
        for key, expected in package.get("dependencies", {}).items():
            installed = entries.get(key, locked.get(key))
            if not isinstance(expected, str) or not isinstance(installed, dict) or installed.get("version") != expected:
                problem("dependency.version", packages / name, f"Resolve {key} to the version in {name}/package.json.")
    for module in ("animation", "physics", "jsonserialize", "imgui"):
        key = "com.unity.modules." + module
        if key not in deps and key not in locked:
            problem("unity.module", manifest, f"Enable {key} in Package Manager.")

    bridge = root / "Assets/Editor/SceneReplayNativeTools.cs"
    adapter = packages / "com.scenereplay.unity/Editor/UnityModelAgent.cs"
    if not adapter.is_file():
        problem("agent.missing", adapter, "Include the Unity Editor directory of the SceneReplay adapter.")
    if not bridge.is_file() and (require_mcp or provider):
        problem("mcp.bridge", bridge, "Include SceneReplayNativeTools.cs for the native MCP integration.")
    if bridge.is_file() or require_mcp or provider:
        src = deps.get(MCP)
        item = locked.get(MCP)
        if src != PIN and not (isinstance(src, str) and src.startswith("file:") and provider):
            problem("mcp.provider", manifest, f"Use {PIN} or check a local package with --provider.")
        if (not isinstance(item, dict) or item.get("version") != src or
                (src == PIN and (item.get("source") != "git" or
                                 not re.fullmatch("[0-9a-f]{40}", str(item.get("hash", "")))))):
            problem("mcp.lock", lock, "Resolve the configured Coplay dependency and review the locked revision.")
        if provider:
            path = Path(provider).resolve()
            local = document(path / "package.json")
            if local.get("name") != MCP or local.get("version") != TAG:
                problem("mcp.local", path, f"Supply the {MCP} {TAG} package directory.")
            if isinstance(src, str) and src.startswith("file:") and (packages / src[5:]).resolve() != path:
                problem("mcp.path", path, "Use the same package directory as the manifest file reference.")
    return {"schema": "scenereplay.doctor/1", "project": str(root),
            "ok": not any(i["severity"] == "error" for i in issues),
            "editorVersion": version.group(1) if version else None,
            "packages": {name: row.get("version") for name, row in entries.items()},
            "nativeBridge": bridge.is_file(), "issues": issues}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, default=ROOT, help="Unity project with the four embedded SceneReplay packages")
    parser.add_argument("--editor", type=Path, help="Check Editor executable layout without starting it")
    parser.add_argument("--provider", type=Path, help="Check local MCPForUnity package metadata")
    parser.add_argument("--require-mcp", action="store_true", help="Treat a missing project-level MCP bridge as a failure")
    result = diagnose(**vars(parser.parse_args()))
    print(json.dumps(result, indent=2))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
