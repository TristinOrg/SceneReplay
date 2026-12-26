using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Search camera-locked silhouette evidence in memory, then stage only a verified improvement.</summary>
    public static class UnityVisualCorrection
    {
        private const float Epsilon=0.00001f;

        // One budget spans every focus, strategy and round of a closed-loop search.
        internal sealed class Budget
        {
            internal long Pixels=900000000,Triangles=12000000;
            internal int Evaluations;
            internal bool Exhausted=>Pixels<=0 || Triangles<=0 || Evaluations>=480;
        }

        public static JObject Run(GameObject root,JObject request)=>Search(root,request,null,null,null,out _);

        // Supplying a calibrated frame lets a planner reuse one observation for all candidates.
        // These candidates only return control values. No transient approval tickets are created.
        internal static JObject Search(GameObject root,JObject request,Target frame,Evaluation initial,
            Budget budget,out float[] delta)
        {
            delta=null;
            UnityModelEdit.RequireScene(root);
            UnityEditPreview.Clear();
            Fields(request,"mode","action","reference","focus","strategy","coordinates","passes","minIoU","review");
            if ((string)request["action"]!="correct" || request["passes"]!=null && request["passes"].Type!=JTokenType.Integer)
                throw new ArgumentException("shape.vision.request: expected correct and integer passes.");
            if (root.GetComponentInChildren<SkinnedMeshRenderer>(true)!=null)
                throw new ArgumentException("shape.vision.skin: select a static hierarchy for correction.");
            int passes=request["passes"]==null ? 5 : (int)Number(request["passes"],1,8);
            float minimum=request["minIoU"]==null ? 0.5f : Number(request["minIoU"],0,1);
            frame??=new Target(request["reference"] as JObject);
            var controls=new UnityVisualControls(root,frame,request);
            initial??=frame.Evaluate(new UnityReviewRender(root,Size,true));
            var best=initial;
            var values=new float[controls.Count];
            var steps=new JArray();
            int evaluations=0,invalid=0;
            long remaining=420000000;
            long triangles=root.GetComponentsInChildren<MeshFilter>().Where(f=>f.sharedMesh!=null)
                .Sum(f=>Enumerable.Range(0,f.sharedMesh.subMeshCount).Sum(i=>(long)f.sharedMesh.GetIndexCount(i)/3));
            int limit=(int)Math.Min(100,3000000/Math.Max(1,triangles));
            bool Exhausted()=>evaluations>=limit || remaining<=0 || budget?.Exhausted==true;
            bool Safe(Evaluation candidate)
            {
                if ((bool)candidate.Report["clipped"] || !candidate.Render.Hidden.IsSubsetOf(initial.Render.Hidden))
                    return false;
                for (int k=0;k<initial.IoU.Length;k++)
                    if (candidate.IoU[k]+(budget==null?Epsilon:0)<initial.IoU[k]) return false;
                return true;
            }

            void Try(float[] candidate,int pass)
            {
                if (candidate==null || Exhausted() || candidate.SequenceEqual(values) || best.Score>=1) return;
                evaluations++;
                if (budget!=null)
                {
                    budget.Evaluations++;
                    budget.Triangles-=triangles;
                }
                UnityReviewRender render;
                try { render=controls.Render(candidate); }
                // A rejected graph constraint, folded preview or illegal parameter is a rejected trial.
                catch (Exception ex) when (ex is ShapeValidationException || ex is ArgumentException ||
                    ex is InvalidOperationException && ex.Message.StartsWith("shape.surface.",StringComparison.Ordinal))
                {
                    invalid++;
                    return;
                }
                var trial=frame.Evaluate(render);
                remaining-=render.PixelCost;
                if (budget!=null) budget.Pixels-=render.PixelCost;
                if (trial.Score<=best.Score+Epsilon || !Safe(trial)) return;
                values=candidate;
                best=trial;
                steps.Add(new JObject { ["pass"]=pass,["score"]=trial.Score,["minIoU"]=trial.Report["minIoU"],
                    ["controls"]=controls.Describe(candidate) });
            }

            Try(controls.Estimate(initial.Render.SceneBounds),0);
            for (int pass=1;pass<=passes && !Exhausted() && best.Score<1;pass++)
            {
                float increment=0.25f/(1<<(pass-1));
                for (int i=0;i<values.Length && !Exhausted() && best.Score<1;i++)
                {
                    var start=values;
                    for (int sign=-1;sign<=1;sign+=2)
                    {
                        var trial=(float[])start.Clone();
                        trial[i]=Mathf.Clamp(start[i]+sign*increment,-0.5f,0.5f);
                        Try(trial,pass);
                    }
                }
            }

            bool improved=best!=initial;
            bool ready=improved && (float)best.Report["minIoU"]>=minimum;
            var result=new JObject { ["before"]=initial.Report,["after"]=best.Report,
                ["strategy"]=controls.Geometry?"geometry":"transform",["steps"]=steps,["evaluations"]=evaluations,
                ["invalidTrials"]=invalid,["budgetExhausted"]=Exhausted(),["gain"]=best.Score-initial.Score,
                ["improved"]=improved,["ready"]=ready,["applied"]=false };
            if ((bool?)request["review"]==true) result["review"]=frame.Review(best);
            if (!ready)
            {
                result["reason"]=initial.Score==1?"matched":improved?"minimum IoU not reached":"no safe improvement";
                return result;
            }

            if (budget!=null)
            {
                delta=values;
                return result;
            }

            var changes=new JArray();
            var write=controls.Stage(values,changes);
            string stamp=UnitySelectionStamp.Capture(root);
            void Check()
            {
                if (stamp!=UnitySelectionStamp.Capture(root))
                    throw new InvalidOperationException("shape.vision.stale: refresh visual evidence after selection changes.");
            }
            int Apply()
            {
                UnityModelEdit.Commit(()=>
                {
                    write();
                    var actual=frame.Evaluate(new UnityReviewRender(root,Size,true));
                    if (!Safe(actual) || actual.Score<=initial.Score+Epsilon ||
                        (float)actual.Report["minIoU"]<minimum ||
                        actual.IoU.Where((value,i)=>Mathf.Abs(value-best.IoU[i])>0.002f).Any())
                        throw new InvalidOperationException("shape.vision.verify: the actual edit could not reproduce the preview.");
                });
                return changes.Count;
            }
            result.Merge(JObject.Parse(UnityEditPreview.Stage(root,changes,controls.Geometry?0:1,Apply,Check)));
            return result;
        }
    }
}
