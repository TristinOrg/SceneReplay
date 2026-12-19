using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Translate bounded intent into a verified assembly edit, without accepting arbitrary code.</summary>
    public static class UnitySemanticModeling
    {
        public static JObject Plan(GameObject root,string instruction)
        {
            UnityModelEdit.RequireScene(root);
            var steps=UnityModelLanguage.Compile(instruction);
            var model=root.GetComponent<UnityShapeModel>();
            var plan=new JObject { ["steps"]=steps, ["hybrid"]=model==null || model.IsImported,
                ["minSilhouetteIoU"]=0.5, ["maxAttempts"]=3 };
            if (steps[0]["inferLinks"]==null) return plan;
            if (model==null || model.IsImported) throw new ArgumentException("Create a parametric or hybrid model first.");
            var inferred=UnityParameterGraph.Infer(root);
            var graph=UnityParameterGraph.Read(root);
            var links=(JArray)graph["links"];
            var active=new HashSet<string>(StringComparer.Ordinal);
            foreach (var step in steps.Skip(1))
            {
                if (step["geometry"]==null)
                    throw new ArgumentException("Auto-link only geometry parameters. Run dimension edits separately.");
                var edit=step["geometry"]["edits"][0];
                var source=UnityGeometryEdit.Resolve(model,(string)edit["nodeId"]).SourceId;
                bool coordinate=edit["coordinates"]!=null;
                var field=((JObject)edit[coordinate?"coordinates":"parameters"]).Properties().Single();
                active.Add(source+(coordinate?"/@":"/")+field.Name);
            }
            var candidates=inferred["graph"]["links"].Skip(links.Count).ToList();
            var selected=new HashSet<string>();
            // Only attach rules reachable from the explicit drivers, never every inferred graph.
            for (int i=0;i<candidates.Count;i++)
            {
                int before=selected.Count;
                foreach (var rule in candidates)
                {
                    string target=(string)rule["to"];
                    if (!active.Contains((string)rule["from"]) || !selected.Add(target)) continue;
                    active.Add(target);
                    links.Add(rule.DeepClone());
                }
                if (before==selected.Count) break;
            }
            if (selected.Count==0) throw new ArgumentException("No new matching dependency for those drivers.");
            steps[0]=new JObject { ["graph"]=graph };
            plan["evidence"]=new JArray(inferred["evidence"].Where(e=>selected.Contains((string)e["target"])));
            return plan;
        }

        public static JObject Run(GameObject root,string instruction) =>
            Execute(root,(JArray)Plan(root,instruction)["steps"]);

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

        private static Transform Resolve(UnityShapeModel model,string selector,out string id)
        {
            if (string.IsNullOrWhiteSpace(selector)) throw new ArgumentException("Expected a part selector.");
            var matches=model.EnumerateSemantics().Where(p=>p.Key.TryGetComponent<MeshRenderer>(out var r) &&
                r.enabled && r.gameObject.activeInHierarchy &&
                (selector[0]=='#' ? model.TryGetNodeId(p.Key,out var key) && key==selector.Substring(1) :
                    p.Value.RoleOverride==selector || string.IsNullOrEmpty(p.Value.RoleOverride) &&
                    (p.Value.ColorRole==selector || UnityPartRecognition.Identify(p.Key,p.Value).Role==selector))).ToArray();
            if (matches.Length!=1 || !model.TryGetNodeId(matches[0].Key,out id))
                throw new ArgumentException("Expected one "+selector+", found "+matches.Length);
            return matches[0].Key;
        }

        internal static JObject Align(GameObject root,JObject request)
        {
            var model=root.GetComponent<UnityShapeModel>() ?? throw new ArgumentException("Reconstruct the model first.");
            Resolve(model,(string)request["target"],out string target);
            Resolve(model,(string)request["reference"],out string reference);
            var assembly=JObject.Parse(UnityAssembly.Infer(root,proportional:true));
            var link=assembly["links"].SingleOrDefault(l=>((string)l["a"]==target && (string)l["b"]==reference) ||
                ((string)l["b"]==target && (string)l["a"]==reference)) ?? throw new ArgumentException("Align touching parts only.");
            string axis=(string)request["axis"];
            if (axis is not ("x" or "z") || (string)link["axis"]==axis) throw new ArgumentException("Expected an in-plane alignment.");
            if (link["align"]==null) link["align"]=new JObject();
            link["align"][axis]=request["edge"] ?? throw new ArgumentException("Specify an edge.");
            var fit=JObject.Parse(UnityAssembly.Fit(root,assembly.ToString(),reference));
            if ((int)fit["moves"]>0) UnityEditPreview.Apply(root,(string)fit["preview"]["ticket"]);
            return new JObject { ["action"]="align", ["target"]=target, ["reference"]=reference,
                ["axis"]=axis, ["edge"]=request["edge"], ["moves"]=fit["moves"] };
        }

        internal static JObject Resize(GameObject root,JObject request)
        {
            var model = root.GetComponent<UnityShapeModel>() ?? throw new ArgumentException("Reconstruct the model first.");
            int axis = (int)request["axis"];
            float factor = (float?)request["factor"] ?? 0;
            if (axis<0 || axis>2 || new[] { "factor","delta","length","ratio" }.Count(k=>request[k]!=null)!=1)
                throw new ArgumentException("Choose one resize mode.");
            var assembly = JObject.Parse(UnityAssembly.Infer(root,proportional:(bool?)request["fixedSpacing"]!=true));
            var patch = new ShapePatchDocument();
            var scaled = new JArray();
            string Add(string role)
            {
                string node = scaled.Count==0 ? (string)request["nodeId"] : null;
                var t=Resolve(model,node!=null?"#"+node:role,out string id);
                var renderer=t.GetComponent<MeshRenderer>();
                if (!renderer.enabled || !t.gameObject.activeInHierarchy)
                    throw new ArgumentException("Resize active parts only.");
                if (scaled.Count==0 && request["factor"]==null)
                {
                    float current=renderer.bounds.size[axis];
                    if (request["ratio"]!=null)
                    {
                        var reference=Resolve(model,(string)request["reference"],out var other);
                        if (other==id) throw new ArgumentException("Choose distinct parts.");
                        factor=reference.GetComponent<MeshRenderer>().bounds.size[axis]*(float)request["ratio"]/current;
                    }
                    else factor=request["length"]!=null ? (float)request["length"]/current : 1+(float)request["delta"]/current;
                }
                if (!float.IsFinite(factor) || factor<0.5f || factor>1.5f || factor==1)
                    throw new ArgumentException("Each resize must change the span by at most 50%.");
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
            bool attached=assembly["links"].Any(l => (string)l["a"]==anchor || (string)l["b"]==anchor);
            if (!attached && (bool?)request["includeBack"]==true)
                throw new ArgumentException("No supporting contacts for this role.");
            new UnityModelEdit(root,patch).Apply();
            string fixedId=!attached || (bool?)request["supportAnchor"]==true ? null : anchor;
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
