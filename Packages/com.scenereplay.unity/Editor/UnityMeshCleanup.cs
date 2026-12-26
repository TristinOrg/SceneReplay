using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Fix indexed face lists and reduce planar detail without moving seam or boundary vertices.</summary>
    public static class UnityMeshCleanup
    {
        private sealed class Face
        {
            internal int Slot,A,B,C;
            internal Face(int slot,int a,int b,int c) { Slot=slot; A=a; B=b; C=c; }
            internal Vector3 Cross(Vector3[] p)=>Vector3.Cross(p[B]-p[A],p[C]-p[A]);
            internal Face Replace(int from,int to)=>new(Slot,A==from?to:A,B==from?to:B,C==from?to:C);
            internal bool Repeated=>A==B || B==C || C==A;
            internal (int,int,int) Ordered()=>A<B && A<C ? (A,B,C) : B<C ? (B,C,A) : (C,A,B);
        }

        private sealed class Edge
        {
            internal int First,Second=-1;
            internal bool Forward,Same;
        }

        private static Dictionary<(int,int),Edge> Edges(List<Face> faces)
        {
            var edges=new Dictionary<(int,int),Edge>();
            void Add(int i,int x,int y)
            {
                var key=x<y?(x,y):(y,x);
                if (!edges.TryGetValue(key,out var edge))
                    edges[key]=new Edge { First=i,Forward=x<y };
                else
                {
                    edge.Second=edge.Second==-1?i:-2;
                    edge.Same=edge.Forward==(x<y);
                }
            }
            for (int i=0;i<faces.Count;i++)
            {
                var f=faces[i];
                Add(i,f.A,f.B); Add(i,f.B,f.C); Add(i,f.C,f.A);
            }
            return edges;
        }

        // Minimize the number of local flips in each orientable connected component.
        // Absolute outwardness cannot be inferred for open surfaces or intentional double-sided sheets.
        private static int Orient(List<Face> faces,bool repair)
        {
            var adjacent=new List<(int face,bool xor)>[faces.Count];
            foreach (var edge in Edges(faces).Values)
            {
                if (edge.Second<0) continue;
                if (edge.Same && !repair) throw new ArgumentException("shape.cleanup.winding: enable repair.");
                (adjacent[edge.First]??=new()).Add((edge.Second,edge.Same));
                (adjacent[edge.Second]??=new()).Add((edge.First,edge.Same));
            }
            int flips=0;
            var state=new bool?[faces.Count];
            for (int start=0;start<faces.Count;start++)
            {
                if (state[start].HasValue || adjacent[start]==null) continue;
                state[start]=false;
                var component=new List<int>{start};
                for (int j=0;j<component.Count;j++)
                {
                    int i=component[j];
                    foreach (var (k,invert) in adjacent[i])
                    {
                        bool next=state[i].Value^invert;
                        if (state[k].HasValue && state[k]!=next)
                            throw new ArgumentException("shape.cleanup.winding: non-orientable component.");
                        if (state[k].HasValue) continue;
                        state[k]=next;
                        component.Add(k);
                    }
                }
                bool reverse=component.Count(i=>state[i].Value)*2>component.Count;
                foreach (int i in component)
                {
                    if (state[i].Value==reverse) continue;
                    var f=faces[i];
                    (f.B,f.C)=(f.C,f.B);
                    flips++;
                }
            }
            return flips;
        }

        private static List<Face> Simplify(List<Face> faces,Vector3[] points,int goal,float maxError,out float worst)
        {
            var incident=new List<Face>[points.Length];
            var neighbors=new HashSet<int>[points.Length];
            var locked=new bool[points.Length];
            var singular=new bool[points.Length];
            var positions=new Dictionary<Vector3,int>();
            void Vertex(int a,int b,int c,Face f)
            {
                (incident[a]??=new List<Face>()).Add(f);
                (neighbors[a]??=new HashSet<int>()).Add(b);
                neighbors[a].Add(c);
            }
            foreach (var f in faces)
            {
                Vertex(f.A,f.B,f.C,f); Vertex(f.B,f.C,f.A,f); Vertex(f.C,f.A,f.B,f);
            }
            for (int i=0;i<points.Length;i++)
            {
                if (incident[i]==null) continue;
                if (!positions.TryAdd(points[i],i)) locked[i]=locked[positions[points[i]]]=true;
                if (incident[i].Count>32) locked[i]=true;
            }
            foreach (var pair in Edges(faces))
            {
                var e=pair.Value;
                if (e.Second==-2) singular[pair.Key.Item1]=singular[pair.Key.Item2]=true;
                var a=faces[e.First];
                bool crease=e.Second<0 || e.Same || a.Slot!=faces[e.Second].Slot;
                if (!crease)
                {
                    var n=a.Cross(points);
                    var m=faces[e.Second].Cross(points);
                    crease=Vector3.Dot(n/n.magnitude,m/m.magnitude)<0.8660254f;
                }
                if (crease) locked[pair.Key.Item1]=locked[pair.Key.Item2]=true;
            }
            // Only consider complete manifold fans. Check the link condition, duplicates, orientation
            // and maximum departure from the original face planes for every proposed endpoint collapse.
            bool Candidate(int from,int to,out float error)
            {
                error=0;
                if (incident[to].Count>32 || neighbors[from].Count(k=>neighbors[to].Contains(k))!=2) return false;
                int removed=0;
                foreach (var f in incident[from])
                {
                    var mapped=f.Replace(from,to);
                    var before=f.Cross(points);
                    float distance=Mathf.Abs(Vector3.Dot(points[to]-points[from],before))/before.magnitude;
                    if (!float.IsFinite(distance) || distance>maxError) return false;
                    error=Mathf.Max(error,distance);
                    if (mapped.Repeated) { removed++; continue; }
                    var after=mapped.Cross(points);
                    float dot=Vector3.Dot(before,after);
                    if (!float.IsFinite(dot) || dot<=before.sqrMagnitude*1e-6f) return false;
                    var (x,y,z)=mapped.Ordered();
                    foreach (var opposite in incident[to])
                    {
                        var key=opposite.Ordered();
                        if (key==(x,y,z) || key==(x,z,y)) return false;
                    }
                }
                return removed==2;
            }
            var candidates=new List<(float error,float length,int from,int to)>();
            for (int i=0;i<points.Length;i++)
            {
                if (incident[i]==null || locked[i] || neighbors[i].Count!=incident[i].Count ||
                    neighbors[i].Any(k=>singular[k])) continue;
                // Reject disconnected fans sharing a single index (bow-tie vertices).
                var link=new HashSet<int>{neighbors[i].First()};
                bool grew;
                do
                {
                    grew=false;
                    foreach (var f in incident[i])
                    {
                        int a=f.A==i?f.B:f.A,b=f.C==i?f.B:f.C;
                        if (link.Contains(a) || link.Contains(b)) { grew|=link.Add(a); grew|=link.Add(b); }
                    }
                } while (grew);
                if (link.Count!=neighbors[i].Count) continue;
                foreach (int j in neighbors[i])
                    if (Candidate(i,j,out float error)) candidates.Add((error,(points[i]-points[j]).sqrMagnitude,i,j));
            }
            candidates.Sort();
            var map=Enumerable.Range(0,points.Length).ToArray();
            var reserved=new bool[points.Length];
            int count=faces.Count;
            worst=0;
            foreach (var (error,_,from,to) in candidates)
            {
                if (count-2<goal) break;
                // One independent pass bounds total error. A second ticket can reduce the result further.
                if (reserved[from] || reserved[to] || neighbors[from].Any(k=>reserved[k])) continue;
                map[from]=to;
                reserved[from]=true;
                foreach (int k in neighbors[from]) reserved[k]=true;
                count-=2;
                worst=Mathf.Max(worst,error);
            }
            var result=new List<Face>(count);
            foreach (var f in faces)
            {
                var next=new Face(f.Slot,map[f.A],map[f.B],map[f.C]);
                if (!next.Repeated) result.Add(next);
            }
            if (result.Count!=count) throw new InvalidOperationException("shape.cleanup.conflict: overlapping collapses.");
            return result;
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityEditPreview.Clear();
            Fields(request,"focus","repair","ratio","maxError");
            if (request["repair"]!=null && request["repair"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.cleanup.repair: expected boolean.");
            bool repair=(bool?)request["repair"]??false;
            float ratio=request["ratio"]==null?1:Number(request["ratio"],0.1f,1);
            if (!repair && ratio==1 || ratio==1 && request["maxError"]!=null)
                throw new ArgumentException("shape.cleanup.request: choose repair or reduction.");
            var target=new Target(root,request["focus"]);
            var mesh=target.Mesh;
            var points=mesh.vertices;
            if (points.Any(p=>!float.IsFinite(p.sqrMagnitude))) throw new ArgumentException("shape.cleanup.point: invalid coordinates.");
            float limit=request["maxError"]==null?mesh.bounds.size.magnitude*1e-5f:Number(request["maxError"],0,1e6f);
            var faces=new List<Face>();
            int duplicates=0,degenerate=0;
            for (int slot=0;slot<mesh.subMeshCount;slot++)
            {
                var seen=new HashSet<(int,int,int)>();
                var indices=mesh.GetTriangles(slot);
                for (int j=0;j<indices.Length;j+=3)
                {
                    var f=new Face(slot,indices[j],indices[j+1],indices[j+2]);
                    float area=f.Cross(points).sqrMagnitude;
                    if (!float.IsFinite(area)) throw new ArgumentException("shape.cleanup.face: non-finite area.");
                    if (area==0) degenerate++;
                    else if (!seen.Add(f.Ordered())) duplicates++;
                    else faces.Add(f);
                }
            }
            if (!repair && duplicates+degenerate>0) throw new ArgumentException("shape.cleanup.invalid: enable repair.");
            int input=faces.Count+duplicates+degenerate;
            if (faces.Count==0) throw new ArgumentException("shape.cleanup.empty: no valid faces.");
            int flipped=Orient(faces,repair);
            int goal=Mathf.CeilToInt(faces.Count*ratio);
            float worst=0;
            if (goal<faces.Count) faces=Simplify(faces,points,goal,limit,out worst);
            if (flipped==0 && input==faces.Count) throw new ArgumentException("shape.cleanup.unchanged: no admissible change.");
            var edges=Edges(faces);
            if (edges.Values.Any(e=>e.Second>=0 && e.Same))
                throw new InvalidOperationException("shape.cleanup.winding: inconsistent result.");
            var report=new JObject { ["beforeTriangles"]=input,["afterTriangles"]=faces.Count,
                ["degenerateRemoved"]=degenerate,["duplicatesRemoved"]=duplicates,["flipped"]=flipped,
                ["targetTriangles"]=goal,["maxPlaneError"]=worst,["boundaryEdges"]=edges.Values.Count(e=>e.Second==-1),
                ["nonManifoldEdges"]=edges.Values.Count(e=>e.Second==-2) };
            return target.Stage(report,copy=>
            {
                var slots=Enumerable.Range(0,mesh.subMeshCount).Select(_=>new List<int>()).ToArray();
                foreach (var f in faces)
                {
                    var indices=slots[f.Slot];
                    int offset=mesh.GetSubMesh(f.Slot).baseVertex;
                    indices.Add(f.A-offset); indices.Add(f.B-offset); indices.Add(f.C-offset);
                }
                for (int i=0;i<slots.Length;i++) copy.SetTriangles(slots[i],i,false,mesh.GetSubMesh(i).baseVertex);
                if (flipped>0)
                {
                    copy.RecalculateNormals();
                    if (copy.tangents.Length>0 && copy.uv.Length>0) copy.RecalculateTangents();
                }
                // Keep vertex numbering, seam data, UVs and colors untouched even for unused vertices.
            });
        }
    }
}
