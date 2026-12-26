using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>
    /// Checks one trusted, already compiled local-space edit on a disposable MeshFilter.
    /// Not a sandbox. Callbacks must use only their arguments, register any created meshes
    /// with Undo and leave global Editor state, assets and the Undo history alone.
    /// </summary>
    public static class UnityScriptEdit
    {
        /// <summary>Independent intent for each source vertex. Return the input to pin that vertex.</summary>
        public delegate Vector3 ExpectedPosition(Bounds bounds, Vector3 point);

        public static ExpectedPosition Stretch(int axis, float factor) => Scale(axis, factor, false);
        public static ExpectedPosition Radius(int axis, float factor) => Scale(axis, factor, true);

        static ExpectedPosition Scale(int axis, float factor, bool radial)
        {
            if (axis < 0 || axis > 2 || !float.IsFinite(factor) || factor <= 0 || factor == 1)
                throw new ArgumentException("shape.script.intent: provide a local axis and a positive non-unit factor.");
            return (bounds, point) =>
            {
                var anchor = radial ? bounds.center : bounds.min;
                for (int i = 0; i < 3; i++)
                    if ((i != axis) == radial)
                        point[i] = anchor[i] + factor * (point[i] - anchor[i]);
                return point;
            };
        }

        /// <summary>Return a single-use UnityEditPreview ticket. Apply replays data, never the callback.</summary>
        public static string Preview(GameObject root, JToken focus, Func<GameObject, bool> script, ExpectedPosition intent)
            => Preview(root, focus, script, intent, refitBox: false);

        /// <summary>Opt in only for a fitted, enabled solid box. A mismatched box fails before script execution
        /// with ArgumentException.ParamName equal to "refitBox". The default leaves primitive colliders alone.</summary>
        public static string Preview(GameObject root, JToken focus, Func<GameObject, bool> script, ExpectedPosition intent,
            bool refitBox)
        {
            UnityEditPreview.Clear();
            var saved = (focus as JObject)?["bookmark"] != null ? focus.DeepClone() : null;
            var target = Resolve(root, saved ?? focus);
            BoxCollider box = null;
            if (refitBox)
            {
                box = target.Filter.GetComponent<BoxCollider>();
                if (!box || !box.enabled || box.isTrigger ||
                    target.Filter.GetComponents<Collider>().Any(c => c != box && !(c is MeshCollider)) ||
                    !box.center.Equals(target.Mesh.bounds.center) || !box.size.Equals(target.Mesh.bounds.size))
                    throw new ArgumentException("shape.script.box: review the target collision shape.", nameof(refitBox));
            }
            var patch = Measure(target, script, intent, box);
            if (saved != null)
            {
                // Isolated local scripts cannot depend on siblings. Keep the original selection as
                // ticket owner, recheck the saved frame and watch the entire target subtree.
                var write = target.Prepare(patch.Report, patch.Write, patch.Finish, target.Filter.gameObject);
                return UnityEditPreview.Stage(root, new JArray(patch.Report), 1, () =>
                {
                    if (Resolve(root, saved).Filter != target.Filter)
                        throw new InvalidOperationException("shape.script.stale: bookmarked filter changed.");
                    write();
                    return 1;
                });
            }
            return target.Stage(patch.Report, patch.Write, patch.Finish).ToString(Formatting.None);
        }

        /// <summary>
        /// Stage disjoint descendants under one selection. A read-only check can inspect the combined
        /// scene after all local readbacks. False or an exception reverts the entire operation.
        /// </summary>
        public static string PreviewBatch(GameObject root, GameObject[] instances, JToken focus,
            Func<GameObject, bool> script, ExpectedPosition intent, Func<bool> check = null)
        {
            UnityEditPreview.Clear();
            UnityModelEdit.RequireScene(root);
            if (instances == null || instances.Length is < 1 or > 32 ||
                instances.Any(a => !a || !a.transform.IsChildOf(root.transform) ||
                    instances.Count(b => b && a.transform.IsChildOf(b.transform)) != 1))
                throw new ArgumentException("shape.script.batch: select 1 to 32 disjoint instances under this root.");

            var stamp = UnitySelectionStamp.Capture(root);
            var targets = instances.Select(go => Resolve(go, focus)).ToArray();
            if (targets.Sum(target => (long)target.Mesh.vertexCount) > 600000)
                throw new ArgumentException("shape.script.limit: split batches above 600000 vertices.");
            var changes = new JArray();
            var writes = new Action[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                var patch = Measure(target, script, intent);
                patch.Report["instance"] = target.Root.GetInstanceID();
                writes[i] = target.Prepare(patch.Report, patch.Write, patch.Finish);
                changes.Add(patch.Report);
            }
            return UnityEditPreview.Stage(root, changes, writes.Length, () =>
            {
                UnityModelEdit.RequireScene(root);
                if (UnitySelectionStamp.Capture(root) != stamp)
                    throw new InvalidOperationException("shape.script.stale: batch selection changed.");
                UnityModelEdit.Commit(() =>
                {
                    foreach (var write in writes) write();
                    if (check != null && !check())
                        throw new InvalidOperationException("shape.script.check: combined scene failed acceptance.");
                });
                return writes.Length;
            });
        }

        static UnityMeshEdit.Target Resolve(GameObject root, JToken focus)
        {
            UnityModelEdit.RequireScene(root);
            if (focus is JObject selector && selector["bookmark"] != null)
            {
                UnityMeshEdit.Fields(selector, "bookmark");
                var evidence = UnitySceneFleet.Run(root, new JObject
                {
                    ["action"] = "resolve", ["bookmark"] = selector["bookmark"]
                });
                if ((bool?)evidence["resolved"] != true)
                    throw new InvalidOperationException("shape.script.bookmark: " + (string)evidence["reason"]);
                focus = evidence["nodeId"];
            }
            else if (focus is JObject)
            {
                var part = new UnityRoleSelection(root).Find(focus, "script");
                focus = "unity:" + part.GetInstanceID();
            }
            return new UnityMeshEdit.Target(root, focus);
        }

        static Patch Measure(UnityMeshEdit.Target target, Func<GameObject, bool> script, ExpectedPosition intent,
            BoxCollider box = null)
        {
            if (script == null || intent == null || !target.Mesh.isReadable)
                throw new ArgumentException("shape.script.input: require a readable mesh, script and independent intent.");
            var colliders = target.Filter.GetComponents<MeshCollider>();
            if (colliders.Length > 1 || colliders.Any(c => c.sharedMesh != target.Mesh))
                throw new ArgumentException("shape.script.collider: require at most one linked mesh collider.");
            var scene = EditorSceneManager.NewPreviewScene();
            Mesh input = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                var proxy = new GameObject(target.Filter.name, typeof(MeshFilter));
                SceneManager.MoveGameObjectToScene(proxy, scene);
                var filter = proxy.GetComponent<MeshFilter>();
                input = Object.Instantiate(target.Mesh);
                filter.sharedMesh = input;
                if (colliders.Length == 1) proxy.AddComponent<MeshCollider>().sharedMesh = input;
                if (!script(proxy))
                    throw new InvalidOperationException("shape.script.refused: script declined the isolated mesh.");
                if (!filter || !filter.sharedMesh || !filter.sharedMesh.isReadable ||
                    proxy.transform.parent || proxy.transform.childCount != 0 ||
                    proxy.transform.localToWorldMatrix != Matrix4x4.identity || !proxy.activeSelf ||
                    proxy.GetComponents<Component>().Length != 2 + colliders.Length)
                    throw new InvalidOperationException("shape.script.scope: expected only a local mesh edit.");
                return new Patch(target, filter.sharedMesh, intent, box);
            }
            finally
            {
                try
                {
                    Undo.FlushUndoRecordObjects();
                    Undo.RevertAllDownToGroup(group);
                }
                finally
                {
                    Undo.IncrementCurrentGroup();
                    EditorSceneManager.ClosePreviewScene(scene);
                    if (input) Object.DestroyImmediate(input);
                }
            }
        }

        sealed class Patch
        {
            readonly UnityMeshEdit.Target target;
            readonly BoxCollider box;
            readonly Vector3[] points;
            readonly Vector3[] normals;
            readonly Vector4[] tangents;
            internal readonly JObject Report;

            internal Patch(UnityMeshEdit.Target target, Mesh result, ExpectedPosition intent, BoxCollider box)
            {
                this.box = box;
                this.target = target;
                var source = target.Mesh;
                if (source.vertexCount != result.vertexCount || result.blendShapeCount != 0 || result.bindposeCount != 0)
                    throw new InvalidOperationException("shape.script.layout: require unchanged static vertex layout.");
                points = result.vertices;
                normals = result.normals;
                tangents = result.tangents;
                UnityLatticeEdit.Verify(source, result, points);
                var oldNormals = source.normals;
                var oldTangents = source.tangents;
                if (normals.Length < oldNormals.Length || tangents.Length < oldTangents.Length ||
                    normals.Where((n, i) => !float.IsFinite(n.sqrMagnitude) ||
                        n.sqrMagnitude < 1e-12f && i < oldNormals.Length && oldNormals[i].sqrMagnitude >= 1e-12f).Any() ||
                    tangents.Where((t, i) => !float.IsFinite(t.sqrMagnitude) ||
                        !ValidTangent(t) && i < oldTangents.Length && ValidTangent(oldTangents[i])).Any())
                    throw new InvalidOperationException("shape.script.attributes: missing or invalid shading data.");

                var before = source.vertices;
                var bounds = source.bounds;
                var after = new Bounds(points[0], Vector3.zero);
                int changed = 0;
                float error = 0;
                for (int i = 0; i < points.Length; i++)
                {
                    var expected = intent(bounds, before[i]);
                    for (int k = 0; k < 3; k++)
                    {
                        float delta = Mathf.Abs(expected[k] - points[i][k]);
                        // Recomputing a pivot can perturb even a stationary coordinate.
                        // Allow one part in ten million of this axis, never of a longer axis.
                        float tolerance = bounds.size[k] * (expected[k] == before[i][k] ? 1e-7f : 1e-5f);
                        if (!float.IsFinite(delta) || delta > tolerance)
                            throw new InvalidOperationException($"shape.script.intent: vertex {i}, axis {k}, error {delta}.");
                        error = Mathf.Max(error, delta);
                    }
                    if (!points[i].Equals(before[i])) changed++;
                    after.Encapsulate(points[i]);
                }
                if (changed == 0) throw new InvalidOperationException("shape.script.noop: no vertices moved.");
                Report = new JObject
                {
                    ["changedVertices"] = changed, ["vertices"] = points.Length, ["maxError"] = error,
                    ["beforeSize"] = Size(bounds), ["afterSize"] = Size(after)
                };
                if (box)
                {
                    var size = after.size;
                    if (size.x <= 0 || size.y <= 0 || size.z <= 0 || !float.IsFinite(size.sqrMagnitude))
                        throw new InvalidOperationException("shape.script.box: collapsed or invalid volume.");
                    Report["box"] = new JObject
                    {
                        ["beforeCenter"] = new JArray(box.center.x, box.center.y, box.center.z),
                        ["afterCenter"] = new JArray(after.center.x, after.center.y, after.center.z)
                    };
                }
            }

            static bool ValidTangent(Vector4 t) =>
                ((Vector3)t).sqrMagnitude >= 1e-12f && Mathf.Approximately(Mathf.Abs(t.w), 1f);

            static JArray Size(Bounds b) => new JArray(b.size.x, b.size.y, b.size.z);

            internal void Write(Mesh copy)
            {
                copy.vertices = points;
                if (normals.Length > 0) copy.normals = normals;
                if (tangents.Length > 0) copy.tangents = tangents;
                copy.RecalculateBounds();
            }

            internal void Finish()
            {
                var copy = target.Filter.sharedMesh;
                if (!copy || copy == target.Mesh || !copy.normals.SequenceEqual(normals) ||
                    !copy.tangents.SequenceEqual(tangents) ||
                    target.Filter.GetComponents<MeshCollider>().Any(c => c.sharedMesh != copy))
                    throw new InvalidOperationException("shape.script.readback: mesh or collider mismatch.");
                UnityLatticeEdit.Verify(target.Mesh, copy, points);
                if (ReferenceEquals(box, null)) return;

                // Target.Prepare guards collider identity and dimensions and owns the combined Undo.
                Undo.RegisterCompleteObjectUndo(box, "Refit box to edited mesh");
                box.center = copy.bounds.center;
                box.size = copy.bounds.size;
                PrefabUtility.RecordPrefabInstancePropertyModifications(box);
                if (!box.center.Equals(copy.bounds.center) || !box.size.Equals(copy.bounds.size))
                    throw new InvalidOperationException("shape.script.readback: fitted box mismatch.");
            }
        }
    }
}
