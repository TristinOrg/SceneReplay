using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class ResidualRegionTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void PreserveInvalidIndicesWithoutPollutingHealthyRegions(bool onlyInvalid)
        {
            var root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var filter=root.GetComponent<MeshFilter>();
            var mesh=Object.Instantiate(filter.sharedMesh);
            var triangle=new[]{1,1,2};
            mesh.triangles=onlyInvalid?triangle:mesh.triangles.Concat(triangle).ToArray();
            filter.sharedMesh=mesh;
            var before=mesh.triangles;
            var previous=Selection.activeObject;
            try
            {
                Assert.Throws<ArgumentException>(()=>UnityMeshRegions.Inspect(root));
                var scan=UnitySemanticScan.Run(root,new JObject());
                Assert.AreEqual(onlyInvalid?0:2,(int)scan["total"]);
                string id="m0.raw";
                if (onlyInvalid)
                    StringAssert.Contains("no usable faces",(string)scan["skipped"][0]["reason"]);
                else
                {
                    var info=scan["parts"].Last;
                    Assert.AreEqual("unknown",(string)info["role"]);
                    Assert.AreEqual("original",(string)info["route"]);
                    Assert.AreEqual("zero-area source triangles",(string)info["reason"]);
                    Assert.AreEqual(1,(int)info["triangles"]);
                    Assert.AreEqual(id,(string)info["residualId"]);
                }
                var hybrid=UnityHybridRecovery.Create(root);
                try
                {
                    Assert.AreEqual(onlyInvalid?0:1,(int)hybrid["parametric"]);
                    var model=Selection.activeGameObject.GetComponent<UnityShapeModel>();
                    Assert.IsTrue(model.TryGetTransform(id,out var raw));
                    var retained=raw.GetComponent<MeshFilter>().sharedMesh;
                    CollectionAssert.AreEqual(triangle,retained.triangles);
                    CollectionAssert.AreEqual(mesh.uv,retained.uv);
                    CollectionAssert.AreEqual(before,mesh.triangles);
                }
                finally { Undo.PerformUndo(); }
            }
            finally
            {
                Selection.activeObject=previous;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
