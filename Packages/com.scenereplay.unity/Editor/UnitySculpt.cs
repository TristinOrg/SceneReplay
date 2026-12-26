using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Surface-following sculpt strokes. Distances are in mesh-local units and stay on the seed island.</summary>
    public static class UnitySculpt
    {
        public static JObject Run(GameObject root,JObject request)
        {
            UnityEditPreview.Clear();
            Fields(request,"focus","brushes");
            if (request["brushes"] is not JArray brushes || brushes.Count<1 || brushes.Count>16)
                throw new ArgumentException("shape.sculpt.brushes: supply 1 to 16 brushes.");
            var surface=new Surface(root,request["focus"]);
            foreach (var token in brushes) Stroke(surface,token as JObject);
            return surface.Stage(brushes.Count);
        }

        private static void Stroke(Surface surface,JObject brush)
        {
            if (brush==null || brush["kind"]?.Type!=JTokenType.String)
                throw new ArgumentException("shape.sculpt.kind: missing brush.");
            string kind=(string)brush["kind"];
            string effect=kind switch
            {
                "grab"=>"delta",
                "flatten"=>"normal",
                "inflate" or "smooth"=>"strength",
                _=>throw new ArgumentException("shape.sculpt.kind: unknown brush.")
            };
            Fields(brush,"kind","center","radius","strength","pinBoundary",effect);
            if (brush["pinBoundary"]!=null && brush["pinBoundary"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.sculpt.boundary: expected boolean.");
            var center=Vector(brush["center"]);
            float radius=Number(brush["radius"],1e-7f,1e6f);
            float strength=brush["strength"]==null ? kind=="inflate"?0.1f:1f :
                Number(brush["strength"],kind=="inflate"?-1:0,1);
            Vector3 delta=kind=="grab"?Vector(brush["delta"]):Vector3.zero;
            if (delta.magnitude>radius)
                throw new ArgumentException("shape.sculpt.delta: grab distance exceeds brush radius.");
            bool pin=(bool?)brush["pinBoundary"]==true;
            int seed=-1;
            float distance=radius;
            var points=surface.Points;
            foreach (int i in surface.Neighbors.Keys)
            {
                float d=Vector3.Distance(points[i],center);
                if (d<distance || (d==distance && i<seed)) { seed=i; distance=d; }
            }
            if (seed<0) throw new ArgumentException("shape.sculpt.center: no vertex within radius.");
            var weights=surface.Weights(new[]{seed},radius,distance);
            var normals=new Vector3[points.Length];
            var edges=new Dictionary<(int a,int b),int>();
            void Edge(int a,int b)
            {
                var key=a<b?(a,b):(b,a);
                edges.TryGetValue(key,out int count);
                edges[key]=count+1;
            }
            if (pin || kind=="inflate" || kind=="flatten")
            {
                var rep=surface.Representative;
                foreach (var part in surface.Scan.Parts)
                foreach (var f in part.Faces)
                {
                    int a=rep[f.a],b=rep[f.b],c=rep[f.c];
                    var face=Vector3.Cross(points[b]-points[a],points[c]-points[a]);
                    normals[a]+=face; normals[b]+=face; normals[c]+=face;
                    if (pin) { Edge(a,b); Edge(b,c); Edge(c,a); }
                }
                foreach (var edge in edges)
                    if (edge.Value!=2) weights[edge.Key.a]=weights[edge.Key.b]=0;
            }
            Vector3 Unit(Vector3 v)=>v.sqrMagnitude>0 && float.IsFinite(v.sqrMagnitude) ? v/v.magnitude :
                throw new ArgumentException("shape.sculpt.normal: undefined surface normal.");
            var plane=kind=="flatten"?Unit(brush["normal"]==null?normals[seed]:Vector(brush["normal"])):Vector3.zero;
            var next=(Vector3[])points.Clone();
            bool moved=false;
            foreach (var pair in surface.Neighbors)
            {
                int i=pair.Key;
                if (weights[i]==0) continue;
                var p=points[i];
                Vector3 displacement;
                switch (kind)
                {
                    case "smooth":
                        var sum=Vector3.zero;
                        foreach (int j in pair.Value) sum+=points[j]-p;
                        displacement=sum/pair.Value.Count;
                        break;
                    case "inflate": displacement=Unit(normals[i])*radius; break;
                    case "flatten": displacement=Vector3.Dot(center-p,plane)*plane; break;
                    default: displacement=delta; break;
                }
                next[i]=p+displacement*(weights[i]*strength);
                moved |= !p.Equals(next[i]);
            }
            if (!moved) throw new ArgumentException("shape.sculpt.empty: brush had no effect.");
            surface.Update(next,weights);
        }
    }
}
