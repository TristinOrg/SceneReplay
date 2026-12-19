using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Detect unambiguous bilateral pairs using reflected local vertex positions.</summary>
    public static class UnityRegionSymmetry
    {
        internal static Dictionary<Part,Part> Pairs(UnityMeshRegions scan, out float plane)
        {
            var parts = scan.Parts;
            float x = plane = (parts.Min(p => p.Box.min.x)+parts.Max(p => p.Box.max.x))/2;
            float epsilon = Mathf.Max(1e-6f, parts.Max(p => p.Box.size.magnitude)*1e-5f);
            var result = new Dictionary<Part,Part>();
            int budget = 2000000;
            foreach (var a in parts.Where(p => p.Box.max.x < x))
            {
                Vector3 Reflect(Vector3 p) => new(2*x-p.x,p.y,p.z);
                var matches = parts.Where(b => b.Box.min.x > x && b.Vertices.Length == a.Vertices.Length &&
                    b.Faces.Count == a.Faces.Count && (b.Box.center-Reflect(a.Box.center)).magnitude < epsilon &&
                    (b.Box.size-a.Box.size).magnitude < epsilon).ToArray();
                if (matches.Length != 1) continue;
                var b = matches[0];
                if (parts.Count(p => (p.Box.center-a.Box.center).magnitude < epsilon) != 1) continue;
                budget -= a.Vertices.Length;
                if (budget < 0) throw new ArgumentException("Symmetry budget exceeded.");
                Vector3Int Key(Vector3 v) => Vector3Int.RoundToInt((v-b.Box.center)/epsilon);
                var counts = new Dictionary<Vector3Int,int>();
                foreach (int i in b.Vertices)
                {
                    var k = Key(scan.Points[i]);
                    counts.TryGetValue(k, out int count);
                    counts[k] = count+1;
                }
                bool matched = true;
                foreach (int i in a.Vertices)
                {
                    var key = Key(Reflect(scan.Points[i]));
                    if (!counts.TryGetValue(key, out int n) || n == 0) { matched = false; break; }
                    counts[key] = n-1;
                }
                if (matched)
                {
                    result.Add(a,b);
                    result.Add(b,a);
                }
            }
            return result;
        }

        /// <summary>Inspect verified pairs on opposite sides of the mesh X midpoint.</summary>
        public static JObject Inspect(GameObject root, string focus = null)
        {
            var scan = new UnityMeshRegions(root, focus);
            var pairs = Pairs(scan, out float plane);
            return new JObject { ["planeX"] = plane, ["pairs"] = new JArray(pairs.Where(p => p.Key.Box.center.x < plane)
                .Select(p => new JArray(p.Key.Id,p.Value.Id))) };
        }
    }
}
