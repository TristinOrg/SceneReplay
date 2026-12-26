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
    public sealed class CapSectionRecoveryTests
    {
        private GameObject source,hybrid;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void Setup()
        {
            previous=Selection.activeObject;
            source=new GameObject("Bracket",typeof(MeshFilter),typeof(MeshRenderer));
            source.GetComponent<MeshFilter>().sharedMesh=mesh=new Mesh();
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject=previous;
            if (hybrid!=null && hybrid!=source) Object.DestroyImmediate(hybrid);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
        }

        private void Build(float scale,string defect=null)
        {
            var tilt=Quaternion.Euler(31,43,17);
            var v=new List<Vector3>();
            var faces=new List<int>();
            void Ring(float z,float w,float h)
            {
                v.AddRange(new[] { new Vector3(-w,-h,z),new Vector3(w,-h,z),new Vector3(w,h,z),new Vector3(-w,h,z) });
            }
            Ring(-0.5f,0.8f,0.4f);
            Ring(0,1,0.6f);
            Ring(0.7f,0.9f,0.5f);
            v.Add(new Vector3(defect=="outside" ? 1.2f : 0.1f,0.15f,defect=="dent" ? -0.4f : -0.5f));
            v.Add(new Vector3(-0.25f,0,0.7f));
            for (int i=0;i<4;i++)
            {
                int j=(i+1)%4;
                faces.AddRange(new[] {12,j,i,13,8+i,8+j});
                for (int k=0;k<=4;k+=4)
                    faces.AddRange(new[] {i+k,j+k,j+k+4,i+k,j+k+4,i+k+4});
            }
            if (defect=="hole") faces.RemoveRange(0,3);
            mesh.vertices=faces.Select(i=>tilt*v[i]*scale).ToArray();
            mesh.triangles=Enumerable.Range(0,faces.Count).ToArray();
            mesh.uv=faces.Select((i,j)=>new Vector2(i,j)).ToArray();
            mesh.colors=faces.Select(i=>i>=12 ? Color.red : Color.blue).ToArray();
            mesh.RecalculateNormals();
        }

        [TestCase(1f)]
        [TestCase(0.001f)]
        public void EndSamplesFollowSectionChangesAndKeepSeams(float scale)
        {
            Build(scale);
            var report=UnityHybridRecovery.Create(source);
            hybrid=Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            Assert.IsTrue((bool)report["parts"][0]["capSamples"]);
            var filter=hybrid.GetComponentInChildren<MeshFilter>();
            Assert.IsTrue(filter.GetComponent<UnitySurfaceBinding>().UsesCapSamples);
            var before=filter.sharedMesh;
            CollectionAssert.AreEquivalent(mesh.uv,before.uv);
            var read=JObject.Parse(UnityGeometryEdit.Run(hybrid,"{'nodeId':'m0.r0'}"));
            var sections=(JArray)read["geometry"]["profileCageSections"];
            Assert.AreEqual(3,sections.Count);
            foreach (var s in sections)
            {
                s["z"]=(float)s["z"]*1.1f;
                foreach (var p in s["profile"]) p["x"]=(float)p["x"]*1.02f;
            }
            var edit=new JObject { ["nodeId"]="m0.r0", ["profileCageSections"]=sections };
            var plan=JObject.Parse(UnityGeometryEdit.Run(hybrid,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            UnityEditPreview.Apply(hybrid,(string)plan["ticket"]);
            var after=filter.sharedMesh;
            CollectionAssert.AreEqual(before.uv,after.uv);
            CollectionAssert.AreEqual(before.colors,after.colors);
            CollectionAssert.AreEqual(before.triangles,after.triangles);
            var expected=before.vertices.Select(p=>new Vector3(p.x*1.02f,p.y,p.z*1.1f));
            Assert.Less(expected.Zip(after.vertices,Vector3.Distance).Max(),1e-4f);
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
        }

        [TestCase("outside")]
        [TestCase("dent")]
        [TestCase("hole")]
        public void InvalidEndFacesStayOriginal(string defect)
        {
            Build(1,defect);
            var report=UnityHybridRecovery.Create(source);
            hybrid=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            Assert.AreEqual(1,(int)report["preserved"]);
        }
    }
}
