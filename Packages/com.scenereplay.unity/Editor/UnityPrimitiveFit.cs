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
            internal Vector2 Top, Bottom;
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
                if (directions.Count < 8 && Mathf.Abs(n.y) < 0.99f)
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
                Vector2 top = Vector2.zero, bottom = Vector2.zero;
                foreach (int i in part.Vertices)
                {
                    var v = Vector3.Scale(inverse * (scan.Points[i]-center),inv);
                    var width = new Vector2(Mathf.Abs(v.x),Mathf.Abs(v.z));
                    if (v.y > 0.9999f) top = Vector2.Max(top,width);
                    if (v.y < -0.9999f) bottom = Vector2.Max(bottom,width);
                }
                bool tapered = Mathf.Min(top.x,top.y,bottom.x,bottom.y) > 0.01f &&
                    (top-bottom).magnitude > 0.001f;
                double[] sums = new double[4];
                float[] maxima = new float[4];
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
                    if (tapered)
                    {
                        var section = Vector2.Lerp(bottom,top,(p.y+1)*0.5f);
                        Accumulate(3, Mathf.Max(y-1,Mathf.Max(x-section.x,z-section.y)));
                    }
                }
                foreach (int i in part.Vertices) Sample(scan.Points[i]);
                foreach (var f in part.Faces) Sample((scan.Points[f.a]+scan.Points[f.b]+scan.Points[f.c])/3);
                void Consider(int k, string type, double fraction)
                {
                    // Avoid arbitrary rotations of round cross-sections and inflated renderer AABBs.
                    if (angle != 0 && (k == 1 || k == 2) && Mathf.Abs(s.x-s.z) < 0.02f*Mathf.Max(s.x,s.z)) return;
                    var candidate = new Candidate
                    {
                        Type = type, Center = center, Size = s, Angle = angle/100f, Top = top, Bottom = bottom,
                        Rms = (float)Math.Sqrt(sums[k]/samples), Max = maxima[k],
                        VolumeError = (float)Math.Abs(1-Math.Abs(volume)/(fraction*s.x*s.y*s.z))
                    };
                    if (best == null || candidate.Score + 0.000001f < best.Score) best = candidate;
                }
                Consider(0, "lowpoly/cube", 1);
                Consider(1, "lowpoly/cylinder", Math.PI/4);
                Consider(2, "lowpoly/sphere", Math.PI/6);
                // Integral of the product of two linearly varying cross-section dimensions.
                if (tapered) Consider(3, "lowpoly/frustum",
                    (2*bottom.x*bottom.y + top.x*bottom.y + bottom.x*top.y + 2*top.x*top.y)/6.0);
            }
            return best;
        }

        /// <summary>Return diagnostics or a validated definition. Never silently omit unsupported geometry.</summary>
        public static JObject Run(GameObject root, string focus = null, bool report = false)
        {
            var scan = new UnityMeshRegions(root, focus);
            var group = new ShapeNode("reconstruction", "Reconstruction", ShapeTypes.Group);
            var rows = new JArray();
            int rejected = Recover(scan,group,rows);
            if (report) return new JObject { ["parts"] = rows, ["rejected"] = rejected };
            if (rejected > 0) throw new ArgumentException("shape.fit.rejected: inspect scene-fit-report before reconstruction.");
            var definition = new ShapeDefinition("Reconstruction", group);
            new ShapeDefinitionValidator().Validate(definition);
            return JObject.Parse(new ShapeJsonSerializer().Serialize(definition));
        }

        internal static int Recover(UnityMeshRegions scan, ShapeNode group, JArray rows, bool hybrid = false, bool radialEdit = false)
        {
            var materials = scan.Filter.GetComponent<MeshRenderer>()?.sharedMaterials ?? Array.Empty<Material>();
            int rejected = 0, budget = 96;
            foreach (var part in scan.Parts)
            {
                if (part.Degenerate)
                {
                    rows.Add(new JObject { ["id"]=part.Id,["role"]="unknown",["closed"]=false,
                        ["accepted"]=false,["decision"]=part.Evidence });
                    rejected++;
                    continue;
                }
                var fit = Fit(scan, part, out bool closed);
                bool ok = closed && fit != null && fit.Rms <= 0.035f && fit.Max <= 0.10f && fit.VolumeError <= 0.12f;
                rows.Add(new JObject { ["id"] = part.Id, ["role"] = part.Role, ["closed"] = closed, ["accepted"] = ok,
                    ["type"] = fit?.Type, ["rms"] = fit?.Rms, ["max"] = fit?.Max, ["volumeError"] = fit?.VolumeError,
                    ["yaw"] = fit?.Angle, ["size"] = fit == null ? null : UnityMeshRegions.Vec(fit.Size) });
                var row = (JObject)rows.Last;
                bool sampled=false;
                int[] rowsByVertex=null;
                var shell=!closed && budget>0 ? UnityOpenLathe.Recover(scan,part,hybrid,out sampled) : null;
                if (!closed && hybrid && budget>0 && shell==null)
                    shell=UnityRotaryRecovery.Recover(scan,part,out rowsByVertex);
                bool measuredShaft=false;
                int reliefSectors=0;
                if (!closed && hybrid && budget>0 && shell==null)
                {
                    shell=UnityShaftRecovery.Recover(scan,part,out rowsByVertex);
                    measuredShaft=shell!=null;
                }
                bool AddShell()
                {
                    if (shell!=null)
                    {
                        budget--;
                        if (rowsByVertex!=null)
                        {
                            part.RadialRows=rowsByVertex;
                            part.RadialProfile=shell.Profile;
                        }
                        try
                        {
                            if (UnityHybridRecovery.CanTransfer(shell,scan,part,sampledShell:sampled))
                            {
                                Decorate(shell,part);
                                group.Add(shell);
                                row["openShell"]=true;
                                if (sampled) row["sampledShell"]=true;
                                row["type"]=shell.Type;
                                row["parameters"]=JObject.FromObject(shell.Parameters);
                                row["points"]=shell.Profile.Count;
                                row["accepted"]=true;
                                if (reliefSectors>0) row["reliefSectors"]=reliefSectors;
                                else if (measuredShaft) row["shaft"]=true;
                                else if (closed) row["polarCaps"]=true;
                                if (rowsByVertex!=null) row["measuredRings"]=true;
                                row["decision"]=reliefSectors>0 ? "verified cyclic relief with measured outer radii and source surface" :
                                    rowsByVertex!=null ? "verified radial strips retaining source samples and cap triangulation" :
                                    sampled ? "mixed-resolution lathe rings with original indexed surface" :
                                    "oriented annular strips with verified vertex correspondence";
                                foreach (string key in new[] { "rms","max","volumeError","yaw","size" }) row.Remove(key);
                                return true;
                            }
                        }
                        catch (Exception e) when (e is ArgumentException || e is InvalidOperationException ||
                            e is ShapeValidationException || e is UnityShapeGenerationException)
                        {
                            row["decision"]=e.Message;
                        }
                    }
                    part.RadialRows=null;
                    part.RadialProfile=null;
                    return false;
                }
                bool AddRelief()
                {
                    if (!hybrid || budget<=0) return false;
                    part.Tube=null;
                    sampled=false;
                    shell=UnityReliefRecovery.Recover(scan,part,closed,out rowsByVertex,out reliefSectors);
                    return AddShell();
                }
                bool AddTube()
                {
                    if (!hybrid || budget<=0) return false;
                    var tube=UnityTubeRecovery.Recover(scan,part,closed);
                    if (tube==null) return false;
                    budget--;
                    try
                    {
                        if (!UnityHybridRecovery.CanTransfer(tube,scan,part)) return false;
                        Decorate(tube,part);
                        group.Add(tube);
                        row["accepted"]=true;
                        row["requiresSurface"]=true;
                        row["measuredSweep"]=true;
                        row["type"]=tube.Type;
                        row["points"]=tube.Profile.Count;
                        row["stations"]=tube.Path.Count;
                        row["decision"]="verified sweep strips with source sections in transported frames";
                        foreach (string key in new[] { "rms","max","volumeError","yaw","size" }) row.Remove(key);
                        return true;
                    }
                    catch (Exception e) when (e is ArgumentException || e is InvalidOperationException ||
                        e is ShapeValidationException || e is UnityShapeGenerationException)
                    {
                        row["decision"]=e.Message;
                        return false;
                    }
                }
                if (!closed)
                {
                    row["decision"]="open or inconsistent topology";
                    if (!AddShell() && !AddTube() && !AddRelief()) rejected++;
                    continue;
                }
                if (radialEdit && hybrid && budget>0)
                {
                    shell=UnityOpenLathe.Capped(scan,part,out sampled);
                    if (AddShell())
                    {
                        row.Remove("polarCaps");
                        row["indexedCaps"]=true;
                        row["decision"]="verified side strips with original polygon caps";
                        continue;
                    }
                }
                ShapeNode node = null;
                if (ok)
                {
                    node = new ShapeNode(part.Id, part.Role, fit.Type);
                    node.Transform.Position = new(fit.Center.x,fit.Center.y,fit.Center.z);
                    node.Transform.EulerAngles = new(0,fit.Angle,0);
                    node.Transform.Scale = new(fit.Size.x,fit.Size.y * (fit.Type == "lowpoly/cylinder" ? 0.5f : 1),fit.Size.z);
                    if (fit.Type == "lowpoly/frustum")
                    {
                        node.Parameters["topWidth"] = fit.Top.x;
                        node.Parameters["topDepth"] = fit.Top.y;
                        node.Parameters["bottomWidth"] = fit.Bottom.x;
                        node.Parameters["bottomDepth"] = fit.Bottom.y;
                    }
                }
                int slot = part.Faces[0].slot;
                var material = slot < materials.Length ? materials[slot] : null;
                bool retain = hybrid && (radialEdit || part.Faces.Any(f=>f.slot!=slot) ||
                    scan.Mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color) ||
                    (material!=null && material.GetTexturePropertyNames().Any(n=>material.GetTexture(n)!=null)));
                if (retain) row["requiresSurface"]=true;
                var chosen = UnityRecoveryRanking.Choose(scan,part,node,row,ref budget,retain,hybrid);
                row["accepted"] = chosen != null;
                if (chosen == null)
                {
                    // A closed polar mesh can exceed the tessellation budget used for generic ranking.
                    // Only accept a full, verified fan/strip correspondence and keep all native faces.
                    if (hybrid && budget>0)
                    {
                        shell=UnityPolarRecovery.Recover(scan,part,out rowsByVertex);
                        if (AddShell()) continue;
                        if (budget>0)
                        {
                            shell=UnityShaftRecovery.Recover(scan,part,out rowsByVertex);
                            measuredShaft=shell!=null;
                            if (AddShell()) continue;
                        }
                    }
                    if (!AddTube() && !AddRelief()) rejected++;
                    continue;
                }
                if (chosen != node)
                {
                    foreach (string key in new[] { "rms","max","volumeError","yaw","size" }) row.Remove(key);
                    row["points"] = chosen.Profile.Count;
                    if (chosen.ProfileCageSections.Count > 0)
                    {
                        row["sections"] = chosen.ProfileCageSections.Count;
                        row["points"] = chosen.ProfileCageSections[0].Profile.Count();
                    }
                    if (chosen.Path.Count > 0)
                        row["path"] = new JArray(chosen.Path.Select(p => new JArray(p.X,p.Y,p.Z)));
                }
                node = chosen;
                row["type"] = node.Type;
                if (node.Parameters.Count > 0) row["parameters"] = JObject.FromObject(node.Parameters);
                Decorate(node,part);
                group.Add(node);
            }
            void Decorate(ShapeNode node, Part part)
            {
                node.Appearance.ColorRole = part.Role;
                int slot = part.Faces[0].slot;
                var m = slot < materials.Length ? materials[slot] : null;
                var color = m != null && m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") :
                    m != null && m.HasProperty("_Color") ? m.GetColor("_Color") : Color.gray;
                node.Appearance.HasColorOverride = true;
                node.Appearance.Color = new(color.r,color.g,color.b);
            }
            return rejected;
        }
    }
}
