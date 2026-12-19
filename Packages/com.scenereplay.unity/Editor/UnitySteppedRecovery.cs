using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part=SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover the sides of a straight channel with inset end walls.
    /// A single plane on a shoulder can branch. Follow corresponding triangle edges
    /// through each open slab instead, keeping separate profiles on either side.</summary>
    internal static class UnitySteppedRecovery
    {
        private sealed class Strip
        {
            internal List<Vector2> Start=new();
            internal List<Vector2> End=new();
        }

        internal static ShapeNode Recover(UnityMeshRegions scan,Part part)
        {
            if (part.Faces.Count<24 || part.Faces.Count>512) return null;
            var points=part.Vertices.Select(i=>scan.Points[i]).Distinct().ToArray();
            var ids=points.Select((p,i)=>(p,i)).ToDictionary(k=>k.p,k=>k.i);
            int Id(int i)=>ids[scan.Points[i]];
            var faces=part.Faces.Select(f=>(a:Id(f.a),b:Id(f.b),c:Id(f.c))).ToArray();
            float eps=part.Box.size.magnitude*1e-5f;
            // Long side edges give the extrusion axis even when the ends are oblique.
            var axes=new List<Vector3> { Vector3.right,Vector3.up,Vector3.forward };
            var edges=faces.SelectMany(f=>new[] {points[f.a]-points[f.b],points[f.b]-points[f.c],points[f.c]-points[f.a]});
            foreach (var edge in edges.OrderByDescending(e=>e.sqrMagnitude))
            {
                var axis=edge.normalized;
                if (axis.sqrMagnitude<0.99f) continue;
                if (axes.All(old=>Mathf.Abs(Vector3.Dot(axis,old))<0.999999f)) axes.Add(axis);
                if (axes.Count==12) break;
            }
            var options=new List<(Quaternion rotation,Vector3[] local,List<float> levels,float score)>();
            foreach (var axis in axes) Consider(axis,false);
            void Consider(Vector3 axis,bool skew)
            {
                var rotation=Quaternion.LookRotation(axis,Mathf.Abs(axis.y)<0.95f?Vector3.up:Vector3.forward);
                var inverse=Quaternion.Inverse(rotation);
                var local=points.Select(p=>inverse*(p-part.Box.center)).ToArray();
                var levels=new List<float>();
                foreach (var p in local.OrderBy(v=>v.z))
                    if (levels.Count==0 || p.z-levels.Last()>eps) levels.Add(p.z);
                if (levels.Count<6 || levels.Count>(skew?64:24)) return;
                int core=Enumerable.Range(0,levels.Count-1).OrderByDescending(i=>levels[i+1]-levels[i]).First();
                float score=(levels[core+1]-levels[core])/(levels.Last()-levels[0]);
                if (core<2 || core+3>=levels.Count || score<0.65f) return;
                if (!skew && (local.Count(p=>p.z-levels[0]<=eps)<3 || local.Count(p=>levels.Last()-p.z<=eps)<3))
                {
                    // An end reduced to a point or edge can cross a complete planar shoulder
                    // at once. Use a slight oblique cut so its contour advances progressively.
                    var tangent=Vector3.ProjectOnPlane(Mathf.Abs(axis.y)<0.95f?Vector3.up:Vector3.right,axis).normalized;
                    Consider((axis+0.005f*tangent).normalized,true);
                    return;
                }
                // Cap-only interior samples have no incident crossing edge. An alternate
                // working axis can expose them as true section vertices.
                var supported=new bool[local.Length];
                void Support(int a,int b)
                {
                    if (Mathf.Abs(local[a].z-local[b].z)>eps) supported[a]=supported[b]=true;
                }
                foreach (var face in faces)
                {
                    Support(face.a,face.b); Support(face.b,face.c); Support(face.c,face.a);
                }
                if (supported.All(b=>b)) options.Add((rotation,local,levels,score));
            }
            foreach (var option in options.OrderByDescending(o=>o.score))
            {
                var depths=option.levels;
                var strips=new List<Strip>();
                for (int i=0;i<depths.Count-1;i++)
                {
                    var strip=Trace(option.local,faces,depths[i],depths[i+1],eps);
                    if (strip==null) break;
                    strips.Add(strip);
                }
                if (strips.Count+1!=depths.Count) continue;
                var node=new ShapeNode(part.Id,part.Role,"lowpoly/profile-cage");
                node.Transform.EulerAngles=option.rotation.eulerAngles.ToForge();
                node.Transform.Position=part.Box.center.ToForge();
                int width=strips.Max(s=>s.Start.Count);
                void Add(float z,List<Vector2> ring)=>node.ProfileCageSections.Add(new(z,
                    ring.Select(p=>new ForgeVector2(p.x,p.y)).ToArray()));
                List<Vector2> previous=null;
                for (int i=0;i<strips.Count;i++)
                {
                    var a=strips[i].Start;
                    var b=strips[i].End;
                    while (a.Count<width)
                    {
                        int j=Enumerable.Range(0,a.Count).OrderByDescending(k=>
                            (a[k]-a[(k+1)%a.Count]).sqrMagnitude+(b[k]-b[(k+1)%b.Count]).sqrMagnitude).First();
                        a.Insert(j+1,(a[j]+a[(j+1)%a.Count])*0.5f);
                        b.Insert(j+1,(b[j]+b[(j+1)%b.Count])*0.5f);
                    }
                    if (previous!=null)
                    {
                        int shift=Enumerable.Range(0,width).OrderBy(k=>Enumerable.Range(0,width)
                            .Sum(j=>(previous[j]-a[(j+k)%width]).sqrMagnitude)).First();
                        a=a.Skip(shift).Concat(a.Take(shift)).ToList();
                        b=b.Skip(shift).Concat(b.Take(shift)).ToList();
                    }
                    // Offset coincident stations within the surface binding tolerance. Exact
                    // face buffers are retained, including the triangles on the shoulder.
                    float dz=Mathf.Min(eps*0.3f,(depths[i+1]-depths[i])*0.1f);
                    if (i==0) Add(depths[i],Cap(a,b,eps));
                    Add(depths[i]+dz,a);
                    Add(depths[i+1]-dz,b);
                    if (i==strips.Count-1) Add(depths[i+1],Cap(b,a,eps));
                    previous=b;
                }
                return node;
            }
            return null;
        }

        // A dense strip contains almost coincident samples at a fan tip. Triangulate
        // the end cap from the actual corner loop, redistributing redundant samples.
        private static List<Vector2> Cap(List<Vector2> ring,List<Vector2> neighbor,float eps)
        {
            var result=new List<Vector2>();
            foreach (var p in ring)
                if (result.Count==0 || (result.Last()-p).magnitude>eps*3) result.Add(p);
            if (result.Count>1 && (result[0]-result.Last()).magnitude<=eps*3) result.RemoveAt(result.Count-1);
            if (result.Count<3)
                return ring.Select((p,i)=>Vector2.Lerp(p,neighbor[i],0.05f)).ToList();
            while (result.Count<ring.Count)
            {
                int j=Enumerable.Range(0,result.Count).OrderByDescending(k=>
                    (result[k]-result[(k+1)%result.Count]).sqrMagnitude).First();
                result.Insert(j+1,(result[j]+result[(j+1)%result.Count])*0.5f);
            }
            int shift=Enumerable.Range(0,ring.Count).OrderBy(k=>Enumerable.Range(0,ring.Count)
                .Sum(j=>(ring[j]-result[(j+k)%ring.Count]).sqrMagnitude)).First();
            return result.Skip(shift).Concat(result.Take(shift)).ToList();
        }

        // Crossing edges form one cycle for a solid swept contour. Every pair of
        // neighboring edge samples bounds a patch of precisely one input triangle.
        private static Strip Trace(Vector3[] points,(int a,int b,int c)[] faces,float lo,float hi,float eps)
        {
            var contour=new Strip();
            var edges=new Dictionary<(int,int),int>();
            var links=new List<List<int>>();
            int Cut(int a,int b)
            {
                if (points[a].z>points[b].z) (a,b)=(b,a);
                if (points[a].z>lo+eps || points[b].z<hi) return -1;
                if (edges.TryGetValue((a,b),out int index)) return index;
                var p=points[a]; var q=points[b];
                float f=p.z>=lo-eps ? 0 : (lo-p.z)/(q.z-p.z);
                float g=q.z<=hi+eps ? 1 : (hi-p.z)/(q.z-p.z);
                var left=Vector2.Lerp(p,q,f);
                var right=Vector2.Lerp(p,q,g);
                float inset=Mathf.Min(0.001f,eps/Mathf.Max(eps,(right-left).magnitude));
                contour.Start.Add(Vector2.Lerp(left,right,inset));
                contour.End.Add(Vector2.Lerp(right,left,inset));
                links.Add(new List<int>());
                edges.Add((a,b),index=edges.Count);
                return index;
            }
            foreach (var (a,b,c) in faces)
            {
                int x=Cut(a,b), y=Cut(b,c), z=Cut(c,a);
                if (x<0) x=z;
                else if (y<0) y=z;
                if (x<0 || y<0) continue;
                links[x].Add(y); links[y].Add(x);
            }
            if (links.Count<3 || links.Count>64 || links.Any(row=>row.Count!=2)) return null;
            var result=new Strip();
            float area=0;
            int current=0,prev=-1;
            do
            {
                int next=links[current].First(j=>j!=prev);
                result.Start.Add(contour.Start[current]);
                result.End.Add(contour.End[current]);
                var a=contour.Start[current]+contour.End[current];
                var b=contour.Start[next]+contour.End[next];
                area+=a.x*b.y-a.y*b.x;
                prev=current;
                current=next;
            } while (current!=0);
            if (result.Start.Count!=links.Count || Mathf.Abs(area)<eps*eps) return null;
            if (area<0) { result.Start.Reverse(); result.End.Reverse(); }
            return result;
        }
    }
}
