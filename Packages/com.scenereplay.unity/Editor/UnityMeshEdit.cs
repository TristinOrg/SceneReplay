using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Atomic mesh-local edits with soft selection by shortest distance along the surface.</summary>
    public static class UnityMeshEdit
    {
        internal static void Fields(JObject obj,params string[] keys)
        {
            if (obj==null || obj.Properties().Any(p=>!keys.Contains(p.Name)))
                throw new ArgumentException("shape.mesh.fields: unexpected or missing object.");
        }

        internal static float Number(JToken item,float min,float max)
        {
            if (item?.Type is not (JTokenType.Float or JTokenType.Integer) || !float.IsFinite((float)item) ||
                (float)item<min || (float)item>max)
                throw new ArgumentException($"shape.mesh.range: expected number in [{min},{max}].");
            return (float)item;
        }

        internal static Vector3 Vector(JToken token)
        {
            if (token==null) throw new ArgumentException("shape.mesh.vector: missing coordinates.");
            return UnityRegionEdit.Vector(token,Vector3.zero);
        }

        // All variants validate the same source and commit onto a private copy only when a ticket is consumed.
        internal sealed class Target
        {
            internal readonly MeshFilter Filter;
            internal readonly Mesh Mesh;
            internal readonly GameObject Root;
            internal readonly string Focus;
            private readonly MeshCollider[] colliders;

            internal Target(GameObject root,JToken focus)
            {
                // Preview entry points clear tickets before parsing. Read-only inspections must not consume them.
                UnityModelEdit.RequireScene(root);
                Root=root;
                if (focus==null)
                {
                    var list=root.GetComponentsInChildren<MeshFilter>(true);
                    if (list.Length!=1) throw new ArgumentException("shape.mesh.selection: select one mesh or supply focus.");
                    Filter=list[0];
                }
                else if (focus.Type==JTokenType.String)
                    Filter=UnityModelEdit.Resolve(root,root.GetComponent<UnityShapeModel>(),(string)focus).GetComponent<MeshFilter>();
                if (Filter==null || Filter.sharedMesh==null)
                    throw new ArgumentException("shape.mesh.selection: focus a static MeshFilter.");
                var t=Filter.transform;
                Focus="unity:"+t.GetInstanceID();
                var model=t.GetComponentInParent<UnityShapeModel>(true);
                if (Filter.GetComponent<UnitySurfaceBinding>()!=null || Filter.GetComponent<SkinnedMeshRenderer>()!=null ||
                    model!=null && !model.IsImported && (!model.IsHybrid || !model.TryGetNodeId(t,out var id) ||
                        !id.EndsWith(".raw",StringComparison.Ordinal)))
                    throw new ArgumentException("shape.mesh.bound: select an imported static mesh or retained hybrid geometry.");
                Mesh=Filter.sharedMesh;
                if (Mesh.vertexCount<3 || Mesh.vertexCount>600000 || Mesh.subMeshCount>256 ||
                    Mesh.blendShapeCount!=0 || Mesh.bindposeCount!=0)
                    throw new ArgumentException("shape.mesh.limit: unsupported mesh layout.");
                int triangles=0;
                for (int s=0;s<Mesh.subMeshCount;s++)
                {
                    if (Mesh.GetTopology(s)!=MeshTopology.Triangles || Mesh.GetIndexCount(s)/3>200000-triangles)
                        throw new ArgumentException("shape.mesh.limit: use up to 200000 triangles.");
                    triangles+=(int)Mesh.GetIndexCount(s)/3;
                }
                if (triangles==0) throw new ArgumentException("shape.mesh.empty: no triangles.");
                colliders=Linked();
            }

            private MeshCollider[] Linked()=>Filter.GetComponents<MeshCollider>().Where(c=>c.sharedMesh==Mesh).ToArray();

            internal JObject Stage(JObject report,Action<Mesh> edit,Action extra=null,int affected=1)
            {
                var apply=Prepare(report,edit,extra);
                return JObject.Parse(UnityEditPreview.Stage(Root,new JArray(report),affected,()=>
                {
                    apply();
                    return affected;
                }));
            }

            // A batch composes the same source guards, Undo writes and readback as a single ticket.
            internal Action Prepare(JObject report,Action<Mesh> edit,Action extra,GameObject watch=null)
            {
                report["focus"]=Focus;
                report["mesh"]=Mesh.name;
                var subject=watch ?? Root;
                var stamp=UnitySelectionStamp.Capture(subject);
                return ()=>
                {
                    UnityModelEdit.RequireScene(Root);
                    if (Filter==null || Mesh==null || Filter.sharedMesh!=Mesh || !Filter.transform.IsChildOf(Root.transform) ||
                        !colliders.SequenceEqual(Linked()) || stamp!=UnitySelectionStamp.Capture(subject))
                        throw new InvalidOperationException("shape.mesh.stale: source changed after preview.");
                    UnityModelEdit.Commit(()=>
                    {
                        if (edit!=null)
                        {
                            var copy=Object.Instantiate(Mesh);
                            Undo.RegisterCreatedObjectUndo(copy,"Create edited mesh");
                            copy.name=Mesh.name+" Edited";
                            edit(copy);
                            // Redo must restore the filter and its collider references together.
                            Undo.RegisterCompleteObjectUndo(new Object[] { Filter }.Concat(colliders).ToArray(),"Replace edited mesh");
                            Filter.sharedMesh=copy;
                            PrefabUtility.RecordPrefabInstancePropertyModifications(Filter);
                            foreach (var collider in colliders)
                            {
                                collider.sharedMesh=copy;
                                PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                            }
                        }
                        extra?.Invoke();
                    });
                };
            }
        }

        internal sealed class Surface
        {
            internal readonly Target Target;
            internal readonly UnityMeshRegions Scan;
            internal readonly int[] Representative;
            internal readonly Dictionary<int,List<int>> Neighbors=new();
            internal Vector3[] Points;

            internal Surface(GameObject root,JToken focus)
            {
                Target=new Target(root,focus);
                Scan=new UnityMeshRegions(root,Target.Focus);
                Points=Scan.Points;
                Representative=Enumerable.Range(0,Points.Length).ToArray();
                int Find(int i)
                {
                    while (Representative[i]!=i) { Representative[i]=Representative[Representative[i]]; i=Representative[i]; }
                    return i;
                }
                // One shared vertex index cannot move independently across two islands.
                var assigned=new HashSet<int>();
                if (Scan.Parts.Any(p=>p.Vertices.Any(i=>!assigned.Add(i))))
                    throw new ArgumentException("shape.mesh.bowtie: split point-only joins before editing.");
                // Join UV and hard-normal copies only inside the same edge-connected island.
                foreach (var part in Scan.Parts)
                {
                    var welded=new Dictionary<Vector3,int>();
                    foreach (int i in part.Vertices)
                        if (!welded.TryAdd(Points[i],i)) Representative[Find(i)]=Find(welded[Points[i]]);
                }
                for (int i=0;i<Points.Length;i++) Representative[i]=Find(i);
                var edges=new HashSet<(int,int)>();
                void Link(int a,int b)
                {
                    a=Representative[a]; b=Representative[b];
                    if (!edges.Add(a<b ? (a,b) : (b,a))) return;
                    if (!Neighbors.TryGetValue(a,out var left)) Neighbors[a]=left=new List<int>();
                    if (!Neighbors.TryGetValue(b,out var right)) Neighbors[b]=right=new List<int>();
                    left.Add(b); right.Add(a);
                }
                foreach (var part in Scan.Parts)
                foreach (var f in part.Faces) { Link(f.a,f.b); Link(f.b,f.c); Link(f.c,f.a); }
            }

            internal float[] Weights(IEnumerable<int> seeds,float radius,float initial=0)
            {
                var distances=Enumerable.Repeat(float.PositiveInfinity,Points.Length).ToArray();
                var queue=new SortedSet<(float distance,int index)>();
                foreach (int i in seeds)
                {
                    int seed=Representative[i];
                    if (!Neighbors.ContainsKey(seed)) throw new ArgumentException("shape.mesh.selection: vertex has no incident face.");
                    distances[seed]=initial;
                    if (radius>0) queue.Add((initial,seed));
                }
                while (queue.Count>0)
                {
                    var item=queue.Min;
                    queue.Remove(item);
                    int i=item.index;
                    foreach (int j in Neighbors[i])
                    {
                        float d=item.distance+Vector3.Distance(Points[i],Points[j]);
                        if (d>=radius || d>=distances[j]) continue;
                        queue.Remove((distances[j],j));
                        queue.Add((d,j));
                        distances[j]=d;
                    }
                }
                for (int i=0;i<distances.Length;i++)
                    distances[i]=distances[i]==0 ? 1 : distances[i]>=radius ? 0 : Mathf.SmoothStep(1,0,distances[i]/radius);
                return distances;
            }

            internal void Update(Vector3[] next,float[] weights,Quaternion? rotation=null)
            {
                for (int i=0;i<Points.Length;i++)
                {
                    next[i]=next[Representative[i]];
                    if (!float.IsFinite(next[i].sqrMagnitude)) throw new ArgumentException("shape.mesh.invalid: nonfinite result.");
                }
                foreach (var part in Scan.Parts)
                foreach (var (slot,a,b,c) in part.Faces)
                {
                    Vector3 Normal(Vector3[] p)=>Vector3.Cross(p[b]-p[a],p[c]-p[a]);
                    var old=Normal(Points);
                    if (rotation.HasValue && weights[Representative[a]]==1 && weights[Representative[b]]==1 && weights[Representative[c]]==1)
                        old=rotation.Value*old;
                    var face=Normal(next);
                    float alignment=Vector3.Dot(old,face);
                    if (!float.IsFinite(alignment) || alignment<=old.sqrMagnitude*1e-6f)
                        throw new ArgumentException("shape.mesh.fold: face collapsed or reversed.");
                }
                Points=next;
            }

            internal JObject Stage(int steps,Action<Mesh> verify=null)
            {
                int moved=0;
                float peak=0;
                var box=new Bounds(Points[0],Vector3.zero);
                for (int i=0;i<Points.Length;i++)
                {
                    box.Encapsulate(Points[i]);
                    float d=Vector3.Distance(Points[i],Scan.Points[i]);
                    if (d>0) moved++;
                    peak=Mathf.Max(peak,d);
                }
                if (!float.IsFinite(peak) || moved==0) throw new ArgumentException("shape.mesh.empty: no finite movement.");
                var report=new JObject { ["steps"]=steps,["movedVertices"]=moved,["maxDisplacement"]=peak,
                    ["localCenter"]=UnityMeshRegions.Vec(box.center),["localSize"]=UnityMeshRegions.Vec(box.size) };
                return Target.Stage(report,copy=>
                {
                    copy.vertices=Points;
                    copy.RecalculateBounds();
                    copy.RecalculateNormals();
                    if (copy.tangents.Length>0 && copy.uv.Length>0) copy.RecalculateTangents();
                    verify?.Invoke(copy);
                });
            }
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityEditPreview.Clear();
            Fields(request,"focus","steps");
            if (request["steps"] is not JArray steps || steps.Count<1 || steps.Count>16)
                throw new ArgumentException("shape.mesh.steps: supply 1 to 16 steps.");
            var surface=new Surface(root,request["focus"]);
            foreach (var token in steps)
            {
                var step=token as JObject;
                Fields(step,"kind","vertices","region","box","value","pivot","radius");
                var points=surface.Points;
                int[] selection;
                if (new[]{"vertices","region","box"}.Count(key=>step[key]!=null)>1)
                    throw new ArgumentException("shape.mesh.selection: choose a single selector.");
                if (step["vertices"]!=null)
                {
                    if (step["vertices"] is not JArray list || list.Count>600000 ||
                        list.Any(v=>v.Type!=JTokenType.Integer || (double)v<0 || (double)v>=points.Length))
                        throw new ArgumentException("shape.mesh.selection: invalid vertex IDs.");
                    selection=list.Values<int>().Distinct().ToArray();
                }
                else if (step["region"]!=null)
                    selection=surface.Scan.Parts.SingleOrDefault(p=>p.Id==(string)step["region"])?.Vertices ??
                        throw new ArgumentException("shape.mesh.selection: missing region.");
                else if (step["box"]!=null)
                {
                    var box=step["box"] as JObject;
                    Fields(box,"min","max");
                    var min=Vector(box["min"]); var max=Vector(box["max"]);
                    selection=surface.Neighbors.Keys.Where(i=>Vector3.Min(points[i],min).Equals(min) &&
                        Vector3.Max(points[i],max).Equals(max)).ToArray();
                }
                else selection=surface.Neighbors.Keys.ToArray();
                if (selection.Length==0) throw new ArgumentException("shape.mesh.selection: empty selection.");
                var bounds=new Bounds(points[selection[0]],Vector3.zero);
                foreach (int i in selection) bounds.Encapsulate(points[i]);
                var pivot=step["pivot"]==null ? bounds.center : Vector(step["pivot"]);
                var value=Vector(step["value"]);
                string kind=(string)step["kind"];
                if (kind is not ("translate" or "scale" or "rotate") ||
                    kind=="translate" && step["pivot"]!=null ||
                    kind=="scale" && (Mathf.Min(value.x,value.y,value.z)<0.001f || Mathf.Max(value.x,value.y,value.z)>100) ||
                    kind=="rotate" && value.magnitude>720)
                    throw new ArgumentException("shape.mesh.step: unsupported operation or unsafe transform.");
                float radius=step["radius"]==null?0:Number(step["radius"],0,1e6f);
                var weights=surface.Weights(selection,radius);
                var next=(Vector3[])points.Clone();
                var rotation=kind=="rotate"?Quaternion.Euler(value):Quaternion.identity;
                foreach (int i in surface.Neighbors.Keys)
                {
                    if (weights[i]==0) continue;
                    var local=points[i]-pivot;
                    var target=kind switch
                    {
                        "rotate"=>pivot+rotation*local,
                        "scale"=>pivot+Vector3.Scale(local,value),
                        _=>points[i]+value
                    };
                    next[i]=Vector3.Lerp(points[i],target,weights[i]);
                }
                surface.Update(next,weights,rotation);
            }
            return surface.Stage(steps.Count);
        }
    }
}
