using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Edge-connected islands in one static mesh, in mesh-local coordinates.</summary>
    public sealed class UnityMeshRegions
    {
        internal sealed class Region
        {
            internal string Id;
            internal bool Degenerate;
            internal string Role = "unknown", Evidence = "insufficient";
            internal float Score, Curvature;
            internal Bounds Box;
            internal int[] Vertices;
            internal UnityTubeRecovery Tube;
            internal int[] RadialRows;
            internal IList<ForgeVector2> RadialProfile;
            internal readonly List<(int slot, int a, int b, int c)> Faces = new();
        }

        internal readonly MeshFilter Filter;
        internal readonly Mesh Mesh;
        internal readonly Vector3[] Points;
        internal readonly List<Region> Parts = new();
        internal static JArray Vec(Vector3 v) => new(v.x, v.y, v.z);

        internal UnityMeshRegions(GameObject root, string focus, bool surfaces = false, bool segments = false, bool curvature = false)
            : this(Resolve(root,focus),surfaces,segments,curvature) { }

        private static MeshFilter Resolve(GameObject root,string focus)
        {
            UnityModelEdit.RequireScene(root);
            return focus == null ? root.GetComponentsInChildren<MeshFilter>(true).SingleOrDefault() :
                UnityModelEdit.Resolve(root, root.GetComponent<UnityShapeModel>(), focus).GetComponent<MeshFilter>();
        }

        // Read-only inspection of an imported asset must not instantiate its scripts in the scene.
        internal UnityMeshRegions(MeshFilter filter,bool surfaces=false,bool segments=false,bool curvature=false,bool retainDegenerate=false)
        {
            Filter=filter;
            if (Filter == null || Filter.sharedMesh == null)
                throw new ArgumentException("shape.region.mesh: select one static mesh or supply its focus ID.");
            Mesh = Filter.sharedMesh;
            if (Mesh.vertexCount > 600000 || Mesh.blendShapeCount != 0 || Mesh.subMeshCount > 256)
                throw new ArgumentException("shape.region.limit: use a static mesh with at most 600k vertices and 256 slots.");
            Points = Mesh.vertices;
            var welded = new Dictionary<Vector3, int>();
            var ids = new int[Points.Length];
            for (int i = 0; i < Points.Length; i++)
            {
                if (!float.IsFinite(Points[i].sqrMagnitude)) throw new ArgumentException("Nonfinite vertex.");
                if (!welded.TryGetValue(Points[i], out ids[i])) welded.Add(Points[i], ids[i] = i);
            }
            var invalid = new Region { Degenerate=true,Evidence="zero-area source triangles" };
            var faces = new List<(int slot, int a, int b, int c)>();
            var parents = new List<int>();
            var edges = new Dictionary<(int, int), (int first, int second)>();
            int Find(int i)
            {
                while (parents[i] != i) { parents[i] = parents[parents[i]]; i = parents[i]; }
                return i;
            }
            void Join(int i, int j, int face)
            {
                var key = i < j ? (i, j) : (j, i);
                if (!edges.TryGetValue(key, out var pair)) edges.Add(key, (face, -1));
                else edges[key] = (pair.first, pair.second == -1 ? face : -2);
            }
            for (int s = 0; s < Mesh.subMeshCount; s++)
            {
                if (Mesh.GetTopology(s) != MeshTopology.Triangles || faces.Count + invalid.Faces.Count + Mesh.GetIndexCount(s)/3 > 200000)
                    throw new ArgumentException("shape.region.topology: expected at most 200k triangles.");
                var indices = Mesh.GetTriangles(s);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i+1], c = indices[i+2], f = faces.Count;
                    if (Vector3.Cross(Points[b]-Points[a], Points[c]-Points[a]).sqrMagnitude == 0)
                    {
                        if (!retainDegenerate) throw new ArgumentException("shape.region.degenerate: remove zero-area faces first.");
                        invalid.Faces.Add((s,a,b,c));
                        continue;
                    }
                    parents.Add(f);
                    faces.Add((s,a,b,c));
                    Join(ids[a], ids[b], f);
                    Join(ids[b], ids[c], f);
                    Join(ids[c], ids[a], f);
                }
            }
            // Four incident faces often mean that separate solids meet along an edge.
            Vector3 Normal(int index)
            {
                var f = faces[index];
                var normal = Vector3.Cross(Points[f.b]-Points[f.a],Points[f.c]-Points[f.a]);
                return normal / normal.magnitude;
            }
            bool Boundary(int a,int b)
            {
                var f = faces[a];
                var g = faces[b];
                if (f.slot != g.slot) return true;
                var normal = Normal(a);
                if (Vector3.Dot(normal,Normal(b)) > 0.8660254f) return false;
                // With outward winding the opposite vertex lies above the first plane at a valley.
                var delta = (Points[g.a]-Points[f.a])+(Points[g.b]-Points[f.a])+(Points[g.c]-Points[f.a]);
                return Vector3.Dot(normal,delta) > 1e-5f*delta.magnitude;
            }
            // Integrated normal curvature per triangle, excluding material and sharp crease boundaries.
            var bend = curvature ? new float[faces.Count] : null;
            var area = curvature ? new float[faces.Count] : null;
            if (curvature)
            {
                for (int i=0;i<faces.Count;i++)
                {
                    var f = faces[i];
                    area[i] = Vector3.Cross(Points[f.b]-Points[f.a],Points[f.c]-Points[f.a]).magnitude;
                }
                foreach (var pair in edges)
                {
                    var (a,b) = pair.Value;
                    if (b<0 || faces[a].slot!=faces[b].slot) continue;
                    float angle = Vector3.Angle(Normal(a),Normal(b));
                    if (angle<0.1f || angle>=40) continue;
                    float length = Vector3.Distance(Points[pair.Key.Item1],Points[pair.Key.Item2]);
                    float contribution = length*angle*Mathf.Deg2Rad;
                    bend[a] += contribution;
                    bend[b] += contribution;
                }
            }
            foreach (var edge in edges.Values)
            {
                if (edge.second < 0 || (segments && Boundary(edge.first,edge.second))) continue;
                if (curvature)
                {
                    var (a,b) = edge;
                    if (faces[a].slot!=faces[b].slot || Vector3.Angle(Normal(a),Normal(b))>=40) continue;
                    float ka = bend[a]/area[a], kb = bend[b]/area[b];
                    // Split at planar transitions or abrupt changes of radius.
                    if (Mathf.Max(ka,kb)>4*Mathf.Min(ka,kb)) continue;
                }
                if (surfaces && Vector3.Dot(Normal(edge.first),Normal(edge.second)) < 0.8660254f) continue;
                parents[Find(edge.first)] = Find(edge.second);
            }
            var map = new Dictionary<int, Region>();
            for (int i = 0; i < faces.Count; i++)
            {
                int key = Find(i);
                if (!map.TryGetValue(key, out var region))
                {
                    if (Parts.Count >= 1024) throw new ArgumentException("shape.region.limit: over 1024 islands.");
                    region = new Region { Id = (curvature ? "curve" : segments ? "part" : surfaces ? "s" : "r") + Parts.Count };
                    Parts.Add(region);
                    map.Add(key, region);
                }
                region.Faces.Add(faces[i]);
                if (curvature) region.Curvature = Mathf.Max(region.Curvature,bend[i]/area[i]);
            }
            if (Parts.Count==0 && invalid.Faces.Count>0)
                throw new ArgumentException("shape.region.degenerate: no usable faces.");
            if (Parts.Count == 0) throw new ArgumentException("shape.region.empty: no faces.");
            foreach (var part in Parts)
            {
                part.Vertices = part.Faces.SelectMany(f => new[] { f.a, f.b, f.c }).Distinct().ToArray();
                part.Box = new Bounds(Points[part.Vertices[0]], Vector3.zero);
                foreach (int i in part.Vertices) part.Box.Encapsulate(Points[i]);
            }
            if (curvature)
            {
                foreach (var p in Parts)
                {
                    p.Role = p.Curvature>0 ? "surface.curved" : "surface.planar";
                    p.Evidence = "edge turning per triangle area";
                    p.Score = 0.8f;
                }
            }
            else if (!surfaces) UnityRegionRoles.Infer(this);
            else foreach (var part in Parts)
            {
                Vector3 sum = Vector3.zero;
                foreach (var f in part.Faces)
                    sum += Vector3.Cross(Points[f.b]-Points[f.a],Points[f.c]-Points[f.a]);
                if (sum.sqrMagnitude <= 0) continue;
                float up = sum.y/sum.magnitude;
                part.Role = up > 0.9f ? "surface.top" : up < -0.9f ? "surface.bottom" :
                    Mathf.Abs(up) < 0.1f ? "surface.side" : "surface.slope";
                part.Score = 0.65f;
                part.Evidence = "area-weighted local normal";
            }
            // Keep the original indices and material slots. Invalid faces must never
            // contribute edges, structural evidence or controls to a healthy region.
            if (invalid.Faces.Count>0)
            {
                if (Parts.Count>=1024) throw new ArgumentException("shape.region.limit: over 1024 islands.");
                invalid.Id="r"+Parts.Count;
                invalid.Vertices=invalid.Faces.SelectMany(f=>new[]{f.a,f.b,f.c}).Distinct().ToArray();
                invalid.Box=new Bounds(Points[invalid.Vertices[0]],Vector3.zero);
                foreach (int i in invalid.Vertices) invalid.Box.Encapsulate(Points[i]);
                Parts.Add(invalid);
            }
        }

        /// <summary>Inspect islands without modifying the source mesh.</summary>
        public static JObject Inspect(GameObject root, string focus = null, bool surfaces = false, bool segments = false, bool curvature = false,
            bool retainDegenerate = false)
        {
            var scan = new UnityMeshRegions(Resolve(root,focus),surfaces,segments,curvature,retainDegenerate);
            var rows = new JArray();
            foreach (var p in scan.Parts)
                rows.Add(new JObject { ["id"] = p.Id, ["vertices"] = p.Vertices.Length, ["triangles"] = p.Faces.Count,
                    ["role"] = p.Role, ["evidence"] = p.Evidence, ["score"] = p.Score,
                    ["center"] = Vec(p.Box.center), ["size"] = Vec(p.Box.size),
                    ["slots"] = new JArray(p.Faces.Select(f => f.slot).Distinct()) });
            if (curvature)
                for (int i=0;i<scan.Parts.Count;i++)
                    rows[i]["peakCurvature"] = scan.Parts[i].Curvature;
            return new JObject { ["regions"] = rows, ["total"] = rows.Count };
        }

        /// <summary>Create a separate local-space assembly with compact meshes and preserved material slots.</summary>
        public static JObject Split(GameObject root, string focus = null)
        {
            var scan = new UnityMeshRegions(root, focus);
            var mesh = scan.Mesh;
            var materials = scan.Filter.GetComponent<MeshRenderer>()?.sharedMaterials ?? Array.Empty<Material>();
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var colors = mesh.colors;
            var uv = new List<Vector4>[8];
            for (int i = 0; i < 8; i++) mesh.GetUVs(i, uv[i] = new List<Vector4>());
            GameObject result = null;
            UnityModelEdit.Commit(() =>
            {
                result = new GameObject(scan.Filter.name + " Regions");
                Undo.RegisterCreatedObjectUndo(result, "Split mesh");
                var bindings = new Dictionary<Transform, string> { [result.transform] = "regions" };
                foreach (var part in scan.Parts)
                {
                    var child = new GameObject(part.Id);
                    Undo.RegisterCreatedObjectUndo(child, "Split part");
                    Undo.SetTransformParent(child.transform, result.transform, "Split part");
                    child.transform.localPosition = part.Box.center;
                    bindings.Add(child.transform, part.Id);
                    var copy = new Mesh { name = part.Id, indexFormat = mesh.indexFormat };
                    Undo.RegisterCreatedObjectUndo(copy, "Create region mesh");
                    var ids = part.Vertices;
                    var remap = ids.Select((v,i) => (v,i)).ToDictionary(p => p.v, p => p.i);
                    copy.vertices = ids.Select(i => scan.Points[i] - part.Box.center).ToArray();
                    if (normals.Length > 0) copy.normals = ids.Select(i => normals[i]).ToArray();
                    if (tangents.Length > 0) copy.tangents = ids.Select(i => tangents[i]).ToArray();
                    if (colors.Length > 0) copy.colors = ids.Select(i => colors[i]).ToArray();
                    for (int k = 0; k < 8; k++)
                        if (uv[k].Count > 0) copy.SetUVs(k, ids.Select(i => uv[k][i]).ToList());
                    var groups = part.Faces.GroupBy(f => f.slot).ToArray();
                    copy.subMeshCount = groups.Length;
                    for (int k = 0; k < groups.Length; k++)
                        copy.SetTriangles(groups[k].SelectMany(f => new[] { remap[f.a], remap[f.b], remap[f.c] }).ToArray(), k);
                    Undo.AddComponent<MeshFilter>(child).sharedMesh = copy;
                    Undo.AddComponent<MeshRenderer>(child).sharedMaterials = groups.Select(group =>
                        group.Key < materials.Length ? materials[group.Key] : null).ToArray();
                }
                var model = Undo.AddComponent<UnityShapeModel>(result);
                model.BindNative(bindings);
                var roles = scan.Parts.ToDictionary(p => p.Id);
                foreach (var pair in model.EnumerateSemantics())
                    if (roles.TryGetValue(bindings[pair.Key], out var part) && part.Score >= 0.6f)
                        pair.Value.RoleOverride = part.Role;
                Selection.activeGameObject = result;
            });
            return new JObject { ["parts"] = scan.Parts.Count, ["name"] = result.name };
        }
    }
}
