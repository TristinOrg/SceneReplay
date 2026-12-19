using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class ProfileRecoveryTests
    {
        private GameObject root, rebuilt;
        private Mesh source;
        private UnityEngine.Object previous;

        [SetUp]
        public void Setup()
        {
            previous = UnityEditor.Selection.activeObject;
            root = new GameObject("Merged",typeof(MeshFilter),typeof(MeshRenderer));
            root.GetComponent<MeshFilter>().sharedMesh = source = new Mesh();
        }

        [TearDown]
        public void Cleanup()
        {
            UnityEditor.Selection.activeObject = previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(source);
            if (rebuilt != null) Object.DestroyImmediate(rebuilt);
        }

        private void Prism()
        {
            var outline = new[] { new Vector2(0,0),new Vector2(2,0),new Vector2(2,1),
                new Vector2(1,1),new Vector2(1,2),new Vector2(0,2) };
            var q = Quaternion.Euler(21,33,13);
            source.vertices = new[] { -0.3f,0.3f }.SelectMany(z => outline.Select(p =>
                q*new Vector3(p.x,p.y,z)+Vector3.right*2)).ToArray();
            var cap = new[] { 0,1,3,1,2,3,0,3,5,3,4,5 };
            var sides = Enumerable.Range(0,6).SelectMany(i =>
            {
                int j = (i+1)%6;
                return new[] { i,j,j+6,i,j+6,i+6 };
            });
            source.triangles = cap.Reverse().Concat(cap.Select(i => i+6)).Concat(sides).ToArray();
        }

        [Test]
        public void RotatedConcavePrismRecoversOutlineAndDepth()
        {
            Prism();
            var fit = UnityPrimitiveFit.Run(root,report:true)["parts"][0];
            Assert.AreEqual("lowpoly/extruded-profile",(string)fit["type"],fit.ToString());
            Assert.AreEqual(6,(int)fit["points"]);
            Assert.AreEqual(0.6f,(float)fit["parameters"]["profileDepth"],0.0001f);
            rebuilt = UnitySceneAssets.Create(UnityPrimitiveFit.Run(root).ToString());
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var points = filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();
            foreach (var p in source.vertices) Assert.Less(points.Min(v => (p-v).magnitude),0.0001f);
        }

        [Test]
        public void MissingCapCannotBecomeSolid()
        {
            Prism();
            source.triangles = source.triangles.Skip(3).ToArray();
            Assert.Throws<ArgumentException>(() => UnityPrimitiveFit.Run(root));
        }
    }
}
