using NUnit.Framework;
using UnityEngine;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class PartSelectionTests
    {
        private GameObject root;
        [System.Serializable] private class Result { public int total = 0; public string ticket = ""; }

        [SetUp]
        public void SetUp()
        {
            var group = new ShapeNode("root", "House", ShapeTypes.Group);
            for (int i = 0; i < 3; i++)
            {
                var node = new ShapeNode("tile" + i, "Tile", ShapeTypes.Group);
                node.Appearance.ColorRole = i == 2 ? "wall" : "roof";
                group.Add(node);
            }
            var definition = new ShapeDefinition("House", group) { Rig = new ShapeRigDefinition { Type = "example" } };
            definition.Rig.Joints.Add(new ShapeRigJoint("top", "tile0"));
            root = new UnityShapeModelGenerator(System.Array.Empty<IUnityShapeGenerator>()).Generate(definition);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        [Test]
        public void OrdinaryModelsNeverReceiveATruncatedBatch()
        {
            for (int i = 0; i < 65; i++) new GameObject("Cladding").transform.SetParent(root.transform);
            string matches = UnityPartSelection.Select(root, "{'where':{'name':'cladding'}}");
            Assert.AreEqual(65, JsonUtility.FromJson<Result>(matches).total);
            var error = Assert.Throws<System.ArgumentException>(() =>
                UnityPartSelection.Select(root, "{'where':{'name':'Cladding'},'edit':{'translate':[1,0,0]}}"));
            StringAssert.Contains("shape.selection.limit", error.Message);
        }

        [Test]
        public void CombinesExactRoleWithPrefixAndName()
        {
            var result = UnityPartSelection.Select(root, "{'where':{'rigRole':'top','colorRole':'roof','idPrefix':'tile','name':'TILE'}}");
            Assert.AreEqual(1, JsonUtility.FromJson<Result>(result).total);
            StringAssert.Contains("tile0", result);
            StringAssert.Contains("roof", UnityModelInventory.Query(root));
        }

        [Test]
        public void BatchIsPreviewedAndReversibleAsOneGroup()
        {
            var result = UnityPartSelection.Select(root, "{'where':{'colorRole':'roof'},'edit':{'translate':[0,2,0],'scaleBy':[1,3,1]}}");
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(0).localPosition);
            Assert.AreEqual(2, UnityEditPreview.Apply(root, JsonUtility.FromJson<Result>(result).ticket));
            Assert.AreEqual(2, root.transform.GetChild(1).localPosition.y);
            Assert.AreEqual(3, root.transform.GetChild(0).localScale.y);
            Assert.AreEqual(Vector3.one, root.transform.GetChild(2).localScale);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero, root.transform.GetChild(1).localPosition);
            Assert.AreEqual(Vector3.one, root.transform.GetChild(0).localScale);
        }

        [TestCase("{'where':{}}")]
        [TestCase("{'where':{'unknown':'roof'}}")]
        [TestCase("{'where':{'tag':'Untagged'},'edit':{'translate':[0,1,0]}}")]
        [TestCase("{'where':{'rigRole':'missing'},'edit':{'translate':[0,1,0]}}")]
        public void RejectsAmbiguousOrUnsafeSelections(string json) =>
            Assert.Throws<System.ArgumentException>(() => UnityPartSelection.Select(root, json));
    }
}
