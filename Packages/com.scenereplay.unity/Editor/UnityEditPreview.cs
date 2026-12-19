using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Stages one bounded, single-use preview per Editor domain for the automation bridge.</summary>
    public static class UnityEditPreview
    {
        private static Func<int> pending;
        private static GameObject selection;
        private static string ticket;
        private static Action verifyContext;

        /// <summary>Returns the exact before and requested values. No scene changes are made.</summary>
        public static string Preview(GameObject root, string json) => Preview(root, json, null);

        internal static string Preview(GameObject root, string json, Action verify)
        {
            Clear();
            UnityModelEdit.RequireScene(root);
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            var doc = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read() || (string)doc["schema"] != ShapePatchDocument.CurrentSchema ||
                doc["operations"] is not JArray operations || operations.Count < 1 || operations.Count > 64)
                throw new ArgumentException("shape.patch.invalid: supply 1 to 64 versioned updates.");
            var changes = new JArray();
            var model = root.GetComponent<UnityShapeModel>();
            var patch = new ShapePatchDocument();
            foreach (var operation in operations)
            {
                // ShapeJsonSerializer also emits neutral structural fields for update operations.
                if (operation is JObject fields)
                {
                    if (fields["parentId"]?.Type == JTokenType.String && (string)fields["parentId"] == "")
                        fields.Remove("parentId");
                    if (fields["siblingIndex"]?.Type == JTokenType.Integer && (int)fields["siblingIndex"] == -1)
                        fields.Remove("siblingIndex");
                }
                if (operation is not JObject op || op.Count != 3 || (string)op["kind"] != "updateNode" ||
                    op["nodeId"]?.Type != JTokenType.String || op["update"] is not JObject update)
                    throw new ArgumentException("shape.patch.invalid: expected kind, nodeId and update.");
                string id = (string)op["nodeId"];
                var target = UnityModelEdit.Resolve(root, model, id);
                var values = new ShapeNodeUpdate();
                var before = new JObject();
                foreach (var property in update.Properties())
                {
                    if (property.Name == "name" && property.Value.Type == JTokenType.String)
                    {
                        values.Name = (string)property.Value;
                        before["name"] = target.name;
                    }
                    else if (property.Name == "transform" && property.Value is JObject local && local.Count == 3)
                    {
                        values.Transform = new ShapeTransform
                        {
                            Position = ReadVector(local["position"]), Scale = ReadVector(local["scale"]),
                            EulerAngles = ReadVector(local["eulerAngles"])
                        };
                        before["transform"] = UnityModelInventory.Local(target);
                    }
                    else throw new ArgumentException("shape.patch.unsupported: use name or a complete local transform.");
                }
                patch.Operations.Add(new() { Kind = ShapePatchOperationKind.UpdateNode, NodeId = id, Update = values });
                changes.Add(new JObject { ["id"] = id, ["before"] = before, ["after"] = update.DeepClone() });
            }
            var edit = new UnityModelEdit(root, patch);
            return Stage(root, changes, edit.AffectedTransformCount, () =>
            {
                edit.Apply();
                return edit.ChangedCount;
            }, verify);
        }

        internal static string Stage(GameObject root, JArray changes, int affected, Func<int> apply, Action verify = null)
        {
            pending = apply;
            selection = root;
            verifyContext = verify;
            ticket = Guid.NewGuid().ToString("N");
            return new JObject { ["ticket"] = ticket, ["root"] = root.name, ["changes"] = changes,
                ["affectedTransforms"] = affected }.ToString(Formatting.None);
        }

        /// <summary>Consumes the matching preview only for its original selection.</summary>
        public static int Apply(GameObject root, string token)
        {
            if (pending == null || token != ticket || root == null || selection != root)
                throw new InvalidOperationException("shape.preview.stale: query the selection and preview again.");
            var plan = pending;
            var verify = verifyContext;
            Clear();
            verify?.Invoke();
            return plan();
        }

        internal static void Clear()
        {
            pending = null;
            verifyContext = null;
            selection = null;
            ticket = null;
        }

        private static ForgeVector3 ReadVector(JToken value)
        {
            if (value is not JObject vector || vector.Count != 3)
                throw new ArgumentException("shape.vector.required: supply x, y and z.");
            float Number(string key)
            {
                var item = vector[key];
                if (item?.Type != JTokenType.Integer && item?.Type != JTokenType.Float)
                    throw new ArgumentException("shape.number.required: supply numeric components.");
                return (float)item;
            }
            return new ForgeVector3(Number("x"), Number("y"), Number("z"));
        }
    }
}
