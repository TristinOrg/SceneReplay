using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Selection-bound character transactions. Imports are edited on fresh scene instances.</summary>
    public static class UnityCharacterAgent
    {
        private static string ticket,stamp;
        private static GameObject selection;
        private static JObject pending;

        internal static void Fields(JObject request,params string[] names)
        {
            if ((string)request["mode"]!="character" ||
                request.Properties().Any(p=>p.Name is not ("mode" or "action") && !names.Contains(p.Name)) ||
                request["review"]!=null && request["review"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.character.request: unsupported character field.");
        }

        internal static JObject Inspect(GameObject root,bool includeBindings=false)
        {
            var rig=UnityCharacterRig.Analyze(root);
            var skin=UnityCharacterSkin.Analyze(root,includeBindings);
            return new JObject { ["rig"]=rig,["skin"]=skin };
        }

        /// <summary>Preview and commit symmetric body ratios, mirrored poses and morph targets together.</summary>
        public static JObject Run(GameObject source,JObject request)
        {
            if (source==null || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new ArgumentException("shape.character.selection: select a character in Edit Mode.");
            string action=(string)request["action"] ?? "analyze";
            if (action=="apply")
            {
                Fields(request,"ticket");
                if (ticket==null || request["ticket"]?.Type!=JTokenType.String ||
                    (string)request["ticket"]!=ticket || source!=selection)
                    throw new InvalidOperationException("shape.character.stale: preview this character again.");
                ticket=null;
                request=pending;
                pending=null;
                selection=null;
                if (stamp!=UnitySelectionStamp.Capture(source))
                    throw new InvalidOperationException("shape.character.changed: preview the updated selection.");
            }
            else if (action=="analyze")
            {
                Fields(request,"review","includeBindings");
                if (request["includeBindings"]!=null && request["includeBindings"].Type!=JTokenType.Boolean)
                    throw new ArgumentException("shape.character.bindings: use a boolean includeBindings.");
            }
            else if (action=="edit" || action=="preview")
            {
                Fields(request,"edits","review","maxDisplacement");
                ticket=null;
                pending=null;
            }
            else throw new ArgumentException("shape.character.action: expected analyze, preview, edit or apply.");
            bool edit=action!="analyze",trial=action=="preview";
            if (edit && AnimationMode.InAnimationMode())
                throw new InvalidOperationException("shape.character.animation: exit animation preview before editing.");
            float? maximum=null;
            if (request["maxDisplacement"] is JToken limit)
            {
                if (limit.Type is not (JTokenType.Float or JTokenType.Integer) ||
                    !float.IsFinite((float)limit) || (float)limit<=0)
                    throw new ArgumentException("shape.character.limit: use a positive finite distance.");
                maximum=(float)limit;
            }
            bool asset=EditorUtility.IsPersistent(source);
            if (asset && (!PrefabUtility.IsPartOfPrefabAsset(source) || source.transform.parent!=null))
                throw new ArgumentException("shape.character.asset: select the top-level model or prefab.");
            if (!asset) UnityModelEdit.RequireScene(source);
            var oldSelection=Selection.objects;
            var result=new JObject { ["mode"]="character",["action"]=action,["source"]=source.name,
                ["asset"]=asset,["accepted"]=true,["applied"]=false };
            bool keep=false;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            try
            {
                var root=source;
                if (asset)
                {
                    root=(GameObject)PrefabUtility.InstantiatePrefab(source);
                    Undo.RegisterCreatedObjectUndo(root,"Instantiate character");
                }
                var analysis=Inspect(root,(bool?)request["includeBindings"]==true);
                result["analysis"]=analysis;
                if (edit)
                {
                    if (!(bool)analysis["skin"]["valid"])
                        throw new ArgumentException("shape.character.skin: inspect invalid bone bindings or weights first.");
                    if (request["edits"] is not JArray edits || edits.Count<1 || edits.Count>32)
                        throw new ArgumentException("shape.character.limit: supply 1 to 32 character edits.");
                    bool skeletal=edits.Any(e=>e is not JObject || (string)e["kind"] is not ("blendShape" or "wardrobe"));
                    if (skeletal && !(bool)analysis["rig"]["valid"])
                        throw new ArgumentException("shape.character.rig: resolve conflicting or missing bone mappings first.");
                    var geometry=new UnityCharacterGeometry(root);
                    result["changes"]=UnityCharacterEdits.Apply(root,edits);
                    result["verification"]=geometry.Verify(maximum);
                    var after=Inspect(root);
                    if (skeletal && !(bool)after["rig"]["valid"])
                        throw new InvalidOperationException("shape.character.rig: edit introduced a skeleton conflict.");
                    if (!(bool)after["skin"]["valid"])
                        throw new InvalidOperationException("shape.character.skin: edit invalidated skinning.");
                    result["after"]=after;
                }
                if ((bool?)request["review"]==true) result["review"]=UnityVisualReview.Snapshot(root);
                if (edit && !trial)
                {
                    Undo.SetCurrentGroupName("SceneReplay character edit");
                    Selection.activeGameObject=root;
                    result["applied"]=true;
                    keep=true;
                }
            }
            finally
            {
                Undo.FlushUndoRecordObjects();
                if (keep) Undo.CollapseUndoOperations(group);
                else
                {
                    Undo.RevertAllDownToGroup(group);
                    if (!Selection.objects.SequenceEqual(oldSelection)) Selection.objects=oldSelection;
                }
                Undo.IncrementCurrentGroup();
            }
            if (trial)
            {
                stamp=UnitySelectionStamp.Capture(source);
                pending=(JObject)request.DeepClone();
                selection=source;
                result["ticket"]=ticket=Guid.NewGuid().ToString("N");
            }
            return result;
        }
    }
}
