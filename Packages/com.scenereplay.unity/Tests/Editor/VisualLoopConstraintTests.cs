using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class VisualLoopConstraintTests
    {
        private GameObject root;
        private Transform left,right;
        private JObject request;

        [SetUp]
        public void Begin()
        {
            root=new GameObject("Assembly");
            Transform Add(float x)
            {
                var t=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
                t.SetParent(root.transform,false);
                t.localPosition=x*Vector3.right;
                return t;
            }
            left=Add(-1);
            right=Add(1);
            root.AddComponent<UnityShapeModel>().BindNative(new Dictionary<Transform,string>{
                [root.transform]="machine",[left]="a",[right]="b"
            });
            var target=UnityVisualReference.Run(root,new JObject { ["action"]="capture" });
            request=new JObject { ["mode"]="visualLoop",["scope"]="parts",["holdout"]="iso",
                ["maxRounds"]=2,["passes"]=1,["maxTrials"]=2,["minIoU"]=1,["reference"]=target["reference"],
                ["checks"]=JArray.Parse("[{'nodeId':'a','axis':'x','length':1},{'nodeId':'b','preserve':true}]") };
            left.localScale=new Vector3(0.8f,1,1);
        }

        [TearDown] public void End()=>Object.DestroyImmediate(root);
        private JObject Preview()=>UnityModelAgent.Run(root,request.ToString());

        [Test]
        public void IndependentViewAndMeasurementsMustBothPassAndReplayExactly()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            Assert.True((bool)plan["ready"],(string)plan["reason"]);
            Assert.True((bool)plan["validation"]["passed"]);
            Assert.True((bool)plan["holdout"]["passed"]);
            Assert.IsNull(plan["after"]["views"]["iso"]);
            Assert.AreEqual(0f,(float)plan["residual"]["worstViewError"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            plan["validation"]["results"][0]["actual"]=33;
            plan["rounds"][0]["validation"]["passed"]=false;
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(Vector3.one,left.localScale);
            Assert.AreEqual(Vector3.one,right.localScale);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void PerfectSilhouetteCannotOverrideWorldLengthOrProtection()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            request["checks"][0]["length"]=1.5;
            request["checks"][1]["nodeId"]="a";
            var plan=Preview();
            Assert.True((bool)plan["holdout"]["passed"]);
            Assert.False((bool)plan["ready"]);
            Assert.IsNull(plan["ticket"]);
            Assert.AreEqual("geometry checks failed",(string)plan["reason"]);
            Assert.AreEqual(2,(int)plan["residual"]["failedChecks"]);
            var rows=plan["validation"]["results"];
            Assert.AreEqual(0.5f,(float)rows[0]["error"],1e-5f);
            Assert.AreEqual("Protected subtree changed.",(string)rows[1]["reason"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void RetainsOnlyTheBestLegalPrefixWhenLaterCorrectionTouchesProtectedGeometry()
        {
            right.localScale=new Vector3(1,0.8f,1);
            var stamp=UnitySelectionStamp.Capture(root);
            request.Remove("checks");
            request["maxRounds"]=1;
            var first=Preview();
            Assert.IsNull(first["ticket"]);
            Assert.Greater((float)first["residual"]["minIoUShortfall"],0);
            string focus=(string)first["rounds"][0]["selected"]["focus"];
            request["checks"]=new JArray(new JObject { ["nodeId"]=focus=="a"?"b":"a",["preserve"]=true });
            request["minIoU"]=0.5f;
            request["maxRounds"]=2;
            var plan=Preview();
            Assert.True((bool)plan["ready"],(string)plan["reason"]);
            Assert.AreEqual(1,(int)plan["acceptedRounds"]);
            Assert.False((bool)plan["rounds"][1]["validation"]["passed"]);
            Assert.False((bool)plan["rounds"][1]["accepted"]);
            Assert.True(JToken.DeepEquals(first["after"],plan["after"]));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(focus=="a"?1f:0.8f,left.localScale.x);
            Assert.AreEqual(focus=="b"?1f:0.8f,right.localScale.y);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void RealWriteDivergenceInvalidatesThePreviewEvenWithinLengthTolerance()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var plan=Preview();
            bool changed=false;
            UndoPropertyModification[] Interfere(UndoPropertyModification[] entries)
            {
                if (!changed && entries.Any(e=>e.currentValue.target==left))
                {
                    changed=true;
                    left.localScale+=Vector3.right*0.00005f;
                }
                return entries;
            }
            Undo.postprocessModifications+=Interfere;
            try
            {
                var error=Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
                StringAssert.Contains("shape.loop.checks",error.Message);
            }
            finally { Undo.postprocessModifications-=Interfere; }
            Assert.True(changed);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void EmptyChecksAreInvalidAndNoVisualProgressCannotGrantApproval()
        {
            request["checks"]=new JArray();
            Assert.Throws<ArgumentException>(()=>Preview());
            request["checks"]=JArray.Parse("[{'nodeId':'b','preserve':true}]");
            request["scope"]="geometry";
            var plan=Preview();
            Assert.IsNull(plan["ticket"]);
            Assert.True((bool)plan["validation"]["passed"]);
            Assert.Greater((float)plan["residual"]["worstViewError"],0f);
            Assert.AreEqual(0.8f,left.localScale.x);
        }
    }
}
