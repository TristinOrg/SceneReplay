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
            if (current.vertexCount != mapping.Length || type != shape || count != next.vertexCount ||
                !System.Linq.Enumerable.SequenceEqual(topology,next.triangles))
                throw new InvalidOperationException("shape.surface.topology: this edit would invalidate the imported UV layout.");
        }

        public Mesh Deform(Mesh current,Mesh next)
        {
            var copy = Instantiate(current);
            var positions = next.vertices;
            copy.vertices = Array.ConvertAll(mapping,i => positions[i]);
            copy.RecalculateBounds();
            copy.RecalculateNormals();
            if (copy.tangents.Length > 0 && copy.uv.Length > 0) copy.RecalculateTangents();
            return copy;
        }
    }
}
