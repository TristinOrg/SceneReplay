using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover and edit two-sided features of a straight, closed extrusion in mesh-local units.</summary>
    public static class UnityMechanicalFeature
    {
        private sealed class Feature
        {
            internal string Id, Kind;
            internal Part Region;
            internal Vector3 Axis, Center, Pivot;
            internal float Value;
            internal int[] Indices;
            internal JObject Report() => new()
            {
                ["id"]=Id, ["region"]=Region.Id, ["kind"]=Kind, ["vertices"]=Indices.Length,
                ["parameter"]=Kind=="chamfer" ? "width" : "radius", ["value"]=Value,
                ["center"]=UnityMeshRegions.Vec(Center), ["axis"]=UnityMeshRegions.Vec(Axis),
                ["anchor"]=UnityMeshRegions.Vec(Pivot)
            };
        }

        public static JObject Inspect(GameObject root,string json) => Evaluate(root,json,false);
        public static JObject Preview(GameObject root,string json) => Evaluate(root,json,true);

        private static JObject Evaluate(GameObject root,string json,bool edit)
        {
            if (edit) UnityEditPreview.Clear();
            var doc = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (doc.Properties().Any(p => p.Name is not ("region" or "focus") && (!edit || p.Name is not ("id" or "value"))))
                throw new ArgumentException("Use focus and region, plus id and value for edits.");
            UnityModelEdit.RequireScene(root);
            if (doc["focus"] == null && root.GetComponentsInChildren<MeshFilter>(true).Length != 1)
                throw new ArgumentException("Select one mesh or specify focus.");
            var scan = new UnityMeshRegions(root,(string)doc["focus"]);
            var target = scan.Filter.transform;
            var model = target.GetComponentInParent<UnityShapeModel>(true);
            if (model != null && !model.IsImported &&
                (!model.IsHybrid || !model.TryGetNodeId(target,out var id) || !id.EndsWith(".raw",StringComparison.Ordinal) ||
                 model.EnumerateSemantics().FirstOrDefault(p => p.Key==target).Value?.ShapeType != ShapeTypes.Group))
                throw new ArgumentException("Choose a native mesh or a retained hybrid region.");
            string region = (string)doc["region"];
            var chosen = scan.Parts.Where(p => region==null || p.Id==region).ToArray();
            if (chosen.Length==0) throw new ArgumentException("Unknown region.");
            var features = chosen.SelectMany(p => Recover(p,scan.Points)).ToArray();
            if (!edit) return new JObject { ["total"]=features.Length, ["basis"]="meshLocal",
                ["features"]=new JArray(features.Select(f => f.Report())) };

            var feature = features.SingleOrDefault(f => f.Id==(string)doc["id"]) ??
                throw new ArgumentException("Inspect the mesh and select a recognized feature ID.");
            if (doc["value"]?.Type is not (JTokenType.Integer or JTokenType.Float))
                throw new ArgumentException("Supply a positive absolute feature size.");
            float value = (float)doc["value"];
            float factor = value/feature.Value;
            if (!float.IsFinite(factor) || factor<=0 || Mathf.Approximately(factor,1))
                throw new ArgumentException("Supply a different positive finite size.");
            var next = (Vector3[])scan.Points.Clone();
            var affected = feature.Indices.ToHashSet();
            if (scan.Parts.Any(p => p!=feature.Region && p.Vertices.Any(affected.Contains)))
                throw new ArgumentException("Split shared vertex indices first.");
            foreach (int i in feature.Indices)
            {
                var radial = Vector3.ProjectOnPlane(scan.Points[i]-feature.Pivot,feature.Axis);
                next[i] += radial*(factor-1);
                if (!float.IsFinite(next[i].sqrMagnitude)) throw new ArgumentException("Invalid dimensions.");
            }
            // A new measurement must explain exactly the same surface, including all UV copies.
            if (!Recover(feature.Region,next).Any(f => f.Kind==feature.Kind && affected.SetEquals(f.Indices) &&
                Mathf.Abs(f.Value-value) < value*0.001f))
                throw new ArgumentException("The requested size would lose the feature or intersect another contour.");
            var plan = UnityRegionEdit.Stage(root,scan,next);
            plan["feature"] = feature.Report();
            plan["value"] = value;
            return plan;
        }

        private static List<Feature> Recover(Part part,Vector3[] points)
        {
            var result = new List<Feature>();
            if (part.Faces.Count < 12 || part.Faces.Count > 16384) return result;
            float eps = part.Box.size.magnitude*1e-5f;
            var welded = new Dictionary<Vector3,int>();
            foreach (int i in part.Vertices) welded.TryAdd(points[i],i);
            var edges = new Dictionary<(int,int),(int count,int balance)>();
            void Edge(int a,int b)
            {
                var key = a<b ? (a,b) : (b,a);
                edges.TryGetValue(key,out var current);
                edges[key] = (current.count+1,current.balance+(a<b ? 1 : -1));
            }
            var normals = new List<Vector3>();
            foreach (var f in part.Faces)
            {
                int a=welded[points[f.a]], b=welded[points[f.b]], c=welded[points[f.c]];
                Edge(a,b); Edge(b,c); Edge(c,a);
                var n = Vector3.Cross(points[b]-points[a],points[c]-points[a]);
                if (n.magnitude<=eps*eps) return result;
                normals.Add(n/n.magnitude);
            }
            if (edges.Values.Any(e => e.count!=2 || e.balance!=0)) return result;

            var axes = normals.GroupBy(n => Vector3Int.RoundToInt(n*1000)).OrderByDescending(g => g.Count()).Take(12);
            foreach (var group in axes)
            {
                var axis = group.First();
                var center = part.Box.center;
                float Height(Vector3 p) => Vector3.Dot(p-center,axis);
                float lo = welded.Keys.Min(Height), hi = welded.Keys.Max(Height);
                if (hi-lo <= 4*eps || welded.Keys.Any(p => Mathf.Min(hi-Height(p),Height(p)-lo)>eps)) continue;

                // Directed bottom edges follow the side walls. Every edge must have its
                // reverse on the opposite cap and every endpoint a unique axial partner.
                var lower = new Dictionary<int,int>();
                var upper = new Dictionary<int,int>();
                var pairs = new Dictionary<int,int>();
                bool valid = true;
                int winding = 0;
                foreach (var face in part.Faces)
                {
                    int[] ids = { welded[points[face.a]],welded[points[face.b]],welded[points[face.c]] };
                    bool Low(int i) => Height(points[i])-lo <= eps;
                    int count = ids.Count(Low);
                    if (count==0 || count==3)
                    {
                        var n = Vector3.Cross(points[ids[1]]-points[ids[0]],points[ids[2]]-points[ids[0]]);
                        int sign = Math.Sign(Vector3.Dot(n,axis))*(count==0 ? 1 : -1);
                        if (sign==0 || (winding!=0 && winding!=sign)) { valid=false; break; }
                        winding = sign;
                        continue;
                    }
                    int j = Array.FindIndex(ids,i => Low(i)==(count==1));
                    int a=ids[(j+1)%3], b=ids[(j+2)%3], c=ids[j];
                    if (!(count==2 ? lower : upper).TryAdd(a,b)) { valid=false; break; }
                    bool Aligned(int k) => Vector3.ProjectOnPlane(points[k]-points[c],axis).magnitude <= eps;
                    bool first=Aligned(a);
                    if (first==Aligned(b)) { valid=false; break; }
                    int other=first ? a : b;
                    int bottom=count==2 ? other : c, top=count==2 ? c : other;
                    if (pairs.TryGetValue(bottom,out int old) && top!=old) { valid=false; break; }
                    pairs[bottom] = top;
                }
                if (!valid || winding==0 || lower.Count!=upper.Count || lower.Count!=pairs.Count || lower.Count>1024 ||
                    lower.Any(e => !pairs.TryGetValue(e.Key,out int a) || !pairs.TryGetValue(e.Value,out int b) ||
                        !upper.TryGetValue(b,out int reverse) || reverse!=a)) continue;
                var loops = new List<List<int>>();
                var seen = new HashSet<int>();
                foreach (int start in lower.Keys)
                {
                    if (seen.Contains(start)) continue;
                    int i=start;
                    var loop = new List<int>();
                    while (seen.Add(i))
                    {
                        loop.Add(i);
                        if (!lower.TryGetValue(i,out i)) { valid=false; break; }
                    }
                    if (!valid || i!=start || loop.Count<3) { valid=false; break; }
                    loops.Add(loop);
                }
                if (!valid || !Simple(lower,points,axis,eps)) continue;
                float Area(List<int> ring) => ring.Sum(i => Vector3.Dot(axis,
                    Vector3.Cross(points[i]-center,points[lower[i]]-center)))*winding;
                if (loops.Count(r => Area(r)>0)!=1) continue;
                foreach (var ring in loops)
                {
                    int n = ring.Count;
                    int At(int i) => ring[(i+n)%n];
                    Vector3 P(int i) => points[At(i)];
                    void Add(string kind,int start,int length,float size,Vector3 pivot,Vector3 origin)
                    {
                        var keys = Enumerable.Range(start,length).Select(At).ToHashSet();
                        keys.UnionWith(keys.Select(k => pairs[k]).ToArray());
                        var mid = axis*((hi-lo)*0.5f);
                        result.Add(new Feature { Kind=kind,Region=part,Value=size,Center=origin+mid,
                            Axis=axis,Pivot=pivot+mid,Indices=part.Vertices.Where(i => keys.Contains(welded[points[i]])).ToArray() });
                    }
                    if (Area(ring)<0)
                    {
                        // Reject faceted slots and partial arcs. An inward wall must close a full turn.
                        if (n<8) continue;
                        var a=P(0); var u=P(n/3)-a; var v=P(2*n/3)-a;
                        var cross=Vector3.Cross(u,v);
                        if (cross.magnitude<=eps*eps) continue;
                        var hub=a+(u.sqrMagnitude*Vector3.Cross(v,cross)+v.sqrMagnitude*Vector3.Cross(cross,u))/
                            (2*cross.sqrMagnitude);
                        float radius=(a-hub).magnitude;
                        if (radius>eps && ring.All(i=>Mathf.Abs((points[i]-hub).magnitude-radius)<=eps &&
                            Vector3.Angle(points[i]-hub,points[lower[i]]-hub)<=45.1f))
                            Add("throughHole",0,n,radius,hub,hub);
                        continue;
                    }
                    // Reconstruct a virtual sharp corner from perpendicular straight flanks.
                    // Moving a quarter circle about that corner preserves both tangent contacts.
                    for (int i=0;i<n;i++)
                    for (int span=1;span<=Math.Min(64,n-3);span++)
                    {
                        if (span==2) continue;
                        int j=i+span;
                        var incoming=P(i)-P(i-1); var outgoing=P(j+1)-P(j);
                        var u=incoming.normalized; var v=outgoing.normalized;
                        if (Mathf.Abs(Vector3.Dot(u,v))>0.0002f ||
                            Vector3.Dot(Vector3.Cross(u,v),axis)*winding<0.999f) continue;
                        float size=Vector3.Dot(P(j)-P(i),u);
                        if (size<4*eps || Mathf.Min(incoming.magnitude,outgoing.magnitude)<size*0.5f) continue;
                        var corner=P(i)+u*size;
                        if ((corner-P(j)+v*size).magnitude>eps) continue;
                        if (span==1) Add("chamfer",i,2,size,corner,corner);
                        else
                        {
                            var arcCenter=P(i)+v*size;
                            float previous=0;
                            bool arc=true;
                            for (int k=i+1;k<=j;k++)
                            {
                                var radial=P(k)-arcCenter;
                                float angle=Mathf.Atan2(Vector3.Dot(radial,u),-Vector3.Dot(radial,v))*Mathf.Rad2Deg;
                                if (Mathf.Abs(radial.magnitude-size)>eps || angle<=previous || angle-previous>35f)
                                { arc=false; break; }
                                previous=angle;
                            }
                            if (arc) Add("fillet",i,span+1,size,corner,arcCenter);
                        }
                    }
                }
                // Leave ambiguous overlapping interpretations untouched.
                var repeated=result.SelectMany(f=>f.Indices).GroupBy(i=>i).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
                result.RemoveAll(f=>f.Indices.Any(repeated.Contains));
                for (int i=0;i<result.Count;i++) result[i].Id=part.Id+".f"+i;
                return result;
            }
            return result;
        }

        private static bool Simple(Dictionary<int,int> edges,Vector3[] points,Vector3 axis,float eps)
        {
            // Check the complete projected contour, including clearance between separate holes.
            var lines=edges.ToArray();
            for (int i=0;i<lines.Length;i++)
            {
                var a=points[lines[i].Key]; var b=points[lines[i].Value];
                for (int j=0;j<i;j++)
                {
                    if (lines[i].Key==lines[j].Value || lines[i].Value==lines[j].Key) continue;
                    var c=points[lines[j].Key]; var d=points[lines[j].Value];
                    bool SameSide(Vector3 p,Vector3 q,Vector3 r,Vector3 s)
                    {
                        var n=Vector3.Cross(axis,q-p).normalized;
                        float u=Vector3.Dot(n,r-p), v=Vector3.Dot(n,s-p);
                        return (u>eps && v>eps) || (u< -eps && v< -eps);
                    }
                    if (SameSide(a,b,c,d) || SameSide(c,d,a,b)) continue;
                    // A collinear run can contain disjoint segments.
                    var along=(b-a).normalized;
                    float x=Vector3.Dot(c-a,along), y=Vector3.Dot(d-a,along);
                    if (Mathf.Max(x,y)< -eps || Mathf.Min(x,y)>(b-a).magnitude+eps) continue;
                    return false;
                }
            }
            return true;
        }
    }
}
