"""Exercise the real Unity FBX importer without redistributing editor sample assets."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import shutil
import statistics
import subprocess
import tempfile

if __package__:
    from .test_unity import ROOT, prepare
else:
    from test_unity import ROOT, prepare


FIXTURES = ("merged-chair.fbx", "hybrid-lamp.fbx")
REFERENCES = (
    "com.unity.shadergraph/Samples~/ProductionReady/Common/Meshes/teapot.fbx",
    "com.unity.shadergraph/Samples~/ProductionReady/Common/Meshes/Rock_A_01.fbx",
)

# Equipment and architectural samples ship with the local Editor. No asset is redistributed.
INDUSTRIAL = (
    "com.unity.render-pipelines.high-definition/Samples~/MaterialSamples/Meshes/ConstructionLight_Low.fbx",
    "com.unity.render-pipelines.high-definition/Samples~/MaterialSamples/Meshes/ConstructionLight.fbx",
    "com.unity.shadergraph/Samples~/ProductionReady/SRPCommon/Models/SamplesSpotlightModel.fbx",
    "com.unity.shadergraph/Samples~/ProductionReady/SRPCommon/Models/platform_Turntable.fbx",
    "com.unity.render-pipelines.high-definition/Samples~/LensFlareSamples/SampleScene/Meshes/m_PillarsBLD_pillarRND_01.fbx",
    "com.unity.render-pipelines.high-definition/Samples~/LensFlareSamples/SampleScene/Meshes/CeilingLamp_Lamp_01.fbx",
)

# Separate groups so the original six-asset industrial denominator stays comparable.
DISPLAY = tuple(
    f"com.unity.shadergraph/Samples~/ProductionReady/SRPCommon/Models/{name}.fbx"
    for name in ("CubePanel", "FrameCorner", "FrameSide", "InfosStand", "NameHolder", "Panel",
                 "SamplesFixture", "SamplesFloorSpotlight")
)
MATERIALS = (
    "com.unity.render-pipelines.core/Runtime/RenderPipelineResources/Mesh/UnityMaterialBall.fbx",
    "com.unity.render-pipelines.high-definition/Runtime/RenderPipelineResources/Mesh/TestBall.fbx",
    "com.unity.render-pipelines.high-definition/Runtime/RenderPipelineResources/Mesh/TestBall_Base.fbx",
)

RUNNER = """
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEditor;
using UnityEngine;
using SceneReplay.Unity;
using SceneReplay.Unity.Editor;
using Newtonsoft.Json.Linq;

public static class FbxBenchmark
{
    private static bool SameLayout(Mesh source,Mesh after)
    {
        if (source.vertexCount!=after.vertexCount || source.subMeshCount!=after.subMeshCount ||
            !source.colors.SequenceEqual(after.colors)) return false;
        for (int i=0;i<source.subMeshCount;i++)
            if (!source.GetTriangles(i).SequenceEqual(after.GetTriangles(i))) return false;
        var a = new List<Vector4>();
        var b = new List<Vector4>();
        for (int i=0;i<8;i++)
        {
            source.GetUVs(i,a);
            after.GetUVs(i,b);
            if (!a.SequenceEqual(b)) return false;
        }
        return true;
    }

    private static bool Probe(UnityShapeModel model,string id)
    {
        if (!model.TryGetTransform(id,out var t)) throw new Exception("Missing fitted node "+id);
        var filter=t.GetComponent<MeshFilter>();
        var renderer=t.GetComponent<MeshRenderer>();
        var materials=renderer.sharedMaterials;
        var source=filter.sharedMesh;
        var vertices=source.vertices;
        var read=JObject.Parse(UnityGeometryEdit.Run(model.gameObject,new JObject { ["nodeId"]=id }.ToString()));
        var geometry=read["geometry"];
        var edit=new JObject { ["nodeId"]=id };
        switch ((string)geometry["type"])
        {
            case "lowpoly/lathe-profile":
            case "lowpoly/profile-sweep":
                // Scale a complete authored profile, including profiles longer than 64 coordinates.
                var profile=(JArray)geometry["profile"].DeepClone();
                foreach (var point in profile) point["x"]=(float)point["x"]*0.99f;
                edit["profile"]=profile;
                break;
            case "lowpoly/profile-cage":
                var sections=(JArray)geometry["profileCageSections"].DeepClone();
                foreach (var section in sections) section["z"]=(float)section["z"]*1.01f;
                edit["profileCageSections"]=sections;
                break;
            case "lowpoly/frustum":
                edit["parameters"]=new JObject { ["topWidth"]=(float)geometry["parameters"]["topWidth"]*0.99f };
                break;
            case "lowpoly/extruded-profile":
                edit["parameters"]=new JObject { ["profileDepth"]=(float)geometry["parameters"]["profileDepth"]*1.01f };
                break;
            default: return false;
        }
        var preview=JObject.Parse(UnityGeometryEdit.Run(model.gameObject,new JObject { ["edits"]=new JArray(edit) }.ToString()));
        if (filter.sharedMesh!=source) throw new Exception("Preview modified "+id);
        UnityEditPreview.Apply(model.gameObject,(string)preview["ticket"]);
        var after=filter.sharedMesh;
        if (after==source || vertices.SequenceEqual(after.vertices) || !SameLayout(source,after) ||
            !renderer.sharedMaterials.SequenceEqual(materials))
            throw new Exception("Surface edit failed on "+id);
        Undo.PerformUndo();
        if (filter.sharedMesh!=source || !vertices.SequenceEqual(source.vertices) ||
            !JToken.DeepEquals(read["geometry"],JObject.Parse(UnityGeometryEdit.Run(model.gameObject,new JObject { ["nodeId"]=id }.ToString()))["geometry"]))
            throw new Exception("Undo failed on "+id);
        return true;
    }

