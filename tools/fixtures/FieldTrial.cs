using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

// Runs in the isolated tools/test_unity.py project. Both arms get a fresh copy of the
// same saved target and one trusted callback. Neither gets the outcome labels.
public static class FieldTrial
{
    public const string ScenePath = "Assets/Field.unity";
    static readonly string[] Cases = {
        "clean", "unrelated", "stale", "late", "partial", "anchor", "uv", "faces", "refusal", "throw"
    };

    static MeshFilter Find()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath);
        var candidates = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<MeshFilter>(true));
        return candidates.Where(f => f.sharedMesh && f.sharedMesh.name == "Cube" && f.sharedMesh.isReadable &&
            AssetDatabase.GetAssetPath(f.sharedMesh) == "Library/unity default resources" &&
            f.GetComponents<Collider>().All(c => c is BoxCollider or SphereCollider or CapsuleCollider))
            .OrderBy(f => GlobalObjectId.GetGlobalObjectIdSlow(f).targetObjectId).First();
    }

    static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    static void RunCase(bool guarded, string label, JObject row)
    {
        var target = Find();
        var part = target.transform;
        var root = part.root.gameObject;
        var source = target.sharedMesh;
        var points = source.vertices;
        var indices = source.triangles;
        var uv = source.uv;
        float bottom = points.Min(v => v.y);
        var watch = Stopwatch.StartNew();
        string record = guarded ? CheckedResume.Remember(root, part) : NativeResume.Remember(root, part);
        watch.Stop();
        Require(!string.IsNullOrEmpty(record), "capture");
        var sibling = new GameObject("prior");
        sibling.AddComponent<MeshFilter>().sharedMesh = source;
        if (root != part.gameObject) sibling.transform.SetParent(root.transform, false);
        Undo.ClearAll();
        Undo.IncrementCurrentGroup();
        Undo.RegisterCompleteObjectUndo(sibling, "Prior user operation");
        sibling.name = "keep";
        Undo.IncrementCurrentGroup();

        int calls = 0;
        GameObject trial = null;
        Mesh held = null;
        bool Edit(GameObject proxy)
        {
            calls++;
            trial = proxy;
            if (proxy == part.gameObject || proxy.GetComponent<MeshFilter>().sharedMesh == source)
                throw new Exception("not isolated");
            if (!DirectStretch.TryEdit(proxy, 1.2f)) return false;
            held = proxy.GetComponent<MeshFilter>().sharedMesh;
            var v = held.vertices;
            switch (label)
            {
                case "partial": v[Array.FindIndex(points, p => p.y > bottom)].y = bottom; held.vertices = v; break;
                case "anchor": held.vertices = v.Select(p => p + Vector3.up * .1f).ToArray(); break;
                case "uv": held.uv = null; break;
                case "faces": held.triangles = indices.Reverse().ToArray(); break;
                case "refusal": return false;
                case "throw": throw new InvalidOperationException("script interrupted");
            }
            return true;
        }

        bool valid = label == "clean" || label == "unrelated";
        string expected = label == "stale" ? "review" : valid || label == "late" ? "ready" : "invalid";
        var scale = part.localScale;
        if (label == "stale") part.localScale = scale *= 1.1f;
        string decision;
        watch.Start();
        var apply = guarded ? CheckedField.Prepare(root, record, Edit, out decision)
                            : NativeField.Prepare(root, record, Edit, out decision);
        watch.Stop();
        row["decision"] = decision;
        Require(decision == expected && (apply != null) == (expected == "ready"), "decision");
        Require(target.sharedMesh == source && sibling.name == "keep", "preview changed scene");
        if (label == "unrelated") sibling.name = "unrelated";
        if (label == "late") part.localScale = scale *= 1.1f;
        if (apply != null)
        {
            watch.Start();
            bool applied = apply();
            watch.Stop();
            Require(applied == valid, "apply");
            if (valid)
            {
                var result = target.sharedMesh;
                Require(result && result != source && result.triangles.SequenceEqual(indices) &&
                    result.uv.SequenceEqual(uv) && result.vertexCount == points.Length, "layout");
                var actual = result.vertices;
                for (int i = 0; i < points.Length; i++)
                {
                    var goal = points[i];
                    goal.y += (goal.y - bottom) * .2f;
                    Require((actual[i] - goal).magnitude <= 1e-5f, "geometry");
                }
            }
            Require(!apply(), "ticket reused");
            if (valid) Undo.PerformUndo();
        }
        Require(calls == (label == "stale" ? 0 : 1), "invocation count");
        Require(!trial && !held, "trial cleanup");
        Require(part.localScale == scale && target.sharedMesh == source && sibling.GetComponent<MeshFilter>().sharedMesh == source &&
            sibling.name == (label == "unrelated" ? "unrelated" : "keep") &&
            source.vertices.SequenceEqual(points) && source.uv.SequenceEqual(uv) && source.triangles.SequenceEqual(indices),
            "protected state or undo");
        Undo.PerformUndo();
        Require(sibling && sibling.name == "prior", "earlier undo lost");
        row["ms"] = Math.Round(watch.Elapsed.TotalMilliseconds, 4);
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Test project only.");
        int failures = 0;
        for (int i = 0; i < Cases.Length; i++)
        for (int j = 0; j < 2; j++)
        {
            bool guarded = (i + j) % 2 == 1;
            var row = new JObject { ["arm"] = guarded ? "checked" : "native", ["case"] = Cases[i] };
            try { RunCase(guarded, Cases[i], row); }
            catch (Exception e) { failures++; row["error"] = e.GetType().Name + ": " + e.Message; }
            Debug.Log("FIELD_RESULT " + row.ToString(Formatting.None));
        }
        if (failures > 0) throw new Exception("Failed field cases: " + failures);
    }
}
