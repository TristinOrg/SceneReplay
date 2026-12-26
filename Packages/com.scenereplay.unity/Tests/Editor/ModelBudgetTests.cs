using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class ModelBudgetTests
    {
        private GameObject root;
        private MeshFilter a,b;
        private Mesh first,second;
        private MeshCollider ca,cb;
        private Material replacement;

        [SetUp]
        public void Create()
        {
            root=new GameObject("Duplicates");
            MeshFilter Part(string name,out Mesh original,out MeshCollider collider)
            {
                var obj=GameObject.CreatePrimitive(PrimitiveType.Cube);
                obj.name=name;
                obj.transform.SetParent(root.transform,false);
                var filter=obj.GetComponent<MeshFilter>();
                filter.sharedMesh=original=Object.Instantiate(filter.sharedMesh);
                collider=obj.AddComponent<MeshCollider>();
                collider.sharedMesh=original;
                return filter;
            }
            a=Part("A",out first,out ca);
            b=Part("B",out second,out cb);
            b.transform.position=2*Vector3.right;
        }

        [TearDown]
        public void Destroy()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(first);
            Object.DestroyImmediate(second);
            if (replacement!=null) Object.DestroyImmediate(replacement);
        }

        private JObject Run(string json="{'action':'deduplicate'}")=>UnityModelBudget.Run(root,JObject.Parse(json));

        [Test]
        public void MeasureSubmissionsAndGateAgainstExplicitLimits()
        {
            var report=Run("{'maxTriangles':23,'maxVertices':0,'maxDraws':2,'maxMaterials':1,'maxUniqueBytes':1}");
            Assert.IsFalse((bool)report["passed"]);
            Assert.AreEqual(3,((JArray)report["failures"]).Count);
            Assert.AreEqual(24,(long)report["metrics"]["triangles"]);
            Assert.AreEqual(2*first.vertexCount,(long)report["metrics"]["vertices"]);
            Assert.AreEqual(2,(int)report["metrics"]["draws"]);
            Assert.AreEqual(1,(int)report["metrics"]["materials"]);
            Assert.IsNull(report["ticket"]);
            Assert.AreEqual((long)report["metrics"]["uniqueBytes"]/2,(long)report["potentialBytes"]);
            b.gameObject.SetActive(false);
            Assert.AreEqual(1,(int)Run("{}")["metrics"]["renderers"]);
            Assert.AreEqual(2,(int)Run("{'includeInactive':true}")["metrics"]["renderers"]);
            Assert.Throws<ArgumentException>(()=>Run("{'maxDraws':-1}"));
            Assert.Throws<ArgumentException>(()=>Run("{'maxTriangles':0.5}"));
        }

        [Test]
        public void PreviewSharesExactBuffersAndLinkedCollidersWithOneUndo()
        {
            var before=Run();
            Assert.AreSame(first,a.sharedMesh);
            Assert.AreSame(second,b.sharedMesh);
            Assert.AreSame(second,cb.sharedMesh);
            Assert.AreEqual(1,(int)before["duplicates"]);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)before["ticket"]));
            Assert.AreSame(a.sharedMesh,b.sharedMesh);
            Assert.AreSame(ca.sharedMesh,cb.sharedMesh);
            var after=Run();
            Assert.AreEqual(0,(int)after["duplicates"]);
            Assert.IsNull(after["ticket"]);
            Assert.AreEqual(24,(long)after["metrics"]["triangles"]);
            Assert.AreEqual((long)before["projectedUniqueBytes"],(long)after["metrics"]["uniqueBytes"]);
            Assert.AreEqual(2,(long)after["metrics"]["draws"]);
            Undo.PerformUndo();
            Assert.AreSame(first,a.sharedMesh);
            Assert.AreSame(second,b.sharedMesh);
            Assert.AreSame(second,cb.sharedMesh);
        }

        [TestCase("vertices")]
        [TestCase("uv")]
        [TestCase("submeshes")]
        [TestCase("bounds")]
        [TestCase("material")]
        [TestCase("collider")]
        public void SimilarSurfacesWithDifferentInputsAreProtected(string field)
        {
            switch (field)
            {
                case "vertices":
                    var vertices=second.vertices;
                    vertices[0]*=0.99f;
                    second.vertices=vertices;
                    break;
                case "uv":
                    var uv=second.uv;
                    uv[0].x+=0.01f;
                    second.uv=uv;
                    break;
                case "submeshes":
                    var indices=second.triangles;
                    Array.Reverse(indices);
                    second.triangles=indices;
                    break;
                case "bounds": second.bounds=new Bounds(Vector3.zero,Vector3.one*2); break;
                case "material":
                    var renderer=b.GetComponent<MeshRenderer>();
                    renderer.sharedMaterial=replacement=new Material(renderer.sharedMaterial);
                    break;
                case "collider": cb.sharedMesh=first; break;
            }
            Assert.IsNull(Run()["ticket"]);
            Assert.AreSame(second,b.sharedMesh);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChangedColliderOrInPlaceGeometryInvalidatesWholePreview(bool collider)
        {
            var plan=Run();
            Assert.IsNotNull(plan["ticket"]);
            if (collider) cb.enabled=false;
            else
            {
                var uv=second.uv;
                uv[1].x+=0.15f;
                second.uv=uv;
            }
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(first,a.sharedMesh);
            Assert.AreSame(second,b.sharedMesh);
            Assert.AreSame(second,cb.sharedMesh);
        }
    }
}
