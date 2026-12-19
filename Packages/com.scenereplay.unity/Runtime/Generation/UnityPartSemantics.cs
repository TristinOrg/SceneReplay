using System;
using System.Collections.Generic;
using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>Stores portable selection attributes alongside a concrete instance binding.</summary>
    [Serializable]
    public sealed class UnityPartSemantics
    {
        [SerializeField] private string shapeType;
        [SerializeField] private string colorRole;
        [SerializeField] private string[] rigRoles;

        /// <summary>Gets the authored shape type.</summary>
        public string ShapeType => shapeType;
        /// <summary>Gets the authored palette role.</summary>
        public string ColorRole => colorRole;
        /// <summary>Gets rig roles explicitly bound to this instance.</summary>
        public IReadOnlyList<string> RigRoles => rigRoles ?? Array.Empty<string>();

        internal UnityPartSemantics(ShapeNode node)
        {
            shapeType = node.Type;
            colorRole = node.Appearance.ColorRole;
        }

        internal void SetRoles(List<string> roles) => rigRoles = roles.ToArray();
    }
}
