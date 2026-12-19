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
    public sealed class SteppedRecoveryTests
    {
        private GameObject source,hybrid;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            source=new GameObject("Recess",typeof(MeshFilter),typeof(MeshRenderer));
            var vertices=new List<Vector3>();
            var indices=new List<int>();
            void Ring(float halfWidth,float halfDepth,float height)
            {
                int start=vertices.Count;
                vertices.AddRange(new[] {new Vector3(-halfWidth,-halfDepth,height),new Vector3(halfWidth,-halfDepth,height),
                    new Vector3(halfWidth,halfDepth,height),new Vector3(-halfWidth,halfDepth,height)});
                if (start==0) return;
                for (int j=0;j<4;j++)
                {
                    int a=start+j,b=start+(j+1)%4;
                    indices.AddRange(new[]{ a-4,b-4,b,a-4,b,a });
                }
            }
            Ring(1,0.6f,0);
            Ring(1,0.6f,0.78f);
            Ring(0.98f,0.58f,0.8f);
            Ring(0.86f,0.46f,0.8f);
            Ring(0.84f,0.44f,0.78f);
            Ring(0.84f,0.44f,0.1f);
            indices.AddRange(new[] {0,2,1,0,3,2,20,21,22,20,22,23});
            mesh=new Mesh
            {
                vertices=indices.Select(i=>vertices[i]).ToArray(),
                triangles=Enumerable.Range(0,indices.Count).ToArray(),
                uv=indices.Select((i,j)=>new Vector2(i*0.02f,j*0.003f)).ToArray(),
                colors=indices.Select(i=>i>=16?Color.red:Color.white).ToArray()
            };
            mesh.RecalculateNormals();
            source.GetComponent<MeshFilter>().sharedMesh=mesh;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            if (hybrid!=null && hybrid!=source) Object.DestroyImmediate(hybrid);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void RecessedWallFollowsStationEditWithoutFillingPocketOrReplacingLayout()
        {
            var report=UnityHybridRecovery.Create(source);
            hybrid=Selection.activeGameObject;
            var row=report["parts"][0];
            Assert.AreEqual("parametric",(string)row["mode"],report.ToString());
            Assert.AreEqual("lowpoly/profile-cage",(string)row["type"]);
            Assert.AreEqual("source",(string)row["surface"]);
            var filter=hybrid.GetComponentInChildren<MeshFilter>();
            var before=filter.sharedMesh;
            var id=(string)row["id"];
            var read=JObject.Parse(UnityGeometryEdit.Run(hybrid,new JObject { ["nodeId"]=id }.ToString()));
            var sections=(JArray)read["geometry"]["profileCageSections"];
            Assert.Greater(sections.Count,6);
            // Move only the two inner end walls outward. Keep the exterior span fixed.
            foreach (var section in sections)
            {
                float z=(float)section["z"];
                if (Mathf.Abs(Mathf.Abs(z)-0.84f)<0.001f) section["z"]=z*1.005f;
            }
            var edit=new JObject { ["nodeId"]=id, ["profileCageSections"]=sections };
            var preview=JObject.Parse(UnityGeometryEdit.Run(hybrid,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            UnityEditPreview.Apply(hybrid,(string)preview["ticket"]);
            var after=filter.sharedMesh;
            var red=after.colors;
            var points=after.vertices;
            for (int i=0;i<points.Length;i++)
            {
                float expected=red[i]==Color.red ? 0.8442f : Mathf.Abs(before.vertices[i].z);
                Assert.AreEqual(expected,Mathf.Abs(points[i].z),0.0001f);
            }
            CollectionAssert.AreEqual(before.triangles,after.triangles);
            CollectionAssert.AreEqual(before.uv,after.uv);
            CollectionAssert.AreEquivalent(mesh.uv,after.uv);
            CollectionAssert.AreEqual(before.colors,after.colors);
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
            Assert.AreSame(mesh,source.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void ThroughHoleWithTwoContoursDoesNotBecomeSolid()
        {
            mesh.triangles=mesh.triangles.Take(mesh.triangles.Length-12).ToArray();
            var report=UnityHybridRecovery.Create(source);
            hybrid=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"]);
            Assert.AreEqual(1,(int)report["preserved"]);
        }
    }
}
