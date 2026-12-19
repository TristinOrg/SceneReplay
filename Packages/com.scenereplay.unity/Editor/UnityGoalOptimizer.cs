using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Search numeric geometry targets with backtracking, graph propagation and visual gates.</summary>
    public static class UnityGoalOptimizer
    {
        public static JObject Run(GameObject root,string json)
        {
            UnityModelEdit.RequireScene(root);
            var model = root.GetComponent<UnityShapeModel>();
            var request = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            int passes = (int?)request["passes"] ?? 6;
            float minimum = (float?)request["minSilhouetteIoU"] ?? 0.85f;
            float limit = (float?)request["maxStep"] ?? 1f;
            if (model == null || model.IsImported || request["goals"] is not JArray goals ||
                goals.Count < 1 || goals.Count > 16 || passes < 1 || passes > 12 ||
                !float.IsFinite(minimum) || minimum < 0 || minimum > 1 || !float.IsFinite(limit) || limit <= 0)
                throw new ArgumentException("Select procedural geometry and supply 1–16 goals with valid bounds.");
            var targets = new Dictionary<(string id,string name),float>();
            var defaults = new Dictionary<(string id,string name),float>();
            foreach (var goal in goals)
            {
                string id = (string)goal["nodeId"], name = (string)goal["parameter"];
                var data = UnityGeometryEdit.Resolve(model,id ?? "");
                var cap = UnityGeometryEdit.Capability(data.ShapeType).Parameters.SingleOrDefault(p => p.Name == name);
                if (cap == null || cap.WholeNumber || goal["value"] == null || goal["value"].Type is not (JTokenType.Float or JTokenType.Integer))
                    throw new ArgumentException("Each goal needs a continuous parameter and numeric target.");
                float value = (float)goal["value"];
                if (!float.IsFinite(value) || value < cap.Minimum || value > cap.Maximum ||
                    (cap.MinimumExclusive && value == cap.Minimum) || !targets.TryAdd((id,name),value))
                    throw new ArgumentException("Invalid or duplicate parameter goal.");
                defaults[(id,name)] = cap.DefaultValue;
            }
            float Current((string id,string name) key)
            {
                var meta = UnityGeometryEdit.Resolve(model,key.id);
                return (float?)JObject.Parse(meta.Geometry)["parameters"]?[key.name] ?? defaults[key];
            }
            float Error() => targets.Max(p => Mathf.Abs(p.Value-Current(p.Key)));
            var baseline = UnityQualityBaseline.Capture(root);
            var original = new UnityReviewRender(root,256,true);
            var attempts = new JArray();
            float before = Error(), best = before;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                for (int i=0;i<passes && best>0.00001f;i++)
                {
                    var edits = new JArray();
                    foreach (var batch in targets.GroupBy(p => p.Key.id))
                    {
                        var values = new JObject();
                        foreach (var pair in batch)
                            values[pair.Key.name] = Mathf.MoveTowards(Current(pair.Key),pair.Value,limit);
                        edits.Add(new JObject { ["nodeId"]=batch.Key, ["parameters"]=values });
                    }
                    var plan = JObject.Parse(UnityGeometryEdit.Run(root,new JObject { ["edits"]=edits }.ToString()));
                    Undo.IncrementCurrentGroup();
                    int trial = Undo.GetCurrentGroup();
                    int changed = UnityEditPreview.Apply(root,(string)plan["ticket"]);
                    var comparison = UnityQualityBaseline.Compare(root,baseline.ToString());
                    var scores = original.Compare(new UnityReviewRender(root,256,true));
                    float error = Error();
                    bool safe = error < best && scores.Min() >= minimum && (bool)comparison["passed"];
                    attempts.Add(new JObject { ["accepted"]=safe, ["error"]=error, ["step"]=limit,
                        ["changed"]=changed, ["views"]=new JArray(scores), ["qualityPassed"]=comparison["passed"] });
                    if (safe) best = error;
                    else
                    {
                        Undo.RevertAllDownToGroup(trial);
                        limit = Mathf.Min(limit,best)*0.5f;
                    }
                }
                bool reached = best <= 0.00001f;
                bool keep = reached || ((bool?)request["allowPartial"] == true && best < before);
                if (keep) Undo.CollapseUndoOperations(group);
                else Undo.RevertAllDownToGroup(group);
                return new JObject { ["accepted"]=keep, ["reached"]=reached, ["before"]=before,
                    ["remaining"]=Error(), ["attempts"]=attempts };
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            finally
            {
                UnityEditPreview.Clear();
                Undo.IncrementCurrentGroup();
            }
        }
    }
}
