using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>Runs only in the disposable test project prepared by tools/test_unity.py.</summary>
public static class SceneReplayAgentSmoke
{
    private const string Target = "town.building.ramen.roof.front";

    private static JObject Run(string command, string argument = null, string source = null)
    {
        const string dir = "Library/SceneReplayAutomation/";
        Directory.CreateDirectory(dir);
        var request = new JObject { ["command"] = command, ["argument"] = argument, ["source"] = source };
        File.WriteAllText(dir + "request.json", request.ToString());
        if (!EditorApplication.ExecuteMenuItem("SceneReplay/Automation/Process Request"))
            throw new Exception("Missing SceneReplay automation menu.");
        var reply = JObject.Parse(File.ReadAllText(dir + "result.json"));
        if (!(bool)reply["success"]) throw new Exception(reply.ToString());
        return (JObject)reply["data"];
    }

    private static void Create()
    {
        if ((int)Run("scene-create", source: "town.json")["bindings"] < 50) throw new Exception("Incomplete town.");
        var page = Run("scene-context", Target);
        if ((int)page["total"] != 1 || (string)page["rows"][0][0] != Target)
            throw new Exception("Missing or ambiguous binding.");
    }

    /// <summary>Creates and edits a real sample through the same file requests as the agent.</summary>
    public static void Save()
    {
        Create();
        Run("scene-apply", (string)Run("scene-geometry", source: "town-roof.json")["ticket"]);
        Run("scene-apply", (string)Run("scene-preview", source: "town-roof-name.json")["ticket"]);
        var saved = Run("scene-save", "Town smoke");
        File.WriteAllText("revision.txt", (string)saved["revision"]);
        Debug.Log("AGENT_PASS Save");
    }

    /// <summary>Restores into a new instance after restart, exports and checks native undo.</summary>
    public static void Restore()
    {
        Create();
        string id = File.ReadAllText("revision.txt");
        if (!Run("scene-history").ToString().Contains(id)) throw new Exception("Missing revision.");
        Run("scene-apply", (string)Run("scene-restore", id)["ticket"]);
        if ((string)Run("scene-query", Target)["parts"][0]["name"] != "Modified roof")
            throw new Exception("Wrong restored name.");
        Run("scene-export", "town.glb");
        if ((int)Run("scene-review", "town.png")["renderers"] < 10)
            throw new Exception("Incomplete visual review.");
        Undo.PerformUndo();
        if ((string)Run("scene-query", Target)["parts"][0]["name"] == "Modified roof")
            throw new Exception("Failed to undo restoration.");
        Debug.Log("AGENT_PASS Restore");
    }
}
