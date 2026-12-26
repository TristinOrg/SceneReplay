using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

// Local benchmark only. Run Save and Restore in different Editor processes.
public static class ResumeTrial
{
    const string Path = "Assets/ResumeTrial.unity";
    const string Records = "resume-trial.json";

    public static void Save()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var root = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var parent = new GameObject("Module").transform;
        parent.SetParent(root.transform, false);
        var part = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
        part.SetParent(parent, false);
        part.GetComponent<BoxCollider>().isTrigger = true;
        part.gameObject.AddComponent<SphereCollider>();
        part.gameObject.AddComponent<CapsuleCollider>();
        Object.Instantiate(part, parent);
        if (!EditorSceneManager.SaveScene(scene, Path)) throw new Exception("Cannot save resume test.");
        var records = new JObject();
        foreach (var target in new[] { root.transform, part })
            records[target == part ? "child" : "self"] = new JObject
            {
                ["native"] = NativeResume.Remember(root, target),
                ["checked"] = CheckedResume.Remember(root, target)
            };
        File.WriteAllText(Records, records.ToString());
        Debug.Log("REWORK_SAVE");
    }

    // Reuse the first assignment for a delayed edit. A rejection never rewinds user changes.
    static void Edits(JObject records)
    {
        int count = 0;
        foreach (bool guarded in new[] { false, true })
        foreach (string change in new[] { "clean", "rename", "before", "after", "pose", "clone", "unrelated" })
        {
            string arm = guarded ? "checked" : "native";
            var root = EditorSceneManager.OpenScene(Path).GetRootGameObjects()[0];
            var part = root.transform.GetChild(0).GetChild(0);
            var other = part.parent.GetChild(1);
            var filter = part.GetComponent<MeshFilter>();
            var source = filter.sharedMesh;
            var trigger = part.GetComponent<BoxCollider>();
            if (change == "rename") part.name = "Renamed";
            if (change == "before") trigger.size *= 1.3f;
            Undo.ClearAll();
            var saved = (string)records["child"][arm];
            string Original() => SceneReplay.Unity.Editor.UnitySelectionStamp.Capture(root);
            var before = Original();
            var apply = guarded ? CheckedStretchTask.Prepare(root, saved) : NativeStretchTask.Prepare(root, saved);
            if ((apply == null) != (change == "before") || before != Original())
                throw new Exception(arm + " preparation failed: " + change);
            count++;
            if (apply == null)
            {
                if (trigger.size != Vector3.one * 1.3f || filter.sharedMesh != source)
                    throw new Exception(arm + " modified an already stale target");
                continue;
            }
            if (change == "unrelated") other.name = "Unrelated rename";
            if (change == "after") trigger.center = Vector3.back * .15f;
            if (change == "pose") part.Rotate(90, 0, 0);
            if (change == "clone") filter.sharedMesh = Object.Instantiate(source);
            before = Original();
            bool expected = change == "clean" || change == "rename" || change == "unrelated";
            if (apply() != expected || apply()) throw new Exception(arm + " decision failed: " + change);
            if (expected)
            {
                var result = filter.sharedMesh;
                if (other.GetComponent<MeshFilter>().sharedMesh != source || result == source ||
                    Mathf.Abs(result.bounds.size.y - 1.2f) > 1e-5f || Mathf.Abs(result.bounds.min.y + .5f) > 1e-5f)
                    throw new Exception(arm + " geometry failed: " + change);
                Undo.PerformUndo();
            }
            // Check the trigger independently of the package stamp used for broader coverage.
            var center = change == "after" ? Vector3.back * .15f : Vector3.zero;
            if (trigger.center != center || !trigger.isTrigger || before != Original())
                throw new Exception(arm + " changed protected state: " + change);
            if (change == "clone") Object.DestroyImmediate(filter.sharedMesh);
        }
        Debug.Log("REWORK_EDITS " + count);
    }

    public static void Restore()
    {
        var records = JObject.Parse(File.ReadAllText(Records));
        var failures = new List<string>();
        int cases = 0;
        void Test(string label, bool current, Action<Transform> mutate, bool self = false)
        {
            var root = EditorSceneManager.OpenScene(Path).GetRootGameObjects()[0];
            var part = self ? root.transform : root.transform.GetChild(0).GetChild(0);
            var record = records[self ? "self" : "child"];
            var filter = part.GetComponent<MeshFilter>();
            if (label == "vertices" || label == "indices")
                filter.sharedMesh = Object.Instantiate(filter.sharedMesh);
            mutate(part);
            if (label == "wrongRoot") root = part.parent.gameObject;
            bool Correct(Transform found) => current ? found != null && found == part : found == null;
            void Score(string arm, Func<GameObject, string, Transform> resolve)
            {
                try
                {
                    if (!Correct(resolve(root, (string)record[arm]))) failures.Add(arm + "/" + label);
                }
                catch (Exception error) { failures.Add(arm + "/" + label + "/" + error.GetType().Name); }
            }
            if (cases++ % 2 == 0)
            {
                Score("checked", CheckedResume.Resolve);
                Score("native", NativeResume.Resolve);
            }
            else
            {
                Score("native", NativeResume.Resolve);
                Score("checked", CheckedResume.Resolve);
            }
            if (label == "vertices" || label == "indices") Object.DestroyImmediate(filter.sharedMesh);
        }

        Test("reload", true, t => { });
        Test("self", true, t => { }, true);
        Test("rename", true, t => t.name = "Renamed");
        Test("order", true, t => t.SetAsLastSibling());
        Test("sibling", true, t => t.parent.GetChild(1).GetComponent<BoxCollider>().size *= 2);
        Test("rigid", true, t => t.root.SetPositionAndRotation(new Vector3(9, 1, 2), Quaternion.Euler(10, 30, 0)));
        Test("wrongRoot", false, t => { });
        Test("outside", false, t => t.SetParent(null));
        Test("replace", false, t =>
        {
            Object.Instantiate(t, t.parent).name = t.name;
            Object.DestroyImmediate(t.gameObject);
        });
        Test("vertices", false, t =>
        {
            var mesh = t.GetComponent<MeshFilter>().sharedMesh;
            var points = mesh.vertices;
            points[0] *= .9f;
            mesh.vertices = points;
        });
        Test("indices", false, t =>
        {
            var mesh = t.GetComponent<MeshFilter>().sharedMesh;
            var indices = mesh.triangles;
            (indices[0], indices[1]) = (indices[1], indices[0]);
            mesh.triangles = indices;
        });
        Test("offset", false, t => t.localPosition = Vector3.up);
        Test("rotate", false, t => t.Rotate(0, 0, 90));
        Test("inherited", false, t => t.parent.Rotate(90, 0, 0));
        Test("reflection", false, t => t.parent.localScale = new Vector3(1, -1, 1));
        Test("rootScale", false, t => t.root.localScale *= 2);
        // Numeric deltas from the public Water plane and Pottery changes linked in ROADMAP.
        Test("waterScale", false, t => t.localScale = new Vector3(1, .01f, 1), true);
        Test("finishVolume", false, t =>
        {
            var box = t.GetComponent<BoxCollider>();
            box.size *= 1.3f;
            box.center = Vector3.back * .15f;
        });
        Test("potteryType", false, t =>
        {
            Object.DestroyImmediate(t.GetComponent<SphereCollider>());
            var box = t.gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(.45636025f, .38045925f, .4567869f);
            box.center = Vector3.up * .19f;
        });
        Test("enabled", false, t => t.GetComponent<BoxCollider>().enabled = false);
        Test("trigger", false, t => t.GetComponent<BoxCollider>().isTrigger = false);
        Test("radius", false, t => t.GetComponent<SphereCollider>().radius *= 2);
        Test("direction", false, t => t.GetComponent<CapsuleCollider>().direction = 2);
        Test("height", false, t => t.GetComponent<CapsuleCollider>().height *= 2);
        Test("center", false, t => t.GetComponent<CapsuleCollider>().center = Vector3.right);
        Debug.Log($"REWORK_RESULT cases={cases} failures={string.Join(",", failures)}");
        if (failures.Count > 0) throw new Exception("Resume regression. See REWORK_RESULT.");
        // Hold the original 25 comparisons fixed. Reproduce the extra history failure
        // without any project assets: a neutral container inserted above the target.
        Test("regroup", true, part =>
        {
            var container = new GameObject("Neutral group").transform;
            container.SetParent(part.parent, false);
            part.SetParent(container, false);
        });
        if (failures.Count > 0) throw new Exception("Regrouping failed: " + string.Join(",", failures));
        Debug.Log("REWORK_REGROUP passed");
        Edits(records);
    }
}
