using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Connects portable model definitions and the currently edited scene hierarchy.</summary>
    public static class UnitySceneAssets
    {
        /// <summary>Creates and selects a new undoable instance without saving any scene.</summary>
        public static GameObject Create(string json)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
                throw new InvalidOperationException("shape.scene.stage: open a regular scene in Edit Mode.");
            var definition = new ShapeJsonSerializer().DeserializeShape(json);
            var compiler = ShapeAutomationCatalogRegistry.GetModelCompilers().FirstOrDefault(c => c.CanCompile(definition))
                ?? throw new ArgumentException("shape.scene.compiler: no registered compiler for this definition.");
            var root = compiler.Compile(definition);
            try
            {
                if (root == null || !root.TryGetComponent<UnityShapeModel>(out _))
                    throw new InvalidOperationException("shape.scene.model: expected a bound model.");
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                Undo.RegisterCreatedObjectUndo(root, "Create SceneReplay model");
                Selection.activeGameObject = root;
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                Undo.IncrementCurrentGroup();
                return root;
            }
            catch
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                throw;
            }
        }

        /// <summary>Exports live geometry and transforms to a new GLB without replacing a file.</summary>
        public static UnityShapeGlbExportResult Export(GameObject root, string path)
        {
            UnityModelEdit.RequireScene(root);
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("shape.export.path: choose a new GLB file.");
            if (root.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                throw new ArgumentException("shape.export.skinned: static GLB export would omit skinned meshes.");
            string destination = Path.GetFullPath(path);
            if (File.Exists(destination)) throw new IOException("shape.export.exists: choose a new GLB file.");
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".glb";
            try
            {
                var result = UnityShapeGlbExporter.Export(root, temp);
                File.Move(temp, destination);
                return new UnityShapeGlbExportResult(destination, result.NodeCount, result.MeshCount,
                    result.VertexCount, result.TriangleCount);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
