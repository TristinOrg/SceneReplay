using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class ResultChecksTests
    {
        private GameObject root;
        private Transform panel;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous = Selection.activeObject;
            var group = new ShapeNode("group","Assembly",ShapeTypes.Group);
            for (int i=0;i<3;i++)
            {
                var part = new ShapeNode("p"+i,"Block "+i,"lowpoly/cube");
                part.Appearance.ColorRole = i==0 ? "panel.main" : "support.pair";
                part.Transform.Position = new(i*2,0,0);
                group.Add(part);
            }
            root = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Model",group)));
            Assert.IsTrue(root.GetComponent<UnityShapeModel>().TryGetTransform("p0",out panel));
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = previous;
            Object.DestroyImmediate(root);
        }

        [Test]
        public void MeasuresWorldAxesAndReturnsEveryCheckWithIndependentTolerance()
        {
            root.transform.rotation = Quaternion.Euler(0,0,90);
            var input = JArray.Parse("[{'role':'panel.main','axis':'y','length':2},"+
                "{'nodeId':'p0','axis':'y','length':2.01,'tolerance':0.02},"+
                "{'nodeId':'p1','preserve':true}]");
            var verify = UnityResultChecks.Capture(root,input);
            input[0]["length"] = 10;
            panel.localScale = new Vector3(2,1,1);
            var report = verify(root);
            Assert.IsTrue((bool)report["passed"],report.ToString());
            Assert.AreEqual(3,report["results"].Count());
            Assert.AreEqual(1,(float)report["results"][0]["before"],0.0001f);
            Assert.AreEqual(2,(float)report["results"][0]["actual"],0.0001f);
            panel.localScale = new Vector3(2.01f,1,1);
            report = verify(root);
            Assert.IsFalse((bool)report["passed"]);
            Assert.IsFalse((bool)report["results"][0]["passed"]);
            Assert.IsTrue((bool)report["results"][1]["passed"]);
            Assert.IsTrue((bool)report["results"][2]["passed"]);
        }

        [Test]
        public void PreservationCoversSubtreeAndDetectsInPlaceAttributeAndMaterialChanges()
        {
            var filter = panel.GetComponent<MeshFilter>();
            var renderer = panel.GetComponent<Renderer>();
            var mesh = Object.Instantiate(filter.sharedMesh);
            var material = new Material(Shader.Find("Standard"));
            try
            {
                filter.sharedMesh = mesh;
                renderer.sharedMaterial = material;
                var verify = UnityResultChecks.Capture(root,JArray.Parse("[{'nodeId':'group','preserve':true}]"));
                Assert.IsTrue((bool)verify(root)["passed"]);
                var uv = mesh.uv;
                uv[0] += Vector2.one;
                mesh.uv = uv;
                Assert.IsFalse((bool)verify(root)["passed"]);
                verify = UnityResultChecks.Capture(root,JArray.Parse("[{'role':'panel.main','preserve':true}]"));
                material.color = Color.magenta;
                Assert.IsFalse((bool)verify(root)["passed"]);
                verify = UnityResultChecks.Capture(root,JArray.Parse("[{'nodeId':'p0','preserve':true}]"));
                root.transform.position += Vector3.up;
                Assert.IsFalse((bool)verify(root)["passed"]);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void RejectsRoleRebindingAndMissingTargetsAfterCapture()
        {
            var verify = UnityResultChecks.Capture(root,JArray.Parse(
                "[{'role':'panel.main','axis':'x','length':1},{'nodeId':'p0','preserve':true}]"));
            var another = root.GetComponent<UnityShapeModel>().EnumerateSemantics()
                .First(p=>p.Value.ColorRole=="support.pair").Value;
            another.RoleOverride = "panel.main";
            Assert.IsFalse((bool)verify(root)["results"][0]["passed"]);
            Object.DestroyImmediate(panel.gameObject);
            Assert.IsFalse((bool)verify(root)["results"][1]["passed"]);
            Assert.IsFalse((bool)verify(null)["passed"]);
        }

        [TestCase("[]")]
        [TestCase("[null]")]
        [TestCase("[{'nodeId':'p0','preserve':false}]")]
        [TestCase("[{'nodeId':'p0','preserve':1}]")]
        [TestCase("[{'role':'support.pair','preserve':true}]")]
        [TestCase("[{'nodeId':'missing','preserve':true}]")]
        [TestCase("[{'nodeId':'p0','role':'panel.main','preserve':true}]")]
        [TestCase("[{'nodeId':'p0','preserve':true,'tolerance':0.1}]")]
        [TestCase("[{'nodeId':'p0','axis':'X','length':1}]")]
        [TestCase("[{'nodeId':'p0','axis':'y','length':'1'}]")]
        [TestCase("[{'nodeId':'p0','axis':'z','length':1,'tolerance':-1}]")]
        [TestCase("[{'nodeId':'p0','axis':'x','length':1,'unknown':false}]")]
        public void RefusesMalformedOrAmbiguousChecks(string input)
        {
            Assert.Throws<ArgumentException>(() => UnityResultChecks.Capture(root,JArray.Parse(input)));
        }

        [Test]
        public void LimitsNumberOfChecks()
        {
            var checks = new JArray(Enumerable.Range(0,17).Select(i=>new JObject { ["nodeId"]="p0", ["preserve"]=true }));
            Assert.Throws<ArgumentException>(()=>UnityResultChecks.Capture(root,checks));
        }
    }
}
