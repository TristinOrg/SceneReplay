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
    public sealed class LatticeEditTests
    {
        private GameObject root;
        private MeshFilter filter;
        private Mesh mesh;

        [SetUp]
        public void Setup()
        {
            root=new GameObject("fan",typeof(MeshFilter),typeof(MeshRenderer));
            filter=root.GetComponent<MeshFilter>();
            mesh=new Mesh();
            // Duplicated center for a UV seam and a disconnected triangle within the cage.
            var center=new Vector3(.5f,.5f,0);
            mesh.vertices=new[]{center,Vector3.zero,Vector3.right,Vector3.right+Vector3.up,Vector3.up,center,
                new Vector3(.25f,.25f,.75f),new Vector3(.75f,.25f,.75f),new Vector3(.25f,.75f,.75f)};
            mesh.subMeshCount=2;
            mesh.SetTriangles(new[]{0,1,2,0,2,3,5,3,4,5,4,1},0);
            mesh.SetTriangles(new[]{6,7,8},1);
            mesh.uv=Enumerable.Range(0,9).Select(i=>new Vector2(i/9f,.5f)).ToArray();
            mesh.uv2=mesh.uv.Reverse().ToArray();
            mesh.colors32=Enumerable.Range(0,9).Select(i=>new Color32((byte)i,20,40,255)).ToArray();
            mesh.RecalculateNormals();
            filter.sharedMesh=mesh;
        }

        [TearDown]
        public void Release()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private static JObject Center()=>JObject.Parse("{'region':'r0','box':{'min':[0,0,-1],'max':[1,1,1]},"+
            "'controls':[{'at':[0.5,0.5,0.5],'delta':[0,0,0.4]}]}");

        private static JObject Translate(float distance)
        {
            var request=Center();
            request["grid"]=new JArray(2,2,2);
            var controls=new JArray();
            for (int i=0;i<2;i++)
            for (int j=0;j<2;j++)
            for (int k=0;k<2;k++)
                controls.Add(new JObject { ["at"]=new JArray(i,j,k),["delta"]=new JArray(distance,0,0) });
            request["controls"]=controls;
            return request;
        }

        [Test]
        public void InspectPadsFlatAxisAndReturnsRunnableNormalizedNodesWithoutConsumingPendingEdit()
        {
            var plan=UnityLatticeEdit.Run(root,Center());
            var info=UnityLatticeEdit.Run(root,JObject.Parse("{'action':'inspect','region':'r0','grid':[3,4,5]}"));
            Assert.AreEqual(5,(int)info["uniqueVertices"]);
            Assert.AreEqual(60,info["nodes"].Count());
            float pad=Mathf.Sqrt(2)*.5f;
            Assert.AreEqual(-pad,(float)info["recipe"]["box"]["min"][2],1e-6);
            Assert.AreEqual(pad,(float)info["nodes"][59]["position"][2],1e-6);
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Undo.PerformUndo();

            var recipe=(JObject)info["recipe"];
            recipe["controls"]=new JArray(new JObject { ["at"]=info["nodes"][27]["at"],["delta"]=new JArray(0,0,.1f) });
            var replay=UnityLatticeEdit.Run(root,recipe);
            UnityEditPreview.Apply(root,(string)replay["ticket"]);
            // B(1,2)*B(1,3)*B(2,4) at the center of the box.
            Assert.AreEqual(.1f*.5f*.375f*.375f,filter.sharedMesh.vertices[0].z,1e-6);
            Undo.PerformUndo();
        }

        [Test]
        public void CenterControlUsesTensorProductPreservesSeamAttributesAndSupportsExactReplay()
        {
            var collision=root.AddComponent<MeshCollider>();
            collision.sharedMesh=mesh;
            var plan=UnityLatticeEdit.Run(root,Center());
            Assert.AreEqual(2,(int)plan["changes"][0]["movedVertices"]);
            Assert.AreEqual(.05f,(float)plan["changes"][0]["maxDisplacement"],1e-6);
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var copy=filter.sharedMesh;
            var result=copy.vertices;
            Assert.AreNotSame(mesh,copy);
            Assert.AreSame(copy,collision.sharedMesh);
            Assert.AreEqual(.05f,result[0].z,1e-6);
            Assert.AreEqual(result[0],result[5]);
            Assert.AreEqual(0,mesh.vertices[0].z);
            for (int i=1;i<9;i++) if (i!=5) Assert.AreEqual(mesh.vertices[i],result[i]);
            CollectionAssert.AreEqual(mesh.uv,copy.uv);
            CollectionAssert.AreEqual(mesh.uv2,copy.uv2);
            CollectionAssert.AreEqual(mesh.colors32,copy.colors32);
            for (int s=0;s<2;s++) CollectionAssert.AreEqual(mesh.GetTriangles(s),copy.GetTriangles(s));
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(mesh,collision.sharedMesh);
            var next=UnityLatticeEdit.Run(root,(JObject)plan["lattice"]["recipe"]);
            UnityEditPreview.Apply(root,(string)next["ticket"]);
            CollectionAssert.AreEqual(result,filter.sharedMesh.vertices);
            Undo.PerformUndo();
        }

        [TestCase(0f)]
        [TestCase(.2f)]
        public void ConstantControlsTranslateOnlyTheRegionAndFeatherPinsItsBoundary(float feather)
        {
            var request=Translate(.04f);
            request["feather"]=feather;
            var plan=UnityLatticeEdit.Run(root,request);
            Assert.AreEqual(feather==0?1:.7f,(float)plan["lattice"]["minSampledJacobian"],1e-5f);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var vertices=filter.sharedMesh.vertices;
            for (int i=0;i<9;i++)
            {
                bool moved=i<6 && (feather==0 || i==0 || i==5);
                Assert.AreEqual(mesh.vertices[i].x+(moved ? .04f : 0),vertices[i].x,1e-6);
            }
            Undo.PerformUndo();
        }

        [Test]
        public void DetectsInteriorVolumeFoldEvenWhenExistingFacesStayOriented()
        {
            var request=Center();
            request["controls"][0]["delta"]=new JArray(2.5f,0,0);
            var error=Assert.Throws<ArgumentException>(()=>UnityLatticeEdit.Run(root,request));
            StringAssert.Contains("shape.lattice.fold",error.Message);
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void DetectsCrossingOfCageBoundaryEvenForRigidVolumeMotion()
        {
            var request=Translate(.7f);
            request["box"]=JObject.Parse("{'min':[0.2,0.2,-1],'max':[0.8,0.8,1]}");
            var error=Assert.Throws<ArgumentException>(()=>UnityLatticeEdit.Run(root,request));
            StringAssert.Contains("shape.mesh.fold",error.Message);
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void StaleUvOrColliderBlocksApplyAndFailedPreviewInvalidatesOldTicket()
        {
            var plan=UnityLatticeEdit.Run(root,Center());
            mesh.uv2=new Vector2[9];
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            plan=UnityLatticeEdit.Run(root,Center());
            root.AddComponent<MeshCollider>().sharedMesh=mesh;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            plan=UnityLatticeEdit.Run(root,Center());
            var invalid=Center();
            invalid["maxDisplacement"]=.01f;
            Assert.Throws<ArgumentException>(()=>UnityLatticeEdit.Run(root,invalid));
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [TestCase("{'grid':[2,3,6]}")]
        [TestCase("{'grid':[1,3,4]}")]
        [TestCase("{'grid':[3,4]}")]
        [TestCase("{'feather':0.6}")]
        [TestCase("{'region':'r2'}")]
        [TestCase("{'box':{'min':[0,0,1],'max':[1,1,0]}}")]
        [TestCase("{'box':{'min':[5,5,5],'max':[6,6,6]}}")]
        [TestCase("{'action':'apply'}")]
        [TestCase("{'action':'inspect','controls':[]}")]
        [TestCase("{'action':'preview'}")]
        [TestCase("{'controls':[{'at':[0.4,0,0],'delta':[0,0,0.1]}]}")]
        [TestCase("{'controls':[{'at':[0,0,0],'delta':[0,0,5]}]}")]
        [TestCase("{'controls':[{'at':[0,0,0],'delta':[0,0,0]}]}")]
        [TestCase("{'controls':[{'at':[0,0,0],'delta':[0,0,1]},{'at':[0,0,0],'delta':[1,0,0]}]}")]
        [TestCase("{'controls':[{'at':[0,0,0],'offset':[0,0,1]}]}")]
        public void RejectsMalformedUnsafeAndNoOpRequests(string json)
        {
            Assert.Throws<ArgumentException>(()=>UnityLatticeEdit.Run(root,JObject.Parse(json)));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
