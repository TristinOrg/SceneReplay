using System;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEngine;

public static class CheckedField
{
    public static Func<bool> Prepare(GameObject root, string record, Func<GameObject, bool> edit, out string decision)
    {
        decision = "review";
        if (CheckedResume.Resolve(root, record) == null) return null;

        decision = "invalid";
        string ticket;
        try
        {
            var focus = new JObject { ["bookmark"] = JObject.Parse(record) };
            var preview = UnityScriptEdit.Preview(root, focus, edit, UnityScriptEdit.Stretch(1, 1.2f));
            ticket = (string)JObject.Parse(preview)["ticket"];
            if (string.IsNullOrEmpty(ticket)) return null;
        }
        catch (Exception) { return null; }

        decision = "ready";
        return () =>
        {
            if (ticket == null) return false;
            var token = ticket;
            ticket = null;
            // The bookmarked preview revalidates the part before committing the measured mesh.
            try { return UnityEditPreview.Apply(root, token) == 1; }
            catch (Exception) { return false; }
        };
    }
}