using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Executes bounded local plans as one undoable transaction with visual acceptance gates.</summary>
    public static class UnityModelTask
    {
        public static JObject Run(GameObject root,string json) => Execute(root,json,false);

        internal static JObject Trial(GameObject root,string json) => Execute(root,json,true);

        private static JObject Execute(GameObject root,string json,bool trial)
        {
            UnityModelEdit.RequireScene(root);
            var task = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            string[] allowed = { "hybrid","steps","minScore","png","minSilhouetteIoU" };
            if (task.Properties().Any(p => !allowed.Contains(p.Name)) ||
                task["steps"] is not JArray steps || steps.Count > 12 ||
                (task["hybrid"] != null && task["hybrid"].Type != JTokenType.Boolean))
                throw new ArgumentException("Expected steps (at most 12), optional hybrid, minScore and png.");
            float threshold = (float?)task["minScore"] ?? 0;
            if (!float.IsFinite(threshold) || threshold < 0 || threshold > 100)
                throw new ArgumentException("Invalid minimum score.");
            string path = (string)task["png"];
            if (path != null && (!path.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || File.Exists(path)))
                throw new ArgumentException("Choose a new PNG destination.");
            float? minimum = (float?)task["minSilhouetteIoU"];
            if (minimum.HasValue && (!float.IsFinite(minimum.Value) || minimum < 0 || minimum > 1))
                throw new ArgumentException("Expected a minimum silhouette overlap in [0,1].");
            var original = minimum.HasValue ? new UnityReviewRender(root,256,true) : null;
            var previous = Selection.activeObject;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            var results = new JArray();
            try
            {
                UnityEditPreview.Clear();
                JObject hybrid = null;
                if ((bool?)task["hybrid"] == true)
                {
                    hybrid = UnityHybridRecovery.Create(root);
                    root = Selection.activeGameObject;
                }
                var baseline = UnityQualityBaseline.Capture(root);
                foreach (var step in steps)
                {
                    if (step is not JObject fields || fields.Count != 1)
                        throw new ArgumentException("Supply one action per step.");
                    var action = fields.Properties().Single();
                    if (action.Name=="align")
                    {
                        results.Add(UnitySemanticModeling.Align(root,(JObject)action.Value));
                        continue;
                    }
                    if (action.Name == "resize")
                    {
                        results.Add(UnitySemanticModeling.Resize(root,(JObject)action.Value));
                        continue;
                    }
                    string value = action.Value.ToString();
                    JObject plan = action.Name switch
                    {
                        "instruction" => UnityModelPlanner.Plan(root,value),
                        "cage" => UnityCageEdit.Preview(root,value),
                        "vertices" => UnityRegionEdit.Preview(root,value),
                        "graph" => UnityParameterGraph.Preview(root,value),
                        "geometry" => JObject.Parse(UnityGeometryEdit.Run(root,value)),
                        "refine" => UnitySilhouetteFit.Preview(root,value),
                        "deform" => UnitySurfaceField.Preview(root,value),
                        "patch-fit" => UnityPatchFit.Preview(root,value),
                        "feature" => UnityMechanicalFeature.Preview(root,value),
                        "joint" => UnityJointMotion.Preview(root,value),
                        "stitch" => UnitySeamRepair.Preview(root,value),
                        "seam" => (JObject)UnityAssembly.Seam(root,value)["preview"],
                        "fit" => (JObject)JObject.Parse(UnityAssembly.Fit(root,value))["preview"],
                        _ => throw new ArgumentException("Unsupported task action " + action.Name)
                    };
                    if (plan?["ticket"] == null && action.Name is not ("fit" or "refine"))
                        throw new ArgumentException("Expected an actionable preview.");
                    int changed = plan?["ticket"] == null ? 0 : UnityEditPreview.Apply(root,(string)plan["ticket"]);
                    results.Add(new JObject { ["action"] = action.Name, ["changed"] = changed });
                }
                var comparison = UnityQualityBaseline.Compare(root,baseline.ToString());
                bool accepted = (bool)comparison["passed"] && (float)comparison["current"]["score"] >= threshold;
                var result = new JObject { ["accepted"] = accepted, ["steps"] = results, ["hybrid"] = hybrid,
                    ["baselineScore"] = baseline["score"], ["verification"] = comparison };
                if (original != null)
                {
                    var scores = original.Compare(new UnityReviewRender(root,256,true));
                    accepted &= scores.All(score => score >= minimum.Value);
                    result["silhouetteIoU"] = new JArray(scores);
                    result["accepted"] = accepted;
                }
                if (!accepted || trial)
                {
                    Undo.RevertAllDownToGroup(group);
                    Selection.activeObject = previous;
                    return result;
                }
                if (path != null) result["review"] = JObject.Parse(UnityVisualReview.Run(root,path));
                Undo.CollapseUndoOperations(group);
                return result;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                Selection.activeObject = previous;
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
