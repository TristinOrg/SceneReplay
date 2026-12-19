using System;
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
    public sealed class PatchFitTests
    {
        private GameObject root;
        private Mesh mesh;
        private MeshFilter filter;
        private const int Middle = 40;
        private readonly Quaternion rotation = Quaternion.Euler(24,-18,33);
        private JObject Request => new JObject { ["region"]="r0", ["center"]=new JArray(0,0,0), ["radius"]=0.85f };

        [SetUp]
        public void Setup()
        {
            root=new GameObject("Uneven sample spacing",typeof(MeshFilter),typeof(MeshRenderer));
            filter=root.GetComponent<MeshFilter>();
            float[] axis = {-1,-0.78f,-0.52f,-0.22f,0,0.22f,0.52f,0.78f,1};
            var points = new List<Vector3>();
            var faces = new List<int>();
            for (int y=0;y<9;y++)
            for (int x=0;x<9;x++)
            {
                int i=9*y+x;
                float a=axis[x], b=axis[y];
                float height=0.2f*a*a+0.06f*a*b-0.12f*b*b+(i==Middle ? 0.12f : 0);
                points.Add(rotation*new Vector3(a,b,height));
                if (x<8 && y<8) faces.AddRange(new[] { i,i+1,i+10,i,i+10,i+9 });
            }
            mesh=new Mesh { vertices=points.ToArray(), triangles=faces.ToArray(),
                uv=points.Select(p=>new Vector2(p.x,p.y)).ToArray(),
                colors=Enumerable.Repeat(Color.cyan,points.Count).ToArray() };
            mesh.RecalculateNormals();
            filter.sharedMesh=mesh;
        }

        [TearDown]
        public void Cleanup()
        {
            if (filter.sharedMesh!=mesh) Object.DestroyImmediate(filter.sharedMesh);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void FitsRotatedSaddleDespiteOutlierAndKeepsMeshChannels()
        {
            var preview=UnityPatchFit.Preview(root,Request.ToString());
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreEqual(6,preview["fit"]["coefficients"].Count());
            Assert.Less((float)preview["fit"]["rmsAfter"],0.1f*(float)preview["fit"]["rmsBefore"]);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var next=filter.sharedMesh;
            Assert.Less(next.vertices[Middle].magnitude,0.005f);
            Assert.AreEqual(mesh.vertices[0],next.vertices[0]);
            Assert.Less((mesh.vertices[Middle+1]-next.vertices[Middle+1]).magnitude,0.0001f);
            CollectionAssert.AreEqual(mesh.uv,next.uv);
            CollectionAssert.AreEqual(mesh.colors,next.colors);
            CollectionAssert.AreEqual(mesh.triangles,next.triangles);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void ExplicitNormalAndLiftUseCompactRadialFalloff()
        {
            var points=mesh.vertices;
            points[Middle]=Vector3.zero;
            mesh.vertices=points;
            var normal=rotation*Vector3.forward;
            var request=Request;
            request["normal"]=new JArray(normal.x,normal.y,normal.z);
            request["offset"]=0.1;
            request["strength"]=0.5;
            var preview=UnityPatchFit.Preview(root,request.ToString());
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var result=filter.sharedMesh.vertices;
            foreach (int i in new[] {Middle,Middle+1,Middle+2,Middle+3,Middle+4})
            {
                float weight=Mathf.Max(0,1-points[i].sqrMagnitude/(0.85f*0.85f));
                var expected=points[i]+normal*(weight*weight*0.05f);
                Assert.Less((result[i]-expected).magnitude,0.00001f);
            }
        }

        [Test]
        public void StalePreviewAndRankDeficientFitDoNotWrite()
        {
            var preview=UnityPatchFit.Preview(root,Request.ToString());
            mesh.vertices=mesh.vertices.Select(p=>new Vector3(p.x,p.y,0)).ToArray();
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)preview["ticket"]));
            var edgeOn=Request;
            edgeOn["normal"]=new JArray(1,0,0);
            Assert.Throws<ArgumentException>(()=>UnityPatchFit.Preview(root,edgeOn.ToString()));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
