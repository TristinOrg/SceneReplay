using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Rank likely error sources by projecting renderer bounds onto the silhouette residual.
    /// Each step tries a single strategy on the original model. Only the winning plan gets a live ticket.</summary>
    public static class UnityVisualPlanner
    {
        private sealed class Job
        {
            internal readonly string Id=Guid.NewGuid().ToString("N");
            internal GameObject Root;
            internal string Stamp;
            internal JObject Request,Before,Winner;
            internal readonly JArray Trials=new();
            internal readonly JArray Candidates=new();
            internal float Score;
            internal int Next;
        }

        private static Job current;

        // Integral images keep candidate ranking linear in the number of renderers.
        private static Func<Bounds,float> Residual(Target frame,Evaluation initial)
        {
            const int stride=Size+1;
            var tables=new int[4][];
            for (int view=1;view<=3;view++)
            {
                if (frame.Masks[view]==null) continue;
                var table=tables[view]=new int[stride*stride];
                for (int y=0;y<Size;y++)
                {
                    int sum=0;
                    for (int x=0;x<Size;x++)
                    {
                        int i=x+y*Size;
                        if (initial.Masks[view][i]!=frame.Masks[view][i]) sum++;
                        table[(y+1)*stride+x+1]=sum+table[y*stride+x+1];
                    }
                }
            }
            return box=>
            {
                float evidence=0;
                var center=(box.center-frame.Center)*(Size/frame.Span)+Vector3.one*(Size*0.5f);
                var radius=box.extents*(Size/frame.Span)*1.35f+Vector3.one*2;
                for (int k=1;k<=3;k++)
                {
                    var table=tables[k];
                    if (table==null) continue;
                    int x=k==3?2:0,y=k==2?2:1;
                    int Min(int axis)=>Mathf.Clamp(Mathf.FloorToInt(center[axis]-radius[axis]),0,Size);
                    int Max(int axis)=>Mathf.Clamp(Mathf.CeilToInt(center[axis]+radius[axis]),0,Size);
                    int l=Min(x),r=Max(x),b=Min(y),t=Max(y);
                    int hits=table[t*stride+r]-table[b*stride+r]-table[t*stride+l]+table[b*stride+l];
                    evidence+=hits/Mathf.Sqrt(1+(r-l)*(t-b));
                }
                return evidence;
            };
        }

        private static Job Start(GameObject root,JObject request,Target frame=null,Evaluation initial=null)
        {
            Fields(request,"action","reference","maxTrials","passes","minIoU","review","scope");
            int Limit(string key,int fallback,int upper)
            {
                if (request[key]==null) return fallback;
                if (request[key].Type!=JTokenType.Integer) throw new ArgumentException("shape.plan.limit: use integers.");
                return (int)Number(request[key],1,upper);
            }
            int max=Limit("maxTrials",5,12);
            int passes=Limit("passes",4,8);
            float minimum=request["minIoU"]==null?0.7f:Number(request["minIoU"],0,1);
            string scope=(string)request["scope"]??"auto";
            if (scope is not ("auto" or "parts" or "geometry") || root.GetComponentInChildren<SkinnedMeshRenderer>(true)!=null)
                throw new ArgumentException("shape.plan.scope: choose auto, parts or geometry for a static asset.");
            frame??=new Target(request["reference"] as JObject);
            initial??=frame.Evaluate(new UnityReviewRender(root,Size,true));
            var job=new Job { Root=root,Stamp=UnitySelectionStamp.Capture(root),Before=initial.Report,
                Score=initial.Score,Request=new JObject { ["action"]="correct",["reference"]=request["reference"].DeepClone(),
                    ["passes"]=passes,["minIoU"]=minimum,["review"]=(bool?)request["review"]==true } };
            if (initial.Score>=1) return job;
            var model=root.GetComponent<UnityShapeModel>();
            var metadata=model?.EnumerateSemantics().ToDictionary(p=>p.Key,p=>p.Value);
            var error=Residual(frame,initial);
            var ranked=root.GetComponentsInChildren<MeshRenderer>().Where(r=>r.enabled)
                .Select(r=>(part:r.transform,score:error(r.bounds))).Where(p=>p.score>0)
                .OrderByDescending(p=>p.score).ToArray();
            void Add(string id,string strategy,float evidence)
            {
                if (job.Candidates.Count>=max) return;
                var item=new JObject { ["strategy"]=strategy,["evidence"]=evidence };
                if (id!=null) item["focus"]=id;
                job.Candidates.Add(item);
            }
            bool global=scope=="auto" && (ranked.Length>1 || ranked.Length==0 || ranked[0].part!=root.transform);
            foreach (var candidate in ranked)
            {
                if (job.Candidates.Count>=max-(global && max>1?1:0)) break;
                var part=candidate.part;
                string id=model!=null && model.TryGetNodeId(part,out var key)?key:"unity:"+part.GetInstanceID();
                bool editable=metadata!=null && metadata.TryGetValue(part,out var data) && !string.IsNullOrEmpty(data.Geometry)
                    && data.ShapeType!=ShapeTypes.Group;
                if (scope=="geometry" && !editable) continue;
                Add(id,editable?"geometry":"transform",candidate.score);
                if (editable && scope!="geometry" && job.Candidates.Count<max-(global?1:0))
                    Add(id,"transform",candidate.score);
            }
            if (global) Add(null,"transform",0);
            return job;
        }

        private static JObject Correction(Job job,JObject candidate)
        {
            var request=(JObject)job.Request.DeepClone();
            request["strategy"]=candidate["strategy"];
            if (candidate["focus"]!=null) request["focus"]=candidate["focus"];
            return request;
        }

        // Keep the winning control vector private. A batch can replay it exactly without rerunning
        // the optimizer, sharing the incremental planner's residual ordering and trial diagnostics.
        internal static JObject Find(GameObject root,JObject request,Target frame,Evaluation initial,
            UnityVisualCorrection.Budget budget,out JArray trials,out float[] delta,out JObject prediction)
        {
            var job=Start(root,request,frame,initial);
            trials=job.Trials;
            delta=null;
            prediction=null;
            while (job.Next<job.Candidates.Count && job.Score<1 && !budget.Exhausted)
            {
                if (Advance(job,frame,initial,budget,out var values,out var report))
                {
                    delta=values;
                    prediction=report;
                }
            }
            return job.Winner;
        }

        private static void Advance(Job job)=>Advance(job,null,null,null,out _,out _);

        private static bool Advance(Job job,Target frame,Evaluation initial,UnityVisualCorrection.Budget budget,
            out float[] delta,out JObject prediction)
        {
            delta=null;
            prediction=null;
            var candidate=(JObject)job.Candidates[job.Next++];
            var trial=(JObject)candidate.DeepClone();
            job.Trials.Add(trial);
            try
            {
                var result=UnityVisualCorrection.Search(job.Root,Correction(job,candidate),frame,initial,budget,out delta);
                float score=(float)result["after"]["score"];
                trial["score"]=score;
                trial["minIoU"]=result["after"]["minIoU"];
                trial["evaluations"]=result["evaluations"];
                if (!(bool)result["ready"]) trial["reason"]=result["reason"];
                else if (score>job.Score+0.00001f)
                {
                    job.Score=score;
                    job.Winner=candidate;
                    prediction=(JObject)result["after"];
                    return true;
                }
            }
            catch (Exception e) when (e is ArgumentException or ShapeValidationException ||
                e is InvalidOperationException && e.Message.StartsWith("shape.",StringComparison.Ordinal))
            {
                trial["reason"]=e.Message;
            }
            finally { UnityEditPreview.Clear(); }
            return false;
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            string action=(string)request["action"];
            if (action is "start" or "run")
            {
                UnityEditPreview.Clear();
                current=null;
                current=Start(root,request);
            }
            else
            {
                Fields(request,"action","job");
                if (action is not ("step" or "cancel" or "finish") || current==null ||
                    current.Root!=root || (string)request["job"]!=current.Id)
                    throw new InvalidOperationException("shape.plan.stale: start a new search on this selection.");
                if (action=="cancel")
                {
                    current=null;
                    return new JObject { ["canceled"]=true };
                }
                if (current.Stamp!=UnitySelectionStamp.Capture(root))
                {
                    current=null;
                    throw new InvalidOperationException("shape.plan.changed: restart after a scene change.");
                }
            }
            var job=current;
            bool More()=>job.Next<job.Candidates.Count && job.Score<1;
            if (action=="step" && More()) Advance(job);
            if (action=="run") while (More()) Advance(job);
            bool done=!More() || action=="finish";
            var report=new JObject { ["job"]=job.Id,["done"]=done,["queue"]=job.Candidates.DeepClone(),
                ["attempts"]=job.Trials.DeepClone(),["before"]=job.Before,["ready"]=false,["applied"]=false };
            if (!done) return report;
            current=null;
            if (job.Winner==null)
            {
                report["reason"]=job.Score>=1?"matched":"no candidate passed verification";
                return report;
            }
            var plan=UnityVisualCorrection.Run(job.Root,Correction(job,job.Winner));
            if (!(bool)plan["ready"] || Mathf.Abs((float)plan["after"]["score"]-job.Score)>0.0001f)
            {
                UnityEditPreview.Clear();
                throw new InvalidOperationException("shape.plan.verify: winning score changed.");
            }
            report.Merge(plan);
            report["selected"]=job.Winner;
            return report;
        }
    }
}
