using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Triangle = SceneReplay.Unity.Editor.UnityMeshContacts.Triangle;

namespace SceneReplay.Unity.Editor
{
    // Orthographic depth and ID buffers are deterministic even on headless CI machines.
    internal sealed class UnityReviewRender
    {
        private readonly int size;
        private readonly Color32[] pixels;
        private readonly List<(string Id, Triangle[] Faces, Color Color)> parts = new();
        private readonly Bounds bounds;
        private readonly bool[][] masks = new bool[4][];
        internal readonly HashSet<string> Hidden = new(StringComparer.Ordinal);
        internal readonly int[] Coverage = new int[4];
        internal int Count => parts.Count;
        private long budget = 120000000;
        internal long PixelCost => 120000000 - budget;
        internal Bounds SceneBounds => bounds;
        internal readonly bool[] Clipped = new bool[4];

        // External masks and all search trials share the same world-space camera calibration.
        internal bool[][] Calibrated(Vector3 center,float span)
        {
            RenderAll(new Bounds(center,Vector3.one*span),0.44f*span);
            return masks;
        }

        internal UnityReviewRender(Triangle[] triangles)
        {
            size = 128;
            pixels = new Color32[4*size*size];
            bounds = triangles[0].Box;
            foreach (var triangle in triangles) bounds.Encapsulate(triangle.Box);
            parts.Add(("candidate",triangles,Color.gray));
        }

