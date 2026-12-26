using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Re-rank silhouette residuals after each measured correction. Approval replays exactly
    /// the verified controls as one transaction, without a second optimization or intermediate tickets.</summary>
    public static class UnityVisualLoop
    {
        private sealed class Step
        {
            private readonly JObject target;
            private readonly float[] delta;
            private float[] measured;
            internal readonly JArray Changes=new();

            internal Step(JObject selected,float[] values)
            {
                target=(JObject)selected.DeepClone();
                delta=values;
            }

            internal Evaluation Execute(GameObject root,Target frame,Evaluation before)
            {
                var controls=new UnityVisualControls(root,frame,target);
                var edits=new JArray();
                var write=controls.Stage(delta,edits);
                if (measured!=null && !JToken.DeepEquals(Changes,edits))
                    throw new InvalidOperationException("shape.loop.changed: the approved changes no longer match.");
                write();
                Undo.FlushUndoRecordObjects();
                var actual=Observe(root,frame);
                if ((bool)actual.Report["clipped"] || actual.Render.Count!=before.Render.Count ||
                    !actual.Render.Hidden.IsSubsetOf(before.Render.Hidden) || actual.Score<=before.Score+0.00001f ||
                    actual.IoU.Where((iou,k)=>iou<before.IoU[k]).Any() ||
                    measured!=null && !measured.SequenceEqual(actual.IoU))
                    throw new InvalidOperationException("shape.loop.verify: a measured view regressed or diverged.");
                if (measured==null)
                {
                    measured=actual.IoU;
                    foreach (var item in edits) Changes.Add(item.DeepClone());
                }
                return actual;
            }
        }

        private static Evaluation Observe(GameObject root,Target frame)=>
            frame.Evaluate(new UnityReviewRender(root,Size,true));

        // Geometry writes can also update matching MeshColliders. Their associations are separate
        // from the visual selection stamp, so protect against changes to them before applying too.
        private static int[] Colliders(GameObject root)=>root.GetComponentsInChildren<MeshCollider>(true)
            .SelectMany(c=>new[]{c.GetInstanceID(),c.sharedMesh==null?0:c.sharedMesh.GetInstanceID()}).ToArray();

        private static void Verify(GameObject root,string stamp,int[] colliders)
        {
            UnityModelEdit.RequireScene(root);
            if (stamp!=UnitySelectionStamp.Capture(root) || !colliders.SequenceEqual(Colliders(root)))
                throw new InvalidOperationException("shape.loop.stale: the model changed. Preview again.");
        }

        // Score a withheld view only after search. Its pixels must never reach the ranking,
        // the initial dimension estimate, the step selector or the stopping condition.
        private sealed class Validation
        {
            internal readonly Target Training,Full;
            internal readonly JObject TrainingReference;
            private readonly string view;
            private readonly float minimum;
            private readonly Evaluation initial;
            private JObject accepted;

            internal Validation(GameObject root,JObject request,float minimum)
            {
                this.minimum=minimum;
                var reference=request["reference"] as JObject;
                Full=new Target(reference);
                if (request["holdout"]==null) { Training=Full; TrainingReference=reference; return; }
                if (request["holdout"].Type!=JTokenType.String)
                    throw new ArgumentException("shape.loop.holdout: choose a supplied view.");
                view=(string)request["holdout"];
                var training=(JObject)reference.DeepClone();
                if (!((JObject)training["views"]).Remove(view))
                    throw new ArgumentException("shape.loop.holdout: choose a supplied view.");
                TrainingReference=training;
                Training=new Target(training);
                initial=Observe(root,Full);
            }

            internal JObject Evaluate(GameObject root)
            {
                if (view==null) return null;
                var measured=Observe(root,Full);
                var before=initial.Report["views"][view];
                var after=measured.Report["views"][view];
                bool passed=!(bool)measured.Report["clipped"] && (float)measured.Report["minIoU"]>=minimum &&
                    (float)after["iou"]>=(float)before["iou"] && measured.Render.Hidden.IsSubsetOf(initial.Render.Hidden);
                var evidence=new JObject { ["view"]=view,["before"]=before.DeepClone(),["after"]=after.DeepClone(),
                    ["allViewsMinIoU"]=measured.Report["minIoU"],["passed"]=passed };
                if (accepted!=null && (!passed || !JToken.DeepEquals(accepted,evidence)))
                    throw new InvalidOperationException("shape.loop.holdout: the independent verification changed on apply.");
                accepted=(JObject)evidence.DeepClone();
                return evidence;
            }
        }

        private static JObject Stage(GameObject root,Target frame,List<Step> steps,float minimum,
            string stamp,int[] colliders,Validation validation)
        {
            var changes=new JArray(steps.SelectMany(s=>s.Changes).Select(t=>t.DeepClone()));
            int affected=changes.Select(c=>(string)c["nodeId"]).Where(id=>id!=null).Distinct().Count();
            int Apply()
            {
                UnityModelEdit.Commit(()=>
                {
                    var current=Observe(root,frame);
                    foreach (var step in steps) current=step.Execute(root,frame,current);
                    validation.Evaluate(root);
                    if ((float)current.Report["minIoU"]<minimum)
                        throw new InvalidOperationException("shape.loop.minimum: final overlap below the required minimum.");
                });
                return changes.Count;
            }
            return JObject.Parse(UnityEditPreview.Stage(root,changes,affected,Apply,()=>Verify(root,stamp,colliders)));
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            UnityEditPreview.Clear();
            Fields(request,"action","reference","holdout","maxRounds","maxTrials","passes","minIoU","review","scope");
            if (request["action"]!=null && (request["action"].Type!=JTokenType.String || (string)request["action"]!="preview"))
                throw new ArgumentException("shape.loop.action: use preview, then apply its single-use ticket.");
            int Limit(string name)
            {
                var token=request[name];
                if (token==null) return 3;
                if (token.Type!=JTokenType.Integer)
                    throw new ArgumentException("shape.loop.limit: supply integer limits.");
                return (int)Number(token,1,6);
            }
            int maxRounds=Limit("maxRounds"),maxTrials=Limit("maxTrials"),passes=Limit("passes");
            if (maxRounds*maxTrials*passes>96)
                throw new ArgumentException("shape.loop.limit: maxRounds * maxTrials * passes must not exceed 96.");
            float minimum=request["minIoU"]==null?0.9f:Number(request["minIoU"],0,1);
            if (request["scope"]!=null && (request["scope"].Type!=JTokenType.String ||
                (string)request["scope"] is not ("auto" or "parts" or "geometry")) ||
                root.GetComponentInChildren<SkinnedMeshRenderer>(true)!=null)
                throw new ArgumentException("shape.loop.scope: select a static model and auto, parts or geometry.");
            var validation=new Validation(root,request,minimum);
            var frame=validation.Training;
            // A single defect need not clear the user's threshold for the entire assembly.
            var options=new JObject { ["reference"]=validation.TrainingReference,["maxTrials"]=maxTrials,
                ["passes"]=passes,["minIoU"]=0,["scope"]=(string)request["scope"]??"auto" };
            string stamp=UnitySelectionStamp.Capture(root);
            var colliders=Colliders(root);
            var initial=Observe(root,frame);
            var current=initial;
            var budget=new UnityVisualCorrection.Budget();
            var steps=new List<Step>();
            var rounds=new JArray();
            string stop="round limit";
            JObject holdout=null;
            int? group=null;
            try
            {
                for (int i=0;i<maxRounds && current.Score<1 && !budget.Exhausted;i++)
                {
                    var selected=UnityVisualPlanner.Find(root,options,frame,current,budget,
                        out var attempts,out var values,out var prediction);
                    var round=new JObject { ["round"]=i+1,["before"]=current.Report,["attempts"]=attempts,
                        ["accepted"]=false };
                    rounds.Add(round);
                    if (selected==null)
                    {
                        round["after"]=current.Report;
                        stop="no safe improvement";
                        break;
                    }
                    // Exercise real bindings, dependency propagation, mesh swaps and transforms.
                    // No rehearsal writes may survive, even on a later failed verification.
                    if (!group.HasValue)
                    {
                        Undo.IncrementCurrentGroup();
                        group=Undo.GetCurrentGroup();
                    }
                    var step=new Step(selected,values);
                    var next=step.Execute(root,frame,current);
                    foreach (var view in ((JObject)prediction["views"]).Properties())
                        if (Mathf.Abs((float)view.Value["iou"]-(float)next.Report["views"][view.Name]["iou"])>0.002f)
                            throw new InvalidOperationException("shape.loop.predict: actual overlap differs from the prediction.");
                    steps.Add(step);
                    round["accepted"]=true;
                    round["selected"]=selected;
                    round["changes"]=step.Changes.DeepClone();
                    round["after"]=next.Report;
                    round["gain"]=next.Score-current.Score;
                    current=next;
                }
                holdout=validation.Evaluate(root);
            }
            finally
            {
                UnityEditPreview.Clear();
                if (group.HasValue)
                {
                    Undo.FlushUndoRecordObjects();
                    Undo.RevertAllDownToGroup(group.Value);
                    Undo.IncrementCurrentGroup();
                }
            }
            Verify(root,stamp,colliders);
            if (current.Score>=1) stop="matched";
            else if (budget.Exhausted) stop="search budget";
            bool reached=(float)current.Report["minIoU"]>=minimum;
            bool independent=(bool?)holdout?["passed"]??true;
            bool ready=steps.Count>0 && reached && independent;
            var report=new JObject { ["before"]=initial.Report,["after"]=current.Report,["rounds"]=rounds,
                ["acceptedRounds"]=steps.Count,["evaluations"]=budget.Evaluations,["budgetExhausted"]=budget.Exhausted,
                ["gain"]=current.Score-initial.Score,["improved"]=steps.Count>0,["metMinimum"]=reached,["stop"]=stop,
                ["ready"]=ready,["applied"]=false };
            if ((bool?)request["review"]==true) report["review"]=frame.Review(current);
            if (holdout!=null) report["holdout"]=holdout;
            if (ready) report.Merge(Stage(root,frame,steps,minimum,stamp,colliders,validation));
            else report["reason"]=steps.Count==0?stop:!reached?"minimum IoU not reached":"holdout rejected";
            return report;
        }
    }
}
