using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class VisualLoopTests
    {
        private GameObject root;
        private Transform left,right;
        private Object previous;
        private JObject request;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            root=new GameObject("Assembly");
            left=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            right=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            left.SetParent(root.transform,false);
            right.SetParent(root.transform,false);
            left.localPosition=Vector3.left;
            right.localPosition=Vector3.right;
            request=new JObject { ["scope"]="parts",["maxRounds"]=2,["passes"]=1,["maxTrials"]=2,
                ["minIoU"]=1,["reference"]=Capture() };
            left.localScale=new Vector3(0.8f,1,1);
            right.localScale=new Vector3(1,0.8f,1);
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            Object.DestroyImmediate(root);
        }

        private JToken Capture()=>UnityVisualReference.Run(root,new JObject { ["action"]="capture" })["reference"];
        private JObject Preview()=>UnityVisualLoop.Run(root,request);

        [Test]
        public void ReplansFromMeasuredResidualsAndReplaysTwoCorrectionsInOneUndo()
        {
            request["review"]=true;
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            Assert.IsTrue((bool)plan["ready"],(string)plan["reason"]);
            Assert.IsFalse((bool)plan["applied"]);
            Assert.AreEqual(2,(int)plan["acceptedRounds"]);
            Assert.AreEqual("matched",(string)plan["stop"]);
            Assert.AreEqual(1f,(float)plan["after"]["minIoU"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.IsNotEmpty((string)plan["review"]["diffBase64"]);
            var rounds=(JArray)plan["rounds"];
            Assert.AreEqual(2,rounds.Count);
            CollectionAssert.AreEquivalent(new[]{"unity:"+left.GetInstanceID(),"unity:"+right.GetInstanceID()},
                rounds.Select(r=>(string)r["selected"]["focus"]));
            Assert.IsTrue(JToken.DeepEquals(rounds[0]["after"],rounds[1]["before"]));
            Assert.Less((float)rounds[0]["after"]["minIoU"],1);
            foreach (var round in rounds)
            {
                Assert.IsTrue((bool)round["accepted"]);
                Assert.Greater((float)round["gain"],0);
                Assert.IsNull(round["ticket"]);
                foreach (var view in ((JObject)round["before"]["views"]).Properties())
                    Assert.GreaterOrEqual((float)round["after"]["views"][view.Name]["iou"],(float)view.Value["iou"]);
            }
            // Public JSON is a report. Changing it must not modify the approved edits or reference.
            rounds[1]["selected"]["focus"]="invalid";
            request["reference"]["span"]=2;
            plan["changes"][0]["after"]["scale"][0]=8;
            string ticket=(string)plan["ticket"];
            Assert.AreEqual(2,UnityEditPreview.Apply(root,ticket));
            Assert.AreEqual(Vector3.one,left.localScale);
            Assert.AreEqual(Vector3.one,right.localScale);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void HeldOutIsoIsNeverUsedToChooseEdits()
        {
            request["holdout"]="iso";
            var stamp=UnitySelectionStamp.Capture(root);
            var correct=Preview();
            Assert.IsTrue((bool)correct["ready"]);
            Assert.IsTrue((bool)correct["holdout"]["passed"]);
            Assert.IsNull(correct["after"]["views"]["iso"]);
            Assert.AreEqual(1f,(float)correct["holdout"]["after"]["iou"]);
            var distorted=Capture();
            var original=request["reference"]["views"]["iso"].DeepClone();
            request["reference"]["views"]["iso"]=distorted["views"]["iso"];
            var fail=Preview();
            Assert.IsTrue(JToken.DeepEquals(correct["rounds"],fail["rounds"]));
            Assert.IsTrue((bool)fail["metMinimum"]);
            Assert.IsFalse((bool)fail["holdout"]["passed"]);
            Assert.AreEqual("holdout rejected",(string)fail["reason"]);
            Assert.IsNull(fail["ticket"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            request["reference"]["views"]["iso"]=original;
            var plan=Preview();
            plan["holdout"]["after"]["iou"]=0.01f;
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [TestCase("unknown")]
        [TestCase("")]
        [TestCase("front")]
        public void RejectsMissingOrUnderconstrainedHeldOutView(string name)
        {
            ((JObject)request["reference"]["views"]).Remove("top");
            request["holdout"]=name;
            Assert.Throws<ArgumentException>(()=>Preview());
            Assert.AreEqual(0.8f,left.localScale.x);
        }

        [Test]
        public void NoPartialTicketBelowGateAndPreviousUndoStillWorks()
        {
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(root,"Rename assembly");
            root.name="Renamed";
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            var stamp=UnitySelectionStamp.Capture(root);
            request["maxRounds"]=1;
            var plan=Preview();
            Assert.AreEqual(1,(int)plan["acceptedRounds"]);
            Assert.IsTrue((bool)plan["improved"]);
            Assert.IsFalse((bool)plan["metMinimum"]);
            Assert.IsFalse((bool)plan["ready"]);
            Assert.IsNull(plan["ticket"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Undo.PerformUndo();
            Assert.AreEqual("Assembly",root.name);
        }

        [Test]
        public void DivergenceDuringSecondWriteRollsBackFirstCorrection()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            var second=(string)plan["rounds"][1]["selected"]["focus"]=="unity:"+left.GetInstanceID()?left:right;
            var original=second.localScale;
            bool intercepted=false;
            // Simulate an editor constraint reasserting the original scale on the second write.
            UndoPropertyModification[] Constrain(UndoPropertyModification[] modifications)
            {
                if (!intercepted && modifications.Any(m=>m.currentValue.target==second))
                {
                    intercepted=true;
                    second.localScale=original;
                }
                return modifications;
            }
            Undo.postprocessModifications+=Constrain;
            try
            {
                var error=Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
                StringAssert.Contains("shape.loop.verify",error.Message);
            }
            finally { Undo.postprocessModifications-=Constrain; }
            Assert.IsTrue(intercepted);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StaleSecondPartOrColliderInvalidatesEntireSequence(bool collider)
        {
            string ticket=(string)Preview()["ticket"];
            Assert.IsNotEmpty(ticket);
            if (collider) right.gameObject.AddComponent<MeshCollider>();
            else right.localPosition+=Vector3.up;
            var stamp=UnitySelectionStamp.Capture(root);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.AreEqual(0.8f,left.localScale.x);
        }

        [Test]
        public void GeometryOnlyRefitsIndependentParametersAndRestoresMetadataAndColliderOnUndo()
        {
            Object.DestroyImmediate(root);
            var group=new ShapeNode("group","Assembly",ShapeTypes.Group);
            foreach (var id in new[]{"a","b"})
            {
                var node=new ShapeNode(id,id,"lowpoly/frustum");
                node.Parameters["topWidth"]=1;
                node.Transform.Position=new ForgeVector3(id=="a"?-1:1,0,0);
                group.Add(node);
            }
            root=UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Bracket",group)));
            request["reference"]=Capture();
            request["scope"]="geometry";
            string edits="{'edits':[{'nodeId':'a','parameters':{'topWidth':0.8}},"+
                         "{'nodeId':'b','parameters':{'topWidth':0.8}}]}";
            UnityEditPreview.Apply(root,(string)JObject.Parse(UnityGeometryEdit.Run(root,edits))["ticket"]);
            var filter=root.GetComponentInChildren<MeshFilter>();
            var collider=filter.gameObject.AddComponent<MeshCollider>();
            var mesh=filter.sharedMesh;
            collider.sharedMesh=mesh;
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.AreSame(mesh,collider.sharedMesh);
            Assert.IsTrue((bool)plan["ready"],plan.ToString());
            Assert.AreEqual(2,(int)plan["acceptedRounds"]);
            Assert.AreEqual(0,(int)plan["affectedTransforms"]);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            foreach (var id in new[]{"a","b"})
            {
                var item=JObject.Parse(UnityGeometryEdit.Run(root,"{'nodeId':'"+id+"'}"));
                Assert.AreEqual(1,(float)item["geometry"]["parameters"]["topWidth"]);
            }
            Assert.AreNotSame(mesh,filter.sharedMesh);
            Assert.AreSame(filter.sharedMesh,collider.sharedMesh);
            Undo.PerformUndo();
            Assert.AreSame(mesh,collider.sharedMesh);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void NoCandidatesOrPerfectMatchProducesNoTicketAndSupersedesOlderPreview()
        {
            var old=(string)Preview()["ticket"];
            request["scope"]="geometry";
            var plan=Preview();
            Assert.IsNull(plan["ticket"]);
            Assert.AreEqual(0,(int)plan["acceptedRounds"]);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,old));
            request["reference"]=Capture();
            plan=Preview();
            Assert.AreEqual("matched",(string)plan["reason"]);
            Assert.AreEqual(0,(int)plan["evaluations"]);
            Assert.IsNull(plan["ticket"]);
        }

        [TestCase("{'maxRounds':0}")]
        [TestCase("{'maxRounds':7}")]
        [TestCase("{'maxTrials':2.1}")]
        [TestCase("{'passes':7}")]
        [TestCase("{'minIoU':-1}")]
        [TestCase("{'minIoU':1.1}")]
        [TestCase("{'maxRounds':6,'maxTrials':6,'passes':3}")]
        [TestCase("{'action':'apply'}")]
        [TestCase("{'scope':'arbitrary'}")]
        [TestCase("{'review':1}")]
        [TestCase("{'allowPartial':true}")]
        public void RejectsInvalidOptionsBeforeRehearsal(string options)
        {
            request.Merge(JObject.Parse(options));
            var stamp=UnitySelectionStamp.Capture(root);
            Assert.Throws<ArgumentException>(()=>Preview());
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }
    }
}
