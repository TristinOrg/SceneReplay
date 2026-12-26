#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

public static class DirectStretch
{
    private const string ActionName = "Stretch Mesh Along Local Y";

    // The caller supplies the single selected scene object. Never infer a child target.
    public static bool TryEdit(GameObject target, float factor)
    {
        if (!target || EditorApplication.isPlayingOrWillChangePlaymode ||
            !target.scene.IsValid() || !target.scene.isLoaded || EditorUtility.IsPersistent(target) ||
            (target.hideFlags & HideFlags.NotEditable) != 0 ||
            !Finite(factor) || factor <= 0f || factor == 1f)
            return false;

        var filters = target.GetComponents<MeshFilter>();
        if (filters.Length != 1 || target.GetComponent<SkinnedMeshRenderer>())
            return false;

        var filter = filters[0];
        var source = filter.sharedMesh;
        if (!source || !source.isReadable || source.vertexCount < 3 ||
            source.blendShapeCount != 0 || source.subMeshCount == 0)
            return false;

        var colliders = target.GetComponents<MeshCollider>();
        if (colliders.Length > 1)
            return false;
        var collider = colliders.Length == 1 ? colliders[0] : null;
        if (collider && collider.sharedMesh != source)
            return false;

        bool hasFaces = false;
        for (int i = 0; i < source.subMeshCount; ++i)
        {
            if (source.GetTopology(i) != MeshTopology.Triangles)
                return false;
            hasFaces |= source.GetIndexCount(i) >= 3;
        }
        if (!hasFaces)
            return false;

        float bottom = source.bounds.min.y;
        if (!Finite(bottom) || !(source.bounds.size.y > 0f))
            return false;

        // Mesh.vertices returns a detached array, so validation leaves the source untouched.
        var vertices = source.vertices;
        bool changed = false;
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        for (int i = 0; i < vertices.Length; ++i)
        {
            var p = vertices[i];
            float y = (float)(bottom + ((double)p.y - bottom) * factor);
            if (!Finite(p.x) || !Finite(y) || !Finite(p.z))
                return false;
            changed |= y != p.y;
            vertices[i].y = y;
            minY = Mathf.Min(minY, y);
            maxY = Mathf.Max(maxY, y);
        }
        if (!changed || maxY <= minY || !Finite(maxY - minY))
            return false;

        var copy = Object.Instantiate(source);
        copy.hideFlags = HideFlags.None;
        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        try
        {
            copy.name = source.name + " (Stretched)";
            copy.vertices = vertices;
            copy.RecalculateBounds();
            // The deformation has a constant, positive Jacobian. Transport authored
            // shading across the stretch, including seams and degenerate UV charts.
            var normals = source.normals;
            var tangents = source.tangents;
            for (int i = 0; i < normals.Length; ++i)
            {
                var n = normals[i];
                normals[i] = new Vector3(n.x, n.y / factor, n.z).normalized;
            }
            for (int i = 0; i < tangents.Length; ++i)
            {
                var t = tangents[i];
                var d = new Vector3(t.x, t.y * factor, t.z).normalized;
                tangents[i] = new Vector4(d.x, d.y, d.z, t.w);
            }
            if (normals.Length > 0) copy.normals = normals;
            if (tangents.Length > 0) copy.tangents = tangents;

            Undo.SetCurrentGroupName(ActionName);
            Undo.RegisterCreatedObjectUndo(copy, ActionName);
            if (collider)
                Undo.RegisterCompleteObjectUndo(new Object[] { filter, collider }, ActionName);
            else
                Undo.RegisterCompleteObjectUndo(filter, ActionName);

            filter.sharedMesh = copy;
            if (collider)
                collider.sharedMesh = copy;
            if (PrefabUtility.IsPartOfPrefabInstance(filter))
                PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
            if (collider && PrefabUtility.IsPartOfPrefabInstance(collider))
                PrefabUtility.RecordPrefabInstancePropertyModifications(collider);

            Undo.CollapseUndoOperations(group);
            return true;
        }
        catch (System.Exception error)
        {
            Undo.RevertAllDownToGroup(group);
            if (copy)
                Object.DestroyImmediate(copy);
            Debug.LogException(error, target);
            return false;
        }
        finally
        {
            Undo.IncrementCurrentGroup();
        }
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
#endif
