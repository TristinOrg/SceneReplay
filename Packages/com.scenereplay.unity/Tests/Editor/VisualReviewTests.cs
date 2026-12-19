using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class VisualReviewTests
    {
        private string path;
        private GameObject root;

        [SetUp]
        public void SetUp()
        {
            path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
            root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            root.transform.position = Vector3.up * 0.6f;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            if (File.Exists(path)) File.Delete(path);
        }

        [Test]
        public void QualityBaselineDetectsWorseningAndRecovery()
        {
            UnityNativeBinding.Bind(root);
            var baseline = UnityQualityBaseline.Capture(root);
            Assert.IsTrue((bool)UnityQualityBaseline.Compare(root, baseline.ToString())["passed"]);
            root.transform.position += Vector3.up;
            var result = UnityQualityBaseline.Compare(root, baseline.ToString());
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(1, ((JArray)result["regressions"]).Count);
            root.transform.position = Vector3.up * 0.5f;
            Assert.IsTrue((bool)UnityQualityBaseline.Compare(root, baseline.ToString())["passed"]);
            Assert.AreEqual(100, (int)UnityQualityBaseline.Capture(root)["score"]);
        }

        [Test]
        public void MissingRendererFailsEvenWhenScoreImproves()
        {
            var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.transform.SetParent(root.transform, false);
            child.transform.localScale = Vector3.one*0.1f;
            UnityNativeBinding.Bind(root);
            var baseline = UnityQualityBaseline.Capture(root);
            child.SetActive(false);
            var result = UnityQualityBaseline.Compare(root, baseline.ToString());
            Assert.IsFalse((bool)result["passed"]);
            Assert.AreEqual(1, ((JArray)result["missing"]).Count);
        }

        [Test]
        public void FailedOutputRollsBackCorrections()
        {
            Directory.CreateDirectory(path);
            try
            {
                Assert.Catch<SystemException>(() => UnityVisualReview.Run(root, path, 2, 128));
                Assert.AreEqual(0.6f, root.transform.position.y, 0.001f);
            }
            finally { Directory.Delete(path); }
        }

        [Test]
        public void ReadOnlyViewsIdentifyFullyEnclosedPart()
        {
            var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.transform.SetParent(root.transform, false);
            child.transform.localScale = Vector3.one * 0.2f;
            var result = JObject.Parse(UnityVisualReview.Run(root, path, resolution: 128));
            Assert.AreEqual(1, (int)result["unseenCount"]);
            Assert.AreEqual(0.6f, root.transform.position.y);
            Assert.AreEqual(137, File.ReadAllBytes(path)[0]);
            Assert.Throws<ArgumentException>(() => UnityVisualReview.Run(root, path));
        }

        [Test]
        public void IterationImprovesSupportAndCanBeUndone()
        {
            var result = JObject.Parse(UnityVisualReview.Run(root, path, 3, 128));
            Assert.AreEqual(1, (int)result["acceptedPasses"]);
            Assert.AreEqual(0, (int)result["issues"]);
            Assert.AreEqual(0.5f, root.transform.position.y, 0.001f);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(0.6f, root.transform.position.y, 0.001f);
        }
    }
}
