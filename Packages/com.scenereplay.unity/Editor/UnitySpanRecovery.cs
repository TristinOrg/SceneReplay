using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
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

            internal Source(Mesh mesh,bool full)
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
                    if (!float.IsFinite(area) || area<=0 && !full)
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

            internal IEnumerable<Interval> Scan(int axis,bool full)
            {
                var stations=used.Select(i=>vertices[i][axis]).ToArray();
                Array.Sort(stations);
                if (full)
                {
                    // A separate middle module may have two end planes and no integral fittings.
                    // Do not infer its axis or stretch features between those planes.
                    float start=stations[0], end=stations[^1];
                    if (end-start>10*epsilon && stations.All(x=>x-start<=epsilon || end-x<=epsilon))
                    {
                        var span=Module(axis,stations.Last(x=>x-start<=epsilon),
                            stations.First(x=>end-x<=epsilon));
                        if (span!=null) yield return span;
                    }
                    yield break;
                }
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

            // A side panel may be triangulated across several collinear cap edges.
            // Its plane must contain the axis and both end sections must coincide.
            private Interval Module(int axis,float low,float high)
            {
                var result=new Interval { Axis=axis,Low=low,High=high };
                var left=new HashSet<Vector3Int>();
                var right=new HashSet<Vector3Int>();
                void Project(int i)
                {
                    var p=vertices[i];
                    var section=p[axis]<=low ? left : right;
                    p-=vertices[used[0]];
                    p[axis]=0;
                    // Project in mesh-scale cells. Importer rounding at the two
                    // ends can differ by a few ulps even on a straight wall.
                    section.Add(Vector3Int.RoundToInt(p/epsilon));
                }
                for (int t=0;t<triangles.Length;t+=3)
                {
                    int a=triangles[t],b=triangles[t+1],c=triangles[t+2];
                    bool start=vertices[a][axis]<=low;
                    if (start==(vertices[b][axis]<=low) && start==(vertices[c][axis]<=low))
                    {
                        result.Rigid++;
                        continue;
                    }
                    var n=Normal(vertices,a,b,c);
                    // Existing zero-area faces are permitted only on a rigid end plane.
                    if (n.sqrMagnitude==0 || Mathf.Abs(n[axis])>n.magnitude*1e-5f) return null;
                    Project(a); Project(b); Project(c);
                    result.Crossing++;
                }
                if (left.Count<2 || !left.SetEquals(right)) return null;
                result.Rails=left.Count;
                return result;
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

            internal JObject Preview(Target target,Interval run,float factor,float limit,string anchor,JToken follow)
            {
                int axis=run.Axis;
                float shift=run.Length*(factor-1)*(anchor=="center" ? .5f : 1f);
                float lowDelta=anchor=="low" ? 0 : -shift, highDelta=anchor=="high" ? 0 : shift;
                if (Mathf.Abs(shift)<=epsilon || Mathf.Abs(shift)>limit)
                    throw new ArgumentException("shape.span.displacement: unresolved edit or exceeds maxDisplacement.");
                var next=(Vector3[])vertices.Clone();
                float peak=0, tolerance=Mathf.Min(epsilon,Mathf.Abs(shift)*.001f);
                float low=float.NegativeInfinity,high=float.PositiveInfinity;
                int moved=0;
                foreach (int i in used)
                {
                    float x=vertices[i][axis];
                    bool left=x<=run.Low;
                    float delta=left ? lowDelta : highDelta;
                    if (delta!=0) moved++;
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
                    if (before.sqrMagnitude==0 && area==0) continue;
                    if (!float.IsFinite(area) || before.sqrMagnitude==0 || area==0 || area<.4f*before.magnitude ||
                        Vector3.Dot(before/before.magnitude,after/area)<.99999f)
                        throw new ArgumentException("shape.span.fold: a face collapsed, rotated or inverted.");
                }
                var bounds=new Bounds(next[used[0]],Vector3.zero);
                foreach (int i in used) bounds.Encapsulate(next[i]);
                var report=run.Report();
                report["factor"]=factor;
                report["anchor"]=anchor;
                report["lowDelta"]=lowDelta;
                report["highDelta"]=highDelta;
                if (anchor=="center") report["deltaPerEnd"]=shift;
                report["measuredLength"]=high-low;
                report["movedVertices"]=moved;
                report["maxDisplacement"]=peak;
                Action carry=anchor=="center" ? null :
                    CheckAssembly(target,run,next,lowDelta+highDelta,anchor=="low",follow,report);
                var plan=target.Stage(report,copy=>
                {
                    // Straight walls remain parallel, so keep authored normals, tangents and UV seams.
                    copy.vertices=next;
                    copy.bounds=bounds;
                    UnityLatticeEdit.Verify(mesh,copy,next);
                    if (!copy.normals.SequenceEqual(mesh.normals) || !copy.tangents.SequenceEqual(mesh.tangents))
                        throw new InvalidOperationException("shape.span.attributes: shading data changed.");
                },carry,follow==null?1:2);
                plan["span"]=report;
                return plan;
            }
        }

        // Only anchored edits opt into the assembly contract. Existing symmetric mesh edits
        // retain their original scope. Verify the very same contacts before preview and on commit.
        private static Action CheckAssembly(Target target,Interval run,Vector3[] next,float delta,
            bool moveHigh,JToken follow,JObject report)
        {
            var root=target.Root;
            var model=root.GetComponent<UnityShapeModel>();
            var beam=target.Filter.transform;
            if (!beam.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled || !beam.gameObject.activeInHierarchy)
                throw new ArgumentException("shape.span.visible: anchored edits require a visible mesh.");
            string Id(Transform t)=>model!=null && model.TryGetNodeId(t,out var id) ? id : "unity:"+t.GetInstanceID();
            var step=Vector3.zero;
            step[run.Axis]=delta;
            var shift=beam.TransformVector(step);
            if (!float.IsFinite(shift.sqrMagnitude) || shift.sqrMagnitude==0)
                throw new ArgumentException("shape.span.scale: cannot resolve the world displacement.");
            Transform motor=null;
            var destination=Vector3.zero;
            var followers=new HashSet<string>();
            if (follow!=null)
            {
                if (follow.Type!=JTokenType.String) throw new ArgumentException("shape.span.follow: expected a transform ID.");
                motor=UnityModelEdit.Resolve(root,model,(string)follow);
                if (beam.IsChildOf(motor))
                    throw new ArgumentException("shape.span.follow: the moving part cannot include the span.");
                UnitySceneFleet.RequireStatic(root,new[] { motor });
                destination=motor.position+shift;
                foreach (var part in motor.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (!part.enabled || !part.gameObject.activeInHierarchy)
                        throw new ArgumentException("shape.span.follow: the attachment must be visible.");
                    // The attachment must be entirely on the moving side. Use local coordinates
                    // rather than world AABBs, which inflate with rotation.
                    var transform=beam.worldToLocalMatrix*part.localToWorldMatrix;
                    var mesh=part.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh==null || mesh.vertexCount>600000) throw new ArgumentException("shape.span.follow: invalid mesh.");
                    var points=mesh.vertices;
                    foreach (int index in mesh.triangles)
                    {
                        float x=transform.MultiplyPoint3x4(points[index])[run.Axis];
                        float tolerance=run.Length*1e-5f;
                        if (moveHigh ? x<run.High-tolerance : x>run.Low+tolerance)
                            throw new ArgumentException("shape.span.follow: attachment crosses the moving end.");
                    }
                    followers.Add(Id(part.transform));
                }
                report["follow"]=follow;
                report["worldDelta"]=UnityMeshRegions.Vec(shift);
            }

            // A single renderer may contain several pads. Keeping just the number of contacts
            // would let one pad silently replace another. Compare face pairs independent of scan order.
            (JArray pairs,HashSet<(int,int,int,int)> faces) Contacts(bool preview)
            {
                var faces=new HashSet<(int,int,int,int)>();
                var scan=UnityMeshContacts.Project(root,motor,preview?Matrix4x4.Translate(shift):Matrix4x4.identity,
                    reshaped:beam,positions:preview?next:null,contactsByFace:faces);
                if ((bool)scan["truncated"]) throw new ArgumentException("shape.span.contacts: narrow the selection.");
                var pairs=(JArray)scan["pairs"];
                // Samples are diagnostic and may be emitted in a different order after a translation.
                foreach (JObject pair in pairs) pair.Remove("samples");
                return (pairs,faces);
            }
            var before=Contacts(false);
            bool Preserved(bool preview)
            {
                var actual=Contacts(preview);
                return before.faces.SetEquals(actual.faces) && JToken.DeepEquals(before.pairs,actual.pairs);
            }
            if (follow!=null && !before.pairs.Any(p=>(int)p["contactPairs"]>0 && (int)p["transversePairs"]==0 &&
                ((string)p["a"]==Id(beam) && followers.Contains((string)p["b"]) ||
                 (string)p["b"]==Id(beam) && followers.Contains((string)p["a"]))))
                throw new ArgumentException("shape.span.follow: expected a touching attachment at the moving end.");
            if (!Preserved(true))
                throw new ArgumentException("shape.span.contacts: the edit would break or change a contact.");
            report["contacts"]=before.pairs.Count;
            return ()=>
            {
                if (motor!=null)
                {
                    UnitySceneFleet.RequireStatic(root,new[] { motor });
                    Undo.RecordObject(motor,"Move span attachment");
                    motor.position=destination;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(motor);
                    if (!(Vector3.Distance(motor.position,destination)<=1e-5f))
                        throw new InvalidOperationException("shape.span.follow: failed to reproduce the rigid translation.");
                }
                if (!Preserved(false))
                    throw new InvalidOperationException("shape.span.contacts: applied geometry changed a contact.");
            };
        }

        public static JObject Run(GameObject root,JObject request)
        {
            bool inspect=request?["action"]==null ? request?["factor"]==null : (string)request["action"]=="inspect";
            if (!inspect) UnityEditPreview.Clear();
            Fields(request,"action","focus","axis","factor","maxDisplacement","anchor","interval","follow","full");
            string anchor=request["anchor"]==null ? "center" : (string)request["anchor"];
            if (anchor is not ("low" or "high" or "center") || anchor=="center" && request["follow"]!=null)
                throw new ArgumentException("shape.span.anchor: use low or high to pin one end, or center without follow.");
            if (request["action"]!=null && (string)request["action"] is not ("inspect" or "preview") ||
                inspect && (request["factor"]!=null || request["maxDisplacement"]!=null ||
                    request["anchor"]!=null || request["interval"]!=null))
                throw new ArgumentException("shape.span.action: inspect, or preview with a factor.");
            string axis=request["axis"]==null ? "auto" : (string)request["axis"];
            if (axis is not ("auto" or "x" or "y" or "z"))
                throw new ArgumentException("shape.span.axis: choose x, y, z or auto.");
            if (request["full"]!=null && request["full"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.span.full: expected a boolean.");
            bool full=(bool?)request["full"]==true;
            if (full && (axis=="auto" || !inspect && anchor=="center"))
                throw new ArgumentException("shape.span.full: supply a local axis and pin one end for a full module.");
            float factor=inspect ? 1 : Number(request["factor"],.5f,2f);
            float limit=request["maxDisplacement"]==null ? float.PositiveInfinity : Number(request["maxDisplacement"],0,1e8f);
            var target=new Target(root,request["focus"]);
            var source=new Source(target.Mesh,full);
            var runs=Enumerable.Range(0,3).Where(i=>axis=="auto" || axis[0]=="xyz"[i]).SelectMany(i=>source.Scan(i,full))
                .OrderByDescending(r=>r.Length).ThenByDescending(r=>r.Left && r.Right)
                .ThenByDescending(r=>r.Rails).ThenBy(r=>r.Axis).ThenBy(r=>r.Low).ToArray();
            if (inspect)
                return new JObject { ["focus"]=target.Focus, ["available"]=runs.Length>0,
                    ["candidates"]=new JArray(runs.Select(r=>r.Report())) };
            if (runs.Length==0)
                throw new ArgumentException("shape.span.evidence: no straight run with attached end features.");
            if (request["interval"]!=null)
            {
                if (axis=="auto" || request["interval"] is not JArray interval || interval.Count!=2)
                    throw new ArgumentException("shape.span.interval: supply axis and inspected [low,high].");
                float low=Number(interval[0],float.MinValue,float.MaxValue);
                float high=Number(interval[1],float.MinValue,float.MaxValue);
                runs=runs.Where(r=>r.Low==low && r.High==high).ToArray();
            }
            if ((anchor!="center" || request["interval"]!=null) && runs.Length!=1)
                throw new ArgumentException("shape.span.interval: inspect and select exactly one axis and interval.");
            return source.Preview(target,runs[0],factor,limit,anchor,request["follow"]);
        }
    }
}
