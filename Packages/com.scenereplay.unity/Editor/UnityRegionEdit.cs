using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Preview local vertex operations on private copies of native meshes.</summary>
    public static class UnityRegionEdit
    {
        internal static Vector3 Vector(JToken token, Vector3 fallback)
        {
            if (token == null) return fallback;
            if (token is not JArray a || a.Count != 3 || a.Any(n => n.Type != JTokenType.Float && n.Type != JTokenType.Integer))
                throw new ArgumentException("Expected three numbers.");
            var v = new Vector3((float)a[0], (float)a[1], (float)a[2]);
            if (!float.IsFinite(v.sqrMagnitude)) throw new ArgumentException("Expected finite coordinates.");
            return v;
        }

        /// <summary>Choose one region or explicit vertex indices, then translate or scale about their bounds.</summary>
        public static JObject Preview(GameObject root, string json)
        {
            var doc = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            var keys = new[] { "focus", "region", "vertices", "translate", "scale", "mirrorX", "surface" };
            if (doc.Properties().Any(p => !keys.Contains(p.Name)) || new[] { "region", "vertices", "surface" }.Count(k => doc[k] != null) != 1)
                throw new ArgumentException("Choose one region, surface or vertex set.");
            var scan = new UnityMeshRegions(root, (string)doc["focus"], doc["surface"] != null);
            if (root.TryGetComponent<UnityShapeModel>(out var model) && !model.IsImported)
                throw new ArgumentException("Use scene-geometry on generated models.");
            int[] ids;
            UnityMeshRegions.Region mirror = null;
            if (doc["mirrorX"] != null && (doc["mirrorX"].Type != JTokenType.Boolean || doc["region"] == null))
                throw new ArgumentException("mirrorX requires a region and a boolean flag.");
            if (doc["surface"] != null)
            {
                var surface = scan.Parts.SingleOrDefault(p => p.Id == (string)doc["surface"]) ??
                    throw new ArgumentException("Unknown surface.");
                // Move coincident seam copies together to keep neighboring faces connected.
                var positions = surface.Vertices.Select(i => scan.Points[i]).ToHashSet();
                ids = Enumerable.Range(0,scan.Points.Length).Where(i => positions.Contains(scan.Points[i])).ToArray();
            }
            else if (doc["region"] != null)
            {
                var part = scan.Parts.SingleOrDefault(p => p.Id == (string)doc["region"]) ??
                    throw new ArgumentException("Unknown region.");
                if ((bool?)doc["mirrorX"] == true && !UnityRegionSymmetry.Pairs(scan, out _).TryGetValue(part, out mirror))
                    throw new ArgumentException("No unique reflected counterpart.");
                ids = part.Vertices;
                var chosen = ids.ToHashSet();
                if (mirror != null) chosen.UnionWith(mirror.Vertices);
                if (scan.Parts.Any(p => p != part && p != mirror && p.Vertices.Any(chosen.Contains)))
                    throw new ArgumentException("Shared vertex index. Split the regions first.");
            }
            else
            {
                if (doc["vertices"] is not JArray list || list.Count < 1 || list.Count > 600000 ||
                    list.Any(t => t.Type != JTokenType.Integer || (int)t < 0 || (int)t >= scan.Points.Length))
                    throw new ArgumentException("Invalid vertex indices.");
                ids = list.Values<int>().Distinct().ToArray();
            }
            var delta = Vector(doc["translate"], Vector3.zero);
            var scale = Vector(doc["scale"], Vector3.one);
            if (Mathf.Min(scale.x,scale.y,scale.z) <= 0) throw new ArgumentException("Expected positive scale.");
            var box = new Bounds(scan.Points[ids[0]], Vector3.zero);
            foreach (int i in ids) box.Encapsulate(scan.Points[i]);
            var next = (Vector3[])scan.Points.Clone();
            foreach (int i in ids)
            {
                next[i] = box.center + Vector3.Scale(scan.Points[i] - box.center, scale) + delta;
                if (!float.IsFinite(next[i].sqrMagnitude)) throw new ArgumentException("Nonfinite result.");
            }
            if (mirror != null)
            {
                var pivot = mirror.Box.center;
                delta.x = -delta.x;
                foreach (int i in mirror.Vertices) next[i] = pivot + Vector3.Scale(scan.Points[i]-pivot, scale) + delta;
            }
            return Stage(root, scan, next);
        }

        internal static JObject Stage(GameObject root, UnityMeshRegions scan, Vector3[] next)
        {
            var filter = scan.Filter;
            var mesh = scan.Mesh;
            int changed = next.Where((p,i) => !p.Equals(scan.Points[i])).Count();
            if (changed == 0) throw new ArgumentException("No vertices would change.");
            Vector3 Normal(Vector3[] points, int a, int b, int c) => Vector3.Cross(points[b]-points[a], points[c]-points[a]);
            foreach (var part in scan.Parts)
            foreach (var f in part.Faces)
            {
                float dot = Vector3.Dot(Normal(scan.Points,f.a,f.b,f.c), Normal(next,f.a,f.b,f.c));
                if (!float.IsFinite(dot) || dot <= 0) throw new ArgumentException("Face would collapse or invert.");
            }
            var topology = mesh.triangles;
            var changes = new JArray(new JObject { ["mesh"] = mesh.name, ["changedVertices"] = changed });
            return JObject.Parse(UnityEditPreview.Stage(root, changes, 1, () =>
            {
                UnityModelEdit.RequireScene(root);
                if (filter == null || mesh == null || filter.sharedMesh != mesh || !filter.transform.IsChildOf(root.transform) ||
                    !scan.Points.SequenceEqual(mesh.vertices) || !topology.SequenceEqual(mesh.triangles))
                    throw new InvalidOperationException("shape.region.stale: preview again.");
                UnityModelEdit.Commit(() =>
                {
                    var copy = Object.Instantiate(mesh);
                    copy.name = mesh.name + " Edited";
                    copy.vertices = next;
                    copy.RecalculateBounds();
                    copy.RecalculateNormals();
                    if (mesh.tangents.Length > 0 && mesh.uv.Length > 0) copy.RecalculateTangents();
                    Undo.RegisterCreatedObjectUndo(copy, "Edit vertices");
                    Undo.RegisterCompleteObjectUndo(filter, "Assign edited mesh");
                    filter.sharedMesh = copy;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                    foreach (var collider in filter.GetComponents<MeshCollider>().Where(c => c.sharedMesh == mesh))
                    {
                        Undo.RegisterCompleteObjectUndo(collider, "Update collision mesh");
                        collider.sharedMesh = copy;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                    }
                });
                return 1;
            }));
        }
    }
}
