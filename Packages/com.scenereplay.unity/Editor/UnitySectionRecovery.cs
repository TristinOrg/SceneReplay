using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover a straight prismatic core with sampled bevels at the ends.
    /// Each station is a true mesh section. Extra control points subdivide edges only.
    /// The hybrid keeps the original triangles and seam copies on this cage.</summary>
    internal static class UnitySectionRecovery
    {
        internal static ShapeNode Recover(UnityMeshRegions scan,Part part)
        {
            if (part.Faces.Count<20 || part.Faces.Count>2048) return null;
            var points=part.Vertices.Select(i=>scan.Points[i]).Distinct().ToArray();
            if (points.Length>512) return null;
            var ids=points.Select((p,i)=>(p,i)).ToDictionary(k=>k.p,k=>k.i);
            int Id(int i)=>ids[scan.Points[i]];
            var faces=part.Faces.Select(f=>(a:Id(f.a),b:Id(f.b),c:Id(f.c))).ToArray();
            float tolerance=part.Box.size.magnitude*0.00001f;
            var axes=new List<Vector3>();
            foreach (var n in faces.Select(f=>Vector3.Cross(points[f.b]-points[f.a],points[f.c]-points[f.a]))
                .OrderByDescending(v=>v.sqrMagnitude))
            {
                var axis=n/n.magnitude;
                if (axes.All(old=>Mathf.Abs(Vector3.Dot(old,axis))<0.99999f)) axes.Add(axis);
                if (axes.Count==8) break;
            }
            foreach (var axis in axes)
            {
                var rotation=Quaternion.LookRotation(axis,Mathf.Abs(axis.y)<0.95f ? Vector3.up : Vector3.forward);
                var inverse=Quaternion.Inverse(rotation);
                var local=points.Select(p=>inverse*(p-part.Box.center)).ToArray();
                var depths=new List<float>();
                foreach (var p in local.OrderBy(v=>v.z))
                    if (depths.Count==0 || p.z-depths.Last()>tolerance) depths.Add(p.z);
                if (depths.Count<4 || depths.Count>16) continue;
                int core=Enumerable.Range(0,depths.Count-1).OrderByDescending(i=>depths[i+1]-depths[i]).First();
                if (core==0 || core==depths.Count-2 || depths[core+1]-depths[core]<0.4f*(depths.Last()-depths[0])) continue;
                var sections=new List<List<Vector2>>();
                foreach (var z in depths)
                {
                    var contour=Slice(local,faces,z,tolerance);
                    if (contour==null) break;
                    sections.Add(contour);
                }
                if (sections.Count!=depths.Count) continue;
                var start=sections[core];
                var end=sections[core+1];
                if (start.Count!=end.Count || start.Any(p=>!end.Any(q=>(p-q).magnitude<=tolerance))) continue;
                int width=sections.Max(s=>s.Count);
                if (width>64 || sections.All(s=>s.Count==width)) continue;
                var node=new ShapeNode(part.Id,part.Role,"lowpoly/profile-cage");
                node.Transform.EulerAngles=rotation.eulerAngles.ToForge();
                node.Transform.Position=part.Box.center.ToForge();
                List<Vector2> previous=null;
                for (int i=0;i<sections.Count;i++)
                {
                    var section=sections[i];
                    while (section.Count<width)
                    {
                        int edge=Enumerable.Range(0,section.Count).OrderByDescending(j=>
                            (section[j]-section[(j+1)%section.Count]).sqrMagnitude).First();
                        section.Insert(edge+1,(section[edge]+section[(edge+1)%section.Count])*0.5f);
                    }
                    if (previous!=null)
                    {
                        int shift=Enumerable.Range(0,width).OrderBy(k=>Enumerable.Range(0,width)
                            .Sum(j=>(previous[j]-section[(j+k)%width]).sqrMagnitude)).First();
                        section=section.Skip(shift).Concat(section.Take(shift)).ToList();
                    }
                    node.ProfileCageSections.Add(new(depths[i],section.Select(p=>new ForgeVector2(p.x,p.y)).ToArray()));
                    previous=section;
                }
                return node;
            }
            return null;
        }

        // Intersect a plane through a station with noncoplanar triangles. Key interpolated
        // points by the original edge so neighboring faces cannot disagree by rounding.
        private static List<Vector2> Slice(Vector3[] points,(int a,int b,int c)[] faces,float z,float eps)
        {
            var values=points.Select(p=>(Vector2)p).ToList();
            var edges=new Dictionary<(int,int),int>();
            var links=new Dictionary<int,HashSet<int>>();
            var side=points.Select(p=>Mathf.Abs(p.z-z)<=eps?0:p.z<z?-1:1).ToArray();
            int Cut(int a,int b)
            {
                if (side[a]==0) return a;
                if (side[a]*side[b]>=0) return -1;
                var pair=a<b?(a,b):(b,a);
                if (edges.TryGetValue(pair,out int id)) return id;
                edges[pair]=id=values.Count;
                values.Add(Vector2.Lerp(values[a],values[b],(z-points[a].z)/(points[b].z-points[a].z)));
                return id;
            }
            void Link(int a,int b)
            {
                if (!links.TryGetValue(a,out var neighbors)) links.Add(a,neighbors=new HashSet<int>());
                neighbors.Add(b);
            }
            foreach (var (a,b,c) in faces)
            {
                if (side[a]==0 && side[b]==0 && side[c]==0) continue;
                int x=Cut(a,b), y=Cut(b,c), w=Cut(c,a);
                if (x<0) x=w;
                else if (y<0) y=w;
                if (x<0 || y<0) continue;
                Link(x,y); Link(y,x);
            }
            if (links.Count<3 || links.Values.Any(adj=>adj.Count!=2) ||
                Enumerable.Range(0,points.Length).Any(i=>side[i]==0 && !links.ContainsKey(i))) return null;
            int first=links.Keys.First(), prev=-1, current=first;
            var ring=new List<Vector2>();
            do
            {
                var p=values[current];
                int next=links[current].First(n=>n!=prev);
                if (current<points.Length || prev<0 || Vector2.Distance(p,Nearest(p,values[prev],values[next]))>eps)
                    ring.Add(p);
                prev=current;
                current=next;
                links.Remove(prev);
            } while (current!=first);
            if (links.Count!=0 || ring.Count<3) return null;
            float area=0;
            for (int i=0;i<ring.Count;i++)
            {
                var a=ring[i]; var b=ring[(i+1)%ring.Count];
                area+=a.x*b.y-b.x*a.y;
            }
            if (area<0) ring.Reverse();
            return ring;
        }

        private static Vector2 Nearest(Vector2 p,Vector2 a,Vector2 b)
        {
            var d=b-a;
            return d.sqrMagnitude==0 ? a : a+d*Mathf.Clamp01(Vector2.Dot(p-a,d)/d.sqrMagnitude);
        }
    }
}
