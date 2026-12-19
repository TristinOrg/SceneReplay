using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class RepeatPartsTests
    {
        private GameObject root;
        private Object previous;

        [SetUp]
        public void Setup()=>previous=Selection.activeObject;

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject=previous;
            if (root!=null) Object.DestroyImmediate(root);
        }

        private void Build(bool circle)
        {
            var group=new ShapeNode("rack","Parts",ShapeTypes.Group);
            for (int i=0;i<6;i++)
            {
                var node=new ShapeNode("p"+i,"Bolt","lowpoly/frustum");
                node.Parameters["topWidth"]=0.8f;
                float a=i*60*Mathf.Deg2Rad;
                node.Transform.Position=circle ? new ForgeVector3(3*Mathf.Cos(a),0,-3*Mathf.Sin(a)) :
                    new ForgeVector3(i*2,0,0);
                if (circle) node.Transform.EulerAngles=new ForgeVector3(0,i*60,0);
                group.Add(node);
            }
            root=UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Array",group)));
            root.transform.rotation=Quaternion.Euler(15,24,33);
            root.transform.position=new Vector3(5,2,-7);
        }

        [TestCase(false,"linear")]
        [TestCase(true,"circular")]
        public void ArrayRecognizedAndAllMembersFollowDriver(bool circle,string kind)
        {
            Build(circle);
            var report=UnityRepeatParts.Inspect(root);
            Assert.AreEqual(5,(int)report["proposed"],report.ToString());
            Assert.AreEqual(kind,(string)report["groups"][0]["kind"]);
            Assert.AreEqual(6,report["groups"][0]["members"].Count());
            Assert.AreEqual(circle?3f:2f,(float)report["groups"][0][circle?"radius":"spacing"],0.0001f);
            Assert.AreEqual(0,UnityParameterGraph.Read(root)["links"].Count());
            var preview=UnityParameterGraph.Preview(root,report["graph"].ToString());
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var repeated=UnityRepeatParts.Inspect(root);
            Assert.AreEqual(0,(int)repeated["proposed"]);
            Assert.AreEqual(5,repeated["graph"]["links"].Count());
            var edit=JObject.Parse(UnityGeometryEdit.Run(root,"{'edits':[{'nodeId':'p0','parameters':{'topWidth':1.1}}]}"));
            Assert.AreEqual(6,edit["changes"].Count());
            UnityEditPreview.Apply(root,(string)edit["ticket"]);
            float Width()=> (float)JObject.Parse(UnityGeometryEdit.Run(root,"{'nodeId':'p5'}"))["geometry"]["parameters"]["topWidth"];
            Assert.AreEqual(1.1f,Width(),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(0.8f,Width(),0.0001f);
        }

        [TestCase("misaligned")]
        [TestCase("orientation")]
        [TestCase("reflection")]
        [TestCase("duplicate")]
        public void IrregularOrAmbiguousPlacementsDoNotLink(string mismatch)
        {
            Build(true);
            var model=root.GetComponent<UnityShapeModel>();
            model.TryGetTransform("p3",out var member);
            if (mismatch=="misaligned") member.localPosition+=Vector3.right*0.02f;
            if (mismatch=="orientation") member.localRotation=Quaternion.Euler(0,133,0);
            if (mismatch=="reflection") member.localScale=new Vector3(-1,1,1);
            if (mismatch=="duplicate")
            {
                model.TryGetTransform("p2",out var sibling);
                member.localPosition=sibling.localPosition;
            }
            Assert.AreEqual(0,UnityRepeatParts.Inspect(root)["groups"].Count());
        }

        [Test]
        public void NativeInstancesAreReportedWithoutInventingParameters()
        {
            root=new GameObject("Assembly");
            for (int i=0;i<4;i++)
            {
                var part=GameObject.CreatePrimitive(PrimitiveType.Cylinder).transform;
                part.SetParent(root.transform);
                part.position=Vector3.forward*i;
            }
            var result=UnityRepeatParts.Inspect(root);
            Assert.AreEqual("linear",(string)result["groups"][0]["kind"]);
            Assert.AreEqual(0,(int)result["proposed"]);
        }
    }
}
