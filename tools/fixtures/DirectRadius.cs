#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class DirectRadius
{
    const string Action = "Resize cylinder";

    public static bool TryEdit(GameObject root, float factor)
    {
        if (!root || EditorUtility.IsPersistent(root) || !(factor > 0f) ||
            float.IsInfinity(factor) || factor == 1f) return false;

        MeshFilter target = null;
        HashSet<int> selection = null;
        int axis = -1;
        Vector3 center = default;
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = filter.sharedMesh;
            if (!mesh || mesh.vertexCount == 0) continue;
            if (!mesh.isReadable) return false;
            for (int s = 0; s < mesh.subMeshCount; ++s)
                if (mesh.GetTopology(s) != MeshTopology.Triangles) return false;

            var p = mesh.vertices;
            var triangles = mesh.triangles;
            var weld = Weld(p);
            foreach (var part in ClosedParts(triangles, weld))
            {
                for (int a = 0; a < 3; ++a)
                {
                    if (!Cylinder(p, part, weld, a, out var c)) continue;
                    if (target) return false;
                    target = filter;
                    axis = a;
                    center = c;
                    selection = new HashSet<int>(part);

                    // An index shared with a different shell cannot move independently.
                    int uses = 0;
                    foreach (int i in triangles) if (selection.Contains(i)) ++uses;
                    if (uses != part.Count) return false;
                }
            }
        }
        if (!target) return false;

        var source = target.sharedMesh;
        var vertices = source.vertices;
        var normals = source.normals;
        var tangents = source.tangents;
        int x = (axis + 1) % 3, y = (axis + 2) % 3;
        foreach (int i in selection)
        {
            vertices[i][x] = center[x] + factor * (vertices[i][x] - center[x]);
            vertices[i][y] = center[y] + factor * (vertices[i][y] - center[y]);
            if (normals.Length > 0)
            {
                // Inverse transpose of radial scaling, up to normalization.
                normals[i][axis] *= factor;
                normals[i].Normalize();
            }
            if (tangents.Length > 0)
            {
                Vector3 t = tangents[i];
                t[x] *= factor;
                t[y] *= factor;
                t.Normalize();
                tangents[i] = new Vector4(t.x, t.y, t.z, tangents[i].w);
            }
        }

        var copy = Object.Instantiate(source);
        copy.vertices = vertices;
        if (normals.Length > 0) copy.normals = normals;
        if (tangents.Length > 0) copy.tangents = tangents;
        copy.RecalculateBounds();

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName(Action);
        Undo.RegisterCreatedObjectUndo(copy, Action);
        Undo.RegisterCompleteObjectUndo(target, Action);
        target.sharedMesh = copy;
        if (PrefabUtility.IsPartOfPrefabInstance(target))
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        Undo.CollapseUndoOperations(group);
        return true;
    }

    // Match hard-edge and UV seam duplicates for analysis only.
    static int[] Weld(Vector3[] p)
    {
        var bounds = new Bounds(p[0], Vector3.zero);
        foreach (var v in p) bounds.Encapsulate(v);
        float eps = Mathf.Max(bounds.size.magnitude * 1e-6f, 1e-10f);
        var cells = new Dictionary<Vector3Int, List<int>>();
        var ids = new int[p.Length];
        for (int i = 0; i < p.Length; ++i)
        {
            var cell = Vector3Int.FloorToInt((p[i] - bounds.min) / eps);
            int match = -1;
            for (int dx = -1; dx <= 1 && match < 0; ++dx)
            for (int dy = -1; dy <= 1 && match < 0; ++dy)
            for (int dz = -1; dz <= 1 && match < 0; ++dz)
            {
                if (!cells.TryGetValue(cell + new Vector3Int(dx, dy, dz), out var bucket)) continue;
                foreach (int j in bucket)
                    if ((p[i] - p[j]).sqrMagnitude <= eps * eps) { match = j; break; }
            }
            if (match < 0)
            {
                if (!cells.TryGetValue(cell, out var bucket)) cells[cell] = bucket = new List<int>();
                bucket.Add(i);
                match = i;
            }
            ids[i] = match;
        }
        return ids;
    }

    static IEnumerable<List<int>> ClosedParts(int[] triangles, int[] weld)
    {
        (int, int) Edge(int f, int k)
        {
            int i = weld[triangles[3 * f + k]], j = weld[triangles[3 * f + (k + 1) % 3]];
            return i < j ? (i, j) : (j, i);
        }

        var incident = new Dictionary<(int, int), List<int>>();
        var seen = new bool[triangles.Length / 3];
        for (int f = 0; f < seen.Length; ++f)
        {
            for (int k = 0; k < 3; ++k)
            {
                var edge = Edge(f, k);
                if (!incident.TryGetValue(edge, out var faces)) incident[edge] = faces = new List<int>(2);
                faces.Add(f);
            }
        }
        for (int seed = 0; seed < seen.Length; ++seed)
        {
            if (seen[seed]) continue;
            seen[seed] = true;
            var queue = new List<int> { seed };
            var part = new List<int>();
            bool closed = true;
            for (int n = 0; n < queue.Count; ++n)
            {
                int f = queue[n];
                for (int k = 0; k < 3; ++k)
                {
                    part.Add(triangles[3 * f + k]);
                    var edge = Edge(f, k);
                    var neighbors = incident[edge];
                    if (edge.Item1 == edge.Item2 || neighbors.Count != 2) closed = false;
                    foreach (int other in neighbors)
                    {
                        if (seen[other]) continue;
                        seen[other] = true;
                        queue.Add(other);
                    }
                }
            }
            if (closed) yield return part;
        }
    }

    static bool Cylinder(Vector3[] p, List<int> part, int[] weld, int a, out Vector3 c)
    {
        c = default;
        int x = (a + 1) % 3, y = (a + 2) % 3;
        var box = new Bounds(p[part[0]], Vector3.zero);
        foreach (int i in part) box.Encapsulate(p[i]);
        float height = box.size[a], width = Mathf.Max(box.size[x], box.size[y]);
        if (height <= 0 || width <= 0 || Mathf.Min(box.size[x], box.size[y]) < .8f * width) return false;
        float hTol = height * 1e-4f, rTol = width * 1e-4f;

        // Planar cap and shoulder triangulation need not be symmetric.
        var wall = new HashSet<int>();
        for (int i = 0; i < part.Count; i += 3)
        {
            float u = p[part[i]][a], v = p[part[i+1]][a], w = p[part[i+2]][a];
            if (Mathf.Max(u, Mathf.Max(v, w)) - Mathf.Min(u, Mathf.Min(v, w)) <= hTol) continue;
            for (int k = 0; k < 3; ++k) wall.Add(weld[part[i+k]]);
        }
        if (wall.Count < 10) return false;
        double sx = 0, sy = 0;
        foreach (int i in wall) { sx += p[i][x]; sy += p[i][y]; }
        c[x] = (float)(sx / wall.Count);
        c[y] = (float)(sy / wall.Count);

        // Check every height and radius independently, including inner walls.
        var samples = new List<(float h, float r, float angle)>();
        foreach (int i in wall)
        {
            float dx = p[i][x] - c[x], dy = p[i][y] - c[y];
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            if (r <= rTol) return false;
            samples.Add((p[i][a], r, Mathf.Atan2(dy, dx)));
        }
        samples.Sort((l, r) => l.h.CompareTo(r.h));
        var byRadius = Comparer<(float h, float r, float angle)>.Create((l, r) => l.r.CompareTo(r.r));
        for (int start = 0, end; start < samples.Count; start = end)
        {
            end = start + 1;
            while (end < samples.Count && samples[end].h - samples[start].h <= hTol) ++end;
            samples.Sort(start, end - start, byRadius);
            for (int j = start; j < end;)
            {
                var angles = new List<float>();
                float radius = samples[j].r;
                while (j < end && samples[j].r - radius <= rTol) angles.Add(samples[j++].angle);
                if (angles.Count < 5) return false;
                angles.Sort();
                float step = 2 * Mathf.PI / angles.Count;
                for (int k = 0; k < angles.Count; ++k)
                {
                    float next = k + 1 < angles.Count ? angles[k+1] : angles[0] + 2 * Mathf.PI;
                    if (Mathf.Abs(next - angles[k] - step) > step * .15f) return false;
                }
            }
        }

        // Require a cylindrical band, allowing different radii elsewhere.
        Vector3 center = c;
        float Radius(int i) => new Vector2(p[i][x] - center[x], p[i][y] - center[y]).magnitude;
        for (int i = 0; i < part.Count; i += 3)
        {
            int u = part[i], v = part[i+1], w = part[i+2];
            if (Mathf.Abs(p[u][a] - p[v][a]) <= hTol && Mathf.Abs(p[u][a] - p[w][a]) <= hTol) continue;
            if (Mathf.Abs(Radius(u) - Radius(v)) <= rTol && Mathf.Abs(Radius(u) - Radius(w)) <= rTol)
                return true;
        }
        return false;
    }
}
#endif
