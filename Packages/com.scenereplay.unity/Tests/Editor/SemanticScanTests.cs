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
    public sealed class SemanticScanTests
    {
        private GameObject root,copy;
        private Object previous;
        private Mesh mesh;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            root=new GameObject("Unnamed");
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            if (copy!=null) Object.DestroyImmediate(copy);
            Object.DestroyImmediate(root);
            if (mesh!=null) Object.DestroyImmediate(mesh);
        }

        private GameObject Block(Vector3 center,Vector3 size)
        {
            var child=GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.name="Object";
            child.transform.SetParent(root.transform,false);
            child.transform.localPosition=center;
            child.transform.localScale=size;
            return child;
        }

        [Test]
        public void WorldPlacementCannotChangeSupportRolesOrHybridIds()
        {
            Block(new Vector3(-0.5f,0.5f,0),new Vector3(0.1f,1,0.1f));
            Block(new Vector3(0.5f,0.5f,0),new Vector3(0.1f,1,0.1f));
            Block(new Vector3(0,1.05f,0),new Vector3(2,0.1f,1));
            root.transform.SetPositionAndRotation(new Vector3(4,7,3),Quaternion.Euler(80,30,5));
            var report=UnitySemanticScan.Run(root,new JObject());
            var parts=report["parts"];
            Assert.AreEqual("structure.support",(string)parts[0]["role"]);
            Assert.AreEqual("structure.deck",(string)parts[2]["role"]);
            Assert.AreEqual(2,parts[2]["related"].Count());
            Assert.AreEqual(36,(int)report["candidateTriangles"]);
            var mapping=UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            CollectionAssert.AreEqual(mapping["parts"].Select(p=>(string)p["id"]),parts.Select(p=>(string)p["nodeId"]));
        }

        [Test]
        public void MergedSourceRetainsSeparateEvidenceAndAnActionableResidual()
        {
            var a=Block(Vector3.zero,Vector3.one);
            var old=a.GetComponent<MeshFilter>().sharedMesh;
            mesh=Object.Instantiate(old);
            int n=mesh.vertexCount;
            mesh.vertices=mesh.vertices.Concat(new[]{Vector3.right*3,Vector3.right*4,Vector3.right*3+Vector3.up}).ToArray();
            mesh.triangles=mesh.triangles.Concat(new[]{n,n+1,n+2}).ToArray();
            a.GetComponent<MeshFilter>().sharedMesh=mesh;
            var report=UnitySemanticScan.Run(root,new JObject { ["maxParts"]=1 });
            Assert.IsTrue((bool)report["truncated"]);
            Assert.AreEqual(1,(int)report["retainedTriangles"]);
            var part=UnitySemanticScan.Run(root,new JObject { ["focus"]="m1.r1" })["parts"][0];
            Assert.AreEqual("r1",(string)part["region"]);
            Assert.AreEqual("original",(string)part["route"]);
            Assert.AreEqual("m1.raw",(string)part["residualId"]);
            Assert.IsNotEmpty((string)part["reason"]);
            Assert.AreSame(mesh,a.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(previous,Selection.activeObject);
        }

        [Test]
        public void InvalidGeometryIsReportedWithoutHidingOtherParts()
        {
            var a=Block(Vector3.zero,Vector3.one);
            mesh=new Mesh { vertices=new[]{Vector3.zero,Vector3.up,Vector3.right}, triangles=new[]{0,1,1} };
            a.GetComponent<MeshFilter>().sharedMesh=mesh;
            Block(Vector3.right,Vector3.one);
            var result=UnitySemanticScan.Run(root,new JObject());
            Assert.AreEqual(1,result["skipped"].Count());
            Assert.AreEqual("m2.r0",(string)result["parts"][0]["id"]);
            Assert.Throws<ArgumentException>(()=>UnitySemanticScan.Run(root,new JObject { ["focus"]="m2.r93" }));
            Assert.Throws<ArgumentException>(()=>UnitySemanticScan.Run(root,new JObject { ["maxParts"]=0 }));
        }
    }
}
