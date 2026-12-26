using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Audits active renderer bounds and proposes conservative, undoable support corrections.</summary>
    public static class UnitySceneQuality
    {
        private sealed class Part
        {
            internal Renderer Renderer;
            internal string Id;
            internal Bounds Box;
            internal Matrix4x4 Matrix;
            internal int Children;
            internal float Support;
            internal Part Base;
            internal bool Blocked;
        }

        /// <summary>Reports likely contact and proportion problems. Repair only creates a preview.</summary>
        public static string Analyze(GameObject root, float groundY = 0, float tolerance = 0.001f,
            float maxAspect = 20, bool repair = false, float maxCorrection = 0.25f)
            => AnalyzeInternal(root,groundY,tolerance,maxAspect,repair,maxCorrection,100);

        // A display page can truncate, but a baseline must compare every finding.
        internal const int BaselineLimit=4096;
        internal static string Audit(GameObject root)=>AnalyzeInternal(root,0,0.001f,20,false,0.25f,BaselineLimit);

        private static string AnalyzeInternal(GameObject root,float groundY,float tolerance,float maxAspect,
            bool repair,float maxCorrection,int limit)
        {
            UnityModelEdit.RequireScene(root);
            UnitySpatialRelations.ValidateTolerance(tolerance);
            if (!Finite(groundY) || !Finite(maxAspect) || maxAspect < 1 ||
                !Finite(maxCorrection) || maxCorrection <= 0)
                throw new ArgumentException("shape.quality.options: check ground height, aspect and correction limits.");

            var parts = Snapshot(root, groundY);
            var findings = new JArray();
            int total = 0;
            void Report(string code, Part part, string suggestion, float value, Part other = null)
            {
                total++;
                if (findings.Count >= limit) return;
                findings.Add(new JObject { ["code"] = code, ["id"] = part.Id, ["other"] = other?.Id,
                    ["value"] = value, ["suggestion"] = suggestion });
            }

            for (int i = 0; i < parts.Length; i++)
            {
                var a = parts[i];
                Vector3 size = a.Box.size;
                float shortest = Mathf.Min(size.x, size.y, size.z);
                float longest = Mathf.Max(size.x, size.y, size.z);
                if (shortest <= 0)
                {
                    a.Blocked = true;
                    Report("bounds.degenerate", a, "Check zero scale or flat geometry.", shortest);
                }
                else if (longest / shortest > maxAspect)
                {
                    a.Blocked = true;
                    Report("bounds.aspect", a, "Check the intended proportions before scaling.", longest / shortest);
                }
                for (int j = i + 1; j < parts.Length; j++)
                {
                    var b = parts[j];
                    Vector3 gap = UnitySpatialRelations.SignedGap(a.Box, b.Box);
                    if (gap.x >= -tolerance || gap.z >= -tolerance) continue;
                    if (gap.y < -tolerance)
                    {
                        Report("bounds.overlap", a, "Inspect the two renderers for intentional intersections.",
                            -Mathf.Max(gap.x, gap.y, gap.z), b);
                        a.Blocked = b.Blocked = true;
                    }
                    if (a.Box.max.y <= b.Box.min.y + tolerance) Support(a, b, tolerance);
                    if (b.Box.max.y <= a.Box.min.y + tolerance) Support(b, a, tolerance);
                }
            }

            var patch = new ShapePatchDocument();
            foreach (Part part in parts)
            {
                float gap = part.Box.min.y - part.Support;
                if (Mathf.Abs(gap) <= tolerance) continue;
                if (gap > 0)
                    Report("support.gap", part, "Check suspension or lower onto the indicated support.", gap, part.Base);
                else
                    Report("support.ground", part, "Check intentional embedding or raise to ground level.", -gap);

                if (!repair || part.Blocked || Mathf.Abs(gap) > maxCorrection || part.Children != 0 ||
                    part.Renderer is not MeshRenderer || part.Renderer.GetComponents<Renderer>().Length != 1) continue;
                if (part.Base != null && Mathf.Abs(part.Base.Box.min.y - part.Base.Support) > tolerance) continue;
                var t = part.Renderer.transform;
                Vector3 world = t.position - Vector3.up * gap;
                if (t.parent != null && Mathf.Abs(t.parent.localToWorldMatrix.determinant) < 1e-10f) continue;
                Vector3 local = t.parent == null ? world : t.parent.InverseTransformPoint(world);
                var moved = part.Box;
                moved.center -= Vector3.up * gap;
                if (parts.Any(p => p != part && Intersects(moved, p.Box, tolerance))) continue;
                patch.Operations.Add(new ShapePatchOperation
                {
                    Kind = ShapePatchOperationKind.UpdateNode, NodeId = part.Id,
                    Update = new ShapeNodeUpdate { Transform = new ShapeTransform
                    {
                        Position = local.ToForge(), EulerAngles = t.localEulerAngles.ToForge(), Scale = t.localScale.ToForge()
                    } }
                });
            }
            var report = new JObject
            {
                ["basis"] = "activeWorldAabb", ["renderers"] = parts.Length, ["total"] = total,
                ["truncated"] = total > findings.Count, ["findings"] = findings,
                ["repairCount"] = patch.Operations.Count
            };
            if (patch.Operations.Count > 64)
                report["repairError"] = "Select a smaller subtree to preview at most 64 corrections.";
            else if (patch.Operations.Count > 0)
                report["preview"] = JObject.Parse(UnityEditPreview.Preview(root,
                    new ShapeJsonSerializer().Serialize(patch), () => Verify(root, parts, groundY)));
            return report.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static void Support(Part lower, Part upper, float tolerance)
        {
            if (lower.Box.max.y > upper.Support)
            {
                upper.Support = lower.Box.max.y;
                upper.Base = lower;
            }
            // Moving a support could invalidate another correction or detach an existing contact.
            if (upper.Box.min.y - lower.Box.max.y <= tolerance) lower.Blocked = true;
        }

        private static bool Intersects(Bounds a, Bounds b, float tolerance)
        {
            Vector3 gap = UnitySpatialRelations.SignedGap(a, b);
            return gap.x < -tolerance && gap.y < -tolerance && gap.z < -tolerance;
        }

        private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);

        private static Part[] Snapshot(GameObject root, float ground)
        {
            var ids = root.GetComponent<UnityShapeModel>()?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var renderers = root.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
            if (renderers.Length > 1024)
                throw new ArgumentException("shape.quality.limit: select a subtree with at most 1024 active renderers.");
            return renderers.Select(r =>
            {
                Transform t = r.transform;
                if (!Finite(r.bounds.center.sqrMagnitude) || !Finite(r.bounds.size.sqrMagnitude))
                    throw new ArgumentException($"shape.bounds.invalid: invalid renderer bounds on '{t.name}'.");
                return new Part
                {
                    Renderer = r, Id = ids != null && ids.TryGetValue(t, out string id) ? id : $"unity:{t.GetInstanceID()}",
                    Box = r.bounds, Matrix = t.localToWorldMatrix, Children = t.childCount, Support = ground
                };
            }).ToArray();
        }

        private static void Verify(GameObject root, Part[] before, float ground)
        {
            var current = Snapshot(root, ground);
            if (current.Length != before.Length || current.Where((p, i) =>
                p.Renderer != before[i].Renderer || p.Id != before[i].Id || p.Children != before[i].Children ||
                !p.Box.Equals(before[i].Box) || !p.Matrix.Equals(before[i].Matrix)).Any())
                throw new InvalidOperationException("shape.edit.conflict: geometry changed. Run scene-quality again.");
        }
    }
}
