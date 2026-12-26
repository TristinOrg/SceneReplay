"""Run SceneReplay package tests, Coplay editing and local FBX gates in isolated projects."""
import argparse
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


# Source-triangle shares that must pass an actual edit plus undo. Keep the
# industrial aggregate gate independent of the per-asset regression limits.
ASSET_FLOORS = {
    "CeilingLamp_Lamp_01.fbx": 1, "ConstructionLight.fbx": 0.60,
    "ConstructionLight_Low.fbx": 0.56, "m_PillarsBLD_pillarRND_01.fbx": 0.99,
    "platform_Turntable.fbx": 0.88, "SamplesSpotlightModel.fbx": 0.77,
    "FrameSide.fbx": 1, "FrameCorner.fbx": 1, "Panel.fbx": 1, "CubePanel.fbx": 0.75,
    "InfosStand.fbx": 0.76, "NameHolder.fbx": 1, "SamplesFixture.fbx": 1,
    "SamplesFloorSpotlight.fbx": 0.80, "TestBall.fbx": 1, "TestBall_Base.fbx": 1,
    "UnityMaterialBall.fbx": 0.057, "teapot.fbx": 0.87, "hybrid-lamp.fbx": 0.44,
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("editor", "provider", "server"):
        parser.add_argument("--" + flag, type=Path, required=True)
    parser.add_argument("--mcp-python", type=Path, default=Path(sys.executable))
    parser.add_argument("--character-fbx", type=Path, help="Optional meter-scale 17-bone T-pose fixture with a unique Smile 0-100 morph")
    parser.add_argument("--results", type=Path, help="Optional fresh directory for Unity logs and review images")
    args = parser.parse_args()
    editor = args.editor.resolve()
    provider = args.provider.resolve()
    server = args.server.resolve()
    python = args.mcp_python.resolve()
    for path in (editor, provider / "package.json", server, python):
        if not path.is_file():
            parser.error(f"Missing prerequisite: {path}")

    def run(*command, runtime=sys.executable):
        print("Running", *command, flush=True)
        subprocess.run([runtime, "-B", *command], cwd=ROOT, check=True)

    with tempfile.TemporaryDirectory(prefix="SceneReplayChecks-") as scratch:
        output = Path(scratch)
        if args.results:
            output = args.results.resolve()
            output.mkdir(parents=True, exist_ok=False)
        run(".github/scripts/validate_repository.py")
        run("-m", "unittest", "discover", "-s", "tools/tests")
        run("tools/test_mcp.py", "--editor", editor, "--provider", provider, "--server", server,
            "--project", output / "SceneReplayChecksMCP", "--equipment",
            *(["--character-fbx", args.character_fbx.resolve()] if args.character_fbx else []), runtime=python)
        limits = []
        for name, floor in ASSET_FLOORS.items():
            limits.extend(["--min-asset-probe", f"{name}={floor}", "--max-unverified-regions", f"{name}=0"])
        run("tools/benchmark_fbx.py", "--editor", editor, "--min-iou", "0.999",
            "--min-probe-coverage", "0.77", "--check-semantics", *limits)
        run("tools/test_unity.py", "--editor", editor, "--results", output, "--agent-smoke")
    print("All modeling checks passed.")


if __name__ == "__main__":
    main()
