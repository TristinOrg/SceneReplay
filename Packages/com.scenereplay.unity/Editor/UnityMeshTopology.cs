using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Topology of a position-welded triangle complex, independent of UV seams.</summary>
    public static class UnityMeshTopology
    {
        /// <summary>Audit edge orientation, boundary loops and handles alongside crease segmentation.</summary>
        public static JObject Inspect(GameObject root, string focus = null)
        {
            var scan = new UnityMeshRegions(root,focus);
            var vertices = new Dictionary<Vector3,int>();
            var points = new List<Vector3>();
            var edges = new Dictionary<(int a,int b),(int count,int balance)>();
            int faces = 0;
            int Index(int i)
            {
                var p = scan.Points[i];
                if (!vertices.TryGetValue(p,out int id))
                {
                    vertices.Add(p,id = points.Count);
                    points.Add(p);
                }
                return id;
            }
            void Edge(int a,int b)
            {
                var key = a < b ? (a,b) : (b,a);
                edges.TryGetValue(key,out var state);
                edges[key] = (state.count+1,state.balance+(a<b ? 1 : -1));
            }
            foreach (var part in scan.Parts)
            foreach (var f in part.Faces)
            {
                int a = Index(f.a), b = Index(f.b), c = Index(f.c);
                Edge(a,b); Edge(b,c); Edge(c,a);
                faces++;
            }
            var boundary = new Dictionary<int,List<int>>();
            void Connect(int a,int b)
            {
                if (!boundary.TryGetValue(a,out var n)) boundary.Add(a,n = new List<int>());
                n.Add(b);
            }
            int open = 0, nonManifold = 0, winding = 0;
            foreach (var edge in edges)
            {
                if (edge.Value.count == 1)
                {
                    open++;
                    Connect(edge.Key.a,edge.Key.b);
                    Connect(edge.Key.b,edge.Key.a);
                }
                else if (edge.Value.count > 2) nonManifold++;
                else if (edge.Value.balance != 0) winding++;
            }
            var loops = new JArray();
            var seen = new HashSet<int>();
            int branched = 0;
            foreach (int start in boundary.Keys)
            {
                if (!seen.Add(start)) continue;
                var stack = new Stack<int>();
                var box = new Bounds(points[start],Vector3.zero);
                stack.Push(start);
                int count = 0;
                bool simple = true;
                float perimeter = 0;
                while (stack.Count > 0)
                {
                    int a = stack.Pop();
                    count++;
                    box.Encapsulate(points[a]);
                    simple &= boundary[a].Count == 2;
                    foreach (int b in boundary[a])
                    {
                        if (a < b) perimeter += (points[a]-points[b]).magnitude;
                        if (seen.Add(b)) stack.Push(b);
                    }
                }
                if (!simple) { branched++; continue; }
                loops.Add(new JObject { ["edges"] = count, ["perimeter"] = perimeter,
                    ["center"] = UnityMeshRegions.Vec(box.center), ["size"] = UnityMeshRegions.Vec(box.size) });
            }
            int chi = points.Count - edges.Count + faces;
            int twiceGenus = 2*scan.Parts.Count - loops.Count - chi;
            bool regular = winding+nonManifold+branched == 0 && twiceGenus >= 0 && twiceGenus%2 == 0;
            return new JObject { ["vertices"] = points.Count, ["edges"] = edges.Count, ["faces"] = faces,
                ["components"] = scan.Parts.Count, ["boundaryEdges"] = open, ["nonManifoldEdges"] = nonManifold,
                ["windingConflicts"] = winding, ["branchedBoundaries"] = branched, ["euler"] = chi,
                ["handles"] = regular ? twiceGenus/2 : (int?)null, ["boundaryLoops"] = loops,
                ["surfaces"] = new UnityMeshRegions(root,focus,true).Parts.Count,
                ["closed"] = regular && open == 0 };
        }
    }
}
