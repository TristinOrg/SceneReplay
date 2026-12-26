using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Tensor-product Bernstein displacement field over a mesh-local rectangular volume.</summary>
    public static class UnityLatticeEdit
    {
        private sealed class Axis
        {
            internal readonly int Degree;
            internal readonly float[] Weight,Derivative;
            private readonly float feather;

            internal Axis(int count,float feather)
            {
                Degree=count-1;
                Weight=new float[count];
                Derivative=new float[count];
                this.feather=feather;
            }

            // Build by degree elevation without powers, divisions by t, or endpoint singularities.
            internal void Evaluate(float t,bool gradient)
            {
                Weight[0]=1;
                for (int degree=1;degree<=Degree;degree++)
                {
                    if (gradient && degree==Degree)
                        for (int k=0;k<=Degree;k++)
                            Derivative[k]=Degree*((k==0?0:Weight[k-1])-(k==Degree?0:Weight[k]));
                    Weight[degree]=t*Weight[degree-1];
                    for (int k=degree-1;k>=1;k--) Weight[k]=(1-t)*Weight[k]+t*Weight[k-1];
                    Weight[0]*=1-t;
                }
                if (feather==0) return;
                float d=Mathf.Min(t,1-t);
                if (d>=feather) return;
                float s=d/feather;
                float blend=s*s*(3-2*s),slope=(t<0.5f?1:-1)*6*s*(1-s)/feather;
                for (int i=0;i<=Degree;i++)
                {
                    if (gradient) Derivative[i]=Derivative[i]*blend+Weight[i]*slope;
                    Weight[i]*=blend;
                }
            }

            internal int Index(float value)
            {
                int k=Mathf.RoundToInt(value*Degree);
                if (value<0 || value>1 || Mathf.Abs(value*Degree-k)>1e-5f)
                    throw new ArgumentException("shape.lattice.node: use a normalized node coordinate from inspect.");
                return k;
            }

            internal float[] Samples()
            {
                int n=3*Degree;
                var values=new SortedSet<float>();
                for (int i=0;i<=n;i++) values.Add((float)i/n);
                if (feather>0)
                    for (int i=1;i<=4;i++) { values.Add(i*feather/4); values.Add(1-i*feather/4); }
                return values.ToArray();
            }
        }

        private sealed class Field
        {
            internal readonly Vector3 Min,Max,Span;
            internal readonly Axis X,Y,Z;
            internal readonly List<(int i,int j,int k,Vector3 delta)> Controls=new();

            internal Field(Vector3 min,Vector3 max,JArray grid,float feather)
            {
                Min=min; Max=max; Span=max-min;
                if (!float.IsFinite(Span.sqrMagnitude) || Span.x<=0 || Span.y<=0 || Span.z<=0)
                    throw new ArgumentException("shape.lattice.box: each axis must have positive finite length.");
                if (grid==null || grid.Count!=3 || grid.Any(t=>t.Type!=JTokenType.Integer || (double)t<2 || (double)t>5))
                    throw new ArgumentException("shape.lattice.grid: supply three integer counts from 2 to 5.");
                X=new Axis((int)grid[0],feather);
                Y=new Axis((int)grid[1],feather);
                Z=new Axis((int)grid[2],feather);
            }

            internal JArray Nodes()
            {
                var nodes=new JArray();
                for (int i=0;i<=X.Degree;i++)
                for (int j=0;j<=Y.Degree;j++)
                for (int k=0;k<=Z.Degree;k++)
                {
                    var at=new Vector3((float)i/X.Degree,(float)j/Y.Degree,(float)k/Z.Degree);
                    nodes.Add(new JObject { ["at"]=UnityMeshRegions.Vec(at),
                        ["position"]=UnityMeshRegions.Vec(Min+Vector3.Scale(at,Span)) });
                }
                return nodes;
            }

            internal void Read(JArray controls)
            {
                if (controls==null || controls.Count<1 || controls.Count>125)
                    throw new ArgumentException("shape.lattice.controls: supply 1 to 125 control displacements.");
                var used=new HashSet<(int,int,int)>();
                foreach (var token in controls)
                {
                    var item=token as JObject;
                    Fields(item,"at","delta");
                    var at=Vector(item["at"]);
                    int i=X.Index(at.x),j=Y.Index(at.y),k=Z.Index(at.z);
                    var delta=Vector(item["delta"]);
                    if (!used.Add((i,j,k)) || delta.magnitude>Span.magnitude*2)
                        throw new ArgumentException("shape.lattice.controls: duplicate control or delta exceeds twice the box diagonal.");
                    Controls.Add((i,j,k,delta));
                }
                Controls.Sort((a,b)=>(a.i,a.j,a.k).CompareTo((b.i,b.j,b.k)));
            }

            internal bool Contains(Vector3 p)=>p.x>=Min.x && p.x<=Max.x && p.y>=Min.y && p.y<=Max.y && p.z>=Min.z && p.z<=Max.z;

            internal Vector3 Displacement(Vector3 p)
            {
                X.Evaluate((p.x-Min.x)/Span.x,false);
                Y.Evaluate((p.y-Min.y)/Span.y,false);
                Z.Evaluate((p.z-Min.z)/Span.z,false);
                var sum=Vector3.zero;
                foreach (var (i,j,k,delta) in Controls)
                    sum+=delta*(X.Weight[i]*Y.Weight[j]*Z.Weight[k]);
                return sum;
            }

            // Probe Jacobians inside the volume (including the feather), in addition to testing
            // every rendered triangle. Positive samples alone do not certify global injectivity.
            internal float CheckVolume()
            {
                var xs=X.Samples(); var ys=Y.Samples(); var zs=Z.Samples();
                float minimum=float.PositiveInfinity;
                foreach (float u in xs)
                foreach (float v in ys)
                foreach (float w in zs)
                {
                    X.Evaluate(u,true);
                    Y.Evaluate(v,true);
                    Z.Evaluate(w,true);
                    var dx=Vector3.right; var dy=Vector3.up; var dz=Vector3.forward;
                    foreach (var (i,j,k,delta) in Controls)
                    {
                        dx+=delta*(X.Derivative[i]*Y.Weight[j]*Z.Weight[k]/Span.x);
                        dy+=delta*(X.Weight[i]*Y.Derivative[j]*Z.Weight[k]/Span.y);
                        dz+=delta*(X.Weight[i]*Y.Weight[j]*Z.Derivative[k]/Span.z);
                    }
                    float determinant=Vector3.Dot(dx,Vector3.Cross(dy,dz));
                    if (!float.IsFinite(determinant) || determinant<=1e-4f)
                        throw new ArgumentException("shape.lattice.fold: sampled volume collapsed or reversed.");
                    minimum=Mathf.Min(minimum,determinant);
                }
                return minimum;
            }
        }

        public static JObject Run(GameObject root,JObject request)
        {
            bool inspect=request?["action"]==null ? request?["controls"]==null : (string)request["action"]=="inspect";
            if (!inspect) UnityEditPreview.Clear();
            Fields(request,"action","focus","region","box","grid","feather","controls","maxDisplacement");
            if (request["action"]!=null && (string)request["action"] is not ("inspect" or "preview") ||
                inspect && (request["controls"]!=null || request["maxDisplacement"]!=null))
                throw new ArgumentException("shape.lattice.action: inspect the lattice or preview control displacements.");
            var surface=new Surface(root,request["focus"]);
            var points=surface.Points;
            var ids=request["region"]==null ? surface.Neighbors.Keys.ToArray() :
                surface.Scan.Parts.SingleOrDefault(p=>p.Id==(string)request["region"])?.Vertices ??
                    throw new ArgumentException("shape.lattice.region: choose an existing region.");
            Vector3 min,max;
            if (request["box"]!=null)
            {
                var box=request["box"] as JObject;
                Fields(box,"min","max");
                min=Vector(box["min"]); max=Vector(box["max"]);
            }
            else
            {
                min=max=points[ids[0]];
                foreach (int i in ids) { min=Vector3.Min(min,points[i]); max=Vector3.Max(max,points[i]); }
                // Give flat panels a centered volume so the out-of-plane controls remain useful.
                float half=(max-min).magnitude*0.5f;
                for (int axis=0;axis<3;axis++)
                    if (max[axis]==min[axis]) { min[axis]-=half; max[axis]+=half; }
            }
            var grid=request["grid"]==null ? new JArray(3,3,3) : request["grid"] as JArray;
            float feather=request["feather"]==null?0:Number(request["feather"],0,0.5f);
            var field=new Field(min,max,grid,feather);
            var selected=ids.Where(i=>surface.Representative[i]==i && field.Contains(points[i])).ToArray();
            if (selected.Length==0) throw new ArgumentException("shape.lattice.empty: no vertices inside selected box.");
            var recipe=(JObject)request.DeepClone();
            recipe["box"]=new JObject { ["min"]=UnityMeshRegions.Vec(min),["max"]=UnityMeshRegions.Vec(max) };
            recipe["grid"]=grid;
            recipe["action"]="preview";
            var info=new JObject { ["uniqueVertices"]=selected.Length,["recipe"]=recipe,["focus"]=surface.Target.Focus };
            if (inspect)
            {
                info["nodes"]=field.Nodes();
                return info;
            }
            field.Read(request["controls"] as JArray);
            float maximum=request["maxDisplacement"]==null ? float.PositiveInfinity : Number(request["maxDisplacement"],0,1e8f);
            info["minSampledJacobian"]=field.CheckVolume();
            var next=(Vector3[])points.Clone();
            foreach (int i in selected)
            {
                next[i]+=field.Displacement(points[i]);
                if (Vector3.Distance(next[i],points[i])>maximum)
                    throw new ArgumentException("shape.lattice.displacement: movement exceeds maxDisplacement.");
            }
            surface.Update(next,Array.Empty<float>());
            var plan=surface.Stage(1,copy=>Verify(surface.Scan.Mesh,copy,next));
            plan["lattice"]=info;
            return plan;
        }

        internal static void Verify(Mesh source,Mesh copy,Vector3[] expected)
        {
            if (copy.subMeshCount!=source.subMeshCount || !copy.vertices.SequenceEqual(expected) ||
                !copy.colors.SequenceEqual(source.colors))
                throw new InvalidOperationException("shape.lattice.readback: vertex or color mismatch.");
            for (int slot=0;slot<source.subMeshCount;slot++)
                if (!copy.GetTriangles(slot).SequenceEqual(source.GetTriangles(slot)))
                    throw new InvalidOperationException("shape.lattice.readback: triangle mismatch.");
            var original=new List<Vector4>();
            var actual=new List<Vector4>();
            for (int channel=0;channel<8;channel++)
            {
                source.GetUVs(channel,original);
                copy.GetUVs(channel,actual);
                if (!original.SequenceEqual(actual))
                    throw new InvalidOperationException("shape.lattice.readback: UV mismatch.");
            }
        }
    }
}
