using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System.Collections.Generic;
using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>Stores portable selection attributes alongside a concrete instance binding.</summary>
    [Serializable]
    public sealed class UnityPartSemantics
    {
        [SerializeField] private string roleOverride;
        /// <summary>Gets or sets an explicit instance role. Empty restores inference.</summary>
        public string RoleOverride { get => roleOverride; set => roleOverride = value; }

        [SerializeField] private string shapeType;
        [SerializeField] private string sourceId;
        [SerializeField] private string originalGeometry;
        [SerializeField] private string editedGeometry;

        /// <summary>Gets the authored ID shared with mirrored instances.</summary>
        public string SourceId => sourceId;
        /// <summary>Gets the current geometry input without the child hierarchy.</summary>
        public string Geometry => string.IsNullOrEmpty(editedGeometry) ? originalGeometry : editedGeometry;
        internal bool HasOverride => !string.IsNullOrEmpty(editedGeometry);
        internal string Original => originalGeometry;

        /// <summary>Records validated geometry after the matching mesh has been installed.</summary>
        public void RecordGeometry(string json)
        {
            shapeType = (string)Newtonsoft.Json.Linq.JObject.Parse(json)["type"];
            editedGeometry = json == originalGeometry ? null : json;
        }

        internal void Rebase(string original)
        {
            string effective = Geometry;
            originalGeometry = original;
            RecordGeometry(effective);
        }

        private static readonly JsonSerializerSettings Settings = new()
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        };

        internal static string Describe(ShapeNode node) => JsonConvert.SerializeObject(new
        {
            node.Type, node.Parameters, node.Profile, node.Path, node.ProfileSections, node.ProfileCageSections
        }, Settings);

        [SerializeField] private string colorRole;
        [SerializeField] private string[] rigRoles;

        /// <summary>Gets the authored shape type.</summary>
        public string ShapeType => shapeType;
        /// <summary>Gets the authored palette role.</summary>
        public string ColorRole => colorRole;
        /// <summary>Gets rig roles explicitly bound to this instance.</summary>
        public IReadOnlyList<string> RigRoles => rigRoles ?? Array.Empty<string>();

        internal UnityPartSemantics(string id, string kind)
        {
            sourceId = id;
            shapeType = kind;
        }

        internal UnityPartSemantics(ShapeNode node)
        {
            sourceId = node.Id;
            if (node.Type != ShapeTypes.Group) originalGeometry = Describe(node);
            shapeType = node.Type;
            colorRole = node.Appearance.ColorRole;
        }

        internal void SetRoles(List<string> roles) => rigRoles = roles.ToArray();
    }
}
