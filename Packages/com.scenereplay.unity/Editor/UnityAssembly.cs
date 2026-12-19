using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Infers persistent face contacts and previews a translation-only assembly fit.</summary>
    public static class UnityAssembly
    {
        private const string Schema = "scenereplay.assembly/1";
        private const float Epsilon = 0.0001f;

        private sealed class Part
        {
            internal Transform Target;
            internal Bounds Box;
            internal Matrix4x4 Matrix;
            internal string Id;
            internal readonly List<(Part Other, Vector3 Delta)> Links = new();
        }

        private static Dictionary<string, Part> Snapshot(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            var ids = root.GetComponent<UnityShapeModel>()?.EnumerateBindings().ToDictionary(x => x.Key, x => x.Value);
            var parts = new Dictionary<string, Part>(StringComparer.Ordinal);
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>())
            {
                if (!renderer.enabled) continue;
                var t = renderer.transform;
                var id = ids != null && ids.TryGetValue(t, out var stable) ? stable : $"unity:{t.GetInstanceID()}";
                var b = renderer.bounds;
                if (!Finite(b.center.sqrMagnitude) || !Finite(b.size.sqrMagnitude))
                    throw new ArgumentException($"shape.assembly.bounds: invalid bounds for '{id}'.");
                parts.Add(id, new Part { Id = id, Target = t, Box = b, Matrix = t.localToWorldMatrix });
                if (parts.Count > 512) throw new ArgumentException("shape.assembly.limit: select at most 512 active mesh renderers.");
            }
            return parts;
        }

        private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);

        private static string RootId(GameObject root) =>
            root.TryGetComponent<UnityShapeModel>(out var model) && model.TryGetNodeId(root.transform, out var id)
                ? id : $"unity:{root.transform.GetInstanceID()}";

        /// <summary>Infers touching faces and their in-plane center offsets in world space.</summary>
        public static string Infer(GameObject root, float tolerance = 0.001f)
        {
            UnitySpatialRelations.ValidateTolerance(tolerance);
            var parts = Snapshot(root).Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
            var links = new JArray();
            for (int i = 0; i < parts.Length; i++)
            for (int j = i + 1; j < parts.Length; j++)
            {
                var a = parts[i];
                var b = parts[j];
                if (a.Target.IsChildOf(b.Target) || b.Target.IsChildOf(a.Target)) continue;
                var gap = UnitySpatialRelations.SignedGap(a.Box, b.Box);
                for (int axis = 0; axis < 3; axis++)
                {
                    if (Mathf.Abs(gap[axis]) > tolerance || gap[(axis + 1) % 3] >= -tolerance ||
                        gap[(axis + 2) % 3] >= -tolerance) continue;
                    if (Mathf.Min(a.Box.size[axis], b.Box.size[axis]) <= tolerance) continue;
                    if (a.Box.center[axis] > b.Box.center[axis]) (a, b) = (b, a);
                    var offset = b.Box.center - a.Box.center;
                    offset[axis] = 0;
                    links.Add(new JObject
                    {
                        ["a"] = a.Id, ["b"] = b.Id, ["axis"] = "xyz"[axis].ToString(),
                        ["kind"] = axis == 1 ? "support" : "side",
                        ["offset"] = new JArray(offset.x, offset.y, offset.z)
                    });
                    if (links.Count > 1024)
                        throw new ArgumentException("shape.assembly.limit: narrow selection to at most 1024 contacts.");
                    break;
                }
            }
            return new JObject { ["schema"] = Schema, ["root"] = RootId(root), ["basis"] = "worldAabb",
                ["renderers"] = parts.Length, ["links"] = links }.ToString(Formatting.None);
        }

        /// <summary>Solves each connected component from an anchor and stages one verified transaction.</summary>
        public static string Fit(GameObject root, string json, string anchor = null, float maxCorrection = 1)
        {
            UnityEditPreview.Clear();
            var parts = Snapshot(root);
            var doc = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if ((string)doc["schema"] != Schema || (string)doc["root"] != RootId(root) ||
                (string)doc["basis"] != "worldAabb" || doc["links"] is not JArray links || links.Count > 1024 ||
                !Finite(maxCorrection) || maxCorrection <= 0)
                throw new ArgumentException("shape.assembly.input: verify root, schema and correction limit.");
            foreach (var link in links)
            {
                if (link is not JObject edge || !parts.TryGetValue((string)edge["a"] ?? "", out var a) ||
                    !parts.TryGetValue((string)edge["b"] ?? "", out var b) || a == b ||
                    edge["offset"] is not JArray values || values.Count != 3 ||
                    values.Any(n => n.Type != JTokenType.Integer && n.Type != JTokenType.Float))
                    throw new ArgumentException("shape.assembly.link: missing or invalid contact.");
                int axis = Array.IndexOf(new[] { "x", "y", "z" }, (string)edge["axis"]);
                var delta = new Vector3((float)values[0], (float)values[1], (float)values[2]);
                if (axis < 0 || !Finite(delta.sqrMagnitude) || delta[axis] != 0 ||
                    (string)edge["kind"] != (axis == 1 ? "support" : "side"))
                    throw new ArgumentException("shape.assembly.axis: invalid contact axis or offset.");
                var span = a.Box.extents + b.Box.extents;
                for (int i = 0; i < 3; i++)
                    if (i != axis && Mathf.Abs(delta[i]) >= span[i])
                        throw new InvalidOperationException("shape.assembly.disjoint: contact faces no longer overlap.");
                delta[axis] = span[axis];
                a.Links.Add((b, delta));
                b.Links.Add((a, -delta));
            }
            if (anchor != null && (!parts.TryGetValue(anchor, out var fixedPart) || fixedPart.Links.Count == 0))
                throw new ArgumentException("shape.assembly.anchor: choose a connected part.");
            var desired = new Dictionary<Part, Vector3>();
            var anchors = new JArray();
            foreach (var start in parts.Values.Where(p => p.Links.Count > 0)
                .OrderByDescending(p => p.Id == anchor).ThenBy(p => p.Box.min.y).ThenBy(p => p.Id, StringComparer.Ordinal))
            {
                if (desired.ContainsKey(start)) continue;
                anchors.Add(start.Id);
                desired.Add(start, start.Box.center);
                var queue = new Queue<Part>();
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    foreach (var (other, delta) in current.Links)
                    {
                        var center = desired[current] + delta;
                        if (desired.TryGetValue(other, out var previous))
                        {
                            if (Vector3.Distance(previous, center) > Epsilon)
                                throw new InvalidOperationException("shape.assembly.cycle: inconsistent contact constraints.");
                            continue;
                        }
                        desired.Add(other, center);
                        queue.Enqueue(other);
                    }
                }
            }
            var patch = new ShapePatchDocument();
            foreach (var entry in desired)
            {
                Part part = entry.Key;
                Vector3 shift = entry.Value - part.Box.center;
                if (shift.magnitude <= Epsilon) continue;
                Transform t = part.Target;
                if (!Finite(shift.sqrMagnitude) || shift.magnitude > maxCorrection ||
                    (t.parent != null && Mathf.Abs(t.parent.localToWorldMatrix.determinant) < 1e-10f))
                    throw new InvalidOperationException($"shape.assembly.limit: unsafe displacement at '{part.Id}'.");
                foreach (Part other in parts.Values)
                {
                    if (part == other) continue;
                    if (other.Target.IsChildOf(t))
                        throw new InvalidOperationException("shape.assembly.nested: moving the parent would also move a renderer.");
                    var next = part.Box;
                    next.center = entry.Value;
                    var remaining = other.Box;
                    if (desired.TryGetValue(other, out var target)) remaining.center = target;
                    if (Penetrates(next, remaining) && !Penetrates(part.Box, other.Box))
                        throw new InvalidOperationException($"shape.assembly.overlap: '{part.Id}' would intersect '{other.Id}'.");
                }
                Vector3 world = t.position + shift;
                patch.Operations.Add(new ShapePatchOperation
                {
                    Kind = ShapePatchOperationKind.UpdateNode, NodeId = part.Id,
                    Update = new ShapeNodeUpdate { Transform = new ShapeTransform
                    {
                        Position = (t.parent == null ? world : t.parent.InverseTransformPoint(world)).ToForge(),
                        EulerAngles = t.localEulerAngles.ToForge(), Scale = t.localScale.ToForge()
                    } }
                });
            }
            var result = new JObject { ["anchors"] = anchors, ["contacts"] = links.Count, ["moves"] = patch.Operations.Count };
            if (patch.Operations.Count > 0)
                result["preview"] = JObject.Parse(UnityEditPreview.Preview(root, new ShapeJsonSerializer().Serialize(patch),
                    () => Verify(root, parts)));
            return result.ToString(Formatting.None);
        }

        private static bool Penetrates(Bounds a, Bounds b)
        {
            var gap = UnitySpatialRelations.SignedGap(a, b);
            return Mathf.Max(gap.x, gap.y, gap.z) < -Epsilon;
        }

        private static void Verify(GameObject root, Dictionary<string, Part> before)
        {
            var now = Snapshot(root);
            if (now.Count != before.Count || before.Values.Any(p => !now.TryGetValue(p.Id, out var other) ||
                other.Target != p.Target || !other.Box.Equals(p.Box) || !other.Matrix.Equals(p.Matrix)))
                throw new InvalidOperationException("shape.edit.conflict: assembly changed. Preview the fit again.");
        }
    }
}
