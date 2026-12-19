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
        File.WriteAllText("house.json", Run("template", "house").ToString());
        var entry = Run("library-add", "Smoke House", "house.json");
        File.WriteAllText("house-id.txt", (string)entry["id"]);
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
        Selection.activeGameObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
        string node = (string)Run("scene-bind")["root"];
        File.WriteAllText("roles.json", new JObject { [node] = "vehicle.body" }.ToString());
        Run("scene-annotate", source: "roles.json");
        if (!UnityEditor.SceneManagement.EditorSceneManager.SaveScene(
            UnityEngine.SceneManagement.SceneManager.GetActiveScene(), "Assets/Annotated.unity"))
            throw new Exception("Could not persist native role.");
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
        Run("scene-import-fbx", source: "merged-chair.fbx");
        var regions = Run("scene-regions");
        File.WriteAllText("regions.json", regions.ToString());
        if ((int)regions["total"] != 6 || !regions.ToString().Contains("furniture.seat") ||
            !regions.ToString().Contains("furniture.back")) throw new Exception(regions.ToString());
        var plan = Run("scene-plan", "scale backrest wider 5%");
        Run("scene-apply", (string)plan["ticket"]);
        if ((int)Run("scene-persist")["changed"] != 1) throw new Exception("Missing persisted edit.");
        File.WriteAllText("quality.json", Run("scene-score").ToString());
        File.WriteAllText("before.json", Run("scene-regions").ToString());
        if (!UnityEditor.SceneManagement.EditorSceneManager.SaveScene(
            UnityEngine.SceneManagement.SceneManager.GetActiveScene(), "Assets/Merged.unity"))
            throw new Exception("Could not save mesh edits.");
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
        string house = File.ReadAllText("house-id.txt");
        if (!JToken.DeepEquals(Run("library-get", house), JObject.Parse(File.ReadAllText("house.json"))))
            throw new Exception("House snapshot changed.");
        if ((int)Run("library-place", house)["bindings"] < 5) throw new Exception("Incomplete house.");
        Run("scene-export", "house.glb");
        Run("scene-review", "house.png");
        var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Annotated.unity");
        Selection.activeGameObject = scene.GetRootGameObjects()[0];
        if ((string)Run("scene-recognize")["parts"][0]["role"] != "vehicle.body")
            throw new Exception("Lost native role across restart.");
        scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Merged.unity");
        Selection.activeGameObject = scene.GetRootGameObjects()[0];
        Run("scene-regress", source: "quality.json");
        if (!JToken.DeepEquals(Run("scene-regions"), JObject.Parse(File.ReadAllText("before.json"))))
            throw new Exception("Mesh edits changed across reload.");
        var fit = Run("scene-fit-report");
        File.WriteAllText("fit.json", fit.ToString());
        if ((int)fit["rejected"] != 0) throw new Exception(fit.ToString());
        File.WriteAllText("chair.json", Run("scene-reconstruct").ToString());
        Run("scene-create", source: "chair.json");
        Run("scene-review", "chair.png");
        Run("scene-export", "chair.glb");
        Debug.Log("AGENT_PASS Restore");
    }
}
