using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using SceneReplay.Unity.Editor;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class NativeBindingTests
    {
        private GameObject root;
        private Object previous;

        [SetUp] public void SetUp() => previous = Selection.activeObject;
        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = previous;
            if (root != null) Object.DestroyImmediate(root);
        }

        [Test]
        public void AnnotationWinsOverNameSurvivesRebindAndCanBeClearedOrUndone()
        {
            root = new GameObject("Roof");
            var id = (string)JObject.Parse(UnityNativeBinding.Bind(root))["root"];
            var data = new JObject { [id] = "vehicle.hood" };
            string Role() => (string)JObject.Parse(UnityPartRecognition.Report(root))["parts"][0]["role"];
            Assert.AreEqual("building.roof", Role());
            Assert.AreEqual(1, (int)UnityPartRecognition.Annotate(root, data.ToString())["changed"]);
            UnityNativeBinding.Bind(root);
            Assert.AreEqual("vehicle.hood", Role());
            var where = new JObject { ["where"] = new JObject { ["role"] = "vehicle.hood" } };
            Assert.AreEqual(1, (int)JObject.Parse(UnityPartSelection.Select(root, where.ToString()))["total"]);
            data[id] = null;
            UnityPartRecognition.Annotate(root, data.ToString());
            Assert.AreEqual("building.roof", Role());
            Undo.PerformUndo();
            Assert.AreEqual("vehicle.hood", Role());
        }

        [Test]
        public void InvalidBatchCannotPartiallyAnnotate()
        {
            root = new GameObject("Seat");
            var id = (string)JObject.Parse(UnityNativeBinding.Bind(root))["root"];
            var data = new JObject { [id] = "vehicle.seat", ["missing"] = "vehicle.door" };
            Assert.Throws<ArgumentException>(() => UnityPartRecognition.Annotate(root, data.ToString()));
            data.Remove("missing");
            data[id] = "invalid role";
            Assert.Throws<ArgumentException>(() => UnityPartRecognition.Annotate(root, data.ToString()));
            Assert.AreEqual("furniture.seat", (string)JObject.Parse(UnityPartRecognition.Report(root))["parts"][0]["role"]);
        }

        [Test]
        public void ExternalFbxCopiesWithoutReplacingAnExistingProjectFile()
        {
            string name = Guid.NewGuid().ToString("N") + ".fbx";
            string source = Path.Combine(Path.GetTempPath(), name);
            string existing = "Assets/" + name;
            string asset = null;
            try
            {
                File.WriteAllText(source, Chair);
                File.WriteAllText(existing, Chair);
                AssetDatabase.ImportAsset(existing, ImportAssetOptions.ForceSynchronousImport);
                var result = JObject.Parse(UnityNativeBinding.ImportFbx(source));
                asset = (string)result["asset"];
                root = Selection.activeGameObject;
                Assert.AreNotEqual(existing, asset);
                Assert.AreEqual(Chair, File.ReadAllText(source));
                Assert.AreEqual(Chair, File.ReadAllText(asset));
                Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(root));
                Assert.Greater((int)result["meshes"], 0);
                Undo.PerformUndo();
                Assert.IsTrue(root == null);
                Assert.IsTrue(File.Exists(asset));
                Assert.IsTrue(File.Exists(existing));
            }
            finally
            {
                if (!string.IsNullOrEmpty(asset)) AssetDatabase.DeleteAsset(asset);
                AssetDatabase.DeleteAsset(existing);
                File.Delete(source);
            }
        }

        [Test]
        public void ExternalImportRejectsWrongExtensionOrMissingSource()
        {
            Assert.Throws<ArgumentException>(() => UnityNativeBinding.ImportFbx("seat.obj"));
            Assert.Throws<ArgumentException>(() => UnityNativeBinding.ImportFbx(Guid.NewGuid() + ".fbx"));
        }

        [Test]
        public void LibraryTracksPrefabMovesAndDeletion()
        {
            string label = Guid.NewGuid().ToString("N");
            string path = "Assets/" + label + ".prefab";
            string moved = "Assets/" + label + "-new.prefab";
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            string id = null;
            try
            {
                PrefabUtility.SaveAsPrefabAsset(cube, path);
                id = (string)UnityAssetLibrary.Add(label, null, path)["id"];
                Assert.AreEqual("", AssetDatabase.MoveAsset(path, moved));
                JObject Page() => UnityAssetLibrary.List(label.ToUpperInvariant(), 0, 1);
                Assert.AreEqual(moved, (string)Page()["entries"][0]["path"]);
                Assert.AreEqual(0, ((JArray)UnityAssetLibrary.List(label, 1, 1)["entries"]).Count);
                Assert.Throws<InvalidOperationException>(() => UnityAssetLibrary.Get(id));
                UnityAssetLibrary.Place(id);
                root = Selection.activeGameObject;
                Assert.IsTrue(root.GetComponent<UnityShapeModel>().IsImported);
                Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(root));
                Undo.PerformUndo();
                Assert.IsTrue(root == null);
                Assert.IsTrue(AssetDatabase.DeleteAsset(moved));
                Assert.IsTrue((bool)Page()["entries"][0]["missing"]);
                Assert.Throws<ArgumentException>(() => UnityAssetLibrary.Place(id));
            }
            finally
            {
                Object.DestroyImmediate(cube);
                if (id != null) File.Delete("UserSettings/SceneReplayAssets/" + id + ".json");
                if (File.Exists(path)) AssetDatabase.DeleteAsset(path);
                if (File.Exists(moved)) AssetDatabase.DeleteAsset(moved);
            }
        }

        [Test]
        public void LibraryRejectsUnsafeIdsAndAmbiguousInputs()
        {
            Assert.Throws<ArgumentException>(() => UnityAssetLibrary.Get("../x"));
            Assert.Throws<ArgumentException>(() => UnityAssetLibrary.Add("X", "{}", "Assets/a.fbx"));
            Assert.Throws<ArgumentException>(() => UnityAssetLibrary.Add("X", null, "../a.fbx"));
            Assert.Throws<ArgumentOutOfRangeException>(() => UnityAssetLibrary.List(null, 0, 101));
        }

        [Test]
        public void DuplicateNamesRenamesAndInactiveChildrenKeepIdentityAcrossRefreshAndUndo()
        {
            root = new GameObject("Chair");
            var a = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
            a.transform.SetParent(root.transform);
            b.transform.SetParent(root.transform);
            b.SetActive(false);
            var mesh = b.GetComponent<MeshFilter>().sharedMesh;
            UnityNativeBinding.Bind(root);
            var model = root.GetComponent<UnityShapeModel>();
            Assert.IsTrue(model.TryGetNodeId(a.transform, out var first));
            Assert.IsTrue(model.TryGetNodeId(b.transform, out var second));
            Assert.AreNotEqual(first, second);
            a.name = "Seat";
            b.transform.SetAsFirstSibling();
            new GameObject("Extra").transform.SetParent(root.transform);
            Assert.AreEqual(3, (int)JObject.Parse(UnityNativeBinding.Bind(root))["retained"]);
            Assert.IsTrue(model.TryGetTransform(second, out var target));
            Assert.AreSame(b.transform, target);
            Assert.AreSame(mesh, b.GetComponent<MeshFilter>().sharedMesh);
            UnityNativeBinding.Unbind(root);
            Assert.IsNull(root.GetComponent<UnityShapeModel>());
            Undo.PerformUndo();
            Assert.AreEqual(4, root.GetComponent<UnityShapeModel>().BindingCount);
        }

        [Test]
        public void NativeModelsRejectDestructiveRegenerationAndProceduralEdits()
        {
            root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var id = (string)JObject.Parse(UnityNativeBinding.Bind(root))["root"];
            var generator = new UnityShapeModelGenerator(Array.Empty<IUnityShapeGenerator>());
            Assert.Throws<UnityShapeGenerationException>(() => generator.Regenerate(root.GetComponent<UnityShapeModel>(),
                new ShapeDefinition("Replacement", new ShapeNode("a", "A", ShapeTypes.Group))));
            Assert.Throws<ArgumentException>(() => UnityGeometryEdit.Run(root, "{'nodeId':'" + id + "'}"));
            Assert.Throws<ArgumentException>(() => UnityNativeBinding.Bind(root, "Assets/../outside.fbx"));
        }

        [Test]
        public void SkinnedRendererIsIdentifiedAndNeverSilentlyDropped()
        {
            root = new GameObject("Armature");
            root.AddComponent<SkinnedMeshRenderer>();
            UnityNativeBinding.Bind(root);
            StringAssert.Contains("native/skinned", UnityModelInventory.Query(root));
            Assert.Throws<ArgumentException>(() => UnitySceneAssets.Export(root, "Library/unsupported.glb"));
        }

        [Test]
        public void NativePrefabRoundTripPreservesIdsAndExistingComponents()
        {
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/NativeBindingTest.prefab");
            try
            {
                root = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var id = (string)JObject.Parse(UnityNativeBinding.Bind(root))["root"];
                PrefabUtility.SaveAsPrefabAsset(root, path);
                Object.DestroyImmediate(root);
                root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                Assert.IsTrue(root.GetComponent<UnityShapeModel>().TryGetTransform(id, out var t));
                Assert.AreSame(root.transform, t);
                Assert.IsNotNull(root.GetComponent<BoxCollider>());
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void FbxReimportSupportsStableCheckpointRestoreWithoutEditingSource()
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/NativeChair.fbx");
            string revision = null;
            try
            {
                File.WriteAllText(path, Chair);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Assert.IsInstanceOf<ModelImporter>(AssetImporter.GetAtPath(path));
                UnityNativeBinding.Bind(null, path);
                root = Selection.activeGameObject;
                var filter = root.GetComponentInChildren<MeshFilter>();
                Assert.IsNotNull(filter, "Imported assets: " + string.Join(", ",
                    System.Array.ConvertAll(AssetDatabase.LoadAllAssetsAtPath(path), a => a == null ? "null" : a.ToString())));
                Assert.AreEqual(3, filter.sharedMesh.vertexCount);
                Assert.IsTrue(root.GetComponent<UnityShapeModel>().TryGetNodeId(filter.transform, out var id));
                StringAssert.StartsWith("asset:", id);
                Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(root));
                var patch = new ShapePatchDocument();
                patch.Operations.Add(new ShapePatchOperation { Kind = ShapePatchOperationKind.UpdateNode,
                    NodeId = id, Update = new ShapeNodeUpdate { Name = "Adjusted seat" } });
                new UnityModelEdit(root, patch).Apply();
                revision = (string)JObject.Parse(UnityModelHistory.Save(root))["revision"];
                Object.DestroyImmediate(root);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                UnityNativeBinding.Bind(null, path);
                root = Selection.activeGameObject;
                Assert.IsTrue(root.GetComponent<UnityShapeModel>().TryGetTransform(id, out var seat));
                Assert.AreNotEqual("Adjusted seat", seat.name);
                var ticket = (string)JObject.Parse(UnityModelHistory.Restore(root, revision))["ticket"];
                UnityEditPreview.Apply(root, ticket);
                Assert.AreEqual("Adjusted seat", seat.name);
                Undo.PerformUndo();
                Assert.AreNotEqual("Adjusted seat", seat.name);
                Assert.AreEqual(Chair, File.ReadAllText(path));
                Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<UnityShapeModel>());
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
                if (revision != null) File.Delete("UserSettings/SceneReplayHistory/" + revision + ".json");
            }
        }

        // Small original FBX fixture. Unity imports a real mesh instead of a mocked asset.
        private const string Chair = @"; FBX 7.4.0 project file
