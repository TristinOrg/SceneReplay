using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Generate independent mesh variants from a local surface or planar cut.</summary>
    public static class UnitySurfaceTools
    {
        public static JObject Run(GameObject root,string json)
        {
            var request = JObject.Parse(json);
            string op = (string)request["operation"];
            if (op is not ("cut" or "extrude" or "bevel" or "subdivide")) throw new ArgumentException("Unknown operation.");
            var scan = new UnityMeshRegions(root,(string)request["focus"],true);
            var points = new List<Vector3>();
            var indices = new List<int>();
            void Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                if (points.Count >= 600000 || !float.IsFinite((a+b+c).sqrMagnitude) ||
                    Vector3.Cross(b-a,c-a).sqrMagnitude == 0) throw new ArgumentException("Invalid or oversized result.");
                int i = points.Count;
                points.Add(a); points.Add(b); points.Add(c);
                indices.Add(i); indices.Add(i+1); indices.Add(i+2);
            }
            var v = scan.Points;
            if (op == "cut")
            {
                int axis = "xyz".IndexOf((string)request["axis"] ?? "",StringComparison.Ordinal);
                if (axis < 0 || ((string)request["axis"])?.Length != 1 || request["at"] == null)
                    throw new ArgumentException("Choose x, y or z and a cut coordinate.");
                float at = (float)request["at"];
                if (!float.IsFinite(at)) throw new ArgumentException("Invalid plane.");
                var boundary = new Dictionary<Vector3,Vector3>();
                foreach (var face in scan.Parts.SelectMany(p => p.Faces))
                {
                    var loop = new List<Vector3>();
                    var corners = new[] { v[face.a],v[face.b],v[face.c] };
                    Vector3 entering = default, leaving = default;
                    int cuts = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        var a = corners[k]; var b = corners[(k+1)%3];
                        if (a[axis] == at) throw new ArgumentException("Offset the cut away from existing vertices.");
                        bool inside = a[axis] < at;
                        if (inside) loop.Add(a);
                        if (inside == (b[axis] < at)) continue;
                        if (!inside) (a,b) = (b,a);
                        var q = a+(b-a)*((at-a[axis])/(b[axis]-a[axis]));
                        q[axis] = at;
                        loop.Add(q);
                        if (inside) leaving = q; else entering = q;
                        cuts++;
                    }
                    if (cuts == 2) boundary.Add(entering,leaving);
                    for (int i = 2; i < loop.Count; i++) Triangle(loop[0],loop[i-1],loop[i]);
                }
                if (boundary.Count < 3) throw new ArgumentException("No cut loop.");
                var center = boundary.Keys.Aggregate(Vector3.zero,(sum,p) => sum+p)/boundary.Count;
                var start = boundary.Keys.First();
                var next = start;
                int sign = 0;
                do
                {
                    var a = next;
                    if (!boundary.Remove(a,out next)) throw new ArgumentException("Open cut.");
                    float normal = Vector3.Cross(a-center,next-center)[axis];
                    if (normal == 0 || sign*normal < 0) throw new ArgumentException("Cut needs a star-shaped cap.");
                    sign = Math.Sign(normal);
                    Triangle(center,a,next);
                } while (!next.Equals(start));
                if (boundary.Count != 0) throw new ArgumentException("Cut requires one loop.");
            }
            else
            {
                var selected = scan.Parts.SingleOrDefault(p => p.Id == (string)request["surface"]) ??
                    throw new ArgumentException("Supply a surface ID.");
                var boundary = new HashSet<(Vector3 a,Vector3 b)>();
                void Side(Vector3 a,Vector3 b)
                {
                    if (!boundary.Remove((b,a))) boundary.Add((a,b));
                }
                var face = selected.Faces[0];
                var normal = Vector3.Cross(v[face.b]-v[face.a],v[face.c]-v[face.a]);
                normal /= normal.magnitude;
                float distance = (float?)request["distance"] ?? 0;
                float inset = op == "bevel" ? (float?)request["inset"] ?? 0.1f : 0;
                if (op != "subdivide" && (!(distance > 0) || !float.IsFinite(distance) ||
                    !float.IsFinite(inset) || inset < 0 || inset >= 1)) throw new ArgumentException("Invalid distance or inset.");
                var pivot = selected.Box.center;
                Vector3 End(Vector3 p) => pivot+(p-pivot)*(1-inset)+normal*distance;
                foreach (var part in scan.Parts)
                foreach (var f in part.Faces)
                {
                    var a = v[f.a]; var b = v[f.b]; var c = v[f.c];
                    if (part != selected) Triangle(a,b,c);
                    else if (op == "subdivide")
                    {
                        var q = (a+b+c)/3;
                        Triangle(a,b,q); Triangle(b,c,q); Triangle(c,a,q);
                    }
                    else
                    {
                        if (Mathf.Abs(Vector3.Dot(a-v[face.a],normal)) > 1e-5f ||
                            Mathf.Abs(Vector3.Dot(b-v[face.a],normal)) > 1e-5f ||
                            Mathf.Abs(Vector3.Dot(c-v[face.a],normal)) > 1e-5f)
                            throw new ArgumentException("Choose a planar patch.");
                        Side(a,b); Side(b,c); Side(c,a);
                        Triangle(End(a),End(b),End(c));
                    }
                }
                foreach (var edge in boundary)
                {
                    Triangle(edge.a,edge.b,End(edge.b));
                    Triangle(edge.a,End(edge.b),End(edge.a));
                }
            }
            UnitySolidBoolean.Create(scan,op,points,indices);
            return new JObject { ["operation"] = op, ["triangles"] = indices.Count/3 };
        }
    }
}
