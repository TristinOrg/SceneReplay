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

        [TestCase(0f,2)]
        [TestCase(0.05f,0)]
        public void CoincidentCapsGenerateScaledEquationsAndRejectMisalignment(float offset,int expected)
        {
            var group = new ShapeNode("stack","Stack",ShapeTypes.Group);
            var lower = new ShapeNode("base","Base","lowpoly/frustum");
            lower.Parameters["topWidth"]=0.4f;
            lower.Parameters["topDepth"]=0.7f;
            lower.Transform.Scale=new ForgeVector3(2,1,1);
            var upper = new ShapeNode("tip","Tip","lowpoly/frustum");
            upper.Transform.Position=new ForgeVector3(offset,1,0);
            upper.Transform.EulerAngles=new ForgeVector3(0,90,0);
            upper.Parameters["bottomDepth"]=0.8f;
            upper.Parameters["bottomWidth"]=0.7f;
            group.Add(lower); group.Add(upper);
            var stack=UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Stack",group)));
            try
            {
                var inferred=UnityParameterGraph.Infer(stack);
                Assert.AreEqual(expected,(int)inferred["proposed"],inferred.ToString());
                Assert.AreEqual(3,((JArray)inferred["constraints"]).Count);
                Assert.AreEqual(0.5f,(float)inferred["constraints"][1]["terms"]["tip/size.y"]);
                if (expected==0) return;
                var preview=UnityParameterGraph.Preview(stack,inferred["graph"].ToString());
                UnityEditPreview.Apply(stack,(string)preview["ticket"]);
                var edit=JObject.Parse(UnityGeometryEdit.Run(stack,"{'edits':[{'nodeId':'base','parameters':{'topWidth':0.6}}]}"));
                UnityEditPreview.Apply(stack,(string)edit["ticket"]);
                float DepthNow() => (float)JObject.Parse(UnityGeometryEdit.Run(stack,"{'nodeId':'tip'}"))["geometry"]["parameters"]["bottomDepth"];
                Assert.AreEqual(1.2f,DepthNow(),0.0001f);
                Undo.PerformUndo();
                Assert.AreEqual(0.8f,DepthNow(),0.0001f);
            }
            finally { UnityEngine.Object.DestroyImmediate(stack); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CrossHierarchyRingLinksRespectWorldFramesAndUndo(bool mismatch)
        {
            var group=new ShapeNode("rack","Rack",ShapeTypes.Group);
            foreach (var id in new[] { "left","right" })
            {
                var parent=new ShapeNode(id,id,ShapeTypes.Group);
                var shell=new ShapeNode(id+".cup","Cup","lowpoly/lathe-profile");
                shell.Profile.Add(new(0.5f,0)); shell.Profile.Add(new(0.4f,0.5f)); shell.Profile.Add(new(0.55f,1));
                if (id=="right")
                {
                    parent.Transform.Position=new ForgeVector3(2,0,0);
                    parent.Transform.Scale=new ForgeVector3(2,2,2);
                    if (!mismatch) shell.Transform.Scale=new ForgeVector3(0.5f,0.5f,0.5f);
                }
                parent.Add(shell);
                group.Add(parent);
            }
            var rack=UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Rack",group)));
            try
            {
                var inferred=UnityParameterGraph.Infer(rack);
                Assert.AreEqual(mismatch?0:3,(int)inferred["proposed"],inferred.ToString());
                if (mismatch) return;
                Assert.IsTrue((bool)inferred["evidence"][0]["crossHierarchy"]);
                var result=UnitySemanticModeling.Run(rack,"auto link then set #left.cup:/profile/1/x to 0.45");
                Assert.IsTrue((bool)result["accepted"],result.ToString());
                float Radius()=> (float)JObject.Parse(UnityGeometryEdit.Run(rack,"{'nodeId':'right.cup'}"))["geometry"]["profile"][1]["x"];
                Assert.AreEqual(0.45f,Radius(),0.0001f);
                Assert.Throws<ArgumentException>(()=>UnityGeometryEdit.Run(rack,
                    "{'edits':[{'nodeId':'right.cup','coordinates':{'/profile/1/x':0.7}}]}"));
                Assert.Throws<ArgumentException>(()=>UnityGeometryEdit.Run(rack,
                    "{'edits':[{'nodeId':'left.cup','profile':[]}]}"));
                Undo.PerformUndo();
                Assert.AreEqual(0.4f,Radius(),0.0001f);
                Assert.AreEqual(0,((JArray)UnityParameterGraph.Read(rack)["links"]).Count);
            }
            finally { UnityEngine.Object.DestroyImmediate(rack); }
        }

        [Test]
        public void AutoLinkPlanIsReadOnlyAndUndoRestoresBothGeometryAndGraph()
        {
            var model=root.GetComponent<UnityShapeModel>();
            model.TryGetTransform("b",out var b);
            model.TryGetTransform("c",out var c);
            b.localPosition=Vector3.left*2;
            c.localPosition=Vector3.right*2;
            const string text="自动关联，然后将#a的topWidth设为0.9";
            var plan=UnitySemanticModeling.Plan(root,text);
            Assert.AreEqual(2,((JArray)plan["evidence"]).Count);
            int Links() => ((JArray)UnityParameterGraph.Read(root)["links"]).Count;
            float Width() => (float)JObject.Parse(UnityGeometryEdit.Run(root,"{'nodeId':'c'}"))["geometry"]["parameters"]["topWidth"];
            Assert.AreEqual(0,Links());
            Assert.Throws<ArgumentException>(()=>UnitySemanticModeling.Run(root,text+"，将#c的topWidth设为0.6"));
            Assert.AreEqual(0,Links());
            Assert.AreEqual(0.8f,Width());
            var result=UnitySemanticModeling.Run(root,text);
            Assert.IsTrue((bool)result["accepted"],result.ToString());
            Assert.AreEqual(2,Links());
            Assert.AreEqual(0.9f,Width());
            Undo.PerformUndo();
            Assert.AreEqual(0,Links());
            Assert.AreEqual(0.8f,Width());
        }

        [Test]
        public void NaturalParameterEditsFollowGraphAndRollbackConflictingCommands()
        {
            var model=root.GetComponent<UnityShapeModel>();
            model.TryGetTransform("b",out var b);
            model.TryGetTransform("c",out var c);
            b.localPosition=Vector3.left*2;
            c.localPosition=Vector3.right*2;
            Install();
            Assert.Throws<ArgumentException>(()=>UnitySemanticModeling.Run(root,
                "set #a:topWidth to 0.9 then set #b:topWidth to 0.5"));
            Assert.AreEqual(0.5f,Depth(),0.0001f);
            var result=UnitySemanticModeling.Run(root,"将#a的topWidth设为0.9");
            Assert.IsTrue((bool)result["accepted"],result.ToString());
            Assert.AreEqual(0.55f,Depth(),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(0.5f,Depth(),0.0001f);
        }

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
