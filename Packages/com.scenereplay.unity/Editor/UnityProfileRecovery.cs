using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    internal static class UnityProfileRecovery
    {
        // Read ordered perimeter edges from strips, ignoring the triangulation inside each cap.
        internal static ShapeNode Cage(UnityMeshRegions scan,Part part,bool sampledEnds=false)
        {
            var v = scan.Points;
            var points = part.Vertices.Select(i => v[i]).Distinct().ToArray();
            if (points.Length < 9 || points.Length > 2048) return null;
            float eps = part.Box.size.magnitude*1e-5f;
            // FBX coordinates can be millimeters in model space. A fixed normal cutoff
            // discards entire caps there. Prefer the largest triangle in each normal cluster.
            var normals=part.Faces.Select(f=>Vector3.Cross(v[f.b]-v[f.a],v[f.c]-v[f.a]));
            var axes=normals.Where(n=>n.sqrMagnitude>0)
                .GroupBy(n=>Vector3Int.RoundToInt(n/n.magnitude*1000))
                .OrderByDescending(g=>g.Count()).Take(12)
                .Select(g=>g.OrderByDescending(n=>n.sqrMagnitude).First());
            foreach (var normal in axes)
            {
                var axis=normal/normal.magnitude;
                var rotation = Quaternion.LookRotation(axis,Mathf.Abs(axis.y)<0.95f ? Vector3.up : Vector3.right);
                var inv = Quaternion.Inverse(rotation);
                var local = points.ToDictionary(p => p,p => inv*(p-part.Box.center));
                var layers = new Dictionary<Vector3,int>();
                var depths = new List<float>();
                foreach (var p in points.OrderBy(p => local[p].z))
                {
                    if (depths.Count == 0 || local[p].z-depths.Last() > eps) depths.Add(local[p].z);
                    layers[p] = depths.Count-1;
                }
                if (depths.Count < 3 || depths.Count > 32) continue;
                int last=depths.Count-1;
                int count=layers.Values.Count(i=>i==1);
                // Enough interior vertices for another full loop may denote a coplanar
                // shoulder. Leave these to the shaft recognizer to retain both controls.
                if (count < 3 || count > 64 || sampledEnds!=(points.Length>count*depths.Count) ||
                    layers.Values.GroupBy(i=>i).Any(g=>g.Count()<count || g.Count()>=2*count ||
                        g.Count()>count && (!sampledEnds || g.Key!=0 && g.Key!=last))) continue;
                var next = new Dictionary<Vector3,Vector3>();
                bool valid = true;
                void Edge(Vector3 a,Vector3 b,Vector3 c)
                {
                    if (Math.Abs(layers[a]-layers[b]) > 1) valid = false;
                    if (layers[a]!=layers[b]) return;
                    if (layers[c]>layers[a]) valid &= next.TryAdd(a,b);
                    else if (layers[c]<layers[a] && layers[a]==depths.Count-1) valid &= next.TryAdd(b,a);
                }
                foreach (var f in part.Faces)
                {
                    var a=v[f.a]; var b=v[f.b]; var c=v[f.c];
                    if (sampledEnds && layers[a]==layers[b] && layers[a]==layers[c])
                    {
                        float area=Vector3.Dot(Vector3.Cross(b-a,c-a),axis);
                        if (layers[a]==0 ? area>=0 : layers[a]!=last || area<=0) { valid=false; break; }
                    }
                    Edge(a,b,c); Edge(b,c,a); Edge(c,a,b);
                }
                if (!valid || next.Count!=count*depths.Count ||
                    next.Keys.GroupBy(p=>layers[p]).Any(g=>g.Count()!=count)) continue;
                // Only interior cap samples may be absent from the strip controls.
                if (sampledEnds && part.Faces.Any(f=>
                    (layers[v[f.a]]!=layers[v[f.b]] || layers[v[f.a]]!=layers[v[f.c]]) &&
                    (!next.ContainsKey(v[f.a]) || !next.ContainsKey(v[f.b]) || !next.ContainsKey(v[f.c])))) continue;
                var node = new ShapeNode(part.Id,part.Role,"lowpoly/profile-cage");
                node.Transform.EulerAngles = rotation.eulerAngles.ToForge();
                node.Transform.Position = part.Box.center.ToForge();
                float scale=sampledEnds ? part.Box.size.magnitude : 1;
                if (sampledEnds) node.Transform.Scale=new(scale,scale,scale);
                Vector3[] previous = null;
                for (int i=0;i<depths.Count;i++)
                {
                    var ring = new Vector3[count];
                    var first = points.First(p => layers[p]==i && next.ContainsKey(p));
                    var p = first;
                    for (int j=0;j<count;j++)
                    {
                        ring[j] = local[p];
                        if (!next.TryGetValue(p,out p)) { valid=false; break; }
                    }
                    if (!valid || !p.Equals(first) || ring.Distinct().Count()!=count) { valid=false; break; }
                    if (previous != null)
                    {
                        int shift = Enumerable.Range(0,count).OrderBy(k => Enumerable.Range(0,count)
                            .Sum(j => (previous[j]-ring[(j+k)%count]).sqrMagnitude)).First();
                        ring = ring.Skip(shift).Concat(ring.Take(shift)).ToArray();
                    }
                    node.ProfileCageSections.Add(new(depths[i]/scale,ring.Select(q => new ForgeVector2(q.x/scale,q.y/scale)).ToArray()));
                    previous = ring;
                }
                if (valid) return node;
            }
            return null;
        }

        // Resolve the axis from cap normals, then verify every ring, angular sample and strip.
        internal static ShapeNode Lathe(UnityMeshRegions scan, Part part)
        {
            if (part.Faces.Count > 16384) return null;
            var verts = scan.Points;
            var points = part.Vertices.Select(i => verts[i]).Distinct().ToArray();
            float eps = part.Box.size.magnitude*1e-5f;
            var axes = new List<Vector3> { Vector3.up, Vector3.right, Vector3.forward };
            var normals = part.Faces.Select(f => Vector3.Cross(verts[f.b]-verts[f.a],verts[f.c]-verts[f.a]))
                .Select(n => n/n.magnitude).GroupBy(n => Vector3Int.RoundToInt(n*1000)).OrderByDescending(g => g.Count());
            foreach (var g in normals.Take(16))
                if (axes.All(a => Mathf.Abs(Vector3.Dot(g.First(),a)) < 0.999999f)) axes.Add(g.First());
            foreach (var axis in axes)
            {
                var rings = new List<List<Vector3>>();
                foreach (var p in points.OrderBy(v => Vector3.Dot(v,axis)))
                {
                    if (rings.Count == 0 || Vector3.Dot(p-rings.Last()[0],axis) > eps)
                        rings.Add(new List<Vector3>());
                    rings.Last().Add(p);
                    if (rings.Count > 128) break;
                }
                if (rings.Count < 2 || rings.Count > 128) continue;
                int segments = rings.Max(r => r.Count);
                if (segments < 6 || segments > 65) continue;
                var origin = rings[0].Aggregate(Vector3.zero,(a,b) => a+b)/rings[0].Count;
                var radial = rings[0].OrderByDescending(v => (v-origin).sqrMagnitude).First()-origin;
                if (radial.magnitude < eps) continue;
                var rotation = Quaternion.LookRotation(Vector3.Cross(radial,axis),axis);
                var inv = Quaternion.Inverse(rotation);
                var profile = new List<ForgeVector2>();
                var indices = new Dictionary<Vector3,(int ring,int segment)>();
                bool valid = true;
                int count = 0;
                for (int i = 0; i < rings.Count && valid; i++)
                {
                    var ring = rings[i];
                    float height = Vector3.Dot(ring[0]-origin,axis);
                    var rim = ring.Where(p => (p-origin-axis*height).magnitude > eps).ToArray();
                    if (i == 0) count = rim.Length;
                    if (count < 6 || count > 64 || rim.Length != count ||
                        (ring.Count != count && i != 0 && i != rings.Count-1)) { valid = false; break; }
                    float radius = (rim[0]-origin-axis*height).magnitude;
                    var seen = new HashSet<int>();
                    foreach (var p in ring)
                    {
                        var v = inv*(p-origin);
                        if (new Vector2(v.x,v.z).magnitude <= eps) { indices[p] = (i,-1); continue; }
                        int k = (Mathf.RoundToInt(Mathf.Atan2(v.z,v.x)*count/(2*Mathf.PI))+count)%count;
                        float angle = k*2*Mathf.PI/count;
                        if (!seen.Add(k) || (v-new Vector3(radius*Mathf.Cos(angle),height,radius*Mathf.Sin(angle))).magnitude > eps)
                        { valid = false; break; }
                        indices[p] = (i,k);
                    }
                    profile.Add(new(radius,height));
                }
                if (!valid) continue;
                bool Link((int ring,int segment) a,(int ring,int segment) b)
                {
                    if (a.ring == b.ring && (a.ring == 0 || a.ring == rings.Count-1)) return true;
                    int diff = Math.Abs(a.segment-b.segment);
                    return Math.Abs(a.ring-b.ring) <= 1 && a.segment >= 0 && b.segment >= 0 &&
                        (diff <= 1 || diff == count-1);
                }
                foreach (var f in part.Faces)
                {
                    var a = indices[verts[f.a]]; var b = indices[verts[f.b]]; var c = indices[verts[f.c]];
                    if (!Link(a,b) || !Link(b,c) || !Link(c,a)) { valid = false; break; }
                }
                if (!valid) continue;
                var node = new ShapeNode(part.Id,part.Role,"lowpoly/lathe-profile");
                node.Transform.Position = new(origin.x,origin.y,origin.z);
                var e = rotation.eulerAngles;
                node.Transform.EulerAngles = new(e.x,e.y,e.z);
                node.Parameters["radialSegments"] = count;
                foreach (var point in profile) node.Profile.Add(point);
                return node;
            }
            return null;
        }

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