        private readonly bool positiveZFront;
        internal UnityReviewRender(GameObject root, int resolution, bool defer = false, Dictionary<Transform,Mesh> projected = null,
            bool positiveZFront = false, Transform moveRoot = null, Matrix4x4? motion = null)
        {
            this.positiveZFront=positiveZFront;
            if (resolution < 128 || resolution > 512) throw new ArgumentOutOfRangeException(nameof(resolution));
            size = resolution;
            pixels = new Color32[4 * size * size];
            var ids = root.GetComponent<UnityShapeModel>()?.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            int remaining = 200000;
            var block = new MaterialPropertyBlock();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || (renderer is not MeshRenderer && renderer is not SkinnedMeshRenderer)) continue;
                Mesh replacement = null;
                projected?.TryGetValue(renderer.transform,out replacement);
                bool moving = moveRoot != null && renderer.transform.IsChildOf(moveRoot);
                var faces = UnityMeshContacts.Read(renderer, ref remaining,replacement,moving ? motion : null);
                if (parts.Count == 0) bounds = faces[0].Box;
                foreach (var face in faces) bounds.Encapsulate(face.Box);
                var t = renderer.transform;
                string id = ids != null && ids.TryGetValue(t, out var stable) ? stable : $"unity:{t.GetInstanceID()}";
                renderer.GetPropertyBlock(block);
                Color color = new(0.49f, 0.60f, 0.68f);
                Material m = renderer.sharedMaterial;
                if (block.HasColor("_BaseColor")) color = block.GetColor("_BaseColor");
                else if (block.HasColor("_Color")) color = block.GetColor("_Color");
                else if (m != null && m.HasProperty("_BaseColor")) color = m.GetColor("_BaseColor");
                else if (m != null && m.HasProperty("_Color")) color = m.GetColor("_Color");
                parts.Add((id, faces, color));
                Hidden.Add(id);
            }
            if (parts.Count == 0) throw new ArgumentException("shape.review.empty: select active mesh renderers.");
            if (!defer) RenderAll(bounds,null);
        }

        // Both snapshots use identical camera centers and scale, including after a translation or resize.
        internal float[] Compare(UnityReviewRender after)
        {
            var frame = bounds;
            frame.Encapsulate(after.bounds);
            RenderAll(frame,frame.extents.magnitude);
            after.RenderAll(frame,frame.extents.magnitude);
            var scores = new float[4];
            // An empty pair has no IoU evidence. Never reward wholly invisible scenes. For an
            // edge-on panel (even a folded one with 3D bounds), measure a fixed oblique view
            // instead. Both cameras keep the same frame and the original raster budget applies.
            if (!Coverage.Any(n => n > 0) || !after.Coverage.Any(n => n > 0)) return scores;
            for (int i = 0; i < scores.Length; i++)
            {
                if (Coverage[i] == 0 && after.Coverage[i] == 0)
                {
                    var direction = i switch
                    {
                        0 => new Vector3(1, -0.5f, 1),
                        1 => new Vector3(0.4f, 0.3f, 1),
                        2 => new Vector3(-0.3f, -1, 0.4f),
                        _ => new Vector3(-1, 0.4f, -0.3f)
                    };
                    var up = i == 2 ? Vector3.forward : Vector3.up;
                    Render(i, direction.normalized, up, frame.center, frame.extents.magnitude);
                    after.Render(i, direction.normalized, up, frame.center, frame.extents.magnitude);
                }
                int overlap = 0, union = 0;
                for (int k = 0; k < masks[i].Length; k++)
                {
                    if (masks[i][k] && after.masks[i][k]) overlap++;
                    if (masks[i][k] || after.masks[i][k]) union++;
                }
                scores[i] = union == 0 ? 0 : (float)overlap/union;
            }
            return scores;
        }

        private void RenderAll(Bounds frame,float? fixedExtent)
        {
            // A comparison snapshot can be reused by several candidate trials.
            Array.Clear(Coverage, 0, Coverage.Length);
            foreach (var part in parts) Hidden.Add(part.Id);
            void Draw(int view,Vector3 forward,Vector3 up) => Render(view,forward,up,frame.center,fixedExtent);
            Draw(0, positiveZFront ? new Vector3(-0.65f,-0.32f,-1).normalized :
                new Vector3(-1, -0.68f, 1).normalized, Vector3.up);
            Draw(1, positiveZFront ? Vector3.back : Vector3.forward, Vector3.up);
            Draw(2, Vector3.down, Vector3.forward);
            Draw(3, Vector3.left, Vector3.up);
        }

        private void Render(int view, Vector3 forward, Vector3 up, Vector3 center, float? fixedExtent)
        {
            var right = Vector3.Cross(up, forward).normalized;
            up = Vector3.Cross(forward, right);

            float extent = 0;
            Vector3 Camera(Vector3 v)
            {
                var p = v - center;
                return new Vector3(Vector3.Dot(right, p), Vector3.Dot(up, p), Vector3.Dot(forward, p));
            }
            foreach (var part in parts)
                foreach (var f in part.Faces)
                {
                    Include(Camera(f.A)); Include(Camera(f.B)); Include(Camera(f.C));
                }
            void Include(Vector3 v) => extent = Mathf.Max(extent, Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y)));
            if (fixedExtent.HasValue)
                Clipped[view] = extent > fixedExtent.Value/0.88f;
            float scale = 0.44f * size / Mathf.Max(fixedExtent ?? extent, 0.00001f);
            Vector3 Screen(Vector3 v)
            {
                var p = Camera(v);
                return new Vector3(p.x * scale + size/2, p.y * scale + size/2, p.z);
            }
            var depth = new float[size * size];
            var owners = new int[depth.Length];
            int ox = view % 2 * size, oy = (1 - view / 2) * size;
            int Index(int x, int y) => (y + oy) * size * 2 + x + ox;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                pixels[Index(x,y)] = x == 0 || y == 0 ? new Color32(94,113,125,255) :
                    new Color32(230,236,239,255);

            var light = new Vector3(-0.4f, 1, -0.6f).normalized;
            for (int partIndex = 0; partIndex < parts.Count; partIndex++)
            foreach (var f in parts[partIndex].Faces)
            {
                var a = Screen(f.A); var b = Screen(f.B); var c = Screen(f.C);
                var ab = b-a; var ac = c-a;
                float det = ab.x * ac.y - ab.y * ac.x;
                if (Mathf.Abs(det) < 1e-6f) continue;
                int left = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x, c.x)));
                int rightEdge = Mathf.Min(size-1, Mathf.CeilToInt(Mathf.Max(a.x, b.x, c.x)));
                int low = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y, c.y)));
                int high = Mathf.Min(size-1, Mathf.CeilToInt(Mathf.Max(a.y, b.y, c.y)));
                if (rightEdge<left || high<low) continue;
                budget -= (rightEdge-left+1) * (high-low+1);
                if (budget < 0) throw new InvalidOperationException("shape.review.limit: lower resolution or narrow the selection.");
                Vector3 normal = f.Normal.normalized;
                if (Vector3.Dot(normal, forward) > 0) normal = -normal;
                float shade = 0.48f + 0.52f * Mathf.Max(0, Vector3.Dot(normal, light));
                Color color = parts[partIndex].Color.gamma * shade;
                color.a = 1;
                Color32 ink = color;
                for (int y = low; y <= high; y++)
                for (int x = left; x <= rightEdge; x++)
                {
                    float dx = x + 0.5f - a.x, dy = y + 0.5f - a.y;
                    float u = (dx * ac.y - dy * ac.x) / det;
                    float v = (ab.x * dy - ab.y * dx) / det;
                    if (u < -1e-6f || v < -1e-6f || u+v > 1.000001f) continue;
                    float z = a.z + u * ab.z + v * ac.z;
                    int index = y * size + x;
                    if (owners[index] != 0 && z >= depth[index]) continue;
                    depth[index] = z;
                    owners[index] = partIndex + 1;
                    pixels[Index(x,y)] = ink;
                }
            }
            if (fixedExtent.HasValue) masks[view] = owners.Select(owner => owner != 0).ToArray();
            foreach (int owner in owners)
            {
                if (owner == 0) continue;
                Coverage[view]++;
                Hidden.Remove(parts[owner-1].Id);
            }
        }

        internal byte[] Png()
        {
            var image = new Texture2D(size * 2, size * 2, TextureFormat.RGBA32, false);
            try
            {
                image.SetPixels32(pixels);
                return image.EncodeToPNG();
            }
            finally { UnityEngine.Object.DestroyImmediate(image); }
        }
    }
}
