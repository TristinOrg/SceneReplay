using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Match a reference region using centered front, top and side silhouettes.</summary>
    public static class UnitySilhouetteFit
    {
        private const int Size = 96;

        private static bool[] Draw(UnityMeshRegions scan, Part part, Vector3 scale, float frame, ref int budget)
        {
            var mask = new bool[3*Size*Size];
            Vector3 Point(int i) => Vector3.Scale(scan.Points[i]-part.Box.center, scale)*(Size/frame) + Vector3.one*(Size/2);
            foreach (var f in part.Faces)
            {
                var a = Point(f.a);
                var b = Point(f.b);
                var c = Point(f.c);
                for (int k = 0; k < 3; k++)
                {
                    int j = (k+1)%3;
                    float bx = b[k]-a[k], by = b[j]-a[j], cx = c[k]-a[k], cy = c[j]-a[j];
                    float det = bx*cy-by*cx;
                    if (Mathf.Abs(det) < 1e-7f) continue;
                    int x0 = Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a[k],b[k],c[k])));
                    int x1 = Mathf.Min(Size-1,Mathf.CeilToInt(Mathf.Max(a[k],b[k],c[k])));
                    int y0 = Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a[j],b[j],c[j])));
                    int y1 = Mathf.Min(Size-1,Mathf.CeilToInt(Mathf.Max(a[j],b[j],c[j])));
                    budget -= (x1-x0+1)*(y1-y0+1);
                    if (budget < 0) throw new ArgumentException("Silhouette budget exceeded.");
                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float dx = x+0.5f-a[k], dy = y+0.5f-a[j];
                        float u = (dx*cy-dy*cx)/det, v = (dy*bx-dx*by)/det;
                        if (u >= -1e-6f && v >= -1e-6f && u+v <= 1.000001f) mask[(k*Size+y)*Size+x] = true;
                    }
                }
            }
            return mask;
        }

        /// <summary>Bounded coordinate search. Only strictly improving steps appear in the preview.</summary>
        public static JObject Preview(GameObject root, string json)
        {
            var doc = JObject.Parse(json);
            int passes = (int?)doc["passes"] ?? 5;
            if (passes < 1 || passes > 8) throw new ArgumentOutOfRangeException(nameof(passes));
            var scan = new UnityMeshRegions(root,(string)doc["focus"]);
            var reference = doc["referenceFocus"] == null ? scan : new UnityMeshRegions(root,(string)doc["referenceFocus"]);
            var src = scan.Parts.SingleOrDefault(p => p.Id == (string)doc["region"]);
            var dst = reference.Parts.SingleOrDefault(p => p.Id == (string)doc["reference"]);
            if (src == null || dst == null || src == dst || src.Faces.Count > 10000 || dst.Faces.Count > 10000)
                throw new ArgumentException("Supply two distinct regions with at most 10000 triangles each.");
            Vector3 size = Vector3.Max(src.Box.size,dst.Box.size);
            float frame = Mathf.Max(size.x,size.y,size.z)*1.1f;
            int budget = 50000000;
            var target = Draw(reference,dst,Vector3.one,frame,ref budget);
            if (!target.Any(x => x)) throw new ArgumentException("Reference too small to rasterize.");
            float Score(Vector3 factor)
            {
                var mask = Draw(scan,src,factor,frame,ref budget);
                int common = 0, union = 0;
                for (int i = 0; i < mask.Length; i++)
                {
                    if (mask[i] || target[i]) union++;
                    if (mask[i] && target[i]) common++;
                }
                return (float)common/union;
            }
            var scale = Vector3.one;
            float before = Score(scale), best = before;
            var steps = new JArray();
            for (int pass = 0; pass < passes && best < 1; pass++)
            {
                var winner = scale;
                float last = best;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (src.Box.size[axis] <= 0 || dst.Box.size[axis] <= 0) continue;
                    float ratio = Mathf.Clamp(dst.Box.size[axis]/src.Box.size[axis],0.5f,2);
                    var candidate = scale;
                    candidate[axis] = Mathf.MoveTowards(scale[axis],ratio,0.25f);
                    if (candidate == scale) continue;
                    float score = Score(candidate);
                    if (score <= last && candidate[axis] != ratio)
                    {
                        // A subpixel change may land on the same mask. Probe the bounded endpoint.
                        candidate[axis] = ratio;
                        score = Score(candidate);
                    }
                    if (score > best) { best = score; winner = candidate; }
                }
                if (best <= last) break;
                scale = winner;
                steps.Add(new JObject { ["iou"] = best, ["scale"] = UnityMeshRegions.Vec(scale) });
            }
            var result = new JObject { ["before"] = before, ["after"] = best, ["steps"] = steps };
            if (best > before)
            {
                var edit = new JObject { ["region"] = src.Id, ["scale"] = UnityMeshRegions.Vec(scale) };
                if (doc["focus"] != null) edit["focus"] = doc["focus"];
                result.Merge(UnityRegionEdit.Preview(root,edit.ToString()));
            }
            return result;
        }
    }
}
