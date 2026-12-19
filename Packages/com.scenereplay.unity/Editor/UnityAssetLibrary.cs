using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Project-local immutable definitions and references to native prefab assets.</summary>
    public static class UnityAssetLibrary
    {
        private const string Folder = "UserSettings/SceneReplayAssets";

        private static string Entry(string id)
        {
            if (!Guid.TryParseExact(id, "N", out var guid))
                throw new ArgumentException("shape.library.id: expected a library entry ID.");
            return Path.Combine(Folder, guid.ToString("N") + ".json");
        }

        /// <summary>Store one validated definition snapshot or an Assets/ prefab reference.</summary>
        public static JObject Add(string label, string json, string asset)
        {
            if (string.IsNullOrWhiteSpace(label) || label.Length > 128 || (json == null) == (asset == null))
                throw new ArgumentException("shape.library.input: supply a label and exactly one source.");
            string id = Guid.NewGuid().ToString("N");
            var item = new JObject { ["id"] = id, ["label"] = label.Trim() };
            if (json != null)
            {
                var serializer = new ShapeJsonSerializer();
                var definition = serializer.DeserializeShape(json);
                if (!ShapeAutomationCatalogRegistry.GetModelCompilers().Any(c => c.CanCompile(definition)))
                    throw new ArgumentException("shape.library.compiler: no registered compiler.");
                item["definition"] = JObject.Parse(serializer.Serialize(definition));
            }
            else
            {
                if (!asset.StartsWith("Assets/", StringComparison.Ordinal) || asset.Contains("..") ||
                    !PrefabUtility.IsPartOfPrefabAsset(AssetDatabase.LoadAssetAtPath<GameObject>(asset)))
                    throw new ArgumentException("shape.library.asset: expected a project prefab or model.");
                item["guid"] = AssetDatabase.AssetPathToGUID(asset);
            }
            Directory.CreateDirectory(Folder);
            using (var stream = new FileStream(Entry(id), FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream)) writer.Write(item.ToString());
            return Summary(item);
        }

        private static JObject Summary(JObject item)
        {
            var result = new JObject { ["id"] = item["id"], ["label"] = item["label"] };
            if (item["guid"] == null) result["kind"] = "definition";
            else
            {
                result["kind"] = "native";
                string path = AssetDatabase.GUIDToAssetPath((string)item["guid"]);
                result["path"] = path;
                result["missing"] = string.IsNullOrEmpty(path) || AssetDatabase.LoadAssetAtPath<GameObject>(path) == null;
            }
            return result;
        }

        /// <summary>Resolve current native paths and page through sorted matching entries.</summary>
        public static JObject List(string filter, int offset, int limit)
        {
            if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentOutOfRangeException();
            var rows = new JArray();
            int total = 0;
            if (Directory.Exists(Folder))
            foreach (string path in Directory.EnumerateFiles(Folder, "*.json").OrderBy(p => p, StringComparer.Ordinal))
            {
                var item = Read(Path.GetFileNameWithoutExtension(path));
                if (((string)item["label"]).IndexOf(filter ?? "", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (total++ >= offset && rows.Count < limit) rows.Add(Summary(item));
            }
            return new JObject { ["total"] = total, ["entries"] = rows };
        }

        private static JObject Read(string id)
        {
            var item = JObject.Parse(File.ReadAllText(Entry(id)));
            if ((string)item["id"] != id || string.IsNullOrWhiteSpace((string)item["label"]) ||
                (item["definition"] == null) == (item["guid"] == null))
                throw new InvalidDataException("shape.library.invalid: malformed entry " + id);
            return item;
        }

        /// <summary>Retrieve a portable snapshot for reuse as a template.</summary>
        public static JObject Get(string id) => Read(id)["definition"] as JObject ??
            throw new InvalidOperationException("shape.library.native: use library-place for linked models.");

        /// <summary>Create a new undoable instance and select it.</summary>
        public static JObject Place(string id)
        {
            var item = Read(id);
            if (item["guid"] != null)
                return JObject.Parse(UnityNativeBinding.Bind(null, AssetDatabase.GUIDToAssetPath((string)item["guid"])));
            var root = UnitySceneAssets.Create(item["definition"].ToString());
            return new JObject { ["name"] = root.name, ["bindings"] = root.GetComponent<UnityShapeModel>().BindingCount };
        }
    }
}
