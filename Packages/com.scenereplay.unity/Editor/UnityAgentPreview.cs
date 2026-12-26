using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>A single-use full modeling trial. No transient meshes or scene objects are cached.</summary>
    internal static class UnityAgentPreview
    {
        private static GameObject selection;
        private static string ticket,stamp;
        private static JObject command;

        private static void AddChanges(JObject result)
        {
            var before=result["analysis"];
            var after=result["after"];
            var parts=before["parts"].ToDictionary(p=>(string)p["id"]);
            var changes=new JArray();
            foreach (var item in after["parts"])
            {
                string id=(string)item["id"];
                if (!parts.TryGetValue(id,out var previous) || !JToken.DeepEquals(item,previous) ||
                    (string)result["route"]?["nodeId"]==id)
                    changes.Add(new JObject { ["nodeId"]=id,["before"]=previous,["after"]=item });
            }
            result["changes"]=changes;
            result["truncated"]=(bool)before["truncated"] || (bool)after["truncated"];
        }

        // Project only the completed trace. Keep failures, validation, readback and explicit reviews.
        private static JObject Report(JObject result,bool compact)
        {
            if (!compact) return result;
            if (result["after"]!=null && result["changes"]==null) AddChanges(result);
            result.Remove("analysis");
            result.Remove("after");
            result.Remove("repeats");
            result.Remove("steps");
            if (result["route"] is JObject route && route["request"]?["edits"]!=null)
                route.Remove("request");
            if ((bool)result["accepted"])
            {
                result.Remove("attempts");
                result.Remove("diagnostics");
            }
            return result;
        }

        internal static JObject Preview(GameObject root,JObject request,bool compact)
        {
            ticket=null;
            command=null;
            request["mode"]="edit";
            var result=UnityModelAgent.Execute(root,request,true);
            result["mode"]="preview";
            if (!(bool)result["accepted"]) return Report(result,compact);
            AddChanges(result);
            stamp=UnitySelectionStamp.Capture(root);
            selection=root;
            command=(JObject)request.DeepClone();
            result["ticket"]=ticket=Guid.NewGuid().ToString("N");
            return Report(result,compact);
        }

        internal static JObject Apply(GameObject root,JObject request,bool compact)
        {
            if (root==null || selection!=root || ticket==null || request.Count!=2 ||
                request["ticket"]?.Type!=JTokenType.String || (string)request["ticket"]!=ticket)
                throw new InvalidOperationException("shape.agent.stale: preview this selection again.");
            var edit=command;
            command=null;
            ticket=null;
            selection=null;
            if (stamp!=UnitySelectionStamp.Capture(root))
                throw new InvalidOperationException("shape.agent.changed: selection changed since preview.");
            return Report(UnityModelAgent.Execute(root,edit,false),compact);
        }
    }
}
