using System;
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
    public sealed class SurfaceStyleTests
    {
        private GameObject root;
        private MeshFilter filter;
        private MeshRenderer renderer;
        private Material jacket,donor;
        private Texture2D texture;
        private Mesh mesh;

        [SetUp]
        public void Setup()
        {
            root=new GameObject("jacket",typeof(MeshFilter),typeof(MeshRenderer));
            filter=root.GetComponent<MeshFilter>();
            renderer=root.GetComponent<MeshRenderer>();
            mesh=new Mesh { vertices=new[]{Vector3.zero,Vector3.right,Vector3.up,
                Vector3.right,Vector3.right+Vector3.up,Vector3.up} };
            mesh.subMeshCount=2;
            mesh.SetTriangles(new[]{0,1,2},0);
            mesh.SetTriangles(new[]{3,4,5},1);
            mesh.RecalculateNormals();
            mesh.SetUVs(0,mesh.vertices.Select(p=>new Vector4(p.x,p.y,0.5f,0.8f)).ToList());
            mesh.uv2=mesh.vertices.Select(v=>(Vector2)v).ToArray();
            filter.sharedMesh=mesh;
            var shader=Shader.Find("Standard");
            jacket=new Material(shader) { color=new Color(1,1,1,0.3f) };
            texture=new Texture2D(2,2);
            donor=new Material(shader) { mainTexture=texture };
            renderer.sharedMaterials=new[]{jacket,donor};
        }

        [TearDown]
        public void Release()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(jacket);
            Object.DestroyImmediate(donor);
            Object.DestroyImmediate(texture);
            Object.DestroyImmediate(mesh);
        }

        private JObject Preview(string request)=>UnitySurfaceStyle.Run(root,JObject.Parse(request));

        [Test]
        public void AlbedoTextureAndUvAreCopiedPerSlotInOneUndo()
        {
            var plan=Preview("{'slot':0,'color':'#00FF00','texture':{'fromSlot':1,'tiling':[2,3]},'uv':{'rotation':90}}");
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(jacket,renderer.sharedMaterial);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var style=renderer.sharedMaterial;
            Assert.AreNotSame(jacket,style);
            Assert.AreEqual(new Color(0,1,0,0.3f),style.color);
            Assert.AreSame(texture,style.mainTexture);
            Assert.AreEqual(new Vector2(2,3),style.mainTextureScale);
            Assert.AreSame(donor,renderer.sharedMaterials[1]);
            Assert.IsNull(jacket.mainTexture);
            var points=new List<Vector4>();
            filter.sharedMesh.GetUVs(0,points);
            Assert.AreEqual(1,points[0].x,1e-5);
            Assert.AreEqual(0,points[0].y,1e-5);
            Assert.AreEqual(0.5f,points[0].z);
            Assert.AreEqual(0.8f,points[0].w);
            Assert.AreEqual(new Vector4(1,0,0.5f,0.8f),points[3]);
            CollectionAssert.AreEqual(mesh.uv2,filter.sharedMesh.uv2);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(jacket,renderer.sharedMaterial);
        }

        [Test]
        public void EditedMaterialCanBeSavedWithoutMutatingOtherMaterials()
        {
            var plan=Preview("{'color':'#102030'}");
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var transient=renderer.sharedMaterial;
            var report=UnityGeneratedModelAssetStore.PersistSelection(root);
            try
            {
                Assert.IsTrue(AssetDatabase.Contains(renderer.sharedMaterial));
                Assert.AreEqual("102030",ColorUtility.ToHtmlStringRGB(renderer.sharedMaterial.color));
                Assert.AreSame(donor,renderer.sharedMaterials[1]);
                Assert.AreEqual(1,(int)report["materials"]);
                Assert.AreEqual(0,(int)UnityGeneratedModelAssetStore.PersistSelection(root)["changed"]);
                Undo.PerformUndo();
                Assert.AreSame(transient,renderer.sharedMaterial);
                Undo.PerformUndo();
                Assert.AreSame(jacket,renderer.sharedMaterial);
            }
            finally
            {
                AssetDatabase.DeleteAsset((string)report["materialAsset"]);
                AssetDatabase.DeleteAsset((string)report["asset"]);
            }
        }

        [Test]
        public void SharedUvAndStaleMaterialAreRejected()
        {
            mesh.SetTriangles(new[]{1,4,5},1);
            Assert.Throws<ArgumentException>(()=>Preview("{'slot':0,'uv':{'scale':[2,1]}}"));
            var plan=Preview("{'color':'#112233'}");
            jacket.color=Color.gray;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(jacket,renderer.sharedMaterial);
        }

        [TestCase("{'color':'red'}")]
        [TestCase("{'slot':4,'color':'#010203'}")]
        [TestCase("{'uv':{'scale':[0,2]}}")]
        [TestCase("{'uv':{'channel':4,'offset':[1,2]}}")]
        [TestCase("{'texture':{'fromSlot':9}}")]
        public void InvalidStyleFailsBeforeCommit(string request)
        {
            Assert.Throws<ArgumentException>(()=>Preview(request));
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(jacket,renderer.sharedMaterial);
        }
    }
}
