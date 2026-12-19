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

        [System.Serializable] private class Saved { public string revision = ""; }
        private readonly System.Collections.Generic.List<string> created = new();

        private string Save()
        {
            string revision = JsonUtility.FromJson<Saved>(UnityModelHistory.Save(root, "checkpoint")).revision;
            created.Add(revision);
            return revision;
        }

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
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            foreach (var key in created)
                System.IO.File.Delete(System.IO.Path.Combine("UserSettings", "SceneReplayHistory", key + ".json"));
            created.Clear();
        }

        private MeshFilter Filter(int index = 0) => root.transform.GetChild(index).GetComponent<MeshFilter>();
        private string Stage(string edit) => JsonUtility.FromJson<Preview>(
            UnityGeometryEdit.Run(root, "{'edits':[" + edit + "]}")).ticket;
        private const string Widen = "{'nodeId':'roof','parameters':{'topWidth':2}}";

        private const string ResizeAndFit = "{'edits':[{'nodeId':'roof','parameters':{'topWidth':2}}]," +
            "'fit':{'anchor':'roof','maxCorrection':1}}";

        [Test]
        public void SparseEditChangesOnlySpecifiedProfileCoordinateAndReplays()
        {
            const string triangle = "{'nodeId':'roof','type':'lowpoly/extruded-profile','profile':" +
                "[{'x':0,'y':0},{'x':1,'y':0},{'x':0,'y':1}]}";
            UnityEditPreview.Apply(root, Stage(triangle));
            string query = "{'nodeId':'roof','coordinates':['/profile/2/y','/profile/1/x']}";
            string initial = UnityGeometryEdit.Run(root, query);
            string report = UnityGeometryEdit.Run(root, "{'edits':[{'nodeId':'roof','coordinates':{'/profile/2/y':2.75}}]}");
            StringAssert.DoesNotContain("profileSections", report);
            Assert.AreEqual(initial, UnityGeometryEdit.Run(root, query));
            UnityEditPreview.Apply(root, JsonUtility.FromJson<Preview>(report).ticket);
            Assert.AreEqual(2.75f, Filter().sharedMesh.bounds.size.y, 0.001f);
            Assert.AreEqual(1, Filter().sharedMesh.bounds.size.x, 0.001f);
            StringAssert.Contains("2.75", UnityGeometryEdit.Run(root, query));
            root = generator.Regenerate(root.GetComponent<UnityShapeModel>(), definition);
            Assert.AreEqual(2.75f, Filter(1).sharedMesh.bounds.size.y, 0.001f);
        }

        [TestCase("/profile/99/x")]
        [TestCase("/parameters/topWidth")]
        [TestCase("/path/-1/z")]
        [TestCase("/profile/1/__invalid")]
        public void SparseEditsCannotCreateMissingCoordinates(string path)
        {
            var original = Filter().sharedMesh;
            Assert.Throws<System.ArgumentException>(() =>
                Stage("{'nodeId':'roof','coordinates':{'" + path + "':1}}"));
            Assert.AreSame(original, Filter().sharedMesh);
        }

        [Test]
        public void LiveExportIncludesEditedNameAndGeometryAndRefusesOverwrite()
        {
            var previous = Selection.activeObject;
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.Guid.NewGuid().ToString("N") + ".glb");
            GameObject created = null;
            try
            {
                created = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(definition));
                Assert.AreSame(created, Selection.activeGameObject);
                var result = JsonUtility.FromJson<Preview>(UnityGeometryEdit.Run(created,
                    "{'edits':[{'nodeId':'wall','type':'lowpoly/wedge'}]}"));
                UnityEditPreview.Apply(created, result.ticket);
                created.transform.GetChild(2).name = "LiveEditedWall";
                var exported = UnitySceneAssets.Export(created, path);
                Assert.AreEqual(3, exported.MeshCount);
                Assert.AreEqual(3, created.GetComponentsInChildren<MeshFilter>().Length);
                int triangles = 0;
                foreach (var f in created.GetComponentsInChildren<MeshFilter>()) triangles += f.sharedMesh.triangles.Length / 3;
                Assert.AreEqual(triangles, exported.TriangleCount);
                StringAssert.Contains("LiveEditedWall", System.Text.Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(path)));
                Assert.Throws<System.IO.IOException>(() => UnitySceneAssets.Export(created, path));
            }
            finally
            {
                Selection.activeObject = previous;
                if (created != null) Object.DestroyImmediate(created);
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Test]
        public void CreatingModelCanBeUndoneWithoutRemovingPreviousModel()
        {
            var previous = Selection.activeObject;
            var created = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(definition));
            try
            {
                Undo.PerformUndo();
                Assert.IsTrue(created == null);
                Assert.IsTrue(root != null);
            }
            finally
            {
                Selection.activeObject = previous;
                if (created != null) Object.DestroyImmediate(created);
            }
        }

        [Test]
        public void MeshResizeAndContactFitShareOneVerifiedUndo()
        {
            Filter(1).transform.localPosition = Vector3.left * 4;
            var wall = Filter(2).transform;
            wall.localPosition = Vector3.right;
            var initial = Filter().sharedMesh;
            string report = UnityGeometryEdit.Run(root, ResizeAndFit);
            Assert.AreSame(initial, Filter().sharedMesh);
            Assert.AreEqual(Vector3.right, wall.localPosition);
            UnityEditPreview.Apply(root, JsonUtility.FromJson<Preview>(report).ticket);
            Assert.AreEqual(1.5f, wall.localPosition.x, 0.001f);
            Assert.AreEqual(2, Filter().sharedMesh.bounds.size.x, 0.001f);
            Undo.PerformUndo();
            Assert.AreSame(initial, Filter().sharedMesh);
            Assert.AreEqual(Vector3.right, wall.localPosition);
        }

        [Test]
        public void FailedFitDoesNotLeaveResizedGeometry()
        {
            Filter(1).transform.localPosition = Vector3.left * 4;
            Filter(2).transform.localPosition = Vector3.right;
            var initial = Filter().sharedMesh;
            Assert.Throws<System.InvalidOperationException>(() =>
                UnityGeometryEdit.Run(root, ResizeAndFit.Replace("Correction':1", "Correction':0.1")));
            var plan = JsonUtility.FromJson<Preview>(UnityGeometryEdit.Run(root, ResizeAndFit));
            Filter(2).transform.localPosition = Vector3.forward;
            Assert.Throws<System.InvalidOperationException>(() => UnityEditPreview.Apply(root, plan.ticket));
            Assert.AreSame(initial, Filter().sharedMesh);
        }

        [Test]
        public void RestoreAfterReopeningUsesStableIdsAndOneUndo()
        {
            UnityEditPreview.Apply(root, Stage(Widen));
            Filter().name = "Custom";
            Filter().transform.localPosition = Vector3.right;
            Filter(2).gameObject.SetActive(false);
            string revision = Save();
            Object.DestroyImmediate(root);
            root = generator.Generate(definition);
            StringAssert.Contains(revision, UnityModelHistory.List(root));
            string preview = UnityModelHistory.Restore(root, revision);
            Assert.AreEqual("Roof", Filter().name);
            UnityEditPreview.Apply(root, JsonUtility.FromJson<Preview>(preview).ticket);
            Assert.AreEqual(2, Filter(1).sharedMesh.bounds.size.x, 0.001f);
            Assert.AreEqual("Custom", Filter().name);
            Assert.AreEqual(Vector3.right, Filter().transform.localPosition);
            Assert.IsFalse(Filter(2).gameObject.activeSelf);
            StringAssert.Contains("unchanged", UnityModelHistory.Restore(root, revision));
            Undo.PerformUndo();
            Assert.AreEqual("Roof", Filter().name);
            Assert.AreEqual(1, Filter().sharedMesh.bounds.size.x, 0.001f);
            Assert.IsTrue(Filter(2).gameObject.activeSelf);
        }

        [Test]
        public void HistoryRejectsStaleTargetsAndInvalidRevisions()
        {
            string revision = Save();
            Assert.AreNotEqual(revision, Save());
            Filter().name = "Change";
            var preview = JsonUtility.FromJson<Preview>(UnityModelHistory.Restore(root, revision));
            Filter(2).name = "Manual";
            Assert.Throws<System.InvalidOperationException>(() => UnityEditPreview.Apply(root, preview.ticket));
            Assert.AreEqual("Change", Filter().name);
            Assert.Throws<System.ArgumentException>(() => UnityModelHistory.Restore(root, "../bad"));
            Object.DestroyImmediate(Filter(1).gameObject);
            Assert.Throws<System.InvalidOperationException>(() => UnityModelHistory.Restore(root, revision));
        }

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
