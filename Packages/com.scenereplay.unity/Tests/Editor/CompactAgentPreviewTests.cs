using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CompactAgentPreviewTests
    {
        private GameObject root;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            root.name="Chair 座椅";
            var filter=root.GetComponent<MeshFilter>();
            CombineInstance Box(float x,float y,float z,float w,float h,float d) => new()
            {
                mesh=filter.sharedMesh,transform=Matrix4x4.TRS(new Vector3(x,y,z),Quaternion.identity,new Vector3(w,h,d))
            };
            mesh=new Mesh();
            mesh.CombineMeshes(new[] { Box(0,1,0,2,.2f,2), Box(0,1.7f,.9f,2,1.2f,.2f),
                Box(-.8f,.45f,-.8f,.15f,.9f,.15f), Box(.8f,.45f,-.8f,.15f,.9f,.15f),
                Box(-.8f,.45f,.8f,.15f,.9f,.15f), Box(.8f,.45f,.8f,.15f,.9f,.15f) });
            filter.sharedMesh=mesh;
            Selection.activeGameObject=root;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private JObject Preview(bool? compact,bool protect=false,bool strict=false)
        {
            var recipe=JObject.Parse("{'version':1,'instruction':'chair wider 10%',"+
                "'checks':[{'role':'furniture.seat','axis':'x','length':2.2}]}");
            if (protect) ((JArray)recipe["checks"]).Add(JObject.Parse("{'role':'furniture.back','preserve':true}"));
            if (strict) recipe["minSilhouetteIoU"]=1;
            var request=new JObject { ["mode"]="preview",["recipe"]=recipe };
            if (compact.HasValue) request["compact"]=compact.Value;
            return UnityModelAgent.Run(root,request.ToString());
        }

        private JObject ApplyAndUndo(JObject preview,bool compact)
        {
            Assert.IsTrue((bool)preview["accepted"],preview.ToString());
            Assert.IsFalse((bool)preview["applied"]);
            int count=root.scene.rootCount;
            var request=new JObject { ["mode"]="apply",["ticket"]=preview["ticket"] };
            if (compact) request["compact"]=true;
            var result=UnityModelAgent.Run(root,request.ToString());
            try
            {
                Assert.IsTrue((bool)result["applied"]);
                Assert.IsTrue((bool)result["validation"]["passed"]);
                Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request.ToString()));
            }
            finally
            {
                if ((bool)result["applied"]) Undo.PerformUndo();
                Selection.activeGameObject=root;
            }
            Assert.AreEqual(count,root.scene.rootCount);
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
            return result;
        }

        private static void Compare(string stage,JObject full,JObject compact)
        {
            int Bytes(JObject item)=>Encoding.UTF8.GetByteCount(item.ToString(Formatting.None));
            int original=Bytes(full), reduced=Bytes(compact);
            TestContext.WriteLine($"P47 {stage} UTF-8 JSON bytes full={original} compact={reduced}");
            Assert.Less(reduced,original);
            Assert.NotNull(full["analysis"]);
            Assert.IsNull(compact["analysis"]);
            Assert.IsNull(compact["after"]);
            foreach (string key in new[]{"accepted","applied","selected","reason","validation","recipe"})
                Assert.IsTrue(JToken.DeepEquals(full[key],compact[key]),key);
        }

        [Test]
        public void CompactPreviewAndApplyKeepMeasuredChangesAndSingleUseUndo()
        {
            var full=Preview(null);
            var applied=ApplyAndUndo(full,false);
            var compact=Preview(true);
            var committed=ApplyAndUndo(compact,true);
            Compare("preview",full,compact);
            Compare("apply",applied,committed);
            Assert.IsNotNull(applied["after"]);
            Assert.IsNull(applied["changes"]);
            Assert.IsNull(compact["recipe"]["compact"]);
            Assert.IsFalse((bool)compact["truncated"]);
            Assert.IsTrue(JToken.DeepEquals(full["changes"],compact["changes"]));
            Assert.IsTrue(JToken.DeepEquals(compact["changes"],committed["changes"]));
            var seat=committed["changes"].Single(c=>(string)c["after"]["role"]=="furniture.seat");
            Assert.AreEqual(2f,(float)seat["before"]["size"][0],.001f);
            Assert.AreEqual(2.2f,(float)seat["after"]["size"][0],.001f);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CompactRejectionsRetainEvidenceAndIssueNoTicket(bool protect)
        {
            int count=root.scene.rootCount;
            var full=Preview(false,protect,!protect);
            var compact=Preview(true,protect,!protect);
            Compare(protect?"protected":"silhouette",full,compact);
            Assert.IsFalse((bool)compact["accepted"]);
            Assert.IsFalse((bool)compact["applied"]);
            Assert.IsNull(compact["ticket"]);
            Assert.IsTrue(JToken.DeepEquals(full["attempts"],compact["attempts"]));
            if (protect)
            {
                var check=compact["validation"]["results"][1];
                Assert.IsTrue((bool)check["preserve"]);
                Assert.IsFalse((bool)check["passed"]);
                Assert.AreEqual("Protected subtree changed.",(string)check["reason"]);
                Assert.IsNotEmpty((JArray)compact["changes"]);
            }
            else Assert.IsTrue(compact["attempts"].Any(a=>(string)a["reason"]=="silhouette"));
            Assert.AreEqual(count,root.scene.rootCount);
            Assert.AreSame(root,Selection.activeGameObject);
        }

        [Test]
        public void CompactOptionCannotAmendTheEditOrBypassSelectionStamp()
        {
            var request=new JObject { ["mode"]="apply",["ticket"]=Preview(null)["ticket"],["compact"]="true" };
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,request.ToString()));
            request["compact"]=true;
            request["checks"]=new JArray();
            Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request.ToString()));
            request.Remove("checks");
            root.transform.position=Vector3.right;
            StringAssert.Contains("shape.agent.changed",Assert.Throws<InvalidOperationException>(
                ()=>UnityModelAgent.Run(root,request.ToString())).Message);
            root.transform.position=Vector3.zero;
            Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request.ToString()));
        }
    }
}
