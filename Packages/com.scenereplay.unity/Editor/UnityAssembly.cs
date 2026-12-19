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
        public static string Infer(GameObject root, float tolerance = 0.001f, bool proportional = false)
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
                    var align = new JObject();
                    if (proportional)
                    {
                        for (int coordinate=0;coordinate<3;coordinate++)
                        {
                            if (coordinate == axis) continue;
                            float span = a.Box.extents[coordinate]-b.Box.extents[coordinate];
                            if (Mathf.Abs(offset[coordinate]) <= Epsilon) align["xyz"[coordinate].ToString()] = "center";
                            else if (Mathf.Abs(offset[coordinate]) <= Mathf.Abs(span))
                                align["xyz"[coordinate].ToString()] = offset[coordinate]/span;
                        }
                    }
                    links.Add(new JObject
                    {
                        ["a"] = a.Id, ["b"] = b.Id, ["axis"] = "xyz"[axis].ToString(),
                        ["kind"] = axis == 1 ? "support" : "side",
                        ["offset"] = new JArray(offset.x, offset.y, offset.z)
                    });
                    if (align.Count > 0) links.Last["align"] = align;
                    if (links.Count > 1024)
                        throw new ArgumentException("shape.assembly.limit: narrow selection to at most 1024 contacts.");
                    break;
                }
            }
            return new JObject { ["schema"] = Schema, ["root"] = RootId(root), ["basis"] = "worldAabb",
                ["renderers"] = parts.Length, ["links"] = links }.ToString(Formatting.None);
        }

        /// <summary>Close a small face gap by moving one part without rewriting either mesh.</summary>
        public static JObject Seam(GameObject root,string json)
        {
            var request = JObject.Parse(json);
            string fixedId = (string)request["anchor"], moving = (string)request["moving"];
            float limit = (float?)request["maxGap"] ?? 0.01f;
            if (!Finite(limit) || limit <= Epsilon || limit > 0.1f)
                throw new ArgumentException("Use a gap limit above 0.0001 and at most 0.1.");
            var doc = JObject.Parse(Infer(root,limit));
            var link = doc["links"].SingleOrDefault(l => ((string)l["a"]==fixedId && (string)l["b"]==moving) ||
                ((string)l["b"]==fixedId && (string)l["a"]==moving)) ?? throw new ArgumentException("No matching seam.");
            var parts = Snapshot(root);
            var a = parts[fixedId];
            var b = parts[moving];
            int axis = "xyz".IndexOf((string)link["axis"],StringComparison.Ordinal);
            float gap = UnitySpatialRelations.SignedGap(a.Box,b.Box)[axis];
            if (gap <= Epsilon) throw new ArgumentException("Expected a positive seam gap.");
            var shift = Vector3.zero;
            shift[axis] = Mathf.Sign(a.Box.center[axis]-b.Box.center[axis])*gap;
            int remaining = 40000;
            var first = UnityMeshContacts.Read(a.Target.GetComponent<MeshRenderer>(),ref remaining);
            var second = UnityMeshContacts.Read(b.Target.GetComponent<MeshRenderer>(),ref remaining);
            if ((long)first.Length*second.Length > 4000000) throw new ArgumentException("Seam comparison budget exceeded.");
            bool Matches(UnityMeshContacts.Triangle face)
            {
                var moved = new UnityMeshContacts.Triangle(face.A+shift,face.B+shift,face.C+shift,face.Index);
                return first.Any(f => UnityMeshContacts.Intersects(f,moved,1e-5f));
            }
            if (!second.Any(Matches)) throw new ArgumentException("No triangle contact at the fitted position.");
            doc["links"] = new JArray(link.DeepClone());
            var result = JObject.Parse(Fit(root,doc.ToString(),fixedId,limit+Epsilon));
            result["gap"] = gap;
            result["translation"] = UnityMeshRegions.Vec(shift);
            return result;
        }

        /// <summary>Solves each connected component from an anchor and stages one verified transaction.</summary>
        public static string Fit(GameObject root, string json, string anchor = null, float maxCorrection = 1)
            => Solve(root, json, anchor, maxCorrection, null, null);

        internal static string Solve(GameObject root, string json, string anchor, float maxCorrection,
            UnityGeometryEdit.Plan geometry, JArray changes)
        {
            UnityEditPreview.Clear();
            var original = Snapshot(root);
            var parts = geometry == null ? original : Snapshot(root);
            if (geometry != null)
            {
                var boxes = geometry.ProjectedBounds();
                foreach (var part in parts.Values)
                    if (boxes.TryGetValue(part.Target, out var updated)) part.Box = updated;
                if (boxes.Keys.Any(t => !parts.Values.Any(part => part.Target == t)))
                    throw new ArgumentException("shape.assembly.inactive: all resized parts must have active mesh renderers.");
            }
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
                float gap = 0;
                if (edge["gap"] is JToken clearance)
                {
                    if ((clearance.Type != JTokenType.Float && clearance.Type != JTokenType.Integer) ||
                        !Finite(gap = (float)clearance) || gap < 0)
                        throw new ArgumentException("shape.assembly.gap: expected nonnegative clearance.");
                }
                if (edge["align"] != null)
                {
                    if (edge["align"] is not JObject alignment) throw new ArgumentException("Expected alignment axes.");
                    foreach (var rule in alignment.Properties())
                    {
                        int i = Array.IndexOf(new[] { "x", "y", "z" },rule.Name);
                        if (i < 0 || i == axis) throw new ArgumentException("Align only in-plane axes.");
                        float difference = a.Box.extents[i]-b.Box.extents[i];
                        // A fractional anchor preserves relative placement as either span changes.
                        if (rule.Value.Type is JTokenType.Float or JTokenType.Integer)
                        {
                            float ratio = (float)rule.Value;
                            if (!Finite(ratio) || Mathf.Abs(ratio) > 1)
                                throw new ArgumentException("Expected fractional alignment in [-1,1].");
                            delta[i] = ratio*difference;
                            continue;
                        }
                        delta[i] = (string)rule.Value switch
                        {
                            "min" => -difference,
                            "center" => 0,
                            "max" => difference,
                            _ => throw new ArgumentException("Expected min, center or max alignment.")
                        };
                    }
                }
                var span = a.Box.extents + b.Box.extents;
                for (int i = 0; i < 3; i++)
                    if (i != axis && Mathf.Abs(delta[i]) >= span[i])
                        throw new InvalidOperationException("shape.assembly.disjoint: contact faces no longer overlap.");
                delta[axis] = span[axis]+gap;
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
            Bounds Project(Part p)
            {
                var box = p.Box;
                if (desired.TryGetValue(p, out var center)) box.center = center;
                return box;
            }
            var ordered = parts.Values.ToArray();
            for (int i = 0; i < ordered.Length; i++)
            for (int j = i + 1; j < ordered.Length; j++)
            {
                var a = ordered[i];
                var b = ordered[j];
                if (Penetrates(Project(a), Project(b)) && !Penetrates(original[a.Id].Box, original[b.Id].Box))
                    throw new InvalidOperationException($"shape.assembly.overlap: '{a.Id}' would intersect '{b.Id}'.");
            }
            if (patch.Operations.Count > 64)
                throw new InvalidOperationException("shape.assembly.limit: split the assembly into smaller selections.");
            if (geometry != null)
            {
                var fields = new UnityModelEdit(root, patch);
                foreach (var op in patch.Operations)
                {
                    var target = parts[op.NodeId].Target;
                    var local = op.Update.Transform.Position;
                    changes.Add(new JObject { ["id"] = op.NodeId, ["before"] = UnityModelInventory.Local(target)["position"],
                        ["after"] = new JObject { ["x"] = local.X, ["y"] = local.Y, ["z"] = local.Z } });
                }
                var preview = JObject.Parse(UnityEditPreview.Stage(root, changes, fields.AffectedTransformCount, () =>
                {
                    Verify(root, original);
                    geometry.Check();
                    fields.Check();
                    UnityModelEdit.Commit(() =>
                    {
                        geometry.Write();
                        fields.Write();
                        var actual = Snapshot(root);
                        foreach (var part in parts.Values)
                        {
                            var expected = Project(part);
                            var box = actual[part.Id].Box;
                            if (Vector3.Distance(box.center, expected.center) > Epsilon ||
                                Vector3.Distance(box.extents, expected.extents) > Epsilon)
                                throw new InvalidOperationException("shape.assembly.verify: unexpected bounds after fit.");
                        }
                    });
                    return geometry.Count + fields.ChangedCount;
                }));
                preview["anchors"] = anchors;
                preview["contacts"] = links.Count;
                preview["moves"] = patch.Operations.Count;
                return preview.ToString(Formatting.None);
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
