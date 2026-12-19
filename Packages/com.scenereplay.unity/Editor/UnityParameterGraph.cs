using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Acyclic affine relationships between named procedural parameters.</summary>
    public static class UnityParameterGraph
    {
        public static JObject Read(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            var model = root.GetComponent<UnityShapeModel>() ?? throw new ArgumentException("Select a generated model.");
            return new JObject { ["links"] = JArray.Parse(string.IsNullOrEmpty(model.DependencyGraph) ? "[]" : model.DependencyGraph) };
        }

        private static float Number(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Float && value.Type != JTokenType.Integer) ||
                !float.IsFinite((float)value)) throw new ArgumentException("Expected finite graph coefficient or parameter.");
            return (float)value;
        }

        internal static JArray Expand(UnityShapeModel model,JArray links,JArray edits,bool install)
        {
            if (links.Count > 256 || edits.Count > 64) throw new ArgumentException("Graph size limit exceeded.");
            var endpoints = new Dictionary<string,(string id,string parameter,float current)>();
            var drivers = new Dictionary<string,(Dictionary<string,float> terms,float offset)>();
            var changes = new Dictionary<string,JObject>();
            var values = new Dictionary<string,float>();
            var dirty = new HashSet<string>();
            string Endpoint(JToken token)
            {
                string key = (string)token ?? "";
                int split = key.LastIndexOf('/');
                if (split <= 0) throw new ArgumentException("Expected nodeId/parameter.");
                if (endpoints.ContainsKey(key)) return key;
                string id = key.Substring(0,split), name = key.Substring(split+1);
                var meta = UnityGeometryEdit.Resolve(model,id);
                if (meta.SourceId != id) throw new ArgumentException("Use the source ID for mirrored nodes.");
                var param = UnityGeometryEdit.Capability(meta.ShapeType).Parameters.FirstOrDefault(p => p.Name == name)
                    ?? throw new ArgumentException("Unknown parameter " + key);
                float current = (float?)JObject.Parse(meta.Geometry)["parameters"]?[name] ?? param.DefaultValue;
                endpoints.Add(key,(id,name,current));
                return key;
            }
            foreach (var item in links)
            {
                if (item is not JObject link || link.Properties().Any(p => p.Name is not ("from" or "to" or "scale" or "offset" or "terms")))
                    throw new ArgumentException("Invalid graph rule.");
                var to = Endpoint(link["to"]);
                var terms = new Dictionary<string,float>();
                if (link["terms"] != null)
                {
                    if (link["terms"] is not JObject termsJson || termsJson.Count < 1 || termsJson.Count > 16 ||
                        link["from"] != null || link["scale"] != null)
                        throw new ArgumentException("Use either from/scale or 1–16 weighted terms.");
                    foreach (var term in termsJson.Properties()) terms.Add(Endpoint(term.Name),Number(term.Value));
                }
                else terms.Add(Endpoint(link["from"]),Number(link["scale"] ?? 1));
                if (!drivers.TryAdd(to,(terms,Number(link["offset"] ?? 0))))
                    throw new ArgumentException("Multiple drivers for " + to);
            }
            foreach (var input in edits)
            {
                if (input is not JObject edit || edit["nodeId"]?.Type != JTokenType.String || edit.Count < 2)
                    throw new ArgumentException("Expected a geometry edit.");
                string id = UnityGeometryEdit.Resolve(model,(string)edit["nodeId"]).SourceId;
                if (!changes.TryAdd(id,(JObject)edit.DeepClone())) throw new ArgumentException("Duplicate source.");
                if (edit["type"] != null && endpoints.Values.Any(e => e.id == id))
                    throw new ArgumentException("Detach parameter links before changing type.");
                if (edit["parameters"] is not JObject parameters) continue;
                foreach (var field in parameters.Properties())
                {
                    string key = id+"/"+field.Name;
                    if (drivers.ContainsKey(key)) throw new ArgumentException("Edit the driver of " + key);
                    values[key] = Number(field.Value);
                    dirty.Add(key);
                }
            }
            var visiting = new HashSet<string>();
            float Evaluate(string key)
            {
                if (values.TryGetValue(key,out float cached)) return cached;
                if (!visiting.Add(key)) throw new ArgumentException("Cycle at " + key);
                var node = endpoints[key];
                float value = node.current;
                if (drivers.TryGetValue(key,out var rule))
                {
                    double sum = rule.offset;
                    bool affected = install;
                    foreach (var term in rule.terms)
                    {
                        sum += (double)Evaluate(term.Key)*term.Value;
                        affected |= dirty.Contains(term.Key);
                    }
                    value = (float)sum;
                    if (!float.IsFinite(value)) throw new ArgumentException("Nonfinite result for " + key);
                    if (affected)
                    {
                        dirty.Add(key);
                        if (!changes.TryGetValue(node.id,out var edit))
                            changes[node.id] = edit = new JObject { ["nodeId"] = node.id };
                        if (edit["parameters"] == null) edit["parameters"] = new JObject();
                        edit["parameters"][node.parameter] = value;
                    }
                }
                visiting.Remove(key);
                return values[key] = value;
            }
            foreach (string target in drivers.Keys) Evaluate(target);
            return new JArray(changes.Values);
        }

        public static JObject Preview(GameObject root,string json)
        {
            UnityEditPreview.Clear();
            UnityModelEdit.RequireScene(root);
            var model = root.GetComponent<UnityShapeModel>();
            if (model == null || model.IsImported) throw new ArgumentException("Select a generated model.");
            var doc = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (doc.Count != 1 || doc["links"] is not JArray links) throw new ArgumentException("Supply links.");
            var before = model.DependencyGraph;
            var snapshot = model.EnumerateSemantics().Select(p => p.Value.Geometry).ToArray();
            var expanded = Expand(model,links,new JArray(),true);
            var changes = new JArray();
            var plan = expanded.Count == 0 ? null : new UnityGeometryEdit.Plan(root,expanded,changes,expanded:true);
            changes.Add(new JObject { ["links"] = links });
            return JObject.Parse(UnityEditPreview.Stage(root,changes,0,() =>
            {
                if (model == null || model.DependencyGraph != before ||
                    !snapshot.SequenceEqual(model.EnumerateSemantics().Select(p => p.Value.Geometry)))
                    throw new InvalidOperationException("Geometry changed before graph installation.");
                plan?.Check();
                UnityModelEdit.Commit(() =>
                {
                    Undo.RegisterCompleteObjectUndo(model,"Set parameter graph");
                    plan?.Write();
                    model.DependencyGraph = links.Count == 0 ? "" : links.ToString(Newtonsoft.Json.Formatting.None);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(model);
                });
                return 1+(plan?.Count ?? 0);
            }));
        }
    }
}
