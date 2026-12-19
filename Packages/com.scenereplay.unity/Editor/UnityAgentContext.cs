using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Produces deterministic UTF-8 bounded context pages for focused model reasoning.</summary>
    public static class UnityAgentContext
    {
        /// <summary>Lists compact rows in hierarchy order. Focus scopes the search to a bound subtree.</summary>
        public static string Read(GameObject root, string focus = null, string filter = null, int offset = 0,
            int budget = 4096, int depth = 64)
        {
            UnityModelEdit.RequireScene(root);
            if (budget < 512 || budget > 65536 || depth < 0 || depth > 256 || offset < 0)
                throw new ArgumentException("shape.context.range: budget 512..65536, depth 0..256, offset >= 0.");
            var model = root.GetComponent<UnityShapeModel>();
            var ids = model?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var data = model?.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
            string Id(Transform t) => ids != null && ids.TryGetValue(t, out var id) ? id : $"unity:{t.GetInstanceID()}";
            Transform start = string.IsNullOrEmpty(focus) ? root.transform : UnityModelEdit.Resolve(root, model, focus);
            bool Match(string s) => s?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            var rows = new JArray();
            var page = new JObject
            {
                ["focus"] = Id(start), ["offset"] = offset, ["next"] = int.MaxValue, ["total"] = int.MaxValue,
                ["columns"] = new JArray("id", "parent", "name", "type", "colorRole", "rig", "active", "localXYZ", "scale"),
                ["rows"] = rows
            };
            int remaining = budget - Encoding.UTF8.GetByteCount(page.ToString(Formatting.None));
            var stack = new Stack<(Transform part, int level)>();
            stack.Push((start, 0));
            int hits = 0;
            bool full = false;
            while (stack.Count > 0)
            {
                var (t, level) = stack.Pop();
                if (level < depth)
                    for (int i = t.childCount - 1; i >= 0; i--) stack.Push((t.GetChild(i), level + 1));
                string id = Id(t);
                UnityPartSemantics meta = null;
                data?.TryGetValue(t, out meta);
                if (!string.IsNullOrEmpty(filter) && !Match(id) && !Match(t.name) && !Match(meta?.ShapeType) &&
                    !Match(meta?.ColorRole) && !(meta?.RigRoles.Any(Match) ?? false)) continue;
                if (hits++ < offset || full) continue;
                var row = new JArray(id, t == root.transform ? null : Id(t.parent), t.name, meta?.ShapeType,
                    meta?.ColorRole, meta == null ? null : JArray.FromObject(meta.RigRoles), t.gameObject.activeInHierarchy,
                    Rounded(t.localPosition), Rounded(t.localScale));
                int cost = Encoding.UTF8.GetByteCount(row.ToString(Formatting.None)) + (rows.Count > 0 ? 1 : 0);
                if (cost > remaining)
                {
                    full = true;
                    continue;
                }
                rows.Add(row);
                remaining -= cost;
            }
            if (remaining < 0 || (full && rows.Count == 0))
                throw new ArgumentException("shape.context.budget: increase the byte budget to include the next complete row.");
            page["total"] = hits;
            page["next"] = full ? new JValue(offset + rows.Count) : JValue.CreateNull();
            return page.ToString(Formatting.None);
        }

        private static JArray Rounded(Vector3 v) => new(Math.Round(v.x, 4), Math.Round(v.y, 4), Math.Round(v.z, 4));
    }
}
