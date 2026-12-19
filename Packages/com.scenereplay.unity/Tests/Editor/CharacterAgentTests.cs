using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterAgentTests
    {
        private GameObject root;
        private SkinnedMeshRenderer skin;
        private Mesh mesh;
        private Object[] previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.objects;
            root=new GameObject("Face");
            skin=root.AddComponent<SkinnedMeshRenderer>();
            mesh=new Mesh();
            mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up};
            mesh.triangles=new[]{0,1,2};
            void Shape(string name,Vector3 delta)=>mesh.AddBlendShapeFrame(name,100,
                new[]{Vector3.zero,Vector3.zero,delta},null,null);
            Shape("Smile",0.2f*Vector3.up);
            Shape("Collapsed",Vector3.down);
            Shape("Empty",Vector3.zero);
            skin.sharedMesh=mesh;
            Selection.activeGameObject=root;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.objects=previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private const string Preview="{'mode':'character','action':'preview','edits':[{'kind':'blendShape','name':'Smile','weight':60}]}";
        private JObject Apply(JToken ticket)=>UnityModelAgent.Run(root,
            new JObject { ["mode"]="character",["action"]="apply",["ticket"]=ticket }.ToString());

        [Test]
        public void DefaultAnalyzeIsReadOnlyAndFindsSkinWithoutSkeleton()
        {
            var result=UnityModelAgent.Run(root,"{}");
            Assert.AreEqual("character",(string)result["mode"]);
            Assert.AreEqual(3,((JArray)result["analysis"]["skin"]["skins"][0]["blendShapes"]).Count);
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,Preview.Replace("character","analyze")));
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void PreviewMeasuresBakedVerticesAndTicketIsSingleUse()
        {
            var preview=UnityModelAgent.Run(root,Preview);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
            Assert.AreEqual(1,(int)preview["verification"]["movedVertices"]);
            Assert.AreEqual(0.12f,(float)preview["verification"]["maxDisplacement"],1e-5);
            var result=Apply(preview["ticket"]);
            Assert.IsTrue((bool)result["applied"]);
            Assert.AreEqual(60,skin.GetBlendShapeWeight(0));
            Assert.AreSame(mesh,skin.sharedMesh);
            Assert.Throws<InvalidOperationException>(()=>Apply(preview["ticket"]));
            Undo.PerformUndo();
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void WorldSpaceDisplacementAppliesImportedScaleOnlyOnce()
        {
            var joint=new GameObject("Head").transform;
            joint.SetParent(root.transform,false);
            mesh.bindposes=new[]{Matrix4x4.identity};
            var weight=new BoneWeight { weight0=1 };
            mesh.boneWeights=new[]{weight,weight,weight};
            skin.bones=new[]{joint};
            root.transform.localScale=Vector3.one*10;
            var result=UnityModelAgent.Run(root,Preview);
            Assert.AreEqual(1.2f,(float)result["verification"]["maxDisplacement"],1e-4f);
        }

        [Test]
        public void AChangedMorphRejectsOldTicket()
        {
            var plan=UnityModelAgent.Run(root,Preview);
            skin.SetBlendShapeWeight(0,4);
            Assert.Throws<InvalidOperationException>(()=>Apply(plan["ticket"]));
            Assert.AreEqual(4,skin.GetBlendShapeWeight(0));
        }

        [TestCase("Collapsed","collapse")]
        [TestCase("Empty","noChange")]
        public void DegeneracyAndMissingMotionRollBack(string shape,string code)
        {
            var request=Preview.Replace("preview","edit").Replace("Smile",shape).Replace("60","100");
            var ex=Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request));
            StringAssert.Contains(code,ex.Message);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(mesh.GetBlendShapeIndex(shape)));
        }

        [Test]
        public void ExcessDisplacementRevertsEveryStep()
        {
            var request=JObject.Parse(Preview);
            request["action"]="edit";
            request["maxDisplacement"]=0.01;
            ((JArray)request["edits"]).Add(JObject.Parse("{'kind':'blendShape','name':'Collapsed','weight':5}"));
            var ex=Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request.ToString()));
            StringAssert.Contains("displacement",ex.Message);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
            Assert.AreEqual(0,skin.GetBlendShapeWeight(1));
        }
    }
}
