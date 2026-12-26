using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Disposable project only. Each snapshot is imported at one path so scene IDs survive.
// Only built-in primitive mesh references can be evaluated without the original project.
public static class SceneHistoryTrial
{
    sealed class Entry
    {
        public GlobalObjectId Root, Part;
        public Mesh Primitive;
        public Vector3[] Points;
        public string Volumes;
        public string Native, Checked;
    }

    static bool Eligible(MeshFilter f) => f && f.sharedMesh && f.sharedMesh.isReadable &&
        AssetDatabase.GetAssetPath(f.sharedMesh) == "Library/unity default resources" &&
        f.GetComponents<Collider>().All(c => c is BoxCollider or SphereCollider or CapsuleCollider);

    // Independent oracle: transform four non-coplanar points to root space, retaining
    // root scale. Compare the serialized dimensions of each primitive collision shape.
    static Vector3[] Probes(Transform root, Transform part)
    {
        var points = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
        for (var t = part; t != root; t = t.parent)
            for (int i = 0; i < points.Length; i++)
                points[i] = t.localPosition + t.localRotation * Vector3.Scale(t.localScale, points[i]);
        return points.Select(p => Vector3.Scale(root.localScale, p)).ToArray();
    }

    static string Volumes(Transform part) => string.Join("|", part.GetComponents<Collider>().Select(c =>
    {
        string shape = c switch
        {
            BoxCollider b => b.center.ToString("R") + b.size.ToString("R"),
            SphereCollider s => s.center.ToString("R") + s.radius.ToString("R"),
            CapsuleCollider k => $"{k.center.ToString("R")}:{k.radius:R}:{k.height:R}:{k.direction}",
            _ => throw new NotSupportedException()
        };
        return $"{c.GetType().Name}:{c.enabled}:{c.isTrigger}:{shape}";
    }));

    static string Classify(Entry old, Transform root, Transform part)
    {
        if (!root || !part || !part.IsChildOf(root)) return "missing";
        var filter = part.GetComponent<MeshFilter>();
        if (!Eligible(filter) || filter.sharedMesh != old.Primitive) return "mesh";
        if (!Probes(root, part).Zip(old.Points, (a,b) => (a-b).magnitude <= 1e-5f).All(v => v)) return "pose";
        return Volumes(part) == old.Volumes ? "current" : "collision";
    }

    public static void Run()
    {
        if (!Application.isBatchMode || !Directory.Exists("History")) throw new InvalidOperationException("Isolated test project required.");
        var files = Directory.GetFiles("History", "*.unity").OrderBy(s => s, StringComparer.Ordinal).ToArray();
        if (files.Length < 2) throw new Exception("Require at least two ordered snapshots.");
        var path = AssetDatabase.GenerateUniqueAssetPath("Assets/Revision.unity");
        var previous = new List<Entry>();
        int checkedCount = 0, excluded = 0;
        var counts = new SortedDictionary<string, int>();
        void Add(string key) => counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
        for (int step = 0; step < files.Length; step++)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            File.Copy(files[step], path, step > 0);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var scene = EditorSceneManager.OpenScene(path);
            foreach (var old in previous)
            {
                var root = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(old.Root) as Transform;
                var part = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(old.Part) as Transform;
                string reason = Classify(old, root, part);
                checkedCount++;
                Add(reason);
                void Score(string arm, Transform answer)
                {
                    if (answer && (reason != "current" || answer != part)) Add(arm + "_unsafe");
                    else if (!answer && reason == "current") Add(arm + "_refused");
                }
                var go = root ? root.gameObject : null;
                Score("reference", root && part && part.IsChildOf(root) ? part : null);
                Score("native", NativeResume.Resolve(go, old.Native));
                Score("checked", CheckedResume.Resolve(go, old.Checked));
            }
            previous.Clear();
            if (step + 1 == files.Length) break;
            foreach (var f in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MeshFilter>(true)))
            {
                if (!Eligible(f)) { excluded++; continue; }
                var part = f.transform;
                var root = part.root;
                var entry = new Entry
                {
                    Root = GlobalObjectId.GetGlobalObjectIdSlow(root),
                    Part = GlobalObjectId.GetGlobalObjectIdSlow(part),
                    Primitive = f.sharedMesh, Points = Probes(root, part), Volumes = Volumes(part),
                    Native = NativeResume.Remember(root.gameObject, part),
                    Checked = CheckedResume.Remember(root.gameObject, part)
                };
                if (entry.Native == null || entry.Checked == null) throw new Exception("Cannot capture an eligible part.");
                previous.Add(entry);
            }
        }
        Debug.Log($"REWORK_HISTORY snapshots={files.Length} pairs={checkedCount} excluded={excluded} " +
            string.Join(" ", counts.Select(p => p.Key + "=" + p.Value)));
        if (checkedCount == 0 || counts.ContainsKey("checked_unsafe") || counts.ContainsKey("native_unsafe"))
            throw new Exception("Missing coverage or unsafe resume in history trial.");
    }
}
