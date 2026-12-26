using System;
using UnityEngine;

public static class NativeStretchTask
{
    public static Func<bool> Prepare(GameObject root, string record)
    {
        var part = NativeResume.Resolve(root, record);
        if (!part) return null;

        var filter = part.GetComponent<MeshFilter>();
        var mesh = filter.sharedMesh;
        bool used = false;

        return () =>
        {
            if (used) return false;
            used = true;

            // A replacement mesh can have identical geometry.
            if (!part || !filter || !mesh || filter.sharedMesh != mesh) return false;
            if (NativeResume.Resolve(root, record) != part) return false;

            return DirectStretch.TryEdit(part.gameObject, 1.2f);
        };
    }
}
