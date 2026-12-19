using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Adopts native scene objects and linked model instances without unpacking their prefab.</summary>
    public static class UnityNativeBinding
    {
        /// <summary>Binds the selection or instantiates a project-local prefab asset. Rebinding preserves surviving IDs.</summary>
        public static string Bind(GameObject selected, string asset = null)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
                throw new InvalidOperationException("shape.native.stage: use a regular scene in Edit Mode.");
            if (asset != null)
            {
                asset = asset.Replace('\\', '/');
                if (!asset.StartsWith("Assets/", StringComparison.Ordinal) || asset.Split('/').Contains(".."))
                    throw new ArgumentException("shape.native.path: use a project-relative Assets/ path.");
                selected = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
            }
            if (selected == null) throw new ArgumentException("shape.native.selection: select a scene root or a model asset.");
            bool create = EditorUtility.IsPersistent(selected);
            if (create && (!PrefabUtility.IsPartOfPrefabAsset(selected) || selected.transform.parent != null))
                throw new ArgumentException("shape.native.asset: select the root of a prefab or FBX.");
            var root = selected;
            string report = null;
            UnityModelEdit.Commit(() =>
            {
                if (create)
                {
                    root = (GameObject)PrefabUtility.InstantiatePrefab(selected);
                    Undo.RegisterCreatedObjectUndo(root, "Instantiate SceneReplay model");
                }
                UnityModelEdit.RequireScene(root);
                var model = root.GetComponent<UnityShapeModel>();
                if ((model != null && !model.IsImported) ||
                    root.GetComponentsInChildren<UnityShapeModel>(true).Any(m => m != model) ||
                    (root.transform.parent != null && root.transform.parent.GetComponentInParent<UnityShapeModel>(true) != null))
                    throw new InvalidOperationException("shape.native.nested: select an independent native model root.");
                var existing = model?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value)
                    ?? new Dictionary<Transform, string>();
                var used = new HashSet<string>(existing.Values, StringComparer.Ordinal);
                var bindings = new Dictionary<Transform, string>();
                int retained = 0, meshes = 0, skins = 0;
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (bindings.Count >= 8192)
                        throw new ArgumentException("shape.native.limit: select a smaller hierarchy.");
                    if (existing.TryGetValue(t, out string id)) retained++;
                    else
                    {
                        var source = PrefabUtility.GetCorrespondingObjectFromSource(t);
                        if (source != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long fileId))
                            id = $"asset:{guid}:{fileId}";
                        if (id == null || !used.Add(id))
                        {
                            id = "part:" + Guid.NewGuid().ToString("N");
                            used.Add(id);
                        }
                    }
                    bindings.Add(t, id);
                    if (t.TryGetComponent<MeshFilter>(out _)) meshes++;
                    if (t.TryGetComponent<SkinnedMeshRenderer>(out _)) skins++;
                }
                if (model == null) model = Undo.AddComponent<UnityShapeModel>(root);
                Undo.RegisterCompleteObjectUndo(model, "Bind native parts");
                model.BindNative(bindings);
                PrefabUtility.RecordPrefabInstancePropertyModifications(model);
                Selection.activeGameObject = root;
                report = new JObject
                {
                    ["root"] = bindings[root.transform], ["bindings"] = bindings.Count, ["retained"] = retained,
                    ["meshes"] = meshes, ["skinned"] = skins, ["created"] = create,
                    ["asset"] = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root)
                }.ToString();
            });
            return report;
        }

        /// <summary>Removes only the imported binding component and leaves scene content untouched.</summary>
        public static void Unbind(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            if (!root.TryGetComponent<UnityShapeModel>(out var model) || !model.IsImported)
                throw new InvalidOperationException("shape.native.required: select a bound native hierarchy.");
            UnityModelEdit.Commit(() => Undo.DestroyObjectImmediate(model));
        }
    }
}
