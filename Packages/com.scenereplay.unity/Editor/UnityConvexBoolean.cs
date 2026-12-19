using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    // Clip each boundary by the other solid's half spaces. Difference reverses the inner wall.
    internal static class UnityConvexBoolean
    {
        internal static JObject Run(UnityMeshRegions scan,Part left,Part right,string op)
        {
            var v = scan.Points;
            float eps = Mathf.Max(left.Box.size.magnitude,right.Box.size.magnitude)*1e-6f;
            List<Plane> Planes(Part part)
            {
                if (part.Faces.Count > 1024) throw new ArgumentException("Precision limit: 1024 faces per operand.");
                var edges = new HashSet<(Vector3,Vector3)>();
                var planes = new List<Plane>();
                foreach (var f in part.Faces)
                {
                    var a = v[f.a]; var b = v[f.b]; var c = v[f.c];
                    if (!edges.Add((a,b)) || !edges.Add((b,c)) || !edges.Add((c,a)))
                        throw new ArgumentException("Non-manifold operand.");
                    var normal = Vector3.Cross(b-a,c-a);
                    var p = new Plane(normal/normal.magnitude,a);
                    if (part.Vertices.Any(i => p.GetDistanceToPoint(v[i]) > eps))
                        throw new ArgumentException("Precision mode requires outward-facing convex operands.");
                    if (!planes.Any(q => Vector3.Dot(p.normal,q.normal)>0.9999999f && Mathf.Abs(q.GetDistanceToPoint(a)) < eps))
                        planes.Add(p);
                }
                if (edges.Any(e => !edges.Contains((e.Item2,e.Item1)))) throw new ArgumentException("Open operand.");
                return planes;
            }
            var output = new List<List<Vector3>>();
            void Clip(Part part,List<Plane> planes,bool second)
            {
                bool keepInside = op == "intersection" || (op == "difference" && second);
                foreach (var f in part.Faces)
                {
                    var poly = new List<Vector3> { v[f.a],v[f.b],v[f.c] };
                    var normal = Vector3.Cross(poly[1]-poly[0],poly[2]-poly[0]);
                    bool? coplanar = null;
                    foreach (var plane in planes)
                    {
                        if (poly.Count < 3) break;
                        var inside = new List<Vector3>();
                        var outside = new List<Vector3>();
                        bool flat = true;
                        for (int i=0;i<poly.Count;i++)
                        {
                            var a = poly[i]; var b = poly[(i+1)%poly.Count];
                            float x = plane.GetDistanceToPoint(a), y = plane.GetDistanceToPoint(b);
                            if (Mathf.Abs(x) > eps) flat = false;
                            if (x <= eps) inside.Add(a);
                            if (x >= -eps) outside.Add(a);
                            if ((x > eps && y < -eps) || (x < -eps && y > eps))
                            {
                                var p = a+(b-a)*(x/(x-y));
                                inside.Add(p); outside.Add(p);
                            }
                        }
                        if (flat) { coplanar = Vector3.Dot(normal,plane.normal)>0; continue; }
                        if (!keepInside && outside.Count >= 3) output.Add(outside);
                        poly = inside;
                    }
                    bool keep = coplanar.HasValue ? !second && (op == "difference" ? !coplanar.Value : coplanar.Value) : keepInside;
                    if (keep && poly.Count >= 3)
                    {
                        if (op == "difference" && second) poly.Reverse();
                        output.Add(poly);
                    }
                }
            }
            Clip(left,Planes(right),false);
            Clip(right,Planes(left),true);
            // Insert all collinear cut points on both incident polygons before triangulation.
            if (output.Sum(p => p.Count) > 9000) throw new ArgumentException("Too many cut fragments.");
            var unique = new List<Vector3>();
            Vector3 Weld(Vector3 p)
            {
                foreach (var q in unique) if ((p-q).sqrMagnitude < eps*eps) return q;
                unique.Add(p);
                return p;
            }
            var loops = output.Select(p => p.Select(Weld).Distinct().ToArray()).Where(p => p.Length>=3).ToArray();
            var points = new List<Vector3>();
            var indices = new List<int>();
            var boundary = new HashSet<(Vector3,Vector3)>();
            double volume = 0;
            foreach (var loop in loops)
            {
                var center = loop.Aggregate(Vector3.zero,(a,b) => a+b)/loop.Length;
                for (int i=0;i<loop.Length;i++)
                {
                    var a = loop[i]; var b = loop[(i+1)%loop.Length];
                    var d = b-a;
                    var cuts = unique.Where(p => Vector3.Dot(p-a,d)>0 && Vector3.Dot(p-b,d)<0 &&
                        Vector3.Cross(p-a,d).sqrMagnitude < eps*eps*d.sqrMagnitude)
                        .OrderBy(p => Vector3.Dot(p-a,d)).Append(b);
                    var start = a;
                    foreach (var end in cuts)
                    {
                        if (!boundary.Add((start,end))) throw new ArgumentException("Ambiguous cut boundary.");
                        volume += Vector3.Dot(center-left.Box.center,Vector3.Cross(start-left.Box.center,end-left.Box.center))/6.0;
                        int index = points.Count;
                        points.Add(center); points.Add(start); points.Add(end);
                        indices.Add(index); indices.Add(index+1); indices.Add(index+2);
                        start = end;
                    }
                }
            }
            if (volume <= 0 || boundary.Any(e => !boundary.Contains((e.Item2,e.Item1))))
                throw new ArgumentException("Empty or unsealed precision result.");
            UnitySolidBoolean.Create(scan,op,points,indices);
            return new JObject { ["mode"]="precision", ["volume"]=volume, ["triangles"]=indices.Count/3 };
        }
    }
}
