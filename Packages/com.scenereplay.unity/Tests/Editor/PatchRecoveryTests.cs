using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using SceneReplay.Unity.Editor;
using Newtonsoft.Json.Linq;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class PatchRecoveryTests
    {
        private Mesh mesh;
        private MeshFilter filter;
        private GameObject root;
        private JObject Inspect()=>UnityPatchRecovery.Run(root,JObject.Parse("{'action':'inspect','normal':[0,0,1],'tolerance':0.00002}"));
        private JObject Preview(string fields)=>UnityPatchRecovery.Run(root,JObject.Parse(
            "{'action':'preview','normal':[0,0,1],'tolerance':0.00002,"+fields+"}"));
        private const string Handle="'controls':[{'at':[1,1],'offset':0.2}]";

        [SetUp]
        public void SetUp()
        {
            root=new GameObject("Curved panel",typeof(MeshFilter),typeof(MeshRenderer),typeof(MeshCollider));
            filter=root.GetComponent<MeshFilter>();
            mesh=new Mesh();
            var vertices=Enumerable.Range(0,81).Select(i=>
            {
                float x=(i%9)/8f,y=(i/9)/8f;
                return new Vector3(x,y,0.2f*(x*x-y*y)+0.1f*x*y);
            }).ToArray();
            mesh.vertices=vertices;
            mesh.triangles=Enumerable.Range(0,72).Where(i=>i%9<8).SelectMany(i=>new[]{i,i+1,i+9,i+1,i+10,i+9}).ToArray();
            mesh.uv=vertices.Select(v=>new Vector2(v.x,v.y)).ToArray();
            filter.sharedMesh=mesh;
            root.GetComponent<MeshCollider>().sharedMesh=mesh;
        }

        [TearDown]
        public void TearDown()
        {
            if (filter.sharedMesh!=mesh) Object.DestroyImmediate(filter.sharedMesh);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void RecoversSaddleAndMovesOnlyInteriorWithMeasuredControl()
        {
            var fit=Inspect();
            Assert.AreEqual(2,(int)fit["degree"]);
            Assert.AreEqual(9,fit["controls"].Count());
            Assert.AreEqual(32,(int)fit["pinned"]);
            Assert.Less((double)fit["maxError"],1e-6);
            var preview=Preview(Handle);
            Assert.AreSame(mesh,filter.sharedMesh);
            Inspect();
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var edited=filter.sharedMesh;
            Assert.AreSame(edited,root.GetComponent<MeshCollider>().sharedMesh);
            CollectionAssert.AreEqual(mesh.uv,edited.uv);
            Assert.AreEqual(0.05f,edited.vertices[40].z-mesh.vertices[40].z,1e-6f);
            for (int i=0;i<81;i++)
                if (i%9==0 || i%9==8 || i<9 || i>=72) Assert.AreEqual(mesh.vertices[i],edited.vertices[i]);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(mesh,root.GetComponent<MeshCollider>().sharedMesh);
        }

        [Test]
        public void DiscoveryReturnsAReproducibleRecipeAndLeavesSelectionAlone()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            var report=UnityPatchRecovery.Run(root,new JObject { ["action"]="discover" });
            Assert.IsTrue((bool)report["available"]);
            Assert.LessOrEqual((int)report["attempts"],144);
            var recipe=(JObject)report["patch"]["recipe"];
            var info=UnityPatchRecovery.Run(root,JObject.Parse(recipe.ToString()));
            Assert.IsTrue((bool)info["withinTolerance"]);
            Assert.AreEqual((int)report["patch"]["samples"],(int)info["samples"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            recipe["action"]="preview";
            recipe["controls"]=new JArray(new JObject { ["at"]=new JArray(1,1),["offset"]=0.01 });
            var trial=UnityPatchRecovery.Run(root,recipe);
            UnityEditPreview.Apply(root,(string)trial["ticket"]);
            Assert.AreNotSame(mesh,filter.sharedMesh);
            Undo.PerformUndo();
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void DiscoveryNeverRelaxesTheTolerance()
        {
            var report=UnityPatchRecovery.Run(root,new JObject { ["action"]="discover",["tolerance"]=0 });
            Assert.IsFalse((bool)report["available"]);
            Assert.AreEqual(0,(int)report["qualified"]);
            Assert.IsNull(report["ticket"]);
        }

        [Test]
        public void PromotesToCubicOnlyWhenNeeded()
        {
            mesh.vertices=mesh.vertices.Select(v=>v+Vector3.forward*(0.3f*v.x*v.x*v.x)).ToArray();
            var fit=Inspect();
            Assert.AreEqual(3,(int)fit["degree"]);
            Assert.AreEqual(16,fit["controls"].Count());
            Assert.Less((double)fit["maxError"],1e-5);
        }

        [Test]
        public void RejectsUnderfittingAndAllowsExplicitNoiseRemoval()
        {
            var p=mesh.vertices;
            p[40].z+=0.02f;
            mesh.vertices=p;
            Assert.IsFalse((bool)Inspect()["withinTolerance"]);
            Assert.Throws<ArgumentException>(()=>Preview(Handle));
            var trial=UnityPatchRecovery.Run(root,JObject.Parse("{'action':'preview','normal':[0,0,1],'tolerance':0.03,'refit':1}"));
            UnityEditPreview.Apply(root,(string)trial["ticket"]);
            Assert.Less(filter.sharedMesh.vertices[40].z,p[40].z-0.01f);
            Undo.PerformUndo();
        }

        [TestCase("'normal':[0,0,0]")]
        [TestCase("'controls':[{'at':[3,0],'offset':0.1}]")]
        [TestCase("'controls':[{'at':[0,0],'offset':0.1},{'at':[0,0],'offset':0.1}]")]
        [TestCase("'maxDisplacement':0.01,'controls':[{'at':[1,1],'offset':0.2}]")]
        [TestCase("'radius':0.001")]
        public void RejectsUnsafeInputs(string fields)
        {
            Assert.Throws<ArgumentException>(()=>Preview(fields));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void RejectsStaleSource()
        {
            var preview=Preview(Handle);
            mesh.uv2=mesh.uv;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)preview["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
