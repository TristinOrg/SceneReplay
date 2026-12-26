using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Tests actual world-space triangles, including coplanar contacts, without creating colliders.</summary>
    public static class UnityMeshContacts
    {
        internal readonly struct Triangle
        {
            internal readonly Vector3 A, B, C, Normal;
            internal readonly Bounds Box;
            internal readonly int Index;
            internal Triangle(Vector3 a, Vector3 b, Vector3 c, int index)
            {
                Index = index;
                A = a; B = b; C = c;
                Normal = Vector3.Cross(b - a, c - a);
                Box = new Bounds(a, Vector3.zero);
                Box.Encapsulate(b);
                Box.Encapsulate(c);
            }
            internal Vector3 Edge(int i) => i == 0 ? B - A : i == 1 ? C - B : A - C;
            internal void Project(Vector3 origin, Vector3 axis, out float min, out float max)
            {
                float x = Vector3.Dot(A - origin, axis);
                float y = Vector3.Dot(B - origin, axis);
                float z = Vector3.Dot(C - origin, axis);
                min = Mathf.Min(x, Mathf.Min(y, z));
                max = Mathf.Max(x, Mathf.Max(y, z));
            }
        }

        private sealed class Surface
        {
            internal string Id;
            internal Bounds Bounds;
            internal Triangle[] Faces;
            internal bool Moving, Reshaped;
        }

        private static bool Separates(in Triangle a, in Triangle b, Vector3 axis, float tolerance)
        {
            float length = axis.magnitude;
            if (length < 1e-15f) return false;
            axis /= length;
            a.Project(a.A, axis, out var lo, out var hi);
            b.Project(a.A, axis, out var low, out var high);
            return lo - high > tolerance || low - hi > tolerance;
        }

        private static bool Cuts(in Triangle surface, in Triangle other, float tolerance)
        {
            other.Project(surface.A, surface.Normal / surface.Normal.magnitude, out float min, out float max);
            return min < -tolerance && max > tolerance;
        }

        // Straddling both planes is insufficient when the two cuts meet only at an endpoint.
        private static bool Crosses(in Triangle a, in Triangle b, float tolerance)
        {
            if (!Cuts(a,b,tolerance) || !Cuts(b,a,tolerance)) return false;
            Vector3 direction = Vector3.Cross(a.Normal/a.Normal.magnitude,b.Normal/b.Normal.magnitude);
            if (direction.sqrMagnitude < 1e-14f) return false;
            direction /= direction.magnitude;
            Vector3 origin = a.A;
            (float low,float high) Interval(Triangle face,Triangle plane)
            {
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                void Edge(Vector3 u, Vector3 v)
                {
                    float du = Vector3.Dot(u-plane.A,plane.Normal);
                    float dv = Vector3.Dot(v-plane.A,plane.Normal);
                    if ((du > 0) == (dv > 0)) return;
                    float t = Vector3.Dot((u-origin)+(v-u)*(du/(du-dv)),direction);
                    low = Mathf.Min(low,t);
                    high = Mathf.Max(high,t);
                }
                Edge(face.A,face.B); Edge(face.B,face.C); Edge(face.C,face.A);
                return (low,high);
            }
            var x = Interval(a,b);
            var y = Interval(b,a);
            return Mathf.Min(x.high,y.high)-Mathf.Max(x.low,y.low) > tolerance;
        }

        internal static bool Intersects(in Triangle a, in Triangle b, float tolerance)
        {
            if (Separates(a, b, a.Normal, tolerance) || Separates(a, b, b.Normal, tolerance)) return false;
            for (int i = 0; i < 3; i++)
            {
                // In-plane axes handle coplanar triangles with overlapping bounding boxes.
                if (Separates(a, b, Vector3.Cross(a.Normal, a.Edge(i)), tolerance) ||
                    Separates(a, b, Vector3.Cross(b.Normal, b.Edge(i)), tolerance)) return false;
                for (int j = 0; j < 3; j++)
                    if (Separates(a, b, Vector3.Cross(a.Edge(i), b.Edge(j)), tolerance)) return false;
            }
            return true;
        }

        internal static Triangle[] Read(Renderer renderer, ref int remaining, Mesh projected = null, Matrix4x4? motion = null,
            Vector3[] positions = null)
        {
            Mesh temporary = null;
            try
            {
                Mesh mesh;
                if (renderer is SkinnedMeshRenderer skin)
                {
                    if (skin.sharedMesh == null) throw new ArgumentException("shape.mesh.empty: missing skin.");
                    temporary = new Mesh();
                    // Transforming to world space below must apply the FBX unit scale exactly once.
                    skin.BakeMesh(temporary,true);
                    mesh = temporary;
                }
                else mesh = projected ?? renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) throw new ArgumentException($"shape.mesh.empty: missing mesh on {renderer.name}.");
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    if (mesh.GetTopology(i) != MeshTopology.Triangles)
                        throw new ArgumentException("shape.mesh.topology: only triangle meshes are supported.");
                    remaining -= (int)(mesh.GetIndexCount(i) / 3);
                    if (remaining < 0) throw new ArgumentException("shape.mesh.limit: narrow selection to 200000 triangles.");
                }
                var vertices = positions == null ? mesh.vertices : (Vector3[])positions.Clone();
                var indices = mesh.triangles;
                var matrix = (motion ?? Matrix4x4.identity)*renderer.localToWorldMatrix;
                for (int i = 0; i < vertices.Length; i++)
                {
                    vertices[i] = matrix.MultiplyPoint3x4(vertices[i]);
                    if (float.IsNaN(vertices[i].sqrMagnitude) || float.IsInfinity(vertices[i].sqrMagnitude))
                        throw new ArgumentException("shape.mesh.invalid: non-finite world vertex.");
                }
                var faces = new List<Triangle>(indices.Length / 3);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var triangle = new Triangle(vertices[indices[i]], vertices[indices[i+1]], vertices[indices[i+2]], i / 3);
                    if (triangle.Normal.sqrMagnitude > 1e-24f) faces.Add(triangle);
                }
                if (faces.Count == 0) throw new ArgumentException("shape.mesh.empty: no usable triangles.");
                return faces.OrderBy(t => t.Box.min.x).ToArray();
            }
            finally { if (temporary != null) UnityEngine.Object.DestroyImmediate(temporary); }
        }

        private static bool Near(Bounds a, Bounds b, float tolerance)
        {
            var gap = UnitySpatialRelations.SignedGap(a, b);
            return gap.x <= tolerance && gap.y <= tolerance && gap.z <= tolerance;
        }

        // A closed, consistently wound shell subtends +/-4 pi at an interior point.
        // Report this separately because open and disconnected meshes do not define a reliable solid.
        private static bool InteriorSample(Surface outer, Surface inner, ref int budget)
        {
            if (!outer.Bounds.Contains(inner.Bounds.min) || !outer.Bounds.Contains(inner.Bounds.max)) return false;
            var point = inner.Faces[0].A;
            double sum = 0;
            foreach (var face in outer.Faces)
            {
                if (--budget < 0) throw new InvalidOperationException("shape.mesh.limit: simplify dense meshes.");
                var a = (face.A - point).normalized;
                var b = (face.B - point).normalized;
                var c = (face.C - point).normalized;
                sum += 2 * Math.Atan2(Vector3.Dot(a, Vector3.Cross(b, c)),
                    1.0 + Vector3.Dot(a, b) + Vector3.Dot(b, c) + Vector3.Dot(c, a));
            }
            return Math.Abs(Math.Abs(sum) - 4 * Math.PI) < 0.001;
        }

        /// <summary>Returns mesh pairs and sample triangle indices. Contact includes tangency and coplanar overlap.</summary>
        public static string Scan(GameObject root, float tolerance = 0.00001f, string focus = null) =>
            Project(root,null,Matrix4x4.identity,tolerance,focus).ToString();

        internal static JObject Project(GameObject root,Transform moving,Matrix4x4 motion,
            float tolerance=0.00001f,string focus=null,Transform reshaped=null,Vector3[] positions=null,
            HashSet<(int,int,int,int)> contactsByFace=null)
        {
            UnityModelEdit.RequireScene(root);
            UnitySpatialRelations.ValidateTolerance(tolerance);
            var model = root.GetComponent<UnityShapeModel>();
            var ids = model?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var surfaces = new List<Surface>();
            int remaining = 200000;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || (renderer is not MeshRenderer && renderer is not SkinnedMeshRenderer)) continue;
                Transform t = renderer.transform;
                bool moves=moving!=null && t.IsChildOf(moving);
                var faces = Read(renderer, ref remaining,motion:moves ? motion : (Matrix4x4?)null,
                    positions:t==reshaped ? positions : null);
                var box = faces[0].Box;
                foreach (var face in faces) box.Encapsulate(face.Box);
                surfaces.Add(new Surface { Id = ids != null && ids.TryGetValue(t, out var id) ? id : $"unity:{t.GetInstanceID()}",
                    Moving=moves, Reshaped=t==reshaped, Bounds = box, Faces = faces });
                if (surfaces.Count > 1024) throw new ArgumentException("shape.mesh.limit: select fewer renderers.");
            }
            if (focus != null && !surfaces.Any(s => s.Id == focus)) throw new ArgumentException("shape.mesh.focus: select a visible mesh ID.");
            int tests = 0, broad = 0, total = 0, budget = 5000000;
            var results = new JArray();
            for (int i = 0; i < surfaces.Count; i++)
            for (int j = i + 1; j < surfaces.Count; j++)
            {
                var a = surfaces[i];
                var b = surfaces[j];
                if ((moving!=null || reshaped!=null) && !a.Reshaped && !b.Reshaped && a.Moving==b.Moving) continue;
                if (focus != null && a.Id != focus && b.Id != focus) continue;
                if (!Near(a.Bounds, b.Bounds, tolerance)) continue;
                broad++;
                int contacts = 0, crossings = 0;
                var samples = new JArray();
                for (int x = 0; x < a.Faces.Length; x++)
                {
                    var first = a.Faces[x];
                    if (!Near(first.Box, b.Bounds, tolerance)) continue;
                    for (int y = 0; y < b.Faces.Length; y++)
                    {
                        if (--budget < 0) throw new InvalidOperationException("shape.mesh.limit: narrow the scan or simplify dense meshes.");
                        var second = b.Faces[y];
                        if (second.Box.min.x > first.Box.max.x + tolerance) break;
                        if (!Near(first.Box, second.Box, tolerance)) continue;
                        tests++;
                        if (!Intersects(first, second, tolerance)) continue;
                        contacts++;
                        if (contactsByFace!=null)
                        {
                            if (contactsByFace.Count>=65536)
                                throw new ArgumentException("shape.mesh.limit: narrow the contact check to fewer faces.");
                            contactsByFace.Add((i,j,first.Index,second.Index));
                        }
                        if (Crosses(first, second, tolerance)) crossings++;
                        if (samples.Count < 3) samples.Add(new JArray(first.Index, second.Index));
                    }
                }
                string enclosed = null;
                if (contacts == 0)
                {
                    if (InteriorSample(a, b, ref budget)) enclosed = b.Id;
                    else if (InteriorSample(b, a, ref budget)) enclosed = a.Id;
                    else continue;
                }
                total++;
                if (results.Count < 100)
                    results.Add(new JObject { ["a"] = a.Id, ["b"] = b.Id, ["contactPairs"] = contacts,
                        ["transversePairs"] = crossings, ["possiblyEnclosed"] = enclosed, ["samples"] = samples });
            }
            return new JObject { ["basis"] = "worldTriangles", ["renderers"] = surfaces.Count, ["broadPairs"] = broad,
                ["triangleTests"] = tests, ["total"] = total, ["truncated"] = total > results.Count,
                ["pairs"] = results };
        }
    }
}
