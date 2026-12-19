using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class SceneQualityTests
    {
        private GameObject root;

        [System.Serializable]
        private class Ticket { public string ticket = ""; }
        [System.Serializable]
        private class Report
        {
            public int total = 0;
            public int repairCount = 0;
            public Ticket preview = null;
        }

        [SetUp]
        public void SetUp() => root = new GameObject("Building");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        private Transform Cube(float x, float y)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            part.SetParent(root.transform, true);
            part.position = new Vector3(x, y, 0);
            return part;
        }

        private Report Check(bool repair = true) => JsonUtility.FromJson<Report>(UnitySceneQuality.Analyze(root, repair: repair));

        [Test]
        public void RepairsGapsAndGroundPenetrationThenVerifiesAndUndoes()
        {
            root.transform.rotation = Quaternion.Euler(0, 0, 90);
            root.transform.localScale = Vector3.one * 2;
            var a = Cube(0, 0.6f);
            var b = Cube(3, 0.4f);
            var before = Check(false);
            Assert.AreEqual(2, before.total);
            Assert.AreEqual(0, before.repairCount);
            var plan = Check();
            Assert.AreEqual(2, plan.repairCount);
            Assert.AreEqual(0.6f, a.position.y, 0.001f);
            Assert.AreEqual(2, UnityEditPreview.Apply(root, plan.preview.ticket));
            Assert.AreEqual(0, Check().total);
            Assert.AreEqual(0.5f, b.position.y, 0.001f);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(2, Check().total);
            Assert.AreEqual(0.4f, b.position.y, 0.001f);
        }

        [Test]
        public void SnapsToNearestTopAndHonorsTolerance()
        {
            Cube(0, 0.5f);
            var upper = Cube(0, 1.6f);
            var plan = Check();
            Assert.AreEqual(1, plan.repairCount);
            UnityEditPreview.Apply(root, plan.preview.ticket);
            Assert.AreEqual(1.5f, upper.position.y, 0.001f);
            upper.position += Vector3.up * 0.0005f;
            Assert.AreEqual(0, Check().total);
        }

        [Test]
        public void ChangedSupportInvalidatesTicket()
        {
            var support = Cube(0, 0.5f);
            var upper = Cube(0, 1.6f);
            var plan = Check();
            support.position += Vector3.right * 4;
            Assert.Throws<System.InvalidOperationException>(() => UnityEditPreview.Apply(root, plan.preview.ticket));
            Assert.AreEqual(1.6f, upper.position.y, 0.001f);
        }

        [Test]
        public void OverlapAspectAndLargeGapsRemainAdvisory()
        {
            Cube(0, 0.5f);
            Cube(0, 0.6f);
            Cube(4, 0.6f).localScale = new Vector3(1, 1, 0.01f);
            Cube(8, 3);
            string report = UnitySceneQuality.Analyze(root, repair: true);
            StringAssert.Contains("bounds.overlap", report);
            StringAssert.Contains("bounds.aspect", report);
            StringAssert.Contains("support.gap", report);
            Assert.AreEqual(0, Check().repairCount);
        }

        [Test]
        public void RespectsGroundAndOnlyMovesIndependentActiveLeaves()
        {
            var part = Cube(0, 1.6f);
            new GameObject("Attachment").transform.SetParent(part);
            Cube(3, 1.7f).gameObject.SetActive(false);
            var report = JsonUtility.FromJson<Report>(UnitySceneQuality.Analyze(root, groundY: 1, repair: true));
            Assert.AreEqual(1, report.total);
            Assert.AreEqual(0, report.repairCount);
            Assert.Throws<System.ArgumentException>(() => UnitySceneQuality.Analyze(root, maxCorrection: float.NaN));
        }
    }
}
