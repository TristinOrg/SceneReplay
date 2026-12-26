"""Exercise the real Unity FBX importer without redistributing editor sample assets."""
import argparse
import hashlib
import json
import math
import os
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

    // Test the actual rendered vertex stream, including seam copies in hybrid bindings.
    // Coordinates are mesh-local. A sweep's profile X follows a different frame at each bend.
    // A measured oval can extend beyond the circular control radius. Validate
    // each source sample against the transported X direction of its own station.
    private static Vector3[] ExpectedSweep(JObject geometry,UnitySurfaceBinding surface,Vector3[] before)
    {
        var path=geometry["path"].Select(p=>new Vector3((float)p["x"],(float)p["y"],(float)p["z"])).ToArray();
        var axis=new Vector3[path.Length];
        var previous=Vector3.zero;
        for (int j=0;j<path.Length;j++)
        {
            var tangent=(path[Math.Min(j+1,path.Length-1)]-path[Math.Max(j-1,0)]).normalized;
            var normal=j==0 ? Vector3.Cross(tangent,Mathf.Abs(tangent.y)<0.95f?Vector3.up:Vector3.right)
                : Quaternion.FromToRotation(previous,tangent)*axis[j-1];
            axis[j]=Vector3.ProjectOnPlane(normal,tangent).normalized;
            previous=tangent;
        }
        using var binding=new SerializedObject(surface);
        var mapping=binding.FindProperty("mapping");
        int width=binding.FindProperty("sweepWidth").intValue;
        if (width!=geometry["profile"].Count() || mapping.arraySize!=before.Length)
            throw new Exception("Sweep coverage differs from source");
        var expected=new Vector3[before.Length];
        for (int i=0;i<before.Length;i++)
        {
            int j=mapping.GetArrayElementAtIndex(i).intValue/width;
            expected[i]=axis[j]*(-0.01f*Vector3.Dot(before[i]-path[j],axis[j]));
        }
        return expected;
    }

    private static JObject Measure(string id,JObject geometry,Mesh baseline,Mesh after,UnitySurfaceBinding binding)
    {
        var before=baseline.vertices;
        var next=after.vertices;
        string type=(string)geometry["type"];
        float size=baseline.bounds.size.magnitude;
        float tolerance=size*0.00007f; // Includes the 5e-5 source-to-control correspondence tolerance.
        float peak=0, variation=0;
        bool sampled=type=="lowpoly/profile-sweep" && binding!=null && binding.UsesSweepSamples;
        var sweep=sampled?ExpectedSweep(geometry,binding,before):null;
        float requested=!sampled && type=="lowpoly/profile-sweep" ?
            geometry["profile"].Max(p=>Mathf.Abs((float)p["x"]))*0.01f : 0;
        var distances=new float[before.Length];
        for (int i=0;i<before.Length;i++)
        {
            var p=before[i];
            var delta=next[i]-p;
            var expected=sampled?sweep[i]:Vector3.zero;
            switch (type)
            {
                case "lowpoly/lathe-profile": expected=new Vector3(-0.01f*p.x,0,-0.01f*p.z); break;
                case "lowpoly/profile-cage": expected.z=0.01f*p.z; break;
                case "lowpoly/frustum": if (p.y>0) expected.x=-0.01f*p.x; break;
                case "lowpoly/extruded-profile":
                    expected.z=Mathf.Sign(p.z)*(float)geometry["parameters"]["profileDepth"]*0.005f;
                    break;
            }
            if (!float.IsFinite(delta.sqrMagnitude) ||
                ((sampled || type!="lowpoly/profile-sweep") && (delta-expected).magnitude>tolerance))
                throw new Exception("Unexpected vertex displacement "+id+" at "+i);
            requested=Mathf.Max(requested,expected.magnitude);
            distances[i]=delta.magnitude;
            peak=Mathf.Max(peak,distances[i]);
            variation=Mathf.Max(variation,(delta-(next[0]-before[0])).magnitude);
        }
        if (!float.IsFinite(size) || size<=0 || !float.IsFinite(requested) || requested<=0 ||
            peak<requested*0.5f || Mathf.Abs(peak-requested)>tolerance || variation<peak*0.01f)
            throw new Exception("Missing or inconsistent geometric deformation "+id);

        static double Dot(Vector3 a,Vector3 b) => (double)a.x*b.x+(double)a.y*b.y+(double)a.z*b.z;
        int moved=0;
        var indices=baseline.triangles;
        double minArea=double.PositiveInfinity, minCos=1;
        for (int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i], b=indices[i+1], c=indices[i+2];
            Vector3 Normal(Vector3[] v) => Vector3.Cross((v[b]-v[a])/size,(v[c]-v[a])/size);
            var old=Normal(before);
            var changed=Normal(next);
            double area=Dot(old,old), newArea=Dot(changed,changed), dot=Dot(old,changed);
            if (!(area>0 && newArea>area*1e-12 && dot>0) || double.IsInfinity(newArea))
                throw new Exception("Degenerate or flipped triangle "+id+" at "+(i/3));
            minArea=Math.Min(minArea,Math.Sqrt(newArea/area));
            minCos=Math.Min(minCos,dot/Math.Sqrt(area*newArea));
            if (Mathf.Max(distances[a],Mathf.Max(distances[b],distances[c]))>peak*0.0001f) moved++;
        }
        if (moved==0) throw new Exception("No rendered triangles changed "+id);
        return new JObject { ["id"]=id, ["type"]=type, ["outputTriangles"]=indices.Length/3,
            ["movedTriangles"]=moved, ["maxDisplacement"]=peak, ["minAreaRatio"]=minArea, ["minNormalCos"]=minCos };
    }

    private static JObject Probe(UnityShapeModel model,string id)
    {
        if (!model.TryGetTransform(id,out var t)) throw new Exception("Missing fitted node "+id);
        var filter=t.GetComponent<MeshFilter>();
        var renderer=t.GetComponent<MeshRenderer>();
        var materials=renderer.sharedMaterials;
        var source=filter.sharedMesh;
        var matrix=t.localToWorldMatrix;
        string query=new JObject { ["nodeId"]=id }.ToString();
        JObject Read() => (JObject)JObject.Parse(UnityGeometryEdit.Run(model.gameObject,query))["geometry"];
        var geometry=Read();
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
            default: return null;
        }
        var expected=(JObject)geometry.DeepClone();
        expected.Merge(JObject.Parse(edit.ToString()),new JsonMergeSettings { MergeArrayHandling=MergeArrayHandling.Replace });
        expected.Remove("nodeId");
        if (JToken.DeepEquals(expected,geometry)) throw new Exception("No-op probe "+id);
        var baseline=UnityEngine.Object.Instantiate(source);
        try
        {
            bool Intact() => filter.sharedMesh==source && t.localToWorldMatrix.Equals(matrix) &&
                renderer.sharedMaterials.SequenceEqual(materials) && SameLayout(baseline,source) &&
                source.vertices.SequenceEqual(baseline.vertices) && source.normals.SequenceEqual(baseline.normals) &&
                source.tangents.SequenceEqual(baseline.tangents) && JToken.DeepEquals(geometry,Read());
            var preview=JObject.Parse(UnityGeometryEdit.Run(model.gameObject,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            if (!Intact()) throw new Exception("Preview modified "+id);
            UnityEditPreview.Apply(model.gameObject,(string)preview["ticket"]);
            JObject measured;
            try
            {
                var after=filter.sharedMesh;
                if (after==source || !SameLayout(baseline,after) || !t.localToWorldMatrix.Equals(matrix) ||
                    !renderer.sharedMaterials.SequenceEqual(materials) || !JToken.DeepEquals(expected,Read()))
                    throw new Exception("Surface or coordinate readback failed on "+id);
                measured=Measure(id,geometry,baseline,after,t.GetComponent<UnitySurfaceBinding>());
            }
            finally { Undo.PerformUndo(); }
            if (!Intact()) throw new Exception("Undo failed on "+id);
            return measured;
        }
        finally { UnityEngine.Object.DestroyImmediate(baseline); }
    }

    // Count input triangles by region. Output tessellation can differ from the input.
    private static JObject Coverage(GameObject source, JToken mapping, UnityShapeModel hybrid)
    {
        var parts = mapping["parts"].ToDictionary(p => (string)p["id"]);
        var bindings = hybrid.EnumerateSemantics().ToDictionary(p => p.Key,p => p.Value);
        var algorithms = new JObject();
        var reasons = new JObject();
        var verified = new JObject();
        var checks = new JArray();
        int serial = 0, probedTriangles=0, probes=0;
        void Count(string id,int triangles)
        {
            var row = parts[id];
            parts.Remove(id);
            bool fitted = (string)row["mode"] == "parametric";
            if (fitted && (!hybrid.TryGetTransform(id,out var t) || !bindings.TryGetValue(t,out var meta) ||
                string.IsNullOrEmpty(meta.Geometry) || meta.ShapeType != (string)row["type"]))
                throw new Exception("Unbound parametric geometry "+id);
            var check = fitted ? Probe(hybrid,id) : null;
            if (check!=null)
            {
                check["sourceTriangles"]=triangles;
                check["method"]=row["polarCaps"]!=null ? "polar-caps" :
                    row["measuredRings"]!=null ? "measured-rings" :
                    row["sampledShell"]!=null ? "sampled-shell" :
                    row["sampledCage"]!=null ? "sampled-cage" : (string)row["type"];
                checks.Add(check);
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
                    var scan = UnityMeshRegions.Inspect(t.gameObject,"unity:"+t.GetInstanceID(),retainDegenerate:true);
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
            ["probeTriangles"]=probedTriangles, ["probes"]=probes, ["editChecks"]=checks };
    }

    // Length controls are an independent edit path. Keep counts out of source-triangle coverage.
    private static JObject CheckSpans(GameObject root,string name)
    {
        var rows=new JArray();
        int index=0;
        var axes=JObject.Parse(Environment.GetEnvironmentVariable("SCENEREPLAY_MODULES")??"{}");
        bool anchored=Environment.GetEnvironmentVariable("SCENEREPLAY_CHECK_SPANS")=="low";
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            int mesh=index++;
            string focus="unity:"+filter.transform.GetInstanceID();
            var stamp=UnitySelectionStamp.Capture(root);
            JObject plan;
            try
            {
                var query=new JObject { ["action"]="inspect", ["focus"]=focus };
                if (axes[name]!=null) { query["axis"]=axes[name]; query["full"]=true; }
                var inspect=UnitySpanRecovery.Run(root,query);
                if (!(bool)inspect["available"])
                {
                    if (axes[name]!=null) Debug.Log("MODULE_REJECT "+name+" no matching planes");
                    continue;
                }
                var request=new JObject { ["action"]="preview", ["focus"]=focus, ["factor"]=anchored?1.2:1.35 };
                if (anchored)
                {
                    if (axes[name]!=null) request["full"]=true;
                    var run=inspect["candidates"][0];
                    request["axis"]=run["axis"];
                    request["interval"]=new JArray(run["low"],run["high"]);
                    request["anchor"]="low";
                }
                plan=UnitySpanRecovery.Run(root,request);
            }
            catch (ArgumentException ex) when (ex.Message.StartsWith("shape.span.",StringComparison.Ordinal) ||
                ex.Message.StartsWith("shape.mesh.",StringComparison.Ordinal))
            {
                if (axes[name]!=null) Debug.Log("MODULE_REJECT "+name+" "+ex.Message);
                if (UnitySelectionStamp.Capture(root)!=stamp) throw new Exception("Rejected span modified source");
                continue;
            }
            if (UnitySelectionStamp.Capture(root)!=stamp) throw new Exception("Span preview modified source");
            var source=filter.sharedMesh;
            var positions=source.vertices;
            var materials=filter.GetComponent<MeshRenderer>().sharedMaterials;
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            try
            {
                var after=filter.sharedMesh;
                var info=plan["span"];
                float high=(float)info["highDelta"],low=(float)info["lowDelta"];
                if ((anchored ? low!=0 : low!=-high) || high<=0 ||
                    !filter.GetComponent<MeshRenderer>().sharedMaterials.SequenceEqual(materials))
                    throw new Exception("Span shifted the wrong endpoint or changed a material");
                int axis="xyz".IndexOf((string)info["axis"],StringComparison.Ordinal);
                if (after==source || !SameLayout(source,after) || !positions.SequenceEqual(source.vertices) ||
                    !after.tangents.SequenceEqual(source.tangents) || !after.normals.SequenceEqual(source.normals))
                    throw new Exception("Span surface readback failed");
                var next=after.vertices;
                foreach (int i in source.triangles.Distinct())
                {
                    var expected=positions[i];
                    expected[axis]+=expected[axis]<=(float)info["low"]?low:high;
                    if (!expected.Equals(next[i])) throw new Exception("Span vertex discrepancy");
                }
                rows.Add(new JObject { ["mesh"]=mesh, ["axis"]=info["axis"], ["rails"]=info["rails"],
                    ["before"]=info["length"], ["after"]=info["measuredLength"], ["anchor"]=info["anchor"] });
            }
            finally { Undo.PerformUndo(); }
            if (UnitySelectionStamp.Capture(root)!=stamp || filter.sharedMesh!=source)
                throw new Exception("Span undo failed");
        }
        return new JObject { ["checks"]=rows };
    }

    // Cross-check an untouched project asset against the independently instantiated hybrid.
    // Unknown roles are valid. Invented evidence, misplaced region IDs and lost faces are not.
    private static JObject CheckSemantics(GameObject asset,JToken mapping,int triangles)
    {
        var pending=mapping["parts"].ToDictionary(p=>(string)p["id"]);
        int total=pending.Count,offset=0,faces=0,known=0,ambiguous=0;
        do
        {
            var page=UnitySemanticScan.Run(asset,new JObject { ["offset"]=offset,["maxParts"]=256 });
            if (!(bool)page["asset"] || page["skipped"].Any() || (int)page["total"]!=total ||
                !page["parts"].Any() || (int)page["offset"]!=offset)
                throw new Exception("Incomplete semantic inventory: "+asset.name);
            foreach (var part in page["parts"])
            {
                string id=(string)part["id"];
                if (!pending.Remove(id,out var actual) || (string)actual["mode"]!=(string)part["route"] ||
                    ((string)part["route"]=="parametric" ?
                        (string)part["nodeId"]!=id || (string)actual["type"]!=(string)part["type"] :
                        (string)actual["target"]!=(string)part["residualId"] || part["reason"]==null))
                    throw new Exception("Semantic route mismatch: "+asset.name+" "+id);
                bool conflict=(bool)part["ambiguous"];
                if (conflict) ambiguous++;
                if ((string)part["role"]!="unknown")
                {
                    var best=part["candidates"].First;
                    if (conflict || best==null || (string)best["role"]!=(string)part["role"] ||
                        !best["evidence"].Any() || !((float)part["confidence"]>0 && (float)part["confidence"]<=1))
                        throw new Exception("Unsupported semantic label: "+asset.name+" "+id);
                    known++;
                }
                faces+=(int)part["triangles"];
                offset++;
            }
            if ((bool)page["truncated"]!=(offset<total)) throw new Exception("Invalid semantic cursor: "+asset.name);
        } while (offset<total);
        if (pending.Count!=0 || faces!=triangles) throw new Exception("Semantic coverage mismatch: "+asset.name);
        return new JObject { ["regions"]=total,["labeled"]=known,["ambiguous"]=ambiguous };
    }

    public static void Run()
    {
        foreach (var file in Directory.GetFiles("Assets","*.fbx").OrderBy(x=>x))
        {
            var path = file.Replace((char)92,'/');
            var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            var original = source.GetComponentsInChildren<MeshFilter>(true);
            var meshes = original.Select(f=>f.sharedMesh).ToArray();
            var spans=Environment.GetEnvironmentVariable("SCENEREPLAY_CHECK_SPANS") is "1" or "low" ? CheckSpans(source,Path.GetFileName(path)) : null;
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
            if (spans!=null) row["spans"]=spans;
            row["name"] = name;
            row["editorVersion"] = Application.unityVersion;
            row["meshes"] = original.Length;
            row["triangles"] = meshes.Sum(m=>m.triangles.Length/3);
            row["outputTriangles"] = copy.GetComponentsInChildren<MeshFilter>(true).Sum(f=>f.sharedMesh.triangles.Length/3);
            if (Environment.GetEnvironmentVariable("SCENEREPLAY_CHECK_SEMANTICS")=="1")
                row["semantics"]=CheckSemantics(AssetDatabase.LoadAssetAtPath<GameObject>(path),mapping,(int)row["triangles"]);
            row["fit"] = fitted;
            row["raw"] = raw;
            row["views"] = report["silhouetteIoU"];
            row["ms"] = watch.ElapsedMilliseconds;
            Debug.Log("FBX_RESULT "+row.ToString(Newtonsoft.Json.Formatting.None));
            Undo.PerformUndo();
            // The runner owns this isolated project. Release retained mesh buffers before importing more cases.
            Undo.ClearAll();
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


def asset_limit(value):
    name, sep, amount = value.rpartition("=")
    if not sep or Path(name).suffix.lower() != ".fbx" or not amount.isascii() or not amount.isdigit():
        raise argparse.ArgumentTypeError("Expected NAME.fbx=COUNT with a nonnegative integer")
    return name.lower(), int(amount)


def _validate_checks(row):
    """Reconcile evidence per edited region. Never substitute moved output faces for input weights."""
    checks = row["editChecks"]
    ids = set()
    by_type, methods = {}, {}
    output = moved = 0
    for check in checks:
        node, shape, method = check["id"], check["type"], check["method"]
        source, faces, changed = check["sourceTriangles"], check["outputTriangles"], check["movedTriangles"]
        quality = (check["maxDisplacement"], check["minAreaRatio"], check["minNormalCos"])
        if (not node or node in ids or not shape or not method or
                any(type(n) is not int or n <= 0 for n in (source, faces, changed)) or changed > faces or
                any(not math.isfinite(v) or v <= 0 for v in quality) or
                check["minAreaRatio"] <= 1e-6 or check["minNormalCos"] > 1):
            raise ValueError(f"{row['name']}: invalid geometry evidence for {node}")
        ids.add(node)
        by_type[shape] = by_type.get(shape, 0) + source
        methods[method] = methods.get(method, 0) + source
        output += faces
        moved += changed
    if (len(ids) != row["probes"] or by_type != row["verifiedAlgorithms"] or
            output > row["outputTriangles"]):
        raise ValueError(f"{row['name']}: geometry evidence disagrees with probe totals")
    row.update(verifiedMethods=methods, testedOutputTriangles=output, movedOutputTriangles=moved)


def evaluate(rows, groups, min_coverage=0, min_iou=0.93, max_growth=None, min_probe_coverage=0,
             asset_floors=None, max_unverified_regions=None, check_semantics=False):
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
        if (source <= 0 or editable + residual != source or row["outputTriangles"] <= 0 or
                any(type(n) is not int or n < 0 for n in (*row["algorithms"].values(), *row["reasons"].values()))):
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
        if check_semantics:
            semantic = row.get("semantics")
            counts = ("regions", "labeled", "ambiguous")
            if (not isinstance(semantic, dict) or any(type(semantic.get(k)) is not int or semantic[k] < 0 for k in counts)
                    or semantic["regions"] != row["fit"] + row["raw"] or semantic["regions"] == 0
                    or semantic["labeled"] + semantic["ambiguous"] > semantic["regions"]):
                raise ValueError(f"{name}: missing or inconsistent semantic inventory")
            inventory = total.setdefault("semantics", dict.fromkeys(counts, 0))
            for key in counts:
                inventory[key] += semantic[key]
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
        if "editChecks" in row:
            _validate_checks(row)
            methods = total.setdefault("verifiedMethods", {})
            for method, count in row["verifiedMethods"].items():
                methods[method] = methods.get(method, 0) + count
            for key in ("testedOutputTriangles", "movedOutputTriangles"):
                total[key] = total.get(key, 0) + row[key]
        if verified is not None:
            table = total.setdefault("algorithmCoverage", {})
            for shape, count in row["algorithms"].items():
                entry = table.setdefault(shape, dict(fittedTriangles=0, probeTriangles=0))
                entry["fittedTriangles"] += count
                entry["probeTriangles"] += verified.get(shape, 0)
        limit = (max_unverified_regions or {}).get(name.lower())
        if "fit" in row:
            row["unverifiedRegions"] = row["fit"] - probes
            total["unverifiedRegions"] = total.get("unverifiedRegions", 0) + row["unverifiedRegions"]
            if limit is not None and row["unverifiedRegions"] > limit:
                failures.append(f"{name}: {row['unverifiedRegions']} fitted regions without verified edits exceeds {limit}")
        elif limit is not None:
            raise ValueError(f"{name}: missing fitted region count")
        floor = (asset_floors or {}).get(name.lower(), 0)
        if row["probeCoverage"] < floor:
            failures.append(f"{name}: verified edit coverage {row['probeCoverage']:.6f} below {floor}")
        total.setdefault("probeByAsset", {})[name] = row["probeCoverage"]
        total["probeTriangles"] = total.get("probeTriangles", 0) + probed
        if "spans" in row:
            checks = row["spans"]["checks"]
            if (len({entry["mesh"] for entry in checks}) != len(checks) or any(
                    entry["axis"] not in ("x", "y", "z") or entry["rails"] < 2 or not 0 < entry["before"] < entry["after"]
                    or entry.get("anchor", "center") not in ("low", "center")
                    or not math.isclose(entry["after"], (1.2 if entry.get("anchor") == "low" else 1.35)
                                        * entry["before"], rel_tol=0.0001)
                    for entry in checks)):
                raise ValueError(f"{name}: inconsistent span measurements")
            total["spanEdits"] = total.get("spanEdits", 0) + len(checks)
            total["spanAssets"] = total.get("spanAssets", 0) + bool(checks)
            total["combinedEditedAssets"] = total.get("combinedEditedAssets", 0) + bool(checks or probes)
        total["probes"] = total.get("probes", 0) + row.get("probes", 0)
        total["minIoU"] = min(total["minIoU"], row["minIoU"])
    unknown = (set(asset_floors or {}) | set(max_unverified_regions or {})) - {name.lower() for name in groups}
    if unknown:
        raise ValueError(f"Unknown FBX names in edit gate: {sorted(unknown)}")
    for group, total in totals.items():
        total["coverage"] = total["editable"] / total["triangles"]
        total["probeCoverage"] = total["probeTriangles"] / total["triangles"]
        for entry in total.get("algorithmCoverage", {}).values():
            entry["probeCoverage"] = entry["probeTriangles"] / total["triangles"]
            fitted = entry["fittedTriangles"]
            entry["verifiedFraction"] = entry["probeTriangles"] / fitted if fitted else 0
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


def external_files(directory, expected=None):
    """Use every FBX in one flat folder and fail closed on an incomplete collection."""
    if not directory.is_dir():
        raise ValueError(f"Missing asset directory: {directory}")
    files = sorted((p for p in directory.iterdir() if p.suffix.lower() == ".fbx" and p.is_file()),
                   key=lambda p: p.name.casefold())
    if not files or (expected is not None and len(files) != expected):
        raise ValueError(f"Found {len(files)} FBX files, expected {expected or 'a nonempty set'}")
    return files


def sample_groups(packages, external):
    inputs = {"fixtures": [ROOT / "Samples/agent" / name for name in FIXTURES]}
    if external:
        inputs["external"] = external
    else:
        for group, paths in (("reference", REFERENCES), ("industrial", INDUSTRIAL),
                             ("display", DISPLAY), ("materials", MATERIALS)):
            inputs[group] = [packages / name for name in paths]
    return inputs


def radius_inputs(manifest, script_trials=False):
    """One radius task, one duplicate control and optionally one stretch per FBX."""
    tasks = []
    labels = {"x", "y", "z", "reject", "pair"}
    if script_trials:
        labels.add("stretch")
    seen = set()
    for line in manifest.read_text(encoding="utf-8-sig").splitlines():
        if not line.strip():
            continue
        name, label = line.rsplit(maxsplit=1)
        key = (name.casefold(), label if label in {"pair", "stretch"} else "radius")
        if (Path(name).name != name or any(c in name for c in "/\\:") or name in {".", ".."}
                or label not in labels or key in seen):
            raise ValueError(f"Invalid or duplicate radius task: {line}")
        seen.add(key)
        tasks.append((name, label))
    if not tasks:
        raise ValueError("Empty radius manifest")
    return tasks


def radius_summary(tasks, rows, script_trials=False):
    arms = ("guarded" if script_trials else "agent", "direct")
    expected = {(n, label, arm) for n, label in tasks for arm in arms}
    if len(rows) != len(expected) or {(r["name"], r["label"], r["arm"]) for r in rows} != expected:
        raise ValueError("Missing, unexpected or duplicate trial")
    result = {}
    for arm in arms:
        subset = [r for r in rows if r["arm"] == arm]
        counts = dict(editable=0, controls=0, passed=0, refused=0, correctRefusal=0, unsafe=0, error=0, calls=0)
        if script_trials:
            counts["unsupported"] = 0
        for row in subset:
            editable = row["label"] in {"x", "y", "z", "stretch"}
            counts["editable" if editable else "controls"] += 1
            status = row["status"]
            allowed = {"pass", "refused"} if editable else {"correctRefusal"}
            if script_trials:
                allowed.add("unsupported")
            calls = {"error": (0, 1, 2), "unsupported": (0,), "pass": (2,), "correctRefusal": (1,)}
            if status not in allowed | {"error", "unsafe"} or row["calls"] not in calls.get(status, (1, 2)):
                raise ValueError("Invalid trial result")
            counts["passed" if status == "pass" else status] += 1
            counts["calls"] += row["calls"]
        result[arm] = counts
    return result


def transfer_summary(names, rows):
    """Require one observation per arm and asset, including refused or failed trials."""
    arms = ("index", "reference", "guarded")
    statuses = ("pass", "wrongTarget", "refused", "unsafe", "error")
    expected = {(name, arm): i % 2 == 1 for i, name in enumerate(names) for arm in arms}
    if not names or len(expected) != len(names) * len(arms) or len(rows) != len(expected):
        raise ValueError("Missing or duplicate transfer trial")
    totals = {arm: dict.fromkeys((*statuses, "rollbacks", "assignments", "undos"), 0) for arm in arms}
    for row in rows:
        arm = row.get("arm")
        key = (row.get("name"), arm)
        if key not in expected or row.get("swapped") is not expected.pop(key):
            raise ValueError("Unexpected, duplicate or misordered transfer case")
        status, times, undos = row.get("status"), row.get("ms"), row.get("undos")
        assigned, rollback = row.get("assignments"), row.get("rollbacks")
        if (status not in statuses or type(assigned) is not int or assigned != int(arm != "index")
                or not isinstance(times, list) or len(times) > 2
                or any(type(t) not in (int, float) or not math.isfinite(t) or t < 0 for t in times)
                or type(undos) is not int or not 0 <= undos <= len(times)):
            raise ValueError("Invalid transfer measurements")
        if status == "pass" and (undos != 2 or arm != "index" and rollback is not True):
            raise ValueError("Missing replay, undo or rollback evidence")
        if status == "wrongTarget" and (arm != "index" or not row["swapped"] or undos != 1 or len(times) != 1):
            raise ValueError("Unexpected wrong target or missing undo")
        if rollback is not None and (arm == "index" or type(rollback) is not bool):
            raise ValueError("Invalid rollback result")
        totals[arm][status] += 1
        totals[arm]["rollbacks"] += int(rollback is True)
        totals[arm]["assignments"] += assigned
        totals[arm]["undos"] += undos
    return totals


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--editor", required=True, type=Path)
    sources = parser.add_mutually_exclusive_group()
    sources.add_argument("--fbx", action="append", type=Path, help="Replace editor samples with local static FBX files")
    sources.add_argument("--fbx-dir", type=Path, help="Check every .fbx in one directory, excluding subdirectories")
    sources.add_argument("--radius-tasks", type=Path, help="Paired direct-script and agent trial. Lines: FBX-stem x|y|z|pair|reject")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--script-transfer", action="store_true",
                       help="Compare index, native reference and role assignment on stretch tasks only")
    modes.add_argument("--script-trials", action="store_true",
                        help="With --radius-tasks, compare identical scripts bare and guarded. Also accepts stretch "
                             "(increase local Y by 20 percent, low end fixed). Guard receives the declared axis.")
    parser.add_argument("--expect-assets", type=int, help="Require exactly this many FBX inputs in --fbx-dir")
    parser.add_argument("--min-coverage", type=ratio, default=0,
                        help="Minimum pooled editable source triangle fraction on industrial or --fbx inputs")
    parser.add_argument("--min-probe-coverage", type=ratio, default=0,
                        help="Minimum verified edit/undo source triangle fraction on industrial or --fbx inputs")
    parser.add_argument("--min-asset-probe", type=asset_floor, action="append", default=[], metavar="NAME.fbx=RATIO",
                        help="Protect an individual case from regressions masked by pooled coverage. Repeat per file.")
    parser.add_argument("--max-unverified-regions", type=asset_limit, action="append", default=[], metavar="NAME.fbx=COUNT",
                        help="Limit fitted regions lacking a verified edit on one model. Failed edits always abort.")
    parser.add_argument("--min-iou", type=ratio, default=0.93, help="Worst of four views on every FBX (0.93 to 1)")
    spans = parser.add_mutually_exclusive_group()
    spans.add_argument("--anchored-spans", action="store_true",
                       help="Keep the low end fixed and extend the longest detected straight run by 20 percent")
    spans.add_argument("--check-spans", action="store_true",
                        help="Also verify straight sections by extending them by 35 percent, then undo")
    parser.add_argument("--module-axis", action="append", default=[], metavar="NAME.fbx=x",
                        help="With --anchored-spans, require a two-plane middle module along this local axis")
    parser.add_argument("--check-semantics", action="store_true",
                        help="Require complete region inventories and matching semantic routes on every asset")
    parser.add_argument("--max-growth", type=float, help="Maximum output/input triangle ratio on each FBX")
    args = parser.parse_args()
    if args.min_iou < 0.93 or (args.max_growth is not None and
                               (not math.isfinite(args.max_growth) or args.max_growth <= 0)):
        parser.error("Require --min-iou >= 0.93 and a positive finite --max-growth")
    editor = args.editor.resolve()
    packages = editor.parent / "Data/Resources/PackageManager/BuiltInPackages"
    if args.expect_assets is not None and (not args.fbx_dir or args.expect_assets <= 0):
        parser.error("--expect-assets requires --fbx-dir and a positive count")
    if args.fbx_dir:
        try:
            args.fbx = external_files(args.fbx_dir, args.expect_assets)
        except ValueError as exc:
            parser.error(str(exc))
    tasks = None
    if (args.script_trials or args.script_transfer) and not args.radius_tasks:
        parser.error("Script trials require --radius-tasks")
    if args.radius_tasks:
        if (args.check_spans or args.anchored_spans or args.check_semantics or args.min_coverage or args.min_probe_coverage or
                args.max_growth or args.min_asset_probe or args.max_unverified_regions or args.min_iou != 0.93):
            parser.error("Radius trials use their own geometry checks")
        tasks = radius_inputs(args.radius_tasks, args.script_trials or args.script_transfer)
        if args.script_transfer and any(label != "stretch" for _, label in tasks):
            parser.error("Supply only stretch tasks for --script-transfer")
        inputs = {"radius": [args.radius_tasks.parent / (name + ".fbx") for name in dict.fromkeys(t[0] for t in tasks)]}
    else:
        inputs = sample_groups(packages, args.fbx)
    files = [p for paths in inputs.values() for p in paths]
    groups = {p.stem + ".fbx": group for group, paths in inputs.items() for p in paths}
    if len({p.name.lower() for p in files}) != len(files) or any(p.suffix.lower() != ".fbx" for p in files):
        parser.error("Expected distinct FBX names")
    axes = {}
    for spec in args.module_axis:
        name, _, axis = spec.rpartition("=")
        if not args.anchored_spans or name in axes or name not in groups or axis not in ("x", "y", "z"):
            parser.error("Use --module-axis once per input FBX with --anchored-spans and x, y or z")
        axes[name] = axis
    floors = dict(args.min_asset_probe)
    limits = dict(args.max_unverified_regions)
    for flag, entries, values in (("--min-asset-probe", args.min_asset_probe, floors),
                                  ("--max-unverified-regions", args.max_unverified_regions, limits)):
        if len(values) != len(entries) or not set(values) <= {name.lower() for name in groups}:
            parser.error(f"Use each {flag} model once and match the input filename")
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
        if tasks:
            trial_scripts = ("DirectStretch.cs", "ScriptTransferTrial.cs") if args.script_transfer else (
                "DirectRadius.cs", "DirectStretch.cs", "RadiusTrial.cs")
            for script in trial_scripts:
                shutil.copyfile(ROOT / "tools/fixtures" / script, scripts / script)
            (project / "tasks.json").write_text(json.dumps(tasks), encoding="utf-8")
        else:
            (scripts / "FbxBenchmark.cs").write_text(RUNNER, encoding="utf-8")
        method = "RadiusTrial.RunScripts" if args.script_trials else "RadiusTrial.Run" if tasks else "FbxBenchmark.Run"
        if args.script_transfer:
            method = "ScriptTransferTrial.Run"
        log = project / "benchmark.log"
        result = subprocess.run([str(editor), "-batchmode", "-nographics", "-quit", "-projectPath", tmp,
                                 "-executeMethod", method, "-logFile", str(log)], timeout=600,
                                env=dict(os.environ, SCENEREPLAY_MODULES=json.dumps(axes),
                                         SCENEREPLAY_CHECK_SPANS="low" if args.anchored_spans else "1" if args.check_spans else "0",
                                         SCENEREPLAY_CHECK_SEMANTICS="1" if args.check_semantics else "0"))
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
        if tasks and not result.returncode:
            for name, digest in fingerprints.items():
                if hashlib.sha256((project / "Assets" / name).read_bytes()).hexdigest() != digest:
                    raise RuntimeError(f"Source file changed: {name}")
            if args.script_transfer:
                records = [json.loads(s.removeprefix("TRANSFER_RESULT ")) for s in lines
                           if s.startswith("TRANSFER_RESULT ")]
                summary = transfer_summary([name for name, _ in tasks], records)
                for row in records:
                    row["sourceSha256"] = fingerprints[row["name"] + ".fbx"]
                    print("TRANSFER_RESULT", json.dumps(row, sort_keys=True))
                print("TRANSFER_SUMMARY", json.dumps(summary, sort_keys=True))
                if any(s["unsafe"] or s["error"] or s["refused"] for s in summary.values()):
                    raise SystemExit("Incomplete or unsafe transfer trial")
                return
            records = [json.loads(s.removeprefix("RADIUS_RESULT ")) for s in lines if s.startswith("RADIUS_RESULT ")]
            summary = radius_summary(tasks, records, args.script_trials)
            for row in records:
                row["sourceSha256"] = fingerprints[row["name"] + ".fbx"]
                print("RADIUS_RESULT", json.dumps(row, sort_keys=True))
            print("RADIUS_SUMMARY", json.dumps(summary, sort_keys=True))
            if any(s["unsafe"] or s["error"] or s.get("unsupported") for s in summary.values()):
                raise SystemExit("Unsafe or failed radius trial")
            return
        rows = [s for s in lines if s.startswith("FBX_RESULT ")]
        if result.returncode or len(rows) != len(files):
            raise RuntimeError("\n".join(s[:600] for s in lines if "Exception" in s or "error CS" in s)[-2000:])
    for line in lines:
        if line.startswith("MODULE_REJECT "):
            print(line)
    records = [json.loads(s.removeprefix("FBX_RESULT ")) for s in rows]
    totals, failures = evaluate(records, groups, args.min_coverage, args.min_iou, args.max_growth,
                                args.min_probe_coverage, floors, limits, check_semantics=args.check_semantics)
    for row in records:
        if row["name"] in axes and not row.get("spans", {}).get("checks"):
            failures.append(f"{row['name']}: no verified anchored module")
        row["sourceSha256"] = fingerprints[row["name"]]
        print("FBX_RESULT", json.dumps(row, sort_keys=True))
    print("FBX_SUMMARY", json.dumps(totals, sort_keys=True))
    if failures:
        raise SystemExit("\n".join(failures))


if __name__ == "__main__":
    main()
