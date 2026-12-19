using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class AssemblyFitTests
    {
        private GameObject root;
        private Transform bottom, middle, top;
        private string plan;

        private static string Id(Transform t) => $"unity:{t.GetInstanceID()}";
        private Transform Add(float x, float y)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            part.SetParent(root.transform);
            part.position = new Vector3(x, y, 0);
            return part;
        }

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Stack");
            bottom = Add(0, 0);
            middle = Add(0, 1);
            top = Add(0.25f, 2);
            plan = UnityAssembly.Infer(root);
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(root);

        private string Preview() => (string)JObject.Parse(UnityAssembly.Fit(root, plan, Id(bottom)))["preview"]["ticket"];

        [Test]
        public void SeamPreviewClosesGapWithoutReplacingMeshes()
        {
            var original = top.GetComponent<MeshFilter>().sharedMesh;
            top.position += Vector3.up*0.005f;
            var request = new JObject { ["anchor"] = Id(middle), ["moving"] = Id(top) };
            var result = UnityAssembly.Seam(root,request.ToString());
            Assert.AreEqual(2.005f,top.position.y,0.00001f);
            UnityEditPreview.Apply(root,(string)result["preview"]["ticket"]);
            Assert.AreEqual(2,top.position.y,0.00001f);
            Assert.AreSame(original,top.GetComponent<MeshFilter>().sharedMesh);
            Assert.Throws<ArgumentException>(() => UnityAssembly.Seam(root,request.ToString()));
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(2.005f,top.position.y,0.00001f);
        }

        [Test]
        public void InfersSupportAnchorAndPreservesFractionOnResize()
        {
            middle.localScale = new Vector3(2,1,1);
            plan = UnityParameterGraph.Infer(root)["assembly"].ToString();
            middle.localScale = new Vector3(3,1,1);
            UnityEditPreview.Apply(root,Preview());
            Assert.AreEqual(0.5f,top.position.x,0.0001f);
        }

        [Test]
        public void FractionalAnchorsFollowNewWidthsAcrossAssembly()
        {
            var doc = JObject.Parse(plan);
            foreach (var link in doc["links"]) link["align"] = new JObject { ["x"] = 0.75f };
            bottom.localScale = new Vector3(2,1,1);
            plan = doc.ToString();
            UnityEditPreview.Apply(root,Preview());
            Assert.AreEqual(0.375f,top.position.x,0.0001f);
            Assert.AreEqual(0,(int)JObject.Parse(UnityAssembly.Fit(root,plan,Id(bottom)))["moves"]);
            doc["links"][0]["align"]["x"] = 1.1;
            Assert.Throws<ArgumentException>(() => UnityAssembly.Fit(root,doc.ToString()));
        }

        [Test]
        public void ClearanceAndFlushEdgesResolveTogetherAndRemainIdempotent()
        {
            var doc = JObject.Parse(plan);
            foreach (var link in doc["links"])
            {
                link["gap"] = 0.05f;
                link["align"] = new JObject { ["x"] = "max", ["z"] = "center" };
            }
            plan = doc.ToString();
            middle.localScale = new Vector3(0.5f,1,1);
            UnityEditPreview.Apply(root,Preview());
            Assert.AreEqual(1.05f,middle.position.y,0.0001f);
            Assert.AreEqual(0.25f,middle.position.x,0.0001f);
            Assert.AreEqual(2.1f,top.position.y,0.0001f);
            Assert.AreEqual(0,top.position.x,0.0001f);
            Assert.AreEqual(0,(int)JObject.Parse(UnityAssembly.Fit(root,plan,Id(bottom)))["moves"]);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(0.25f,top.position.x);
        }

        [Test]
        public void ContradictoryAxesAndNegativeClearancesFailBeforeEdits()
        {
            var doc = JObject.Parse(plan);
            doc["links"][0]["align"] = new JObject { ["y"] = "min" };
            Assert.Throws<ArgumentException>(() => UnityAssembly.Fit(root,doc.ToString()));
            doc = JObject.Parse(plan);
            doc["links"][0]["gap"] = -1;
            Assert.Throws<ArgumentException>(() => UnityAssembly.Fit(root,doc.ToString()));
            Assert.AreEqual(1,middle.position.y);
        }

        [Test]
        public void SupportsPropagateThroughStackAndRespectOriginalOffset()
        {
            Assert.AreEqual(2, ((JArray)JObject.Parse(plan)["links"]).Count);
            StringAssert.Contains("support", plan);
            bottom.localScale = new Vector3(1, 1.6f, 1);
            top.position = new Vector3(0.1f, 2, 0);
            string ticket = Preview();
            Assert.AreEqual(2, top.position.y);
            Assert.AreEqual(2, UnityEditPreview.Apply(root, ticket));
            Assert.AreEqual(1.3f, middle.position.y, 0.0001f);
            Assert.AreEqual(2.3f, top.position.y, 0.0001f);
            Assert.AreEqual(0.25f, top.position.x, 0.0001f);
            Assert.AreEqual(0, (int)JObject.Parse(UnityAssembly.Fit(root, plan, Id(bottom)))["moves"]);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(2, top.position.y);
            Assert.AreEqual(1, middle.position.y);
        }

        [Test]
        public void SideContactCanAnchorEitherEnd()
        {
            var side = Add(1, 0);
            var contacts = UnityAssembly.Infer(root);
            StringAssert.Contains("side", contacts);
            side.position += Vector3.right * 0.3f;
            var result = JObject.Parse(UnityAssembly.Fit(root, contacts, Id(side)));
            UnityEditPreview.Apply(root, (string)result["preview"]["ticket"]);
            Assert.AreEqual(0.3f, bottom.position.x, 0.0001f);
            Assert.AreEqual(1.3f, side.position.x, 0.0001f);
        }

        [Test]
        public void ConflictingCycleRejectsBeforeWrites()
        {
            var doc = JObject.Parse(plan);
            var links = (JArray)doc["links"];
            var extra = (JObject)links[0].DeepClone();
            extra["offset"][0] = 0.5;
            links.Add(extra);
            StringAssert.Contains("cycle", Assert.Throws<InvalidOperationException>(() =>
                UnityAssembly.Fit(root, doc.ToString())).Message);
            Assert.AreEqual(1, middle.position.y);
        }

        [Test]
        public void NewObstructionAndStaleGeometryPreventFit()
        {
            middle.position += Vector3.right * 0.25f;
            var ticket = Preview();
            Add(-0.9f, 1);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            StringAssert.Contains("overlap", Assert.Throws<InvalidOperationException>(() => Preview()).Message);
        }

        [Test]
        public void ExcessiveShiftOrMissingBindingRejectsWholePlan()
        {
            top.position += Vector3.up * 3;
            Assert.Throws<InvalidOperationException>(() => Preview());
            UnityEngine.Object.DestroyImmediate(top.gameObject);
            Assert.Throws<ArgumentException>(() => Preview());
        }
    }
}
