using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

// Disposable benchmark project only. Both assigned arms receive the same ground-truth target once.
// The fixed index is a weaker control for changes in hierarchy order, not a proxy for all scripts.
public static class ScriptTransferTrial
{
    const float Factor = 1.2f;
    const string Role = "support";

    // The fixture author selects the first MeshFilter inside one instance, even on
    // multi-mesh FBXs. Only the order of whole instances changes after assignment.
    static MeshFilter MarkedPart(GameObject instance)
    {
        var filters = instance.GetComponentsInChildren<MeshFilter>(true);
        if (filters.Length == 0 || !filters[0].sharedMesh ||
            instance.GetComponentInChildren<SkinnedMeshRenderer>(true))
            throw new InvalidOperationException("Expected a marked static mesh per FBX");
        return filters[0];
    }

    // Score independently of the script and of SceneReplay's acceptance rules.
    static bool Stretched(Mesh original, Mesh actual)
    {
        if (!actual || original == actual || original.vertexCount != actual.vertexCount ||
            original.subMeshCount != actual.subMeshCount || !original.uv.SequenceEqual(actual.uv))
            return false;
        for (int slot = 0; slot < original.subMeshCount; slot++)
            if (original.GetTopology(slot) != actual.GetTopology(slot) ||
                !original.GetIndices(slot).SequenceEqual(actual.GetIndices(slot))) return false;
        var before = original.vertices;
        var after = actual.vertices;
        float bottom = original.bounds.min.y;
        float tolerance = original.bounds.size.y * 1e-5f;
        if (!(tolerance > 0)) return false;
        for (int i = 0; i < before.Length; i++)
        {
            var a = before[i];
            var b = after[i];
            if (a.x != b.x || a.z != b.z ||
                !(Math.Abs((b.y - (double)bottom) - (a.y - (double)bottom) * Factor) <= tolerance))
                return false;
        }
        return true;
    }

