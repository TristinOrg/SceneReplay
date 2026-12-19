"""Run SceneReplay package tests, Coplay editing and local FBX gates in isolated projects."""
import argparse
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("editor", "provider", "server"):
        parser.add_argument("--" + flag, type=Path, required=True)
    parser.add_argument("--mcp-python", type=Path, default=Path(sys.executable))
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
            "--project", output / "SceneReplayChecksMCP", "--equipment", runtime=python)
        run("tools/benchmark_fbx.py", "--editor", editor, "--min-iou", "0.999",
            "--min-probe-coverage", "0.27", "--min-asset-probe", "CeilingLamp_Lamp_01.fbx=0.87",
            "--min-asset-probe", "FrameSide.fbx=0.99", "--min-asset-probe", "FrameCorner.fbx=0.99",
            "--min-asset-probe", "Panel.fbx=0.99")
        run("tools/test_unity.py", "--editor", editor, "--results", output, "--agent-smoke")
    print("All modeling checks passed.")


if __name__ == "__main__":
    main()
