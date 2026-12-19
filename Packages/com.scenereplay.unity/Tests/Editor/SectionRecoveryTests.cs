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
    public sealed class SectionRecoveryTests
    {
        private GameObject source,hybrid;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void Setup()
        {
            previous=Selection.activeObject;
            source=new GameObject("Plate",typeof(MeshFilter),typeof(MeshRenderer));
            var rotation=Quaternion.Euler(21,17,-9);
            var vertices=new List<Vector3>();
            var triangles=new List<int>();
            var corners=new[] { new Vector2(-1,-0.6f),new Vector2(1,-0.6f),new Vector2(1,0.6f),new Vector2(-1,0.6f) };
            var rim=new[] { new Vector2(-1.04f,-0.6f),new Vector2(-1,-0.64f),new Vector2(1,-0.64f),new Vector2(1.04f,-0.6f),
                new Vector2(1.04f,0.6f),new Vector2(1,0.64f),new Vector2(-1,0.64f),new Vector2(-1.04f,0.6f) };
            void Ring(Vector2[] section,float z)
            {
                vertices.AddRange(section.Select(p=>rotation*new Vector3(p.x,p.y,z)));
            }
            Ring(corners,-0.3f); Ring(rim,-0.26f); Ring(rim,0.26f); Ring(corners,0.3f);
            void End(int a,int b,int c)
            {
                int Flip(int i)=>i<4 ? i+20 : i+8;
                triangles.AddRange(new[] { a,b,c,Flip(c),Flip(b),Flip(a) });
            }
            End(0,2,1); End(0,3,2);
            for (int i=0;i<4;i++)
            {
                int next=(i+1)%4,a=4+2*i,b=4+2*next;
                End(i,next,b); End(i,b,a+1); End(i,a+1,a);
            }
            for (int i=0;i<8;i++)
            {
                int a=4+i,b=4+(i+1)%8;
                triangles.AddRange(new[] { a,b,b+8,a,b+8,a+8 });
            }
            // Split every UV corner. The source caps have four points and the body has eight.
            mesh=new Mesh { vertices=triangles.Select(i=>vertices[i]).ToArray(),
                triangles=Enumerable.Range(0,triangles.Count).ToArray(),
                uv=triangles.Select((v,i)=>new Vector2(i*0.001f,v*0.01f)).ToArray(),
                colors=triangles.Select(i=>i<4 ? Color.red : Color.blue).ToArray() };
            mesh.RecalculateNormals();
            source.GetComponent<MeshFilter>().sharedMesh=mesh;
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject=previous;
            if (hybrid!=null && hybrid!=source) Object.DestroyImmediate(hybrid);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void SparseEndSectionsPreserveIndexedAttributesThroughDepthEditAndUndo()
        {
            var report=UnityHybridRecovery.Create(source);
            hybrid=Selection.activeGameObject;
            var row=report["parts"][0];
            Assert.AreEqual("parametric",(string)row["mode"],report.ToString());
            Assert.AreEqual("lowpoly/profile-cage",(string)row["type"]);
            Assert.AreEqual("source",(string)row["surface"]);
            var filter=hybrid.GetComponentInChildren<MeshFilter>();
            var original=filter.sharedMesh;
            CollectionAssert.AreEquivalent(mesh.uv,original.uv);
            CollectionAssert.AreEquivalent(mesh.colors,original.colors);
            var id=(string)row["id"];
            var geometry=JObject.Parse(UnityGeometryEdit.Run(hybrid,new JObject { ["nodeId"]=id }.ToString()))["geometry"];
            var sections=(JArray)geometry["profileCageSections"];
            foreach (var section in sections) section["z"]=(float)section["z"]*1.02f;
            var edit=new JObject { ["nodeId"]=id, ["profileCageSections"]=sections };
            var plan=JObject.Parse(UnityGeometryEdit.Run(hybrid,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            UnityEditPreview.Apply(hybrid,(string)plan["ticket"]);
            var after=filter.sharedMesh;
            Assert.AreEqual(original.bounds.size.z*1.02f,after.bounds.size.z,0.0001f);
            CollectionAssert.AreEqual(original.uv,after.uv);
            CollectionAssert.AreEqual(original.colors,after.colors);
            CollectionAssert.AreEqual(original.triangles,after.triangles);
            Undo.PerformUndo();
            Assert.AreSame(original,filter.sharedMesh);
            Assert.AreSame(mesh,source.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void MissingCapTriangleStaysOriginal()
        {
            mesh.triangles=mesh.triangles.Skip(3).ToArray();
            var report=UnityHybridRecovery.Create(source);
            hybrid=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"]);
            Assert.AreEqual(1,(int)report["preserved"]);
        }
    }
}
