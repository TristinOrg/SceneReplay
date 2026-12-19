using System;
using System.Collections.Generic;
using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>
    /// Persists stable node-to-Transform bindings and exposes them to engine-agnostic motion systems.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UnityShapeModel : MonoBehaviour, IShapeHierarchyTransformResolver
    {
        [SerializeField, HideInInspector] private bool imported;
        /// <summary>True for an existing native hierarchy without procedural source geometry.</summary>
        public bool IsImported => imported;

        [SerializeField, HideInInspector] private bool hybrid;
        /// <summary>True if regenerating this hierarchy would discard original geometry.</summary>
        public bool IsHybrid => hybrid;

        [SerializeField, HideInInspector] private string dependencyGraph;
        /// <summary>Instance-local validated numeric dependencies, serialized with the scene.</summary>
        public string DependencyGraph { get => dependencyGraph; set => dependencyGraph = value; }
        /// <summary>Protect a model containing retained source triangles from wholesale regeneration.</summary>
        public void ProtectSourceGeometry() => hybrid = true;

        /// <summary>Refreshes the stable binding map without changing any native renderer or transform.</summary>
        public void BindNative(IReadOnlyDictionary<Transform, string> bindings)
        {
            if (!imported && nodeIds.Count != 0) throw new InvalidOperationException("Cannot rebind generated models.");
            var hierarchy = GetComponentsInChildren<Transform>(true);
            var unique = new HashSet<string>(StringComparer.Ordinal);
            if (bindings == null || bindings.Count != hierarchy.Length)
                throw new ArgumentException("Expected one binding for every transform.");
            foreach (var t in hierarchy)
                if (!bindings.TryGetValue(t, out var id) || string.IsNullOrWhiteSpace(id) || !unique.Add(id))
                    throw new ArgumentException("Expected unique stable bindings.");
            var roles = new Dictionary<Transform, string>();
            foreach (var pair in EnumerateSemantics())
                if (pair.Value != null) roles[pair.Key] = pair.Value.RoleOverride;
            imported = true;
            nodeIds.Clear();
            parentIds.Clear();
            targets.Clear();
            generated.Clear();
            semantics.Clear();
            foreach (var t in hierarchy)
            {
                string kind = t.TryGetComponent<SkinnedMeshRenderer>(out _) ? "native/skinned" :
                    t.TryGetComponent<MeshFilter>(out _) ? "native/mesh" : "native/group";
                AddBinding(bindings[t], t == transform ? "" : bindings[t.parent], t,
                    new UnityPartSemantics(bindings[t], kind)
                    {
                        RoleOverride = roles.TryGetValue(t, out var role) ? role : null
                    });
            }
        }

        [SerializeField] private List<string>    nodeIds    = new();
        [SerializeField] private List<string>    parentIds  = new();
        [SerializeField] private List<Transform> targets    = new();

        [SerializeField, HideInInspector] private List<GeneratedNodeState> generated = new();

        [SerializeField, HideInInspector] private List<UnityPartSemantics> semantics = new();
        private Dictionary<string, Transform> targetsById;

        /// <summary>Enumerates selection metadata by bound transform. Legacy models may have no entries.</summary>
        public IEnumerable<KeyValuePair<Transform, UnityPartSemantics>> EnumerateSemantics()
        {
            for (int i = 0; i < semantics.Count && i < targets.Count; i++)
                if (targets[i] != null && semantics[i] != null) yield return new(targets[i], semantics[i]);
        }

        private Dictionary<string, string> parentIdsById;

        /// <inheritdoc />
        public string AdapterId => UnityShapeAdapter.AdapterId;

        /// <summary>
        /// Gets the number of generated node bindings.
        /// </summary>
        public int BindingCount => nodeIds.Count;

        /// <summary>Enumerates stable IDs in binding order without repeated reverse lookups.</summary>
        public IEnumerable<KeyValuePair<Transform, string>> EnumerateBindings()
        {
            for (int i = 0; i < targets.Count; i++)
                if (targets[i] != null) yield return new(targets[i], nodeIds[i]);
        }

        /// <inheritdoc />
        public bool TryGetTarget(string nodeId, out IShapeTransformTarget target)
        {
            if (string.IsNullOrWhiteSpace(nodeId))
                throw new ArgumentException("Node ID cannot be empty.", nameof(nodeId));

            EnsureLookup();
            if (targetsById.TryGetValue(nodeId, out Transform transform))
            {
                target = new UnityShapeTransformTarget(nodeId, transform);
                return true;
            }

            target = null;
            return false;
        }

        /// <inheritdoc />
        public bool TryGetParentNodeId(string nodeId, out string parentNodeId)
        {
            if (string.IsNullOrWhiteSpace(nodeId))
                throw new ArgumentException("Node ID cannot be empty.", nameof(nodeId));

            EnsureLookup();
            return parentIdsById.TryGetValue(nodeId, out parentNodeId);
        }

        internal void AddBinding(string nodeId, string parentNodeId, Transform target, UnityPartSemantics attributes)
        {
            nodeIds.Add(nodeId);
            parentIds.Add(parentNodeId ?? string.Empty);
            targets.Add(target);
            semantics.Add(attributes);
            generated.Add(new GeneratedNodeState(target));
            targetsById = null;
            parentIdsById = null;
        }

        /// <summary>Resolves a stable binding without allocating a motion target wrapper.</summary>
        public bool TryGetTransform(string nodeId, out Transform target)
        {
            EnsureLookup();
            return targetsById.TryGetValue(nodeId, out target);
        }

        /// <summary>Tries to resolve a generated Transform back to its stable SceneReplay node ID.</summary>
        public bool TryGetNodeId(Transform target, out string nodeId)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));
            for (int index = 0; index < targets.Count; index++)
            {
                if (targets[index] != target)
                    continue;
                nodeId = nodeIds[index];
                return true;
            }
            nodeId = null;
            return false;
        }

        internal void BindRoles(ShapeRigDefinition rig)
        {
            var byNode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var joint in rig.Joints)
            {
                if (!byNode.TryGetValue(joint.NodeId, out var list))
                    byNode.Add(joint.NodeId, list = new());
                list.Add(joint.Role);
            }
            for (int i = 0; i < nodeIds.Count; i++)
                if (byNode.TryGetValue(nodeIds[i], out var roles)) semantics[i].SetRoles(roles);
        }

        internal void RestoreEdits(UnityShapeModel replacement)
        {
            if (generated == null || generated.Count != targets.Count)
                throw new UnityShapeGenerationException("shape.edit.baseline: original generation state is unavailable.");
            var bound = new HashSet<Transform>(targets);
            foreach (var child in GetComponentsInChildren<Transform>(true))
                if (!bound.Contains(child))
                    throw new UnityShapeGenerationException($"shape.edit.unbound: preserve additional child '{child.name}' before regenerating.");

            for (int i = 0; i < targets.Count; i++)
            {
                string id = nodeIds[i];
                var live = targets[i];
                if (live == null || (live != transform &&
                    (!TryGetTransform(parentIds[i], out var parent) || live.parent != parent)))
                    throw new UnityShapeGenerationException($"shape.edit.hierarchy: '{id}' was deleted or reparented.");
                if (!generated[i].Changed(live)) continue;
                if (!replacement.TryGetTransform(id, out var next) ||
                    !replacement.TryGetParentNodeId(id, out var nextParent) || nextParent != parentIds[i])
                    throw new UnityShapeGenerationException($"shape.edit.target: edited node '{id}' was removed or moved.");
                generated[i].Merge(id, live, next);
            }
        }

        private void EnsureLookup()
        {
            if (targetsById != null)
                return;

            targetsById = new(nodeIds.Count, StringComparer.Ordinal);
            parentIdsById = new(nodeIds.Count, StringComparer.Ordinal);
            for (int index = 0; index < nodeIds.Count; index++)
            {
                targetsById.Add(nodeIds[index], targets[index]);
                parentIdsById.Add(nodeIds[index], index < parentIds.Count ? parentIds[index] : string.Empty);
            }
        }

        private void OnValidate()
        {
            targetsById = null;
            parentIdsById = null;
        }
    }

    /// <summary>
    /// Adapts one Unity Transform to the engine-agnostic motion target contract.
    /// </summary>
    internal sealed class UnityShapeTransformTarget : IShapeTransformTarget
    {
        private readonly Transform target;

        public UnityShapeTransformTarget(string nodeId, Transform target)
        {
            NodeId      = nodeId;
            this.target = target;
        }

        public string NodeId { get; }

        public ForgeVector3 LocalPosition
        {
            get => target.localPosition.ToForge();
            set => target.localPosition = value.ToUnity();
        }

        public ForgeVector3 LocalEulerAngles
        {
            get => target.localEulerAngles.ToForge();
            set => target.localEulerAngles = value.ToUnity();
        }

        public ForgeVector3 LocalScale
        {
            get => target.localScale.ToForge();
            set => target.localScale = value.ToUnity();
        }
    }
}
