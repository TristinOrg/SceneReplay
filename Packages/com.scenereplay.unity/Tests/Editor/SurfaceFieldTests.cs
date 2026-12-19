using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SurfaceFieldTests
    {
        private Object prior;
        private GameObject root;
        private Mesh mesh;
        private MeshFilter filter;

        [SetUp]
        public void SetUp()
        {
            prior = Selection.activeObject;
            root = new GameObject("Trimmed panel",typeof(MeshFilter),typeof(MeshRenderer));
            filter = root.GetComponent<MeshFilter>();
            mesh = new Mesh();
            // Interior trim plus an intentional UV seam along x=2.
            var points = Enumerable.Range(0,36).Select(i => new Vector3(i%6,i/6,0)).ToList();
            points.AddRange(points.Where(p => p.x==2).ToArray());
            mesh.vertices = points.ToArray();
            mesh.uv = points.Select((p,i)=>new Vector2(i,p.y)).ToArray();
            mesh.colors32 = points.Select((p,i)=>new Color32((byte)i,30,90,255)).ToArray();
            var indices = new List<int>();
            for (int y=0;y<5;y++)
            for (int x=0;x<5;x++)
            {
                if (x==2 && y==2) continue;
                int a=x==2 ? 36+y : y*6+x;
                int b=y*6+x+1;
                int c=x==2 ? a+1 : a+6;
                indices.AddRange(new[] { a,b,c,c,b,b+6 });
            }
            mesh.triangles = indices.ToArray();
            mesh.RecalculateNormals();
            filter.sharedMesh = mesh;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = prior;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void CompoundFieldReusesLocalFrameAndKeepsHoleAndUvSplits()
        {
            var report = UnitySurfaceField.Inspect(root,"{'axis':[0,1,0]}");
            Assert.AreEqual(24,(int)report["boundaryEdges"]);
            var edit = new JObject { ["frame"]=report["frame"], ["bend"]=30, ["twist"]=10, ["taper"]=0.8 };
            var plan = UnitySurfaceField.Preview(root,edit.ToString());
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var copy = filter.sharedMesh;
            CollectionAssert.AreEqual(mesh.triangles,copy.triangles);
            CollectionAssert.AreEqual(mesh.uv,copy.uv);
            CollectionAssert.AreEqual(mesh.colors32,copy.colors32);
            Assert.AreEqual(mesh.vertices[0],copy.vertices[0]);
            Assert.Greater(copy.vertices[32].z,0.6f);
            Assert.AreEqual(copy.vertices[32],copy.vertices[41]);
            Assert.AreEqual(24,(int)UnitySurfaceField.Inspect(root,"{}")["boundaryEdges"]);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void HybridResidualPinsOuterAndInnerBoundariesWithoutEditingSource()
        {
            var mapping = UnityHybridRecovery.Create(root);
            var hybrid = Selection.activeGameObject;
            try
            {
                Assert.AreEqual(1,(int)mapping["preserved"]);
                var plan = UnitySurfaceField.Preview(hybrid,"{'focus':'m0.raw','pinBoundary':true,'bend':10}");
                UnityEditPreview.Apply(hybrid,(string)plan["ticket"]);
                var points = hybrid.GetComponentInChildren<MeshFilter>().sharedMesh.vertices;
                Assert.AreEqual(mesh.vertices[35],points[35]);
                Assert.AreEqual(mesh.vertices[14],points[14]);
                Assert.AreEqual(mesh.vertices[38],points[38]);
                Assert.AreNotEqual(mesh.vertices[25],points[25]);
                Assert.AreSame(mesh,filter.sharedMesh);
                Undo.PerformUndo();
            }
            finally { Object.DestroyImmediate(hybrid); }
        }

        [TestCase("{'axis':[0,0,1],'bend':10}")]
        [TestCase("{'axis':[0,1,0],'direction':[0,2,0],'bend':10}")]
        [TestCase("{'taper':0}")]
        [TestCase("{'twist':90}")]
        [TestCase("{'bend':0}")]
        public void UnsafeOrEmptyFieldDoesNotChangeSource(string request)
        {
            Assert.Throws<ArgumentException>(()=>UnitySurfaceField.Preview(root,request));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void PreviewCannotBeAppliedAfterVertexChanges()
        {
            var plan = UnitySurfaceField.Preview(root,"{'taper':1.1}");
            var v = mesh.vertices;
            v[0] += Vector3.forward;
            mesh.vertices = v;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
