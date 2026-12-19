"""Run embedded package EditMode tests in an isolated Unity project on a licensed machine."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
SUITES = {"SceneReplay.Core.Tests.Editor", "SceneReplay.LowPoly.Tests.Editor", "SceneReplay.Unity.Tests.Editor"}


def prepare(project: Path) -> None:
    (project / "Assets").mkdir()
    packages = project / "Packages"
    packages.mkdir()
    settings = project / "ProjectSettings"
    settings.mkdir()
    shutil.copy2(ROOT / "ProjectSettings/ProjectVersion.txt", settings)
    names = []
    for package in sorted((ROOT / "Packages").glob("com.scenereplay.*")):
        if package.is_dir():
            shutil.copytree(package, packages / package.name)
            names.append(package.name)
    manifest = {
        "dependencies": {
            "com.unity.test-framework": "1.1.33",
            "com.unity.nuget.newtonsoft-json": "3.2.1",
            **{f"com.unity.modules.{name}": "1.0.0" for name in ("physics", "jsonserialize", "animation", "imgui")},
        },
        "testables": names,
    }
    (packages / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")


def verify(path: Path) -> None:
    root = ET.parse(path).getroot()
    cases = root.findall(".//test-case")
    missing = SUITES - {
        Path(suite.get("name", "")).stem for suite in root.findall(".//test-suite[@type='Assembly']")
    }
    print(f"Unity EditMode: {root.get('passed')}/{len(cases)} passed")
    for case in cases:
        if case.get("result") != "Passed":
            print(case.get("fullname"), case.findtext("failure/message"))
        for output in case.findall("output"):
            if "SceneReplay benchmark" in (output.text or ""):
                print(output.text.strip())
    if missing or not cases or root.get("result") != "Passed" or any(c.get("result") != "Passed" for c in cases):
        raise SystemExit(f"Incomplete EditMode run. Missing suites: {sorted(missing)}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", type=Path, required=True)
    parser.add_argument("--results", type=Path, default=ROOT / "Library/SceneReplayTests")
    parser.add_argument("--timeout", type=int, default=900)
    args = parser.parse_args()
    args.results.mkdir(exist_ok=True, parents=True)
    run = Path(tempfile.mkdtemp(dir=args.results.resolve(), prefix="run-"))
    print(f"Results: {run}", flush=True)
    with tempfile.TemporaryDirectory(prefix="SceneReplay-") as temp:
        project = Path(temp)
        prepare(project)
        result = run / "editmode.xml"
        process = subprocess.run([
            str(args.editor.resolve()), "-batchmode", "-nographics", "-projectPath", str(project),
            "-runTests", "-testPlatform", "EditMode", "-testResults", str(result), "-logFile", str(run / "unity.log"),
        ], timeout=args.timeout)
        if not result.is_file():
            raise SystemExit(f"No results, see {run / 'unity.log'}")
        verify(result)
        process.check_returncode()


if __name__ == "__main__":
    main()