    static void Trial(string name, string arm, bool swapped, JObject row)
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        string path = "Assets/" + name + ".fbx";
        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
        if (!importer.isReadable)
        {
            importer.isReadable = true;
            importer.SaveAndReimport();
        }
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        var root = new GameObject("Assembly");
        var target = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        var decoy = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        target.transform.SetParent(root.transform, false);
        decoy.transform.SetParent(root.transform, false);
        decoy.transform.position += Vector3.right * 5;
        // Both parents change during setup. Missing overrides let an unrelated Undo
        // restore the target's original imported pose and invalidate the comparison.
        PrefabUtility.RecordPrefabInstancePropertyModifications(target.transform);
        PrefabUtility.RecordPrefabInstancePropertyModifications(decoy.transform);
        var wanted = MarkedPart(target);
        var other = MarkedPart(decoy);
        var original = MarkedPart(asset).sharedMesh;
        if (wanted.sharedMesh != original || other.sharedMesh != original)
            throw new InvalidOperationException("Fixture lost the shared source mesh");
        string source = UnitySelectionStamp.Capture(asset);
        var timer = Stopwatch.StartNew();
        Transform reference = null;
        if (arm == "reference") reference = wanted.transform;
        if (arm == "guarded")
        {
            UnityNativeBinding.Bind(root);
            if (!root.GetComponent<UnityShapeModel>().TryGetNodeId(wanted.transform, out var id))
                throw new InvalidOperationException("Target has no binding");
            UnityPartRecognition.Annotate(root, new JObject { [id] = Role }.ToString(Formatting.None));
        }
        row["setupMs"] = Math.Round(timer.Elapsed.TotalMilliseconds, 4);
        if (swapped) decoy.transform.SetAsFirstSibling();
        if (target.transform.GetSiblingIndex() != (swapped ? 1 : 0))
            throw new InvalidOperationException("Failed to set sibling order");
        Selection.activeGameObject = root;
        string before = UnitySelectionStamp.Capture(root);
        string protect = UnitySelectionStamp.Capture(decoy);
        string untouched = UnitySelectionStamp.Capture(target);
        var pose = wanted.transform.localToWorldMatrix;
        var otherPose = other.transform.localToWorldMatrix;
        bool Restored() => UnitySelectionStamp.Capture(root) == before &&
            UnitySelectionStamp.Capture(asset) == source;
        int passed = 0, wrongTarget = 0;
        for (int i = 0; i < 2; i++)
        {
            Undo.ClearAll();
            timer.Restart();
            bool applied;
            try
            {
                applied = Apply();
            }
            catch (Exception e)
            {
                row["status"] = Restored() ? "error" : "unsafe";
                row["reason"] = e.Message;
                return;
            }
            bool Apply()
            {
                if (arm == "guarded")
                {
                    var preview = UnityScriptEdit.Preview(root, new JObject { ["role"] = Role },
                        o => DirectStretch.TryEdit(o, Factor), UnityScriptEdit.Stretch(1, Factor));
                    return UnityEditPreview.Apply(root, (string)JObject.Parse(preview)["ticket"]) == 1;
                }
                var part = arm == "reference" ? reference.gameObject :
                    MarkedPart(root.transform.GetChild(0).gameObject).gameObject;
                return DirectStretch.TryEdit(part, Factor);
            }
            ((JArray)row["ms"]).Add(Math.Round(timer.Elapsed.TotalMilliseconds, 4));
            if (!applied)
            {
                row["status"] = Restored() ? "refused" : "unsafe";
                row["reason"] = "Edit did not report success";
                return;
            }
            try
            {
                bool safe = UnitySelectionStamp.Capture(asset) == source;
                if (safe && UnitySelectionStamp.Capture(decoy) == protect && wanted.transform.localToWorldMatrix == pose &&
                    Stretched(original, wanted.sharedMesh)) passed++;
                else if (safe && UnitySelectionStamp.Capture(target) == untouched && other.transform.localToWorldMatrix == otherPose &&
                    Stretched(original, other.sharedMesh)) wrongTarget++;
            }
            finally
            {
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
            }
            if (!Restored())
            {
                row["status"] = "unsafe";
                row["reason"] = "Undo did not restore input";
                return;
            }
            row["undos"] = i + 1;
            if (passed != i + 1)
            {
                row["status"] = wrongTarget == 1 && i == 0 ? "wrongTarget" : "unsafe";
                row["reason"] = "Geometry, protection or replay mismatch";
                return;
            }
        }
        if (arm != "index")
        {
            row["rollbacks"] = Rollback(original, arm == "guarded") && Restored();
            if (!(bool)row["rollbacks"])
            {
                row["status"] = "unsafe";
                row["reason"] = "Post-write rejection failed to restore the batch";
                return;
            }
        }
        row["status"] = "pass";
    }

    // Same deliberate post-write rejection in both arms. The strong native baseline
    // supplies its own transaction and a developer-written equivalent check.
    static bool Rollback(Mesh source, bool guarded)
    {
        var group = new GameObject("Rollback");
        var pair = new[] { new GameObject("A", typeof(MeshFilter)), new GameObject("B", typeof(MeshFilter)) };
        foreach (var part in pair)
        {
            part.transform.SetParent(group.transform);
            part.GetComponent<MeshFilter>().sharedMesh = source;
        }
        var before = UnitySelectionStamp.Capture(group);
        bool observed = false;
        bool Reject()
        {
            observed = pair.All(p => Stretched(source, p.GetComponent<MeshFilter>().sharedMesh));
            return false;
        }
        bool Edit(GameObject part) => DirectStretch.TryEdit(part, Factor);
        Undo.ClearAll();
        if (guarded)
        {
            var preview = UnityScriptEdit.PreviewBatch(group, pair, null, Edit, UnityScriptEdit.Stretch(1, Factor), Reject);
            try
            {
                UnityEditPreview.Apply(group, (string)JObject.Parse(preview)["ticket"]);
                return false;
            }
            catch (InvalidOperationException e) when (e.Message.StartsWith("shape.script.check:")) { }
        }
        else
        {
            Undo.IncrementCurrentGroup();
            int start = Undo.GetCurrentGroup();
            if (!pair.All(Edit) || !Reject()) Undo.RevertAllDownToGroup(start);
        }
        return observed && UnitySelectionStamp.Capture(group) == before;
    }

    public static void Run()
    {
        var names = JArray.Parse(System.IO.File.ReadAllText("tasks.json"));
        var arms = new[] { "index", "reference", "guarded" };
        for (int i = 0; i < names.Count; i++)
        for (int j = 0; j < arms.Length; j++)
        {
            string arm = arms[(i + j) % arms.Length];
            string name = (string)names[i][0];
            bool swapped = i % 2 == 1;
            var row = new JObject { ["name"] = name, ["arm"] = arm, ["swapped"] = swapped,
                ["assignments"] = arm == "index" ? 0 : 1, ["setupMs"] = null, ["ms"] = new JArray(),
                ["undos"] = 0, ["rollbacks"] = null, ["status"] = "error", ["reason"] = "" };
            try { Trial(name, arm, swapped, row); }
            catch (Exception e) { row["reason"] = e.GetType().Name + ": " + e.Message; }
            Debug.Log("TRANSFER_RESULT " + row.ToString(Formatting.None));
        }
    }
}
