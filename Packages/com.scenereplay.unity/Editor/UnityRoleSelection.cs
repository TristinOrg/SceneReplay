using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // One explicit binding rule for assembly and script edits, including empty socket transforms.
    internal sealed class UnityRoleSelection
    {
        readonly GameObject root;
        readonly UnityShapeModel model;
        readonly Dictionary<Transform, string> roles;
        readonly ILookup<string, Transform> matches;

        internal UnityRoleSelection(GameObject root)
        {
            this.root = root;
            model = root.GetComponent<UnityShapeModel>();
            roles = model == null ? new Dictionary<Transform, string>() : model.EnumerateSemantics()
                .Where(p => p.Key && p.Key.IsChildOf(root.transform) && !string.IsNullOrEmpty(p.Value.RoleOverride))
                .ToDictionary(p => p.Key, p => p.Value.RoleOverride);
            matches = roles.ToLookup(p => p.Value, p => p.Key, StringComparer.Ordinal);
        }

        internal bool Unique(Transform t) => roles.TryGetValue(t, out var role) && matches[role].Count() == 1;
        internal JObject Selector(Transform t) => new JObject { ["role"] = roles[t] };

        internal Transform Find(JToken token, string context)
        {
            if (token?.Type == JTokenType.String) return UnityModelEdit.Resolve(root, model, (string)token);
            if (token is not JObject selector || selector.Count != 1 || selector["role"]?.Type != JTokenType.String ||
                ((string)selector["role"]).Length is < 1 or > 80)
                throw new ArgumentException($"shape.{context}.id: supply a transform ID or a role selector.");
            string role = (string)selector["role"];
            var candidates = matches[role];
            if (candidates.Count() != 1)
                throw new ArgumentException($"shape.{context}.role: expected one explicit '{role}', found {candidates.Count()}.");
            return candidates.Single();
        }
    }
}
