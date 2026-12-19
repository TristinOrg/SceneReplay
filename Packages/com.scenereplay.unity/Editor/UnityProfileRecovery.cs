using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    internal static class UnityProfileRecovery
    {
        // A prism has two matching planar cap boundaries and one quad strip per boundary edge.
        internal static ShapeNode Extrusion(UnityMeshRegions scan, Part part)
        {
            if (part.Faces.Count > 8192) return null;
            var points = scan.Points;
            var center = part.Box.center;
            float eps = part.Box.size.magnitude * 1e-5f;
            var axes = new List<Vector3>();
            foreach (var f in part.Faces)
            {
                var n = Vector3.Cross(points[f.b]-points[f.a],points[f.c]-points[f.a]);
                n /= n.magnitude;
                if (axes.All(v => Mathf.Abs(Vector3.Dot(n,v)) < 0.99999f)) axes.Add(n);
                if (axes.Count == 32) break;
            }
            foreach (var axis in axes)
            {
                var up = Mathf.Abs(axis.y) < 0.99f ? Vector3.up : Vector3.forward;
                var rotation = Quaternion.LookRotation(axis, up);
                var inverse = Quaternion.Inverse(rotation);
                var local = part.Vertices.ToDictionary(i => i,i => inverse*(points[i]-center));
                float lo = local.Values.Min(p => p.z), hi = local.Values.Max(p => p.z);
                if (hi-lo <= 4*eps || local.Values.Any(p => Mathf.Min(hi-p.z,p.z-lo) > eps)) continue;
                var edges = new Dictionary<Vector3,Vector3>();
                var opposite = new HashSet<Vector3>();
                bool valid = true;
                int sides = 0;
                foreach (var f in part.Faces)
                {
                    int[] face = { f.a, f.b, f.c };
                    bool Low(int i) => local[i].z-lo <= eps;
                    int count = face.Count(Low);
                    if (count == 0 || count == 3) continue;
                    sides++;
                    int j = Array.FindIndex(face,i => Low(i) == (count == 1));
                    int a = face[(j+1)%3], b = face[(j+2)%3], c = face[j];
                    Vector2 q = local[c];
                    if (Mathf.Min(Vector2.Distance(q,local[a]),Vector2.Distance(q,local[b])) > eps)
                    { valid = false; break; }
                    if (count == 2) valid &= edges.TryAdd(points[a],points[b]);
                    else opposite.Add(points[a]);
                }
                if (!valid || edges.Count < 3 || edges.Count > 128 || sides != edges.Count*2 ||
                    opposite.Count != edges.Count) continue;
                var start = edges.Keys.First();
                var v = start;
                var ring = new List<Vector2>();
                do
                {
                    var p = (Vector2)(inverse*(v-center));
                    if (!edges.Remove(v,out v) || !opposite.Any(o => Vector2.Distance(inverse*(o-center),p) <= eps))
                    { valid = false; break; }
                    ring.Add(p);
                } while (!v.Equals(start));
                if (!valid || edges.Count != 0) continue;
                var node = new ShapeNode(part.Id,part.Role,"lowpoly/extruded-profile");
                var offset = center + axis*((lo+hi)/2);
                node.Transform.Position = new(offset.x,offset.y,offset.z);
                var e = rotation.eulerAngles;
                node.Transform.EulerAngles = new(e.x,e.y,e.z);
                node.Parameters["profileDepth"] = hi-lo;
                foreach (var p in ring) node.Profile.Add(new(p.x,p.y));
                return node;
            }
            return null;
        }
    }
}
