using System.Diagnostics;
using UnityEngine;

namespace SceneReplay.Unity
{
    // Per generation, including prepared runs. A custom generator cannot be interrupted mid-call.
    internal sealed class GenerationBudget
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly double milliseconds;
        private long remaining;

        internal GenerationBudget(long vertices, double milliseconds)
        {
            remaining = vertices;
            this.milliseconds = milliseconds;
        }

        internal void CheckTime(string id)
        {
            if (clock.Elapsed.TotalMilliseconds > milliseconds)
                throw new UnityShapeGenerationException($"shape.limit.time: generation exceeded {milliseconds} ms at '{id}'.");
        }

        internal void Charge(GameObject instance, string id)
        {
            CheckTime(id);
            foreach (var filter in instance.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null) remaining -= filter.sharedMesh.vertexCount;
            foreach (var skin in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (skin.sharedMesh != null) remaining -= skin.sharedMesh.vertexCount;
            if (remaining < 0)
                throw new UnityShapeGenerationException($"shape.limit.vertices: vertex budget exceeded at '{id}'.");
        }
    }
}
