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
    public sealed class RotaryRecoveryTests
    {
        private GameObject source, rebuilt;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            source=new GameObject("Socket",typeof(MeshRenderer),typeof(MeshFilter));
            source.GetComponent<MeshFilter>().sharedMesh=mesh=new Mesh();
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            if (rebuilt!=null) Object.DestroyImmediate(rebuilt);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
        }

        private void Socket(int count,string defect=null)
        {
            var profile=new Vector2[] { new(0.65f,0),new(0.65f,-0.2f),new(1,-0.2f),new(1,1),new(0.93f,1.1f) };
            var vertices=new List<Vector3>();
            var indices=new List<int>();
            var tilt=Quaternion.Euler(21,47,8);
            for (int i=0;i<profile.Length;i++)
            for (int k=0;k<count;k++)
            {
                var p=profile[i];
                float angle=k*2*Mathf.PI/count;
                vertices.Add(tilt*new Vector3(p.x*1.004f*Mathf.Cos(angle),p.y,p.x*Mathf.Sin(angle)));
                int a=i*count+k, b=i*count+(k+1)%count;
                if (i==profile.Length-1)
                {
                    indices.AddRange(new[] {profile.Length*count,b,a});
                    continue;
                }
                int twist=defect=="twist" && i==1 ? 2 : 0;
                int c=(i+1)*count+(k+twist)%count, d=(i+1)*count+(k+1+twist)%count;
                indices.AddRange(new[] { b,a,c,b,c,d });
            }
            // An off-center triangulation point must follow the cap without creating a new rim.
            vertices.Add(tilt*new Vector3(0.15f,defect=="spike" ? 1.4f : 1.1f,0));
            if (defect=="missing") indices.RemoveRange(6*count,3);
            if (defect=="reverse") indices.Reverse(6*count,3);
            mesh.SetVertices(vertices);
            mesh.SetTriangles(indices,0);
            mesh.uv=vertices.Select(p=>new Vector2(p.x,p.z)).ToArray();
            mesh.RecalculateNormals();
        }

        [TestCase(16)]
        [TestCase(128)]
        public void FoldedSingleRimKeepsOriginalSamplesAndDiskDuringProfileEdits(int count)
        {
            Socket(count);
            var report=UnityHybridRecovery.Create(source);
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            var filter=rebuilt.GetComponentInChildren<MeshFilter>();
            Assert.IsTrue(filter.GetComponent<UnitySurfaceBinding>().UsesRadialSamples);
            var before=filter.sharedMesh;
            var recipe=JObject.Parse(UnityGeometryEdit.Run(rebuilt,"{'nodeId':'m0.r0'}"))["geometry"];
            Assert.AreEqual(5,recipe["profile"].Count());
            Assert.AreEqual(Mathf.Min(64,count),(int)recipe["parameters"]["radialSegments"]);
            var plan=JObject.Parse(UnityGeometryEdit.Run(rebuilt,
                "{'edits':[{'nodeId':'m0.r0','coordinates':{'/profile/4/x':0.85}}]}"));
            UnityEditPreview.Apply(rebuilt,(string)plan["ticket"]);
            var after=filter.sharedMesh;
            CollectionAssert.AreEqual(before.triangles,after.triangles);
            CollectionAssert.AreEqual(before.uv,after.uv);
            Assert.AreEqual(mesh.vertexCount,after.vertexCount);
            var old=before.vertices;
            var current=after.vertices;
            Assert.AreEqual(count+1,Enumerable.Range(0,old.Length).Count(i=>(old[i]-current[i]).magnitude>0.0001f));
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
        }

        [Test]
        public void UnevenTwinRimsKeepTheMeasuredSections()
        {
            Socket(16);
            var original=mesh.triangles;
            var vertices=mesh.vertices;
            mesh.triangles=Enumerable.Range(0,original.Length/3)
                .Where(k=>original[3*k]!=vertices.Length-1)
                .SelectMany(k=>original.Skip(3*k).Take(3)).ToArray();
            var report=UnityHybridRecovery.Create(source);
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            Assert.IsTrue((bool)report["parts"][0]["measuredRings"]);
            var filter=rebuilt.GetComponentInChildren<MeshFilter>();
            var before=filter.sharedMesh;
            var preview=JObject.Parse(UnityGeometryEdit.Run(rebuilt,
                "{'edits':[{'nodeId':'m0.r0','coordinates':{'/profile/2/x':0.98}}]}"));
            UnityEditPreview.Apply(rebuilt,(string)preview["ticket"]);
            CollectionAssert.AreEqual(before.uv,filter.sharedMesh.uv);
            CollectionAssert.AreEqual(before.triangles,filter.sharedMesh.triangles);
            Assert.AreEqual(16,before.vertices.Zip(filter.sharedMesh.vertices,(a,b)=>(a-b).magnitude).Count(d=>d>1e-4f));
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DomeRequiresEveryInteriorVertexOnTheSphere(bool dent)
        {
            const int count=16;
            var points=new List<Vector3>();
            var faces=new List<int>();
            for (int row=0;row<5;row++)
            for (int k=0;k<count;k++)
            {
                float a=k*2*Mathf.PI/count;
                float h=row<3 ? row-2 : row==3 ? 0.4f+0.06f*(k%2) : 0.8f;
                float r=h<=0 ? 1f : Mathf.Sqrt(1-h*h);
                if (dent && k==0 && row==4) r*=0.8f;
                points.Add(new Vector3(r*Mathf.Cos(a),h,r*Mathf.Sin(a)));
                int i=row*count+k,j=row*count+(k+1)%count;
                if (row<4) faces.AddRange(new[]{j,i,i+count,j,i+count,j+count});
                else faces.AddRange(new[]{5*count,j,i});
            }
            points.Add(Vector3.up);
            mesh.SetVertices(points);
            mesh.SetTriangles(faces,0);
            var report=UnityHybridRecovery.Create(source);
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual(dent?0:1,(int)report["parametric"],report.ToString());
            if (!dent) Assert.AreEqual(3,(int)report["parts"][0]["points"]);
        }

        [TestCase("twist")]
        [TestCase("missing")]
        [TestCase("reverse")]
        [TestCase("spike")]
        public void BrokenStripsOrNonplanarCapStayOriginal(string defect)
        {
            Socket(16,defect);
            var report=UnityHybridRecovery.Create(source);
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            Assert.AreEqual(1,(int)report["preserved"]);
        }
    }
}
