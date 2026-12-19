using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Stores project-local checkpoints independently of the Unity undo stack and scene instance IDs.</summary>
    public static class UnityModelHistory
    {
        private const string Folder = "UserSettings/SceneReplayHistory";
        private const string Schema = "scenereplay.local-checkpoint/1";
        private static string FileName(string revision)
        {
            if (!Guid.TryParseExact(revision, "N", out var key))
                throw new ArgumentException("shape.history.id: supply a checkpoint ID.");
            return Path.Combine(Folder, key.ToString("N") + ".json");
        }

        private static UnityShapeModel Model(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            if (!root.TryGetComponent<UnityShapeModel>(out var model) || model.BindingCount == 0)
                throw new ArgumentException("shape.history.bindings: select a generated model with stable IDs.");
            return model;
        }

        private static JObject Capture(UnityShapeModel model)
        {
            var ids = model.EnumerateBindings().ToDictionary(x => x.Key, x => x.Value);
            if (ids.Count != model.BindingCount || !ids.ContainsKey(model.transform))
                throw new InvalidOperationException("shape.history.missing: repair missing bindings before checkpointing.");
            var attributes = model.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
            var nodes = new JObject();
            var geometry = new JObject();
            foreach (var binding in model.EnumerateBindings())
            {
                Transform t = binding.Key;
                string parent = "";
                if (t != model.transform && (t.parent == null || !ids.TryGetValue(t.parent, out parent)))
                    throw new InvalidOperationException("shape.history.hierarchy: unbound parent.");
                nodes[binding.Value] = new JObject
                {
                    ["parent"] = parent, ["name"] = t.name, ["active"] = t.gameObject.activeSelf,
                    ["transform"] = UnityModelInventory.Local(t)
                };
                if (attributes.TryGetValue(t, out var data) && data.SourceId == binding.Value &&
                    !string.IsNullOrEmpty(data.Geometry)) geometry[binding.Value] = JObject.Parse(data.Geometry);
            }
            return new JObject { ["root"] = ids[model.transform], ["nodes"] = nodes, ["geometry"] = geometry };
        }

        /// <summary>Writes a new immutable revision with an optional label.</summary>
        public static string Save(GameObject root, string label = null)
        {
            if (label?.Length > 120) throw new ArgumentException("shape.history.label: use at most 120 characters.");
            var snapshot = Capture(Model(root));
            string revision = Guid.NewGuid().ToString("N");
            var header = new JObject
            {
                ["schema"] = Schema, ["revision"] = revision, ["root"] = snapshot["root"],
                ["label"] = label ?? "", ["utc"] = DateTime.UtcNow.ToString("O"),
                ["count"] = ((JObject)snapshot["nodes"]).Count
            };
            Directory.CreateDirectory(Folder);
            string path = FileName(revision);
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, header.ToString(Formatting.None) + "\n" + snapshot.ToString(Formatting.None));
                File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return header.ToString(Formatting.None);
        }

        private static JObject Parse(string line)
        {
            using var reader = new JsonTextReader(new StringReader(line ?? "")) { DateParseHandling = DateParseHandling.None };
            return JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }

        /// <summary>Lists revision headers for the selected root ID, newest first.</summary>
        public static string List(GameObject root, int offset = 0, int limit = 32)
        {
            var model = Model(root);
            if (!model.TryGetNodeId(root.transform, out var id) || offset < 0 || limit < 1 || limit > 100)
                throw new ArgumentException("shape.history.page: check selection and page parameters.");
            var headers = new List<JObject>();
            int unreadable = 0;
            if (Directory.Exists(Folder))
                foreach (string path in Directory.EnumerateFiles(Folder, "*.json"))
                {
                    try
                    {
                        using var stream = File.OpenText(path);
                        var h = Parse(stream.ReadLine());
                        if ((string)h["schema"] == Schema && (string)h["root"] == id) headers.Add(h);
                    }
                    catch (JsonException) { unreadable++; }
                    catch (IOException) { unreadable++; }
                }
            return new JObject
            {
                ["total"] = headers.Count, ["unreadable"] = unreadable,
                ["revisions"] = new JArray(headers.OrderByDescending(h => (string)h["utc"], StringComparer.Ordinal)
                    .Skip(offset).Take(limit))
            }.ToString(Formatting.None);
        }

        /// <summary>Previews restoration of bound node fields and geometry. Structural conflicts are rejected.</summary>
        public static string Restore(GameObject root, string revision)
        {
            UnityEditPreview.Clear();
            var model = Model(root);
            using var stream = File.OpenText(FileName(revision));
            var header = Parse(stream.ReadLine());
            var saved = Parse(stream.ReadLine());
            var now = Capture(model);
            var nodes = (JObject)now["nodes"];
            var target = (JObject)saved["nodes"];
            var geometry = (JObject)saved["geometry"];
            if ((string)header["schema"] != Schema || (string)header["revision"] != revision ||
                (string)saved["root"] != (string)now["root"] || target == null || nodes.Count != target.Count ||
                geometry == null || geometry.Count != ((JObject)now["geometry"]).Count)
                throw new InvalidOperationException("shape.history.incompatible: different checkpoint or binding set.");

            var changes = new JArray();
            var patch = new ShapePatchDocument();
            var activation = new List<(GameObject part, bool value)>();
            foreach (var p in nodes.Properties())
            {
                var wanted = target[p.Name];
                if (wanted == null || (string)p.Value["parent"] != (string)wanted["parent"])
                    throw new InvalidOperationException($"shape.history.parent: incompatible binding '{p.Name}'.");
                if (JToken.DeepEquals(p.Value, wanted)) continue;
                if (wanted["name"]?.Type != JTokenType.String || wanted["active"]?.Type != JTokenType.Boolean ||
                    wanted["transform"] is not JObject local)
                    throw new ArgumentException("shape.history.invalid: incomplete checkpoint.");
                var update = new ShapeNodeUpdate();
                if ((string)p.Value["name"] != (string)wanted["name"]) update.Name = (string)wanted["name"];
                if (!JToken.DeepEquals(p.Value["transform"], local))
                    update.Transform = local.ToObject<ShapeTransform>();
                if (update.Transform != null || update.Name != null)
                    patch.Operations.Add(new ShapePatchOperation { Kind = ShapePatchOperationKind.UpdateNode,
                        NodeId = p.Name, Update = update });
                if ((bool)p.Value["active"] != (bool)wanted["active"])
                    activation.Add((UnityModelEdit.Resolve(root, model, p.Name).gameObject, (bool)wanted["active"]));
                changes.Add(new JObject { ["id"] = p.Name, ["before"] = p.Value, ["after"] = wanted });
            }

            var meshEdits = new JArray();
            foreach (var item in geometry.Properties())
            {
                if (now["geometry"][item.Name] == null) throw new InvalidOperationException("shape.history.geometry: incompatible sources.");
                if (JToken.DeepEquals(now["geometry"][item.Name], item.Value)) continue;
                var edit = (JObject)item.Value.DeepClone();
                edit["nodeId"] = item.Name;
                meshEdits.Add(edit);
            }
            if (changes.Count + meshEdits.Count == 0)
                return new JObject { ["revision"] = revision, ["unchanged"] = true }.ToString(Formatting.None);
            var fields = new UnityModelEdit(root, patch);
            var meshes = meshEdits.Count == 0 ? null : new UnityGeometryEdit.Plan(root, meshEdits, changes, true);
            return UnityEditPreview.Stage(root, changes, fields.AffectedTransformCount, () =>
            {
                if (model == null || !JToken.DeepEquals(now, Capture(model)))
                    throw new InvalidOperationException("shape.edit.conflict: model changed since restore preview.");
                fields.Check();
                meshes?.Check();
                UnityModelEdit.Commit(() =>
                {
                    meshes?.Write();
                    fields.Write();
                    foreach (var (part, value) in activation)
                    {
                        Undo.RecordObject(part, "Restore active state");
                        part.SetActive(value);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(part);
                    }
                });
                return changes.Count;
            });
        }
    }
}
