using NUnit.Framework;
using SceneReplay.Unity;
using SceneReplay.Unity.Editor;
using UnityEngine;
using UnityEditor;

namespace SceneReplay.LowPoly.Tests
{
    public sealed class GeometryEditTests
    {
        private readonly LowPolyModelGenerator generator = new();
        private ShapeDefinition definition;
        private GameObject root;
        [System.Serializable] private class Preview { public string ticket = ""; }

        [SetUp]
        public void SetUp()
        {
            var group = new ShapeNode("house", "House", ShapeTypes.Group);
            var roof = new ShapeNode("roof", "Roof", LowPolyShapeTypes.Frustum) { MirrorAxis = ShapeMirrorAxis.X };
            roof.Parameters["bottomDepth"] = 1.4f;
            group.Add(roof);
            group.Add(new ShapeNode("wall", "Wall", LowPolyShapeTypes.Cube));
            definition = new ShapeDefinition("House", group);
            root = generator.Generate(definition);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        private MeshFilter Filter(int index = 0) => root.transform.GetChild(index).GetComponent<MeshFilter>();
        private string Stage(string edit) => JsonUtility.FromJson<Preview>(
            UnityGeometryEdit.Run(root, "{'edits':[" + edit + "]}")).ticket;
        private const string Widen = "{'nodeId':'roof','parameters':{'topWidth':2}}";

        [Test]
        public void MixedBatchChangesTopologyAndIsReversible()
        {
            var old = Filter(2).sharedMesh;
            string ticket = Stage(Widen + ",{'nodeId':'wall','type':'lowpoly/wedge'}");
            Assert.AreEqual(3, UnityEditPreview.Apply(root, ticket));
            Assert.AreNotSame(old, Filter(2).sharedMesh);
            Undo.PerformUndo();
            Assert.AreSame(old, Filter(2).sharedMesh);
            StringAssert.Contains("lowpoly/cube", UnityGeometryEdit.Run(root, "{'nodeId':'wall'}"));
        }

        [Test]
        public void SwapPreservesObjectsMaterialAndManualPlacementThroughUndoRedo()
        {
            var filter = Filter();
            var old = filter.sharedMesh;
            var wall = Filter(2).sharedMesh;
            var material = filter.GetComponent<Renderer>().sharedMaterial;
            var collider = filter.gameObject.AddComponent<MeshCollider>();
            collider.sharedMesh = old;
            var token = Stage(Widen);
            Assert.AreSame(old, filter.sharedMesh);
            filter.transform.localPosition = Vector3.up;
            Assert.AreEqual(2, UnityEditPreview.Apply(root, token));
            Assert.AreSame(filter, Filter());
            Assert.AreSame(material, filter.GetComponent<Renderer>().sharedMaterial);
            Assert.AreSame(wall, Filter(2).sharedMesh);
            Assert.AreEqual(Vector3.up, filter.transform.localPosition);
            Assert.AreEqual(2, filter.sharedMesh.bounds.size.x, 0.001f);
            Assert.AreEqual(1.4f, filter.sharedMesh.bounds.size.z, 0.001f);
            Assert.AreSame(filter.sharedMesh, Filter(1).sharedMesh);
            Assert.AreSame(filter.sharedMesh, collider.sharedMesh);
            Undo.PerformUndo();
            Assert.AreSame(old, filter.sharedMesh);
            Assert.AreSame(old, collider.sharedMesh);
            Undo.PerformRedo();
            Assert.AreEqual(2, Filter(1).sharedMesh.bounds.size.x, 0.001f);
            StringAssert.Contains("topWidth", UnityGeometryEdit.Run(root, "{'nodeId':'roof.mirror-x'}"));
        }

        [Test]
        public void GeometrySurvivesRepeatedRegenerationAndRejectsConflict()
        {
            UnityEditPreview.Apply(root, Stage(Widen));
            for (int i = 0; i < 2; i++)
                root = generator.Regenerate(root.GetComponent<UnityShapeModel>(), definition);
            Assert.AreEqual(2, Filter().sharedMesh.bounds.size.x, 0.001f);
            Assert.IsFalse(definition.Root.Children[0].Parameters.ContainsKey("topWidth"));
            definition.Root.Children[0].Parameters["topWidth"] = 3;
            Assert.Throws<UnityShapeGenerationException>(() => generator.Regenerate(root.GetComponent<UnityShapeModel>(), definition));
            Assert.AreEqual(2, Filter().sharedMesh.bounds.size.x, 0.001f);
        }

        [TestCase("{'nodeId':'roof','type':'lowpoly/extruded-profile','profile':[{'x':0,'y':0},{'x':1,'y':0},{'x':0,'y':1}],'parameters':{'profileDepth':0.7}}")]
        [TestCase("{'nodeId':'roof','type':'lowpoly/lathe-profile','profile':[{'x':1,'y':0},{'x':0.5,'y':1}],'parameters':{'radialSegments':16}}")]
        [TestCase("{'nodeId':'roof','type':'lowpoly/profile-sweep','profile':[{'x':0,'y':0},{'x':1,'y':0},{'x':0,'y':1}],'path':[{'x':0,'y':0,'z':0},{'x':0,'y':0,'z':2}]}")]
        [TestCase("{'nodeId':'roof','type':'lowpoly/profile-loft','profile':[{'x':0,'y':0},{'x':1,'y':0},{'x':0,'y':1}],'profileSections':[{'z':0,'scale':{'x':1,'y':1},'offset':{'x':0,'y':0}},{'z':2,'scale':{'x':0.5,'y':1},'offset':{'x':0,'y':0}}]}")]
        [TestCase("{'nodeId':'roof','type':'lowpoly/profile-cage','profileCageSections':[{'z':0,'profile':[{'x':0,'y':0},{'x':1,'y':0},{'x':0,'y':1}]},{'z':1,'profile':[{'x':0,'y':0},{'x':1,'y':0},{'x':0,'y':2}]}]}")]
        public void CompilesRealProfileGeometry(string edit)
        {
            var before = Filter().sharedMesh;
            UnityEditPreview.Apply(root, Stage(edit));
            Assert.AreNotSame(before, Filter().sharedMesh);
            StringAssert.DoesNotContain("lowpoly/frustum", UnityModelInventory.Query(root, "roof"));
            Assert.Greater(Filter().sharedMesh.vertexCount, 0);
            Assert.AreSame(Filter(1).sharedMesh, Filter().sharedMesh);
        }

        [TestCase("{'nodeId':'wall','parameters':{'bad':1}}")]
        [TestCase("{'nodeId':'roof.mirror-x','parameters':{'topDepth':1}}")]
        [TestCase("{'nodeId':'wall','type':'lowpoly/frustum','parameters':{'bottomWidth':0}}")]
        public void InvalidSecondEditNeverMutatesFirst(string second)
        {
            var before = Filter().sharedMesh;
            Assert.Throws<System.ArgumentException>(() => Stage(Widen + "," + second));
            Assert.AreSame(before, Filter().sharedMesh);
        }

        [Test]
        public void ChangedMeshRejectsStalePreview()
        {
            var old = Filter().sharedMesh;
            string token = Stage(Widen);
            Filter(1).sharedMesh = Filter(2).sharedMesh;
            Assert.Throws<System.InvalidOperationException>(() => UnityEditPreview.Apply(root, token));
            Assert.AreSame(old, Filter().sharedMesh);
        }
    }
}
