#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

public static class NativeField
{
    public static Func<bool> Prepare(GameObject root, string record, Func<GameObject, bool> edit,
        out string decision)
    {
        decision = "review";
        var part = NativeResume.Resolve(root, record);
        if (!part) return null;

        decision = "invalid";
        var filter = part.GetComponent<MeshFilter>();
        var source = filter.sharedMesh;
        var original = source.vertices;
        var uv = source.uv;
        float bottom = source.bounds.min.y;
        Vector3[] positions, normals;
        Vector4[] tangents;

        // Keep only managed data across the preview rollback, even if the caller never applies.
        Undo.FlushUndoRecordObjects();
        Undo.IncrementCurrentGroup();
        int previewGroup = Undo.GetCurrentGroup();
        var scene = EditorSceneManager.NewPreviewScene();
        GameObject proxy = null;
        Mesh input = null;
        try
        {
            proxy = EditorUtility.CreateGameObjectWithHideFlags(part.name,
                HideFlags.HideInHierarchy | HideFlags.DontSave, typeof(MeshFilter));
            SceneManager.MoveGameObjectToScene(proxy, scene);
            var trial = proxy.GetComponent<MeshFilter>();
            input = Object.Instantiate(source);
            input.hideFlags = HideFlags.None;
            trial.sharedMesh = input;
            if (!edit(proxy) || !trial) return null;

            var output = trial.sharedMesh;
            if (!output || !output.isReadable || output.vertexCount != original.Length ||
                output.subMeshCount != source.subMeshCount ||
                output.GetVertexAttributeDimension(VertexAttribute.TexCoord0) !=
                    source.GetVertexAttributeDimension(VertexAttribute.TexCoord0) ||
                !uv.SequenceEqual(output.uv)) return null;
            for (int s = 0; s < source.subMeshCount; s++)
                if (output.GetTopology(s) != MeshTopology.Triangles ||
                    !source.GetTriangles(s).SequenceEqual(output.GetTriangles(s))) return null;

            positions = output.vertices;
            for (int i = 0; i < original.Length; i++)
            {
                var p = original[i];
                var q = positions[i];
                float y = bottom + (p.y - bottom) * 1.2f;
                if (p.x != q.x || p.z != q.z || !(Mathf.Abs(q.y - y) <= 1e-6f)) return null;
            }
            normals = output.normals;
            tangents = output.tangents;
        }
        catch (Exception) { return null; }
        finally
        {
            // The script may open nested groups and register meshes even on a failed attempt.
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(previewGroup);
            if (proxy) Object.DestroyImmediate(proxy);
            if (input) Object.DestroyImmediate(input);
            EditorSceneManager.ClosePreviewScene(scene);
            Undo.IncrementCurrentGroup();
        }

        decision = "ready";
        bool used = false;
        return () =>
        {
            if (used) return false;
            used = true;
            if (!part || !filter || !source || filter.sharedMesh != source ||
                NativeResume.Resolve(root, record) != part || !uv.SequenceEqual(source.uv))
                return false;

            const string label = "Stretch Mesh Along Local Y";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Mesh result = null;
            try
            {
                result = Object.Instantiate(source);
                result.hideFlags = HideFlags.None;
                result.name = source.name + " (Stretched)";
                result.vertices = positions;
                if (normals.Length != 0) result.normals = normals;
                if (tangents.Length != 0) result.tangents = tangents;
                result.RecalculateBounds();

                Undo.RegisterCreatedObjectUndo(result, label);
                Undo.RegisterCompleteObjectUndo(filter, label);
                filter.sharedMesh = result;
                if (PrefabUtility.IsPartOfPrefabInstance(filter))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                Undo.CollapseUndoOperations(group);
                return true;
            }
            catch (Exception)
            {
                Undo.RevertAllDownToGroup(group);
                if (result) Object.DestroyImmediate(result);
                return false;
            }
            finally { Undo.IncrementCurrentGroup(); }
        };
    }
}
#endif