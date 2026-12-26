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
    public sealed class SculptTests
    {
        private GameObject root;
        private MeshFilter filter;
        private Mesh mesh;

        [SetUp]
        public void Setup()
        {
            root=new GameObject("disc",typeof(MeshRenderer),typeof(MeshFilter));
            filter=root.GetComponent<MeshFilter>();
            mesh=new Mesh();
            mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up,Vector3.left,Vector3.down};
            mesh.triangles=new[]{0,1,2,0,2,3,0,3,4,0,4,1};
            mesh.colors=Enumerable.Repeat(Color.red,5).ToArray();
            filter.sharedMesh=mesh;
        }

        [TearDown]
        public void Release()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private JObject Run(string strokes)=>UnitySculpt.Run(root,JObject.Parse("{'brushes':["+strokes+"]}"));

        [TestCase("inflate",0.2f)]
        [TestCase("grab",0.03f)]
        public void BrushMovesInteriorKeepsOutlineAndRestoresSource(string kind,float expected)
        {
            string value=kind=="grab"?",'delta':[0,0,0.3]":"";
            var preview=Run("{'kind':'"+kind+"','strength':0.1,'center':[0,0,0],'radius':2,'pinBoundary':true"+value+"}");
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            Assert.AreEqual(expected,filter.sharedMesh.vertices[0].z,1e-5);
            CollectionAssert.AreEqual(mesh.vertices.Skip(1),filter.sharedMesh.vertices.Skip(1));
            CollectionAssert.AreEqual(mesh.colors,filter.sharedMesh.colors);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [TestCase("smooth",0.2f)]
        [TestCase("flatten",0.2f)]
        public void BrushesUseCurrentVertexPositions(string kind,float expected)
        {
            var second=kind=="smooth" ? "{'kind':'smooth','center':[0,0,0.4],'radius':1,'strength':0.5}" :
                "{'kind':'flatten','center':[0,0,0],'normal':[0,0,1],'radius':0.8}";
            var preview=Run("{'kind':'grab','center':[0,0,0],'radius':1,'delta':[0,0,0.4]},"+second);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            Assert.AreEqual(expected,filter.sharedMesh.vertices[0].z,1e-5);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void RejectsFoldedBrushAndClearsOlderTicket()
        {
            var good=Run("{'kind':'inflate','center':[0,0,0],'radius':1}");
            Assert.Throws<ArgumentException>(()=>Run("{'kind':'grab','center':[0,0,0],'radius':2,'pinBoundary':true,'delta':[1.5,0,0]}"));
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)good["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
