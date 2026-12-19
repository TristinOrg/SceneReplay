using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Checks rendered visibility and optionally iterates on bounded support corrections.</summary>
    public static class UnityVisualReview
    {
        /// <summary>In-memory four-view review for native clients, without file writes.</summary>
        public static JObject Snapshot(GameObject root)
        {
            UnityModelEdit.RequireScene(root);
            var view = new UnityReviewRender(root,192,positiveZFront:root.GetComponentInChildren<SkinnedMeshRenderer>()!=null);
            return new JObject { ["mimeType"]="image/png", ["imageBase64"]=Convert.ToBase64String(view.Png()),
                ["views"]=new JArray("isometric","front","top","right"),
                ["visiblePixels"]=new JArray(view.Coverage), ["unseenCount"]=view.Hidden.Count };
        }

        /// <summary>Produces a geometry contact sheet. Zero passes is a read-only scene review.</summary>
        public static string Run(GameObject root, string path, int passes = 0, int resolution = 384,
            float groundY = 0, float maxCorrection = 0.25f)
        {
            UnityModelEdit.RequireScene(root);
            if (passes < 0 || passes > 5 || string.IsNullOrWhiteSpace(path) ||
                !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || File.Exists(path))
                throw new ArgumentException("shape.review.request: choose a new PNG and 0 to 5 passes.");
            path = Path.GetFullPath(path);
            bool character=root.GetComponentInChildren<SkinnedMeshRenderer>()!=null;
            var view = new UnityReviewRender(root, resolution,positiveZFront:character);
            JObject Check(bool repair) => JObject.Parse(UnitySceneQuality.Analyze(root, groundY: groundY,
                repair: repair, maxCorrection: maxCorrection));
            var initial = Check(false);
            var quality = initial;
            var steps = new JArray();
            int accepted = 0;
            if (passes > 0) Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                for (int i = 0; i < passes && (int)quality["total"] > 0 && !(bool)quality["truncated"]; i++)
                {
                    var plan = Check(true);
                    string ticket = (string)plan["preview"]?["ticket"];
                    if (ticket == null) break;
                    Undo.IncrementCurrentGroup();
                    int step = Undo.GetCurrentGroup();
                    int changed = UnityEditPreview.Apply(root, ticket);
                    var next = new UnityReviewRender(root, resolution,positiveZFront:character);
                    var after = Check(false);
                    bool improved = (int)after["total"] < (int)quality["total"] &&
                        next.Hidden.IsSubsetOf(view.Hidden) && next.Count == view.Count;
                    steps.Add(new JObject { ["pass"] = i+1, ["changed"] = changed, ["accepted"] = improved,
                        ["before"] = quality["total"], ["after"] = after["total"] });
                    if (!improved)
                    {
                        Undo.RevertAllDownToGroup(step);
                        break;
                    }
                    accepted++;
                    quality = after;
                    view = next;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                byte[] bytes = view.Png();
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    output.Write(bytes, 0, bytes.Length);
                if (accepted > 0) Undo.CollapseUndoOperations(group);
                return new JObject
                {
                    ["path"] = path, ["renderers"] = view.Count, ["acceptedPasses"] = accepted, ["steps"] = steps,
                    ["initialIssues"] = initial["total"], ["issues"] = quality["total"],
                    ["views"] = new JArray("isometric", "front", "top", "right"), ["visiblePixels"] = new JArray(view.Coverage),
                    ["unseenCount"] = view.Hidden.Count, ["unseenIds"] = new JArray(view.Hidden.OrderBy(x => x).Take(100))
                }.ToString();
            }
            catch
            {
                if (passes > 0) Undo.RevertAllDownToGroup(group);
                throw;
            }
            finally { if (passes > 0) Undo.IncrementCurrentGroup(); }
        }
    }
}
