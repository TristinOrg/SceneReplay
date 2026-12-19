using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Tensor-product free-form deformation over the selected island or local box.</summary>
    public static class UnityCageEdit
    {
        internal static float Weight(int n,int k,float t)
        {
            float value = 1;
            for (int i=1;i<=k;i++) value *= (n+1-i)*t/i;
            for (int i=k;i<n;i++) value *= 1-t;
            return value;
        }

        public static JObject Preview(GameObject root,string json)
        {
            var request = JObject.Parse(json);
            if (root.TryGetComponent<UnityShapeModel>(out var model) && !model.IsImported)
                throw new ArgumentException("Use a native mesh copy for deformation.");
            var scan = new UnityMeshRegions(root,(string)request["focus"]);
            var part = scan.Parts.SingleOrDefault(p => p.Id == (string)request["region"]) ??
                throw new ArgumentException("Choose one region.");
            int n = (int?)request["degree"] ?? 2;
            if (n < 1 || n > 4 || request["controls"] is not JArray controls || controls.Count < 1 ||
                controls.Count > 125 || controls.Count*part.Vertices.Length > 5000000)
                throw new ArgumentException("Use degree 1–4 and a bounded set of handles.");
            var min = UnityRegionEdit.Vector(request["min"],part.Box.min);
            var max = UnityRegionEdit.Vector(request["max"],part.Box.max);
            var span = max-min;
            if (Mathf.Min(span.x,span.y,span.z)<=0) throw new ArgumentException("Supply nonempty cage bounds.");
            var moves = new Dictionary<Vector3Int,Vector3>();
            foreach (var control in controls)
            {
                if (control["index"] is not JArray index || index.Count != 3 ||
                    index.Any(k => k.Type != JTokenType.Integer || (int)k<0 || (int)k>n) || control["delta"] == null ||
                    !moves.TryAdd(new Vector3Int((int)index[0],(int)index[1],(int)index[2]),
                        UnityRegionEdit.Vector(control["delta"],Vector3.zero)))
                    throw new ArgumentException("Use unique in-range integer handle coordinates and finite deltas.");
            }
            var next = (Vector3[])scan.Points.Clone();
            var shared = scan.Parts.Where(p => p!=part).SelectMany(p => p.Vertices).ToHashSet();
            foreach (int i in part.Vertices)
            {
                var p = scan.Points[i]-min;
                if (p.x<0 || p.y<0 || p.z<0 || p.x>span.x || p.y>span.y || p.z>span.z) continue;
                foreach (var move in moves)
                {
                    var k = move.Key;
                    next[i] += move.Value*(Weight(n,k.x,p.x/span.x)*Weight(n,k.y,p.y/span.y)*Weight(n,k.z,p.z/span.z));
                }
                if (shared.Contains(i) && !next[i].Equals(scan.Points[i])) throw new ArgumentException("Split shared vertices first.");
            }
            return UnityRegionEdit.Stage(root,scan,next);
        }
    }
}
