using System;
using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>Maps source seam copies to procedural vertices without replacing UV or material layout.</summary>
    [DisallowMultipleComponent]
    public sealed class UnitySurfaceBinding : MonoBehaviour
    {
        [SerializeField] private int[] mapping;
        [SerializeField] private int[] topology;
        [SerializeField] private int count;
        [SerializeField] private string type;

        public void Initialize(Mesh template, int[] indices, string shape)
        {
            mapping = indices;
            topology = template.triangles;
            count = template.vertexCount;
            type = shape;
        }

        public void Validate(Mesh current, Mesh next, string shape)
        {
            if (mapping == null || mapping.Length == 0 || topology == null || current.vertexCount != mapping.Length ||
                type != shape || count != next.vertexCount || Array.Exists(mapping,i=>i<0 || i>=count) ||
                !System.Linq.Enumerable.SequenceEqual(topology,next.triangles))
                throw new InvalidOperationException("shape.surface.topology: this edit would invalidate the imported UV layout.");
        }

        /// <summary>Bounds of the retained surface, excluding any unused template samples.</summary>
        public Bounds ProjectedBounds(Mesh next)
        {
            var positions = next.vertices;
            var bounds = new Bounds(positions[mapping[0]],Vector3.zero);
            foreach (int index in mapping) bounds.Encapsulate(positions[index]);
            return bounds;
        }

        public Mesh Deform(Mesh current,Mesh next)
        {
            var positions = next.vertices;
            var mapped = Array.ConvertAll(mapping,i => positions[i]);
            var copy = Instantiate(current);
            try
            {
                copy.vertices = mapped;
                copy.RecalculateBounds();
                copy.RecalculateNormals();
                if (copy.tangents.Length > 0 && copy.uv.Length > 0) copy.RecalculateTangents();
                return copy;
            }
            catch
            {
                if (Application.isPlaying) Destroy(copy);
                else DestroyImmediate(copy);
                throw;
            }
        }
    }
}
