using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Conservative primitive reconstruction of closed static components in mesh coordinates.</summary>
    public static class UnityPrimitiveFit
    {
        private sealed class Candidate
        {
            internal string Type;
            internal Vector3 Center, Size;
            internal float Angle, Rms, Max, VolumeError;
            internal float Score => Rms + VolumeError * 0.25f;
        }

        private static Candidate Fit(UnityMeshRegions scan, Part part, out bool closed)
        {
            var edges = new Dictionary<(Vector3,Vector3),int>();
            void Edge(Vector3 a, Vector3 b)
            {
                edges.TryGetValue((a,b), out int count);
                edges[(a,b)] = count+1;
            }
            var directions = new HashSet<int> { 0 };
            double volume = 0;
            var origin = part.Box.center;
            foreach (var f in part.Faces)
            {
                var a = scan.Points[f.a];
                var b = scan.Points[f.b];
                var c = scan.Points[f.c];
                Edge(a,b); Edge(b,c); Edge(c,a);
                volume += Vector3.Dot(a-origin, Vector3.Cross(b-origin,c-origin)) / 6.0;
                var n = Vector3.Cross(b-a,c-a).normalized;
                if (directions.Count < 8 && Mathf.Abs(n.y) < 0.001f)
                    directions.Add(Mathf.RoundToInt(Mathf.Atan2(n.x,n.z)*Mathf.Rad2Deg*100) % 9000);
            }
            closed = edges.All(e => e.Value == 1 && edges.ContainsKey((e.Key.Item2,e.Key.Item1)));
            Candidate best = null;
            foreach (int angle in directions.OrderBy(Math.Abs).ThenBy(x => x))
            {
                var rotation = Quaternion.Euler(0, angle/100f, 0);
                var inverse = Quaternion.Inverse(rotation);
                var box = new Bounds(Vector3.zero, Vector3.zero);
                foreach (int i in part.Vertices) box.Encapsulate(inverse * (scan.Points[i]-origin));
                var s = box.size;
                if (Mathf.Min(s.x,s.y,s.z) < 0.00001f) continue;
                var center = origin + rotation * box.center;
                var inv = new Vector3(2/s.x,2/s.y,2/s.z);
                double[] sums = new double[3];
                float[] maxima = new float[3];
                int samples = 0;
                void Accumulate(int k, float distance)
                {
                    float error = Mathf.Abs(distance) * 0.5f;
                    sums[k] += error * error;
                    maxima[k] = Mathf.Max(maxima[k],error);
                }
                void Sample(Vector3 point)
                {
                    samples++;
                    var p = Vector3.Scale(inverse * (point-center), inv);
                    float x = Mathf.Abs(p.x), y = Mathf.Abs(p.y), z = Mathf.Abs(p.z);
                    Accumulate(0, Mathf.Max(x,Mathf.Max(y,z))-1);
                    Accumulate(1, Mathf.Max(Mathf.Sqrt(x*x+z*z), y)-1);
                    Accumulate(2, p.magnitude-1);
                }
                foreach (int i in part.Vertices) Sample(scan.Points[i]);
                foreach (var f in part.Faces) Sample((scan.Points[f.a]+scan.Points[f.b]+scan.Points[f.c])/3);
                void Consider(int k, string type, double fraction)
                {
                    // Avoid arbitrary rotations of round cross-sections and inflated renderer AABBs.
                    if (angle != 0 && k != 0 && Mathf.Abs(s.x-s.z) < 0.02f*Mathf.Max(s.x,s.z)) return;
                    var candidate = new Candidate
                    {
                        Type = type, Center = center, Size = s, Angle = angle/100f,
                        Rms = (float)Math.Sqrt(sums[k]/samples), Max = maxima[k],
                        VolumeError = (float)Math.Abs(1-Math.Abs(volume)/(fraction*s.x*s.y*s.z))
                    };
                    if (best == null || candidate.Score + 0.000001f < best.Score) best = candidate;
                }
                Consider(0, "lowpoly/cube", 1);
                Consider(1, "lowpoly/cylinder", Math.PI/4);
                Consider(2, "lowpoly/sphere", Math.PI/6);
            }
            return best;
        }

        /// <summary>Return diagnostics or a validated definition. Never silently omit unsupported geometry.</summary>
        public static JObject Run(GameObject root, string focus = null, bool report = false)
        {
            var scan = new UnityMeshRegions(root, focus);
            var group = new ShapeNode("reconstruction", "Reconstruction", ShapeTypes.Group);
            var rows = new JArray();
            var materials = scan.Filter.GetComponent<MeshRenderer>()?.sharedMaterials ?? Array.Empty<Material>();
            int rejected = 0;
            foreach (var part in scan.Parts)
            {
                var fit = Fit(scan, part, out bool closed);
                bool ok = closed && fit != null && fit.Rms <= 0.035f && fit.Max <= 0.10f && fit.VolumeError <= 0.12f;
                rows.Add(new JObject { ["id"] = part.Id, ["role"] = part.Role, ["closed"] = closed, ["accepted"] = ok,
                    ["type"] = fit?.Type, ["rms"] = fit?.Rms, ["max"] = fit?.Max, ["volumeError"] = fit?.VolumeError,
                    ["yaw"] = fit?.Angle, ["size"] = fit == null ? null : UnityMeshRegions.Vec(fit.Size) });
                if (!ok) { rejected++; continue; }
                var node = new ShapeNode(part.Id, part.Role, fit.Type);
                node.Transform.Position = new(fit.Center.x,fit.Center.y,fit.Center.z);
                node.Transform.EulerAngles = new(0,fit.Angle,0);
                node.Transform.Scale = new(fit.Size.x,fit.Size.y * (fit.Type == "lowpoly/cylinder" ? 0.5f : 1),fit.Size.z);
                node.Appearance.ColorRole = part.Role;
                int slot = part.Faces[0].slot;
                var m = slot < materials.Length ? materials[slot] : null;
                var color = m != null && m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") :
                    m != null && m.HasProperty("_Color") ? m.GetColor("_Color") : Color.gray;
                node.Appearance.HasColorOverride = true;
                node.Appearance.Color = new(color.r,color.g,color.b);
                group.Add(node);
            }
            if (report) return new JObject { ["parts"] = rows, ["rejected"] = rejected };
            if (rejected > 0) throw new ArgumentException("shape.fit.rejected: inspect scene-fit-report before reconstruction.");
            var definition = new ShapeDefinition("Reconstruction", group);
            new ShapeDefinitionValidator().Validate(definition);
            return JObject.Parse(new ShapeJsonSerializer().Serialize(definition));
        }
    }
}
