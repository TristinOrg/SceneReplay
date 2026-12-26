using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover uncapped revolved surfaces, including profiles that fold back along the axis.</summary>
    internal static class UnityOpenLathe
    {
        // Ear-clipped end caps use only rim vertices. Temporarily omit their faces to
        // trace the side strips, then bind the entire original surface, including the caps.
        internal static ShapeNode Capped(UnityMeshRegions scan,Part part,out bool sampled)
        {
            sampled=false;
            if (part.Faces.Count<20 || part.Faces.Count>16384) return null;
            var points=scan.Points;
            float eps=part.Box.size.magnitude*1e-5f;
            foreach (var axis in new[]{Vector3.up,Vector3.right,Vector3.forward})
            {
                var side=new Part { Id=part.Id,Role=part.Role,Box=part.Box };
                var cap=new List<Vector3>();
                foreach (var face in part.Faces)
                {
                    var a=points[face.a]; var b=points[face.b]; var c=points[face.c];
                    float Radius(Vector3 v)=>Vector3.ProjectOnPlane(v-part.Box.center,axis).magnitude;
                    bool SameRing(Vector3 p)=>Mathf.Abs(Vector3.Dot(p-a,axis))<=eps &&
                        Mathf.Abs(Radius(p)-Radius(a))<=eps;
                    if (SameRing(b) && SameRing(c))
                    {
                        cap.Add(a); cap.Add(b); cap.Add(c);
                    }
                    else side.Faces.Add(face);
                }
                if (cap.Count<24) continue;
                var node=Recover(scan,side,true,out sampled);
                if (node==null) continue;
                var local=Quaternion.Inverse(Quaternion.Euler(node.Transform.EulerAngles.ToUnity()));
                var origin=node.Transform.Position.ToUnity();
                bool Rim(Vector3 v,ForgeVector2 endpoint)
                {
                    var p=local*(v-origin);
                    return Mathf.Abs(p.y-endpoint.Y)<=eps && Mathf.Abs(new Vector2(p.x,p.z).magnitude-endpoint.X)<=eps;
                }
                if (cap.All(p=>Rim(p,node.Profile[0]) || Rim(p,node.Profile.Last()))) return node;
            }
            sampled=false;
            return null;
        }

        internal static ShapeNode Recover(UnityMeshRegions scan,Part part,bool hybrid,out bool sampled)
        {
            sampled = false;
            if (part.Faces.Count < 12 || part.Faces.Count > 16256) return null;
            var points = scan.Points;
            var edges = new HashSet<(Vector3 a,Vector3 b)>();
            var neighbors = new Dictionary<Vector3,HashSet<Vector3>>();
            bool Link(Vector3 a,Vector3 b)
            {
                if (!edges.Add((a,b))) return false;
                if (!neighbors.TryGetValue(a,out var adjacent)) neighbors.Add(a,adjacent = new HashSet<Vector3>());
                adjacent.Add(b);
                return true;
            }
            foreach (var f in part.Faces)
            {
                var a = points[f.a]; var b = points[f.b]; var c = points[f.c];
                if (!Link(a,b) || !Link(b,c) || !Link(c,a)) return null;
            }
            var border = new Dictionary<Vector3,Vector3>();
            foreach (var edge in edges)
                if (!edges.Contains((edge.b,edge.a)) && !border.TryAdd(edge.a,edge.b)) return null;
            if (border.Count < 12 || border.Count > 128) return null;

            // Traverse across the strips instead of sorting by height. Both rims must be cycles.
            var start = border.Keys.First();
            var cursor = start;
            var ring = new HashSet<Vector3>();
            while (ring.Add(cursor))
                if (!border.TryGetValue(cursor,out cursor)) return null;
            if (!cursor.Equals(start)) return null;
            var rings = new List<HashSet<Vector3>>();
            var visited = new HashSet<Vector3>();
            while (ring.Count>=6 && ring.Count<=64 && rings.Count<128)
            {
                rings.Add(ring);
                visited.UnionWith(ring);
                ring = ring.SelectMany(v=>neighbors[v]).Where(v=>!visited.Contains(v)).ToHashSet();
            }
            if (rings.Count<2 || visited.Count!=neighbors.Count || border.Count!=rings[0].Count+rings.Last().Count ||
                part.Faces.Count!=2*visited.Count-border.Count ||
                border.Keys.Any(v=>!rings[0].Contains(v) && !rings.Last().Contains(v))) return null;

            // The lower rim runs from angle k+1 to k in the generator; the upper runs oppositely.
            // Signed area normals from both loops remain stable even with one very small rim.
            var center = part.Box.center;
            var origin = center + visited.Aggregate(Vector3.zero,(s,p)=>s+(p-center))/visited.Count;
            var axis = Vector3.zero;
            foreach (var e in border)
                axis += (rings[0].Contains(e.Key) ? 1 : -1)*Vector3.Cross(e.Key-origin,e.Value-origin);
            float eps = part.Box.size.magnitude*0.00004f;
            if (!float.IsFinite(axis.sqrMagnitude) || axis.magnitude<=eps*eps) return null;
            axis /= axis.magnitude;
            var radial = visited.Select(p=>Vector3.ProjectOnPlane(p-origin,axis)).OrderByDescending(v=>v.sqrMagnitude).First();
            if (radial.magnitude<=eps) return null;
            var rotation = Quaternion.LookRotation(Vector3.Cross(radial/radial.magnitude,axis),axis);
            // A hybrid can use a denser procedural ring as a control lattice while retaining
            // the original triangles. A standalone reconstruction must emit every source sample.
            int largest = rings.Max(r=>r.Count);
            if (!hybrid && rings.Any(r=>r.Count!=largest)) return null;
            for (int count=largest;count<=64;count+=largest)
            {
                if (rings.Any(r=>count%r.Count!=0)) continue;
                var node = FitLattice(part,points,rings,origin,axis,rotation,count,eps);
                if (node!=null)
                {
                    sampled = rings.Any(r=>r.Count!=count);
                    return node;
                }
                if (!hybrid) return null;
            }
            return null;
        }

        private static ShapeNode FitLattice(Part part,Vector3[] points,List<HashSet<Vector3>> rings,
            Vector3 origin,Vector3 axis,Quaternion rotation,int count,float eps)
        {
            var inverse = Quaternion.Inverse(rotation);
            var indices = new Dictionary<Vector3,(int row,int sector)>();
            var node = new ShapeNode(part.Id,part.Role,"lowpoly/lathe-profile");
            for (int i=0;i<rings.Count;i++)
            {
                var layer = rings[i];
                float h = layer.Average(v=>Vector3.Dot(v-origin,axis));
                float r = layer.Average(v=>Vector3.ProjectOnPlane(v-origin,axis).magnitude);
                if (r<=eps) return null;
                var used = new HashSet<int>();
                int stride = count/layer.Count, phase = -1;
                foreach (var v in layer)
                {
                    var local = inverse*(v-origin);
                    int k = (Mathf.RoundToInt(Mathf.Atan2(local.z,local.x)*count/(2*Mathf.PI))+count)%count;
                    if (phase<0) phase = k%stride;
                    if (k%stride!=phase) return null;
                    float angle = k*2*Mathf.PI/count;
                    var expected = new Vector3(r*Mathf.Cos(angle),h,r*Mathf.Sin(angle));
                    if (!used.Add(k) || (expected-local).sqrMagnitude>eps*eps) return null;
                    indices.Add(v,(i,k));
                }
                node.Profile.Add(new(r,h));
            }
            if (!Simple(node.Profile,eps)) return null;
            // Each source rim edge must occur exactly once on its side of a strip.
            // Its third vertex must be a closest angular sample to the edge midpoint on
            // the adjacent ring. Ties allow both diagonal choices, never a twisted fan.
            var faces = new HashSet<(int row,int sector,bool upper)>();
            foreach (var f in part.Faces)
            {
                var a = indices[points[f.a]]; var b = indices[points[f.b]]; var c = indices[points[f.c]];
                if (a.row!=b.row) (a,b,c) = b.row==c.row ? (b,c,a) : (c,a,b);
                if (a.row!=b.row || Math.Abs(c.row-a.row)!=1) return null;
                bool upper = a.row>c.row;
                int k = upper ? a.sector : b.sector;
                int stride = count/rings[a.row].Count;
                int delta = Math.Abs(2*(c.sector-k)-stride)%(2*count);
                if ((k+stride)%count!=(upper ? b.sector : a.sector) ||
                    Math.Min(delta,2*count-delta)>count/rings[c.row].Count ||
                    !faces.Add((Math.Min(a.row,c.row),k,upper))) return null;
            }
            node.Transform.Position = origin.ToForge();
            node.Transform.EulerAngles = rotation.eulerAngles.ToForge();
            node.Parameters["radialSegments"] = count;
            node.Parameters["openShell"] = 1;
            return node;
        }

        internal static bool Simple(IList<ForgeVector2> profile,float eps)
        {
            // Stay away from coincident or crossing walls even before the compiler's exact checks.
            static Vector2 Point(ForgeVector2 v) => new(v.X,v.Y);
            static float Turn(Vector2 a,Vector2 b,Vector2 c) =>
                (b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
            for (int i=1;i<profile.Count;i++)
            {
                var a = Point(profile[i-1]);
                var b = Point(profile[i]);
                if (Vector2.Distance(a,b)<=eps) return false;
                if (i>=2 && Vector2.Dot((Point(profile[i-2])-a).normalized,(b-a).normalized)>0.99999f) return false;
                for (int j=1;j<i-1;j++)
                {
                    var c = Point(profile[j-1]);
                    var d = Point(profile[j]);
                    if (Mathf.Max(a.x,b.x)<Mathf.Min(c.x,d.x) || Mathf.Min(a.x,b.x)>Mathf.Max(c.x,d.x) ||
                        Mathf.Max(a.y,b.y)<Mathf.Min(c.y,d.y) || Mathf.Min(a.y,b.y)>Mathf.Max(c.y,d.y)) continue;
                    if (Turn(a,b,c)*Turn(a,b,d)<=0 && Turn(c,d,a)*Turn(c,d,b)<=0) return false;
                }
            }
            return true;
        }
    }
}
