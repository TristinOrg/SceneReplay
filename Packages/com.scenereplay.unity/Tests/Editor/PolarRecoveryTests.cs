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
    public sealed class PolarRecoveryTests
    {
        private const int Sectors = 80;
        private GameObject source, rebuilt;
        private Object previous;
        private Material first, second;
        private Mesh mesh;

        [SetUp]
        public void SetUp()
        {
            previous = Selection.activeObject;
            source = new GameObject("Vessel",typeof(MeshFilter),typeof(MeshRenderer));
            source.GetComponent<MeshFilter>().sharedMesh = mesh = new Mesh();
            first = new Material(Shader.Find("Standard"));
            second = new Material(first);
            source.GetComponent<MeshRenderer>().sharedMaterials = new[] { first,second };
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject = previous;
            if (rebuilt!=null) Object.DestroyImmediate(rebuilt);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(first);
            Object.DestroyImmediate(second);
        }

        // Rotated double fan with nonuniform angular sampling, a split UV seam and
        // alternating diagonals. The folded variant has both poles on the same end.
        private void Build(bool folded,string defect=null)
        {
            var curve = folded ?
                new[] { new Vector2(0.24f,0),new Vector2(0.52f,-0.02f),new Vector2(0.97f,-0.22f),
                    new Vector2(1.04f,-0.18f),new Vector2(0.62f,0.09f),new Vector2(0.28f,0.14f) } :
                Enumerable.Range(1,65).Select(i=>new Vector2(Mathf.Sin(i*Mathf.PI/66),-Mathf.Cos(i*Mathf.PI/66))).ToArray();
            if (defect=="cross") curve[4]=new Vector2(0.52f,-0.3f);
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            int N(int row,int k) => row*(Sectors+1)+k;
            int bottom = N(curve.Length,0), top = bottom+1;
            for (int i=0;i<curve.Length;i++)
            {
                for (int k=0;k<=Sectors;k++)
                {
                    float phase = (k%Sectors)*2*Mathf.PI/Sectors;
                    float angle = phase+0.003f*Mathf.Cos(phase);
                    if (defect=="twist" && i>2) angle+=4*Mathf.PI/Sectors;
                    float radius = curve[i].x*(1+0.0002f*Mathf.Cos(3*phase));
                    if (defect=="dent" && i==2 && k==7) radius*=0.97f;
                    vertices.Add(new Vector3(Mathf.Cos(angle)*radius,curve[i].y,Mathf.Sin(angle)*radius));
                    uv.Add(new Vector2((float)k/Sectors,(float)i/curve.Length));
                    if (k==Sectors) continue;
                    int a=N(i,k), b=a+1, c=N(i+1,k), d=c+1;
                    if (i==0) triangles.AddRange(new[] { a,b,bottom });
                    if (i==curve.Length-1) triangles.AddRange(new[] { b,a,top });
                    else triangles.AddRange(k%2==0 ? new[] { b,a,c, c,d,b } : new[] { b,a,d, c,d,a });
                }
            }
            vertices.Add(Vector3.up*(folded ? 0.04f : -1));
            vertices.Add(Vector3.up*(folded ? 0.2f : 1));
            uv.Add(Vector2.zero);
            uv.Add(Vector2.one);
            var rotation = Quaternion.Euler(22,-38,15);
            mesh.vertices = vertices.Select(p=>rotation*p+new Vector3(0.4f,0.8f,-1)).ToArray();
            mesh.uv = uv.ToArray();
            mesh.uv2 = uv.Select(p=>p*0.5f).ToArray();
            mesh.colors = uv.Select(p=>new Color(p.x,p.y,0.4f)).ToArray();
            mesh.subMeshCount = 2;
            mesh.SetTriangles(triangles.Take(triangles.Count/2).ToArray(),0);
            mesh.SetTriangles(triangles.Skip(triangles.Count/2).ToArray(),1);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OneRadiusChangesOneSourceRingAndRetainsBothFansAndSeams(bool folded)
        {
            Build(folded);
            var report = UnityHybridRecovery.Create(source);
            rebuilt = Selection.activeGameObject;
            Assert.AreEqual(1,(int)report["parametric"],report.ToString());
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            Assert.IsTrue(filter.GetComponent<UnitySurfaceBinding>().UsesRadialSamples);
            var before = filter.sharedMesh;
            var positions = before.vertices;
            int[] order = mesh.triangles.Distinct().ToArray();
            var original = mesh.vertices;
            Assert.AreEqual(mesh.vertexCount,positions.Length);
            Assert.Less(positions.Select((p,i)=>Vector3.Distance(filter.transform.TransformPoint(p),original[order[i]])).Max(),0.00001f);
            var profile = JObject.Parse(UnityGeometryEdit.Run(rebuilt,"{'nodeId':'m0.r0'}"))["geometry"]["profile"];
            Assert.AreEqual(folded ? 6 : 65,profile.Count());
            int row = profile.Count()/2;
            var edit = new JObject { ["nodeId"]="m0.r0", ["coordinates"]=new JObject {
                ["/profile/"+row+"/x"]=(float)profile[row]["x"]*1.01f } };
            var preview = JObject.Parse(UnityGeometryEdit.Run(rebuilt,new JObject { ["edits"]=new JArray(edit) }.ToString()));
            Assert.AreSame(before,filter.sharedMesh);
            UnityEditPreview.Apply(rebuilt,(string)preview["ticket"]);
            var after = filter.sharedMesh;
            var changed = after.vertices;
            Assert.AreEqual(positions.Length,changed.Length);
            var moved = Enumerable.Range(0,changed.Length).Where(i=>Vector3.Distance(changed[i],positions[i])>0.00001f).ToArray();
            Assert.AreEqual(Sectors+1,moved.Length);
            Assert.IsTrue(moved.All(i=>Vector3.Distance(changed[i],Vector3.Scale(positions[i],new Vector3(1.01f,1,1.01f)))<0.00001f));
            for (int slot=0;slot<2;slot++) CollectionAssert.AreEqual(before.GetTriangles(slot),after.GetTriangles(slot));
            var uv = mesh.uv;
            var uv2 = mesh.uv2;
            var colors = mesh.colors;
            CollectionAssert.AreEqual(order.Select(i=>uv[i]),after.uv);
            CollectionAssert.AreEqual(order.Select(i=>uv2[i]),after.uv2);
            CollectionAssert.AreEqual(order.Select(i=>colors[i]),after.colors);
            CollectionAssert.AreEqual(new[] { first,second },filter.GetComponent<MeshRenderer>().sharedMaterials);
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
            CollectionAssert.AreEqual(original,mesh.vertices);
        }

        [TestCase("dent")]
        [TestCase("twist")]
        [TestCase("cross")]
        public void RejectDamagedRingTwistedStripAndCrossingMeridian(string defect)
        {
            Build(true,defect);
            var report = UnityHybridRecovery.Create(source);
            rebuilt = Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            Assert.AreEqual(1,(int)report["preserved"],report.ToString());
        }
    }
}
