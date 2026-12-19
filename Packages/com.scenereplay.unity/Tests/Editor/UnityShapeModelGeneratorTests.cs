using NUnit.Framework;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    /// <summary>
    /// Verifies Unity hierarchy adaptation and validation behavior.
    /// </summary>
    public sealed class UnityShapeModelGeneratorTests
    {
        private GameObject generatedRoot;

        [TearDown]
        public void TearDown()
        {
            if (generatedRoot != null)
                Object.DestroyImmediate(generatedRoot);
        }

        [System.Serializable]
        private class PreviewResult { public string ticket = ""; }

        [Test]
        public void AutomationErrorsIncludeRecoveryAndLocation()
        {
            var stale = SceneReplay.Unity.Editor.SceneReplayAutomationBridge.DescribeFailure(
                new System.InvalidOperationException("shape.preview.stale: reselect."));
            Assert.AreEqual("shape.preview.stale", stale.Code);
            StringAssert.Contains("scene-query", stale.Suggestion);
            var invalid = SceneReplay.Unity.Editor.SceneReplayAutomationBridge.DescribeFailure(
                new ShapePatchException("shape.patch.invalid", "Invalid operation.", 2, "part"));
            Assert.AreEqual("/operations/2", invalid.Path);
            Assert.AreEqual("part", invalid.NodeId);
        }

        [Test]
        public void PreviewRequiresOriginalSelectionAndRejectsReplayAndPartialTransforms()
        {
            generatedRoot = new GameObject("Root");
            var part = new GameObject("Arm");
            part.transform.SetParent(generatedRoot.transform);
            ShapePatchDocument patch = new();
            patch.Operations.Add(new() { Kind = ShapePatchOperationKind.UpdateNode,
                NodeId = $"unity:{part.transform.GetInstanceID()}",
                Update = new ShapeNodeUpdate { Name = "Forearm", Transform = new ShapeTransform { Position = new(3, 2, 1) } } });
            string json = new ShapeJsonSerializer().Serialize(patch);
            string preview = SceneReplay.Unity.Editor.UnityEditPreview.Preview(generatedRoot, json);
            string token = JsonUtility.FromJson<PreviewResult>(preview).ticket;
            Assert.IsNotEmpty(token);
            Assert.AreEqual("Arm", part.name);
            Assert.Throws<System.InvalidOperationException>(() => SceneReplay.Unity.Editor.UnityEditPreview.Apply(part, token));
            Assert.AreEqual(1, SceneReplay.Unity.Editor.UnityEditPreview.Apply(generatedRoot, token));
            Assert.AreEqual("Forearm", part.name);
            Assert.AreEqual(new Vector3(3, 2, 1), part.transform.localPosition);
            Assert.Throws<System.InvalidOperationException>(() =>
                SceneReplay.Unity.Editor.UnityEditPreview.Apply(generatedRoot, token));
            Assert.Throws<System.ArgumentException>(() =>
                SceneReplay.Unity.Editor.UnityEditPreview.Preview(generatedRoot, json.Replace("scale", "typo")));
        }

        [Test]
        public void QueryFiltersStableBindingsAndPaginatesInactiveMeshes()
        {
            ShapeNode root = new("root", "Root", ShapeTypes.Group);
            root.Add(new ShapeNode("arm.left", "Hand", TestGenerator.Type));
            root.Add(new ShapeNode("arm.right", "Hand", TestGenerator.Type));
            generatedRoot = new UnityShapeModelGenerator(new IUnityShapeGenerator[] { new CubeGenerator() })
                .Generate(new ShapeDefinition("Test", root));
            generatedRoot.transform.GetChild(1).gameObject.SetActive(false);
            string page = SceneReplay.Unity.Editor.UnityModelInventory.Query(generatedRoot, "ARM", 1, 1);
            StringAssert.Contains("arm.right", page);
            StringAssert.DoesNotContain("arm.left", page);
            StringAssert.Contains("worldBounds", page);
            StringAssert.Contains("false", page);
        }

        [Test]
        public void PreviewWritesOnlySelectedFieldsAndSupportsNativeUndoRedo()
        {
            ShapeNode root = new("root", "Root", ShapeTypes.Group);
            root.Add(new ShapeNode("part", "Part", TestGenerator.Type));
            generatedRoot = new UnityShapeModelGenerator(new IUnityShapeGenerator[] { new CubeGenerator() })
                .Generate(new ShapeDefinition("Test", root));
            var child = generatedRoot.transform.GetChild(0);
            var mesh = child.GetComponent<MeshFilter>().sharedMesh;
            ShapePatchDocument patch = new();
            patch.Operations.Add(new() { Kind = ShapePatchOperationKind.UpdateNode, NodeId = "part",
                Update = new ShapeNodeUpdate { Name = "Edited" } });
            var plan = new SceneReplay.Unity.Editor.UnityModelEdit(generatedRoot, patch);
            Assert.AreEqual("Part", child.name);
            child.localPosition = Vector3.up;
            plan.Apply();
            Assert.AreEqual("Edited", child.name);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual("Part", child.name);
            UnityEditor.Undo.PerformRedo();
            Assert.AreEqual("Edited", child.name);
            Assert.AreEqual(Vector3.up, child.localPosition);
            Assert.AreSame(mesh, child.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void StaleTransformAbortsEveryWriteBeforeChangingTheScene()
        {
            generatedRoot = new GameObject("Root");
            Transform child = new GameObject("Part").transform;
            child.SetParent(generatedRoot.transform);
            ShapePatchDocument patch = new();
            patch.Operations.Add(new() { Kind = ShapePatchOperationKind.UpdateNode,
                NodeId = $"unity:{child.GetInstanceID()}", Update = new ShapeNodeUpdate { Name = "Edited" } });
            patch.Operations.Add(new() { Kind = ShapePatchOperationKind.UpdateNode,
                NodeId = $"unity:{generatedRoot.transform.GetInstanceID()}",
                Update = new ShapeNodeUpdate { Transform = new ShapeTransform { Position = new(3, 0, 0) } } });
            var plan = new SceneReplay.Unity.Editor.UnityModelEdit(generatedRoot, patch);
            Assert.AreEqual(2, plan.AffectedTransformCount);
            generatedRoot.transform.localScale = Vector3.one * 2;
            Assert.Throws<System.InvalidOperationException>(plan.Apply);
            Assert.AreEqual("Part", child.name);
            Assert.AreEqual(Vector3.zero, generatedRoot.transform.localPosition);
        }

        [Test]
        public void BudgetFailureRemovesPartialHierarchy()
        {
            generatedRoot = new GameObject("Host");
            ShapeNode root = new("root", "Root", ShapeTypes.Group);
            root.Add(new ShapeNode("cube", "Cube", TestGenerator.Type));
            ShapeDefinition definition = new("Test", root);
            var generators = new IUnityShapeGenerator[] { new CubeGenerator() };
            var limited = new UnityShapeModelGenerator(generators, maximumVertices: 1);
            StringAssert.Contains("shape.limit.vertices", Assert.Throws<UnityShapeGenerationException>(
                () => limited.Generate(definition, generatedRoot.transform)).Message);
            var timed = new UnityShapeModelGenerator(generators, maximumMilliseconds: double.Epsilon);
            StringAssert.Contains("shape.limit.time", Assert.Throws<UnityShapeGenerationException>(
                () => timed.Generate(definition, generatedRoot.transform)).Message);
            Assert.AreEqual(0, generatedRoot.transform.childCount);
        }

        private sealed class CubeGenerator : IUnityShapeGenerator
        {
            public bool CanGenerate(ShapeNode node) => true;
            public GameObject Generate(ShapeNode node, ShapeGenerationContext context) =>
                GameObject.CreatePrimitive(PrimitiveType.Cube);
        }

        [Test]
        public void GenerateBuildsEditableUnityHierarchy()
        {
            ShapeNode root  = new ShapeNode("robot", "Robot", ShapeTypes.Group);
            ShapeNode child = new ShapeNode("body", "Body", TestGenerator.Type);
            child.Transform.Scale = new ForgeVector3(2f, 3f, 4f);
            root.Add(child);

            UnityShapeModelGenerator generator = new UnityShapeModelGenerator(new IUnityShapeGenerator[]
            {
                new TestGenerator()
            });

            ShapeDefinition definition = new("Robot", root);
            generatedRoot = generator.Generate(definition);

            Assert.That(generatedRoot.name, Is.EqualTo("Robot"));
            Assert.That(generatedRoot.transform.childCount, Is.EqualTo(1));
            Assert.That(generatedRoot.transform.GetChild(0).name, Is.EqualTo("Body"));
            Assert.That(generatedRoot.transform.GetChild(0).localScale, Is.EqualTo(new Vector3(2f, 3f, 4f)));

            UnityShapeModel model = generatedRoot.GetComponent<UnityShapeModel>();
            Assert.That(model.BindingCount, Is.EqualTo(2));
            Assert.That(model.TryGetTarget("body", out IShapeTransformTarget target), Is.True);
            Assert.That(model.TryGetParentNodeId("robot", out string rootParentId), Is.True);
            Assert.That(rootParentId, Is.Empty);
            Assert.That(model.TryGetParentNodeId("body", out string bodyParentId), Is.True);
            Assert.That(bodyParentId, Is.EqualTo("robot"));

            ShapeDiagnosticReport conformance = new ShapeAdapterConformanceValidator()
                .Analyze(definition, UnityShapeAdapter.Descriptor, model);
            Assert.That(conformance.IsValid, Is.True);

            target.LocalPosition = new(5f, 6f, 7f);
            Assert.That(generatedRoot.transform.GetChild(0).localPosition, Is.EqualTo(new Vector3(5f, 6f, 7f)));
            Assert.That(model.TryGetTarget("missing", out _), Is.False);
        }

        [Test]
        public void GenerateRejectsDuplicateNodeIdsBeforeCreatingObjects()
        {
            ShapeNode root = new ShapeNode("duplicate", "Root", ShapeTypes.Group)
                .Add(new ShapeNode("duplicate", "Child", TestGenerator.Type));
            UnityShapeModelGenerator generator = new UnityShapeModelGenerator(new IUnityShapeGenerator[]
            {
                new TestGenerator()
            });

            ShapeValidationException exception = Assert.Throws<ShapeValidationException>(() =>
                generator.Generate(new ShapeDefinition("Invalid", root)));

            Assert.That(exception.Message, Does.Contain("Duplicate"));
            Assert.That(GameObject.Find("Root"), Is.Null);
        }

        [Test]
        public void GenerateCreatesMirroredHierarchyWithStableBindings()
        {
            ShapeNode root  = new("character", "Character", ShapeTypes.Group);
            ShapeNode child = new("arm-left", "Left Arm", TestGenerator.Type)
            {
                MirrorAxis = ShapeMirrorAxis.X
            };
            child.Transform.Position    = new(-0.75f, 0.25f, 0.1f);
            child.Transform.EulerAngles = new(10f, 20f, 30f);
            root.Add(child);
            UnityShapeModelGenerator generator = new(new IUnityShapeGenerator[]
            {
                new TestGenerator()
            });

            generatedRoot = generator.Generate(new("Character", root));

            Transform original = generatedRoot.transform.Find("Left Arm");
            Transform mirrored = generatedRoot.transform.Find("Left Arm (Mirror X)");
            Assert.That(original, Is.Not.Null);
            Assert.That(mirrored, Is.Not.Null);
            Assert.That(mirrored.localPosition, Is.EqualTo(new Vector3(0.75f, 0.25f, 0.1f)));
            Assert.That(mirrored.localScale, Is.EqualTo(new Vector3(-1f, 1f, 1f)));

            UnityShapeModel model = generatedRoot.GetComponent<UnityShapeModel>();
            Assert.That(model.BindingCount, Is.EqualTo(3));
            Assert.That(model.TryGetTarget("arm-left", out _), Is.True);
            Assert.That(model.TryGetTarget("arm-left.mirror-x", out _), Is.True);
        }

        [Test]
        public void GenerateAppliesConfiguredComplexityLimitsBeforeAllocatingObjects()
        {
            ShapeNode root = new("root", "Limited Root", ShapeTypes.Group);
            root.Add(new("child", "Child", TestGenerator.Type));
            UnityShapeModelGenerator generator = new(
                new IUnityShapeGenerator[] { new TestGenerator() },
                validationLimits: new(maximumNodeCount: 1));

            Assert.Throws<ShapeValidationException>(() =>
                generator.Generate(new("Limited", root)));
            Assert.That(GameObject.Find("Limited Root"), Is.Null);
        }

        [Test]
        public void RegenerateReplacesModelAfterSuccessfulGeneration()
        {
            GameObject parent = new("Parent");
            ShapeNode originalRoot = new("original", "Original", ShapeTypes.Group);
            UnityShapeModelGenerator generator = new(new IUnityShapeGenerator[] { new TestGenerator() });
            generatedRoot = generator.Generate(new("Original", originalRoot), parent.transform);
            UnityShapeModel existingModel = generatedRoot.GetComponent<UnityShapeModel>();
            ShapeNode replacementRoot = new("replacement", "Replacement", ShapeTypes.Group);

            generatedRoot = generator.Regenerate(existingModel, new("Replacement", replacementRoot));

            Assert.That(parent.transform.childCount, Is.EqualTo(1));
            Assert.That(parent.transform.GetChild(0).name, Is.EqualTo("Replacement"));
            Assert.That(generatedRoot.GetComponent<UnityShapeModel>().TryGetTarget("replacement", out _), Is.True);
            Object.DestroyImmediate(parent);
            generatedRoot = null;
        }

        [Test]
        public void RegenerateKeepsExistingModelWhenReplacementIsInvalid()
        {
            ShapeNode originalRoot = new("original", "Original", ShapeTypes.Group);
            UnityShapeModelGenerator generator = new(new IUnityShapeGenerator[] { new TestGenerator() });
            generatedRoot = generator.Generate(new("Original", originalRoot));
            UnityShapeModel existingModel = generatedRoot.GetComponent<UnityShapeModel>();
            ShapeDefinition invalid = new("Invalid", new("duplicate", "Invalid", ShapeTypes.Group));
            invalid.Root.Add(new("duplicate", "Duplicate", ShapeTypes.Group));

            Assert.Throws<ShapeValidationException>(() => generator.Regenerate(existingModel, invalid));
            Assert.That(generatedRoot, Is.Not.Null);
            Assert.That(generatedRoot.name, Is.EqualTo("Original"));
        }

        private sealed class TestGenerator : IUnityShapeGenerator
        {
            public const string Type = "test/shape";

            public bool CanGenerate(ShapeNode node)
            {
                return node != null && node.Type == Type;
            }

            public GameObject Generate(ShapeNode node, ShapeGenerationContext context)
            {
                return new GameObject();
            }
        }
    }
}