    // Count input triangles by region. Output tessellation can differ from the input.
    private static JObject Coverage(GameObject source, JToken mapping, UnityShapeModel hybrid)
    {
        var parts = mapping["parts"].ToDictionary(p => (string)p["id"]);
        var bindings = hybrid.EnumerateSemantics().ToDictionary(p => p.Key,p => p.Value);
        var algorithms = new JObject();
        var reasons = new JObject();
        var verified = new JObject();
        int serial = 0, probedTriangles=0, probes=0;
        void Count(string id,int triangles)
        {
            var row = parts[id];
            parts.Remove(id);
            bool fitted = (string)row["mode"] == "parametric";
            if (fitted && (!hybrid.TryGetTransform(id,out var t) || !bindings.TryGetValue(t,out var meta) ||
                string.IsNullOrEmpty(meta.Geometry) || meta.ShapeType != (string)row["type"]))
                throw new Exception("Unbound parametric geometry "+id);
            if (fitted && Probe(hybrid,id))
            {
                probedTriangles+=triangles;
                probes++;
                string type = (string)row["type"];
                verified[type] = ((int?)verified[type] ?? 0)+triangles;
            }
            var table = fitted ? algorithms : reasons;
            var label = (string)row[fitted ? "type" : "reason"];
            table[label] = ((int?)table[label] ?? 0)+triangles;
        }
        void Visit(Transform t)
        {
            // Mirror the pre-order source IDs used by UnityHybridRecovery.
            string id = "m"+serial++;
            if (t.TryGetComponent<MeshFilter>(out var filter))
            {
                if (parts.ContainsKey(id+".raw")) Count(id+".raw",filter.sharedMesh.triangles.Length/3);
                else
                {
                    var scan = UnityMeshRegions.Inspect(t.gameObject,"unity:"+t.GetInstanceID());
                    foreach (var region in scan["regions"])
                        Count(id+"."+(string)region["id"],(int)region["triangles"]);
                }
            }
            foreach (Transform child in t) Visit(child);
        }
        Visit(source.transform);
        if (parts.Count != 0) throw new Exception("Unmatched region in hybrid report.");
        int retained = mapping["parts"].Where(p => (string)p["mode"]=="original")
            .Select(p => (string)(p["target"] ?? p["id"])).Distinct()
            .Sum(id => hybrid.TryGetTransform(id,out var t) ? t.GetComponent<MeshFilter>().sharedMesh.triangles.Length/3
                : throw new Exception("Missing retained mesh "+id));
        if (retained != reasons.Properties().Sum(p => (int)p.Value))
            throw new Exception("Retained triangles disagree with source mapping.");
        return new JObject { ["algorithms"]=algorithms, ["reasons"]=reasons, ["verifiedAlgorithms"]=verified,
            ["probeTriangles"]=probedTriangles, ["probes"]=probes };
    }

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
            watch.Stop();
            string name = Path.GetFileName(path);
            if (!(bool)report["accepted"] || !original.Select(f=>f.sharedMesh).SequenceEqual(meshes) ||
                fitted+raw < original.Length || Selection.activeGameObject==source ||
                (name=="merged-chair.fbx" && (fitted!=6 || raw!=0)) ||
                (name=="hybrid-lamp.fbx" && (fitted!=2 || raw!=1)))
                throw new Exception("Hybrid regression on "+path+" "+report["verification"]);
            var copy = Selection.activeGameObject;
            var row = Coverage(source,mapping,copy.GetComponent<UnityShapeModel>());
            row["name"] = name;
            row["editorVersion"] = Application.unityVersion;
            row["meshes"] = original.Length;
            row["triangles"] = meshes.Sum(m=>m.triangles.Length/3);
            row["outputTriangles"] = copy.GetComponentsInChildren<MeshFilter>(true).Sum(f=>f.sharedMesh.triangles.Length/3);
            row["fit"] = fitted;
            row["raw"] = raw;
            row["views"] = report["silhouetteIoU"];
            row["ms"] = watch.ElapsedMilliseconds;
            Debug.Log("FBX_RESULT "+row.ToString(Newtonsoft.Json.Formatting.None));
            Undo.PerformUndo();
            UnityEngine.Object.DestroyImmediate(source);
        }
    }
}
"""


def ratio(value):
    number = float(value)
    if not 0 <= number <= 1:
        raise argparse.ArgumentTypeError("Expected a ratio from 0 to 1")
    return number


def asset_floor(value):
    name, sep, amount = value.rpartition("=")
    if not sep or not name or Path(name).suffix.lower() != ".fbx":
        raise argparse.ArgumentTypeError("Expected NAME.fbx=RATIO")
    return name.lower(), ratio(amount)


def evaluate(rows, groups, min_coverage=0, min_iou=0.93, max_growth=None, min_probe_coverage=0, asset_floors=None):
    """Apply fidelity limits to every asset. Gate pooled coverage only on equipment or user models."""
    if not rows or len(rows) != len(groups) or {r["name"] for r in rows} != set(groups):
        raise ValueError("Missing, duplicate or unexpected benchmark results")
    totals = {}
    failures = []
    for row in rows:
        name = row["name"]
        group = groups[name]
        source = row["triangles"]
        editable = sum(row["algorithms"].values())
        residual = sum(row["reasons"].values())
        if source <= 0 or editable + residual != source or min(editable, residual) < 0 or row["outputTriangles"] <= 0:
            raise ValueError(f"{name}: inconsistent triangle counts")
        if len(row["views"]) != 4 or any(not 0 <= v <= 1 for v in row["views"]):
            raise ValueError(f"{name}: invalid view IoU")
        row.update(group=group, coverage=editable / source, minIoU=min(row["views"]),
                   triangleRatio=row["outputTriangles"] / source)
        if row["minIoU"] < min_iou:
            failures.append(f"{name}: worst view below {min_iou}")
        if max_growth is not None and row["triangleRatio"] > max_growth:
            failures.append(f"{name}: output/input triangle ratio exceeds {max_growth}")
        total = totals.setdefault(group, dict(assets=0, triangles=0, editable=0, minIoU=1))
        total["assets"] += 1
        total["triangles"] += source
        total["editable"] += editable
        probed = row.get("probeTriangles", 0)
        probes = row.get("probes", 0)
        verified = row.get("verifiedAlgorithms")
        if (not 0 <= probed <= editable or not 0 <= probes <= row.get("fit", probes) or
                bool(probes) != bool(probed) or
                (verified is not None and (sum(verified.values()) != probed or
                 any(not 0 <= count <= row["algorithms"].get(key, 0) for key, count in verified.items())))):
            raise ValueError(f"{name}: edit probe counts disagree with fitted regions")
        row["probeCoverage"] = probed / source
        floor = (asset_floors or {}).get(name.lower(), 0)
        if row["probeCoverage"] < floor:
            failures.append(f"{name}: verified edit coverage {row['probeCoverage']:.6f} below {floor}")
        total.setdefault("probeByAsset", {})[name] = row["probeCoverage"]
        total["probeTriangles"] = total.get("probeTriangles", 0) + probed
        total["probes"] = total.get("probes", 0) + row.get("probes", 0)
        total["minIoU"] = min(total["minIoU"], row["minIoU"])
    unknown = set(asset_floors or {}) - {name.lower() for name in groups}
    if unknown:
        raise ValueError(f"Unknown FBX names in edit gate: {sorted(unknown)}")
    for group, total in totals.items():
        total["coverage"] = total["editable"] / total["triangles"]
        total["probeCoverage"] = total["probeTriangles"] / total["triangles"]
        distribution = total["probeByAsset"]
        total["editedAssets"] = sum(value > 0 for value in distribution.values())
        total["minAssetProbe"] = min(distribution.values())
        total["medianAssetProbe"] = statistics.median(distribution.values())
        total["worstAssets"] = sorted(name for name, v in distribution.items() if v == total["minAssetProbe"])
        if group in ("industrial", "external") and total["probeCoverage"] < min_probe_coverage:
            failures.append(f"{group}: verified edit coverage below {min_probe_coverage}")
        if group in ("industrial", "external") and total["coverage"] < min_coverage:
            failures.append(f"{group}: editable source triangle coverage below {min_coverage}")
    return totals, failures


def sample_groups(packages, external):
    inputs = {"fixtures": [ROOT / "Samples/agent" / name for name in FIXTURES]}
    if external:
        inputs["external"] = external
    else:
        for group, paths in (("reference", REFERENCES), ("industrial", INDUSTRIAL),
                             ("display", DISPLAY), ("materials", MATERIALS)):
            inputs[group] = [packages / name for name in paths]
    return inputs


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--editor", required=True, type=Path)
    parser.add_argument("--fbx", action="append", type=Path, help="Replace editor samples with local static FBX files")
    parser.add_argument("--min-coverage", type=ratio, default=0,
                        help="Minimum pooled editable source triangle fraction on industrial or --fbx inputs")
    parser.add_argument("--min-probe-coverage", type=ratio, default=0,
                        help="Minimum verified edit/undo source triangle fraction on industrial or --fbx inputs")
    parser.add_argument("--min-asset-probe", type=asset_floor, action="append", default=[], metavar="NAME.fbx=RATIO",
                        help="Protect an individual case from regressions masked by pooled coverage. Repeat per file.")
    parser.add_argument("--min-iou", type=ratio, default=0.93, help="Worst of four views on every FBX (0.93 to 1)")
    parser.add_argument("--max-growth", type=float, help="Maximum output/input triangle ratio on each FBX")
    args = parser.parse_args()
    if args.min_iou < 0.93 or (args.max_growth is not None and
                               (not math.isfinite(args.max_growth) or args.max_growth <= 0)):
        parser.error("Require --min-iou >= 0.93 and a positive finite --max-growth")
    editor = args.editor.resolve()
    packages = editor.parent / "Data/Resources/PackageManager/BuiltInPackages"
    inputs = sample_groups(packages, args.fbx)
    files = [p for paths in inputs.values() for p in paths]
    groups = {p.stem + ".fbx": group for group, paths in inputs.items() for p in paths}
    if len({p.name.lower() for p in files}) != len(files) or any(p.suffix.lower() != ".fbx" for p in files):
        parser.error("Expected distinct FBX names")
    floors = dict(args.min_asset_probe)
    if len(floors) != len(args.min_asset_probe) or not set(floors) <= {name.lower() for name in groups}:
        parser.error("Use each --min-asset-probe model once and match the input filename")
    fingerprints = {}
    with tempfile.TemporaryDirectory(prefix="SceneReplayBench-") as tmp:
        project = Path(tmp)
        prepare(project)
        for path in files:
            target = project / "Assets" / (path.stem + ".fbx")
            shutil.copyfile(path, target)
            with target.open("rb") as stream:
                digest = hashlib.sha256()
                for block in iter(lambda: stream.read(1024 * 1024), b""):
                    digest.update(block)
                fingerprints[target.name] = digest.hexdigest()
        scripts = project / "Assets/Editor"
        scripts.mkdir()
        (scripts / "FbxBenchmark.cs").write_text(RUNNER, encoding="utf-8")
        log = project / "benchmark.log"
        result = subprocess.run([str(editor), "-batchmode", "-nographics", "-quit", "-projectPath", tmp,
                                 "-executeMethod", "FbxBenchmark.Run", "-logFile", str(log)], timeout=600)
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
        rows = [s for s in lines if s.startswith("FBX_RESULT ")]
        if result.returncode or len(rows) != len(files):
            raise RuntimeError("\n".join(s[:600] for s in lines if "Exception" in s or "error CS" in s)[-2000:])
    records = [json.loads(s.removeprefix("FBX_RESULT ")) for s in rows]
    totals, failures = evaluate(records, groups, args.min_coverage, args.min_iou, args.max_growth,
                                args.min_probe_coverage, floors)
    for row in records:
        row["sourceSha256"] = fingerprints[row["name"]]
        print("FBX_RESULT", json.dumps(row, sort_keys=True))
    print("FBX_SUMMARY", json.dumps(totals, sort_keys=True))
    if failures:
        raise SystemExit("\n".join(failures))


if __name__ == "__main__":
    main()
