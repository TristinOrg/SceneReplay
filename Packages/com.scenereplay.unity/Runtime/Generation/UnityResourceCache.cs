using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity
{
    /// <summary>Bounds generated cache ownership. Unity retains resources referenced by scene objects or assets.</summary>
    public static class UnityResourceCache
    {
        private static readonly Queue<(Object Resource, Action Release)> Entries = new();
        private static int capacity = 512;

        /// <summary>Maximum retained generated resources across procedural meshes and palette materials.</summary>
        public static int Capacity
        {
            get => capacity;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
                capacity = value;
                Trim(value);
            }
        }

        /// <summary>Number of retained cache entries, including resources still used by models.</summary>
        public static int Count => Entries.Count;

        /// <summary>Registers an owned lookup entry. Release must remove only this exact instance.</summary>
        public static void Retain(Object resource, Action release)
        {
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            if (release == null) throw new ArgumentNullException(nameof(release));
            Entries.Enqueue((resource, release));
            Trim(capacity);
        }

        /// <summary>Counts live rendering and collision references, including inactive objects, for cache diagnostics.</summary>
        public static int CountReferences(Object resource)
        {
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            int count = 0;
            if (resource is Mesh mesh)
            {
                foreach (var filter in Resources.FindObjectsOfTypeAll<MeshFilter>())
                    if (filter.sharedMesh == mesh) count++;
                foreach (var skin in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                    if (skin.sharedMesh == mesh) count++;
                foreach (var collider in Resources.FindObjectsOfTypeAll<MeshCollider>())
                    if (collider.sharedMesh == mesh) count++;
            }
            else if (resource is Material material)
            {
                foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
                    foreach (var item in renderer.sharedMaterials)
                        if (item == material) count++;
            }
            return count;
        }

        /// <summary>Drops cache references. Native reclamation follows Unity's unused asset lifecycle.</summary>
        public static void Clear() => Trim(0);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Clear();
            capacity = 512;
        }

        private static void Trim(int limit)
        {
            while (Entries.Count > limit)
            {
                var entry = Entries.Dequeue();
                entry.Release();
                // Never destroy a resource that may still be held by a prefab or a user script.
                if (entry.Resource != null && (entry.Resource.hideFlags & HideFlags.DontUnloadUnusedAsset) != 0)
                    entry.Resource.hideFlags &= ~HideFlags.DontUnloadUnusedAsset;
            }
        }
    }
}
