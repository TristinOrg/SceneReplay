using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Infer station radii and offsets for a turned part with a single rim and a filled end.
    /// Hybrid only: the measured angular samples and triangulated end disk follow the fitted stations.</summary>
    internal static class UnityRotaryRecovery
    {
        internal static ShapeNode Recover(UnityMeshRegions scan,Part part,out int[] rows)
        {
            rows = null;
            if (part.Faces.Count < 38 || part.Faces.Count > 16384) return null;
            var points = scan.Points;
            var edges = new HashSet<(Vector3 a,Vector3 b)>();
            var neighbors = new Dictionary<Vector3,List<Vector3>>();
            bool Link(Vector3 a,Vector3 b)
            {
                if (!edges.Add((a,b))) return false;
                if (!neighbors.TryGetValue(a,out var list)) neighbors.Add(a,list=new List<Vector3>());
                list.Add(b);
                return true;
            }
            foreach (var f in part.Faces)
            {
                var a=points[f.a]; var b=points[f.b]; var c=points[f.c];
                if (!Link(a,b) || !Link(b,c) || !Link(c,a)) return null;
            }

            var boundary = new Dictionary<Vector3,Vector3>();
            foreach (var edge in edges)
                if (!edges.Contains((edge.b,edge.a)) && !boundary.TryAdd(edge.a,edge.b)) return null;
            int count = boundary.Count;
            if (count<8 || count>256 || part.Faces.Count!=2*neighbors.Count-count-2) return null;
            var first = boundary.Keys.First();
            var start = first;
            var ring = new HashSet<Vector3>();
            while (ring.Add(start))
                if (!boundary.TryGetValue(start,out start)) return null;
            if (!first.Equals(start) || ring.Count!=count) return null;

            var origin = first+ring.Aggregate(Vector3.zero,(s,p)=>s+(p-first))/count;
            var axis = boundary.Aggregate(Vector3.zero,(s,e)=>s+Vector3.Cross(e.Key-origin,e.Value-origin));
            float eps = part.Box.size.magnitude*1e-5f;
            if (!float.IsFinite(axis.sqrMagnitude) || axis.magnitude<=eps*eps) return null;
            axis /= axis.magnitude;
            var radial = Vector3.ProjectOnPlane(first-origin,axis);
            if (radial.magnitude<=eps) return null;
            radial /= radial.magnitude;
            var binormal = Vector3.Cross(radial,axis);
            var rotation = Quaternion.LookRotation(binormal,axis);
            var node = new ShapeNode(part.Id,part.Role,"lowpoly/lathe-profile");
            var stations = new Dictionary<Vector3,int>();
            var sectors = new Dictionary<Vector3,int>();

            float Radius(Vector3 p) => Vector3.ProjectOnPlane(p-origin,axis).magnitude;
            float Height(Vector3 p) => Vector3.Dot(p-origin,axis);
            while (ring.Count==count)
            {
                int row = node.Profile.Count;
                if (row>=128) return null;
                float r = ring.Average(Radius), h = ring.Average(Height);
                if (r<=eps) return null;
                var used = new HashSet<int>();
                foreach (var p in ring)
                {
                    // Keep mild ovality, uneven angular sampling and small axial offsets as residuals.
                    if (Mathf.Abs(Radius(p)-r)>0.02f*r+eps || Mathf.Abs(Height(p)-h)>0.005f*r+eps)
                        return null;
                    float sector = Mathf.Atan2(Vector3.Dot(p-origin,binormal),Vector3.Dot(p-origin,radial))*
                        count/(2*Mathf.PI);
                    int nearest = Mathf.RoundToInt(sector);
                    int k = (nearest+count)%count;
                    if (!used.Add(k) || Mathf.Abs(sector-nearest)>0.28f) return null;
                    stations.Add(p,row);
                    sectors.Add(p,k);
                }
                node.Profile.Add(new(r,h));
                ring = ring.SelectMany(p=>neighbors[p]).Where(p=>!stations.ContainsKey(p)).ToHashSet();
            }
            int last = node.Profile.Count-1;
            if (last<2 || node.Profile.Max(p=>p.Y)-node.Profile.Min(p=>p.Y)<=eps*4 ||
                !UnityOpenLathe.Simple(node.Profile,eps)) return null;
            var end = node.Profile[last];
            foreach (var p in neighbors.Keys)
            {
                if (stations.ContainsKey(p)) continue;
                if (Radius(p)>=end.X || Mathf.Abs(Height(p)-end.Y)>0.02f*end.X+eps) return null;
                stations.Add(p,last);
            }

            // Every strip cell has two triangles joining corresponding sectors. Ignore diagonal choice,
            // reject missing or twisted fans. The disk may use arbitrary interior vertices and chords.
            var cells = new HashSet<(int row,int sector,bool upper)>();
            int disk = 0;
            foreach (var f in part.Faces)
            {
                var a=points[f.a]; var b=points[f.b]; var c=points[f.c];
                if (stations[a]==last && stations[b]==last && stations[c]==last)
                {
                    var normal = Vector3.Cross(b-a,c-a);
                    if (Vector3.Dot(normal,axis)<normal.magnitude*0.98f) return null;
                    disk++;
                    continue;
                }
                if (stations[a]!=stations[b]) (a,b,c) = stations[b]==stations[c] ? (b,c,a) : (c,a,b);
                if (stations[a]!=stations[b] || Math.Abs(stations[a]-stations[c])!=1 ||
                    !sectors.TryGetValue(a,out int ka) || !sectors.TryGetValue(b,out int kb) ||
                    !sectors.TryGetValue(c,out int kc)) return null;
                bool upper = stations[a]>stations[c];
                int k = upper ? ka : kb;
                if ((k+1)%count!=(upper ? kb : ka) || (kc!=ka && kc!=kb) ||
                    !cells.Add((Math.Min(stations[a],stations[c]),k,upper))) return null;
            }
            if (disk<count-2 || cells.Count!=2*last*count) return null;
            node.Parameters["radialSegments"]=Math.Min(64,count);
            node.Parameters["openShell"]=1;
            node.Transform.Position=origin.ToForge();
            node.Transform.EulerAngles=rotation.eulerAngles.ToForge();
            rows=part.Vertices.Select(i=>stations[points[i]]).ToArray();
            return node;
        }
    }
}
