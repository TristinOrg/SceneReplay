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
            if (panel != null) Object.DestroyImmediate(panel);
            if (File.Exists(path)) File.Delete(path);
        }

        private Mesh panel;

        private void MakePanel(bool folded = false)
        {
            // One or both orthographic projections have no area. The folded variant
            // still has a nonzero bounding box along every axis.
            panel = new Mesh();
            panel.vertices = folded ?
                new[] { Vector3.zero, Vector3.right, Vector3.right + Vector3.up, Vector3.up,
                    Vector3.up + Vector3.forward, Vector3.one } :
                new[] { Vector3.zero, Vector3.right, Vector3.right + Vector3.up, Vector3.up };
            panel.triangles = folded ? new[] { 0,1,2, 0,2,3, 3,2,5, 3,5,4 } : new[] { 0,1,2, 0,2,3 };
            panel.RecalculateNormals();
            root.GetComponent<MeshFilter>().sharedMesh = panel;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EdgeOnHybridMatchesUsingMeasuredObliqueSilhouettes(bool folded)
        {
            MakePanel(folded);
            var result = UnityModelTask.Run(root,"{'hybrid':true,'steps':[],'minSilhouetteIoU':1}");
            try
            {
                Assert.IsTrue((bool)result["accepted"],result.ToString());
                CollectionAssert.AreEqual(new[] { 1f,1f,1f,1f },result["silhouetteIoU"].Values<float>());
            }
            finally
            {
                if ((bool)result["accepted"]) UnityEditor.Undo.PerformUndo();
            }
        }

        [Test]
        public void EdgeOnPairUsesRealOverlapAndDetectsDepthDisplacement()
        {
            MakePanel();
            UnityNativeBinding.Bind(root);
            var result = UnityModelTask.Run(root,
                "{'steps':[{'vertices':{'region':'r0','translate':[0,0,0.1]}}],'minSilhouetteIoU':1}");
            Assert.IsFalse((bool)result["accepted"]);
            Assert.AreEqual(1f,(float)result["silhouetteIoU"][1]);
            for (int i = 2; i <= 3; i++)
                Assert.That((float)result["silhouetteIoU"][i], Is.InRange(0.01f,0.99f));
            Assert.AreSame(panel,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void NewlyVisibleProjectionRemainsZeroOverlap()
        {
            MakePanel();
            UnityNativeBinding.Bind(root);
            var result = UnityModelTask.Run(root,
                "{'steps':[{'vertices':{'vertices':[2],'translate':[0,0,0.2]}}],'minSilhouetteIoU':0.01}");
            Assert.IsFalse((bool)result["accepted"]);
            Assert.AreEqual(0f,(float)result["silhouetteIoU"][2]);
            Assert.AreEqual(0f,(float)result["silhouetteIoU"][3]);
            Assert.AreSame(panel,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void NoVisiblePixelsCannotPassByMatchingBackground()
        {
            var far = GameObject.CreatePrimitive(PrimitiveType.Cube);
            far.transform.SetParent(root.transform,false);
            far.transform.localPosition = Vector3.right * 100000;
            UnityNativeBinding.Bind(root);
            var result = UnityModelTask.Run(root,"{'steps':[],'minSilhouetteIoU':0.01}");
            Assert.IsFalse((bool)result["accepted"]);
            CollectionAssert.AreEqual(new[] { 0f,0f,0f,0f },result["silhouetteIoU"].Values<float>());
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
