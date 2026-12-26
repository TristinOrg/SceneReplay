using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Repeatable visibility and placement checks for bound models.</summary>
    public static class UnityQualityBaseline
    {
        private const string Schema = "scenereplay.quality/1";

        /// <summary>Collect metrics with stable identities and a fixed raster size.</summary>
        public static JObject Capture(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            if (!root.TryGetComponent<UnityShapeModel>(out var model)) throw new ArgumentException("Bind the root first.");
            var ids = model.EnumerateBindings().ToDictionary(p => p.Key, p => p.Value);
            var active = root.GetComponentsInChildren<Renderer>()
                .Where(r => r.enabled && (r is MeshRenderer || r is SkinnedMeshRenderer))
                .Select(r => ids.TryGetValue(r.transform, out string id) ? id :
                    throw new ArgumentException("Refresh bindings first.")).OrderBy(id => id,StringComparer.Ordinal).ToArray();
            var analysis = JObject.Parse(UnitySceneQuality.Audit(root));
            if ((bool)analysis["truncated"]) throw new ArgumentException($"Narrow the audit to at most {UnitySceneQuality.BaselineLimit} findings.");
            var view = new UnityReviewRender(root, 256);
            int issues = (int)analysis["total"];
            float score = Mathf.Max(0,100 - (issues*20f+view.Hidden.Count*30f)/view.Count);
            return new JObject { ["schema"] = Schema, ["score"] = Math.Round(score,2),
                ["renderers"] = new JArray(active), ["hidden"] = new JArray(view.Hidden.OrderBy(s => s,StringComparer.Ordinal)),
                ["findings"] = analysis["findings"] };
        }

        /// <summary>Gate on individual regressions even if another improvement offsets the score.</summary>
        public static JObject Compare(GameObject root, string json)
        {
            var old = JObject.Parse(json);
            if ((string)old["schema"] != Schema || old["renderers"] is not JArray parts || parts.Count == 0 ||
                old["hidden"] is not JArray hidden || old["findings"] is not JArray findings)
                throw new ArgumentException("Expected a quality baseline.");
            var current = Capture(root);
            var missing = parts.Values<string>().Except(current["renderers"].Values<string>()).ToArray();
            var unseen = current["hidden"].Values<string>().Except(hidden.Values<string>()).ToArray();
            var worse = new JArray();
            (string,string,string) Key(JToken issue)
            {
                string a = (string)issue["id"], b = (string)issue["other"];
                if ((string)issue["code"] == "bounds.overlap" && string.CompareOrdinal(a,b) > 0) (a,b) = (b,a);
                return ((string)issue["code"],a,b);
            }
            var prior = findings.ToDictionary(Key,i => Mathf.Abs((float)i["value"]));
            foreach (var issue in current["findings"])
                if (!prior.TryGetValue(Key(issue),out var value) || Mathf.Abs((float)issue["value"]) > value + 0.001f)
                    worse.Add(issue);
            return new JObject { ["passed"] = missing.Length == 0 && unseen.Length == 0 && worse.Count == 0,
                ["missing"] = new JArray(missing), ["newlyHidden"] = new JArray(unseen),
                ["regressions"] = worse, ["current"] = current };
        }
    }
}
