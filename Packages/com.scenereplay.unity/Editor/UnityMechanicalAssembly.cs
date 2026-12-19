using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Triangle=SceneReplay.Unity.Editor.UnityMeshContacts.Triangle;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Read-only shaft and bore pairing. Suggested trial strokes still require UnityJointMotion checks.</summary>
    public static class UnityMechanicalAssembly
    {
        private sealed class Rim
        {
            internal Vector3 Center,Axis;
            internal float Radius,Half;
            internal bool Bore;
            internal string Id;
            internal Transform Target;
        }

        // Follow the directed boundary of one triangulated end cap. Holes run opposite
        // to the cap winding. A round bound alone would accept square or filled holes.
        private static List<Rim> Loops(List<(int a,int b,int c)> faces,Vector3[] points,Vector3 axis,float plane,float eps)
        {
            var edges=new HashSet<(int,int)>();
            void Edge(int a,int b)
            {
                if (!edges.Remove((b,a))) edges.Add((a,b));
            }
            double area=0;
            bool On(int i)=>Mathf.Abs(Vector3.Dot(points[i],axis)-plane)<=eps;
            foreach (var (a,b,c) in faces)
            {
                if (!On(a) || !On(b) || !On(c)) continue;
                Edge(a,b); Edge(b,c); Edge(c,a);
                area+=Vector3.Dot(axis,Vector3.Cross(points[b]-points[a],points[c]-points[a]));
            }
            var result=new List<Rim>();
            if (Math.Abs(area)<eps*eps || edges.Count>8192) return result;
            var next=new Dictionary<int,int>();
            foreach (var (a,b) in edges) if (!next.TryAdd(a,b)) return result;
            var visited=new HashSet<int>();
            foreach (var start in next.Keys)
            {
                if (visited.Contains(start)) continue;
                var loop=new List<Vector3>();
                int current=start;
                while (visited.Add(current))
                {
                    loop.Add(points[current]);
                    if (!next.TryGetValue(current,out current)) return new List<Rim>();
                }
                if (current!=start || loop.Count<8) continue;
                var center=loop.Aggregate(Vector3.zero,(sum,p)=>sum+p)/loop.Count;
                float radius=(loop[0]-center).magnitude;
                if (radius<eps*10 || loop.Any(p=>Mathf.Abs((p-center).magnitude-radius)>0.001f*radius)) continue;
                float step=360f/loop.Count;
                float turn=Vector3.SignedAngle(loop[0]-center,loop[1]-center,axis);
                float expected=Mathf.Sign(turn)*step;
                if (loop.Where((p,i)=>Mathf.Abs(Vector3.SignedAngle(p-center,loop[(i+1)%loop.Count]-center,axis)-expected)>0.1f).Any())
                    continue;
                result.Add(new Rim { Center=center, Radius=radius, Bore=turn*area<0 });
                if (result.Count>32) return new List<Rim>();
            }
            return result;
        }

        // Minimum distance to the projected triangle soup, including flat faces and
        // edge interiors. A bore's polygon inradius can be smaller than its nominal radius.
        private static float Clearance(IEnumerable<Vector3> points,List<(int a,int b,int c)> faces,Vector3 center,Vector3 axis)
        {
            var planar=points.Select(p=>Vector3.ProjectOnPlane(p-center,axis)).ToArray();
            float min=float.MaxValue;
            float Edge(Vector3 a,Vector3 b)
            {
                var d=b-a;
                float t=d.sqrMagnitude==0 ? 0 : Mathf.Clamp01(-Vector3.Dot(a,d)/d.sqrMagnitude);
                min=Mathf.Min(min,(a+t*d).sqrMagnitude);
                return Vector3.Dot(axis,Vector3.Cross(a,b));
            }
            foreach (var (i,j,k) in faces)
            {
                float a=Edge(planar[i],planar[j]), b=Edge(planar[j],planar[k]), c=Edge(planar[k],planar[i]);
                if ((a>0 && b>0 && c>0) || (a<0 && b<0 && c<0)) return 0;
            }
            return Mathf.Sqrt(min);
        }

        private static IEnumerable<Rim> Measure(Triangle[] triangles,Transform t,string id)
        {
            var bounds=triangles[0].Box;
            foreach (var f in triangles) bounds.Encapsulate(f.Box);
            float eps=bounds.size.magnitude*1e-5f;
            if (!float.IsFinite(eps) || eps<1e-10f) yield break;
            var indices=new Dictionary<Vector3Int,int>();
            var vertices=new List<Vector3>();
            int Weld(Vector3 p)
            {
                var key=Vector3Int.RoundToInt((p-bounds.center)/eps);
                if (!indices.TryGetValue(key,out int index))
                {
                    indices.Add(key,index=vertices.Count);
                    vertices.Add(p-bounds.center);
                }
                return index;
            }
            var directed=new HashSet<(int,int)>();
            var faces=new List<(int,int,int)>();
            foreach (var f in triangles)
            {
                int a=Weld(f.A), b=Weld(f.B), c=Weld(f.C);
                if (a==b || b==c || c==a || !directed.Add((a,b)) || !directed.Add((b,c)) || !directed.Add((c,a)))
                    yield break;
                faces.Add((a,b,c));
            }
            if (directed.Any(e=>!directed.Contains((e.Item2,e.Item1)))) yield break;
            var points=vertices.ToArray();
            var normals=triangles.Select(f=>f.Normal/f.Normal.magnitude)
                .GroupBy(n=>Vector3Int.RoundToInt(n*1000)).Where(g=>g.Count()>=6)
                .OrderByDescending(g=>g.Count()).Take(8);
            var used=new List<Vector3>();
            foreach (var group in normals)
            {
                // Average coplanar normals to reduce error from very thin cap triangles.
                var axis=group.Aggregate(Vector3.zero,(sum,p)=>sum+p).normalized;
                if (used.Any(n=>Mathf.Abs(Vector3.Dot(n,axis))>0.999999f)) continue;
                used.Add(axis);
                float low=points.Min(p=>Vector3.Dot(p,axis)), high=points.Max(p=>Vector3.Dot(p,axis));
                var bottom=Loops(faces,points,axis,low,eps);
                var top=Loops(faces,points,axis,high,eps);
                foreach (var rim in bottom)
                {
                    var end=top.Where(r=>r.Bore==rim.Bore && Mathf.Abs(r.Radius-rim.Radius)<eps &&
                        Vector3.ProjectOnPlane(r.Center-rim.Center,axis).magnitude<eps).ToArray();
                    if (end.Length!=1) continue;
                    var center=(end[0].Center+rim.Center)*0.5f;
                    if (rim.Bore)
                    {
                        float clear=Clearance(points,faces,center,axis);
                        if (clear<0.9f*rim.Radius) continue;
                        rim.Radius=clear;
                    }
                    else if (points.Any(p=>Vector3.ProjectOnPlane(p-center,axis).magnitude>rim.Radius+eps)) continue;
                    rim.Center=bounds.center+center;
                    rim.Axis=axis;
                    rim.Half=(high-low)*0.5f;
                    rim.Target=t;
                    rim.Id=id;
                    yield return rim;
                }
            }
        }

        private static JObject Pair(Rim moving,Rim reference)
        {
            if (moving.Bore || moving.Target.IsChildOf(reference.Target) || reference.Target.IsChildOf(moving.Target) ||
                moving.Target.parent==null || moving.Target.GetComponentsInChildren<MeshRenderer>().Length!=1 ||
                Mathf.Abs(Vector3.Dot(reference.Axis,moving.Axis))<0.999999f) return null;
            var delta=moving.Center-reference.Center;
            float separation=Vector3.ProjectOnPlane(delta,reference.Axis).magnitude;
            float tolerance=moving.Radius*0.001f;
            if (separation>tolerance) return null;
            float distance=Vector3.Dot(delta,reference.Axis);
            float overlap=Mathf.Min(reference.Half,distance+moving.Half)-Mathf.Max(-reference.Half,distance-moving.Half);
            float clear=reference.Radius-moving.Radius-separation-
                Vector3.Cross(moving.Axis,reference.Axis).magnitude*moving.Half;
            if (reference.Bore)
            {
                if (clear<=tolerance || clear>0.2f*moving.Radius || overlap<=tolerance) return null;
            }
            else if (Mathf.Abs(overlap)>tolerance || Mathf.Abs(moving.Radius-reference.Radius)>tolerance) return null;

            var axis=UnityMeshRegions.Vec(reference.Target.InverseTransformDirection(reference.Axis));
            var pivot=UnityMeshRegions.Vec(reference.Target.InverseTransformPoint(reference.Center));
            var trials=new JArray();
            JObject Trial(string kind,float bound)=>new JObject { ["moving"]=moving.Id, ["reference"]=reference.Id,
                ["kind"]=kind, ["axis"]=axis, ["pivot"]=pivot, ["min"]=-bound, ["max"]=bound, ["value"]=bound*0.5f };
            var frame=moving.Target.parent.localToWorldMatrix;
            var scale=frame.lossyScale;
            if (scale.x>0 && Mathf.Abs(scale.x-scale.y)<1e-5f*scale.x && Mathf.Abs(scale.x-scale.z)<1e-5f*scale.x &&
                Enumerable.Range(0,3).All(i=>Mathf.Abs(Vector3.Dot(frame.GetColumn(i).normalized,
                    frame.GetColumn((i+1)%3).normalized))<=1e-5f))
                trials.Add(Trial("hinge",5));
            // A small symmetric probe retains at least 90% of the measured axial engagement.
            if (reference.Bore) trials.Add(Trial("slider",Mathf.Min(0.1f,overlap*0.1f)));
            return new JObject { ["kind"]="coaxial", ["moving"]=moving.Id, ["reference"]=reference.Id,
                ["evidence"]=reference.Bore?"paired circular rims and unobstructed axial bore":"aligned matching circular end faces",
                ["axis"]=axis, ["pivot"]=pivot, ["radius"]=moving.Radius, ["axisOffset"]=separation,
                ["overlap"]=overlap, ["clearance"]=reference.Bore ? clear : (float?)null, ["joints"]=trials };
        }

        public static JObject Inspect(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            if (root.GetComponentInChildren<SkinnedMeshRenderer>()!=null) throw new ArgumentException("Select a static assembly.");
            var bindings=root.GetComponent<UnityShapeModel>()?.EnumerateBindings().ToDictionary(p=>p.Key,p=>p.Value);
            var parts=new List<Rim>();
            int remaining=200000;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>().Where(r=>r.enabled))
            {
                var t=renderer.transform;
                string id=bindings!=null && bindings.TryGetValue(t,out var stable) ? stable : "unity:"+t.GetInstanceID();
                var faces=UnityMeshContacts.Read(renderer,ref remaining);
                if (faces.Length>0 && faces.Length<=16384) parts.AddRange(Measure(faces,t,id));
                if (parts.Count>256) throw new ArgumentException("Narrow selection to at most 256 cylindrical features.");
            }
            var constraints=new JArray();
            foreach (var a in parts.Where(p=>!p.Bore))
            foreach (var b in parts.Where(p=>p.Bore || string.CompareOrdinal(a.Id,p.Id)<0))
            {
                var match=Pair(a,b);
                if (match==null) continue;
                constraints.Add(match);
                if (constraints.Count>128) throw new ArgumentException("Too many mating pairs. Narrow the assembly.");
            }
            return new JObject { ["constraints"]=constraints, ["features"]=parts.Count,
                ["basis"]="reference-local axis and pivot, world distances, degrees",
                ["warning"]="Geometric hypotheses only. Limits are conservative trial strokes. Confirm mechanical freedom and preview collisions before applying." };
        }
    }
}
