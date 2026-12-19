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
            // A floor and wall need a shared footprint at the base, not just a thin bounding box.
            foreach (var slab in parts.Where(Flat))
            {
                var b = slab.Box;
                if (b.min.y > whole.min.y+gap) continue;
                foreach (var wall in parts.Where(p=>p!=slab && Within(p,slab)))
                {
                    var s = wall.Box.size;
                    if (Mathf.Abs(wall.Box.min.y-b.max.y)>gap || s.y < 4*b.size.y ||
                        Mathf.Min(s.x,s.z)>0.2f*Mathf.Min(s.y,Mathf.Max(s.x,s.z))) continue;
                    if (s.x<0.5f*b.size.x && s.z<0.5f*b.size.z) continue;
                    Set(slab,"building.floor","base slab beneath a spanning upright",0.86f);
                    Set(wall,"building.wall","thin spanning upright on base slab",0.86f);
                }
                if (slab.Role!="building.floor") continue;
                foreach (var column in parts.Where(p=>Thin(p) && Within(p,slab) &&
                    Mathf.Abs(p.Box.min.y-b.max.y)<=gap))
                    Set(column,"building.column","vertical support starting on floor",0.82f);
            }
            // Two coaxial circular solids of different diameters meeting at a cap.
            for (int axis=0;axis<3;axis++)
            {
                int x=(axis+1)%3, y=(axis+2)%3;
                bool Round(Part p)
                {
                    var s=p.Box.size;
                    if (s[x]<=0 || Mathf.Abs(s[x]-s[y])>s[x]*0.04f || p.Vertices.Length<16) return false;
                    var angles = new System.Collections.Generic.HashSet<int>();
                    foreach (int index in p.Vertices)
                    {
                        var v=scan.Points[index]-p.Box.center;
                        float radius=Mathf.Sqrt(v[x]*v[x]+v[y]*v[y]);
                        if (radius<s[x]*0.001f) continue;
                        if (Mathf.Abs(radius-s[x]*0.5f)>s[x]*0.025f) return false;
                        angles.Add(Mathf.RoundToInt(Mathf.Atan2(v[y],v[x])*16/Mathf.PI));
                    }
                    return angles.Count>=8;
                }
                var round = parts.Where(Round).ToArray();
                foreach (var shaft in round.Where(p=>p.Box.size[axis]>1.5f*p.Box.size[x]))
                foreach (var flange in round.Where(p=>p.Box.size[axis]<0.4f*p.Box.size[x]))
                {
                    float eps=shaft.Box.size[x]*0.025f;
                    var d=shaft.Box.center-flange.Box.center;
                    if (flange.Box.size[x]<1.3f*shaft.Box.size[x] || Mathf.Abs(d[x])>eps || Mathf.Abs(d[y])>eps ||
                        Mathf.Abs(Mathf.Abs(d[axis])-shaft.Box.extents[axis]-flange.Box.extents[axis])>eps) continue;
                    Set(shaft,"mechanical.shaft","long round solid with coaxial end flange",0.91f);
                    Set(flange,"mechanical.flange","wide disc touching coaxial shaft end",0.91f);
                }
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
