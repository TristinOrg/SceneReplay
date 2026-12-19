using System.Linq;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Infers local Y-up structural roles from relative geometry without object names.</summary>
    internal static class UnityRegionRoles
    {
        internal static void Infer(UnityMeshRegions scan)
        {
            var parts = scan.Parts;
            var whole = parts[0].Box;
            foreach (var part in parts) whole.Encapsulate(part.Box);
            float gap = whole.size.y * 0.04f;
            bool Flat(Part p) => p.Box.size.y < Mathf.Min(p.Box.size.x, p.Box.size.z) * 0.32f;
            bool Thin(Part p) => p.Box.size.y > Mathf.Max(p.Box.size.x, p.Box.size.z) * 2;
            bool Within(Part a, Part b) => a.Box.center.x >= b.Box.min.x && a.Box.center.x <= b.Box.max.x &&
                a.Box.center.z >= b.Box.min.z && a.Box.center.z <= b.Box.max.z;
            void Set(Part p, string role, string evidence, float score)
            {
                if (score <= p.Score) return;
                p.Role = role;
                p.Evidence = evidence;
                p.Score = score;
            }
            foreach (var panel in parts.Where(Flat))
            {
                var b = panel.Box;
                var legs = parts.Where(p => Thin(p) && Within(p, panel) &&
                    Mathf.Abs(p.Box.max.y - b.min.y) <= gap && p.Box.min.y <= whole.min.y + gap).ToList();
                var back = parts.FirstOrDefault(p => p != panel && p.Box.size.z < b.size.z * 0.32f &&
                    p.Box.size.x >= b.size.x * 0.55f && p.Box.size.y > b.size.y * 2 &&
                    Mathf.Abs(p.Box.center.x - b.center.x) < b.extents.x &&
                    Mathf.Abs(Mathf.Abs(p.Box.center.z - b.center.z) - b.extents.z) < b.size.z * 0.25f &&
                    Mathf.Abs(p.Box.min.y - b.max.y) <= gap);
                if (legs.Count >= 2)
                {
                    foreach (var leg in legs) Set(leg, "furniture.leg", "slender ground support under panel", 0.87f);
                    if (back != null)
                    {
                        Set(back, "furniture.back", "upright at seat edge", 0.88f);
                        Set(panel, "furniture.seat", "panel above supports with back", 0.90f);
                    }
                    else Set(panel, "furniture.top", "horizontal panel above supports", 0.78f);
                }
                if (parts.Any(p => p != panel && Flat(p) && Mathf.Abs(p.Box.center.y-b.center.y) > b.size.y &&
                    Mathf.Abs(p.Box.size.x-b.size.x) < b.size.x * 0.1f && Within(p, panel)))
                    Set(panel, "furniture.shelf", "repeated aligned horizontal panels", 0.62f);
            }
            foreach (var p in parts)
            {
                var s = p.Box.size;
                if (Flat(p)) Set(p, "geometry.panel", "thin horizontal extent", 0.4f);
                if (Thin(p)) Set(p, "geometry.post", "tall narrow extent", 0.4f);
                if (Mathf.Min(s.x,s.z) < 0.15f * Mathf.Min(s.y, Mathf.Max(s.x,s.z)))
                    Set(p, "geometry.upright", "thin vertical extent", 0.4f);
            }
        }
    }
}
