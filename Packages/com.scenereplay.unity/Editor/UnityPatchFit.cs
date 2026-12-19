using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Fit a local quadratic height field and taper the correction to zero at the brush boundary.</summary>
    public static class UnityPatchFit
    {
        private sealed class Sample
        {
            internal Vector3 Point;
            internal double[] Basis;
            internal double Height, Weight, Error, Robust = 1;
        }

        // The local coordinates are scaled by the radius. Weighted QR avoids forming normal equations
        // and makes rank deficiency explicit for a thin strip or nearly collinear sample set.
        private static double[] Solve(Sample[] samples)
        {
            int n = samples.Length;
            var columns = new double[6][];
            var triangular = new double[6,6];
            var values = new double[6];
            var weights = samples.Select(s=>Math.Sqrt(s.Weight*s.Robust)).ToArray();
            for (int i=0;i<6;i++)
            {
                var column = columns[i] = new double[n];
                for (int k=0;k<n;k++) column[k] = samples[k].Basis[i]*weights[k];
                for (int j=0;j<i;j++)
                {
                    double dot = 0;
                    for (int k=0;k<n;k++) dot += columns[j][k]*column[k];
                    triangular[j,i] = dot;
                    for (int k=0;k<n;k++) column[k] -= columns[j][k]*dot;
                }
                double length = Math.Sqrt(column.Sum(x=>x*x));
                if (!double.IsFinite(length) || length<=Math.Max(1,triangular[0,0])*1e-6)
                    throw new ArgumentException("Insufficient independent samples for a curved patch.");
                triangular[i,i] = length;
                for (int k=0;k<n;k++)
                {
                    column[k] /= length;
                    values[i] += column[k]*weights[k]*samples[k].Height;
                }
            }
            for (int i=5;i>=0;i--)
            {
                for (int j=i+1;j<6;j++) values[i] -= triangular[i,j]*values[j];
                values[i] /= triangular[i,i];
            }
            foreach (var s in samples)
            {
                s.Error = -s.Height;
                for (int i=0;i<6;i++) s.Error += s.Basis[i]*values[i];
            }
            return values;
        }

        /// <summary>Use only the connected piece inside the brush. UV duplicates contribute a single observation.</summary>
        public static JObject Preview(GameObject root,string json)
        {
            UnityModelEdit.RequireScene(root);
            var request = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error });
            if (request.Properties().Any(p=>p.Name is not ("focus" or "region" or "center" or "radius" or "normal" or "strength" or "offset")) ||
                request["region"]?.Type!=JTokenType.String || request["center"]==null ||
                (request["focus"]!=null && request["focus"].Type!=JTokenType.String))
                throw new ArgumentException("Supply region, center and radius in mesh coordinates.");
            float Number(string name,float fallback)
            {
                var t = request[name];
                if (t==null) return fallback;
                if (t.Type is not (JTokenType.Float or JTokenType.Integer) || !float.IsFinite((float)t))
                    throw new ArgumentException("Expected a finite number for "+name);
                return (float)t;
            }
            float radius = Number("radius",0), strength = Number("strength",1), lift = Number("offset",0);
            if (radius<1e-6f || !float.IsFinite(radius*radius) || strength<=0 || strength>1 || Mathf.Abs(lift)>radius/3)
                throw new ArgumentException("Expected positive radius, strength in (0,1] and offset within a third of the radius.");
            var center = UnityRegionEdit.Vector(request["center"],Vector3.zero);
            var scan = new UnityMeshRegions(root,(string)request["focus"]);
            var model = scan.Filter.GetComponentInParent<UnityShapeModel>(true);
            if (model!=null && !model.IsImported)
                throw new ArgumentException("Fit a native mesh copy, not procedural geometry.");
            var part = scan.Parts.SingleOrDefault(p=>p.Id==(string)request["region"]) ??
                throw new ArgumentException("Choose one region.");
            var points = scan.Points;
            var neighbors = new Dictionary<Vector3,List<Vector3>>();
            foreach (int i in part.Vertices)
            {
                var p = points[i];
                if ((p-center).sqrMagnitude>=radius*radius || neighbors.ContainsKey(p)) continue;
                if (neighbors.Count>=20000) throw new ArgumentException("Use a smaller patch (at most 20000 samples).");
                neighbors.Add(p,new List<Vector3>());
            }
            if (neighbors.Count<7) throw new ArgumentException("Include at least seven distinct samples.");
            void Connect(Vector3 a,Vector3 b)
            {
                if (!neighbors.TryGetValue(a,out var left) || !neighbors.TryGetValue(b,out var right)) return;
                left.Add(b);
                right.Add(a);
            }
            foreach (var face in part.Faces)
            {
                var a = points[face.a]; var b = points[face.b]; var c = points[face.c];
                Connect(a,b); Connect(b,c); Connect(c,a);
            }
            var queue = new Queue<Vector3>();
            var patch = new HashSet<Vector3>();
            queue.Enqueue(neighbors.Keys.OrderBy(p=>(p-center).sqrMagnitude).First());
            while (queue.Count>0)
            {
                var p = queue.Dequeue();
                if (patch.Add(p)) foreach (var q in neighbors[p]) queue.Enqueue(q);
            }
            if (patch.Count<7) throw new ArgumentException("Include seven connected samples.");
            var normal = UnityRegionEdit.Vector(request["normal"],Vector3.zero);
            if (request["normal"]==null)
            {
                foreach (var face in part.Faces)
                {
                    var a = points[face.a]; var b = points[face.b]; var c = points[face.c];
                    if (patch.Contains(a) && patch.Contains(b) && patch.Contains(c))
                        normal += Vector3.Cross((b-a)/radius,(c-a)/radius);
                }
            }
            if (!float.IsFinite(normal.sqrMagnitude) || normal.sqrMagnitude<1e-10f)
                throw new ArgumentException("Supply a nonzero patch normal.");
            normal.Normalize();
            var u = Vector3.Cross(normal,Mathf.Abs(normal.y)<0.9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(normal,u);
            var samples = patch.Select(p=>
            {
                var delta = (p-center)/radius;
                double x = Vector3.Dot(delta,u), y = Vector3.Dot(delta,v);
                double fade = Math.Max(0,1-delta.sqrMagnitude);
                return new Sample { Point=p, Height=Vector3.Dot(delta,normal), Weight=fade*fade,
                    Basis=new[] {1d,x,y,x*x,x*y,y*y} };
            }).ToArray();
            var coefficients = Solve(samples);
            // Cauchy reweighting keeps isolated spikes from pulling the fitted patch toward them.
            for (int round=0;round<3;round++)
            {
                var distances = samples.Select(s=>Math.Abs(s.Error)).OrderBy(x=>x).ToArray();
                double scale = Math.Max(1e-6,2.5*distances[samples.Length/2]);
                foreach (var s in samples) s.Robust = 1/(1+s.Error*s.Error/(scale*scale));
                coefficients = Solve(samples);
            }
            var replacements = new Dictionary<Vector3,Vector3>();
            double after = 0, largest = 0;
            foreach (var s in samples)
            {
                double move = (s.Error*radius+lift)*strength*s.Weight;
                if (!double.IsFinite(move) || Math.Abs(move)>radius*0.5)
                    throw new ArgumentException("Excessive correction. Reduce strength or narrow the neighborhood.");
                replacements.Add(s.Point,s.Point+normal*(float)move);
                double remaining = s.Error*radius+lift-move;
                after += remaining*remaining;
                largest = Math.Max(largest,Math.Abs(move));
            }
            var shared = scan.Parts.Where(p=>p!=part).SelectMany(p=>p.Vertices).ToHashSet();
            var next = (Vector3[])points.Clone();
            foreach (int i in part.Vertices)
            {
                if (!replacements.TryGetValue(points[i],out var p)) continue;
                if (shared.Contains(i)) throw new ArgumentException("Split shared indices before fitting a patch.");
                next[i]=p;
            }
            var result = UnityRegionEdit.Stage(root,scan,next);
            result["fit"] = new JObject { ["samples"]=samples.Length, ["center"]=UnityMeshRegions.Vec(center),
                ["normal"]=UnityMeshRegions.Vec(normal), ["u"]=UnityMeshRegions.Vec(u), ["v"]=UnityMeshRegions.Vec(v),
                ["radius"]=radius, ["basis"]="1,u,v,u²,uv,v² in radius units", ["coefficients"]=new JArray(coefficients),
                ["offset"]=lift, ["maxDisplacement"]=largest, ["rmsAfter"]=Math.Sqrt(after/samples.Length),
                ["rmsBefore"]=Math.Sqrt(samples.Average(s=>Math.Pow(s.Error*radius+lift,2))) };
            return result;
        }
    }
}
