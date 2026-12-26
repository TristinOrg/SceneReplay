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
            **{f"com.unity.modules.{name}": "1.0.0" for name in ("physics", "jsonserialize", "animation", "imgui", "imageconversion")},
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


def exercise_agent(project: Path, run: Path, editor: Path, timeout: int) -> None:
    """Use two fresh Editor processes, the actual menu bridge, and an independent GLB readback."""
    from scenereplay_glb_validate import _read_glb, validate_glb

    editor_dir = project / "Assets/Editor"
    editor_dir.mkdir(exist_ok=True)
    shutil.copy2(ROOT / "tools/SceneReplayAgentSmoke.cs", editor_dir)
    for script in ("DirectStretch", "NativeResume", "CheckedResume", "ResumeTrial",
                   "NativeStretchTask", "CheckedStretchTask"):
        shutil.copy2(ROOT / "tools/fixtures" / (script + ".cs"), editor_dir)
    shutil.copy2(ROOT / "Samples/three-consumer/examples/japanese-town.json", project / "town.json")
    for name in ("town-roof.json", "town-roof-name.json", "merged-chair.fbx", "hybrid-lamp.fbx"):
        shutil.copy2(ROOT / "Samples/agent" / name, project / name)
    for phase in ("Save", "Restore"):
        log = run / f"agent-{phase}.log"
        subprocess.run([
            str(editor.resolve()), "-batchmode", "-nographics", "-projectPath", str(project),
            "-executeMethod", f"SceneReplayAgentSmoke.{phase}", "-quit", "-logFile", str(log),
        ], timeout=timeout, check=True)
        if f"AGENT_PASS {phase}" not in log.read_text(encoding="utf-8", errors="replace"):
            raise SystemExit(f"Smoke step did not complete. See {log}")
    if "BOOKMARK_PASS Restore" not in log.read_text(encoding="utf-8", errors="replace"):
        raise SystemExit(f"Saved part bookmark not verified. See {log}")
    if "SCRIPT_PASS Restore" not in log.read_text(encoding="utf-8", errors="replace"):
        raise SystemExit(f"Saved script edit not verified. See {log}")
    resume = log.read_text(encoding="utf-8", errors="replace").splitlines()
    if "REWORK_RESULT cases=25 failures=" not in resume or "REWORK_EDITS 14" not in resume:
        raise SystemExit(f"Missing or failed saved-part comparison. See {log}")
    if "CHARACTER_PASS Restore" not in log.read_text(encoding="utf-8", errors="replace"):
        raise SystemExit(f"Character prefab reload not verified. See {log}")
    print("Character source and edited variant reloaded with skin, avatar, pose, proportions and expression.")
    shutil.copy2(project / "town.png", run / "edited-town.png")
    for name in ("house.json", "house.png", "house.glb"):
        shutil.copy2(project / name, run / name)
    for name in ("chair.json", "chair.png", "chair.glb", "fit.json", "regions.json"):
        shutil.copy2(project / name, run / name)
    for name in ("lamp.png", "lamp.glb", "lamp-map.json", "lamp-task.json", "lamp-result.json", "lamp-contacts.json"):
        shutil.copy2(project / name, run / name)
    lamp = validate_glb(run / "lamp.glb")
    if not lamp["valid"] or lamp["summary"]["meshes"] != 3:
        raise SystemExit(f"Invalid hybrid lamp: {lamp}")
    regions = json.loads((run / "regions.json").read_text(encoding="utf-8-sig"))["regions"]
    fits = json.loads((run / "fit.json").read_text(encoding="utf-8-sig"))["parts"]
    original = [r for r in regions if r["role"] == "furniture.back"]
    edited = [r for r in fits if r["role"] == "furniture.back"]
    if (len(original) != 1 or len(edited) != 1 or len(fits) != 6
            or sum(r["role"] == "furniture.leg" for r in fits) != 4
            or abs(edited[0]["size"][0] - 1.05 * original[0]["size"][0]) > 1e-5
            or any(not r["accepted"] or r["rms"] > 1e-5 for r in fits)):
        raise SystemExit("Merged chair roles or dimensions did not survive editing and reload.")
    chair = validate_glb(run / "chair.glb")
    if not chair["valid"] or chair["summary"]["meshes"] != 6:
        raise SystemExit(f"Invalid reconstructed chair: {chair}")
    house = validate_glb(run / "house.glb")
    if not house["valid"]:
        raise SystemExit(house["errors"])
    asset = run / "edited-town.glb"
    shutil.copy2(project / "town.glb", asset)
    report = validate_glb(asset)
    if not report["valid"]:
        raise SystemExit(report["errors"])
    document, _ = _read_glb(asset)
    roofs = [node for node in document["nodes"]
             if node.get("extras", {}).get("scenereplayNodeId") == "town.building.ramen.roof.front"]
    if len(roofs) != 1 or roofs[0]["name"] != "Modified roof":
        raise SystemExit("Missing or ambiguous exported roof binding.")
    primitive = document["meshes"][roofs[0]["mesh"]]["primitives"][0]
    positions = document["accessors"][primitive["attributes"]["POSITION"]]
    if abs(positions["max"][0] - positions["min"][0] - 1.5) > 1e-4:
        raise SystemExit("Roof width did not survive cross-session export.")
    print("Agent smoke passed:", report["summary"])


