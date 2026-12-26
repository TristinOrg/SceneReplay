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
    public sealed class MeshCleanupTests
    {
        private GameObject root;
        private Mesh mesh;
        private MeshFilter filter;
        private readonly int[] fan={0,1,2,0,2,3,0,3,4,0,4,1};

        [SetUp]
        public void Setup()
        {
            root=new GameObject("fan",typeof(MeshRenderer),typeof(MeshFilter));
            filter=root.GetComponent<MeshFilter>();
            mesh=new Mesh { vertices=new[]{Vector3.zero,Vector3.right,Vector3.up,Vector3.left,Vector3.down} };
            mesh.triangles=fan;
            mesh.colors=Enumerable.Repeat(Color.green,5).ToArray();
            mesh.uv2=mesh.vertices.Select(p=>new Vector2(p.x,p.y)).ToArray();
            filter.sharedMesh=mesh;
        }

        [TearDown]
        public void Release()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private JObject Preview(string json)=>UnityMeshCleanup.Run(root,JObject.Parse(json));

        [Test]
        public void RepairDeduplicatesCyclicFacesAndCorrectsWinding()
        {
            mesh.triangles=new[]{0,1,2,2,0,1,0,3,2,0,3,4,0,0,1,0,4,1};
            var preview=Preview("{'repair':true}");
            foreach (string key in new[]{"degenerateRemoved","duplicatesRemoved","flipped"})
                Assert.AreEqual(1,(int)preview["changes"][0][key]);
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            CollectionAssert.AreEqual(fan,filter.sharedMesh.triangles);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void ReductionKeepsBoundaryAndVertexChannelsAndSupportsUndo()
        {
            var preview=Preview("{'ratio':0.5,'maxError':0}");
            Assert.AreEqual(2,(int)preview["changes"][0]["afterTriangles"]);
            Assert.AreEqual(4,(int)preview["changes"][0]["boundaryEdges"]);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var next=filter.sharedMesh;
            CollectionAssert.AreEqual(mesh.colors,next.colors);
            CollectionAssert.AreEqual(mesh.uv2,next.uv2);
            CollectionAssert.AreEquivalent(new[]{1,2,3,4},next.triangles.Distinct());
            CollectionAssert.AreEqual(fan,mesh.triangles);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void InteriorMaterialSeamAndSharpFeatureCannotCollapse()
        {
            mesh.subMeshCount=2;
            mesh.SetTriangles(fan.Take(6).ToArray(),0);
            mesh.SetTriangles(fan.Skip(6).ToArray(),1);
            Assert.Throws<ArgumentException>(()=>Preview("{'ratio':0.5}"));
            mesh.triangles=fan;
            var points=mesh.vertices;
            points[0]=Vector3.forward*2;
            mesh.vertices=points;
            Assert.Throws<ArgumentException>(()=>Preview("{'ratio':0.5,'maxError':4}"));
        }

        [Test]
        public void NonmanifoldEdgesProtectNeighboringFans()
        {
            mesh.vertices=mesh.vertices.Concat(new[]{Vector3.forward,Vector3.back}).ToArray();
            // Three faces share the 1-2 edge, adjacent to the otherwise collapsible center.
            mesh.triangles=fan.Concat(new[]{2,1,5,1,2,6}).ToArray();
            Assert.Throws<ArgumentException>(()=>Preview("{'ratio':0.5}"));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void DistinctUvSeamCopiesAreNeverCollapsed()
        {
            mesh.vertices=mesh.vertices.Concat(new[]{Vector3.zero,Vector3.back,Vector3.forward+Vector3.right}).ToArray();
            mesh.triangles=fan.Concat(new[]{5,6,7}).ToArray();
            mesh.uv=mesh.vertices.Select((p,i)=>new Vector2(i,p.y)).ToArray();
            Assert.Throws<ArgumentException>(()=>Preview("{'ratio':0.5}"));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void PlaneDistanceBudgetControlsCurvedReduction()
        {
            var points=mesh.vertices;
            points[0]=Vector3.forward*0.03f;
            mesh.vertices=points;
            Assert.Throws<ArgumentException>(()=>Preview("{'ratio':0.5,'maxError':0.001}"));
            var preview=Preview("{'ratio':0.5,'maxError':0.1}");
            Assert.Greater((float)preview["changes"][0]["maxPlaneError"],0.001f);
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
