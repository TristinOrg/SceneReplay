using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Mate transform sockets (+Z outward, +Y up) in the declared order, without changing hierarchy.</summary>
    public static class UnitySocketAssembly
    {
        private sealed class Link
        {
            internal Transform Part,Plug,Socket;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal float Gap,Twist;
            internal Quaternion Heading=>Quaternion.AngleAxis(Twist,Socket.forward)*Quaternion.LookRotation(-Socket.forward,Socket.up);
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            UnityEditPreview.Clear();
            UnityMeshEdit.Fields(request,"links","maxDistance");
            float limit=request["maxDistance"]==null?10:UnityMeshEdit.Number(request["maxDistance"],0,100000);
            if (request["links"] is not JArray links || links.Count is <1 or >64)
                throw new ArgumentException("shape.socket.links: supply 1 to 64 attachments.");
            var model=root.GetComponent<UnityShapeModel>();
            // Sockets may be empty transforms. Use explicit bindings only, never name heuristics.
            var roles=model==null ? new Dictionary<Transform,string>() : model.EnumerateSemantics()
                .Where(p=>p.Key.IsChildOf(root.transform) && !string.IsNullOrEmpty(p.Value.RoleOverride))
                .ToDictionary(p=>p.Key,p=>p.Value.RoleOverride);
            var matches=roles.ToLookup(p=>p.Value,p=>p.Key,StringComparer.Ordinal);
            Transform Find(JToken token)
            {
                if (token?.Type==JTokenType.String) return UnityModelEdit.Resolve(root,model,(string)token);
                if (token is not JObject selector || selector.Count!=1 || selector["role"]?.Type!=JTokenType.String ||
                    ((string)selector["role"]).Length is <1 or >80)
                    throw new ArgumentException("shape.socket.id: supply a transform ID or a role selector.");
                string role=(string)selector["role"];
                var candidates=matches[role];
                if (candidates.Count()!=1)
                    throw new ArgumentException($"shape.socket.role: expected one explicit '{role}', found {candidates.Count()}.");
                return candidates.Single();
            }
            bool Unique(Transform t)=>roles.TryGetValue(t,out var role) && matches[role].Count()==1;
            string Id(JToken token,Transform t)=>token.Type==JTokenType.String ? (string)token : "unity:"+t.GetInstanceID();
            var portable=new JArray();
            var plan=new List<Link>();
            var changes=new JArray();
            foreach (var link in links.OfType<JObject>())
            {
                UnityMeshEdit.Fields(link,"moving","plug","socket","gap","twist");
                var part=Find(link["moving"]);
                var plug=Find(link["plug"]);
                var socket=Find(link["socket"]);
                if (part==root.transform || !plug.IsChildOf(part) || socket.IsChildOf(part) ||
                    plan.Any(p=>p.Part.IsChildOf(part) || part.IsChildOf(p.Part) || p.Socket.IsChildOf(part)))
                    throw new ArgumentException("shape.socket.order: move independent parts in parent-first order.");
                for (var t=part.parent;t!=null;t=t.parent)
                {
                    var s=t.localScale;
                    if (s.x<=0 || !Mathf.Approximately(s.x,s.y) || !Mathf.Approximately(s.y,s.z))
                        throw new ArgumentException("shape.socket.scale: use uniformly scaled positive parents.");
                }
                var step=new Link { Part=part,Plug=plug,Socket=socket,
                    Gap=link["gap"]==null?0:UnityMeshEdit.Number(link["gap"],-1000,1000),
                    Twist=link["twist"]==null?0:UnityMeshEdit.Number(link["twist"],-360,360) };
                var carrier=plan.FirstOrDefault(p=>socket.IsChildOf(p.Part));
                var delta=carrier==null?Quaternion.identity:carrier.Rotation*Quaternion.Inverse(carrier.Part.rotation);
                var anchor=carrier==null?socket.position:carrier.Position+delta*(socket.position-carrier.Part.position);
                var rotation=delta*step.Heading*Quaternion.Inverse(plug.rotation);
                step.Position=anchor+delta*socket.forward*step.Gap+rotation*(part.position-plug.position);
                step.Rotation=rotation*part.rotation;
                float distance=Vector3.Distance(step.Position,part.position);
                if (!(distance<=limit)) throw new ArgumentException("shape.socket.travel: correction exceeds maxDistance.");
                if (Unique(part) && Unique(plug) && Unique(socket))
                    portable.Add(new JObject {
                        ["moving"]=new JObject { ["role"]=roles[part] },
                        ["plug"]=new JObject { ["role"]=roles[plug] },
                        ["socket"]=new JObject { ["role"]=roles[socket] },
                        ["gap"]=step.Gap, ["twist"]=step.Twist });
                changes.Add(new JObject { ["moving"]=Id(link["moving"],part),["socket"]=Id(link["socket"],socket),
                    ["from"]=UnityMeshRegions.Vec(part.position),["to"]=UnityMeshRegions.Vec(step.Position),
                    ["rotation"]=UnityMeshRegions.Vec(step.Rotation.eulerAngles),["distance"]=distance });
                plan.Add(step);
            }
            if (plan.Count!=links.Count) throw new ArgumentException("shape.socket.links: expected objects.");
            UnitySceneFleet.RequireStatic(root,plan.Select(p=>p.Part));
            var stamp=UnitySelectionStamp.Capture(root);
            var preview=JObject.Parse(UnityEditPreview.Stage(root,changes,plan.Count,()=>
            {
                UnityModelEdit.RequireScene(root);
                UnitySceneFleet.RequireStatic(root,plan.Select(p=>p.Part));
                if (stamp!=UnitySelectionStamp.Capture(root))
                    throw new InvalidOperationException("shape.socket.stale: recheck mating transforms.");
                UnityModelEdit.Commit(()=>
                {
                    foreach (var link in plan)
                    {
                        Undo.RecordObject(link.Part,"Mate sockets");
                        link.Part.SetPositionAndRotation(link.Position,link.Rotation);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(link.Part);
                        if (Vector3.Distance(link.Plug.position,link.Socket.position+link.Socket.forward*link.Gap)>0.0001f ||
                            Quaternion.Angle(link.Plug.rotation,link.Heading)>0.1f)
                            throw new InvalidOperationException("shape.socket.error: unable to align sockets.");
                    }
                });
                return plan.Count;
            }));
            if (portable.Count==links.Count)
                preview["recipe"]=new JObject { ["mode"]="assemble",["links"]=portable,["maxDistance"]=limit };
            return preview;
        }
    }
}
