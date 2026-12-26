using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class OpenLatheTests
    {
        private GameObject source, rebuilt;
        private Mesh mesh;
        private Object previous;
        private const int Segments = 16;

        [SetUp]
        public void SetUp()
        {
            previous = Selection.activeObject;
            source = new GameObject("Open shell",typeof(MeshRenderer),typeof(MeshFilter));
            source.GetComponent<MeshFilter>().sharedMesh = mesh = new Mesh();
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = previous;
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
            if (rebuilt!=null) Object.DestroyImmediate(rebuilt);
        }

        private void Strip(Vector2[] profile,bool reverse = false)
        {
            var rotation = Quaternion.Euler(18,32,56);
            var positions = new List<Vector3>();
            var triangles = new List<int>();
            for (int i=0;i<profile.Length;i++)
            for (int k=0;k<Segments;k++)
            {
                var p = profile[i];
                float angle = k*2*Mathf.PI/Segments;
                positions.Add(new Vector3(3,-2,1)+rotation*new Vector3(p.x*Mathf.Cos(angle),p.y,p.x*Mathf.Sin(angle)));
                if (i==profile.Length-1) continue;
                int a = i*Segments+k, b = i*Segments+(k+1)%Segments;
                // Alternate diagonals to avoid assuming a particular triangulation.
                triangles.AddRange(k%2==0 ? new[] { b,a,a+Segments,b,a+Segments,b+Segments } :
                    new[] { b,a,b+Segments,a,a+Segments,b+Segments });
            }
            if (reverse) triangles.Reverse();
            mesh.SetVertices(positions);
            mesh.SetTriangles(triangles,0);
        }

        private static Vector3 AreaNormal(Vector3[] points,int[] indices)
        {
            var sum = Vector3.zero;
            for (int i=0;i<indices.Length;i+=3)
                sum += Vector3.Cross(points[indices[i+1]]-points[indices[i]],points[indices[i+2]]-points[indices[i]]);
            return sum;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void FoldedRotatedShellKeepsBothOpenRimsAndWinding(bool reverse)
        {
            Strip(new Vector2[] { new(1,1),new(0.9f,0),new(0.8f,0),new(0.65f,1) },reverse);
            var row = UnityPrimitiveFit.Run(source,report:true)["parts"][0];
            Assert.AreEqual("lowpoly/lathe-profile",(string)row["type"],row.ToString());
            Assert.AreEqual(1,(int)row["parameters"]["openShell"]);
            Assert.AreEqual(Segments,(int)row["parameters"]["radialSegments"]);
            rebuilt = UnitySceneAssets.Create(UnityPrimitiveFit.Run(source).ToString());
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var vertices = filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();
            var indices = filter.sharedMesh.triangles;
            Assert.AreEqual(mesh.triangles.Length,indices.Length);
            foreach (var p in mesh.vertices) Assert.Less(vertices.Min(q=>Vector3.Distance(q,p)),0.0002f);
            Assert.Less((AreaNormal(vertices,indices)-AreaNormal(mesh.vertices,mesh.triangles)).magnitude,0.001f);
        }

        [Test]
        public void WholeLatheGoalKeepsAxialDimensionsAndScalesEveryRing()
        {
            Strip(new[]{new Vector2(1,0),new Vector2(0.8f,1),new Vector2(1,2)});
            var result=UnityModelAgent.Run(source,"{'mode':'edit','goal':{'kind':'latheRadius','factor':0.9}}");
            rebuilt=Selection.activeGameObject;
            Assert.IsTrue((bool)result["accepted"],result.ToString());
            var row=result["after"]["parts"][0];
            Assert.AreEqual(0.9f,(float)row["radius"],0.0001f);
            var profile=Newtonsoft.Json.Linq.JObject.Parse(UnityGeometryEdit.Run(rebuilt,"{'nodeId':'m0.r0'}"))["geometry"]["profile"];
            Assert.AreEqual(0.72f,(float)profile[1]["x"],0.0001f);
            Assert.AreEqual(0.9f,(float)profile[2]["x"],0.0001f);
            Assert.AreEqual(2,Mathf.Abs((float)profile[2]["y"]-(float)profile[0]["y"]),0.0001f);
            Undo.PerformUndo();
            Assert.IsTrue(rebuilt==null);
        }

        [Test]
        public void AutonomousGoalChoosesLiveLatheAndVerifiesChangedRadius()
        {
            Strip(new[]{new Vector2(1,0),new Vector2(1,1),new Vector2(1,2)});
            var result=UnityModelAgent.Run(source,"{'mode':'edit','goal':{'kind':'firstRadius','factor':0.9}}");
            rebuilt=Selection.activeGameObject;
            Assert.AreEqual("geometry",(string)result["selected"],result.ToString());
            Assert.AreEqual(0.9f,(float)result["route"]["actual"],0.0001f);
            Undo.PerformUndo();
            Assert.IsTrue(rebuilt==null);
        }

        [Test]
        public void AUniqueEditableRingDoesNotAuthorizeShrinkingOnePartOfAnImportedAssembly()
        {
            Strip(new[]{new Vector2(1,0),new Vector2(1,1),new Vector2(1,2)});
            var body=GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(source.transform,false);
            body.transform.localPosition=new Vector3(-3,-3,0);
            var before=UnitySelectionStamp.Capture(source);
            var error=Assert.Throws<System.ArgumentException>(()=>UnityModelAgent.Run(source,
                "{'mode':'preview','goal':{'kind':'latheRadius','factor':0.9}}"));
            StringAssert.Contains("other regions",error.Message);
            Assert.AreEqual(before,UnitySelectionStamp.Capture(source));
            var scoped=UnityModelAgent.Run(source,
                "{'mode':'preview','goal':{'kind':'latheRadius','factor':0.9,'select':'largest'}}");
            Assert.IsTrue((bool)scoped["accepted"],scoped.ToString());
            Assert.AreEqual(before,UnitySelectionStamp.Capture(source));
        }

        [Test]
        public void FullRadiusEditRetainsPolygonCapsWithNoCenterVertices()
        {
            Strip(new Vector2[] { new(1,0),new(1,1) });
            var inverse=Quaternion.Inverse(Quaternion.Euler(18,32,56));
            mesh.vertices=mesh.vertices.Select(p=>inverse*(p-new Vector3(3,-2,1))).ToArray();
            var faces=mesh.triangles.ToList();
            for (int i=1;i<Segments-1;i++)
                faces.AddRange(new[]{0,i,i+1,Segments,Segments+i+1,Segments+i});
            mesh.triangles=faces.ToArray();
            mesh.uv=mesh.vertices.Select((p,i)=>new Vector2(i,1)).ToArray();
            var stamp=UnitySelectionStamp.Capture(source);
            var plan=UnityModelAgent.Run(source,"{'mode':'preview','goal':{'kind':'latheRadius','factor':0.9}}");
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(source));
            var result=UnityModelAgent.Run(source,"{'mode':'apply','ticket':'"+(string)plan["ticket"]+"'}");
            Assert.IsTrue((bool)result["applied"],result.ToString());
            rebuilt=Selection.activeGameObject;
            var filter=rebuilt.GetComponentInChildren<MeshFilter>();
            var output=filter.sharedMesh;
            var uv=output.uv;
            CollectionAssert.AreEqual(faces,output.triangles.Select(i=>(int)uv[i].x));
            foreach (var v in output.vertices.Select(filter.transform.TransformPoint))
                Assert.AreEqual(.9f,new Vector2(v.x,v.z).magnitude,1e-5f);
            Undo.PerformUndo();
            Assert.IsTrue(rebuilt==null);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(source));
        }

        [Test]
        public void ImportedShellRadiusEditKeepsIndicesColorsUvAndMaterials()
        {
            Strip(new Vector2[] {new(1,0),new(0.75f,1),new(0.9f,2)});
            mesh.uv=mesh.vertices.Select(p=>new Vector2(p.x,p.y)).ToArray();
            mesh.colors=mesh.vertices.Select(p=>new Color(0.2f,0.4f,0.8f,1)).ToArray();
            var material=new Material(Shader.Find("Standard"));
            try
            {
                source.GetComponent<MeshRenderer>().sharedMaterial=material;
                var result=UnityHybridRecovery.Create(source);
                rebuilt=Selection.activeGameObject;
                Assert.AreEqual(1,(int)result["parametric"],result.ToString());
                var filter=rebuilt.GetComponentInChildren<MeshFilter>();
                var original=filter.sharedMesh;
                var edit=Newtonsoft.Json.Linq.JObject.Parse(UnityGeometryEdit.Run(rebuilt,
                    "{'edits':[{'nodeId':'m0.r0','coordinates':{'/profile/1/x':0.82}}]}"));
                UnityEditPreview.Apply(rebuilt,(string)edit["ticket"]);
                Assert.IsFalse(original.vertices.SequenceEqual(filter.sharedMesh.vertices));
                CollectionAssert.AreEqual(original.triangles,filter.sharedMesh.triangles);
                CollectionAssert.AreEqual(original.uv,filter.sharedMesh.uv);
                CollectionAssert.AreEqual(original.colors,filter.sharedMesh.colors);
                Assert.AreEqual(mesh.vertexCount,filter.sharedMesh.colors.Length);
                Assert.AreSame(material,filter.GetComponent<MeshRenderer>().sharedMaterial);
                Undo.PerformUndo();
                Assert.AreSame(original,filter.sharedMesh);
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void RejectsPleatsAndMissingFaces()
        {
            Strip(new Vector2[] { new(1,0),new(1,1) });
            var original = mesh.vertices;
            var pleated = mesh.vertices;
            pleated[0] += Vector3.up*0.08f;
            mesh.vertices = pleated;
            Assert.AreEqual(1,(int)UnityPrimitiveFit.Run(source,report:true)["rejected"]);
            mesh.vertices = original;
            mesh.triangles = mesh.triangles.Skip(3).ToArray();
            Assert.AreEqual(1,(int)UnityPrimitiveFit.Run(source,report:true)["rejected"]);
        }

        [Test]
        public void RejectsCrossingMeridians()
        {
            Strip(new Vector2[] { new(1,0),new(2,1),new(1,1),new(2,0) });
            Assert.AreEqual(1,(int)UnityPrimitiveFit.Run(source,report:true)["rejected"]);
        }
    }
}
