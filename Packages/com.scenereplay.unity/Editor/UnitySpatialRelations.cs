using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compares world-space axis-aligned bounds for two named subtrees.</summary>
    public static class UnitySpatialRelations
    {
        /// <summary>Returns directional, containment and proximity information relative to the second ID.</summary>
        public static string Compare(GameObject root, string subject, string reference, float tolerance = 0.001f)
        {
            UnityModelEdit.RequireScene(root);
            ValidateTolerance(tolerance);
            var model = root.GetComponent<UnityShapeModel>();
            Transform a = UnityModelEdit.Resolve(root, model, subject);
            Transform b = UnityModelEdit.Resolve(root, model, reference);
            if (a == b) throw new ArgumentException("shape.spatial.same: choose two different parts.");
            Bounds first = Aggregate(a);
            Bounds second = Aggregate(b);
            Vector3 gap = SignedGap(first, second);
            float distance = Vector3.Max(Vector3.zero, gap).magnitude;
            bool overlap = gap.x < -tolerance && gap.y < -tolerance && gap.z < -tolerance;
            var directions = new JArray();
            void Axis(float min, float max, float otherMin, float otherMax, string positive, string negative)
            {
                if (min >= otherMax - tolerance) directions.Add(positive);
                else if (max <= otherMin + tolerance) directions.Add(negative);
            }
            Axis(first.min.x, first.max.x, second.min.x, second.max.x, "right", "left");
            Axis(first.min.y, first.max.y, second.min.y, second.max.y, "above", "below");
            Axis(first.min.z, first.max.z, second.min.z, second.max.z, "front", "behind");
            return new JObject
            {
                ["subject"] = subject, ["reference"] = reference, ["basis"] = "worldAabb",
                ["directions"] = directions, ["distance"] = distance,
                ["centerDistance"] = Vector3.Distance(first.center, second.center),
                ["verticalClearance"] = first.min.y - second.max.y,
                ["adjacent"] = !overlap && distance <= tolerance,
                ["overlapping"] = overlap, ["contains"] = Contains(first, second, tolerance),
                ["inside"] = Contains(second, first, tolerance)
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        internal static void ValidateTolerance(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), "Tolerance must be finite and non-negative.");
        }

        private static bool Contains(Bounds outer, Bounds inner, float tolerance)
        {
            outer.Expand(2 * tolerance);
            return outer.Contains(inner.min) && outer.Contains(inner.max);
        }

        // Positive components are separations. Negative components are the distances to separate on that axis.
        internal static Vector3 SignedGap(Bounds a, Bounds b) => Vector3.Max(a.min - b.max, b.min - a.max);

        private static Bounds Aggregate(Transform target)
        {
            var renderers = target.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                throw new ArgumentException($"shape.bounds.missing: '{target.name}' has no renderer in its subtree.");
            Bounds result = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) result.Encapsulate(renderers[i].bounds);
            return result;
        }
    }
}
