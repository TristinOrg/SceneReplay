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
    public sealed class VisualCorrectionTests
    {
        private Object previous;
        private GameObject root;

        [SetUp]
        public void SetUp()=>previous=Selection.activeObject;

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            if (root!=null) Object.DestroyImmediate(root);
        }

        private JObject Request()
        {
            var captured=UnityVisualReference.Run(root,JObject.Parse("{'action':'capture'}"));
            return new JObject { ["action"]="correct",["reference"]=captured["reference"] };
        }

        private float Compare(JObject plan)=> (float)UnityVisualReference.Run(root,new JObject {
            ["action"]="compare",["reference"]=plan["reference"] })["score"];

        [Test]
        public void MatchScaleAndTranslationAcrossFourViewsAndUndoInOneStep()
        {
            root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var request=Request();
            request["review"]=true;
            root.transform.localScale=new Vector3(0.75f,1.15f,1);
            root.transform.position=Vector3.right*0.12f;
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=UnityVisualCorrection.Run(root,request);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.Greater((float)plan["gain"],0.15f);
            Assert.Greater((float)plan["after"]["minIoU"],0.94f);
            Assert.LessOrEqual((int)plan["evaluations"],61);
            Assert.IsNotEmpty((string)plan["review"]["diffBase64"]);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual((float)plan["after"]["score"],Compare(request),0.002f);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void AChangedNeighborInvalidatesPartCorrection()
        {
            root=new GameObject("Assembly");
            var a=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var b=GameObject.CreatePrimitive(PrimitiveType.Cube);
            a.transform.SetParent(root.transform,false);
            b.transform.SetParent(root.transform,false);
            b.transform.localPosition=Vector3.right*2;
            var request=Request();
            request["focus"]="unity:"+a.transform.GetInstanceID();
            a.transform.localScale=Vector3.one*0.8f;
            var plan=UnityVisualCorrection.Run(root,request);
            Assert.IsNotNull(plan["ticket"],plan["reason"]?.ToString());
            b.transform.localPosition+=Vector3.up;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(0.8f,a.transform.localScale.x);
        }

        [Test]
        public void AlreadyMatchedAndUnattainableTargetsNeverStage()
        {
            root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var request=Request();
            Assert.IsNull(UnityVisualCorrection.Run(root,request)["ticket"]);
            root.transform.localScale=new Vector3(0.2f,1,1);
            request["minIoU"]=0.98f;
            var plan=UnityVisualCorrection.Run(root,request);
            Assert.IsTrue((bool)plan["improved"]);
            Assert.IsNull(plan["ticket"]);
            Assert.AreEqual(0.2f,root.transform.localScale.x);
            request["passes"]=9;
            Assert.Throws<ArgumentException>(()=>UnityVisualCorrection.Run(root,request));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AutoLatheOrLocalMeridianCanRecoverAReference(bool allRings)
        {
            var part=new ShapeNode("vase","Vase","lowpoly/lathe-profile");
            part.Profile.Add(new(0.5f,0)); part.Profile.Add(new(0.625f,0.5f)); part.Profile.Add(new(0.5f,1));
            root=UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Vase",part)));
            var request=Request();
            request["focus"]="vase";
            var coordinates=new JObject { ["/profile/1/x"]=0.5f };
            if (allRings)
            {
                coordinates["/profile/0/x"]=0.4f;
                coordinates["/profile/2/x"]=0.4f;
            }
            else request["coordinates"]=new JArray("/profile/1/x");
            var edit=new JObject { ["nodeId"]="vase",["coordinates"]=coordinates };
            var edits=new JObject { ["edits"]=new JArray(edit) };
            UnityEditPreview.Apply(root,(string)JObject.Parse(UnityGeometryEdit.Run(root,edits.ToString()))["ticket"]);
            var plan=UnityVisualCorrection.Run(root,request);
            Assert.AreEqual("geometry",(string)plan["strategy"]);
            Assert.IsTrue((bool)plan["ready"],plan["reason"]?.ToString());
            Assert.AreEqual(1,(float)plan["after"]["minIoU"],0.001f);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var profile=JObject.Parse(UnityGeometryEdit.Run(root,"{'nodeId':'vase'}"))["geometry"]["profile"];
            Assert.AreEqual(0.625f,(float)profile[1]["x"],0.0001f);
            Assert.AreEqual(0.5f,(float)profile[0]["x"],0.0001f);
            Assert.AreEqual(1,(float)profile[2]["y"],0.0001f);
            Undo.PerformUndo();
        }

        [Test]
        public void FitProceduralParameterWithoutCompensatingWithTransforms()
        {
            var part=new ShapeNode("body","Body","lowpoly/frustum");
            part.Parameters["topWidth"]=1;
            root=UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Target",part)));
            var request=Request();
            request["focus"]="body";
            request["coordinates"]=new JArray("/parameters/topWidth");
            string edit="{'edits':[{'nodeId':'body','parameters':{'topWidth':0.8}}]}";
            UnityEditPreview.Apply(root,(string)JObject.Parse(UnityGeometryEdit.Run(root,edit))["ticket"]);
            float Read()=>(float)JObject.Parse(UnityGeometryEdit.Run(root,
                "{'nodeId':'body'}"))["geometry"]["parameters"]["topWidth"];
            var pose=root.transform.localToWorldMatrix;
            var plan=UnityVisualCorrection.Run(root,request);
            Assert.AreEqual("geometry",(string)plan["strategy"]);
            Assert.AreEqual(0.8f,Read());
            Assert.AreEqual(1,(float)plan["after"]["minIoU"],0.001);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(1,Read(),1e-5f);
            Assert.AreEqual(pose,root.transform.localToWorldMatrix);
            Undo.PerformUndo();
            Assert.AreEqual(0.8f,Read());
        }
    }
}
