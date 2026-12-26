using System;
using MCPForUnity.Editor.Helpers;
using MCPForUnity.Editor.Tools;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Integration.Editor
{
    // Keep provider-specific attributes outside the standalone Unity package.
    internal static class NativeRequest
    {
        internal static object Run(Func<GameObject,JToken> action)
        {
            try
            {
                var data = action(Selection.activeGameObject);
                if (data?["accepted"]?.Type == JTokenType.Boolean && !(bool)data["accepted"])
                    return new ErrorResponse("Task rolled back",data);
                return new SuccessResponse("SceneReplay",data);
            }
            catch (Exception e)
            {
                return new ErrorResponse(e.Message,SceneReplayAutomationBridge.DescribeFailure(e));
            }
        }

        internal static string Text(JObject input,string key)
        {
            var token = input?[key];
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token) || ((string)token).Length > 500000)
                throw new ArgumentException("Expected bounded text for " + key);
            return (string)token;
        }

        internal static JObject Task(GameObject root,string json)
        {
            var request = JObject.Parse(json);
            if (request["png"] != null) throw new ArgumentException("Use local scene-review for file output.");
            return UnityModelTask.Run(root,json);
        }
    }

    [McpForUnityTool("scenereplay_agent", Description = "Analyze a static model or skinned character, reconstruct compatible parts, or search and verify a modeling goal. Analyze rolls back temporary objects. Edit applies one undoable result.")]
    public static class SceneReplayAgent
    {
        public class Parameters
        {
            [ToolParameter("JSON string. Modes: semantics (rank regions), mesh, sculpt, lattice (inspect/preview normalized handles), patch (discover/inspect/preview Bezier control offsets), span (inspect/preview axial runs, factor, anchor low/high, interval, follow, full with explicit axis), cleanup, style, assemble (links by transform ID or unique role), scene (inventory/layout/bookmark by nodeId/resolve with bookmark), budget (audit/deduplicate), vision (capture/compare/correct), autoFit (start/step/finish/cancel/run), visualLoop (preview, reference, maxRounds, maxTrials, passes, minIoU, optional holdout view and geometry checks). Use scenereplay_apply for their pending edit tickets. Also character (action design/create with options height, build and jacketColor, save to new prefab, analyze with optional includeBindings=true, preview, edit, apply; edits [{kind: headRatio, heads}, {kind: wardrobe, name, weight}, {kind: armLength/legLength/torsoLength/shoulderWidth, factor}, {kind: pose, bone, euler, mirror}, {kind: blendShape, name, weight}], optional maxDisplacement and review), analyze (mechanical=true for features/joints), reconstruct, preview/edit (instruction or goal {kind: firstRadius/latheRadius/tubeRadius/throughHole/chamfer/fillet, factor, optional select: largest} or recipe, optional checks/review/context), apply (ticket), optional compact boolean for preview and apply, batch (multi-selection, recipe, commit and atomic default false).")]
            public string json { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityModelAgent.Run(root,NativeRequest.Text(input,"json")));
    }

    [McpForUnityTool("scenereplay_infer", Description = "Read proposed parameter links, evidence and proportional face contacts. Review graph before installing.")]
    public static class SceneReplayInfer
    {
        public static object HandleCommand(JObject input) => NativeRequest.Run(UnityParameterGraph.Infer);
    }

    [McpForUnityTool("scenereplay_plan", Description = "Parse up to six bilingual modeling steps without changing the scene. Use auto link then set #a:topWidth to 0.94 to preview matching graph rules.")]
    public static class SceneReplayPlan
    {
        public class Parameters
        {
            [ToolParameter("Instruction such as make the chair 20% wider and then set the backrest height to 42cm")]
            public string instruction { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnitySemanticModeling.Plan(root,NativeRequest.Text(input,"instruction")));
    }

    [McpForUnityTool("scenereplay_model", Description = "Execute up to six linked modeling actions with rollback and retry. Examples: chair wider 20% then backrest taller 10%, #m0.r0 wider 5%, set #a:topWidth to 1.2, 把墙加高20厘米. Native inputs create a hybrid copy.")]
    public static class SceneReplayModel
    {
        public class Parameters
        {
            [ToolParameter("Bilingual modeling instruction. Use scenereplay_plan to inspect the actions first.")]
            public string instruction { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnitySemanticModeling.Run(root,NativeRequest.Text(input,"instruction")));
    }

    [McpForUnityTool("scenereplay_compare", Description = "Rank 2–8 geometry edit arrays by four views. Returns a preview for the best eligible candidate.")]
    public static class SceneReplayCompare
    {
        public class Parameters
        {
            [ToolParameter("JSON string containing candidates array of edit arrays and optional minSilhouetteIoU")]
            public string json { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityGeometryEdit.Compare(root,NativeRequest.Text(input,"json")));
    }

    [McpForUnityTool("scenereplay_status", Description = "Read the current Unity project and active selection before editing.")]
    public static class SceneReplayStatus
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => new JObject { ["project"] = Application.dataPath, ["selection"] = root?.name });
    }

    [McpForUnityTool("scenereplay_bind", Description = "Bind the selected native Unity hierarchy. Creates undoable identifiers.")]
    public static class SceneReplayBind
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => JObject.Parse(UnityNativeBinding.Bind(root)));
    }

    [McpForUnityTool("scenereplay_regions", Description = "Inspect geometry and inferred roles of one selected static mesh.")]
    public static class SceneReplayRegions
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityMeshRegions.Inspect(root));
    }

    [McpForUnityTool("scenereplay_fit_report", Description = "Rank primitive and profile candidates for the selected static mesh.")]
    public static class SceneReplayFitReport
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityPrimitiveFit.Run(root,report:true));
    }

    [McpForUnityTool("scenereplay_hybrid", Description = "Create and select a separate hybrid reconstruction. Preserves unmatched regions.")]
    public static class SceneReplayHybrid
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityHybridRecovery.Create(root));
    }

    [McpForUnityTool("scenereplay_geometry", Description = "Inspect a nodeId or preview edits to geometry. Returns a ticket, never applies.")]
    public static class SceneReplayGeometry
    {
        public class Parameters
        {
            [ToolParameter("JSON string with nodeId or edits array")]
            public string json { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => JObject.Parse(UnityGeometryEdit.Run(root,NativeRequest.Text(input,"json"))));
    }

    [McpForUnityTool("scenereplay_graph", Description = "Preview affine dependency links. Returns a ticket for apply.")]
    public static class SceneReplayGraph
    {
        public class Parameters
        {
            [ToolParameter("JSON string with links array of from and to nodeId/parameter, optional scale and offset")]
            public string json { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityParameterGraph.Preview(root,NativeRequest.Text(input,"json")));
    }

    [McpForUnityTool("scenereplay_graph_read", Description = "Read the selected model dependency links.")]
    public static class SceneReplayGraphRead
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityParameterGraph.Read(root));
    }

    [McpForUnityTool("scenereplay_apply", Description = "Apply one preview ticket to the same selection, with Unity Undo.")]
    public static class SceneReplayApply
    {
        public class Parameters
        {
            [ToolParameter("Single-use ticket from geometry or graph")]
            public string ticket { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => new JObject { ["changed"] = UnityEditPreview.Apply(root,NativeRequest.Text(input,"ticket")) });
    }

    [McpForUnityTool("scenereplay_score", Description = "Inspect quality and visibility of a bound hierarchy.")]
    public static class SceneReplayScore
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityQualityBaseline.Capture(root));
    }

    [McpForUnityTool("scenereplay_task", Description = "Execute validated modeling steps with visual rollback. Applies changes on success.")]
    public static class SceneReplayTask
    {
        public class Parameters
        {
            [ToolParameter("JSON string with steps array of one-action objects and optional minScore or minSilhouetteIoU")]
            public string json { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => NativeRequest.Task(root,NativeRequest.Text(input,"json")));
    }

    [McpForUnityTool("scenereplay_review", Description = "Inspect four mesh views as a base64 PNG with coverage metrics.")]
    public static class SceneReplayReview
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityVisualReview.Snapshot(root));
    }

    [McpForUnityTool("scenereplay_contacts", Description = "Read mesh contact and penetration candidates.")]
    public static class SceneReplayContacts
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => JObject.Parse(UnityMeshContacts.Scan(root)));
    }

    [McpForUnityTool("scenereplay_topology", Description = "Inspect boundaries and topology of one static mesh.")]
    public static class SceneReplayTopology
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityMeshTopology.Inspect(root));
    }

    [McpForUnityTool("scenereplay_optimize", Description = "Apply continuous geometry goals with bounded visual backtracking and Undo.")]
    public static class SceneReplayOptimize
    {
        public class Parameters
        {
            [ToolParameter("JSON string with goals [{nodeId, parameter, value}], passes, minSilhouetteIoU and maxStep")]
            public string json { get; set; }
        }

        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => UnityGoalOptimizer.Run(root,NativeRequest.Text(input,"json")));
    }

    [McpForUnityTool("scenereplay_context", Description = "Read compact context for the active model.")]
    public static class SceneReplayContext
    {
        public static object HandleCommand(JObject input) =>
            NativeRequest.Run(root => JObject.Parse(UnityAgentContext.Read(root,null,null,0,4096,64)));
    }
}
