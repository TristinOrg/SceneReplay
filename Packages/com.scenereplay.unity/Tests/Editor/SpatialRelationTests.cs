using NUnit.Framework;
using UnityEngine;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class SpatialRelationTests
    {
        private GameObject root;
        private Transform a, b;

        [System.Serializable]
        private class Result
        {
            public float distance = 0;
            public bool adjacent = false, overlapping = false, contains = false, inside = false;
            public string[] directions = null;
        }

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Model");
            a = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            b = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            a.SetParent(root.transform);
            b.SetParent(root.transform);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        private Result Compare(Transform first, Transform second, float tolerance = 0.001f) =>
            JsonUtility.FromJson<Result>(UnitySpatialRelations.Compare(root, $"unity:{first.GetInstanceID()}",
                $"unity:{second.GetInstanceID()}", tolerance));

        [Test]
        public void MeasuresSeparationAndDirectionsInWorldCoordinates()
        {
            root.transform.rotation = Quaternion.Euler(0, 0, 90);
            a.localPosition = new Vector3(4, -5, 0);
            var result = Compare(a, b);
            Assert.AreEqual(5, result.distance, 0.001f);
            CollectionAssert.AreEquivalent(new[] { "above", "right" }, result.directions);
            CollectionAssert.Contains(Compare(b, a).directions, "below");
            Assert.IsFalse(result.adjacent);
        }

        [Test]
        public void DistinguishesContactFromOverlapAndContainment()
        {
            a.position = new Vector3(0, 1.005f, 0);
            Assert.IsFalse(Compare(a, b).adjacent);
            Assert.IsTrue(Compare(a, b, 0.01f).adjacent);
            a.position = Vector3.zero;
            b.localScale = Vector3.one * 3;
            Assert.IsTrue(Compare(a, b).inside);
            Assert.IsTrue(Compare(b, a).contains);
            Assert.IsTrue(Compare(a, b).overlapping);
            Assert.IsFalse(Compare(a, b).adjacent);
        }

        [Test]
        public void SubtreesAggregateRenderersAndRejectMissingBounds()
        {
            var group = new GameObject("Group").transform;
            group.SetParent(root.transform);
            Assert.Throws<System.ArgumentException>(() => Compare(group, b));
            a.SetParent(group);
            a.position = Vector3.forward * 3;
            Assert.AreEqual(2, Compare(group, b).distance, 0.001f);
            Assert.Throws<System.ArgumentException>(() => Compare(a, a));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => Compare(a, b, -1));
        }
    }
}
