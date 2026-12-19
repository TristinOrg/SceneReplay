using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Bind assertions before a trial and measure the very same parts after all actions.</summary>
    public static class UnityResultChecks
    {
        private sealed class Check
        {
            internal Transform Target;
            internal string Id, Role;
            internal string[] Preserved;
            internal int Axis;
            internal float Length, Tolerance, Before;
        }

        private static float Number(JToken field,string name)
        {
            if (field?.Type is not (JTokenType.Integer or JTokenType.Float) ||
                !float.IsFinite((float)field) || (float)field < 0)
                throw new ArgumentException("Expected a finite nonnegative "+name+".");
            return (float)field;
        }

        private static Transform ResolveRole(UnityShapeModel model,string role)
        {
            var matches = model.EnumerateSemantics().Where(p => p.Key.TryGetComponent<Renderer>(out _) &&
                (!string.IsNullOrEmpty(p.Value.RoleOverride) ? p.Value.RoleOverride==role :
                 p.Value.ColorRole==role || UnityPartRecognition.Identify(p.Key,p.Value).Role==role)).Take(2).ToArray();
            if (matches.Length!=1)
                throw new ArgumentException("Expected exactly one renderer with role "+role+".");
            return matches[0].Key;
        }

        private static float Measure(Transform target,int axis)
        {
            var renderers = target.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length==0) throw new ArgumentException("A length check requires a renderer.");
            Bounds box = renderers[0].bounds;
            foreach (var renderer in renderers)
            {
                if (renderer is MeshRenderer && renderer.GetComponent<MeshFilter>()?.sharedMesh==null)
                    throw new ArgumentException("Missing mesh at "+renderer.name+".");
                var b = renderer.bounds;
                if (!float.IsFinite(b.size.sqrMagnitude) || !float.IsFinite(b.center.sqrMagnitude))
                    throw new ArgumentException("Invalid world bounds.");
                box.Encapsulate(b);
            }
            if (!float.IsFinite(box.size[axis])) throw new ArgumentException("Invalid world length.");
            return box.size[axis];
        }

        // Include inactive descendants in group assertions. Cache per invocation, never across trials.
        private static string[] Snapshot(Transform target,Dictionary<Transform,string> cache)
        {
            return target.GetComponentsInChildren<Transform>(true).Select(part =>
            {
                if (!cache.TryGetValue(part,out var stamp))
                    cache[part] = stamp = UnitySelectionStamp.Part(part);
                return stamp;
            }).ToArray();
        }

        public static Func<GameObject,JObject> Capture(GameObject root,JArray checks)
        {
            UnityModelEdit.RequireScene(root);
            var model = root.GetComponent<UnityShapeModel>();
            if (model==null || checks==null || checks.Count<1 || checks.Count>16)
                throw new ArgumentException("Supply 1 to 16 checks on a bound model.");
            var rules = new List<Check>();
            var captured = new Dictionary<Transform,string>();
            foreach (var item in checks)
            {
                if (item is not JObject doc || (doc["nodeId"]==null)==(doc["role"]==null))
                    throw new ArgumentException("Use exactly one of nodeId and role.");
                var key = doc["nodeId"] ?? doc["role"];
                if (key.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)key))
                    throw new ArgumentException("Expected a nonempty selector.");
                var rule = new Check { Role=(string)doc["role"] };
                if (rule.Role!=null)
                {
                    rule.Target = ResolveRole(model,rule.Role);
                    if (!model.TryGetNodeId(rule.Target,out rule.Id))
                        throw new ArgumentException("Missing role binding.");
                }
                else
                {
                    rule.Id = (string)key;
                    if (!model.TryGetTransform(rule.Id,out rule.Target))
                        throw new ArgumentException("Unknown nodeId "+rule.Id+".");
                }
                if (rule.Target==null || !rule.Target.IsChildOf(root.transform))
                    throw new ArgumentException("Target outside the selected model.");
                if (doc["preserve"]!=null)
                {
                    if (doc.Count!=2 || doc["preserve"].Type!=JTokenType.Boolean || !(bool)doc["preserve"])
                        throw new ArgumentException("Use preserve:true alone with the selector.");
                    rule.Preserved = Snapshot(rule.Target,captured);
                }
                else
                {
                    if (doc.Count!=(doc["tolerance"]==null ? 3 : 4) || doc["axis"]?.Type!=JTokenType.String ||
                        (string)doc["axis"] is not ("x" or "y" or "z"))
                        throw new ArgumentException("Use axis x, y or z, length and optional tolerance.");
                    rule.Axis = "xyz".IndexOf((string)doc["axis"],StringComparison.Ordinal);
                    rule.Length = Number(doc["length"],"length");
                    rule.Tolerance = doc["tolerance"]==null ? 0.0001f : Number(doc["tolerance"],"tolerance");
                    rule.Before = Measure(rule.Target,rule.Axis);
                }
                rules.Add(rule);
            }
            return current =>
            {
                var rows = new JArray();
                var cache = new Dictionary<Transform,string>();
                foreach (var rule in rules)
                {
                    var row = new JObject { ["nodeId"]=rule.Id, ["passed"]=false };
                    rows.Add(row);
                    if (rule.Role!=null) row["role"] = rule.Role;
                    if (rule.Preserved!=null) row["preserve"] = true;
                    else
                    {
                        row["axis"] = "xyz"[rule.Axis].ToString();
                        row["length"] = rule.Length;
                        row["tolerance"] = rule.Tolerance;
                        row["before"] = rule.Before;
                    }
                    try
                    {
                        if (current==null || current!=root || model==null || current.GetComponent<UnityShapeModel>()!=model ||
                            rule.Target==null || !rule.Target.IsChildOf(root.transform) ||
                            !model.TryGetTransform(rule.Id,out var part) || part!=rule.Target ||
                            rule.Role!=null && ResolveRole(model,rule.Role)!=part)
                        {
                            row["reason"] = "Model or target changed.";
                            continue;
                        }
                        if (rule.Preserved!=null)
                        {
                            bool same = rule.Preserved.SequenceEqual(Snapshot(part,cache));
                            row["passed"] = same;
                            if (!same) row["reason"] = "Protected subtree changed.";
                        }
                        else
                        {
                            float actual = Measure(part,rule.Axis);
                            float error = Mathf.Abs(actual-rule.Length);
                            row["actual"] = actual;
                            row["error"] = error;
                            row["passed"] = error<=rule.Tolerance;
                            if (error>rule.Tolerance) row["reason"] = "World length outside tolerance.";
                        }
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnityException)
                    {
                        row["reason"] = e.Message;
                    }
                }
                return new JObject { ["passed"]=rows.All(r => (bool)r["passed"]), ["results"]=rows };
            };
        }
    }
}
