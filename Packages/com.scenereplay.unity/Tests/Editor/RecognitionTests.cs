using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class RecognitionTests
    {
        private GameObject root;
        [TearDown] public void TearDown() => Object.DestroyImmediate(root);

        [TestCase("House", "FrontRoof01", "building.roof")]
        [TestCase("Chair", "Leg_L", "furniture.leg")]
        [TestCase("Armature", "Leg_L", "character.leg")]
        [TestCase("House", "Wallace", "unknown")]
        [TestCase("Building", "\u5c4b\u9876", "building.roof")]
        public void SemanticSelectionUsesTheReportedRole(string parent, string child, string role)
        {
            root = new GameObject(parent);
            new GameObject(child).transform.SetParent(root.transform);
            UnityNativeBinding.Bind(root);
            var result = JObject.Parse(UnityPartRecognition.Report(root, 1, 1));
            Assert.AreEqual(role, (string)result["parts"][0]["role"]);
            var matched = JObject.Parse(UnityPartSelection.Select(root, "{'where':{'role':'" + role + "'}}"));
            Assert.AreEqual((string)result["parts"][0]["id"], (string)matched["parts"][0]["id"]);
        }

        [Test]
        public void UnnamedFurnitureCanUseProportions()
        {
            root = new GameObject("Table");
            var leg = GameObject.CreatePrimitive(PrimitiveType.Cube);
            leg.transform.SetParent(root.transform);
            leg.transform.localScale = new Vector3(0.1f, 1, 0.1f);
            var part = JObject.Parse(UnityPartRecognition.Report(root))["parts"][1];
            Assert.AreEqual("furniture.leg", (string)part["role"]);
            Assert.AreEqual("parent+proportions", (string)part["evidence"]);
        }

        [Test]
        public void ExplicitRigWinsOverConflictingName()
        {
            var group = new ShapeNode("root", "Body", ShapeTypes.Group);
            group.Add(new ShapeNode("arm", "Wall", ShapeTypes.Group));
            var source = new ShapeDefinition("Rig", group) { Rig = new ShapeRigDefinition { Type = "humanoid" } };
            source.Rig.Joints.Add(new ShapeRigJoint("humanoid/left-hand", "arm"));
            root = new UnityShapeModelGenerator(System.Array.Empty<IUnityShapeGenerator>()).Generate(source);
            var part = JObject.Parse(UnityPartRecognition.Report(root))["parts"][1];
            Assert.AreEqual("character.hand", (string)part["role"]);
            Assert.AreEqual("rig", (string)part["evidence"]);
        }
    }
}
