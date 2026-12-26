using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;

public static class CheckedResume
{
    public static string Remember(GameObject root, Transform part)
    {
        if (root == null || part == null) return null;

        var result = UnitySceneFleet.Run(root, new JObject
        {
            ["action"] = "bookmark",
            ["nodeId"] = "unity:" + part.GetInstanceID()
        });
        return result["bookmark"].ToString(Formatting.None);
    }

    public static Transform Resolve(GameObject root, string record)
    {
        if (root == null || string.IsNullOrEmpty(record)) return null;

        try
        {
            var bookmark = JObject.Parse(record);
            var result = UnitySceneFleet.Run(root, new JObject
            {
                ["action"] = "resolve",
                ["bookmark"] = bookmark
            });
            if ((bool?)result["resolved"] != true) return null;

            // The returned nodeId can be a model binding. Use the validated scene ID.
            return GlobalObjectId.TryParse((string)bookmark["part"], out var id)
                ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Transform
                : null;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (UnityException) { return null; }
        catch (JsonException) { return null; }
    }
}