FBXHeaderExtension:  {
    FBXHeaderVersion: 1003
    FBXVersion: 7400
}
GlobalSettings:  {
    Version: 1000
    Properties70:  {
        P: ""UpAxis"", ""int"", ""Integer"", """",1
        P: ""UpAxisSign"", ""int"", ""Integer"", """",1
        P: ""FrontAxis"", ""int"", ""Integer"", """",2
        P: ""FrontAxisSign"", ""int"", ""Integer"", """",-1
        P: ""CoordAxis"", ""int"", ""Integer"", """",0
        P: ""CoordAxisSign"", ""int"", ""Integer"", """",1
    }
}
Documents:  {
    Count: 1
    Document: 201, ""Scene"", ""Scene"" {
        RootNode: 0
    }
}
Definitions:  {
    Version: 100
    Count: 2
    ObjectType: ""Model"" {
        Count: 1
    }
    ObjectType: ""Geometry"" {
        Count: 1
    }
}
Objects:  {
    Geometry: 1001, ""Geometry::Seat"", ""Mesh"" {
        GeometryVersion: 124
        Vertices: *9 {
            a: 0,0,0,100,0,0,0,100,0
        }
        PolygonVertexIndex: *3 {
            a: 0,1,-3
        }
    }
    Model: 1002, ""Model::Seat"", ""Mesh"" {
        Version: 232
        Shading: T
        Culling: ""CullingOff""
    }
}
Connections:  {
    C: ""OO"",1001,1002
    C: ""OO"",1002,0
}
";
    }
}
