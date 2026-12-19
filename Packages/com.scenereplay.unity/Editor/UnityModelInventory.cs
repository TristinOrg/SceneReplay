using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Returns compact local transforms and world bounds for AI queries on a selected model.</summary>
    public static class UnityModelInventory
    {
        /// <summary>Finds parts by stable ID or name. Session IDs remain valid only in the current Editor session.</summary>
        public static string Query(GameObject root, string filter = "", int offset = 0, int limit = 32)
        {
            UnityModelEdit.RequireScene(root);
            if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentOutOfRangeException();
            var semantics = new Dictionary<Transform, UnityPartSemantics>();
            var ids = new Dictionary<Transform, string>();
            if (root.TryGetComponent<UnityShapeModel>(out var model))
            {
                foreach (var pair in model.EnumerateBindings()) ids.Add(pair.Key, pair.Value);
                foreach (var pair in model.EnumerateSemantics()) semantics.Add(pair.Key, pair.Value);
            }
            string Id(Transform t) => ids.TryGetValue(t, out var id) ? id : $"unity:{t.GetInstanceID()}";
            var parts = new JArray();
            int hits = 0;
            foreach (Transform part in root.GetComponentsInChildren<Transform>(true))
            {
                string id = Id(part);
                if (!string.IsNullOrEmpty(filter) && id.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    part.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (hits++ < offset || parts.Count >= limit) continue;
                var item = new JObject
                {
                    ["id"] = id, ["name"] = part.name,
                    ["parent"] = part == root.transform ? null : Id(part.parent),
                    ["active"] = part.gameObject.activeInHierarchy,
                    ["transform"] = Local(part),
                    ["worldPosition"] = Vector(part.position)
                };
                if (semantics.TryGetValue(part, out var data))
                {
                    item["shapeType"] = data.ShapeType;
                    item["colorRole"] = data.ColorRole;
                    item["rigRoles"] = JArray.FromObject(data.RigRoles);
                }
                if (part.TryGetComponent<Renderer>(out var renderer))
                {
                    if (model != null && model.IsImported)
                    {
                        var mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : part.GetComponent<MeshFilter>()?.sharedMesh;
                        item["mesh"] = mesh?.name;
                        item["vertices"] = mesh != null ? mesh.vertexCount : 0;
                        item["materials"] = new JArray(Array.ConvertAll(renderer.sharedMaterials, m => m != null ? m.name : ""));
                    }
                    Bounds bounds = renderer.bounds;
                    item["worldBounds"] = new JObject { ["min"] = Vector(bounds.min), ["max"] = Vector(bounds.max) };
                }
                parts.Add(item);
            }
            return new JObject { ["root"] = Id(root.transform), ["total"] = hits, ["offset"] = offset,
                ["parts"] = parts }.ToString(Newtonsoft.Json.Formatting.None);
        }

        internal static JObject Local(Transform t) => new()
        {
            ["position"] = Vector(t.localPosition), ["eulerAngles"] = Vector(t.localEulerAngles),
            ["scale"] = Vector(t.localScale)
        };

        private static JObject Vector(Vector3 v) => new() { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
    }
}
