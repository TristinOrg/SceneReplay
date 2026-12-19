using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Resolve a geometric goal from live evidence, never from an assumed source node number.</summary>
    internal static class UnityAgentGoal
    {
        internal static bool Retain(JObject goal)
        {
            if (goal==null) return false;
            if (goal.Properties().Any(p=>p.Name is not ("kind" or "factor" or "select" or "nodeId")) ||
                goal["kind"]?.Type!=JTokenType.String ||
                (string)goal["kind"] is not ("firstRadius" or "throughHole" or "chamfer" or "fillet") ||
                goal["factor"]?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !float.IsFinite((float)goal["factor"]) || (float)goal["factor"]<0.5f ||
                (float)goal["factor"]>1.5f || Mathf.Approximately((float)goal["factor"],1) ||
                goal["nodeId"]!=null && goal["nodeId"].Type!=JTokenType.String ||
                goal["select"]!=null && (string)goal["select"]!="largest")
                throw new ArgumentException("Expected feature kind, factor in [0.5,1.5] and optional nodeId or select=largest.");
            return (string)goal["kind"]!="firstRadius";
        }

        internal static JArray Features(GameObject root,JObject analysis)
        {
            var reports=new JArray();
            var sources=analysis["parts"].Where(p=>(string)p["type"]=="original").ToArray();
            if (sources.Length>32 || (bool)analysis["truncated"])
                throw new ArgumentException("Narrow selection to at most 32 retained meshes and 128 parts.");
            foreach (var part in sources)
            {
                var query=new JObject { ["focus"]=part["id"] };
                var report=UnityMechanicalFeature.Inspect(root,query.ToString());
                foreach (JObject item in report["features"])
                {
                    if (reports.Count>=256) throw new ArgumentException("Narrow selection to 256 features.");
                    item["focus"]=part["id"];
                    reports.Add(item);
                }
            }
            return reports;
        }

        internal static JObject Execute(GameObject root,JObject goal,JObject trace,float minimum)
        {
            var analysis=(JObject)trace["analysis"];
            if ((bool)analysis["truncated"]) throw new ArgumentException("Narrow the selection for an unambiguous edit.");
            string kind=(string)goal["kind"];
            bool feature=kind!="firstRadius";
            var candidates=feature ? Features(root,analysis).Where(f=>(string)f["kind"]==kind) :
                analysis["parts"].Where(p=>(string)p["type"]=="lowpoly/lathe-profile" &&
                    (float?)p["firstPoint"]?["x"]>0 && (string)p["source"]==(string)p["id"]);
            string key=feature?"focus":"id";
            var matches=candidates.Where(p=>goal["nodeId"]==null || (string)p[key]==(string)goal["nodeId"])
                .OrderByDescending(p=>(float)p[feature?"value":"triangles"])
                .ThenBy(p=>(string)p[key],StringComparer.Ordinal).ThenBy(p=>(string)p["id"],StringComparer.Ordinal).ToArray();
            if (matches.Length==0 || matches.Length>1 && goal["select"]==null)
                throw new ArgumentException("shape.goal.ambiguous: require one verified match or explicit largest selection.");
            var selected=matches[0];
            string id=(string)selected[key];
            float before=feature?(float)selected["value"]:(float)selected["firstPoint"]["x"];
            float value=before*(float)goal["factor"];
            var edit=feature ? new JObject { ["focus"]=id,["id"]=selected["id"],["value"]=value } :
                new JObject { ["edits"]=new JArray(new JObject { ["nodeId"]=id,
                    ["coordinates"]=new JObject { ["/profile/0/x"]=value } }) };
            string tool=feature?"feature":"geometry";
            var request=new JObject { ["steps"]=new JArray(new JObject { [tool]=edit }),["minSilhouetteIoU"]=minimum };
            var result=UnityModelTask.Run(root,request.ToString());
            var route=new JObject { ["tool"]=tool,["kind"]=kind,["nodeId"]=id,["matches"]=matches.Length,
                ["before"]=before,["target"]=value,["request"]=edit };
            trace["route"]=route;
            result["selected"]=tool;
            result["attempts"]=new JArray(new JObject { ["strategy"]=tool,["accepted"]=result["accepted"] });
            if (!(bool)result["accepted"]) return result;
            float? actual=feature ? (float?)Features(root,analysis).SingleOrDefault(f=>(string)f["focus"]==id &&
                (string)f["id"]==(string)selected["id"] && (string)f["kind"]==kind)?["value"] :
                (float?)JObject.Parse(UnityGeometryEdit.Run(root,new JObject { ["nodeId"]=id }.ToString()))["geometry"]["profile"][0]["x"];
            if (!actual.HasValue || !float.IsFinite(actual.Value) || Mathf.Abs(actual.Value-value)>Mathf.Max(1e-6f,value*0.0001f))
                throw new InvalidOperationException("shape.goal.readback: requested parameter not achieved.");
            route["actual"]=actual.Value;
            return result;
        }
    }
}
