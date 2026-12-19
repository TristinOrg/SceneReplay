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

        /// <summary>Propose editable rules from repeated siblings and face contacts. Never installs guesses.</summary>
        public static JObject Infer(GameObject root)
        {
            var assembly = JObject.Parse(UnityAssembly.Infer(root,proportional:true));
            var links = new JArray();
            var evidence = new JArray();
            var report = new JObject { ["graph"] = new JObject { ["links"] = links },
                ["constraints"] = UnityContactExpressions.Describe(assembly), ["assembly"] = assembly, ["proposed"] = 0, ["evidence"] = evidence };
            var model = root.GetComponent<UnityShapeModel>();
            if ((model == null || model.IsImported) && root.GetComponentsInChildren<MeshFilter>(true).Length==1)
            {
                try { report["merged"] = Merged(root); }
                catch (ArgumentException e) { report["mergedUnavailable"] = e.Message; }
            }
            if (model == null) return report;
            var existing = (JArray)Read(root)["links"];
            var occupied = existing.SelectMany(l => new[] {(string)l["to"],(string)l["from"]}
                .Concat((l["terms"] as JObject)?.Properties().Select(t => t.Name) ?? Enumerable.Empty<string>())).ToHashSet();
            var groups = model.EnumerateSemantics().Where(p => !string.IsNullOrEmpty(p.Value.Geometry) &&
                p.Key.TryGetComponent<MeshFilter>(out _) && model.TryGetNodeId(p.Key,out var id) && id == p.Value.SourceId)
                .OrderBy(p => p.Value.SourceId,StringComparer.Ordinal)
                .GroupBy(p => (p.Value.Geometry,p.Value.RoleOverride,p.Value.ColorRole,
                    WorldBasis(p.Key,0),WorldBasis(p.Key,1),WorldBasis(p.Key,2)));
            var sources = new HashSet<string>();
            foreach (var group in groups)
            {
                var members = group.ToArray();
                if (members.Length < 2 || members.Select(p => p.Key.position).Distinct().Count() != members.Length) continue;
                bool nested=members.Select(p=>p.Key.parent).Distinct().Count()>1;
                var lead = members[0].Value;
                var geometry=JObject.Parse(lead.Geometry);
                // Coordinate rules use the local recipe frame. A different hierarchy need not
                // have the same local rotation or scale to describe an equivalent world part.
                var fields=new List<string>();
                if (lead.ShapeType=="lowpoly/lathe-profile" && geometry["profile"] is JArray rings && rings.Count<=64)
                {
                    for (int i=0;i<rings.Count;i++) fields.Add("@/profile/"+i+"/x");
                }
                else if (geometry["parameters"] is JObject parameters && parameters.Count>0)
                {
                    var catalog=UnityGeometryEdit.Capability(lead.ShapeType).Parameters;
                    fields.AddRange(parameters.Properties().Where(f=>catalog.Any(c=>c.Name==f.Name && !c.WholeNumber))
                        .Select(f=>f.Name));
                }
                foreach (var field in fields)
                {
                    string from = lead.SourceId+"/"+field;
                    if (occupied.Contains(from)) continue;
                    foreach (var other in members.Skip(1))
                    {
                        string to = other.Value.SourceId+"/"+field;
                        if (occupied.Contains(to)) continue;
                        sources.Add(other.Value.SourceId);
                        if (links.Count+existing.Count >= 256 || sources.Count >= 64)
                            throw new ArgumentException("Narrow selection before inferring dependencies.");
                        links.Add(new JObject { ["from"] = from, ["to"] = to });
                        evidence.Add(new JObject { ["target"] = to, ["copies"] = members.Length,
                            ["crossHierarchy"]=nested, ["reason"]="identical recipes, roles and world axes at distinct locations" });
                    }
                }
            }
            UnityContactExpressions.Propose(model,assembly,occupied,links,evidence);
            if (links.Count+existing.Count>256 || links.Concat(existing).Select(l=>Node((string)l["to"])).Distinct().Count()>64)
                throw new ArgumentException("Narrow selection before inferring dependencies.");
            report["graph"]["links"] = new JArray(existing.Concat(links));
            report["proposed"] = evidence.Count;
            return report;
        }

        // In a merged FBX there is only one transform. Measure support equations on the islands
        // before the caller creates any hybrid objects. Coordinates are relative to the panel center.
        private static JObject Merged(GameObject root)
        {
            var scan = new UnityMeshRegions(root,null);
            var rules = new JArray();
            var parts = new JArray();
            var pairs = UnityRegionSymmetry.Pairs(scan,out _);
            foreach (var p in scan.Parts)
            {
                var row = new JObject { ["id"]=p.Id, ["role"]=p.Role, ["score"]=p.Score,
                    ["size"]=UnityMeshRegions.Vec(p.Box.size), ["center"]=UnityMeshRegions.Vec(p.Box.center) };
                if (pairs.TryGetValue(p,out var mirror)) row["mirror"]=mirror.Id;
                parts.Add(row);
            }
            foreach (var leg in scan.Parts.Where(p=>p.Role=="furniture.leg"))
            {
                var panels = scan.Parts.Where(p => (p.Role=="furniture.seat" || p.Role=="furniture.top") &&
                    Mathf.Abs(p.Box.min.y-leg.Box.max.y)<=0.001f &&
                    p.Box.min.x<=leg.Box.min.x && p.Box.max.x>=leg.Box.max.x &&
                    p.Box.min.z<=leg.Box.min.z && p.Box.max.z>=leg.Box.max.z).ToArray();
                if (panels.Length!=1) continue;
                var panel = panels[0];
                foreach (int i in new[] {0,2})
                {
                    float span = panel.Box.size[i]-leg.Box.size[i];
                    if (span<=0.0001f) continue;
                    float slope = (leg.Box.center[i]-panel.Box.center[i])/span;
                    rules.Add(new JObject { ["driver"]=panel.Id, ["target"]=leg.Id, ["axis"]="xyz"[i].ToString(),
                        ["scale"]=slope, ["offset"]=-slope*leg.Box.size[i],
                        ["evidence"]="contained support face", ["mirrored"]=pairs.ContainsKey(leg) });
                }
            }
            return new JObject { ["basis"]="meshLocal", ["parts"]=parts, ["supportRules"]=rules,
                ["formula"]="targetCenter - driverCenter = scale * driverSize + offset" };
        }

        private static Vector3Int WorldBasis(Transform t,int axis) =>
            Vector3Int.RoundToInt((Vector3)t.localToWorldMatrix.GetColumn(axis)*100000);

        private static string Node(string key)
        {
            int split=key.LastIndexOf("/@/",StringComparison.Ordinal);
            if (split<0) split=key.LastIndexOf('/');
            if (split<=0) throw new ArgumentException("Expected nodeId/parameter or nodeId/@/profile/index/x.");
            return key.Substring(0,split);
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
                if (endpoints.ContainsKey(key)) return key;
                string id=Node(key), name=key.Substring(id.Length+1);
                var meta = UnityGeometryEdit.Resolve(model,id);
                if (meta.SourceId != id) throw new ArgumentException("Use the source ID for mirrored nodes.");
                if (name.StartsWith("@/",StringComparison.Ordinal))
                {
                    float coordinate=Number(UnityGeometryEdit.Coordinate(JObject.Parse(meta.Geometry),name.Substring(1)));
                    endpoints.Add(key,(id,name,coordinate));
                    return key;
                }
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
                if (endpoints.Values.Any(e=>e.id==id && e.parameter.StartsWith("@/",StringComparison.Ordinal)) &&
                    edit.Properties().Any(p=>p.Name is not ("nodeId" or "coordinates")))
                    throw new ArgumentException("Detach coordinate links before changing profile topology.");
                bool coords=edit["coordinates"]!=null;
                if (edit[coords?"coordinates":"parameters"] is not JObject parameters) continue;
                foreach (var field in parameters.Properties())
                {
                    string key = id+(coords?"/@":"/")+field.Name;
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
                        bool coordinate=node.parameter.StartsWith("@/",StringComparison.Ordinal);
                        string kind=coordinate ? "coordinates" : "parameters";
                        if (edit[kind]==null) edit[kind]=new JObject();
                        edit[kind][coordinate ? node.parameter.Substring(1) : node.parameter] = value;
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
