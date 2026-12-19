using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    internal static class UnitySweepRecovery
    {
        // Walk successive welded edge neighborhoods from a planar cap. Reject branches and changing sections.
        internal static ShapeNode Recover(UnityMeshRegions scan,Part part)
        {
            if (part.Faces.Count < 32 || part.Faces.Count > 8192) return null;
            var neighbors = new Dictionary<Vector3,HashSet<Vector3>>();
            var caps = new Dictionary<(Vector3Int,int),HashSet<Vector3>>();
            float eps = part.Box.size.magnitude*0.0001f;
            void Link(Vector3 a,Vector3 b)
            {
                if (!neighbors.TryGetValue(a,out var set)) neighbors[a] = set = new HashSet<Vector3>();
                set.Add(b);
            }
            foreach (var f in part.Faces)
            {
                var a = scan.Points[f.a]; var b = scan.Points[f.b]; var c = scan.Points[f.c];
                Link(a,b); Link(b,c); Link(c,a); Link(b,a); Link(c,b); Link(a,c);
                var n = Vector3.Cross(b-a,c-a);
                n /= n.magnitude;
                var key = (Vector3Int.RoundToInt(n*1000),Mathf.RoundToInt(Vector3.Dot(a-part.Box.center,n)/eps));
                if (!caps.TryGetValue(key,out var cap)) caps[key] = cap = new HashSet<Vector3>();
                cap.Add(a); cap.Add(b); cap.Add(c);
            }
            foreach (var cap in caps.Values.Where(c => c.Count >= 6 && c.Count <= 64).OrderByDescending(c => c.Count).Take(8))
            {
                var current = cap;
                var seen = new HashSet<Vector3>();
                var rings = new List<HashSet<Vector3>>();
                var centers = new List<Vector3>();
                while (current.Count == cap.Count && centers.Count < 128)
                {
                    var center = current.Aggregate(Vector3.zero,(sum,p) => sum+p)/current.Count;
                    float radius = (cap.First()-(centers.Count == 0 ? center : centers[0])).magnitude;
                    if (current.Any(p => Mathf.Abs((p-center).magnitude-radius)>eps)) break;
                    centers.Add(center);
                    rings.Add(current);
                    seen.UnionWith(current);
                    current = current.SelectMany(p => neighbors[p]).Where(p => !seen.Contains(p)).ToHashSet();
                }
                if (centers.Count < 3 || seen.Count != neighbors.Count) continue;
                var node = new ShapeNode(part.Id,part.Role,"lowpoly/profile-sweep");
                var t = (centers[1]-centers[0]).normalized;
                var normal = Vector3.Cross(t,Mathf.Abs(t.y)<0.95f ? Vector3.up : Vector3.right).normalized;
                var binormal = Vector3.Cross(t,normal);
                var outline = cap.Select(p => new Vector2(Vector3.Dot(p-centers[0],normal),Vector3.Dot(p-centers[0],binormal)))
                    .OrderBy(p => Mathf.Atan2(p.y,p.x)).ToArray();
                foreach (var p in outline) node.Profile.Add(new(p.x,p.y));
                bool valid = true;
                for (int i=0;i<centers.Count;i++)
                {
                    var d = centers[Math.Min(i+1,centers.Count-1)]-centers[Math.Max(i-1,0)];
                    if (d.sqrMagnitude < 1e-6f) { valid = false; break; }
                    var next = d.normalized;
                    normal = Quaternion.FromToRotation(t,next)*normal;
                    normal = (normal-next*Vector3.Dot(next,normal)).normalized;
                    binormal = Vector3.Cross(next,normal);
                    t = next;
                    var unused = new HashSet<Vector3>(rings[i]);
                    foreach (var p in outline)
                    {
                        var target = centers[i]+normal*p.x+binormal*p.y;
                        if (unused.RemoveWhere(v => (v-target).magnitude <= eps) != 1) { valid = false; break; }
                    }
                    if (!valid) break;
                    node.Path.Add(centers[i].ToForge());
                }
                if (valid) return node;
            }
            return null;
        }
    }
}
