using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;
using Triangle = SceneReplay.Unity.Editor.UnityMeshContacts.Triangle;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Rank compatible algorithms by reconstructed silhouettes, volume and editable complexity.</summary>
    internal static class UnityRecoveryRanking
    {
        private static double Volume(Triangle[] faces,Vector3 origin)
        {
            double value = 0;
            foreach (var t in faces) value += Vector3.Dot(t.A-origin,Vector3.Cross(t.B-origin,t.C-origin))/6.0;
            return Math.Abs(value);
        }

        internal static ShapeNode Choose(UnityMeshRegions scan,Part part,ShapeNode primitive,
            JObject row,ref int budget,bool retainSurface,bool hybrid)
        {
            var candidates = new JArray();
            row["candidates"] = candidates;
            if (primitive != null && (!retainSurface || primitive.Type=="lowpoly/cube") && (float)row["max"] < 0.00001f && (float)row["volumeError"] < 0.00001f)
            {
                row["decision"] = "primitive within exact-fit tolerance";
                candidates.Add(new JObject { ["type"] = primitive.Type, ["residual"] = row["max"] });
                return primitive;
            }
            if (budget <= 0 || part.Faces.Count > 8192)
            {
                row["decision"] = "comparison budget exceeded; preserve original";
                return null;
            }
            var original = part.Faces.Select((f,i) => new Triangle(scan.Points[f.a],scan.Points[f.b],scan.Points[f.c],i)).ToArray();
            var origin = part.Box.center;
            double volume = Volume(original,origin);
            ShapeNode best = null;
            double minimum = double.PositiveInfinity;
            var sectioned=hybrid ? UnitySectionRecovery.Recover(scan,part) ?? UnitySteppedRecovery.Recover(scan,part) : null;
            var sampledEnds=hybrid ? UnityProfileRecovery.Cage(scan,part,true) : null;
            foreach (var node in new[] { primitive, UnityProfileRecovery.Lathe(scan,part),
                UnityProfileRecovery.Extrusion(scan,part), UnitySweepRecovery.Recover(scan,part), UnityProfileRecovery.Cage(scan,part), sectioned, sampledEnds })
            {
                if (node == null || budget <= 0) continue;
                budget--;
                var report = new JObject { ["type"] = node.Type };
                candidates.Add(report);
                var definition = new ShapeDefinition("Candidate",node);
                var compiler = ShapeAutomationCatalogRegistry.GetModelCompilers().FirstOrDefault(c => c.CanCompile(definition));
                if (compiler == null) { report["reason"] = "missing compiler"; continue; }
                GameObject temp = null;
                try
                {
                    temp = compiler.Compile(definition);
                    if (retainSurface || node==sectioned || node==sampledEnds)
                    {
                        bool matched=UnitySurfaceTransfer.Attach(scan,part,temp.transform,node.Type,
                            probe:true,sampledShell:node==sectioned,sampledEnds:node==sampledEnds);
                        report["correspondence"]=matched;
                        if (!matched)
                        {
                            report["reason"]="source vertex correspondence failed";
                            continue;
                        }
                    }
                    int remaining = 20000;
                    var faces = UnityMeshContacts.Read(temp.GetComponent<MeshRenderer>(),ref remaining);
                    var views = new UnityReviewRender(original).Compare(new UnityReviewRender(faces));
                    double error = Math.Abs(Volume(faces,origin)-volume)/Math.Max(1e-15,volume);
                    double complexity = Math.Min(0.02,(node.Profile.Count+node.Path.Count+node.ProfileCageSections.Sum(s=>s.Profile.Count()))*0.0002);
                    double loss = 1-views.Average() + error*0.25 + complexity;
                    report["views"] = new JArray(views);
                    report["volumeError"] = error;
                    report["loss"] = loss;
                    if (views.Min() < 0.93f || error > 0.06)
                    { report["reason"] = "shape outside tolerance"; continue; }
                    if (loss < minimum) { minimum = loss; best = node; }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                    ex is ShapeValidationException || ex is UnityShapeGenerationException)
                {
                    report["reason"] = ex.Message;
                }
                finally { if (temp != null) UnityEngine.Object.DestroyImmediate(temp); }
            }
            row["decision"] = best == null ? "no verified candidate; preserve original" : "lowest verified loss";
            if (best != null) row["loss"] = minimum;
            if (best!=null && (best==sectioned || best==sampledEnds))
            {
                if (best==sampledEnds) row["capSamples"]=true;
                else row["sampledCage"]=true;
                row["requiresSurface"]=true;
            }
            return best;
        }
    }
}
