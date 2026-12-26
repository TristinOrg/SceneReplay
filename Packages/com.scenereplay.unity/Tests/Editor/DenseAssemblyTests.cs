using System.Linq;
using NUnit.Framework;
using UnityEngine;
using SceneReplay.Unity.Editor;
using Newtonsoft.Json.Linq;

namespace SceneReplay.Unity.Tests
{
    public sealed class DenseAssemblyTests
    {
        [Test]
        public void QualityBaselineComparesFindingsBeyondFirstPage()
        {
            var root=new GameObject("Dense");
            try
            {
                for (int i=0;i<16;i++)
                {
                    var piece=GameObject.CreatePrimitive(PrimitiveType.Cube);
                    piece.name="Part "+i;
                    piece.transform.SetParent(root.transform,false);
                    piece.transform.localPosition=new Vector3(i*0.03f,0.5f,0);
                }
                UnityNativeBinding.Bind(root);
                var page=JObject.Parse(UnitySceneQuality.Analyze(root));
                Assert.AreEqual(100,page["findings"].Count());
                Assert.IsTrue((bool)page["truncated"]);
                var baseline=UnityQualityBaseline.Capture(root);
                Assert.AreEqual((int)page["total"],baseline["findings"].Count());
                Assert.IsTrue((bool)UnityQualityBaseline.Compare(root,baseline.ToString())["passed"]);
                baseline["findings"].Last.Remove();
                Assert.IsFalse((bool)UnityQualityBaseline.Compare(root,baseline.ToString())["passed"]);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
