using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class VisualPlannerTests
    {
        private GameObject root,a,b;
        private JObject request;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            root=new GameObject("Assembly");
            a=GameObject.CreatePrimitive(PrimitiveType.Cube);
            b=GameObject.CreatePrimitive(PrimitiveType.Cube);
            a.transform.SetParent(root.transform,false);
            b.transform.SetParent(root.transform,false);
            b.transform.localPosition=Vector3.right*2;
            var reference=UnityVisualReference.Run(root,new JObject { ["action"]="capture" })["reference"];
            request=new JObject { ["action"]="start",["reference"]=reference,["maxTrials"]=3 };
            a.transform.localScale=Vector3.one*0.8f;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            Object.DestroyImmediate(root);
        }

        private JObject Continue(JObject plan,string action="step")=>UnityVisualPlanner.Run(root,
            new JObject { ["action"]=action,["job"]=plan["job"] });

        [Test]
        public void RanksLocalDefectAndRestoresOnlyOnePartAfterApproval()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=UnityVisualPlanner.Run(root,request);
            Assert.AreEqual("unity:"+a.transform.GetInstanceID(),(string)plan["queue"][0]["focus"]);
            for (int i=0;i<3 && !(bool)plan["done"];i++) plan=Continue(plan);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Assert.IsTrue((bool)plan["ready"],plan.ToString());
            Assert.Greater((float)plan["after"]["minIoU"],0.94f);
            Assert.Throws<InvalidOperationException>(()=>Continue(plan));
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(Vector3.one,b.transform.localScale);
            Assert.AreEqual(Vector3.right*2,b.transform.localPosition);
            Assert.Greater(a.transform.localScale.x,0.95f);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void RejectsChangedNeighborBetweenSteps()
        {
            var plan=UnityVisualPlanner.Run(root,request);
            b.transform.localPosition+=Vector3.up;
            Assert.Throws<InvalidOperationException>(()=>Continue(plan));
        }

        [Test]
        public void CancellationInvalidatesJobAndDoesNotStage()
        {
            var plan=UnityVisualPlanner.Run(root,request);
            Assert.IsTrue((bool)Continue(plan,"cancel")["canceled"]);
            Assert.Throws<InvalidOperationException>(()=>Continue(plan,"finish"));
            Assert.AreEqual(0.8f,a.transform.localScale.x);
        }

        [Test]
        public void CannotUseTransformsToSatisfyGeometryOnly()
        {
            request["scope"]="geometry";
            var plan=UnityVisualPlanner.Run(root,request);
            Assert.IsTrue((bool)plan["done"]);
            Assert.IsNull(plan["ticket"]);
            Assert.IsEmpty((JArray)plan["queue"]);
        }

        [Test]
        public void EnforcesTrialBudgetAndSkipsPerfectMatches()
        {
            request["maxTrials"]=13;
            Assert.Throws<ArgumentException>(()=>UnityVisualPlanner.Run(root,request));
            request["maxTrials"]=1;
            var plan=UnityVisualPlanner.Run(root,request);
            Assert.AreEqual(1,((JArray)plan["queue"]).Count);
            Assert.IsNull(Continue(plan,"finish")["ticket"]);
            a.transform.localScale=Vector3.one;
            Assert.AreEqual("matched",(string)UnityVisualPlanner.Run(root,request)["reason"]);
        }
    }
}
