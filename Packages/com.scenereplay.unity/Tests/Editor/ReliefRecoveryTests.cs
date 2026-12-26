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
    public sealed class ReliefRecoveryTests
    {
        private GameObject root,copy;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void Setup()
        {
            previous=Selection.activeObject;
            root=new GameObject("Anonymous",typeof(MeshFilter),typeof(MeshRenderer));
            root.GetComponent<MeshFilter>().sharedMesh=mesh=new Mesh();
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject=previous;
            if (copy!=null && copy!=root) Object.DestroyImmediate(copy);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private void Build(bool closed,float scale,string defect=null)
        {
            const int n=12;
            var points=new List<Vector3>();
            var faces=new List<int>();
            var turn=Quaternion.Euler(17,-23,52);
            void Ring(int width,float h,float r,float relief)
            {
                for (int i=0;i<width;i++)
                {
                    float angle=i*Mathf.PI*2/width;
                    float radius=r+relief*Mathf.Cos(3*angle);
                    points.Add(new Vector3(Mathf.Cos(angle)*radius,h,Mathf.Sin(angle)*radius));
                }
            }
            Ring(n,-0.7f,0.74f,0.03f);
            Ring(2*n,-0.4f,1,0.16f);
            Ring(2*n,0.5f,0.83f,0.07f);
            Ring(n,0.8f,0.62f,0.03f);
            if (closed) points.AddRange(new[] { Vector3.down*0.7f,Vector3.up*0.8f });
            for (int k=0;k<n;k++)
            {
                int a=k, b=(k+1)%n, c=n+2*k, d=c+1, e=n+(2*k+2)%(2*n);
                faces.AddRange(new[] { b,a,d,d,a,c,b,d,e });
                a+=5*n; b+=5*n; c+=2*n; d+=2*n; e+=2*n;
                faces.AddRange(new[] { d,a,b,c,a,d,e,d,b });
                if (closed) faces.AddRange(new[] { 6*n,k,(k+1)%n,6*n+1,b,a });
            }
            for (int k=0;k<2*n;k++)
            {
                int a=n+k, b=n+(k+1)%(2*n), c=a+2*n, d=b+2*n;
                if (k==0 && defect=="diagonal") faces.AddRange(new[] { b,a,d,a,c,d });
                else faces.AddRange(new[] { b,a,c,b,c,d });
            }
            if (defect=="dent") points[17]*=0.99f;
            if (defect=="hole") faces.RemoveRange(9,3);
            if (defect=="reverse") faces.Reverse(9,3);
            // Full UV split, arbitrary orientation, and an offset from the mesh origin.
            mesh.vertices=faces.Select(i=>scale*(turn*points[i]+new Vector3(1,-2,3))).ToArray();
            mesh.triangles=Enumerable.Range(0,faces.Count).ToArray();
            mesh.uv=faces.Select((i,j)=>new Vector2(i,j)).ToArray();
            mesh.colors=faces.Select(i=>i<n ? Color.black : Color.white).ToArray();
            mesh.RecalculateNormals();
        }

        [TestCase(false,0.001f)]
        [TestCase(true,1f)]
        public void EditOneStationWithoutFlatteningTheRibs(bool closed,float scale)
        {
            Build(closed,scale);
            var report=UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            Assert.AreEqual(3,(int?)report["parts"][0]["reliefSectors"],report.ToString());
            var filter=copy.GetComponentInChildren<MeshFilter>();
            var before=filter.sharedMesh;
            var profile=JObject.Parse(UnityGeometryEdit.Run(copy,"{'nodeId':'m0.r0'}"))["geometry"]["profile"];
            Assert.AreEqual(4,profile.Count());
            float height=(float)profile[1]["y"], radius=(float)profile[1]["x"];
            var edit=new JObject { ["nodeId"]="m0.r0",["coordinates"]=new JObject { ["/profile/1/x"]=radius*0.97f } };
            var plan=JObject.Parse(UnityGeometryEdit.Run(copy,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            Assert.AreSame(before,filter.sharedMesh);
            UnityEditPreview.Apply(copy,(string)plan["ticket"]);
            var after=filter.sharedMesh;
            CollectionAssert.AreEqual(before.uv,after.uv);
            CollectionAssert.AreEqual(before.colors,after.colors);
            CollectionAssert.AreEqual(before.triangles,after.triangles);
            var old=before.vertices;
            var next=after.vertices;
            int moved=0;
            for (int i=0;i<old.Length;i++)
            {
                var expected=old[i];
                if (Mathf.Abs(old[i].y-height)<1e-5f)
                {
                    expected.x*=0.97f;
                    expected.z*=0.97f;
                    moved++;
                }
                Assert.Less((next[i]-expected).magnitude,1e-5f);
            }
            Assert.Greater(moved,24);
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [TestCase("dent")]
        [TestCase("hole")]
        [TestCase("reverse")]
        [TestCase("diagonal")]
        public void DamagedOrInconsistentSectorsStayOriginal(string defect)
        {
            Build(false,1,defect);
            var report=UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            CollectionAssert.AreEqual(mesh.triangles,copy.GetComponentInChildren<MeshFilter>().sharedMesh.triangles);
        }
    }
}
