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
                (string)goal["kind"] is not ("firstRadius" or "latheRadius" or "tubeRadius" or "throughHole" or "chamfer" or "fillet") ||
                goal["factor"]?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !float.IsFinite((float)goal["factor"]) || (float)goal["factor"]<0.5f ||
                (float)goal["factor"]>1.5f || Mathf.Approximately((float)goal["factor"],1) ||
                goal["nodeId"]!=null && goal["nodeId"].Type!=JTokenType.String ||
                goal["select"]!=null && (string)goal["select"]!="largest")
                throw new ArgumentException("Expected feature kind, factor in [0.5,1.5] and optional nodeId or select=largest.");
            return (string)goal["kind"] is "throughHole" or "chamfer" or "fillet";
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

        internal static float Radius(JArray points,bool tube) => points.Max(p=>tube ?
            new Vector2((float)p["x"],(float)p["y"]).magnitude : (float)p["x"]);

        private static JObject Geometry(GameObject root,string id) =>
            (JObject)JObject.Parse(UnityGeometryEdit.Run(root,new JObject { ["nodeId"]=id }.ToString()))["geometry"];

        private static bool Matches(JToken part,string kind)
        {
            if ((string)part["source"]!=(string)part["id"]) return false;
            if (kind=="tubeRadius") return (string)part["binding"]=="sweepSamples" && (float?)part["radius"]>0;
            if ((string)part["type"]!="lowpoly/lathe-profile") return false;
            return kind=="latheRadius" ? (float?)part["radius"]>0 : (float?)part["firstPoint"]?["x"]>0;
        }

        private static void VerifyProfile(JObject after,JArray expected,JToken path)
        {
            if (after["profile"] is not JArray actual || actual.Count!=expected.Count || !JToken.DeepEquals(after["path"],path))
                throw new InvalidOperationException("shape.goal.readback: profile topology or spine changed.");
            for (int i=0;i<actual.Count;i++)
                foreach (string axis in new[]{"x","y"})
                {
                    float value=(float)actual[i][axis], target=(float)expected[i][axis];
                    if (!float.IsFinite(value) || Mathf.Abs(value-target)>Mathf.Max(1e-7f,Mathf.Abs(target)*1e-5f))
                        throw new InvalidOperationException("shape.goal.readback: profile coordinate mismatch.");
                }
        }

        internal static JObject Execute(GameObject root,JObject goal,JObject trace,float minimum)
        {
            var analysis=(JObject)trace["analysis"];
            if ((bool)analysis["truncated"]) throw new ArgumentException("Narrow the selection for an unambiguous edit.");
            string kind=(string)goal["kind"];
            bool feature=Retain(goal), tube=kind=="tubeRadius", whole=tube || kind=="latheRadius";
            var candidates=feature ? Features(root,analysis).Where(f=>(string)f["kind"]==kind) :
                analysis["parts"].Where(p=>Matches(p,kind));
            string key=feature?"focus":"id";
            var matches=candidates.Where(p=>goal["nodeId"]==null || (string)p[key]==(string)goal["nodeId"])
                .OrderByDescending(p=>(float)p[feature?"value":"triangles"])
                .ThenBy(p=>(string)p[key],StringComparer.Ordinal).ThenBy(p=>(string)p["id"],StringComparer.Ordinal).ToArray();
            if (matches.Length==0 || matches.Length>1 && goal["select"]==null)
                throw new ArgumentException("shape.goal.ambiguous: require one verified match or explicit largest selection.");
            // One editable ring on an imported assembly is not evidence that it is
            // the whole requested body. Ask the caller to scope the first edit.
            if (kind=="latheRadius" && (bool?)trace["reconstructed"]==true &&
                (int)analysis["meshCount"]>1 && goal["nodeId"]==null && goal["select"]==null)
                throw new ArgumentException("shape.goal.ambiguous: imported assembly has other regions. Inspect parts and specify nodeId or select=largest.");
            var selected=matches[0];
            string id=(string)selected[key];
            float before=feature?(float)selected["value"]:whole?(float)selected["radius"]:(float)selected["firstPoint"]["x"];
            float factor=(float)goal["factor"], value=before*factor;
            JArray profile=null;
            JToken path=null;
            JObject edit;
            if (feature) edit=new JObject { ["focus"]=id,["id"]=selected["id"],["value"]=value };
            else
            {
                var change=new JObject { ["nodeId"]=id };
                if (whole)
                {
                    var geometry=Geometry(root,id);
                    path=geometry["path"];
                    profile=(JArray)geometry["profile"];
                    foreach (var point in profile)
                    {
                        point["x"]=(float)point["x"]*factor;
                        if (tube) point["y"]=(float)point["y"]*factor;
                    }
                    change["profile"]=profile;
                }
                else change["coordinates"]=new JObject { ["/profile/0/x"]=value };
                edit=new JObject { ["edits"]=new JArray(change) };
            }
            string tool=feature?"feature":"geometry";
            var request=new JObject { ["steps"]=new JArray(new JObject { [tool]=edit }),["minSilhouetteIoU"]=minimum };
            var result=UnityModelTask.Run(root,request.ToString());
            var route=new JObject { ["tool"]=tool,["kind"]=kind,["nodeId"]=id,["matches"]=matches.Length,
                ["before"]=before,["target"]=value,["request"]=edit };
            trace["route"]=route;
            result["selected"]=tool;
            result["attempts"]=new JArray(new JObject { ["strategy"]=tool,["accepted"]=result["accepted"] });
            if (!(bool)result["accepted"])
            {
                var attempt=result["attempts"][0];
                attempt["regressions"]=result["verification"]["regressions"];
                attempt["newlyHidden"]=result["verification"]["newlyHidden"];
                attempt["missing"]=result["verification"]["missing"];
                attempt["editViews"]=result["silhouetteIoU"];
                return result;
            }
            float? actual;
            if (feature) actual=(float?)Features(root,analysis).SingleOrDefault(f=>(string)f["focus"]==id &&
                (string)f["id"]==(string)selected["id"] && (string)f["kind"]==kind)?["value"];
            else
            {
                var after=Geometry(root,id);
                if (whole) VerifyProfile(after,profile,path);
                actual=whole?Radius((JArray)after["profile"],tube):(float)after["profile"][0]["x"];
            }
            if (!actual.HasValue || !float.IsFinite(actual.Value) || Mathf.Abs(actual.Value-value)>Mathf.Max(1e-6f,value*0.0001f))
                throw new InvalidOperationException("shape.goal.readback: requested parameter not achieved.");
            route["actual"]=actual.Value;
            return result;
        }
    }
}
