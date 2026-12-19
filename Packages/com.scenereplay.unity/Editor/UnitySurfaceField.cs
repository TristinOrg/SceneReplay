using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Mesh-local deformation coordinates on a trimmed static surface, without resampling.</summary>
    public static class UnitySurfaceField
    {
        public static JObject Inspect(GameObject root,string json) => Evaluate(root,json,false);
        public static JObject Preview(GameObject root,string json) => Evaluate(root,json,true);

        private static float Number(JToken token,float fallback,float min,float max)
        {
            if (token == null) return fallback;
            if (token.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !float.IsFinite((float)token) || (float)token < min || (float)token > max)
                throw new ArgumentException("Field parameter outside range.");
            return (float)token;
        }

        private static JObject Evaluate(GameObject root,string json,bool stage)
        {
            if (stage) UnityEditPreview.Clear();
            var doc = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (doc.Properties().Any(p => p.Name is not ("focus" or "region" or "axis" or "direction" or
                    "frame" or "twist" or "taper" or "bend" or "pinBoundary")) ||
                (doc["pinBoundary"] != null && doc["pinBoundary"].Type != JTokenType.Boolean))
                throw new ArgumentException("Invalid surface field options.");
            UnityModelEdit.RequireScene(root);
            if (doc["focus"] == null && root.GetComponentsInChildren<MeshFilter>(true).Length != 1)
                throw new ArgumentException("Select a single mesh or supply focus.");
            var scan = new UnityMeshRegions(root,(string)doc["focus"]);
            var target = scan.Filter.transform;
            var model = target.GetComponentInParent<UnityShapeModel>(true);
            if (model != null && !model.IsImported &&
                (!model.IsHybrid || !model.TryGetNodeId(target,out var id) || !id.EndsWith(".raw",StringComparison.Ordinal) ||
                 model.EnumerateSemantics().FirstOrDefault(p => p.Key == target).Value?.ShapeType != ShapeTypes.Group))
                throw new ArgumentException("Choose an imported mesh or a retained hybrid region.");
            var part = doc["region"] == null && scan.Parts.Count == 1 ? scan.Parts[0] :
                scan.Parts.FirstOrDefault(p => p.Id == (string)doc["region"]) ??
                throw new ArgumentException("Choose a region ID from scene-regions.");

            // Weld only for boundary detection. Each original draw vertex retains its own UVs and colors.
            var weld = new Dictionary<Vector3,int>();
            var edges = new Dictionary<(int a,int b),int>();
            foreach (int i in part.Vertices) weld.TryAdd(scan.Points[i],i);
            void Edge(int a,int b)
            {
                a = weld[scan.Points[a]];
                b = weld[scan.Points[b]];
                var key = a<b ? (a,b) : (b,a);
                edges.TryGetValue(key,out int count);
                edges[key] = count+1;
            }
            Vector3 normal = Vector3.zero;
            foreach (var f in part.Faces)
            {
                Edge(f.a,f.b); Edge(f.b,f.c); Edge(f.c,f.a);
                normal += Vector3.Cross(scan.Points[f.b]-scan.Points[f.a],scan.Points[f.c]-scan.Points[f.a]);
            }
            var boundary = new HashSet<int>();
            int open = 0;
            foreach (var pair in edges.Where(p => p.Value==1))
            {
                open++;
                boundary.Add(pair.Key.a);
                boundary.Add(pair.Key.b);
            }
            if (open == 0) throw new ArgumentException("Expected an open mesh region.");

            var frame = doc["frame"] as JObject;
            if (doc["frame"] != null && (frame == null || doc["axis"] != null || doc["direction"] != null ||
                frame.Count != 4 || frame["axis"] == null || frame["direction"] == null ||
                frame["origin"] == null || frame["length"] == null))
                throw new ArgumentException("Supply a complete frame or axis and direction.");
            var size = part.Box.size;
            Vector3 longest = size.y>=size.x && size.y>=size.z ? Vector3.up :
                size.x>=size.z ? Vector3.right : Vector3.forward;
            var axis = UnityRegionEdit.Vector((frame ?? doc)["axis"],longest).normalized;
            Vector3 Project(Vector3 v) => v-axis*Vector3.Dot(v,axis);
            var outward = Project(normal.normalized);
            if (outward.sqrMagnitude < 1e-6f) outward = Mathf.Abs(axis.x)<0.9f ? Vector3.right : Vector3.up;
            var direction = Project(UnityRegionEdit.Vector((frame ?? doc)["direction"],outward).normalized).normalized;
            if (axis.sqrMagnitude < 0.99f || direction.sqrMagnitude < 0.99f)
                throw new ArgumentException("Use nonzero, nonparallel frame axes.");
            var pivot = part.Box.center;
            float Distance(int i) => Vector3.Dot(scan.Points[i]-pivot,axis);
            float min = part.Vertices.Min(Distance), max = part.Vertices.Max(Distance);
            var origin = UnityRegionEdit.Vector(frame?["origin"],pivot+axis*min);
            float length = Number(frame?["length"],max-min,1e-6f,float.MaxValue);
            if (max-min < 1e-6f || !float.IsFinite(length) || !float.IsFinite(origin.sqrMagnitude))
                throw new ArgumentException("Axis needs a measurable span on the surface.");
            var local = new JObject { ["origin"]=UnityMeshRegions.Vec(origin), ["axis"]=UnityMeshRegions.Vec(axis),
                ["direction"]=UnityMeshRegions.Vec(direction), ["length"]=length };
            float bend = Number(doc["bend"],0,-80,80)*Mathf.Deg2Rad;
            float twist = Number(doc["twist"],0,-80,80);
            float taper = Number(doc["taper"],1,0.2f,3);
            bool pin = (bool?)doc["pinBoundary"] ?? false;
            if (!stage) return new JObject { ["frame"]=local, ["region"]=part.Id,
                ["boundaryEdges"]=open, ["vertices"]=part.Vertices.Length, ["triangles"]=part.Faces.Count,
                ["ranges"]=new JObject { ["bend"]=new JArray(-80,80), ["twist"]=new JArray(-80,80),
                    ["taper"]=new JArray(0.2f,3) } };

            if (bend==0 && twist==0 && taper==1) throw new ArgumentException("Specify a nonempty field.");
            var next = (Vector3[])scan.Points.Clone();
            var hinge = Vector3.Cross(axis,direction).normalized;
            foreach (int i in part.Vertices)
            {
                var point = scan.Points[i];
                if (pin && boundary.Contains(weld[point])) continue;
                var v = point-origin;
                float s = Vector3.Dot(v,axis), t = s/length;
                if (!float.IsFinite(t) || t < -0.0001f || t > 1.0001f)
                    throw new ArgumentException("Frame must span the selected surface.");
                t = Mathf.Clamp01(t);
                if (t == 0) continue;
                float angle = bend*t;
                var offset = Quaternion.AngleAxis(twist*t,axis)*Project(v)*Mathf.Lerp(1,taper,t);
                if (Vector3.Dot(offset,direction)*bend >= length)
                    throw new ArgumentException("Bend radius would fold the surface.");
                // Integrate the centerline tangent using a half-angle form stable near zero.
                float half = angle*0.5f;
                float chord = half==0 ? s : s*Mathf.Sin(half)/half;
                var center = origin+chord*(axis*Mathf.Cos(half)+direction*Mathf.Sin(half));
                next[i] = center+Quaternion.AngleAxis(angle*Mathf.Rad2Deg,hinge)*offset;
            }
            if (scan.Parts.Any(p => p != part && p.Vertices.Any(i => !next[i].Equals(scan.Points[i]))))
                throw new ArgumentException("Split shared vertex indices before deformation.");
            var result = UnityRegionEdit.Stage(root,scan,next);
            result["frame"] = local;
            result["region"] = part.Id;
            return result;
        }
    }
}
