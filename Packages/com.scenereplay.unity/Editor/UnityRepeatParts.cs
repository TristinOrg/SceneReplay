using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recognize complete arrays and propose graph links without changing the selection or preview ticket.</summary>
    public static class UnityRepeatParts
    {
        private sealed class Part
        {
            internal Transform Target;
            internal Mesh Mesh;
            internal string Id, Recipe, Role;
            internal Vector3 Position => Target.position;
        }

        // Compare the full transform basis. Matching only three lengths would also accept
        // mirrored parts, skewed parents and a mix of unrelated orientations.
        private static bool SameBasis(Part first,Part other,Quaternion rotation)
        {
            for (int k=0;k<3;k++)
            {
                var a = (Vector3)first.Target.localToWorldMatrix.GetColumn(k);
                var b = (Vector3)other.Target.localToWorldMatrix.GetColumn(k);
                if (a.sqrMagnitude<1e-14f || (rotation*a-b).magnitude>a.magnitude*0.0001f) return false;
            }
            return true;
        }

        private static JObject Pattern(Part[] parts)
        {
            var first=parts[0];
            var offsets=parts.Select(p=>p.Position-first.Position).ToArray();
            var far=offsets.OrderByDescending(x=>x.sqrMagnitude).First();
            float span=far.magnitude;
            if (!float.IsFinite(span) || span<0.0001f) return null;
            float tolerance=Mathf.Max(1e-6f,span*0.0001f);
            bool parallel=parts.All(p=>SameBasis(first,p,Quaternion.identity));
            var axis=far.normalized;
            if (parallel && offsets.All(x=>Vector3.Cross(x,axis).magnitude<=tolerance))
            {
                var ordered=parts.OrderBy(p=>Vector3.Dot(p.Position-first.Position,axis)).ToArray();
                float step=Vector3.Distance(ordered[0].Position,ordered.Last().Position)/(parts.Length-1);
                if (step<=tolerance) return null;
                for (int i=1;i<ordered.Length;i++)
                    if ((ordered[i].Position-ordered[0].Position-i*step*axis).magnitude>tolerance) return null;
                return new JObject { ["kind"]="linear", ["axis"]=UnityMeshRegions.Vec(axis), ["spacing"]=step,
                    ["members"]=new JArray(ordered.Select(p=>p.Id)) };
            }

            // A full circular array has its centroid at the axis and occupies every angular slot exactly once.
            var center=first.Position+offsets.Aggregate(Vector3.zero,(sum,p)=>sum+p)/parts.Length;
            var start=first.Position-center;
            float radius=start.magnitude;
            if (radius<=tolerance) return null;
            var radial=start/radius;
            axis=parts.Select(p=>Vector3.Cross(radial,(p.Position-center)/radius))
                .OrderByDescending(v=>v.sqrMagnitude).First().normalized;
            if (axis.sqrMagnitude<0.99f) return null;
            float degrees=360f/parts.Length;
            var slots=new string[parts.Length];
            foreach (var p in parts)
            {
                var offset=p.Position-center;
                float angle=Mathf.Atan2(Vector3.Dot(Vector3.Cross(radial,offset),axis),Vector3.Dot(radial,offset))*Mathf.Rad2Deg;
                int slot=(Mathf.RoundToInt(angle/degrees)+parts.Length)%parts.Length;
                var turn=Quaternion.AngleAxis(slot*degrees,axis);
                if (slots[slot]!=null || (turn*start-offset).magnitude>tolerance ||
                    (!parallel && !SameBasis(first,p,turn))) return null;
                slots[slot]=p.Id;
            }
            return new JObject { ["kind"]="circular", ["center"]=UnityMeshRegions.Vec(center), ["radius"]=radius,
                ["axis"]=UnityMeshRegions.Vec(axis), ["stepDegrees"]=degrees, ["members"]=new JArray(slots),
                ["orientation"]=parallel?"parallel":"rotating" };
        }

        private static IEnumerable<string> Fields(string recipe)
        {
            if (string.IsNullOrEmpty(recipe)) yield break;
            var geometry=JObject.Parse(recipe);
            string type=(string)geometry["type"];
            if (type=="lowpoly/lathe-profile" && geometry["profile"] is JArray rings)
            {
                for (int i=0;i<rings.Count;i++)
                    if ((float)rings[i]["x"]>0) yield return "@/profile/"+i+"/x";
            }
            else if (geometry["parameters"] is JObject parameters && parameters.Count>0)
            {
                var catalog=UnityGeometryEdit.Capability(type).Parameters;
                foreach (var p in parameters.Properties().OrderBy(p=>p.Name,StringComparer.Ordinal))
                    if (catalog.Any(c=>c.Name==p.Name && !c.WholeNumber)) yield return p.Name;
            }
        }

        public static JObject Inspect(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            var model=root.GetComponent<UnityShapeModel>();
            var bindings=model?.EnumerateBindings().ToDictionary(p=>p.Key,p=>p.Value);
            var metadata=model?.EnumerateSemantics().ToDictionary(p=>p.Key,p=>p.Value);
            var links=model==null ? new JArray() : (JArray)UnityParameterGraph.Read(root)["links"];
            int original=links.Count;
            var occupied=links.SelectMany(l=>new[]{(string)l["from"],(string)l["to"]}
                .Concat((l["terms"] as JObject)?.Properties().Select(t=>t.Name) ?? Enumerable.Empty<string>())).ToHashSet();
            var groups=new JArray();
            var parts=new List<Part>();
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
            {
                var t=filter.transform;
                var mesh=filter.sharedMesh;
                if (mesh==null || mesh.blendShapeCount!=0 || t.GetComponent<MeshRenderer>()?.enabled!=true) continue;
                string id=bindings!=null && bindings.TryGetValue(t,out var key) ? key : "unity:"+t.GetInstanceID();
                var meta=metadata!=null && metadata.TryGetValue(t,out var m) ? m : null;
                if (!string.IsNullOrEmpty(meta?.Geometry) && meta.SourceId!=id) continue;
                parts.Add(new Part { Id=id, Target=t, Mesh=mesh, Recipe=meta?.Geometry, Role=meta?.RoleOverride ?? meta?.ColorRole });
                if (parts.Count>512) throw new ArgumentException("Select at most 512 static parts.");
            }
            // Native copies without a recipe need the same mesh asset. Procedural copies can have
            // independent buffers, but their authored inputs and local vertices must agree.
            foreach (var group in parts.OrderBy(p=>p.Id,StringComparer.Ordinal)
                .GroupBy(p=>(p.Recipe,p.Role,asset:string.IsNullOrEmpty(p.Recipe)?p.Mesh:null)))
            {
                var members=group.ToArray();
                if (members.Length<3) continue;
                var lead=members[0];
                var pattern=Pattern(members);
                if (pattern==null) continue;
                var distinct=members.Select(p=>p.Mesh).Distinct().ToArray();
                if (distinct.Length>1)
                {
                    if (distinct.Any(m=>!m.isReadable) || distinct.Sum(m=>(long)m.vertexCount)>1000000) continue;
                    var points=lead.Mesh.vertices;
                    if (distinct.Skip(1).Any(m=>!points.SequenceEqual(m.vertices))) continue;
                }
                var fields=Fields(lead.Recipe).Where(f=>!members.Any(p=>occupied.Contains(p.Id+"/"+f))).ToArray();
                int count=fields.Length*(members.Length-1);
                pattern["driver"]=lead.Id;
                pattern["role"]=lead.Role;
                pattern["fields"]=new JArray(fields);
                pattern["proposed"]=0;
                if (links.Count+count>256 || members.Length>64)
                    pattern["reason"]="Narrow selection to fit the parameter graph budget.";
                else
                {
                    foreach (string field in fields)
                    foreach (var other in members.Skip(1))
                        links.Add(new JObject { ["from"]=lead.Id+"/"+field, ["to"]=other.Id+"/"+field });
                    pattern["proposed"]=count;
                }
                groups.Add(pattern);
            }
            if (links.Count>original)
            {
                var expanded=UnityParameterGraph.Expand(model,links,new JArray(),true);
                if (expanded.Count>64) throw new ArgumentException("Narrow selection to at most 64 driven parts.");
            }
            return new JObject { ["groups"]=groups, ["proposed"]=links.Count-original, ["graph"]=new JObject { ["links"]=links } };
        }
    }
}
