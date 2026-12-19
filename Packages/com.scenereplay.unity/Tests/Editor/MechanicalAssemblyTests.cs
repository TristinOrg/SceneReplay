using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class MechanicalAssemblyTests
    {
        private GameObject root;
        private readonly List<Mesh> meshes=new();

        [SetUp]
        public void Setup()
        {
            root=new GameObject("Bearing assembly");
            root.transform.SetPositionAndRotation(new Vector3(2,3,-1),Quaternion.Euler(12,17,23));
        }

        [TearDown]
        public void Cleanup()
        {
            Object.DestroyImmediate(root);
            foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
            meshes.Clear();
        }

        // The geometry has its own axis inside a rotated assembly. Topology is
        // split at every triangle to simulate per-face import attributes.
        private Transform Turned(float radius,float bore,float half)
        {
            var part=new GameObject("Part",typeof(MeshFilter),typeof(MeshRenderer));
            part.transform.SetParent(root.transform,false);
            var vertices=new List<Vector3>();
            var rotation=Quaternion.Euler(-15,36,13);
            Vector3 Point(int i,float r,float z)
            {
                float angle=(i%16)*Mathf.PI/8;
                return rotation*new Vector3(r*Mathf.Cos(angle),r*Mathf.Sin(angle),z);
            }
            void Face(Vector3 a,Vector3 b,Vector3 c) { vertices.Add(a); vertices.Add(b); vertices.Add(c); }
            for (int i=0;i<16;i++)
            {
                var a=Point(i,radius,-half); var b=Point(i+1,radius,-half);
                var c=Point(i,radius,half); var d=Point(i+1,radius,half);
                var p=Point(i,bore,-half); var q=Point(i+1,bore,-half);
                var r=Point(i,bore,half); var s=Point(i+1,bore,half);
                Face(a,b,d); Face(a,d,c);
                Face(a,p,b); Face(c,d,r);
                if (bore==0) continue;
                Face(p,q,b); Face(r,d,s);
                Face(p,s,q); Face(p,r,s);
            }
            var mesh=new Mesh { vertices=vertices.ToArray(), triangles=Enumerable.Range(0,vertices.Count).ToArray() };
            meshes.Add(mesh);
            part.GetComponent<MeshFilter>().sharedMesh=mesh;
            return part.transform;
        }

        [TestCase("slider")]
        [TestCase("hinge")]
        public void MeasuredBoreProducesBoundedPreviewWithUndo(string kind)
        {
            var reference=Turned(1,0.53f,0.5f);
            var shaft=Turned(0.5f,0,1);
            var initial=shaft.localToWorldMatrix;
            var report=UnityMechanicalAssembly.Inspect(root);
            Assert.AreEqual(1,report["constraints"].Count(),report.ToString());
            var pair=report["constraints"][0];
            Assert.AreEqual("unity:"+reference.GetInstanceID(),(string)pair["reference"]);
            Assert.AreEqual(0.53f*Mathf.Cos(Mathf.PI/16)-0.5f,(float)pair["clearance"],0.0001f);
            Assert.AreEqual(1,(float)pair["overlap"],0.0001f);
            var joint=pair["joints"].Single(j=>(string)j["kind"]==kind);
            var preview=UnityJointMotion.Preview(root,joint.ToString());
            Assert.AreEqual(initial,shaft.localToWorldMatrix);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            Assert.AreNotEqual(initial,shaft.localToWorldMatrix);
            Undo.PerformUndo();
            Assert.Less(shaft.localPosition.magnitude,0.00001f);
            Assert.Less(Quaternion.Angle(Quaternion.identity,shaft.localRotation),0.001f);
        }

        [TestCase("facetedInterference")]
        [TestCase("solid")]
        [TestCase("eccentric")]
        [TestCase("tilted")]
        [TestCase("loose")]
        public void RejectsAmbiguousOrInterferingMates(string mismatch)
        {
            float bore=mismatch switch { "facetedInterference"=>0.504f, "solid"=>0f, "loose"=>0.8f, _=>0.53f };
            Turned(1,bore,0.5f);
            var shaft=Turned(0.5f,0,1);
            if (mismatch=="eccentric") shaft.localPosition=Vector3.right*0.01f;
            if (mismatch=="tilted") shaft.localRotation=Quaternion.Euler(5,0,0);
            Assert.AreEqual(0,UnityMechanicalAssembly.Inspect(root)["constraints"].Count());
        }

        [Test]
        public void EndFaceMatchDoesNotClaimSlidingFreedom()
        {
            Turned(0.5f,0,0.5f);
            var other=Turned(0.5f,0,0.5f);
            other.localPosition=Quaternion.Euler(-15,36,13)*Vector3.forward;
            var report=UnityMechanicalAssembly.Inspect(root);
            Assert.AreEqual(1,report["constraints"].Count(),report.ToString());
            Assert.AreEqual("hinge",(string)report["constraints"][0]["joints"].Single()["kind"]);
        }
    }
}
