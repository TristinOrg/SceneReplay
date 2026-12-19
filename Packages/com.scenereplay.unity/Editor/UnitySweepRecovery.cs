using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    internal static class UnitySweepRecovery
    {
        // Sweep strips share a constant profile, which may be concave and need not be circular.
        internal static ShapeNode Recover(UnityMeshRegions scan,Part part)
        {
            if (part.Faces.Count < 14 || part.Faces.Count > 8192) return null;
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
            foreach (var cap in caps.Values.Where(c => c.Count >= 3 && c.Count <= 64 &&
                         neighbors.Count % c.Count == 0 && neighbors.Count/c.Count is >= 3 and <= 128)
                         .OrderByDescending(c => c.Count).Take(16))
            {
                var current = cap;
                var layer = new Dictionary<Vector3,int>();
                int count = 0;
                while (current.Count == cap.Count)
                {
                    foreach (var p in current) layer.Add(p,count);
                    count++;
                    current = current.SelectMany(p => neighbors[p]).Where(p => !layer.ContainsKey(p)).ToHashSet();
                }
                if (layer.Count != neighbors.Count) continue;
                var rings = Perimeters(scan,part,layer,count,cap.Count);
                if (rings == null) continue;
                var centers = rings.Select(r => r.Aggregate(Vector3.zero,(sum,p) => sum+p)/r.Length).ToArray();
                CorrectCenters(centers,rings);
                var node = Verify(part,rings,centers,neighbors,eps);
                if (node != null) return node;
            }
            return null;
        }

        // Edges on the same strip boundary give a directed cycle. Polar sorting would close
        // concave sections across their notches and produce a different editable surface.
        private static Vector3[][] Perimeters(UnityMeshRegions scan,Part part,Dictionary<Vector3,int> layer,int count,int width)
        {
            var next = new Dictionary<Vector3,Vector3>();
            bool Edge(Vector3 a,Vector3 b,Vector3 c)
            {
                if (layer[a] != layer[b]) return true;
                if (layer[c] > layer[a]) return next.TryAdd(a,b);
                if (layer[c] < layer[a] && layer[a] == count-1) return next.TryAdd(b,a);
                return true;
            }
            foreach (var f in part.Faces)
            {
                var a = scan.Points[f.a]; var b = scan.Points[f.b]; var c = scan.Points[f.c];
                if (!Edge(a,b,c) || !Edge(b,c,a) || !Edge(c,a,b)) return null;
            }
            if (next.Count != layer.Count) return null;
            var rings = new Vector3[count][];
            foreach (var first in layer.Keys)
            {
                int i = layer[first];
                if (rings[i] != null) continue;
                rings[i] = new Vector3[width];
                var p = first;
                for (int j=0;j<width;j++)
                {
                    rings[i][j] = p;
                    p = next[p];
                    if (p.Equals(first) && j != width-1) return null;
                }
                if (!p.Equals(first)) return null;
            }
            return rings;
        }

        // An asymmetric section has a fixed centroid offset in its transported frame. Recover
        // that offset from the requirement that path tangents be normal to the measured rings.
        private static void CorrectCenters(Vector3[] centers,Vector3[][] rings)
        {
            int count = centers.Length;
            var u = new Vector3[count];
            var v = new Vector3[count];
            var previous = Vector3.zero;
            for (int i=0;i<count;i++)
            {
                var normal = Vector3.zero;
                var ring = rings[i];
                for (int j=0;j<ring.Length;j++)
                    normal += Vector3.Cross(ring[j]-centers[i],ring[(j+1)%ring.Length]-centers[i]);
                if (normal.sqrMagnitude < 1e-16f) return;
                normal /= normal.magnitude;
                u[i] = i==0 ? (ring[1]-ring[0]).normalized : Quaternion.FromToRotation(previous,normal)*u[i-1];
                v[i] = Vector3.Cross(normal,u[i]).normalized;
                previous = normal;
            }
            double xx=0, xy=0, yy=0, xz=0, yz=0;
            for (int i=0;i<count;i++)
            {
                int first = Math.Max(0,i-1), last = Math.Min(count-1,i+1);
                void Equation(Vector3 axis)
                {
                    double x = Vector3.Dot(u[last]-u[first],axis);
                    double y = Vector3.Dot(v[last]-v[first],axis);
                    double z = Vector3.Dot(centers[last]-centers[first],axis);
                    xx+=x*x; xy+=x*y; yy+=y*y; xz+=x*z; yz+=y*z;
                }
                Equation(u[i]);
                Equation(v[i]);
            }
            // Planar paths leave one component undetermined. Choose the minimum-norm offset.
            double trace = xx+yy;
            if (trace < 1e-10) return;
            double det = xx*yy-xy*xy;
            bool planar = det < 1e-7*trace*trace;
            float dx = (float)(planar ? xz/trace : (yy*xz-xy*yz)/det);
            float dy = (float)(planar ? yz/trace : (xx*yz-xy*xz)/det);
            for (int i=0;i<count;i++) centers[i] -= dx*u[i]+dy*v[i];
        }

        private static ShapeNode Verify(Part part,Vector3[][] rings,Vector3[] centers,
            Dictionary<Vector3,HashSet<Vector3>> neighbors,float eps)
        {
            var node = new ShapeNode(part.Id,part.Role,"lowpoly/profile-sweep");
            var t = (centers[1]-centers[0]).normalized;
            var normal = Vector3.Cross(t,Mathf.Abs(t.y)<0.95f ? Vector3.up : Vector3.right).normalized;
            var binormal = Vector3.Cross(t,normal);
            var outline = rings[0].Select(p => new Vector2(Vector3.Dot(p-centers[0],normal),
                Vector3.Dot(p-centers[0],binormal))).ToArray();
            foreach (var p in outline) node.Profile.Add(new(p.x,p.y));
            int previous = 0;
            for (int i=0;i<centers.Length;i++)
            {
                var d = centers[Math.Min(i+1,centers.Length-1)]-centers[Math.Max(i-1,0)];
                if (d.sqrMagnitude < 1e-6f) return null;
                var next = d.normalized;
                normal = Quaternion.FromToRotation(t,next)*normal;
                normal = (normal-next*Vector3.Dot(next,normal)).normalized;
                binormal = Vector3.Cross(next,normal).normalized;
                t = next;
                Vector3 Target(Vector2 p) => centers[i]+normal*p.x+binormal*p.y;
                var anchor = Target(outline[0]);
                int shift = Array.FindIndex(rings[i],p => (p-anchor).magnitude <= eps);
                if (shift < 0) return null;
                for (int j=0;j<outline.Length;j++)
                {
                    var vertex = rings[i][(j+shift)%outline.Length];
                    if ((Target(outline[j])-vertex).magnitude > eps) return null;
                    if (i>0 && !neighbors[vertex].Contains(rings[i-1][(j+previous)%outline.Length])) return null;
                }
                previous = shift;
                node.Path.Add(centers[i].ToForge());
            }
            return node;
        }
    }
}
