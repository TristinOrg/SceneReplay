using System;
using UnityEngine;

namespace SceneReplay.Unity
{
    // Serialized with the binding. Keep the replacement baseline pristine for subsequent regenerations.
    [Serializable]
    internal struct GeneratedNodeState
    {
        [SerializeField] private string name;
        [SerializeField] private Vector3 position;
        [SerializeField] private Quaternion rotation;
        [SerializeField] private Vector3 scale;
        [SerializeField] private bool active;

        internal GeneratedNodeState(Transform target)
        {
            name = target.name;
            position = target.localPosition;
            rotation = target.localRotation;
            scale = target.localScale;
            active = target.gameObject.activeSelf;
        }

        internal bool Changed(Transform live) => live.name != name || live.localPosition != position ||
            live.localRotation != rotation || live.localScale != scale || live.gameObject.activeSelf != active;

        internal void Merge(string id, Transform live, Transform next)
        {
            void Check(bool conflict, string field)
            {
                if (conflict)
                    throw new UnityShapeGenerationException($"shape.edit.conflict: both sources changed '{id}' {field}.");
            }

            if (name != live.name)
            {
                Check(next.name != name && next.name != live.name, "name");
                next.name = live.name;
            }
            if (position != live.localPosition)
            {
                Check(next.localPosition != position && next.localPosition != live.localPosition, "position");
                next.localPosition = live.localPosition;
            }
            if (rotation != live.localRotation)
            {
                Check(next.localRotation != rotation && next.localRotation != live.localRotation, "rotation");
                next.localRotation = live.localRotation;
            }
            if (scale != live.localScale)
            {
                Check(next.localScale != scale && next.localScale != live.localScale, "scale");
                next.localScale = live.localScale;
            }
            if (active != live.gameObject.activeSelf) next.gameObject.SetActive(live.gameObject.activeSelf);
        }
    }
}
