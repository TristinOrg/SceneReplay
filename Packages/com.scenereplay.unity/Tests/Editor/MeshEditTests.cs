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
    public sealed class MeshEditTests
    {
        private GameObject root;
        private MeshFilter filter;
        private Mesh mesh;
        private JObject Preview(string steps)=>UnityMeshEdit.Run(root,JObject.Parse("{'steps':["+steps+"]}"));

        [SetUp]
        public void Setup()
        {
            root=new GameObject("panel",typeof(MeshRenderer),typeof(MeshFilter));
            filter=root.GetComponent<MeshFilter>();
            mesh=new Mesh();
            // Two triangles separated by a UV seam and a physically close, disconnected third triangle.
            mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up, Vector3.up,Vector3.right,Vector3.right+Vector3.up,
                Vector3.forward*.01f,Vector3.right+Vector3.forward*.01f,Vector3.up+Vector3.forward*.01f};
            mesh.triangles=new[]{0,1,2,3,4,5,6,7,8};
            mesh.uv=Enumerable.Range(0,9).Select(i=>new Vector2(i,i)).ToArray();
            mesh.RecalculateNormals();
            filter.sharedMesh=mesh;
        }

        [TearDown]
        public void Release()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void SharedIndexCannotCarryBrushIntoADifferentIsland()
        {
            mesh.triangles=new[]{0,1,2,0,7,8};
            Assert.Throws<ArgumentException>(()=>Preview("{'kind':'translate','vertices':[1],'radius':5,'value':[0,0,1]}"));
        }

        [Test]
        public void EmptyRequestAlsoInvalidatesPendingEdit()
        {
            var ticket=Preview("{'kind':'translate','value':[1,0,0]}")["ticket"];
            Assert.Throws<ArgumentException>(()=>UnitySculpt.Run(root,JObject.Parse("{'brushes':[]}")));
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)ticket));
        }

        [Test]
        public void GeodesicFalloffKeepsSeamAndDoesNotLeakToNearbySurface()
        {
            var collision=root.AddComponent<MeshCollider>();
            collision.sharedMesh=mesh;
            var plan=Preview("{'kind':'translate','vertices':[1],'radius':2,'value':[0,0,1]}");
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var copy=filter.sharedMesh;
            Assert.AreSame(copy,collision.sharedMesh);
            Assert.AreEqual(copy.vertices[1],copy.vertices[4]);
            Assert.AreEqual(1,copy.vertices[1].z);
            Assert.AreEqual(.5f,copy.vertices[0].z,1e-5f);
            Assert.AreEqual(mesh.vertices[6],copy.vertices[6]);
            CollectionAssert.AreEqual(mesh.uv,copy.uv);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(mesh,collision.sharedMesh);
        }

        [Test]
        public void BoxThenRigidRotationUseCurrentGeometryAndUndoAsOneEdit()
        {
            var plan=Preview("{'kind':'scale','box':{'min':[0,0,-0.1],'max':[1,1,0]},'value':[2,2,1],'pivot':[0,0,0]},"+
                "{'kind':'rotate','region':'r0','pivot':[0,0,0],'value':[0,180,0]}");
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(-2,filter.sharedMesh.vertices[1].x,1e-5);
            Assert.AreEqual(2,filter.sharedMesh.vertices[2].y,1e-5);
            Assert.AreEqual(1,filter.sharedMesh.vertices[7].x);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void StaleAttributeOrColliderRejectsTicket()
        {
            const string move="{'kind':'translate','value':[1,0,0]}";
            var plan=Preview(move);
            mesh.uv=new Vector2[9];
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            plan=Preview(move);
            root.AddComponent<MeshCollider>().sharedMesh=mesh;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [TestCase("{'kind':'translate','vertices':[2],'value':[0,-2,0]}")]
        [TestCase("{'kind':'translate','region':'r0','vertices':[2],'value':[0,1,0]}")]
        [TestCase("{'kind':'translate','vertices':[90],'value':[0,1,0]}")]
        [TestCase("{'kind':'scale','value':[1,0,1]}")]
        [TestCase("{'kind':'unknown','value':[0,1,0]}")]
        public void RejectsInvalidOrFoldedGeometry(string edit)
        {
            Assert.Throws<ArgumentException>(()=>Preview(edit));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
