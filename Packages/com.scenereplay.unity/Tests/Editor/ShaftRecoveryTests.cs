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
    public sealed class ShaftRecoveryTests
    {
        private GameObject source, rebuilt;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.activeObject;
            source=new GameObject("Stepped leg",typeof(MeshRenderer),typeof(MeshFilter));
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

        private void Build(bool capped,string defect=null)
        {
            int count=capped ? 16 : 8;
            var profile=new Vector2[] { new(0.75f,0),new(1,0),new(1,1.2f),new(0.9f,1.5f),
                new(0.9f,9),new(0.7f,9.3f) };
            int pole=profile.Length*count;
            var points=new List<Vector3>();
            var faces=new List<int>();
            var rotation=Quaternion.Euler(15,11,38);
            for (int i=0;i<profile.Length;i++)
            for (int k=0;k<count;k++)
            {
                var center=Vector3.up*profile[i].y;
                if (i==2) center.x=defect=="offset" ? 0.11f : 0.041f;
                var tilt=Quaternion.AngleAxis(i==2 && defect=="tilt" ? 5 : 1.7f,Vector3.forward);
                float angle=k*2*Mathf.PI/count;
                var offset=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*profile[i].x;
                if (defect=="dent" && i==2 && k==0) offset*=0.96f;
                points.Add(rotation*(center+tilt*offset));
                int a=i*count+k, b=i*count+(k+1)%count;
                if (capped && i==0) faces.AddRange(new[] {pole,a,b});
                if (i==profile.Length-1)
                {
                    if (capped) faces.AddRange(new[] {pole+1,b,a});
                    continue;
                }
                int shift=i==2 && defect=="twist" ? 1 : 0;
                int c=(i+1)*count+(k+shift)%count, d=(i+1)*count+(k+1+shift)%count;
                faces.AddRange(k%2==0 ? new[] {b,a,c,b,c,d} : new[] {b,a,d,a,c,d});
            }
            if (capped)
            {
                points.Add(Vector3.zero);
                points.Add(rotation*(Vector3.up*profile.Last().y));
            }
            if (defect=="winding") faces.Reverse(6*count,3);
            if (defect=="missing") faces.RemoveRange(6*count,3);
            mesh.SetVertices(points);
            mesh.SetTriangles(faces,0);
            mesh.uv=points.Select(p=>new Vector2(p.x,p.y)).ToArray();
            mesh.RecalculateNormals();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OffsetRingsKeepBothShoulderControlsAndSourceTriangles(bool capped)
        {
            Build(capped);
            var report=UnityHybridRecovery.Create(source);
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            var filter=rebuilt.GetComponentInChildren<MeshFilter>();
            Assert.IsTrue(filter.GetComponent<UnitySurfaceBinding>().UsesRadialSamples);
            var before=filter.sharedMesh;
            var profile=(JArray)JObject.Parse(UnityGeometryEdit.Run(rebuilt,"{'nodeId':'m0.r0'}"))["geometry"]["profile"];
            Assert.AreEqual(6,profile.Count);
            Assert.IsTrue(Enumerable.Range(1,5).Any(i=>Mathf.Abs((float)profile[i]["y"]-(float)profile[i-1]["y"])<1e-5f));
            foreach (var row in profile) row["x"]=(float)row["x"]*0.99f;
            var edit=new JObject { ["nodeId"]="m0.r0", ["profile"]=profile };
            var plan=JObject.Parse(UnityGeometryEdit.Run(rebuilt,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            UnityEditPreview.Apply(rebuilt,(string)plan["ticket"]);
            var after=filter.sharedMesh;
            CollectionAssert.AreEqual(before.triangles,after.triangles);
            CollectionAssert.AreEqual(before.uv,after.uv);
            Assert.IsFalse(before.vertices.SequenceEqual(after.vertices));
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
        }

        [TestCase(false,"twist")]
        [TestCase(true,"winding")]
        [TestCase(false,"missing")]
        [TestCase(true,"tilt")]
        [TestCase(false,"offset")]
        [TestCase(true,"dent")]
        public void AmbiguousShaftRemainsOriginal(bool capped,string defect)
        {
            Build(capped,defect);
            var report=UnityHybridRecovery.Create(source);
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            Assert.AreEqual(1,(int)report["preserved"]);
        }
    }
}