def history_inputs(folder: Path) -> list[Path]:
    """Snapshots of one scene, in filename order. Never copy scripts or .meta files."""
    files = sorted((p for p in folder.iterdir() if p.is_file() and p.suffix.lower() == ".unity"),
                   key=lambda p: p.name)
    if len(files) < 2:
        raise ValueError("Supply at least two ordered .unity snapshots of the same scene")
    return files


def exercise_history(project: Path, run: Path, editor: Path, timeout: int, folder: Path) -> None:
    history = project / "History"
    history.mkdir()
    for index, source in enumerate(history_inputs(folder)):
        shutil.copyfile(source, history / f"{index:08d}.unity")
    editor_dir = project / "Assets/Editor"
    editor_dir.mkdir(exist_ok=True)
    for name in ("NativeResume", "CheckedResume", "SceneHistoryTrial"):
        shutil.copy2(ROOT / "tools/fixtures" / (name + ".cs"), editor_dir)
    log = run / "scene-history.log"
    process = subprocess.run([
        str(editor.resolve()), "-batchmode", "-nographics", "-projectPath", str(project),
        "-executeMethod", "SceneHistoryTrial.Run", "-quit", "-logFile", str(log),
    ], timeout=timeout)
    results = [line for line in log.read_text(encoding="utf-8", errors="replace").splitlines()
               if line.startswith("REWORK_HISTORY ")]
    if len(results) != 1:
        raise SystemExit(f"Missing history results. See {log}")
    print(results[0])
    process.check_returncode()


def exercise_field(project: Path, run: Path, editor: Path, timeout: int, source: Path) -> None:
    """Run the fixed reference pair on a single local scene without importing its scripts."""
    if not source.is_file() or source.suffix.lower() != ".unity":
        raise ValueError("Supply one saved .unity scene")
    target = project / "Assets/Field.unity"
    shutil.copyfile(source, target)
    editor_dir = project / "Assets/Editor"
    editor_dir.mkdir(exist_ok=True)
    for name in ("NativeResume", "CheckedResume", "DirectStretch", "NativeField", "CheckedField", "FieldTrial"):
        shutil.copy2(ROOT / "tools/fixtures" / (name + ".cs"), editor_dir)
    log = run / "field.log"
    process = subprocess.run([
        str(editor.resolve()), "-batchmode", "-nographics", "-projectPath", str(project),
        "-executeMethod", "FieldTrial.Run", "-quit", "-logFile", str(log),
    ], timeout=timeout)
    if target.read_bytes() != source.read_bytes():
        raise SystemExit("The scene copy changed during the field trial")
    cases = [json.loads(s.removeprefix("FIELD_RESULT ")) for s in log.read_text(encoding="utf-8", errors="replace")
             .splitlines() if s.startswith("FIELD_RESULT ")]
    for case in cases:
        print("FIELD_RESULT", json.dumps(case, sort_keys=True))
    process.check_returncode()
    print("FIELD_SUMMARY", json.dumps(verify_field(cases), sort_keys=True))


def verify_field(cases: list[dict]) -> dict[str, dict[str, int]]:
    """Count observed decisions. Only a ready preview has an application outcome."""
    ready = {"clean", "unrelated", "late"}
    expected = {key: "ready" for key in ready}
    expected["stale"] = "review"
    expected.update({key: "invalid" for key in ("partial", "anchor", "uv", "faces", "refusal", "throw")})
    pairs = {(arm, key) for arm in ("checked", "native") for key in expected}
    if len(cases) != len(pairs) or {(c["arm"], c["case"]) for c in cases} != pairs:
        raise ValueError("Missing or duplicate field trial")
    if any("error" in c or c.get("decision") != expected[c["case"]] or type(c.get("ms")) not in (int, float)
           or not 0 <= c["ms"] < float("inf") for c in cases):
        raise ValueError("Invalid decision, elapsed time or failed field trial")
    totals = {arm: dict(review=0, invalid=0, applied=0, stale_at_apply=0) for arm in ("native", "checked")}
    for case in cases:
        key, outcome = case["case"], case["decision"]
        applied = case.get("applied")
        if applied is not ((key != "late") if key in ready else None):
            raise ValueError("Missing or inconsistent field application outcome")
        if outcome == "ready":
            outcome = "applied" if applied else "stale_at_apply"
        totals[case["arm"]][outcome] += 1
    return totals


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", type=Path, required=True)
    parser.add_argument("--results", type=Path, default=ROOT / "Library/SceneReplayTests")
    parser.add_argument("--timeout", type=int, default=900)
    parser.add_argument("--agent-smoke", action="store_true", help="Also exercise two Editor sessions and exported GLB")
    parser.add_argument("--scene-history", type=Path,
                        help="Directory of snapshots of one scene in filename order, tested without project scripts")
    parser.add_argument("--field-scene", type=Path, help="Compare delayed edits on a built-in Cube in a scene copy")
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
        if args.agent_smoke:
            exercise_agent(project, run, args.editor, args.timeout)
        if args.scene_history:
            exercise_history(project, run, args.editor, args.timeout, args.scene_history)
        if args.field_scene:
            exercise_field(project, run, args.editor, args.timeout, args.field_scene)


if __name__ == "__main__":
    main()
