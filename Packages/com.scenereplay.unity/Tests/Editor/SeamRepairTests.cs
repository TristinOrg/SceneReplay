using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SeamRepairTests
    {
        private GameObject root,anchor;
        private MeshFilter panel;
        private Mesh original;
        private Object previous;

        private JObject Request => new()
        {
            ["anchor"]="unity:"+anchor.transform.GetInstanceID(),
            ["moving"]="unity:"+panel.transform.GetInstanceID(),
            ["maxGap"]=0.01f
        };

        [SetUp]
        public void Setup()
        {
            previous=Selection.activeObject;
            root=new GameObject("Assembly");
            anchor=GameObject.CreatePrimitive(PrimitiveType.Cube);
            anchor.transform.SetParent(root.transform);
            panel=new GameObject("Panel",typeof(MeshFilter),typeof(MeshRenderer)).GetComponent<MeshFilter>();
            panel.transform.SetParent(root.transform);
            var a=new Vector3(0.503f,-0.5f,0.5f);
            var b=new Vector3(0.508f,0.5f,0.5f);
            var c=new Vector3(1.4f,-0.5f,0.5f);
            var d=new Vector3(1.4f,0.5f,0.5f);
            original=new Mesh
            {
                vertices=new[] {a,c,b,b,c,d},
                triangles=new[] {0,1,2,3,4,5},
                normals=Enumerable.Repeat(new Vector3(0.1f,0,1).normalized,6).ToArray(),
                uv=new[] {Vector2.zero,Vector2.right,Vector2.up,Vector2.zero,Vector2.left,Vector2.up}
            };
            panel.sharedMesh=original;
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject=previous;
            if (panel.sharedMesh!=original) Object.DestroyImmediate(panel.sharedMesh);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(original);
        }

        [Test]
        public void SharedSeamCopiesStitchUnderRotationWithoutMovingFarVertices()
        {
            root.transform.rotation=Quaternion.Euler(13,24,35);
            root.transform.localScale=new Vector3(0.8f,1.3f,0.75f);
            var collider=panel.gameObject.AddComponent<MeshCollider>();
            collider.sharedMesh=original;
            var request=Request;
            request["smoothNormals"]=true;
            var preview=UnitySeamRepair.Preview(root,request.ToString());
            Assert.AreSame(original,panel.sharedMesh);
            Assert.AreEqual(1,(int)preview["changes"][0]["matchedEdges"]);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var stitched=panel.sharedMesh;
            Assert.AreNotSame(original,stitched);
            Assert.AreSame(stitched,collider.sharedMesh);
            Assert.AreEqual(0.503f,original.vertices[0].x);
            foreach (int i in new[]{0,2,3})
            {
                Assert.AreEqual(0.5f,stitched.vertices[i].x,0.00001f);
                Assert.Less((stitched.normals[i]-Vector3.forward).magnitude,0.00001f);
            }
            foreach (int i in new[]{1,4,5}) Assert.AreEqual(original.vertices[i],stitched.vertices[i]);
            CollectionAssert.AreEqual(original.triangles,stitched.triangles);
            CollectionAssert.AreEqual(original.uv,stitched.uv);
            Undo.PerformUndo();
            Assert.AreSame(original,collider.sharedMesh);
            Assert.AreSame(original,panel.sharedMesh);
        }

        [Test]
        public void StitchesHybridResidualToReconstructedCubeAndPreservesSource()
        {
            var report=UnityHybridRecovery.Create(root);
            var hybrid=Selection.activeGameObject;
            try
            {
                var request=new JObject { ["anchor"]=report["parts"].Single(p=>(string)p["mode"]=="parametric")["id"],
                    ["moving"]=report["parts"].Single(p=>(string)p["mode"]=="original")["target"] };
                var preview=UnitySeamRepair.Preview(hybrid,request.ToString());
                UnityEditPreview.Apply(hybrid,(string)preview["ticket"]);
                var model=hybrid.GetComponent<UnityShapeModel>();
                Assert.IsTrue(model.TryGetTransform((string)request["moving"],out var moving));
                Assert.AreEqual(0.5f,moving.GetComponent<MeshFilter>().sharedMesh.vertices[0].x,0.00001f);
                Assert.AreSame(original,panel.sharedMesh);
                Assert.AreEqual(0.503f,original.vertices[0].x);
                Undo.PerformUndo();
            }
            finally { if (hybrid!=null && hybrid!=root) Object.DestroyImmediate(hybrid); }
        }

        [Test]
        public void RejectsStaleAnchorAndUnmatchedTolerance()
        {
            var small=Request;
            small["maxGap"]=0.001f;
            Assert.Throws<ArgumentException>(()=>UnitySeamRepair.Preview(root,small.ToString()));
            var preview=UnitySeamRepair.Preview(root,Request.ToString());
            anchor.transform.Translate(Vector3.up);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)preview["ticket"]));
            Assert.AreSame(original,panel.sharedMesh);
        }

        [Test]
        public void RejectsBoundarySnapThatWouldReverseFaceOrientation()
        {
            original.Clear();
            original.vertices=new[] {new Vector3(0.504f,-0.5f,0.5f),new Vector3(0.508f,0.5f,0.5f),
                new Vector3(0.502f,0,0.5f)};
            original.triangles=new[]{0,1,2};
            Assert.Throws<ArgumentException>(()=>UnitySeamRepair.Preview(root,Request.ToString()));
            Assert.AreSame(original,panel.sharedMesh);
        }
    }
}
