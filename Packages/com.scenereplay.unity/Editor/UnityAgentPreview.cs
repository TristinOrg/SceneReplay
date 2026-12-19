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

        internal static JObject Preview(GameObject root,JObject request)
        {
            ticket=null;
            command=null;
            request["mode"]="edit";
            var result=UnityModelAgent.Execute(root,request,true);
            result["mode"]="preview";
            if (!(bool)result["accepted"]) return result;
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
            stamp=UnitySelectionStamp.Capture(root);
            selection=root;
            command=(JObject)request.DeepClone();
            result["ticket"]=ticket=Guid.NewGuid().ToString("N");
            return result;
        }

        internal static JObject Apply(GameObject root,JObject request)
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
            return UnityModelAgent.Execute(root,edit,false);
        }
    }
}
