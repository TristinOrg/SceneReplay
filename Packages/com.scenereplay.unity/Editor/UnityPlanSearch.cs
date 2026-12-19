using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compare alternative constraint solutions for one goal, then replay the highest-scoring valid plan.</summary>
    public static class UnityPlanSearch
    {
        public static JObject Run(GameObject root,string json)
        {
            var request=JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error });
            if (request.Properties().Any(p=>p.Name is not ("instruction" or "minSilhouetteIoU")) ||
                request["instruction"]?.Type!=JTokenType.String ||
                request["minSilhouetteIoU"]!=null && request["minSilhouetteIoU"].Type is not (JTokenType.Float or JTokenType.Integer))
                throw new ArgumentException("Specify instruction and optional minSilhouetteIoU.");
            float floor=(float?)request["minSilhouetteIoU"] ?? 0.5f;
            if (!float.IsFinite(floor) || floor<0.5f || floor>1) throw new ArgumentException("Use overlap in [0.5,1].");
            var intent=UnitySemanticModeling.Plan(root,(string)request["instruction"]);
            var actions=(JArray)intent["steps"];
            bool vertical=actions.Any(s=>(int?)s["resize"]?["axis"]==1);
            bool horizontal=actions.Any(s=>(int?)s["resize"]?["axis"] is 0 or 2);
            var attempts=new JArray();
            float best=-1;
            string winner=null;
            JObject chosen=null;
            bool limited=false;
            void Try(bool support,bool fixedSpacing,bool split)
            {
                string name=(support?"support":"target")+(fixedSpacing?"-fixed":"-proportional")+(split?"-split":"");
                var plan=new JArray();
                foreach (var item in actions)
                {
                    var step=item.DeepClone();
                    if (step["resize"] is JObject resize)
                    {
                        if ((int)resize["axis"]==1) resize["supportAnchor"]=support;
                        else resize["fixedSpacing"]=fixedSpacing;
                        if (split && resize["factor"]!=null)
                        {
                            float requested=(float)resize["factor"];
                            float halfway=(requested+1)/2;
                            resize["factor"]=halfway;
                            plan.Add(step.DeepClone());
                            resize["factor"]=requested/halfway;
                        }
                    }
                    plan.Add(step);
                }
                if (plan.Count>12) return;
                var task=new JObject { ["steps"]=plan, ["hybrid"]=intent["hybrid"], ["minSilhouetteIoU"]=floor };
                var row=new JObject { ["strategy"]=name, ["accepted"]=false };
                attempts.Add(row);
                try
                {
                    var result=UnityModelTask.Trial(root,task.ToString());
                    var views=result["silhouetteIoU"].Values<float>().ToArray();
                    float quality=(float)result["verification"]["current"]["score"];
                    float score=0.45f*views.Min()+0.45f*views.Average()+0.1f*quality/100;
                    row["views"]=result["silhouetteIoU"];
                    row["quality"]=quality;
                    row["score"]=score;
                    if (!(bool)result["accepted"])
                    {
                        row["reason"]=(bool)result["verification"]["passed"] ? "silhouette" : "quality";
                        return;
                    }
                    row["accepted"]=true;
                    if (score>best) { best=score; winner=name; chosen=task; }
                }
                catch (InvalidOperationException e) when (e.Message.StartsWith("shape.assembly.",StringComparison.Ordinal))
                {
                    limited |= e.Message.StartsWith("shape.assembly.limit:",StringComparison.Ordinal);
                    row["reason"]=e.Message;
                }
            }
            void Search(bool split)
            {
                Try(false,false,split);
                if (vertical) Try(true,false,split);
                if (horizontal) Try(false,true,split);
                if (vertical && horizontal) Try(true,true,split);
            }
            Search(false);
            if (chosen==null && limited && actions.Any(s=>s["resize"]?["factor"]!=null)) Search(true);
            var output=chosen==null ? new JObject { ["accepted"]=false } : UnityModelTask.Run(root,chosen.ToString());
            output["selected"]=winner;
            output["attempts"]=attempts;
            return output;
        }
    }
}
