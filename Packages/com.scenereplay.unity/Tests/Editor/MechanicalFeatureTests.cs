using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class MechanicalFeatureTests
    {
        private GameObject root;
        private MeshFilter filter;
        private Mesh mesh;

        [SetUp]
        public void SetUp()
        {
            root=new GameObject("Machined",typeof(MeshFilter),typeof(MeshRenderer));
            filter=root.GetComponent<MeshFilter>();
            filter.sharedMesh=mesh=new Mesh();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        // Triangles intentionally have independent draw vertices and UVs.
        private void Plate(bool bore,bool elliptical=false)
        {
            var vertices=new List<Vector3>();
            var tilt=Quaternion.Euler(23,38,19);
            Vector3 Map(Vector2 p,float z) => tilt*new Vector3(p.x,p.y,z)+Vector3.right*2;
            void Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
            }
            void Wall(Vector2 a,Vector2 b)
            {
                Triangle(Map(a,0),Map(b,0),Map(b,1));
                Triangle(Map(b,1),Map(a,1),Map(a,0));
            }
            void Cap(Vector2 a,Vector2 b,Vector2 c)
            {
                Triangle(Map(a,0),Map(c,0),Map(b,0));
                Triangle(Map(a,1),Map(b,1),Map(c,1));
            }
            Vector2 Unit(int i) => new(Mathf.Cos(i*Mathf.PI/8),Mathf.Sin(i*Mathf.PI/8));
            if (bore)
            {
                var size=new Vector2(0.5f,elliptical ? 0.4f : 0.5f);
                for (int i=0;i<16;i++)
                {
                    var a=Unit(i); var b=Unit((i+1)%16);
                    var p=Vector2.Scale(a,size); var q=Vector2.Scale(b,size);
                    Wall(a,b); Wall(q,p);
                    Cap(a,b,q); Cap(q,p,a);
                }
            }
            else
            {
                var outline=new List<Vector2> { new(-2,-2),new(1.7f,-2),new(2,-1.7f) };
                for (int i=0;i<=4;i++) outline.Add(new Vector2(1.6f,1.6f)+Unit(i)*0.4f);
                outline.Add(new(-2,2));
                for (int i=0;i<outline.Count;i++)
                {
                    var a=outline[i]; var b=outline[(i+1)%outline.Count];
                    Wall(a,b);
                    Cap(a,b,Vector2.zero);
                }
            }
            mesh.vertices=vertices.ToArray();
            mesh.uv=vertices.Select((p,i)=>new Vector2(i,p.y)).ToArray();
            mesh.triangles=Enumerable.Range(0,vertices.Count).ToArray();
            mesh.RecalculateNormals();
        }

        private JToken Find(string kind)
        {
            var report=UnityMechanicalFeature.Inspect(root,"{}");
            var row=report["features"].SingleOrDefault(f=>(string)f["kind"]==kind);
            Assert.IsNotNull(row,report.ToString());
            return row;
        }

        [TestCase("throughHole",0.5f,0.65f)]
        [TestCase("chamfer",0.3f,0.45f)]
        [TestCase("fillet",0.4f,0.25f)]
        public void TiltedPlateFeaturesRemainMeasurableAndUndoable(string kind,float original,float size)
        {
            Plate(kind=="throughHole");
            var row=Find(kind);
            Assert.AreEqual(original,(float)row["value"],0.0001f);
            var edit=new JObject { ["id"]=row["id"], ["value"]=size };
            var plan=UnityMechanicalFeature.Preview(root,edit.ToString());
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(size,(float)Find(kind)["value"],0.0001f);
            Assert.AreNotSame(mesh,filter.sharedMesh);
            CollectionAssert.AreEqual(mesh.uv,filter.sharedMesh.uv);
            CollectionAssert.AreEqual(mesh.triangles,filter.sharedMesh.triangles);
            Assert.IsTrue((bool)UnityMeshTopology.Inspect(root)["closed"]);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [TestCase("throughHole",0.5f)]
        [TestCase("fillet",0.4f)]
        [TestCase("chamfer",0.3f)]
        public void AgentSelectsFeatureFromSourceLoopsAndReadsBack(string kind,float before)
        {
            Plate(kind=="throughHole");
            var report=UnityModelAgent.Run(root,"{'mechanical':true}");
            Assert.IsTrue(report["features"].Any(f=>(string)f["kind"]==kind));
            var result=UnityModelAgent.Run(root,"{'mode':'edit','goal':{'kind':'"+kind+"','factor':1.1}}");
            var copy=Selection.activeGameObject;
            try
            {
                Assert.IsTrue((bool)result["applied"],result.ToString());
                Assert.AreEqual("feature",(string)result["selected"]);
                Assert.AreEqual(before*1.1f,(float)result["route"]["actual"],0.0001f);
                Assert.AreSame(mesh,filter.sharedMesh);
                Undo.PerformUndo();
                Assert.IsTrue(copy==null);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NonCircularOrOpenContoursAreNotThroughHoles(bool cut)
        {
            Plate(true,!cut);
            if (cut) mesh.triangles=mesh.triangles.Skip(3).ToArray();
            Assert.AreEqual(0,(int)UnityMechanicalFeature.Inspect(root,"{}")["total"]);
        }

        [Test]
        public void OversizeHoleFailsWithoutMutatingSource()
        {
            Plate(true);
            var row=Find("throughHole");
            var edit=new JObject { ["id"]=row["id"], ["value"]=1.2f };
            Assert.Throws<ArgumentException>(()=>UnityMechanicalFeature.Preview(root,edit.ToString()));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
