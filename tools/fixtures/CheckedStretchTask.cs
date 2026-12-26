using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEngine;

public static class CheckedStretchTask
{
    public static Func<bool> Prepare(GameObject root, string record)
    {
        if (root == null || string.IsNullOrEmpty(record)) return null;

        const float factor = 1.2f;
        try
        {
            var bookmark = JObject.Parse(record);
            var preview = UnityScriptEdit.Preview(root, new JObject { ["bookmark"] = bookmark },
                target => DirectStretch.TryEdit(target, factor), UnityScriptEdit.Stretch(1, factor));
            string ticket = (string)JObject.Parse(preview)["ticket"];

            return () =>
            {
                if (ticket == null || root == null) return false;
                string token = ticket;
                ticket = null; // Even a refused attempt consumes this function.
                try
                {
                    // The ticket rechecks the saved part before writing.
                    return UnityEditPreview.Apply(root, token) == 1;
                }
                catch (Exception ex) when (Rejected(ex)) { return false; }
            };
        }
        catch (Exception ex) when (Rejected(ex)) { return null; }
    }

    private static bool Rejected(Exception ex) =>
        ex is ArgumentException or InvalidOperationException or UnityException or JsonException;
}
