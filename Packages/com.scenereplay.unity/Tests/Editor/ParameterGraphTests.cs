using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class ParameterGraphTests
    {
        private GameObject root;
        private UnityEngine.Object old;
        private const string Chain = "{'links':[{'from':'b/topWidth','to':'c/topDepth','offset':0.1}," +
            "{'from':'a/topWidth','to':'b/topWidth','scale':0.5}]}";

        [SetUp]
        public void Setup()
        {
            old = Selection.activeObject;
            var group = new ShapeNode("root","Root",ShapeTypes.Group);
            foreach (var id in new[] { "a","b","c" })
            {
                var node = new ShapeNode(id,id,"lowpoly/frustum");
                node.Parameters["topWidth"] = 0.8f;
                group.Add(node);
            }
            root = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Graph",group)));
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject = old;
            UnityEngine.Object.DestroyImmediate(root);
        }

        private float Depth() => (float)JObject.Parse(UnityGeometryEdit.Run(root,"{'nodeId':'c'}"))["geometry"]["parameters"]["topDepth"];
        private void Install() => UnityEditPreview.Apply(root,(string)UnityParameterGraph.Preview(root,Chain)["ticket"]);

        [Test]
        public void VirtualAlternativesOnlyStageWinnerAndRespectWorstView()
        {
            Install();
            var input = JObject.Parse("{'candidates':[[{'nodeId':'a','parameters':{'topWidth':1.8}}]," +
                "[{'nodeId':'a','parameters':{'topWidth':0.9}}]]}");
            var comparison = UnityGeometryEdit.Compare(root,input.ToString());
            Assert.AreEqual(1,(int)comparison["selected"],comparison.ToString());
            Assert.AreEqual(0.5f,Depth(),0.001f);
            UnityEditPreview.Apply(root,(string)comparison["preview"]["ticket"]);
            Assert.AreEqual(0.55f,Depth(),0.001f);
            Undo.PerformUndo();
            input["minSilhouetteIoU"] = 1;
            Assert.IsNull(UnityGeometryEdit.Compare(root,input.ToString())["preview"]);
        }

        [Test]
        public void RepeatInferenceIsReadOnlyUntilReviewedAndDoesNotOverwriteExplicitLinks()
        {
            var model = root.GetComponent<UnityShapeModel>();
            Assert.AreEqual(0,(int)UnityParameterGraph.Infer(root)["proposed"]);
            model.TryGetTransform("b",out var b);
            model.TryGetTransform("c",out var c);
            b.localPosition = Vector3.left*2;
            c.localPosition = Vector3.right*2;
            var result = UnityParameterGraph.Infer(root);
            Assert.AreEqual(2,(int)result["proposed"],result.ToString());
            Assert.AreEqual(0,((JArray)UnityParameterGraph.Read(root)["links"]).Count);
            UnityEditPreview.Apply(root,(string)UnityParameterGraph.Preview(root,result["graph"].ToString())["ticket"]);
            var plan = JObject.Parse(UnityGeometryEdit.Run(root,"{'edits':[{'nodeId':'a','parameters':{'topWidth':1.2}}]}"));
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(1.2f,(float)JObject.Parse(UnityGeometryEdit.Run(root,"{'nodeId':'c'}"))["geometry"]["parameters"]["topWidth"]);
            Assert.AreEqual(0,(int)UnityParameterGraph.Infer(root)["proposed"]);
        }

        [Test]
        public void DiamondGraphEvaluatesSharedTargetsOnceAndUsesBothNewInputs()
        {
            const string graph = "{'links':[{'terms':{'b/topWidth':0.5,'b/topDepth':0.5},'to':'c/topDepth'}," +
                "{'from':'a/topWidth','to':'b/topDepth','scale':0.25},{'from':'a/topWidth','to':'b/topWidth'}]}";
            UnityEditPreview.Apply(root,(string)UnityParameterGraph.Preview(root,graph)["ticket"]);
            Assert.AreEqual(0.5f,Depth(),0.0001f);
            var plan = JObject.Parse(UnityGeometryEdit.Run(root,"{'edits':[{'nodeId':'a','parameters':{'topWidth':1.2}}]}"));
            Assert.AreEqual(3,((JArray)plan["changes"]).Count);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(0.75f,Depth(),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(0.5f,Depth(),0.0001f);
        }

        [Test]
        public void WeightedRuleRejectsCycleHiddenInLastTerm()
        {
            Assert.Throws<ArgumentException>(() => UnityParameterGraph.Preview(root,
                "{'links':[{'terms':{'b/topWidth':0.5,'a/topWidth':0.5},'to':'a/topWidth'}]}"));
        }

        [Test]
        public void OptimizationPropagatesEveryRoundAndUndoesAsOne()
        {
            Install();
            var result = UnityGoalOptimizer.Run(root,
                "{'goals':[{'nodeId':'a','parameter':'topWidth','value':1.1}],'maxStep':0.1,'minSilhouetteIoU':0.5}");
            Assert.IsTrue((bool)result["reached"],result.ToString());
            Assert.AreEqual(3,((JArray)result["attempts"]).Count);
            Assert.AreEqual(0.65f,Depth(),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(0.5f,Depth(),0.0001f);
        }

        [Test]
        public void UnmetBoundedSearchRollsBackAndReducesStep()
        {
            Install();
            var result = UnityGoalOptimizer.Run(root,
                "{'goals':[{'nodeId':'a','parameter':'topWidth','value':1.5}],'passes':2,'minSilhouetteIoU':1}");
            Assert.IsFalse((bool)result["accepted"],result.ToString());
            Assert.Less((float)result["attempts"][1]["step"],(float)result["attempts"][0]["step"]);
            Assert.AreEqual(0.5f,Depth(),0.0001f);
        }

        [Test]
        public void ReverseOrderedGraphPropagatesAndUndoesAtomically()
        {
            Install();
            Assert.AreEqual(0.5f,Depth(),0.0001f);
            var preview = JObject.Parse(UnityGeometryEdit.Run(root,"{'edits':[{'nodeId':'a','parameters':{'topWidth':1.2}}]}"));
            Assert.AreEqual(3,((JArray)preview["changes"]).Count);
            Assert.AreEqual(0.5f,Depth(),0.0001f);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            Assert.AreEqual(0.7f,Depth(),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(0.5f,Depth(),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(0,((JArray)UnityParameterGraph.Read(root)["links"]).Count);
        }

        [Test]
        public void RejectsConflictingDriversCyclesAndInvalidDerivedValues()
        {
            foreach (string link in new[] { "{'from':'c/topDepth','to':'a/topWidth'}",
                "{'from':'a/topWidth','to':'c/topDepth'}", "{'from':'a/topWidth','to':'a/topDepth','scale':-1}" })
            {
                var doc = JObject.Parse(Chain);
                ((JArray)doc["links"]).Add(JObject.Parse(link));
                Assert.Throws<ArgumentException>(() => UnityParameterGraph.Preview(root,doc.ToString()));
            }
            Install();
            Assert.Throws<ArgumentException>(() => UnityGeometryEdit.Run(root,
                "{'edits':[{'nodeId':'b','parameters':{'topWidth':1.2}}]}"));
            Assert.AreEqual(0.5f,Depth(),0.0001f);
        }
    }
}
