using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class RegenerationProtectionTests
    {
        private readonly UnityShapeModelGenerator generator = new(System.Array.Empty<IUnityShapeGenerator>());
        private GameObject host;
        private ShapeDefinition source;
        private GameObject model;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("Host");
            source = new ShapeDefinition("Example", new ShapeNode("root", "Root", ShapeTypes.Group));
            source.Root.Add(new ShapeNode("part", "Part", ShapeTypes.Group));
            model = generator.Generate(source, host.transform);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(host);

        private void Regenerate() => model = generator.Regenerate(model.GetComponent<UnityShapeModel>(), source);

        [Test]
        public void PrefabRoundTripMergesAgentAndManualChangesTwice()
        {
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/SceneReplayOverrideTest.prefab");
            try
            {
                ShapePatchDocument patch = new();
                patch.Operations.Add(new() { Kind = ShapePatchOperationKind.UpdateNode, NodeId = "part",
                    Update = new ShapeNodeUpdate { Name = "Edited" } });
                new Editor.UnityModelEdit(model, patch).Apply();
                var part = model.transform.GetChild(0);
                part.localPosition = Vector3.up;
                part.localRotation = Quaternion.Euler(12, 34, 56);
                part.gameObject.SetActive(false);
                PrefabUtility.SaveAsPrefabAsset(model, path);
                Object.DestroyImmediate(model);
                model = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path), host.transform);
                model.name = "Root";
                source.Root.Children[0].Transform.Scale = new ForgeVector3(2, 3, 4);
                Regenerate();
                Regenerate();
                part = model.transform.GetChild(0);
                Assert.AreEqual("Edited", part.name);
                Assert.AreEqual(Vector3.up, part.localPosition);
                Assert.Less(Quaternion.Angle(Quaternion.Euler(12, 34, 56), part.localRotation), 0.1f);
                Assert.AreEqual(new Vector3(2, 3, 4), part.localScale);
                Assert.IsFalse(part.gameObject.activeSelf);
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [TestCase("conflict")]
        [TestCase("removed")]
        [TestCase("unbound")]
        public void FailedMergeKeepsOriginalAndRemovesCandidate(string kind)
        {
            var part = model.transform.GetChild(0);
            part.name = "Manual";
            if (kind == "conflict") source.Root.Children[0].Name = "Incoming";
            if (kind == "removed") source.Root.Children.Clear();
            if (kind == "unbound") new GameObject("Attachment").transform.SetParent(part);
            Assert.Throws<UnityShapeGenerationException>(Regenerate);
            Assert.AreEqual(1, host.transform.childCount);
            Assert.AreSame(part, host.transform.GetChild(0).GetChild(0));
            Assert.AreEqual("Manual", part.name);
        }
    }
}
