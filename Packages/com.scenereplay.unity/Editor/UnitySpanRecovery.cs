using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Recover one editable interval between two cross-sections without rebuilding the end fittings.</summary>
    public static class UnitySpanRecovery
    {
        private sealed class Interval
        {
            internal int Axis, Rails, Crossing, Rigid;
            internal float Low, High;
            internal bool Left, Right;
            internal float Length => High-Low;
            internal JObject Report() => new()
            {
                ["axis"]="xyz"[Axis].ToString(), ["low"]=Low, ["high"]=High, ["length"]=Length,
                ["rails"]=Rails, ["rigidFaces"]=Rigid, ["crossingFaces"]=Crossing,
                ["lowFeature"]=Left, ["highFeature"]=Right
            };
        }

        private sealed class Source
        {
            private readonly Mesh mesh;
            private readonly Vector3[] vertices;
            private readonly int[] used, triangles;
            private readonly float diagonal, epsilon;
            private readonly int[] component;
            private readonly Vector3[] lower, upper;

            internal Source(Mesh mesh)
            {
                this.mesh=mesh;
                vertices=mesh.vertices;
                triangles=mesh.triangles;
                // A retained hybrid can share the original vertex array with discarded regions.
                // Only referenced vertices can provide evidence, move, or contribute to output bounds.
                used=triangles.Distinct().ToArray();
                var bounds=new Bounds(vertices[used[0]],Vector3.zero);
                var welded=new Dictionary<Vector3,int>();
                for (int i=0;i<triangles.Length;i++)
                {
                    int id=triangles[i];
                    var point=vertices[id];
                    if (!float.IsFinite(point.sqrMagnitude)) throw new ArgumentException("shape.span.vertex: invalid position.");
                    if (welded.TryAdd(point,id)) bounds.Encapsulate(point);
                    else triangles[i]=welded[point];
                }
                diagonal=bounds.size.magnitude;
                if (!float.IsFinite(diagonal) || diagonal<=0) throw new ArgumentException("shape.span.size: invalid bounds.");
                epsilon=diagonal*1e-5f;
                component=Enumerable.Range(0,vertices.Length).ToArray();
                int Find(int i)
                {
                    while (component[i]!=i) { component[i]=component[component[i]]; i=component[i]; }
                    return i;
                }
                for (int t=0;t<triangles.Length;t+=3)
                {
                    int a=triangles[t],b=triangles[t+1],c=triangles[t+2];
                    float area=Normal(vertices,a,b,c).sqrMagnitude;
                    if (!float.IsFinite(area) || area<=0)
                        throw new ArgumentException("shape.span.face: repair degenerate faces first.");
                    int parent=Find(a);
                    component[Find(b)]=parent;
                    component[Find(c)]=parent;
                }
                lower=(Vector3[])vertices.Clone();
                upper=(Vector3[])vertices.Clone();
                foreach (int i in welded.Values)
                {
                    int k=Find(i);
                    component[i]=k;
                    lower[k]=Vector3.Min(lower[k],vertices[i]);
                    upper[k]=Vector3.Max(upper[k],vertices[i]);
                }
            }

            private static Vector3 Normal(Vector3[] p,int a,int b,int c) => Vector3.Cross(p[b]-p[a],p[c]-p[a]);

            internal IEnumerable<Interval> Scan(int axis)
            {
                var stations=used.Select(i=>vertices[i][axis]).ToArray();
                Array.Sort(stations);
                // At most six gaps per axis can pass this threshold.
                float minimum=Mathf.Max((stations[^1]-stations[0])*.15f,diagonal*.02f);
                for (int i=1;i<stations.Length;i++)
                {
                    float low=stations[i-1], high=stations[i];
                    if (high-low<minimum || low-stations[0]<=epsilon && stations[^1]-high<=epsilon) continue;
                    var candidate=Measure(axis,low,high);
                    if (candidate!=null) yield return candidate;
                }
            }

            private Interval Measure(int axis,float low,float high)
            {
                var result=new Interval { Axis=axis, Low=low, High=high };
                const byte cut=1, rail=2, direct=4;
                var flags=new byte[vertices.Length];
                int first=-1, last=-1;
                bool Rail(int a,int b)
                {
                    if (vertices[a][axis]>low) (a,b)=(b,a);
                    if (vertices[a][axis]>low || vertices[b][axis]<high) return false;
                    var d=vertices[b]-vertices[a];
                    d[axis]=0;
                    if (d.sqrMagnitude>epsilon*epsilon) return false;
                    flags[a]|=rail;
                    flags[b]|=rail;
                    if (low-vertices[a][axis]<=epsilon && vertices[b][axis]-high<=epsilon && (flags[a]&direct)==0)
                    {
                        flags[a]|=direct;
                        flags[b]|=direct;
                        result.Rails++;
                        if (first<0) first=a;
                        else if (last<0 || (vertices[a]-vertices[first]).sqrMagnitude>(vertices[last]-vertices[first]).sqrMagnitude)
                            last=a;
                    }
                    return true;
                }
                for (int t=0;t<triangles.Length;t+=3)
                {
                    int a=triangles[t],b=triangles[t+1],c=triangles[t+2];
                    bool left=vertices[a][axis]<=low;
                    if (left==(vertices[b][axis]<=low) && left==(vertices[c][axis]<=low)) { result.Rigid++; continue; }
                    // Matching projections alone are not enough. Every crossing triangle must
                    // contain a true longitudinal edge and all its corners must be on rails.
                    if (!Rail(a,b) && !Rail(b,c) && !Rail(c,a)) return null;
                    flags[a]|=cut; flags[b]|=cut; flags[c]|=cut;
                    result.Crossing++;
                }
                if (last<0 || result.Rigid==0 || (vertices[first]-vertices[last]).magnitude<10*epsilon ||
                    used.Any(i=>flags[i]==cut)) return null;
                result.Left=Feature(low,true);
                result.Right=Feature(high,false);
                return result.Left || result.Right ? result : null;

                bool Feature(float station,bool left)
                {
                    // A plain subdivided prism has no end fitting. Require a change of face direction
                    // at the station and actual axial depth on the contacting component beyond it.
                    var p=vertices[first]; p[axis]=station;
                    var q=vertices[last]; q[axis]=station;
                    bool hitP=false,hitQ=false;
                    int contact=-1;
                    for (int t=0;t<triangles.Length;t+=3)
                    {
                        int a=triangles[t],b=triangles[t+1],c=triangles[t+2], k=component[a];
                        if (left ? station-lower[k][axis]<=4*epsilon : upper[k][axis]-station<=4*epsilon) continue;
                        float x=vertices[a][axis],y=vertices[b][axis],z=vertices[c][axis];
                        if (left!=(x<=low) || left!=(y<=low) || left!=(z<=low)) continue;
                        float depth=Mathf.Max(Mathf.Abs(x-station),Mathf.Max(Mathf.Abs(y-station),Mathf.Abs(z-station)));
                        if (depth>epsilon && ((flags[a]|flags[b]|flags[c])&direct)==0) continue;
                        var normal=Normal(vertices,a,b,c);
                        if (Mathf.Abs(normal[axis])<normal.magnitude*.001f) continue;
                        if (Touches(a) || Touches(b) || Touches(c)) return true;
                        // Separate collar meshes can meet a pipe midway across a cap triangle.
                        if (depth>epsilon) continue;
                        hitP|=Inside(p,vertices[a],vertices[b],vertices[c],normal);
                        hitQ|=Inside(q,vertices[a],vertices[b],vertices[c],normal);
                        if (hitP && hitQ) return true;
                    }
                    return false;

                    bool Touches(int i)
                    {
                        if ((flags[i]&direct)==0) return false;
                        if (contact<0) contact=i;
                        return (vertices[i]-vertices[contact]).magnitude>=10*epsilon;
                    }
                }
            }

            private bool Inside(Vector3 p,Vector3 a,Vector3 b,Vector3 c,Vector3 normal)
            {
                var n=normal/normal.magnitude;
                bool Side(Vector3 u,Vector3 v) =>
                    Vector3.Dot(Vector3.Cross(v-u,p-u),n)>=-epsilon*(v-u).magnitude;
                return Mathf.Abs(Vector3.Dot(p-a,n))<=epsilon && Side(a,b) && Side(b,c) && Side(c,a);
            }

            internal JObject Preview(Target target,Interval run,float factor,float limit)
            {
                int axis=run.Axis;
                float shift=run.Length*(factor-1)*.5f;
                if (Mathf.Abs(shift)<=epsilon || Mathf.Abs(shift)>limit)
                    throw new ArgumentException("shape.span.displacement: unresolved edit or exceeds maxDisplacement.");
                var next=(Vector3[])vertices.Clone();
                float peak=0, tolerance=Mathf.Min(epsilon,Mathf.Abs(shift)*.001f);
                float low=float.NegativeInfinity,high=float.PositiveInfinity;
                foreach (int i in used)
                {
                    float x=vertices[i][axis];
                    bool left=x<=run.Low;
                    float delta=left ? -shift : shift;
                    next[i][axis]=x+delta;
                    float measured=next[i][axis]-x;
                    if (!float.IsFinite(next[i].sqrMagnitude) || Mathf.Abs(measured-delta)>tolerance || Mathf.Abs(measured)>limit)
                        throw new ArgumentException("shape.span.precision: cannot move the ends rigidly within tolerance.");
                    if (left) low=Mathf.Max(low,next[i][axis]); else high=Mathf.Min(high,next[i][axis]);
                    peak=Mathf.Max(peak,Mathf.Abs(measured));
                }
                if (Mathf.Abs(high-low-run.Length*factor)>2*epsilon)
                    throw new ArgumentException("shape.span.length: measured run differs from requested length.");
                for (int t=0;t<triangles.Length;t+=3)
                {
                    int a=triangles[t], b=triangles[t+1], c=triangles[t+2];
                    var before=Normal(vertices,a,b,c);
                    var after=Normal(next,a,b,c);
                    float area=after.magnitude;
                    if (!float.IsFinite(area) || area<.4f*before.magnitude ||
                        Vector3.Dot(before/before.magnitude,after/area)<.99999f)
                        throw new ArgumentException("shape.span.fold: a face collapsed, rotated or inverted.");
                }
                var bounds=new Bounds(next[used[0]],Vector3.zero);
                foreach (int i in used) bounds.Encapsulate(next[i]);
                var report=run.Report();
                report["factor"]=factor;
                report["deltaPerEnd"]=shift;
                report["measuredLength"]=high-low;
                report["movedVertices"]=used.Length;
                report["maxDisplacement"]=peak;
                var plan=target.Stage(report,copy=>
                {
                    // Straight walls remain parallel, so keep authored normals, tangents and UV seams.
                    copy.vertices=next;
                    copy.bounds=bounds;
                    UnityLatticeEdit.Verify(mesh,copy,next);
                    if (!copy.normals.SequenceEqual(mesh.normals) || !copy.tangents.SequenceEqual(mesh.tangents))
                        throw new InvalidOperationException("shape.span.attributes: shading data changed.");
                });
                plan["span"]=report;
                return plan;
            }
        }

        public static JObject Run(GameObject root,JObject request)
        {
            bool inspect=request?["action"]==null ? request?["factor"]==null : (string)request["action"]=="inspect";
            if (!inspect) UnityEditPreview.Clear();
            Fields(request,"action","focus","axis","factor","maxDisplacement");
            if (request["action"]!=null && (string)request["action"] is not ("inspect" or "preview") ||
                inspect && (request["factor"]!=null || request["maxDisplacement"]!=null))
                throw new ArgumentException("shape.span.action: inspect, or preview with a factor.");
            string axis=request["axis"]==null ? "auto" : (string)request["axis"];
            if (axis is not ("auto" or "x" or "y" or "z"))
                throw new ArgumentException("shape.span.axis: choose x, y, z or auto.");
            float factor=inspect ? 1 : Number(request["factor"],.5f,2f);
            float limit=request["maxDisplacement"]==null ? float.PositiveInfinity : Number(request["maxDisplacement"],0,1e8f);
            var target=new Target(root,request["focus"]);
            var source=new Source(target.Mesh);
            var runs=Enumerable.Range(0,3).Where(i=>axis=="auto" || axis[0]=="xyz"[i]).SelectMany(source.Scan)
                .OrderByDescending(r=>r.Length).ThenByDescending(r=>r.Left && r.Right)
                .ThenByDescending(r=>r.Rails).ThenBy(r=>r.Axis).ThenBy(r=>r.Low).ToArray();
            if (inspect)
                return new JObject { ["focus"]=target.Focus, ["available"]=runs.Length>0,
                    ["candidates"]=new JArray(runs.Select(r=>r.Report())) };
            if (runs.Length==0)
                throw new ArgumentException("shape.span.evidence: no straight run with attached end features.");
            return source.Preview(target,runs[0],factor,limit);
        }
    }
}
