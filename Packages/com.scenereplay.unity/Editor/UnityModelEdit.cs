using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Stages local edits against actual scene instances without regenerating their meshes.</summary>
    public sealed class UnityModelEdit
    {
        private readonly GameObject root;
        private readonly List<Change> changes = new();
        private readonly HashSet<Transform> affected = new();
        private bool applied;

        /// <summary>Direct writes in this transaction.</summary>
        public int ChangedCount => changes.Count;

        /// <summary>Distinct descendants whose world transform depends on an edited transform, including itself.</summary>
        public int AffectedTransformCount => affected.Count;

        /// <summary>Prepares a complete transaction. Ordinary objects use session IDs from the inventory.</summary>
        public UnityModelEdit(GameObject root, ShapePatchDocument patch)
        {
            RequireScene(root);
            this.root = root;
            if (patch == null || patch.Schema != ShapePatchDocument.CurrentSchema || patch.Operations == null)
                throw new ArgumentException("shape.patch.invalid: expected a versioned patch.");
            var model = root.GetComponent<UnityShapeModel>();
            var targets = new HashSet<Transform>();
            foreach (var op in patch.Operations)
            {
                var update = op?.Update;
                if (op == null || op.Kind != ShapePatchOperationKind.UpdateNode || update == null ||
                    string.IsNullOrWhiteSpace(op.NodeId) || (update.Name == null && update.Transform == null) ||
                    update.Type != null || update.MirrorAxis.HasValue || update.Appearance != null ||
                    update.Parameters != null || update.Path != null || update.Profile != null ||
                    update.ProfileSections != null || update.ProfileCageSections != null)
                    throw new ArgumentException("shape.patch.unsupported: supply only name or complete local transform updates.");
                Transform target = Resolve(root, model, op.NodeId);
                if (!targets.Add(target))
                    throw new ArgumentException("shape.patch.duplicate: combine updates to the same target.");
                if (update.Name != null && string.IsNullOrWhiteSpace(update.Name))
                    throw new ArgumentException("shape.name.required: provide a non-empty name.");
                if (update.Transform != null)
                {
                    var node = new ShapeNode(op.NodeId, target.name, ShapeTypes.Group) { Transform = update.Transform };
                    new ShapeDefinitionValidator().Validate(new ShapeDefinition("Edit", node));
                    foreach (var child in target.GetComponentsInChildren<Transform>(true)) affected.Add(child);
                }
                changes.Add(new Change(target, update));
            }
        }

        internal static void RequireScene(GameObject root)
        {
            if (root == null || EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(root) ||
                !root.scene.IsValid() || !root.scene.isLoaded)
                throw new InvalidOperationException("shape.scene.required: use a loaded scene instance in Edit Mode.");
        }

        internal static Transform Resolve(GameObject root, UnityShapeModel model, string id)
        {
            Transform target = null;
            if (model != null) model.TryGetTransform(id, out target);
            if (target == null && id.StartsWith("unity:", StringComparison.Ordinal) && int.TryParse(id.Substring(6), out int key))
                target = EditorUtility.InstanceIDToObject(key) as Transform;
            if (target == null || !target.IsChildOf(root.transform))
                throw new ArgumentException($"shape.target.missing: refresh the inventory for '{id}'.");
            return target;
        }

        /// <summary>Validates all targets before writing. Commits one native Undo group or rolls it back.</summary>
        public void Apply()
        {
            Check();
            if (changes.Count == 0) return;
            Commit(Write);
        }

        internal void Check()
        {
            RequireScene(root);
            if (applied) throw new InvalidOperationException("shape.patch.applied: create a fresh preview.");
            foreach (var change in changes) change.Check(root.transform);
        }

        internal void Write()
        {
            foreach (var change in changes) change.Write();
            applied = true;
        }

        internal static void Commit(Action write)
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("SceneReplay model edit");
            try
            {
                write();
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            finally
            {
                Undo.IncrementCurrentGroup();
            }
        }

        private sealed class Change
        {
            private readonly Transform target, parent;
            private readonly string before, after;
            private readonly Vector3 position, scale, nextPosition, nextScale, nextEuler;
            private readonly Quaternion rotation;
            private readonly bool transform;

            internal Change(Transform target, ShapeNodeUpdate update)
            {
                this.target = target;
                parent = target.parent;
                before = target.name;
                after = update.Name;
                position = target.localPosition;
                scale = target.localScale;
                rotation = target.localRotation;
                transform = update.Transform != null;
                if (!transform) return;
                nextPosition = update.Transform.Position.ToUnity();
                nextScale = update.Transform.Scale.ToUnity();
                nextEuler = update.Transform.EulerAngles.ToUnity();
            }

            internal void Check(Transform root)
            {
                if (target == null || !target.IsChildOf(root) || target.parent != parent ||
                    (after != null && target.name != before) ||
                    (transform && (!position.Equals(target.localPosition) || !scale.Equals(target.localScale) ||
                                   !rotation.Equals(target.localRotation))))
                    throw new InvalidOperationException($"shape.edit.conflict: refresh the preview for '{before}'.");
            }

            internal void Write()
            {
                if (after != null)
                {
                    Undo.RecordObject(target.gameObject, "Rename part");
                    target.name = after;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(target.gameObject);
                }
                if (!transform) return;
                Undo.RecordObject(target, "Transform part");
                target.localPosition = nextPosition;
                target.localScale = nextScale;
                target.localEulerAngles = nextEuler;
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            }
        }
    }
}
