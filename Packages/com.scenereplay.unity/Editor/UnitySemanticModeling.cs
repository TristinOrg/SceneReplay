using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Translate bounded intent into a verified assembly edit, without accepting arbitrary code.</summary>
    public static class UnitySemanticModeling
    {
        public static JObject Run(GameObject root,string instruction)
        {
            UnityModelEdit.RequireScene(root);
            if (string.IsNullOrWhiteSpace(instruction) || instruction.Length>256)
                throw new ArgumentException("Supply one short modeling instruction.");
            var text = Regex.Replace(instruction.ToLowerInvariant(),@"\s+","");
            var match = Regex.Match(text,@"^(?:把|将|scale)?(?:这张|这个)?(椅子|座面|椅面|桌面|靠背|chair|seat|tabletop|backrest)(加宽|缩窄|加深|加高|wider|narrower|deeper|taller)([0-9]+(?:\.[0-9]+)?)%(?:，保持腿部比例)?$");
            if (!match.Success) throw new ArgumentException("Try 把椅子加宽20%，保持腿部比例 or tabletop deeper 10%.");
            string part = match.Groups[1].Value, action = match.Groups[2].Value;
            float amount = float.Parse(match.Groups[3].Value,CultureInfo.InvariantCulture);
            if (!float.IsFinite(amount) || amount < 0.1f || amount > 50)
                throw new ArgumentException("Use 0.1–50 percent.");
            string role = part switch
            {
                "桌面" or "tabletop" => "furniture.top",
                "靠背" or "backrest" => "furniture.back",
                _ => "furniture.seat"
            };
            int axis = action switch { "加高" or "taller" => 1, "加深" or "deeper" => 2, _ => 0 };
            bool chair = part is "椅子" or "chair";
            if (chair && axis == 1) throw new ArgumentException("Choose seat or backrest height explicitly.");
            var resize = new JObject { ["role"]=role, ["axis"]=axis, ["includeBack"]=chair && axis==0,
                ["factor"]=1+(action is "缩窄" or "narrower" ? -amount : amount)/100 };
            return Execute(root,new JArray(new JObject { ["resize"]=resize }));
        }

        // Every candidate preserves the requested final dimensions and the same visual threshold.
        // UnityModelTask owns rollback, including the copied hierarchy, between attempts.
        internal static JObject Execute(GameObject root,JArray steps)
        {
            var model = root.GetComponent<UnityShapeModel>();
            bool hybrid = model==null || model.IsImported;
            var attempts = new JArray();
            var strategies = new[] { "target", "support", "incremental" };
            bool vertical = steps.Any(s=>(int?)s["resize"]?["axis"]==1);
            JObject last = null;
            foreach (string strategy in strategies)
            {
                if (strategy=="support" && !vertical) continue;
                var plan = new JArray();
                foreach (var step in steps)
                {
                    var copy = step.DeepClone();
                    if (copy["resize"] is JObject resize)
                    {
                        if ((int)resize["axis"]==1 && strategy!="target") resize["supportAnchor"]=true;
                        if (strategy=="incremental" && resize["factor"]!=null)
                        {
                            float factor=(float)resize["factor"];
                            float first=(1+factor)/2;
                            resize["factor"]=first;
                            plan.Add(copy.DeepClone());
                            resize["factor"]=factor/first;
                        }
                    }
                    plan.Add(copy);
                }
                if (plan.Count>12) break;
                var attempt=new JObject { ["strategy"]=strategy, ["steps"]=plan.Count };
                attempts.Add(attempt);
                try
                {
                    last=UnityModelTask.Run(root,new JObject { ["hybrid"]=hybrid,
                        ["minSilhouetteIoU"]=0.5, ["steps"]=plan }.ToString());
                    attempt["accepted"]=last["accepted"];
                    attempt["minIoU"]=last["silhouetteIoU"].Min(x=>(float)x);
                    attempt["qualityPassed"]=last["verification"]["passed"];
                    if ((bool)last["accepted"]) break;
                    attempt["reason"]=(bool)attempt["qualityPassed"] ? "silhouette" : "quality";
                    // Smaller increments cannot fix a final-view mismatch.
                    if (!vertical || strategy=="support") break;
                }
                catch (InvalidOperationException e) when (e.Message.StartsWith("shape.assembly.limit:",StringComparison.Ordinal)
                    || e.Message.StartsWith("shape.assembly.overlap:",StringComparison.Ordinal))
                {
                    attempt["accepted"]=false;
                    attempt["reason"]=e.Message;
                    last=new JObject { ["accepted"]=false };
                }
            }
            if (last==null) throw new ArgumentException("Plan exceeds the action budget.");
            last["attempts"]=attempts;
            last["requestedSteps"]=steps.Count;
            return last;
        }

        internal static JObject Resize(GameObject root,JObject request)
        {
            var model = root.GetComponent<UnityShapeModel>() ?? throw new ArgumentException("Reconstruct the model first.");
            int axis = (int)request["axis"];
            float factor = (float)request["factor"];
            if (axis<0 || axis>2 || !float.IsFinite(factor) || factor<0.5f || factor>1.5f || factor==1)
                throw new ArgumentException("Invalid resize.");
            var assembly = JObject.Parse(UnityAssembly.Infer(root,proportional:true));
            var patch = new ShapePatchDocument();
            var scaled = new JArray();
            string Add(string role)
            {
                var matches = model.EnumerateSemantics().Where(p => !string.IsNullOrEmpty(role) &&
                    (p.Value.RoleOverride ?? p.Value.ColorRole)==role && p.Key.TryGetComponent<MeshRenderer>(out _)).ToArray();
                if (matches.Length!=1 || !model.TryGetNodeId(matches[0].Key,out string id))
                    throw new ArgumentException("Expected one "+role+", found "+matches.Length);
                var t = matches[0].Key;
                if (t.GetComponentsInChildren<Renderer>(true).Length!=1)
                    throw new ArgumentException("Resize leaf parts only.");
                var scale = t.localScale;
                var matrix = t.localToWorldMatrix;
                int dimension = -1;
                for (int i=0;i<3;i++)
                {
                    var direction = ((Vector3)matrix.GetColumn(i)).normalized;
                    if (Mathf.Abs(direction[axis])>0.99999f) dimension=i;
                    else if (Mathf.Abs(direction[axis])>0.00001f) throw new ArgumentException("Align model axes before resizing.");
                }
                if (dimension<0) throw new ArgumentException("No aligned dimension.");
                scale[dimension] *= factor;
                patch.Operations.Add(new ShapePatchOperation { Kind=ShapePatchOperationKind.UpdateNode, NodeId=id,
                    Update=new ShapeNodeUpdate { Transform=new ShapeTransform { Position=t.localPosition.ToForge(),
                        EulerAngles=t.localEulerAngles.ToForge(), Scale=scale.ToForge() } } });
                scaled.Add(id);
                return id;
            }
            string anchor = Add((string)request["role"]);
            if ((bool?)request["includeBack"]==true) Add("furniture.back");
            if (!assembly["links"].Any(l => (string)l["a"]==anchor || (string)l["b"]==anchor))
                throw new ArgumentException("No supporting contacts for this role.");
            new UnityModelEdit(root,patch).Apply();
            string fixedId=(bool?)request["supportAnchor"]==true ? null : anchor;
            var fit = JObject.Parse(UnityAssembly.Fit(root,assembly.ToString(),fixedId));
            int moves = (int)fit["moves"];
            if (moves>0) UnityEditPreview.Apply(root,(string)fit["preview"]["ticket"]);
            if ((int)JObject.Parse(UnityAssembly.Fit(root,assembly.ToString(),fixedId))["moves"]!=0)
                throw new InvalidOperationException("Unresolved assembly constraints.");
            return new JObject { ["action"]="resize", ["scaled"]=scaled, ["moves"]=moves,
                ["factor"]=factor, ["contacts"]=assembly["links"].Count() };
        }
    }
}
