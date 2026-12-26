using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Part=SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Fit bent tubes by walking the actual ring strips. Keep flattened ends and UV splits
    /// as local coordinates relative to a parallel-transported editable cross section.</summary>
    internal sealed class UnityTubeRecovery
    {
        private const int Width=16;
        private Vector3[] centers,samples;
        private int[] stations,keys;
        private Vector3[] weights;
        private float radius;

        internal static ShapeNode Recover(UnityMeshRegions scan,Part part,bool closed)
        {
            if (part.Faces.Count<80 || part.Faces.Count>8192) return null;
            var points=scan.Points;
            var links=new Dictionary<Vector3,HashSet<Vector3>>();
            bool Edge(Vector3 a,Vector3 b)
            {
                if (!links.TryGetValue(a,out var neighbors)) links.Add(a,neighbors=new HashSet<Vector3>());
                return neighbors.Add(b);
            }
            foreach (var f in part.Faces)
            {
                var a=points[f.a]; var b=points[f.b]; var c=points[f.c];
                if (!Edge(a,b) || !Edge(b,c) || !Edge(c,a)) return null;
            }
            Vector3 start=default,end=default;
            HashSet<Vector3> ring;
            if (closed)
            {
                var poles=links.Where(k=>k.Value.Count>=8).Select(k=>k.Key).Take(3).ToArray();
                if (poles.Length!=2) return null;
                start=poles[0]; end=poles[1];
                ring=links[start];
                if (links[end].Count!=ring.Count) return null;
            }
            else
            {
                var boundary=new Dictionary<Vector3,Vector3>();
                foreach (var (p,neighbors) in links)
                foreach (var q in neighbors)
                    if (!links[q].Contains(p) && !boundary.TryAdd(p,q)) return null;
                if (boundary.Count<16 || boundary.Count>128) return null;
                var first=boundary.Keys.First();
                var cursor=first;
                ring=new HashSet<Vector3>();
                while (ring.Add(cursor)) if (!boundary.TryGetValue(cursor,out cursor)) return null;
                if (!cursor.Equals(first) || ring.Count*2!=boundary.Count) return null;
            }
            int width=ring.Count;
            if (width<8 || width>64) return null;
            var rows=new Dictionary<Vector3,int>();
            var loops=new List<HashSet<Vector3>>();
            if (closed) rows[start]=-1;
            while (ring.Count==width)
            {
                if (loops.Count>=128) return null;
                foreach (var p in ring) rows.Add(p,loops.Count);
                loops.Add(ring);
                ring=ring.SelectMany(p=>links[p]).Where(p=>!rows.ContainsKey(p)).ToHashSet();
            }
            int count=loops.Count;
            if (count<6 || part.Faces.Count!=2*width*(count-(closed?0:1))) return null;
            if (closed)
            {
                if (ring.Count!=1 || !ring.Contains(end) || !rows.TryAdd(end,count)) return null;
            }
            if (rows.Count!=links.Count) return null;

            var centers=loops.Select(s=>part.Box.center+s.Aggregate(Vector3.zero,(sum,p)=>sum+(p-part.Box.center))/width).ToArray();
            var axes=new Vector3[count];
            var sizes=new float[count];
            int round=0;
            bool oblique=false;
            for (int i=0;i<count;i++)
            {
                var d=centers[Math.Min(count-1,i+1)]-centers[Math.Max(0,i-1)];
                if (d.sqrMagnitude<1e-6f) return null;
                axes[i]=d.normalized;
                if (i>0 && Vector3.Dot(axes[i-1],axes[i])<0.6f) return null;
                var r=loops[i].Select(p=>(p-centers[i]).magnitude).ToArray();
                sizes[i]=r.Average();
                if (sizes[i]<=0 || r.Min()<0.2f*r.Max()) return null;
                if (loops[i].Any(p=>Mathf.Abs(Vector3.Dot(p-centers[i],axes[i]))>sizes[i]*0.25f)) oblique=true;
                if (r.Min()>0.92f*r.Max()) round++;
            }
            float radius=sizes.OrderBy(x=>x).ElementAt(count/2);
            bool checkOval=oblique || round*2<count;
            if (checkOval && width%2!=0) return null;
            if (sizes.Min()<0.5f*radius || sizes.Max()>1.3f*radius ||
                axes.All(a=>Vector3.Dot(a,axes[0])>0.92f)) return null;
            if (closed && ((start-centers[0]).magnitude>radius*0.02f ||
                (end-centers[count-1]).magnitude>radius*0.02f)) return null;

            // Every ring must be a single oriented cycle. No bridges across stations,
            // folded fans, or diagonals spanning the opposite side of a bend.
            var next=new Dictionary<Vector3,Vector3>();
            foreach (var face in part.Faces)
            {
                var a=points[face.a]; var b=points[face.b]; var c=points[face.c];
                if (rows[a]!=rows[b]) (a,b,c)=rows[b]==rows[c]?(b,c,a):(c,a,b);
                int j=rows[a], k=rows[c];
                if (j!=rows[b] || j<0 || j>=count || Math.Abs(j-k)!=1) return null;
                if (k>j && !next.TryAdd(a,b)) return null;
                if (!closed && j==count-1 && !next.TryAdd(b,a)) return null;
                if (k<0 || k>=count) continue;
                var mid=(a+b)*0.5f-centers[j];
                if (Vector3.Dot(mid.normalized,(c-centers[k]).normalized)<0.55f) return null;
            }
            for (int j=0;j<count;j++)
            {
                var first=loops[j].First();
                var a=first;
                var rim=checkOval ? new Vector3[width] : null;
                float sum=0;
                for (int i=0;i<width;i++)
                {
                    if (!next.TryGetValue(a,out var b)) return null;
                    if (checkOval) rim[i]=a-centers[j];
                    var u=Vector3.ProjectOnPlane(a-centers[j],axes[j]);
                    var v=Vector3.ProjectOnPlane(b-centers[j],axes[j]);
                    float angle=Vector3.SignedAngle(u,v,axes[j]);
                    if (angle<=0 || angle>100) return null;
                    sum+=angle;
                    a=b;
                }
                if (!a.Equals(first) || Mathf.Abs(sum-360)>0.1f) return null;
                if (checkOval && !SymmetricSection(rim,axes[j],sizes[j])) return null;
            }
            var node=new ShapeNode(part.Id,part.Role,"lowpoly/profile-sweep");
            node.Transform.Position=part.Box.center.ToForge();
            var local=centers.Select(p=>p-part.Box.center).ToArray();
            foreach (var p in local) node.Path.Add(p.ToForge());
            for (int i=0;i<Width;i++)
            {
                float a=2*Mathf.PI*i/Width;
                node.Profile.Add(new ForgeVector2(radius*Mathf.Cos(a),radius*Mathf.Sin(a)));
            }
            part.Tube=new UnityTubeRecovery { centers=local,radius=radius,
                stations=part.Vertices.Select(i=>Mathf.Clamp(rows[points[i]],0,count-1)).ToArray(),
                samples=part.Vertices.Select(i=>points[i]-part.Box.center).ToArray() };
            return node;
        }

        // Bent handles may have oblique oval sections. Require a convex planar
        // contour with antipodal samples at every station, even at the attachments.
        private static bool SymmetricSection(Vector3[] ring,Vector3 tangent,float radius)
        {
            int n=ring.Length;
            var area=Vector3.zero;
            for (int i=0;i<n;i++) area+=Vector3.Cross(ring[i],ring[(i+1)%n]);
            float length=area.magnitude;
            if (!float.IsFinite(length) || length<=0) return false;
            var normal=area/length;
            if (Vector3.Dot(normal,tangent)<0.7f) return false;
            for (int i=0;i<n;i++)
            {
                var a=ring[i]; var b=ring[(i+1)%n]; var c=ring[(i+2)%n];
                if (Mathf.Abs(Vector3.Dot(a,normal))>radius*0.001f ||
                    (a+ring[(i+n/2)%n]).magnitude>radius*0.002f ||
                    Vector3.Dot(Vector3.Cross(b-a,c-b),normal)<=0) return false;
            }
            return true;
        }

        internal bool Map(Mesh template,out int[] mapping)
        {
            mapping=new int[samples.Length];
            weights=new Vector3[samples.Length];
            keys=new int[centers.Length*Width];
            var coords=template.vertices;
            var unique=new Dictionary<Vector3,int>();
            for (int i=0;i<coords.Length;i++) unique.TryAdd(coords[i],i);
            if (unique.Count!=keys.Length) return false;
            var normals=new Vector3[centers.Length];
            var origins=new Vector3[centers.Length];
            var used=new HashSet<int>();
            for (int j=0;j<centers.Length;j++)
            {
                var c=centers[j];
                var tangent=(centers[Math.Min(j+1,centers.Length-1)]-centers[Math.Max(j-1,0)]).normalized;
                var u=Vector3.Cross(tangent,Mathf.Abs(tangent.y)<0.95f?Vector3.up:Vector3.right).normalized;
                var v=Vector3.Cross(tangent,u);
                var ring=unique.Keys.Where(p=>Mathf.Abs((p-c).magnitude-radius)<radius*0.0002f &&
                    Mathf.Abs(Vector3.Dot(p-c,tangent))<radius*0.0002f)
                    .OrderBy(p=>Mathf.Atan2(Vector3.Dot(p-c,v),Vector3.Dot(p-c,u))).ToArray();
                if (ring.Length!=Width) return false;
                for (int i=0;i<Width;i++)
                {
                    int key=unique[ring[i]];
                    if (!used.Add(key)) return false;
                    keys[j*Width+i]=key;
                    origins[j]+=ring[i]/Width;
                }
                normals[j]=tangent;
            }
            for (int i=0;i<samples.Length;i++)
            {
                int j=stations[i];
                var c=origins[j];
                var n=normals[j];
                var d=samples[i]-c;
                int sector=0;
                for (;sector<Width;sector++)
                {
                    var a=coords[keys[j*Width+sector]]-c;
                    var b=coords[keys[j*Width+(sector+1)%Width]]-c;
                    float det=Vector3.Dot(Vector3.Cross(a,b),n);
                    if (det<=0) return false;
                    float x=Vector3.Dot(Vector3.Cross(d,b),n)/det;
                    float y=Vector3.Dot(Vector3.Cross(a,d),n)/det;
                    if (x< -1e-5f || y< -1e-5f) continue;
                    weights[i]=new Vector3(x,y,Vector3.Dot(d,n));
                    mapping[i]=j*Width+sector;
                    break;
                }
                if (sector==Width) return false;
            }
            return true;
        }

        internal void Attach(UnitySurfaceBinding binding,Mesh template,int[] mapping) =>
            binding.InitializeSweep(template,mapping,Width,keys,weights);
    }
}
