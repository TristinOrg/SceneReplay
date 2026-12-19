using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using SceneReplay.Unity.Editor;

namespace SceneReplay.Unity.Tests
{
    public sealed class SelectionStampTests
    {
        private GameObject parent, root, part;
        private Mesh mesh;
        private Material material;
        private Object previous;

        [SetUp]
        public void SetUp()
        {
            previous = Selection.activeObject;
            parent = new GameObject("External");
            root = new GameObject("Root");
            root.transform.SetParent(parent.transform);
            part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.transform.SetParent(root.transform);
            var filter = part.GetComponent<MeshFilter>();
            mesh = Object.Instantiate(filter.sharedMesh);
            filter.sharedMesh = mesh;
            material = new Material(Shader.Find("Standard"));
            part.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject = previous;
            Object.DestroyImmediate(parent);
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(material);
        }

        private void Changed(Action mutate)
        {
            string before = UnitySelectionStamp.Capture(root);
            Assert.AreEqual(before,UnitySelectionStamp.Capture(root));
            mutate();
            string after = UnitySelectionStamp.Capture(root);
            Assert.AreNotEqual(before,after);
            Assert.AreEqual(after,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void NativeHierarchyAndParentMatricesArePartOfTheStamp()
        {
            Changed(()=>parent.transform.localScale = new Vector3(2,1,1));
            Changed(()=>part.transform.localPosition = Vector3.right);
            Changed(()=>part.SetActive(false));
            Changed(()=>part.name = "Renamed");
            var sibling = new GameObject("Sibling");
            Changed(()=>sibling.transform.SetParent(root.transform));
            Changed(()=>sibling.transform.SetAsFirstSibling());
        }

        [Test]
        public void InPlaceMeshEditsCannotHideBehindUnchangedResourceIdsOrBounds()
        {
            Changed(()=>
            {
                var v = mesh.vertices;
                v[0] *= 0.75f;
                mesh.vertices = v;
            });
            Changed(()=>mesh.SetUVs(7,mesh.uv));
            Changed(()=>
            {
                var u = mesh.uv;
                u[0].x += 0.1f;
                mesh.SetUVs(7,u);
            });
            Changed(()=>mesh.colors = Enumerable.Repeat(Color.green,mesh.vertexCount).ToArray());
            Changed(()=>mesh.triangles = mesh.triangles.Reverse().ToArray());
            Changed(()=>mesh.SetIndices(mesh.triangles,MeshTopology.Lines,0));
        }

        [Test]
        public void MaterialAndRendererOverridesAreReadWithoutCloningMaterials()
        {
            var renderer = part.GetComponent<MeshRenderer>();
            Changed(()=>material.color = Color.green);
            Changed(()=>material.SetFloat("_Glossiness",0.23f));
            var block = new MaterialPropertyBlock();
            block.SetColor("_Color",Color.red);
            Changed(()=>renderer.SetPropertyBlock(block));
            block.SetColor("_Color",Color.yellow);
            Changed(()=>renderer.SetPropertyBlock(block));
            Changed(()=>renderer.SetPropertyBlock(block,0));
            Assert.AreSame(material,renderer.sharedMaterial);
        }

        [Test]
        public void TracksBindingsSemanticRolesAndGraphWithoutRegenerating()
        {
            Changed(()=>UnityNativeBinding.Bind(root));
            var model = root.GetComponent<UnityShapeModel>();
            Changed(()=>model.EnumerateSemantics().Last().Value.RoleOverride="fixture.support");
            Changed(()=>model.DependencyGraph="[]");
            Assert.IsTrue(model.IsImported);
            Assert.AreSame(mesh,part.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void HybridStampsIncludeGeneratedRecipesAndRetainedSurfaceMappings()
        {
            var report = UnityHybridRecovery.Create(part);
            var hybrid = Selection.activeGameObject;
            try
            {
                Assert.AreEqual(1,(int)report["parametric"]);
                var model = hybrid.GetComponent<UnityShapeModel>();
                var fitted = model.EnumerateSemantics().Single(pair=>pair.Key.GetComponent<MeshFilter>()!=null);
                string initial = UnitySelectionStamp.Capture(hybrid);
                Assert.AreEqual(initial,UnitySelectionStamp.Capture(hybrid));
                fitted.Value.RoleOverride = "furniture.seat";
                string changed = UnitySelectionStamp.Capture(hybrid);
                Assert.AreNotEqual(initial,changed);
                var binding = fitted.Key.GetComponent<UnitySurfaceBinding>() ?? fitted.Key.gameObject.AddComponent<UnitySurfaceBinding>();
                var template = fitted.Key.GetComponent<MeshFilter>().sharedMesh;
                binding.Initialize(template,new[] {0,1},fitted.Value.ShapeType);
                string first = UnitySelectionStamp.Capture(hybrid);
                binding.Initialize(template,new[] {1,0},fitted.Value.ShapeType);
                Assert.AreNotEqual(first,UnitySelectionStamp.Capture(hybrid));
            }
            finally { Object.DestroyImmediate(hybrid); }
        }

        [Test]
        public void RejectsOversizedSubmeshTables()
        {
            mesh.subMeshCount = 1025;
            Assert.Throws<ArgumentException>(()=>UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void PersistentFbxReimportInvalidatesItsOwnStampOnly()
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/Stamp.fbx");
            string unrelated = AssetDatabase.GenerateUniqueAssetPath("Assets/UnrelatedStamp.txt");
            const ImportAssetOptions flags = ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate;
            string Read() => UnitySelectionStamp.Capture(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            try
            {
                File.WriteAllText(path,TriangleFbx);
                AssetDatabase.ImportAsset(path,flags);
                string before = Read();
                File.WriteAllText(unrelated,"test");
                AssetDatabase.ImportAsset(unrelated,flags);
                Assert.AreEqual(before,Read());
                AssetDatabase.ImportAsset(path,flags);
                Assert.AreNotEqual(before,Read());
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.DeleteAsset(unrelated);
            }
        }

        private const string TriangleFbx = @"; FBX 7.4.0 project file
FBXHeaderExtension:  {
    FBXHeaderVersion: 1003
    FBXVersion: 7400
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
    Geometry: 1001, ""Geometry::Triangle"", ""Mesh"" {
        GeometryVersion: 124
        Vertices: *9 {
            a: 0,0,0,100,0,0,0,100,0
        }
        PolygonVertexIndex: *3 {
            a: 0,1,-3
        }
    }
    Model: 1002, ""Model::Triangle"", ""Mesh"" {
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
