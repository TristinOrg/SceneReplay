using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Inspect, recover and edit a selected static model as one reversible operation.</summary>
    public static class UnityModelAgent
    {
        private static JObject Diagnose(JObject mapping)
        {
            var counts=new JObject();
            var examples=new JArray();
            int total=0;
            foreach (var row in mapping["parts"].Where(p=>(string)p["mode"]=="original"))
            {
                string reason=(string)row["reason"];
                string decision=(string)row["decision"];
                var rejected=row["candidates"]?.Where(c=>c["reason"]!=null).ToArray() ?? Array.Empty<JToken>();
                var (code,next)=reason switch
                {
                    "feature editing" => ("feature","edit the original contour using the measured feature ID"),
                    "renderer or mesh layout" => ("layout","inspect renderer, blend shapes and mesh limits"),
                    "unsupported topology" => ("topology","inspect topology and submeshes"),
                    _ when decision?.Contains("budget")==true => ("budget","select a smaller source subtree"),
                    _ when (bool?)row["closed"]==false => ("boundary","inspect boundary loops and winding before local deformation"),
                    _ when rejected.Any(c=>(bool?)c["correspondence"]==false) =>
                        ("correspondence","retain seams and edit the source vertices"),
                    _ when reason=="material or vertex attributes" => ("attributes","preserve the original surface"),
                    _ when (bool?)row["accepted"]==true => ("precision","retain source and inspect fit residuals"),
                    _ => ("fit","inspect regions and local mechanical features")
                };
                counts[code]=((int?)counts[code] ?? 0)+1;
                total++;
                if (examples.Count>=32) continue;
                examples.Add(new JObject { ["region"]=row["id"],["focus"]=row["target"]??row["id"],
                    ["code"]=code,["evidence"]=decision??reason,["next"]=next,
                    ["rejections"]=new JArray(rejected.Take(3).Select(c=>new JObject {
                        ["type"]=c["type"],["reason"]=c["reason"] })) });
            }
            return new JObject { ["counts"]=counts,["examples"]=examples,["truncated"]=total>examples.Count };
        }

        private static JObject Analyze(GameObject root)
        {
            var model=root.GetComponent<UnityShapeModel>();
            var rows=new JArray();
            int total=0, editable=0;
            long triangles=0, editableTriangles=0;
            foreach (var pair in model.EnumerateSemantics())
            {
                if (!pair.Key.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh==null ||
                    !model.TryGetNodeId(pair.Key,out var id)) continue;
                var mesh=filter.sharedMesh;
                long count=0;
                for (int slot=0;slot<mesh.subMeshCount;slot++) count+=mesh.GetIndexCount(slot)/3;
                total++;
                triangles+=count;
                var meta=pair.Value;
                bool procedural=meta.ShapeType!=ShapeTypes.Group && !string.IsNullOrEmpty(meta.Geometry);
                if (procedural) { editable++; editableTriangles+=count; }
                if (rows.Count>=128) continue;
                var geometry=procedural ? JObject.Parse(meta.Geometry) : null;
                var role=string.IsNullOrEmpty(meta.RoleOverride)?meta.ColorRole:meta.RoleOverride;
                if (string.IsNullOrEmpty(role) || role=="unknown") role=UnityPartRecognition.Identify(pair.Key,meta).Role;
                var row=new JObject { ["id"]=id, ["role"]=role, ["type"]=procedural?meta.ShapeType:"original",
                    ["triangles"]=count, ["route"]=procedural?"geometry":"inspect retained regions",
                    ["center"]=UnityMeshRegions.Vec(filter.GetComponent<MeshRenderer>().bounds.center),
                    ["size"]=UnityMeshRegions.Vec(filter.GetComponent<MeshRenderer>().bounds.size) };
                if (geometry!=null)
                {
                    row["parameters"]=geometry["parameters"];
                    if (pair.Key.TryGetComponent<UnitySurfaceBinding>(out var surface))
                        row["binding"]=surface.UsesRadialSamples?"radialSamples":surface.UsesSweepSamples?"sweepSamples":surface.UsesCapSamples?"capSamples":"indexed";
                    if (geometry["path"] is JArray path) row["pathPoints"]=path.Count;
                    if (geometry["profile"] is JArray profile && profile.Count>0)
                    {
                        row["profilePoints"]=profile.Count;
                        row["exampleCoordinate"]="/profile/0/x";
                        row["firstPoint"]=profile[0];
                        if (meta.ShapeType=="lowpoly/lathe-profile" || (string)row["binding"]=="sweepSamples")
                            row["radius"]=UnityAgentGoal.Radius(profile,(string)row["binding"]=="sweepSamples");
                    }
                    row["source"]=meta.SourceId;
                }
                rows.Add(row);
            }
            var result=new JObject { ["meshCount"]=total, ["editableMeshes"]=editable,
                ["meshTriangles"]=triangles, ["editableMeshTriangles"]=editableTriangles, ["parts"]=rows,
                ["truncated"]=total>rows.Count };
            try
            {
                var inference=UnityParameterGraph.Infer(root);
                result["proposedLinks"]=inference["proposed"];
                result["contacts"]=inference["assembly"]["links"].Count();
                result["linkExamples"]=new JArray(inference["graph"]["links"].Take(12));
            }
            catch (ArgumentException e) { result["inferenceUnavailable"]=e.Message; }
            return result;
        }

        public static JObject Run(GameObject selection,string json)
        {
            var request=JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error });
            switch ((string)request["mode"])
            {
                case "sculpt":
                    request.Remove("mode");
                    return UnitySculpt.Run(selection,request);
                case "semantics":
                    request.Remove("mode");
                    return UnitySemanticScan.Run(selection,request);
                case "vision":
                    request.Remove("mode");
                    return (string)request["action"]=="correct" ? UnityVisualCorrection.Run(selection,request)
                        : UnityVisualReference.Run(selection,request);
                case "style":
                    request.Remove("mode");
                    return UnitySurfaceStyle.Run(selection,request);
                case "assemble":
                    request.Remove("mode");
                    return UnitySocketAssembly.Run(selection,request);
                case "cleanup":
                    request.Remove("mode");
                    return UnityMeshCleanup.Run(selection,request);
                case "scene":
                    request.Remove("mode");
                    return UnitySceneFleet.Run(selection,request);
                case "budget":
                    request.Remove("mode");
                    return UnityModelBudget.Run(selection,request);
                case "autoFit":
                    request.Remove("mode");
                    return UnityVisualPlanner.Run(selection,request);
                case "lattice":
                    request.Remove("mode");
                    return UnityLatticeEdit.Run(selection,request);
                case "patch":
                    request.Remove("mode");
                    return UnityPatchRecovery.Run(selection,request);
                case "visualLoop":
                    request.Remove("mode");
                    return UnityVisualLoop.Run(selection,request);
                case "span":
                    request.Remove("mode");
                    return UnitySpanRecovery.Run(selection,request);
                case "mesh":
                    request.Remove("mode");
                    return UnityMeshEdit.Run(selection,request);
            }
            if ((string)request["mode"]=="character")
                return (string)request["action"] is "design" or "create" or "save"
                    ? UnityCharacterAssets.Run(selection,request) : UnityCharacterAgent.Run(selection,request);
            if (((string)request["mode"]??"analyze")=="analyze" && selection!=null &&
                selection.GetComponentInChildren<SkinnedMeshRenderer>(true)!=null)
            {
                if (request.Properties().Any(p=>p.Name is not ("mode" or "review")))
                    throw new ArgumentException("Use character mode for skinned edits.");
                request["mode"]="character";
                return UnityCharacterAgent.Run(selection,request);
            }
            if ((string)request["mode"]=="batch") return UnityModelBatch.Run(Selection.gameObjects,request);
            // Response formatting is never part of a recipe or ticketed edit.
            bool compact=false;
            if ((string)request["mode"] is "preview" or "apply" && request["compact"]!=null)
            {
                if (request["compact"].Type!=JTokenType.Boolean)
                    throw new ArgumentException("Expected a boolean compact option.");
                compact=(bool)request["compact"];
                request.Remove("compact");
            }
            if ((string)request["mode"]=="apply") return UnityAgentPreview.Apply(selection,request,compact);
            request=UnityModelRecipe.Expand(request);
            UnityEditConversation.Resolve(selection,request);
            if ((string)request["mode"]=="preview") return UnityAgentPreview.Preview(selection,request,compact);
            return Execute(selection,request,false);
        }

        internal static JObject Execute(GameObject selection,JObject request,bool trial,bool remember=true)
        {
            string mode=(string)request["mode"] ?? "analyze";
            var geometric=request["goal"] as JObject;
            bool retain=UnityAgentGoal.Retain(geometric);
            if (selection==null || mode is not ("analyze" or "reconstruct" or "edit") ||
                request.Properties().Any(p=>p.Name is not ("mode" or "instruction" or "review" or "minSilhouetteIoU" or "goal" or "mechanical" or "checks")) ||
                request["checks"]!=null && (mode!="edit" || request["checks"] is not JArray) ||
                request["review"]!=null && request["review"].Type!=JTokenType.Boolean ||
                request["mechanical"]!=null && (mode!="analyze" || request["mechanical"].Type!=JTokenType.Boolean) ||
                request["goal"]!=null && (geometric==null || request["instruction"]!=null || mode!="edit") ||
                request["minSilhouetteIoU"]!=null && (request["minSilhouetteIoU"].Type is not (JTokenType.Float or JTokenType.Integer)
                    || !float.IsFinite((float)request["minSilhouetteIoU"]) || (float)request["minSilhouetteIoU"]<0.5f || (float)request["minSilhouetteIoU"]>1) ||
                (mode=="edit" ? geometric==null && request["instruction"]?.Type!=JTokenType.String :
                    request["instruction"]!=null || request["minSilhouetteIoU"]!=null))
                throw new ArgumentException("Select a model. Use analyze, reconstruct or edit with an instruction.");
            if (mode=="edit" && geometric==null) UnityModelLanguage.Compile((string)request["instruction"]);
            var previous=Selection.activeObject;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            bool keep=false;
            try
            {
                bool asset=EditorUtility.IsPersistent(selection);
                var root=selection;
                if (asset)
                {
                    UnityNativeBinding.Bind(selection);
                    root=Selection.activeGameObject;
                }
                UnityModelEdit.RequireScene(root);
                var model=root.GetComponent<UnityShapeModel>();
                bool recover=model==null || model.IsImported;
                var trace=new JObject { ["mode"]=mode, ["source"]=selection.name, ["reconstructed"]=recover,
                    ["accepted"]=true, ["applied"]=false };
                if (recover)
                {
                    var original=new UnityReviewRender(root,256,true);
                    var mapping=UnityHybridRecovery.Create(root,retain || (bool?)request["mechanical"]==true,
                        radialEdit:(string)geometric?["kind"]=="latheRadius");
                    var source=root;
                    root=Selection.activeGameObject;
                    var views=original.Compare(new UnityReviewRender(root,256,true));
                    trace["recoveryViews"]=new JArray(views);
                    trace["diagnostics"]=Diagnose(mapping);
                    trace["fitted"]=mapping["parametric"];
                    trace["preserved"]=mapping["preserved"];
                    if (views.Min()<0.93f)
                    {
                        trace["accepted"]=false;
                        trace["reason"]="Reconstruction changed the silhouette.";
                        return trace;
                    }
                    if (asset) Undo.DestroyObjectImmediate(source);
                }
                trace["analysis"]=Analyze(root);
                if ((bool?)request["mechanical"]==true)
                {
                    trace["features"]=UnityAgentGoal.Features(root,(JObject)trace["analysis"]);
                    trace["assembly"]=UnityMechanicalAssembly.Inspect(root);
                }
                try { trace["repeats"]=UnityRepeatParts.Inspect(root); }
                catch (ArgumentException e) { trace["repeatLimit"]=e.Message; }
                if (mode=="edit")
                {
                    var verify=request["checks"] is JArray checks ? UnityResultChecks.Capture(root,checks) : null;
                    var goal=new JObject { ["instruction"]=request["instruction"] };
                    if (request["minSilhouetteIoU"]!=null) goal["minSilhouetteIoU"]=request["minSilhouetteIoU"];
                    var result=geometric==null ? UnityPlanSearch.Run(root,goal.ToString()) :
                        UnityAgentGoal.Execute(root,geometric,trace,(float?)request["minSilhouetteIoU"]??0.5f);
                    trace["attempts"]=result["attempts"];
                    trace["selected"]=result["selected"];
                    trace["accepted"]=result["accepted"];
                    if (!(bool)result["accepted"]) return trace;
                    trace["steps"]=result["steps"];
                    trace["editViews"]=result["silhouetteIoU"];
                    trace["score"]=result["verification"]["current"]["score"];
                    trace["after"]=Analyze(root);
                    if (verify!=null)
                    {
                        var validation=verify(root);
                        trace["validation"]=validation;
                        if (!(bool)validation["passed"])
                        {
                            trace["accepted"]=false;
                            trace["reason"]="Postconditions failed. Reverted all edits.";
                            return trace;
                        }
                    }
                }
                if ((bool?)request["review"]==true) trace["review"]=UnityVisualReview.Snapshot(root);
                if (mode=="edit") trace["recipe"]=UnityModelRecipe.Export(request);
                if (!trial && remember && mode=="edit") UnityEditConversation.Remember(root,trace);
                keep=!trial && (mode=="edit" || mode=="reconstruct" && recover);
                trace["applied"]=keep;
                if (keep) Selection.activeGameObject=root;
                return trace;
            }
            finally
            {
                if (keep) Undo.CollapseUndoOperations(group);
                else
                {
                    Undo.RevertAllDownToGroup(group);
                    Selection.activeObject=previous;
                }
                if (mode!="analyze") UnityEditPreview.Clear();
                Undo.IncrementCurrentGroup();
            }
        }
    }
}
