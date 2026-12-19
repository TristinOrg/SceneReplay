using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class SweepSectionRecoveryTests
    {
        private GameObject source, rebuilt;
        private Object previous;

        [SetUp]
        public void SetUp() => previous = Selection.activeObject;

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = previous;
            if (source != null) Object.DestroyImmediate(source);
            if (rebuilt != null) Object.DestroyImmediate(rebuilt);
        }

        private void MakeDuct(bool notched)
        {
            var node = new ShapeNode("duct","Duct","lowpoly/profile-sweep");
            node.Profile.Add(new(-0.12f,-0.08f));
            node.Profile.Add(new(0.13f,-0.08f));
            node.Profile.Add(new(0.13f,0.1f));
            if (notched)
            {
                node.Profile.Add(new(0.05f,0.1f));
                node.Profile.Add(new(0.05f,-0.025f));
                node.Profile.Add(new(-0.03f,-0.025f));
                node.Profile.Add(new(-0.03f,0.1f));
            }
            node.Profile.Add(new(-0.12f,0.1f));
            node.Path.Add(new(0,0,0));
            node.Path.Add(new(0,1,0));
            node.Path.Add(new(0.4f,1.8f,0.2f));
            node.Path.Add(new(1.4f,2,0.4f));
            node.Path.Add(new(2,2.2f,1.3f));
            source = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Duct",node)));
        }

        [TestCase(false,4)]
        [TestCase(true,8)]
        public void BentPolygonSectionsRemainEditableAfterFitting(bool notched,int points)
        {
            MakeDuct(notched);
            var row = UnityPrimitiveFit.Run(source,report:true)["parts"][0];
            Assert.AreEqual("lowpoly/profile-sweep",(string)row["type"],row.ToString());
            Assert.AreEqual(points,(int)row["points"]);
            Assert.AreEqual(5,row["path"].Count());
            rebuilt = UnitySceneAssets.Create(UnityPrimitiveFit.Run(source).ToString());
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var actual = filter.sharedMesh.vertices;
            foreach (var p in source.GetComponentInChildren<MeshFilter>().sharedMesh.vertices)
                Assert.Less(actual.Min(q => (q-p).magnitude),0.0001f);

            var before = filter.sharedMesh;
            var plan = JObject.Parse(UnityGeometryEdit.Run(rebuilt,
                "{'edits':[{'nodeId':'r0','coordinates':{'/path/1/z':0.12}}]}"));
            UnityEditPreview.Apply(rebuilt,(string)plan["ticket"]);
            Assert.AreNotSame(before,filter.sharedMesh);
            Undo.PerformUndo();
            Assert.AreSame(before,filter.sharedMesh);
        }

        [Test]
        public void DistortedSectionIsNotReportedAsAConstantSweep()
        {
            MakeDuct(true);
            var filter = source.GetComponentInChildren<MeshFilter>();
            var mesh = Object.Instantiate(filter.sharedMesh);
            try
            {
                var points = mesh.vertices;
                var corner = points[2];
                for (int i=0;i<points.Length;i++)
                    if (points[i].Equals(corner)) points[i] += Vector3.right*0.04f;
                mesh.vertices = points;
                mesh.RecalculateBounds();
                filter.sharedMesh = mesh;
                var row = UnityPrimitiveFit.Run(source,report:true)["parts"][0];
                Assert.IsTrue((bool)row["closed"]);
                Assert.IsFalse(row["candidates"].Any(c => (string)c["type"]=="lowpoly/profile-sweep"));
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
