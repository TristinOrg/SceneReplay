using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover a straight stepped shaft from circular rings with slight center and plane drift.
    /// Keep measured residuals and cap fans in the hybrid binding rather than regenerating the surface.</summary>
    internal static class UnityShaftRecovery
    {
        internal static ShapeNode Recover(UnityMeshRegions scan,Part part,out int[] rows)
        {
            rows = null;
            if (part.Faces.Count<48 || part.Faces.Count>16384 || part.Faces.Count%2!=0) return null;
            var points=scan.Points;
            var edges=new HashSet<(Vector3 a,Vector3 b)>();
            var links=new Dictionary<Vector3,List<Vector3>>();
            bool Link(Vector3 a,Vector3 b)
            {
                if (!edges.Add((a,b))) return false;
                if (!links.TryGetValue(a,out var list)) links[a]=list=new List<Vector3>();
                list.Add(b);
                return true;
            }
            foreach (var f in part.Faces)
            {
                var a=points[f.a]; var b=points[f.b]; var c=points[f.c];
                if (!Link(a,b) || !Link(b,c) || !Link(c,a)) return null;
            }
            var boundary=new Dictionary<Vector3,Vector3>();
            foreach (var e in edges)
                if (!edges.Contains((e.b,e.a)) && !boundary.TryAdd(e.a,e.b)) return null;
            bool closed=boundary.Count==0;
            var visited=new HashSet<Vector3>();
            var ring=new HashSet<Vector3>();
            var poles=links.Where(p=>p.Value.Count>8).Select(p=>p.Key).ToArray();
            if (closed)
            {
                // Interior strip vertices have degree at most eight, so two higher-valence
                // vertices uniquely identify the cap fans without guessing a mesh axis.
                if (poles.Length!=2 || links[poles[0]].Count!=links[poles[1]].Count) return null;
                ring.UnionWith(links[poles[0]]);
                visited.UnionWith(poles);
            }
            else
            {
                if (poles.Length!=0 || boundary.Count<16 || boundary.Count>128) return null;
                var start=boundary.Keys.First();
                var cursor=start;
                while (ring.Add(cursor))
                    if (!boundary.TryGetValue(cursor,out cursor)) return null;
                if (!start.Equals(cursor) || ring.Count*2!=boundary.Count) return null;
            }
            int count=ring.Count;
            if (count<8 || count>64 || (links.Count-visited.Count)%count!=0) return null;
            int levels=(links.Count-visited.Count)/count;
            if (levels<4 || levels>128 || part.Faces.Count!=2*count*(closed ? levels : levels-1)) return null;

            var rings=new Vector3[levels][];
            var centers=new Vector3[levels];
            for (int i=0;i<levels;i++)
            {
                if (ring.Count!=count) return null;
                rings[i]=ring.ToArray();
                var basePoint=rings[i][0];
                centers[i]=basePoint+ring.Aggregate(Vector3.zero,(sum,v)=>sum+(v-basePoint))/count;
                visited.UnionWith(ring);
                ring=ring.SelectMany(p=>links[p]).Where(p=>!visited.Contains(p)).ToHashSet();
            }
            if (visited.Count!=links.Count) return null;
            float length=(centers[levels-1]-centers[0]).magnitude;
            if (!float.IsFinite(length) || length<part.Box.size.magnitude*0.8f || length<=0) return null;
            var origin=centers[0];
            var axis=(centers[levels-1]-origin)/length;
            float eps=length*0.000002f;
            if (closed && ((poles[0]-origin).magnitude>eps || (poles[1]-centers[levels-1]).magnitude>eps)) return null;
            var radial=Vector3.ProjectOnPlane(rings[0][0]-origin,axis);
            if (radial.magnitude<=eps) return null;
            radial/=radial.magnitude;
            var side=Vector3.Cross(radial,axis);
            var node=new ShapeNode(part.Id,part.Role,"lowpoly/lathe-profile");
            var index=new Dictionary<Vector3,(int row,int sector)>();
            var ordered=new Vector3[count];
            for (int i=0;i<levels;i++)
            {
                var center=centers[i];
                float radius=rings[i].Average(p=>(p-center).magnitude);
                float height=Vector3.Dot(center-origin,axis);
                if (radius<=eps*100 || radius>length/6 ||
                    Vector3.ProjectOnPlane(center-origin,axis).magnitude>0.075f*radius) return null;
                // Preserve a radial shoulder as two controls at one height.
                if (i>0)
                {
                    float previous=node.Profile[i-1].Y;
                    if (height<previous-eps) return null;
                    if (Mathf.Abs(height-previous)<=eps) height=previous;
                }
                var used=new bool[count];
                foreach (var point in rings[i])
                {
                    var offset=point-center;
                    if (Mathf.Abs(offset.magnitude-radius)>0.0015f*radius) return null;
                    float angle=Mathf.Atan2(Vector3.Dot(offset,side),Vector3.Dot(offset,radial));
                    float sector=angle*count/(2*Mathf.PI);
                    int nearest=Mathf.RoundToInt(sector);
                    int k=(nearest+count)%count;
                    if (used[k] || Mathf.Abs(nearest-sector)>0.02f) return null;
                    used[k]=true;
                    ordered[k]=offset;
                    index.Add(point,(i,k));
                }
                var normal=Vector3.zero;
                for (int k=0;k<count;k++) normal+=Vector3.Cross(ordered[(k+1)%count],ordered[k]);
                if (normal.magnitude<=eps*eps) return null;
                normal/=normal.magnitude;
                if (Vector3.Dot(normal,axis)<Mathf.Cos(2.5f*Mathf.Deg2Rad) ||
                    ordered.Any(p=>Mathf.Abs(Vector3.Dot(p,normal))>0.001f*radius)) return null;
                node.Profile.Add(new(radius,height));
            }
            if (!UnityOpenLathe.Simple(node.Profile,eps)) return null;
            if (closed)
            {
                index.Add(poles[0],(-1,-1));
                index.Add(poles[1],(levels,-1));
            }
            // Each side of each station edge owns exactly one wedge. A change of diagonal
            // is harmless, but the opposite vertex must belong to the same angular cell.
            var cells=new HashSet<(int row,int sector,bool upper)>();
            foreach (var f in part.Faces)
            {
                var a=index[points[f.a]]; var b=index[points[f.b]]; var c=index[points[f.c]];
                if (a.row!=b.row) (a,b,c)=b.row==c.row ? (b,c,a) : (c,a,b);
                if (a.row!=b.row || a.sector<0 || Math.Abs(a.row-c.row)!=1 ||
                    (a.sector+count+a.row-c.row)%count!=b.sector ||
                    (c.sector>=0 && c.sector!=a.sector && c.sector!=b.sector) ||
                    !cells.Add((a.row,a.sector,a.row>c.row))) return null;
            }
            node.Parameters["openShell"]=1;
            node.Parameters["radialSegments"]=count;
            node.Transform.Position=origin.ToForge();
            node.Transform.EulerAngles=Quaternion.LookRotation(side,axis).eulerAngles.ToForge();
            rows=part.Vertices.Select(i=>Mathf.Clamp(index[points[i]].row,0,levels-1)).ToArray();
            return node;
        }
    }
}
