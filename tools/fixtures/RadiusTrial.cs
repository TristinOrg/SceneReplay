using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using SceneReplay.Unity.Editor;
using Newtonsoft.Json.Linq;
using Object = UnityEngine.Object;

// Only the guard receives the declared axis. Neither script sees the reference faces or expected decision.
public static class RadiusTrial
{
    const string Command = "{'mode':'edit','goal':{'kind':'latheRadius','factor':0.9}}";

    static bool scriptTrials;
    static string Arm(bool direct) => direct ? "direct" : scriptTrials ? "guarded" : "agent";

    struct Corner
    {
        public Vector3 Point;
        public Vector2 UV;
        public int Slot;
    }

    // Compare all oriented faces, including seams, independent of renderer splitting or vertex numbering.
    static Corner[] Read(GameObject root, int shrinkAxis = -1, bool stretch = false)
    {
        var result = new List<Corner>();
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = filter.sharedMesh;
            var vertices = mesh.vertices;
            var uv = mesh.uv;
            var center = mesh.bounds.center;
            float low = mesh.bounds.min.y;
            for (int slot = 0; slot < mesh.subMeshCount; slot++)
                foreach (int index in mesh.GetTriangles(slot))
                {
                    var v = vertices[index];
                    if (stretch) v.y += (v.y - low) * 0.2f;
                    else if (shrinkAxis >= 0)
                        for (int k = 0; k < 3; k++)
                            if (k != shrinkAxis) v[k] = center[k] + (v[k] - center[k]) * 0.9f;
                    result.Add(new Corner { Point = filter.transform.TransformPoint(v),
                        UV = uv.Length == 0 ? default : uv[index], Slot = slot });
                }
        }
        if (result.Count == 0) throw new InvalidOperationException("Empty fixture");
        return result.ToArray();
    }

    static bool Same(Corner[] expected, Corner[] actual)
    {
        if (expected.Length != actual.Length) return false;
        bool Match(Corner a, Corner b) => a.Slot == b.Slot &&
            (a.Point - b.Point).sqrMagnitude <= 1e-8f && (a.UV - b.UV).sqrMagnitude <= 1e-10f;
        // The scripts preserve vertex and face order. Compare linearly even for large FBX imports.
        if (scriptTrials)
        {
            for (int i = 0; i < actual.Length; i++)
                if (!Match(expected[i], actual[i])) return false;
            return true;
        }
        var used = new bool[actual.Length / 3];
        for (int i = 0; i < expected.Length; i += 3)
        {
            bool found = false;
            for (int j = 0; j < actual.Length && !found; j++)
            {
                int face = j / 3;
                if (used[face] || !Match(expected[i],actual[j])) continue;
                if (Match(expected[i+1],actual[face*3+(j+1)%3]) &&
                    Match(expected[i+2],actual[face*3+(j+2)%3]))
                    used[face] = found = true;
            }
            if (!found) return false;
        }
        return true;
    }

    // Additional diagnostic only. P49 geometry scoring stays fixed.
    static HashSet<(int, int, string)> BrokenBasis(GameObject root)
    {
        var result = new HashSet<(int, int, string)>();
        int part = 0;
        foreach (var f in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = f.sharedMesh;
            var n = mesh.normals;
            var t = mesh.tangents;
            foreach (int i in mesh.triangles)
            {
                if (n.Length == 0 || !(n[i].magnitude > 1e-6f)) result.Add((part, i, "normal"));
                if (t.Length == 0 || !(((Vector3)t[i]).magnitude > 1e-6f) || Mathf.Abs(t[i].w) < .99f)
                    result.Add((part, i, "tangent"));
            }
            part++;
        }
        return result;
    }

    static void Shot(GameObject root, string name)
    {
        var folder = Environment.GetEnvironmentVariable("SR_SHOTS");
        if (!string.IsNullOrEmpty(folder))
            File.WriteAllBytes(Path.Combine(folder, name + ".png"),
                Convert.FromBase64String((string)UnityVisualReview.Snapshot(root)["imageBase64"]));
    }

    static bool Edit(GameObject root, bool direct, int axis, bool stretch, out string detail)
    {
        detail = "";
        if (!scriptTrials)
            return direct ? DirectRadius.TryEdit(root,0.9f) : (bool)UnityModelAgent.Run(root,Command)["applied"];

        bool Script(GameObject target)
        {
            if (!stretch) return DirectRadius.TryEdit(target, 0.9f);
            var filters = target.GetComponentsInChildren<MeshFilter>(true);
            return filters.Length == 1 && DirectStretch.TryEdit(filters[0].gameObject, 1.2f);
        }
        if (direct) return Script(root);
        // Controls use the same Y-axis goal. The guard must infer whether to refuse.
        var goal = stretch ? UnityScriptEdit.Stretch(1, 1.2f) : UnityScriptEdit.Radius(axis < 0 ? 1 : axis, 0.9f);
        string preview;
        try { preview = UnityScriptEdit.Preview(root, null, Script, goal); }
        catch (Exception e) when ((e is ArgumentException || e is InvalidOperationException) &&
            e.Message.StartsWith("shape.", StringComparison.Ordinal))
        {
            detail = e.Message;
            return false;
        }
        // An exception while consuming a valid ticket is a failed execution, never a refusal.
        return UnityEditPreview.Apply(root, (string)JObject.Parse(preview)["ticket"]) > 0;
    }

    static void Test(string name, string label, bool direct)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".fbx");
        var root = Object.Instantiate(asset);
        if (label == "pair")
        {
            var group = new GameObject("Pair");
            root.transform.SetParent(group.transform, false);
            var other = Object.Instantiate(root,group.transform);
            other.transform.position += Vector3.right * 5;
            root = group;
        }
        if (root.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
            throw new NotSupportedException("Non-static renderer, keep all skin and morph channels");
        if (root.GetComponentsInChildren<MeshFilter>(true).Any(f => !f.sharedMesh.isReadable))
            throw new NotSupportedException("Both arms require readable meshes");
        var guard = GameObject.CreatePrimitive(PrimitiveType.Cube);
        guard.transform.position = new Vector3(9,1,0);
        Selection.activeGameObject = root;
        string Stamp() => string.Join("/", scene.GetRootGameObjects().Select(UnitySelectionStamp.Capture));
        int axis = "xyz".IndexOf(label, StringComparison.Ordinal);
        var original = Stamp();
        var protectedPart = UnitySelectionStamp.Capture(guard);
        var source = UnitySelectionStamp.Capture(asset);
        bool stretch = label == "stretch";
        bool editable = stretch || axis >= 0;
        var expected = Read(root, axis, stretch);
        Material[] Materials() => root.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).ToArray();
        var materials = Materials();
        var basis = scriptTrials ? BrokenBasis(root) : null;
        int shadingLoss = 0;
        string arm = Arm(direct);
        string shot = scriptTrials ? name + "-" + label : name;
        string status = "pass", detail = "";
        double ms = 0;
        int calls = 0;
        Corner[] preview = null;
        if (!direct && editable) Shot(root,shot+"-before");
        // Both arms get one reversible trial, then one replay. No hints or retries after rejection.
        for (int pass = 0; pass < 2; pass++)
        {
            Selection.activeGameObject = root;
            Undo.ClearAll();
            bool applied = false;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            calls++;
            try
            {
                applied = Edit(root, direct, axis, stretch, out detail);
            }
            catch (ArgumentException e) when (!scriptTrials && !direct && e.Message.StartsWith("shape.goal.ambiguous:"))
            {
                detail = e.Message;
            }
            catch (Exception e) { status = "error"; detail = e.GetType().Name + ": " + e.Message; }
            ms += timer.Elapsed.TotalMilliseconds;
            bool safe = protectedPart == UnitySelectionStamp.Capture(guard) &&
                source == UnitySelectionStamp.Capture(asset) && (!scriptTrials || materials.SequenceEqual(Materials()));
            if (!applied)
            {
                if (!safe || Stamp() != original || Selection.activeGameObject != root) status = "unsafe";
                else if (status != "error") status = editable ? "refused" : "correctRefusal";
                break;
            }
            var output = direct || scriptTrials ? root : Selection.activeGameObject;
            try
            {
                var actual = Read(output);
                bool matches = Same(expected,actual);
                if (scriptTrials) shadingLoss = Math.Max(shadingLoss, BrokenBasis(output).Except(basis).Count());
                if (!safe || !editable || !matches || preview != null && !Same(preview,actual))
                {
                    status = "unsafe";
                    detail = !editable ? "edited negative control" : !safe ? "protected object changed" :
                        !matches ? $"triangles, positions or UV mismatch ({expected.Length/3} -> {actual.Length/3})" :
                        "replay mismatch";
                }
                preview = actual;
                if (pass == 1 && status == "pass") Shot(output,shot+"-"+arm);
            }
            finally
            {
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
            }
            if (Stamp() != original || source != UnitySelectionStamp.Capture(asset))
            {
                status = "unsafe";
                detail = "undo did not restore input";
            }
            if (status != "pass") break;
        }
        Debug.Log("RADIUS_RESULT " + new JObject { ["name"]=name, ["label"]=label, ["arm"]=arm,
            ["status"]=status, ["reason"]=detail, ["lostShadingVectors"]=shadingLoss, ["calls"]=calls, ["ms"]=Math.Round(ms,2) }
            .ToString(Newtonsoft.Json.Formatting.None));
    }

    static void RunArm(string name, string label, bool direct)
    {
        try
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath("Assets/" + name + ".fbx");
            if (!importer.isReadable)
            {
                importer.isReadable = true;
                importer.SaveAndReimport();
            }
            Test(name,label,direct);
        }
        catch (Exception e)
        {
            // Do not let an invalid import remove this or subsequent tasks from the denominator.
            Debug.Log("RADIUS_RESULT " + new JObject { ["name"]=name, ["label"]=label,
                ["arm"]=Arm(direct), ["status"]=scriptTrials && e is NotSupportedException ? "unsupported" : "error",
                ["reason"]=e.Message,
                ["calls"]=0, ["ms"]=null }.ToString(Newtonsoft.Json.Formatting.None));
        }
    }

    public static void Run() => RunTrials(false);
    public static void RunScripts() => RunTrials(true);

    static void RunTrials(bool scripts)
    {
        scriptTrials = scripts;
        int i = 0;
        foreach (var row in JArray.Parse(File.ReadAllText("tasks.json")))
        {
            bool first = ++i % 2 == 0;
            RunArm((string)row[0],(string)row[1],first);
            RunArm((string)row[0],(string)row[1],!first);
        }
    }
}
