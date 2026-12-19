"""Exercise the real Unity FBX importer without redistributing editor sample assets."""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile

from test_unity import ROOT, prepare


SAMPLES = (
    "com.unity.shadergraph/Samples~/ProductionReady/Common/Meshes/teapot.fbx",
    "com.unity.shadergraph/Samples~/ProductionReady/Common/Meshes/Rock_A_01.fbx",
    "com.unity.render-pipelines.high-definition/Samples~/MaterialSamples/Meshes/ConstructionLight_Low.fbx",
    "com.unity.render-pipelines.high-definition/Samples~/LensFlareSamples/SampleScene/Meshes/CeilingLamp_Lamp_01.fbx",
)

RUNNER = """
using System;
using System.Linq;
using System.IO;
using UnityEditor;
using UnityEngine;
using SceneReplay.Unity.Editor;

public static class FbxBenchmark
{
    public static void Run()
    {
        foreach (var file in Directory.GetFiles("Assets","*.fbx").OrderBy(x=>x))
        {
            var path = file.Replace((char)92,'/');
            var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            var original = source.GetComponentsInChildren<MeshFilter>(true);
            var meshes = original.Select(f=>f.sharedMesh).ToArray();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var report = UnityModelTask.Run(source,"{'hybrid':true,'steps':[],'minSilhouetteIoU':0.93}");
            var mapping = report["hybrid"];
            int fitted = (int)mapping["parametric"], raw = (int)mapping["preserved"];
            var worst = report["silhouetteIoU"].Min(v=>(float)v);
            Debug.Log($"FBX_RESULT {source.name} meshes={original.Length} triangles={meshes.Sum(m=>m.triangles.Length/3)} fit={fitted} raw={raw} minIoU={worst:F5} ms={watch.ElapsedMilliseconds}");
            if (!(bool)report["accepted"] || !original.Select(f=>f.sharedMesh).SequenceEqual(meshes) ||
                fitted+raw < original.Length || Selection.activeGameObject==source ||
                (source.name.StartsWith("merged-chair") && (fitted!=6 || raw!=0)) ||
                (source.name.StartsWith("hybrid-lamp") && (fitted!=2 || raw!=1)))
                throw new Exception("Hybrid regression on "+path+" "+report["verification"]);
            Undo.PerformUndo();
            UnityEngine.Object.DestroyImmediate(source);
        }
    }
}
"""


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--editor", required=True, type=Path)
    parser.add_argument("--fbx", action="append", type=Path, help="Replace editor samples with local static FBX files")
    args = parser.parse_args()
    editor = args.editor.resolve()
    packages = editor.parent / "Data/Resources/PackageManager/BuiltInPackages"
    files = [ROOT / "Samples/agent" / name for name in ("merged-chair.fbx", "hybrid-lamp.fbx")]
    files.extend(args.fbx or [packages / name for name in SAMPLES])
    if len({p.name.lower() for p in files}) != len(files) or any(p.suffix.lower() != ".fbx" for p in files):
        parser.error("Expected distinct FBX names")
    with tempfile.TemporaryDirectory(prefix="SceneReplayBench-") as tmp:
        project = Path(tmp)
        prepare(project)
        for path in files:
            shutil.copyfile(path, project / "Assets" / (path.stem + ".fbx"))
        scripts = project / "Assets/Editor"
        scripts.mkdir()
        (scripts / "FbxBenchmark.cs").write_text(RUNNER, encoding="utf-8")
        log = project / "benchmark.log"
        result = subprocess.run([str(editor), "-batchmode", "-nographics", "-quit", "-projectPath", tmp,
                                 "-executeMethod", "FbxBenchmark.Run", "-logFile", str(log)], timeout=600)
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
        rows = [s for s in lines if s.startswith("FBX_RESULT ")]
        print(*rows, sep="\n")
        if result.returncode or len(rows) != len(files):
            raise RuntimeError("\n".join(s[:600] for s in lines if "Exception" in s or "error CS" in s)[-2000:])


if __name__ == "__main__":
    main()
