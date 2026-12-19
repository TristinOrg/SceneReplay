using System;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>One explicit, selection-bound continuation. No scene components or persistent chat history.</summary>
    internal static class UnityEditConversation
    {
        private static GameObject owner;
        private static Transform part;
        private static string ticket, node;
        private static Matrix4x4 pose;

        internal static void Resolve(GameObject selection,JObject request)
        {
            if (request["context"]==null) return;
            if (request["context"].Type!=JTokenType.String || (string)request["context"]!=ticket ||
                selection==null || owner!=selection || part==null || pose!=part.localToWorldMatrix ||
                !owner.TryGetComponent<UnityShapeModel>(out var model) || !model.TryGetTransform(node,out var now) || now!=part)
                throw new ArgumentException("shape.context.stale: use the last successful edit on this selection.");
            if (request["instruction"]?.Type!=JTokenType.String || ((string)request["instruction"]).Length>768)
                throw new ArgumentException("Expected a bounded follow-up instruction.");
            string input=((string)request["instruction"]).Trim();
            var prefix=Regex.Match(input,@"^(?:(?:再)?(?:把|将)?它|(?:make |resize )?it\s+)",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if (!prefix.Success) throw new ArgumentException("Refer to the last part with it or 它.");
            string suffix=input.Substring(prefix.Length).TrimStart();
            if (!Regex.IsMatch(suffix,@"^(?:加宽|加深|加高|降低|缩窄|变窄|变浅|wider|narrower|taller|shorter|deeper|shallower)",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                throw new ArgumentException("Expected a relative size change for the last part.");
            request["instruction"]="#"+node+" "+suffix;
            request.Remove("context");
        }

        internal static void Remember(GameObject root,JObject trace)
        {
            ticket=null;
            var step=trace["steps"]?.Last;
            node=(string)step?["scaled"]?.First ?? (string)step?["target"] ?? (string)trace["route"]?["nodeId"];
            if (node==null || !root.GetComponent<UnityShapeModel>().TryGetTransform(node,out part)) return;
            owner=root;
            pose=part.localToWorldMatrix;
            trace["context"]=ticket=Guid.NewGuid().ToString("N");
            trace["focus"]=node;
        }
    }
}
