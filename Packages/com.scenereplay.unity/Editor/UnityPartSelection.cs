using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Combines exact semantic predicates with optional local-space bulk changes.</summary>
    public static class UnityPartSelection
    {
        /// <summary>Returns matches, or stages the entire matching set for a single undoable edit.</summary>
        public static string Select(GameObject root, string json)
        {
            UnityModelEdit.RequireScene(root);
            JObject request = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (request["where"] is not JObject where || where.Count == 0 ||
                request.Properties().Any(p => p.Name != "where" && p.Name != "edit"))
                throw new ArgumentException("shape.selection.required: provide a non-empty where object.");
            var allowed = new[] { "role", "shapeType", "colorRole", "rigRole", "material", "tag", "name", "idPrefix" };
            foreach (var field in where.Properties())
                if (!allowed.Contains(field.Name) || field.Value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)field.Value))
                    throw new ArgumentException($"shape.selection.invalid: invalid predicate '{field.Name}'.");

            JObject edit = request["edit"] as JObject;
            if (request["edit"] != null && (edit == null || edit.Count == 0 ||
                edit.Properties().Any(p => p.Name != "translate" && p.Name != "scaleBy")))
                throw new ArgumentException("shape.selection.edit: specify translate or scaleBy.");
            Vector3 delta = ReadVector(edit?["translate"], Vector3.zero);
            Vector3 factor = ReadVector(edit?["scaleBy"], Vector3.one);
            if (factor.x <= 0 || factor.y <= 0 || factor.z <= 0)
                throw new ArgumentException("shape.selection.scale: use positive scale factors.");

            var model = root.GetComponent<UnityShapeModel>();
            var ids = model?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var semantics = model?.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
            var parts = new JArray();
            var patch = new ShapePatchDocument();
            var selected = new HashSet<Transform>();
            int hits = 0;
            foreach (var part in root.GetComponentsInChildren<Transform>(true))
            {
                string id = ids != null && ids.TryGetValue(part, out var stable) ? stable : $"unity:{part.GetInstanceID()}";
                UnityPartSemantics data = null;
                semantics?.TryGetValue(part, out data);
                if (!where.Properties().All(p => Matches(part, id, data, p.Name, (string)p.Value))) continue;
                hits++;
                if (parts.Count < 100) parts.Add(new JObject { ["id"] = id, ["name"] = part.name });
                if (edit == null) continue;
                if (hits > 64) throw new ArgumentException("shape.selection.limit: narrow the selection to 64 parts.");
                for (var parent = part.parent; parent != null; parent = parent.parent)
                    if (selected.Contains(parent))
                        throw new ArgumentException("shape.selection.nested: avoid transforming both ancestor and descendant.");
                selected.Add(part);
                patch.Operations.Add(new ShapePatchOperation
                {
                    Kind = ShapePatchOperationKind.UpdateNode, NodeId = id,
                    Update = new ShapeNodeUpdate { Transform = new ShapeTransform
                    {
                        Position = (part.localPosition + delta).ToForge(),
                        EulerAngles = part.localEulerAngles.ToForge(),
                        Scale = Vector3.Scale(part.localScale, factor).ToForge()
                    } }
                });
            }
            if (edit == null) return new JObject { ["total"] = hits, ["parts"] = parts,
                ["truncated"] = hits > parts.Count }.ToString(Newtonsoft.Json.Formatting.None);
            if (hits == 0) throw new ArgumentException("shape.selection.empty: no matching parts.");
            return UnityEditPreview.Preview(root, new ShapeJsonSerializer().Serialize(patch));
        }

        private static bool Matches(Transform part, string id, UnityPartSemantics data, string key, string value)
        {
            return key switch
            {
                "role" => UnityPartRecognition.Identify(part, data).Role == value,
                "shapeType" => data?.ShapeType == value,
                "colorRole" => data?.ColorRole == value,
                "rigRole" => data != null && data.RigRoles.Contains(value),
                "tag" => part.tag == value,
                "name" => part.name.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0,
                "idPrefix" => id.StartsWith(value, StringComparison.Ordinal),
                "material" => part.TryGetComponent<Renderer>(out var renderer) &&
                    renderer.sharedMaterials.Any(m => m != null && m.name == value),
                _ => false
            };
        }

        private static Vector3 ReadVector(JToken token, Vector3 fallback)
        {
            if (token == null) return fallback;
            if (token is not JArray array || array.Count != 3 ||
                array.Any(n => n.Type != JTokenType.Float && n.Type != JTokenType.Integer))
                throw new ArgumentException("shape.selection.vector: use three numeric values.");
            return new Vector3((float)array[0], (float)array[1], (float)array[2]);
        }
    }
}
