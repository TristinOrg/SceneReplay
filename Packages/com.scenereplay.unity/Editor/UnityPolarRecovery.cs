using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover a revolved shell closed by two vertex fans, including folded meridians.
    /// The hybrid binding retains the original samples, triangulation and poles on every edit.</summary>
    internal static class UnityPolarRecovery
    {
        internal static ShapeNode Recover(UnityMeshRegions scan,Part part,out int[] rows)
        {
            rows = null;
            int faces = part.Faces.Count;
            if (faces<48 || faces>32768 || faces%2!=0 || part.Vertices.Length>65535) return null;
            var points = scan.Points;
            // Count outgoing edges after welding coincident UV/material splits. In a triangulated
            // quad strip every non-pole has degree <=8, regardless of the choice of diagonals.
            var links = new Dictionary<Vector3,List<Vector3>>();
            void Link(int a,int b)
            {
                if (!links.TryGetValue(points[a],out var adjacent))
                    links.Add(points[a],adjacent = new List<Vector3>(6));
                adjacent.Add(points[b]);
            }
            foreach (var f in part.Faces)
            {
                Link(f.a,f.b);
                Link(f.b,f.c);
                Link(f.c,f.a);
            }
            if (links.Count!=faces/2+2) return null;
            var poles = links.Where(p=>p.Value.Count>8).Take(3).ToArray();
            if (poles.Length!=2) return null;
            int sectors = poles[0].Value.Count;
            if (sectors<12 || sectors>256 || poles[1].Value.Count!=sectors || faces%(2*sectors)!=0) return null;
            int levels = faces/(2*sectors);
            if (levels<2 || levels>128) return null;

            var start = poles[0].Key;
            var end = poles[1].Key;
            var origin = (start+end)*0.5f;
            float eps = part.Box.size.magnitude*0.00004f;
            float height = (end-start).magnitude;
            if (!float.IsFinite(height) || height<=eps) return null;
            var axis = (end-start)/height;
            var radial = Vector3.ProjectOnPlane(poles[0].Value[0]-origin,axis);
            if (radial.magnitude<=eps) return null;
            var rotation = Quaternion.LookRotation(Vector3.Cross(radial/radial.magnitude,axis),axis);
            var inverse = Quaternion.Inverse(rotation);
            var index = new Dictionary<Vector3,(int row,int sector)> { [start]=(-1,-1) };
            var meridian = new List<ForgeVector2> { new(0,-height*0.5f) };
            var ring = poles[0].Value.ToHashSet();
            var offsets = new float[sectors];
            // Walk one edge away from the first fan at a time. Sorting by height would
            // interleave the inner and outer walls of a hollow cap.
            for (int row=0;row<levels;row++)
            {
                if (ring.Count!=sectors) return null;
                float h = ring.Average(v=>Vector3.Dot(v-origin,axis));
                float r = ring.Average(v=>Vector3.ProjectOnPlane(v-origin,axis).magnitude);
                if (r<=eps || !float.IsFinite(r) || !float.IsFinite(h)) return null;
                var used = new bool[sectors];
                foreach (var v in ring)
                {
                    var p = inverse*(v-origin);
                    float radius = new Vector2(p.x,p.z).magnitude;
                    if (Mathf.Abs(p.y-h)>eps || Mathf.Abs(radius-r)>r*0.001f) return null;
                    float sector = Mathf.Atan2(p.z,p.x)*sectors/(2*Mathf.PI);
                    int nearest = Mathf.RoundToInt(sector);
                    int k = (nearest+sectors)%sectors;
                    float offset = sector-nearest;
                    // Permit mildly nonuniform sampling, but each meridian must stay aligned.
                    if (used[k] || Mathf.Abs(offset)>0.25f ||
                        (row>0 && Mathf.Abs(offset-offsets[k])>0.02f)) return null;
                    used[k] = true;
                    if (row==0) offsets[k] = offset;
                    if (!index.TryAdd(v,(row,k))) return null;
                }
                meridian.Add(new(r,h));
                ring = ring.SelectMany(v=>links[v]).Where(v=>!index.ContainsKey(v)).ToHashSet();
            }
            if (ring.Count!=1 || !ring.Contains(end) || !index.TryAdd(end,(levels,-1))) return null;
            meridian.Add(new(0,height*0.5f));
            if (!UnityOpenLathe.Simple(meridian,eps)) return null;

            // Every triangle is either a fan wedge or half an adjacent-sector quad. Check
            // directed edges too: two independently plausible halves can have conflicting diagonals.
            var edges = new HashSet<(int a,int b)>();
            int Id((int row,int sector) p) => p.row*(sectors+1)+p.sector;
            foreach (var f in part.Faces)
            {
                var a = index[points[f.a]];
                var b = index[points[f.b]];
                var c = index[points[f.c]];
                if (a.row!=b.row) (a,b,c) = b.row==c.row ? (b,c,a) : (c,a,b);
                if (a.row!=b.row || a.sector<0 || Mathf.Abs(a.row-c.row)!=1 ||
                    (a.sector+sectors+a.row-c.row)%sectors!=b.sector ||
                    (c.sector>=0 && c.sector!=a.sector && c.sector!=b.sector)) return null;
                int u = Id(a), v = Id(b), w = Id(c);
                if (!edges.Add((u,v)) || !edges.Add((v,w)) || !edges.Add((w,u))) return null;
            }
            foreach (var e in edges)
                if (!edges.Contains((e.b,e.a))) return null;

            var node = new ShapeNode(part.Id,part.Role,"lowpoly/lathe-profile");
            node.Transform.Position = origin.ToForge();
            node.Transform.EulerAngles = rotation.eulerAngles.ToForge();
            node.Parameters["openShell"] = 1;
            node.Parameters["radialSegments"] = Mathf.Min(64,sectors);
            // Poles follow their nearest row axially and retain their original height offset.
            for (int i=1;i<=levels;i++) node.Profile.Add(meridian[i]);
            rows = part.Vertices.Select(i=>Mathf.Clamp(index[points[i]].row,0,levels-1)).ToArray();
            return node;
        }
    }
}
