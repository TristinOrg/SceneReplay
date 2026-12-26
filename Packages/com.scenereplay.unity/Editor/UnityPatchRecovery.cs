using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Fit an editable tensor-product height patch in a local tangent frame.
    /// Keep source triangulation and measured residual detail outside the requested blend.</summary>
    public static class UnityPatchRecovery
    {
        private sealed class Chart
        {
            internal Vector3 Origin,U,V,N;
            internal int[] Samples;
            internal readonly HashSet<int> Pinned=new();
            internal int Faces;
            internal float Width,Height;
            internal Vector3 Local(Vector3 p)=>new(Vector3.Dot(p-Origin,U),Vector3.Dot(p-Origin,V),Vector3.Dot(p-Origin,N));
            internal Vector3 World(float u,float v,float z)=>Origin+U*(Width*u)+V*(Height*v)+N*z;
        }

        private static Chart Select(Surface surface,JObject request)
        {
            var points=surface.Points;
            var parts=surface.Scan.Parts;
            var part=request["region"]==null ? parts.OrderByDescending(p=>p.Faces.Count).First() :
                parts.FirstOrDefault(p=>p.Id==(string)request["region"]);
            if (part==null) throw new ArgumentException("shape.patch.region: choose an existing region.");
            var seed=request["seed"]==null?part.Box.center:Vector(request["seed"]);
            float radius=request["radius"]==null?float.PositiveInfinity:Number(request["radius"],0.000001f,1000000);
            var normal=request["normal"]==null ? Vector3.zero : Vector(request["normal"]).normalized;
            if (request["normal"]!=null && normal==Vector3.zero)
                throw new ArgumentException("shape.patch.normal: choose a nonzero local direction.");
            var faces=part.Faces;
            if (faces.Count>100000) throw new ArgumentException("shape.patch.limit: choose a smaller region.");
            var normals=new Vector3[faces.Count];
            var centers=new Vector3[faces.Count];
            float closest=float.PositiveInfinity;
            int start=-1;
            for (int i=0;i<faces.Count;i++)
            {
                var (_,a,b,c)=faces[i];
                centers[i]=(points[a]+points[b]+points[c])/3;
                var n=Vector3.Cross(points[b]-points[a],points[c]-points[a]);
                normals[i]=n/n.magnitude;
                if (normal!=Vector3.zero && Vector3.Dot(normals[i],normal)<0.35f) continue;
                float d=(seed-centers[i]).sqrMagnitude;
                if (d<closest) { closest=d; start=i; }
            }
            if (start<0 || closest>radius*radius) throw new ArgumentException("shape.patch.seed: no visible face within radius.");
            if (normal==Vector3.zero) normal=normals[start];
            var chart=new Chart { Origin=centers[start],N=normal };
            chart.U=Vector3.Cross(Mathf.Abs(normal.y)<0.95f?Vector3.up:Vector3.forward,normal).normalized;
            chart.V=Vector3.Cross(normal,chart.U);
            var edges=new Dictionary<(int,int),List<int>>();
            var adjacency=new List<int>[faces.Count];
            for (int i=0;i<faces.Count;i++)
            {
                var (_,a,b,c)=faces[i];
                void Edge(int left,int right)
                {
                    int l=surface.Representative[left],r=surface.Representative[right];
                    var key=l<r?(l,r):(r,l);
                    if (!edges.TryGetValue(key,out var uses)) edges[key]=uses=new List<int>(2);
                    uses.Add(i);
                }
                Edge(a,b); Edge(b,c); Edge(c,a);
                adjacency[i]=new List<int>(3);
            }
            foreach (var list in edges.Values)
            {
                if (list.Count!=2) continue;
                adjacency[list[0]].Add(list[1]); adjacency[list[1]].Add(list[0]);
            }
            var selected=new HashSet<int>{start};
            var todo=new Queue<int>();
            todo.Enqueue(start);
            while (todo.Count>0)
            {
                int i=todo.Dequeue();
                foreach (int j in adjacency[i])
                    if (faces[j].slot==faces[start].slot && Vector3.Dot(normal,normals[j])>=0.35f &&
                        Vector3.Dot(normals[i],normals[j])>=0.7f && (centers[j]-seed).sqrMagnitude<=radius*radius &&
                        selected.Add(j)) todo.Enqueue(j);
            }
            var samples=new SortedSet<int>();
            foreach (var pair in edges)
            {
                int used=pair.Value.Count(selected.Contains);
                if (used==0) continue;
                var (a,b)=pair.Key;
                samples.Add(a); samples.Add(b);
                if (used!=2 || pair.Value.Count!=2) { chart.Pinned.Add(a); chart.Pinned.Add(b); }
            }
            chart.Faces=selected.Count;
            chart.Samples=samples.ToArray();
            if (samples.Count<12 || samples.Count>30000 || samples.Count==chart.Pinned.Count)
                throw new ArgumentException("shape.patch.samples: use a continuous patch with 12 to 30000 samples and an interior.");
            var bounds=new Bounds(Vector3.zero,Vector3.zero);
            var projected=new HashSet<Vector2>();
            foreach (int i in samples)
            {
                var p=chart.Local(points[i]);
                if (!projected.Add(new Vector2(p.x,p.y)))
                    throw new ArgumentException("shape.patch.overlap: choose a smaller patch or a different normal.");
                bounds.Encapsulate(p);
            }
            chart.Origin+=chart.U*bounds.min.x+chart.V*bounds.min.y;
            chart.Width=bounds.size.x;
            chart.Height=bounds.size.y;
            if (!(Mathf.Min(chart.Width,chart.Height)>1e-7f))
                throw new ArgumentException("shape.patch.span: projection collapsed.");
            return chart;
        }

        private static void Basis(int degree,double t,double[] b)
        {
            double s=1-t;
            if (degree==2) { b[0]=s*s; b[1]=2*s*t; b[2]=t*t; }
            else { b[0]=s*s*s; b[1]=3*s*s*t; b[2]=3*s*t*t; b[3]=t*t*t; }
        }

        // Column pivoting is unnecessary for this small positive definite normal system.
        // A rank-deficient fit is rejected instead of inventing unconstrained handles.
        private static double[] Solve(double[,] m)
        {
            int n=m.GetLength(0);
            double peak=0;
            for (int i=0;i<n;i++) peak=Math.Max(peak,m[i,i]);
            for (int i=0;i<n;i++)
            {
                int pivot=i;
                for (int j=i+1;j<n;j++) if (Math.Abs(m[j,i])>Math.Abs(m[pivot,i])) pivot=j;
                if (!(Math.Abs(m[pivot,i])>peak*1e-9)) return null;
                for (int k=i;k<=n;k++) (m[i,k],m[pivot,k])=(m[pivot,k],m[i,k]);
                for (int j=i+1;j<n;j++)
                {
                    double a=m[j,i]/m[i,i];
                    for (int k=i+1;k<=n;k++) m[j,k]-=a*m[i,k];
                }
            }
            var x=new double[n];
            for (int i=n-1;i>=0;i--)
            {
                double z=m[i,n];
                for (int j=i+1;j<n;j++) z-=m[i,j]*x[j];
                x[i]=z/m[i,i];
                if (!double.IsFinite(x[i])) return null;
            }
            return x;
        }

        private sealed class Fit
        {
            internal int Degree;
            internal double[,] Weights;
            internal double[] Controls,Residual;
            internal double Rms,Max;
        }

        private static Fit Reconstruct(Chart chart,Vector3[] points,int degree)
        {
            int stride=degree+1,n=stride*stride,count=chart.Samples.Length;
            if (count<n+3) return null;
            var matrix=new double[n,n+1];
            var weights=new double[count,n];
            var heights=new double[count];
            var u=new double[stride];
            var v=new double[stride];
            for (int i=0;i<count;i++)
            {
                var p=chart.Local(points[chart.Samples[i]]);
                Basis(degree,p.x/chart.Width,u);
                Basis(degree,p.y/chart.Height,v);
                heights[i]=p.z;
                for (int j=0;j<n;j++) weights[i,j]=u[j%stride]*v[j/stride];
                for (int j=0;j<n;j++)
                {
                    for (int k=0;k<n;k++) matrix[j,k]+=weights[i,j]*weights[i,k];
                    matrix[j,n]+=weights[i,j]*p.z;
                }
            }
            var controls=Solve(matrix);
            if (controls==null) return null;
            var fit=new Fit { Degree=degree,Weights=weights,Controls=controls,Residual=heights };
            for (int i=0;i<count;i++)
            {
                for (int k=0;k<n;k++) heights[i]-=weights[i,k]*controls[k];
                fit.Max=Math.Max(fit.Max,Math.Abs(heights[i]));
                fit.Rms+=heights[i]*heights[i];
            }
            fit.Rms=Math.Sqrt(fit.Rms/count);
            return fit;
        }

        public static JObject Run(GameObject root,JObject request)
        {
            bool inspect=(string)request?["action"]=="inspect";
            if (!inspect) UnityEditPreview.Clear();
            if (inspect) Fields(request,"action","focus","region","seed","normal","radius","tolerance");
            else Fields(request,"action","focus","region","seed","normal","radius","tolerance","controls","refit","maxDisplacement");
            if (!inspect && (string)request["action"]!="preview")
                throw new ArgumentException("shape.patch.action: use inspect or preview.");
            var surface=new Surface(root,request["focus"]);
            var chart=Select(surface,request);
            float span=Mathf.Max(chart.Width,chart.Height);
            float tolerance=request["tolerance"]==null ? span*0.02f : Number(request["tolerance"],0,span);
            var fit=Reconstruct(chart,surface.Points,2);
            if (fit==null || fit.Max>tolerance)
            {
                var cubic=Reconstruct(chart,surface.Points,3);
                if (cubic!=null && (fit==null || cubic.Max<fit.Max)) fit=cubic;
            }
            if (fit==null) throw new ArgumentException("shape.patch.rank: insufficient independent surface samples.");
            int stride=fit.Degree+1;
            var handles=new JArray();
            for (int j=0;j<fit.Controls.Length;j++)
            {
                var control=chart.World((float)(j%stride)/fit.Degree,(float)(j/stride)/fit.Degree,(float)fit.Controls[j]);
                if (!float.IsFinite(control.sqrMagnitude)) throw new ArgumentException("shape.patch.invalid: nonfinite fit.");
                handles.Add(new JObject { ["at"]=new JArray(j%stride,j/stride),["position"]=UnityMeshRegions.Vec(control) });
            }
            var report=new JObject { ["degree"]=fit.Degree,["normal"]=UnityMeshRegions.Vec(chart.N),
                ["samples"]=chart.Samples.Length,["pinned"]=chart.Pinned.Count,["triangles"]=chart.Faces,
                ["rms"]=fit.Rms,["maxError"]=fit.Max,["tolerance"]=tolerance,["withinTolerance"]=fit.Max<=tolerance,
                ["controls"]=handles,["focus"]=surface.Target.Focus };
            if (inspect) return report;
            if (fit.Max>tolerance)
                throw new ArgumentException("shape.patch.error: fit exceeds tolerance. Reduce the patch radius.");
            var delta=new double[handles.Count];
            var used=new HashSet<int>();
            if (request["controls"]!=null)
            {
                if (request["controls"] is not JArray edits || edits.Count<1 || edits.Count>handles.Count)
                    throw new ArgumentException("shape.patch.controls: select at least one control.");
                foreach (var item in edits)
                {
                    Fields(item as JObject,"at","offset");
                    if (item["at"] is not JArray at || at.Count!=2 ||
                        at.Any(a=>a.Type!=JTokenType.Integer || (double)a<0 || (double)a>=stride))
                        throw new ArgumentException("shape.patch.index: use two integer control indices.");
                    int k=(int)at[0]+stride*(int)at[1];
                    if (!used.Add(k)) throw new ArgumentException("shape.patch.duplicate: duplicate control.");
                    delta[k]=Number(item["offset"],-span,span);
                }
            }
            float refit=request["refit"]==null ? 0 : Number(request["refit"],0,1);
            float limit=request["maxDisplacement"]==null ? span : Number(request["maxDisplacement"],0,span);
            var next=(Vector3[])surface.Points.Clone();
            for (int i=0;i<chart.Samples.Length;i++)
            {
                int index=chart.Samples[i];
                if (chart.Pinned.Contains(index)) continue;
                double offset=-refit*fit.Residual[i];
                for (int j=0;j<delta.Length;j++) offset+=fit.Weights[i,j]*delta[j];
                if (Math.Abs(offset)>limit)
                    throw new ArgumentException("shape.patch.distance: control change exceeds maxDisplacement.");
                next[index]+=chart.N*(float)offset;
            }
            surface.Update(next,null);
            var result=surface.Stage(1,copy=>UnityLatticeEdit.Verify(surface.Target.Mesh,copy,next));
            result["patch"]=report;
            return result;
        }
    }
}
