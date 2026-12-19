using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using SceneReplay.Unity.Editor;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SampledLatheTests
    {
        private GameObject source, rebuilt;
        private Mesh mesh;
        private Object previous;
        private Material material;

        [SetUp]
        public void SetUp()
        {
            previous = Selection.activeObject;
            source = new GameObject("Reducer",typeof(MeshFilter),typeof(MeshRenderer));
            source.GetComponent<MeshFilter>().sharedMesh = mesh = new Mesh();
            material = new Material(Shader.Find("Standard"));
            source.GetComponent<MeshRenderer>().sharedMaterials = new[] { material,material };
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject = previous;
            if (rebuilt != null) Object.DestroyImmediate(rebuilt);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(material);
        }

        // A 16-to-8 reducer with the coarse ring offset by half a fine sector.
        private void Build(bool reverse,int twist=0,float offset=0)
        {
            Vector3 Point(float angle,float r,float y) => new(r*Mathf.Cos(angle),y,r*Mathf.Sin(angle));
            var points = Enumerable.Range(0,16).Select(i=>Point(i*Mathf.PI/8,1,0))
                .Concat(Enumerable.Range(0,8).Select(i=>Point((4*i+1)*Mathf.PI/16+offset,0.7f,1))).ToArray();
            var triangles = new List<int>();
            for (int i=0;i<8;i++)
            {
                int a=2*i, b=a+1, c=(a+2)%16, u=16+(i+twist)%8, v=16+(i+twist+1)%8;
                triangles.AddRange(new[] { b,a,u, c,b,u, u,v,c });
            }
            if (reverse) triangles.Reverse();
            mesh.vertices = points;
            mesh.colors = points.Select(p=>new Color(p.y,0.4f,0.8f)).ToArray();
            mesh.uv = points.Select(p=>new Vector2(p.x,p.z)).ToArray();
            mesh.subMeshCount=2;
            mesh.SetTriangles(triangles.Take(36).ToArray(),0);
            mesh.SetTriangles(triangles.Skip(36).ToArray(),1);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void HybridPreservesFanIndicesAndSourceChannelsThroughRadiusEdit(bool reverse)
        {
            Build(reverse);
            // The uniform procedural mesh alone cannot encode the native triangle fan.
            Assert.AreEqual(1,(int)UnityPrimitiveFit.Run(source,report:true)["rejected"]);
            var report = UnityHybridRecovery.Create(source);
            rebuilt = Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            Assert.IsTrue((bool)report["parts"][0]["sampledShell"]);
            Assert.AreEqual(32,(int)report["parts"][0]["parameters"]["radialSegments"]);
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var before = filter.sharedMesh;
            var positions = before.vertices.Select(filter.transform.TransformPoint).ToArray();
            foreach (var p in mesh.vertices) Assert.Less(positions.Min(v=>Vector3.Distance(v,p)),0.0001f);
            var edit = JObject.Parse(UnityGeometryEdit.Run(rebuilt,
                "{'edits':[{'nodeId':'m0.r0','coordinates':{'/profile/0/x':0.85}}]}"));
            UnityEditPreview.Apply(rebuilt,(string)edit["ticket"]);
            var after = filter.sharedMesh;
            Assert.AreEqual(mesh.vertexCount,after.vertexCount);
            Assert.AreEqual(2,after.subMeshCount);
            for (int slot=0;slot<2;slot++) CollectionAssert.AreEqual(before.GetTriangles(slot),after.GetTriangles(slot));
            CollectionAssert.AreEqual(before.uv,after.uv);
            CollectionAssert.AreEqual(before.colors,after.colors);
            CollectionAssert.AreEqual(source.GetComponent<MeshRenderer>().sharedMaterials,filter.GetComponent<MeshRenderer>().sharedMaterials);
            int changed = after.vertices.Count(p=>Mathf.Abs(new Vector2(p.x,p.z).magnitude-0.85f)<0.0001f);
            Assert.IsTrue(changed==8 || changed==16);
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
        }

        [Test]
        public void FanPreviewMatchesAppliedBoundsAndAllFourViewsWithoutLeakingMeshes()
        {
            Build(false);
            UnityHybridRecovery.Create(source);
            rebuilt = Selection.activeGameObject;
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var original = filter.sharedMesh;
            int Clones() => Resources.FindObjectsOfTypeAll<Mesh>().Count(m=>m.name==original.name+"(Clone)");
            int count = Clones();
            var profile = JObject.Parse(UnityGeometryEdit.Run(rebuilt,"{'nodeId':'m0.r0'}"))["geometry"]["profile"];
            int sparse = (float)profile[0]["x"]<0.9f ? 0 : 1;
            JArray Edits(float radius) => new JArray(new JObject { ["nodeId"]="m0.r0",
                ["coordinates"]=new JObject { ["/profile/"+sparse+"/x"]=radius } });
            var candidates = new JArray(Edits(1.4f),Edits(1.6f));
            string request = new JObject { ["candidates"]=candidates }.ToString();
            var renderer = filter.GetComponent<MeshRenderer>();
            renderer.enabled=false;
            Assert.Throws<System.ArgumentException>(()=>UnityGeometryEdit.Compare(rebuilt,request));
            renderer.enabled=true;
            Assert.AreEqual(count,Clones());
            var preview = UnityGeometryEdit.Compare(rebuilt,request);
            Assert.AreSame(original,filter.sharedMesh);
            Assert.AreEqual(count,Clones());
            int selected = (int)preview["selected"];
            var step = new JObject { ["geometry"]=new JObject { ["edits"]=candidates[selected], ["fit"]=new JObject() } };
            var task = new JObject { ["steps"]=new JArray(step), ["minSilhouetteIoU"]=0 };
            var report = UnityModelTask.Run(rebuilt,task.ToString());
            Assert.IsTrue((bool)report["accepted"],report.ToString());
            var change = preview["preview"]["changes"][0];
            Assert.AreEqual(filter.sharedMesh.vertexCount,(int)change["newVertices"]);
            Assert.AreEqual(filter.sharedMesh.triangles.Length/3,(int)change["triangles"]);
            for (int i=0;i<3;i++)
                Assert.AreEqual(filter.sharedMesh.bounds.size[i],(float)change["localSize"][i],0.00001f);
            for (int i=0;i<4;i++)
                Assert.AreEqual((float)report["silhouetteIoU"][i],(float)preview["candidates"][selected]["views"][i],0.000001f);
            Undo.PerformUndo();
            Assert.AreSame(original,filter.sharedMesh);
        }

        [TestCase(2,0f)]
        [TestCase(0,0.013f)]
        public void TwistedOrOffLatticeFansRemainOriginal(int twist,float offset)
        {
            Build(false,twist,offset);
            var report = UnityHybridRecovery.Create(source);
            rebuilt = Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            Assert.AreEqual(1,(int)report["preserved"]);
        }
    }
}
