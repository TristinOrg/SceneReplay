using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class MeshRegionTests
    {
        private GameObject root;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void Setup()
        {
            previous = Selection.activeObject;
            root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var filter = root.GetComponent<MeshFilter>();
            mesh = new Mesh();
            mesh.CombineMeshes(new[] { Vector3.zero, Vector3.one }.Select(p => new CombineInstance
                { mesh = filter.sharedMesh, transform = Matrix4x4.Translate(p) }).ToArray(), false);
            filter.sharedMesh = mesh;
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject = previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void HardEdgesWeldButCornerContactDoesNot()
        {
            var scan = UnityMeshRegions.Inspect(root);
            Assert.AreEqual(2, (int)scan["total"]);
            Assert.AreEqual(12, (int)scan["regions"][0]["triangles"]);
            Assert.AreEqual(1, (int)scan["regions"][1]["slots"][0]);
            Assert.IsTrue(JToken.DeepEquals(scan, UnityMeshRegions.Inspect(root)));
        }

        [Test]
        public void SplitCompactsChannelsAndUndoesWithoutTouchingSource()
        {
            UnityMeshRegions.Split(root);
            var created = Selection.activeGameObject;
            Assert.AreEqual(2, created.transform.childCount);
            foreach (var filter in created.GetComponentsInChildren<MeshFilter>())
            {
                Assert.AreEqual(mesh.vertexCount / 2, filter.sharedMesh.vertexCount);
                Assert.AreEqual(mesh.uv.Length / 2, filter.sharedMesh.uv.Length);
                Assert.AreEqual(Vector3.one, filter.sharedMesh.bounds.size);
            }
            Undo.PerformUndo();
            Assert.IsTrue(created == null);
            Assert.AreSame(mesh, root.GetComponent<MeshFilter>().sharedMesh);
        }
    }
}
