using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class MeshContactTests
    {
        private GameObject root;
        private Mesh first, second;
        private Mesh Add(Vector3 a, Vector3 b, Vector3 c)
        {
            var part = new GameObject("Panel", typeof(MeshFilter), typeof(MeshRenderer));
            part.transform.SetParent(root.transform);
            var mesh = new Mesh { vertices = new[] { a, b, c }, triangles = new[] { 0, 1, 2 } };
            part.GetComponent<MeshFilter>().sharedMesh = mesh;
            return mesh;
        }

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Test");
            first = Add(Vector3.zero, Vector3.right * 2, Vector3.up * 2);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(first);
            if (second != null) Object.DestroyImmediate(second);
        }

        private JObject Scan() => JObject.Parse(UnityMeshContacts.Scan(root));

        [Test]
        public void PointContactAcrossTwoStraddledPlanesIsNotPenetration()
        {
            second = Add(new(0.5f,1.5f,-1),new(0.5f,1.5f,1),new(0.5f,2.5f,0));
            var pair = Scan()["pairs"][0];
            Assert.AreEqual(1,(int)pair["contactPairs"]);
            Assert.AreEqual(0,(int)pair["transversePairs"]);
        }

        [Test]
        public void ReportsClosedSolidContainmentSeparatelyFromSurfaceContact()
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.transform.SetParent(root.transform);
            box.transform.localScale = Vector3.one * 6;
            var firstPair = Scan()["pairs"][0];
            Assert.AreEqual(0, (int)firstPair["contactPairs"]);
            Assert.IsNotEmpty((string)firstPair["possiblyEnclosed"]);
        }

        [Test]
        public void RejectsFalsePositiveCoplanarBounds()
        {
            second = Add(new(2,2,0), new(2,0.5f,0), new(0.5f,2,0));
            var result = Scan();
            Assert.AreEqual(1, (int)result["broadPairs"]);
            Assert.AreEqual(0, (int)result["total"]);
        }

        [Test]
        public void CoplanarTouchIsNotACrossing()
        {
            second = Add(Vector3.right, Vector3.up, Vector3.one - Vector3.forward);
            var result = Scan();
            Assert.AreEqual(1, (int)result["total"]);
            Assert.AreEqual(0, (int)result["pairs"][0]["transversePairs"]);
        }

        [Test]
        public void DetectsCrossingInRotatedAndReflectedCoordinates()
        {
            second = Add(new(0.5f,0.5f,-1), new(0.5f,0.5f,1), new(0.5f,2.5f,0));
            root.transform.rotation = Quaternion.Euler(15, 37, -12);
            root.transform.localScale = new Vector3(-2, 3, 1);
            Assert.AreEqual(1, (int)Scan()["pairs"][0]["transversePairs"]);
            root.transform.GetChild(1).position += Vector3.up * 10;
            Assert.AreEqual(0, (int)Scan()["total"]);
        }

        [Test]
        public void InvalidGeometryAndFocusDoNotReportFalseSuccess()
        {
            Assert.Throws<System.ArgumentException>(() => UnityMeshContacts.Scan(root, focus: "missing"));
            second = Add(Vector3.zero, Vector3.zero, Vector3.zero);
            Assert.Throws<System.ArgumentException>(() => Scan());
        }
    }
}
