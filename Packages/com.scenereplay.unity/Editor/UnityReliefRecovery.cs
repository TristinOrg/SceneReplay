using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part=SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Measure the radial envelope of a part with repeated ribs or lobes.
    /// Every sector must agree under rotation. The source retains its relief, seams and
    /// inner walls. One radius scales the entire corresponding transverse station.</summary>
    internal static class UnityReliefRecovery
    {
        private const float Epsilon=1e-5f;

        // For three or more equal sectors the two transverse covariance eigenvalues
        // coincide. Removing the trace gives eigenvalues (2k,-k,-k). Its square minus
        // k²I is rank one and gives the axial direction without choosing a mesh axis.
        private static Vector3 Axis(Vector3[] points)
        {
            var x=Vector3.zero;
            var y=Vector3.zero;
            var z=Vector3.zero;
            foreach (var p in points) { x+=p*p.x; y+=p*p.y; z+=p*p.z; }
            float trace=x.x+y.y+z.z;
            x.x-=trace/3; y.y-=trace/3; z.z-=trace/3;
            float k2=(x.sqrMagnitude+y.sqrMagnitude+z.sqrMagnitude)/6;
            if (k2<trace*trace*1e-5f) return Vector3.zero;
            Vector3 Project(Vector3 u)=>new(Vector3.Dot(x,u),Vector3.Dot(y,u),Vector3.Dot(z,u));
            var row=new[] { Project(x)-Vector3.right*k2,Project(y)-Vector3.up*k2,Project(z)-Vector3.forward*k2 }
                .OrderByDescending(v=>v.sqrMagnitude).First();
            return row/row.magnitude;
        }

        internal static ShapeNode Recover(UnityMeshRegions scan,Part part,bool closed,out int[] rows,out int sectors)
        {
            rows=null;
            sectors=0;
            if (part.Faces.Count<96 || part.Faces.Count>4096) return null;
            var src=part.Vertices.Select(i=>scan.Points[i]).Distinct().ToArray();
            var ids=src.Select((p,i)=>(p,i)).ToDictionary(e=>e.p,e=>e.i);
            int Id(int i)=>ids[scan.Points[i]];
            float scale=part.Box.size.magnitude;
            if (!float.IsFinite(scale) || scale<=0) return null;
            var center=part.Box.center;
            var origin=center+new Vector3(src.Average(p=>p.x-center.x),src.Average(p=>p.y-center.y),src.Average(p=>p.z-center.z));
            var points=src.Select(p=>(p-origin)/scale).ToArray();
            var axis=Axis(points);
            if (!(axis.sqrMagnitude>0.99f)) return null;
            var heights=points.Select(p=>Vector3.Dot(p,axis)).ToArray();
            var radial=points.Select((p,i)=>p-axis*heights[i]).ToArray();
            var radii=radial.Select(p=>p.magnitude).ToArray();
            float largest=radii.Max();
            if (largest<0.005f || heights.Max()-heights.Min()<0.05f*largest) return null;
            var poles=Enumerable.Range(0,points.Length).Where(i=>radii[i]<Epsilon).ToArray();
            if (poles.Length!=(closed?2:0)) return null;

            // Group only the small axial residuals on a bevel, never a chain of
            // dense samples spanning a long section of the part.
            var levels=new List<List<int>>();
            var station=new int[points.Length];
            foreach (int i in Enumerable.Range(0,points.Length).OrderBy(i=>heights[i]))
            {
                if (levels.Count==0 || heights[i]-heights[levels.Last().Last()]>largest*0.005f)
                    levels.Add(new List<int>());
                var level=levels.Last();
                if (level.Count>0 && heights[i]-heights[level[0]]>largest*0.01f) return null;
                level.Add(i);
                station[i]=levels.Count-1;
            }
            int last=levels.Count-1;
            if (last<3 || last>63 || closed && (!poles.Any(i=>station[i]==0) || !poles.Any(i=>station[i]==last))) return null;
            var counts=levels.Select(g=>g.Count(i=>radii[i]>=Epsilon)).ToArray();
            // A regular lattice must pass the dedicated strip tests, including twist
            // and meridian validation. This fallback requires a change of resolution.
            if (counts.Min()<8 || counts.Distinct().Count()<2) return null;

            var normals=new Dictionary<(int a,int b),Vector3>();
            foreach (var f in part.Faces)
            {
                int a=Id(f.a), b=Id(f.b), c=Id(f.c);
                var n=Vector3.Cross(points[b]-points[a],points[c]-points[a]);
                if (!(n.sqrMagnitude>1e-20f)) return null;
                n/=n.magnitude;
                if (!normals.TryAdd((a,b),n) || !normals.TryAdd((b,c),n) || !normals.TryAdd((c,a),n)) return null;
            }
            var boundary=new Dictionary<int,int>();
            foreach (var (a,b) in normals.Keys)
            {
                if (normals.ContainsKey((b,a))) continue;
                if (closed || station[a]!=station[b] || station[a]!=0 && station[a]!=last ||
                    !boundary.TryAdd(a,b)) return null;
            }
            if (part.Faces.Count!=2*points.Length-boundary.Count-(closed?4:0)) return null;
            if (!closed)
            {
                // Exactly one planar, consistently wound opening at either end.
                foreach (int end in new[]{0,last})
                {
                    var rim=boundary.Keys.Where(i=>station[i]==end).ToArray();
                    if (rim.Length<8 || rim.Max(i=>heights[i])-rim.Min(i=>heights[i])>Epsilon) return null;
                    var visited=new HashSet<int>();
                    int start=rim[0], i=start;
                    float total=0;
                    while (visited.Add(i))
                    {
                        if (!boundary.TryGetValue(i,out int j)) return null;
                        float angle=Vector3.SignedAngle(radial[i],radial[j],axis)*(end==0?1:-1);
                        if (!(angle>0 && angle<65)) return null;
                        total+=angle;
                        i=j;
                    }
                    if (i!=start || visited.Count!=rim.Length || Mathf.Abs(total-360)>0.1f) return null;
                }
            }

            // Ignore only flat triangulation diagonals. Every boundary and every
            // bend must have an oriented counterpart with the same surface normal.
            var seams=new Dictionary<(int a,int b),Vector3>();
            foreach (var pair in normals)
            {
                var (a,b)=pair.Key;
                if (normals.TryGetValue((b,a),out var other) && Vector3.Dot(other,pair.Value)>0.99999f) continue;
                if (Vector3.Dot(radial[a],radial[b])<0.7f*radii[a]*radii[b] &&
                    radii[a]>=Epsilon && radii[b]>=Epsilon) return null;
                seams.Add(pair.Key,pair.Value);
            }
            var cells=new Dictionary<Vector3Int,List<int>>();
            Vector3Int Cell(Vector3 v)=>Vector3Int.FloorToInt(v/Epsilon);
            for (int i=0;i<points.Length;i++)
            {
                var key=Cell(points[i]);
                if (!cells.TryGetValue(key,out var list)) cells.Add(key,list=new List<int>());
                list.Add(i);
            }
            int budget=1000000;
            bool Matches(int count)
            {
                var turn=Quaternion.AngleAxis(360f/count,axis);
                var rotated=new int[points.Length];
                var used=new HashSet<int>();
                for (int i=0;i<points.Length;i++)
                {
                    var p=turn*points[i];
                    var cell=Cell(p);
                    int found=-1;
                    for (int x=-1;x<=1;x++)
                    for (int y=-1;y<=1;y++)
                    for (int z=-1;z<=1;z++)
                    {
                        if (--budget<0) return false;
                        if (!cells.TryGetValue(cell+new Vector3Int(x,y,z),out var list)) continue;
                        foreach (int j in list)
                        {
                            if (--budget<0) return false;
                            if ((p-points[j]).sqrMagnitude>Epsilon*Epsilon) continue;
                            if (found!=-1) return false;
                            found=j;
                        }
                    }
                    if (found<0 || station[found]!=station[i] || !used.Add(found)) return false;
                    rotated[i]=found;
                }
                foreach (var pair in seams)
                {
                    var (a,b)=pair.Key;
                    // A nearly flat fold may straddle the rounding threshold in its
                    // counterpart. Compare the actual directed face on every turn.
                    if (!normals.TryGetValue((rotated[a],rotated[b]),out var next) ||
                        Vector3.Dot(turn*pair.Value,next)<0.999f) return false;
                }
                return true;
            }
            for (int n=Math.Min(32,counts.Min());n>=3;n--)
                if (counts.All(c=>c%n==0) && Matches(n)) { sectors=n; break; }
            if (sectors==0) return null;
            var node=new ShapeNode(part.Id,part.Role,"lowpoly/lathe-profile");
            node.Transform.Position=origin.ToForge();
            node.Transform.Scale=new(scale,scale,scale);
            node.Transform.EulerAngles=Quaternion.LookRotation(Vector3.Cross(radial[Array.IndexOf(radii,largest)],axis),axis)
                .eulerAngles.ToForge();
            node.Parameters["radialSegments"]=sectors*Mathf.Max(1,Mathf.Min(64,counts.Max())/sectors);
            node.Parameters["openShell"]=1;
            foreach (var level in levels) node.Profile.Add(new(level.Max(i=>radii[i]),level.Average(i=>heights[i])));
            rows=part.Vertices.Select(i=>station[Id(i)]).ToArray();
            return node;
        }
    }
}
