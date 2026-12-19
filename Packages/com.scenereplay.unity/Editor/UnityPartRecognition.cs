using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Infers explainable part roles on demand without changing authored data.</summary>
    public static class UnityPartRecognition
    {
        internal readonly struct Match
        {
            internal readonly string Role, Evidence;
            internal Match(string role, string evidence) { Role = role; Evidence = evidence; }
        }

        private static readonly (string Role, string Words)[] Rules =
        {
            ("mechanical.shaft", "shaft spindle 转轴 主轴"),
            ("mechanical.flange", "flange 法兰"),
            ("mechanical.gear", "gear cog 齿轮"),
            ("building.beam", "beam girder 横梁"),
            ("building.roof", "roof rooftop eave shingle ridge 屋顶 屋檐"),
            ("building.door", "door doorway 门扇 房门"),
            ("building.window", "window glazing 窗"),
            ("building.wall", "wall facade 墙"),
            ("building.floor", "floor slab 地板"),
            ("building.column", "column pillar 柱"),
            ("building.stairs", "stair stairs staircase 楼梯"),
            ("furniture.seat", "seat cushion 坐垫 椅面"),
            ("furniture.back", "backrest chairback 靠背"),
            ("furniture.top", "tabletop desktop worktop countertop 桌面"),
            ("furniture.drawer", "drawer 抽屉"),
            ("furniture.shelf", "shelf shelves 隔板"),
            ("character.head", "head skull 头部"),
            ("character.hand", "hand palm 手掌"),
            ("character.foot", "foot ankle 脚"),
            ("character.arm", "arm forearm upperarm lowerarm elbow 手臂"),
            ("character.torso", "torso chest spine hips pelvis 躯干"),
            ("character.leg", "thigh shin calf lowerleg upperleg 大腿 小腿"),
            ("building", "building house tower architecture 建筑 房屋"),
            ("furniture", "chair table sofa cabinet desk bench 家具 椅子 桌子"),
            ("character", "character humanoid skeleton armature human 角色 骨架")
        };

        private static readonly (string Role, string[] Keywords)[] Keywords = Rules
            .Select(r => (r.Role, r.Words.Split(' '))).ToArray();

        private static string Tokens(string text) => " " + Regex.Replace(
            Regex.Replace(text ?? "", "([a-z])([A-Z])", "$1 $2").ToLowerInvariant(), "[^a-z\\u4e00-\\u9fff]+", " ") + " ";

        private static string Classify(string text)
        {
            string tokens = Tokens(text);
            foreach (var rule in Keywords)
                foreach (var word in rule.Keywords)
                    if (word[0] > 127 ? tokens.Contains(word) : tokens.Contains(" " + word + " ")) return rule.Role;
            return null;
        }

        internal static Match Identify(Transform t, UnityPartSemantics meta)
        {
            if (meta != null)
            {
                if (!string.IsNullOrEmpty(meta.RoleOverride)) return new Match(meta.RoleOverride, "override");
                foreach (var role in meta.RigRoles)
                {
                    var rig = Classify(role);
                    if (rig != null && rig.StartsWith("character.", StringComparison.Ordinal)) return new Match(rig, "rig");
                }
                var palette = Classify(meta.ColorRole);
                if (palette != null) return new Match(palette, "palette");
            }
            string name = Tokens(t.name);
            if (name.Contains(" leg ") || name.Contains(" top ") || name.Contains(" back ") || name.Contains(" arm "))
            {
                for (Transform parent = t.parent; parent != null; parent = parent.parent)
                {
                    string category = Classify(parent.name);
                    if (category == "furniture")
                        return new Match("furniture." + (name.Contains(" leg ") ? "leg" :
                            name.Contains(" top ") ? "top" : name.Contains(" back ") ? "back" : "arm"), "parent+name");
                    if (category == "character" && name.Contains(" leg ")) return new Match("character.leg", "parent+name");
                    if (category == "building") break;
                }
            }
            string byName = Classify(t.name);
            if (byName != null) return new Match(byName, "name");
            if (t.TryGetComponent<Renderer>(out var renderer))
            {
                foreach (var material in renderer.sharedMaterials)
                {
                    var role = material != null ? Classify(material.name) : null;
                    if (role != null) return new Match(role, "material");
                }
                var size = renderer.bounds.size;
                if (t.parent != null && Classify(t.parent.name) == "furniture" && size.y > 0)
                {
                    if (size.y > 3f * Mathf.Max(size.x, size.z)) return new Match("furniture.leg", "parent+proportions");
                    if (size.y * 5f < Mathf.Min(size.x, size.z) && Tokens(t.parent.name).Contains(" table "))
                        return new Match("furniture.top", "parent+proportions");
                }
            }
            return new Match("unknown", "insufficient");
        }

        /// <summary>Assign or clear explicit roles on bound native parts as one undoable edit.</summary>
        public static JObject Annotate(GameObject root, string json)
        {
            UnityModelEdit.RequireScene(root);
            var model = root.GetComponent<UnityShapeModel>();
            if (model == null || !model.IsImported)
                throw new ArgumentException("shape.role.model: select a bound native root.");
            var input = JObject.Parse(json, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (input.Count < 1 || input.Count > 256)
                throw new ArgumentException("shape.role.limit: provide 1 to 256 part IDs.");
            var metadata = model.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
            var changes = new List<(UnityPartSemantics part, string role)>();
            foreach (var field in input.Properties())
            {
                if (!model.TryGetTransform(field.Name, out var target) || target == null ||
                    !target.IsChildOf(root.transform) || !metadata.TryGetValue(target, out var part) || part == null)
                    throw new ArgumentException("shape.role.missing: refresh bindings for " + field.Name);
                if (field.Value.Type != JTokenType.Null && (field.Value.Type != JTokenType.String ||
                    ((string)field.Value).Length > 80 || !Regex.IsMatch((string)field.Value, @"\A[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*\z")))
                    throw new ArgumentException("shape.role.value: use a lowercase dotted role or null.");
                string role = (string)field.Value;
                if (role != part.RoleOverride) changes.Add((part, role));
            }
            if (changes.Count > 0) UnityModelEdit.Commit(() =>
            {
                Undo.RegisterCompleteObjectUndo(model, "Annotate native parts");
                foreach (var change in changes) change.part.RoleOverride = change.role;
                PrefabUtility.RecordPrefabInstancePropertyModifications(model);
            });
            return new JObject { ["changed"] = changes.Count };
        }

        /// <summary>Lists likely roles, evidence and stable IDs with a bounded page and category counts.</summary>
        public static string Report(GameObject root, int offset = 0, int limit = 32)
        {
            UnityModelEdit.RequireScene(root);
            if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentOutOfRangeException();
            var model = root.GetComponent<UnityShapeModel>();
            var ids = model?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var meta = model?.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
            var counts = new JObject();
            var rows = new JArray();
            int total = 0;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                UnityPartSemantics data = null;
                meta?.TryGetValue(t, out data);
                var match = Identify(t, data);
                counts[match.Role] = ((int?)counts[match.Role] ?? 0) + 1;
                if (total++ < offset || rows.Count >= limit) continue;
                rows.Add(new JObject
                {
                    ["id"] = ids != null && ids.TryGetValue(t, out var id) ? id : $"unity:{t.GetInstanceID()}",
                    ["name"] = t.name, ["role"] = match.Role, ["evidence"] = match.Evidence
                });
            }
            return new JObject { ["total"] = total, ["counts"] = counts, ["parts"] = rows }.ToString();
        }
    }
}
