using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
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

    private static JObject Character(string request)
    {
        File.WriteAllText("character.json",JObject.Parse(request).ToString());
        return Run("scene-agent",source:"character.json");
    }

    private static void Create()
    {
        if ((int)Run("scene-create", source: "town.json")["bindings"] < 50) throw new Exception("Incomplete town.");
        var page = Run("scene-context", Target);
        if ((int)page["total"] != 1 || (string)page["rows"][0][0] != Target)
            throw new Exception("Missing or ambiguous binding.");
    }

    // Persist a read-only part locator and a deliberately stale ticket across two Editor processes.
    private const string MachinePath = "Assets/Bookmark.unity", MeshPath = "Assets/BookmarkPart.fbx";
    private static string PartId(Transform part) => "unity:" + part.GetInstanceID();

    private static string Layout(GameObject root, string left, string right) =>
        (string)UnitySceneFleet.Run(root, new JObject { ["action"]="layout", ["axis"]="x",
            ["gap"]=0.25, ["ids"]=new JArray(left,right) })["ticket"];

    private static void SaveBookmark()
    {
        var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        File.Copy("merged-chair.fbx",MeshPath);
        AssetDatabase.ImportAsset(MeshPath,ImportAssetOptions.ForceSynchronousImport);
        var importer=(ModelImporter)AssetImporter.GetAtPath(MeshPath);
        if (!importer.isReadable)
        {
            importer.isReadable=true;
            importer.SaveAndReimport();
        }
        var mesh=AssetDatabase.LoadAssetAtPath<GameObject>(MeshPath).GetComponentInChildren<MeshFilter>().sharedMesh;
        var root=new GameObject("Machine");
        Transform Part(float x)
        {
            var part=new GameObject("Twin",typeof(MeshFilter),typeof(MeshRenderer)).transform;
            part.GetComponent<MeshFilter>().sharedMesh=mesh;
            part.SetParent(root.transform,false);
            part.localPosition=Vector3.right*x;
            return part;
        }
        var left=Part(-2);
        var right=Part(2);
        if (!EditorSceneManager.SaveScene(scene,MachinePath)) throw new Exception("Cannot save twins.");
        var request=new JObject { ["mode"]="scene",["action"]="bookmark",["nodeId"]=PartId(right) };
        var entry=UnityModelAgent.Run(root,request.ToString());
        entry["ticket"]=Layout(root,PartId(left),PartId(right));
        File.WriteAllText("bookmark.json",entry.ToString());
        right.name="Renamed";
        if (!EditorSceneManager.SaveScene(scene,MachinePath)) throw new Exception("Cannot save rename.");

        // A second scene contains an actual edited mesh and a fresh post-edit bookmark.
        Stretch(root, PartId(right));
        if (!EditorSceneManager.SaveScene(scene, ScriptScene)) throw new Exception("Cannot save script variant.");
        var resume = UnitySceneFleet.Run(root, new JObject { ["action"]="bookmark", ["nodeId"]=PartId(right) });
        resume["native"] = GlobalObjectId.GetGlobalObjectIdSlow(right).ToString();
        File.WriteAllText("resume.json", resume.ToString());
        right.name = "Second rename";
        if (!EditorSceneManager.SaveScene(scene, ScriptScene)) throw new Exception("Cannot save script rename.");
    }

    const string ScriptScene = "Assets/ScriptVariant.unity";

    static void Stretch(GameObject root, JToken id)
    {
        var preview = UnityScriptEdit.Preview(root, id, o => DirectStretch.TryEdit(o, 1.2f),
            UnityScriptEdit.Stretch(1, 1.2f));
        UnityEditPreview.Apply(root, (string)JObject.Parse(preview)["ticket"]);
    }

    static void ResumeScript()
    {
        var root = EditorSceneManager.OpenScene(ScriptScene).GetRootGameObjects().Single();
        var left = root.transform.GetChild(0);
        var right = root.transform.GetChild(1);
        var entry = JObject.Parse(File.ReadAllText("resume.json"));
        var request = new JObject { ["action"]="resolve", ["bookmark"]=entry["bookmark"] };
        var answer = UnitySceneFleet.Run(root, request);
        if (!(bool)answer["resolved"] || !(bool)answer["renamed"] || (string)answer["nodeId"] != PartId(right))
            throw new Exception("Unable to resume saved edit " + answer);
        if (!GlobalObjectId.TryParse((string)entry["native"], out var native) ||
            GlobalObjectId.GlobalObjectIdentifierToObjectSlow(native) != right)
            throw new Exception("Native reference did not survive restart.");
        var source = left.GetComponent<MeshFilter>().sharedMesh;
        var selected = right.GetComponent<MeshFilter>();
        var protect = UnitySelectionStamp.Capture(left.gameObject);
        var stamp = UnitySelectionStamp.Capture(root);
        void Check(float factor)
        {
            var a = source.bounds;
            var b = selected.sharedMesh.bounds;
            if (Mathf.Abs(a.min.y - b.min.y) > 1e-5f || Mathf.Abs(b.size.y/a.size.y - factor) > 1e-5f ||
                UnitySelectionStamp.Capture(left.gameObject) != protect)
                throw new Exception("Incorrect resumed height, anchor or protected instance.");
        }
        Check(1.2f);
        // Changing the target after resolve must not silently refresh authorization at preview.
        var focus = new JObject { ["bookmark"]=entry["bookmark"] };
        var oldMesh = selected.sharedMesh;
        selected.sharedMesh = source;
        int calls = 0;
        try
        {
            UnityScriptEdit.Preview(root, focus, _ => { calls++; return false; }, UnityScriptEdit.Stretch(1,1.2f));
            throw new Exception("Accepted a changed target after resolve.");
        }
        catch (InvalidOperationException e) when (e.Message == "shape.script.bookmark: geometry") { }
        finally { selected.sharedMesh = oldMesh; }
        if (calls != 0) throw new Exception("Ran script before revalidating evidence.");
        foreach (bool guarded in new[] { false, true })
        {
            if (guarded) Stretch(root, focus);
            else if (!DirectStretch.TryEdit(((Transform)GlobalObjectId.GlobalObjectIdentifierToObjectSlow(native)).gameObject, 1.2f))
                throw new Exception("Native control refused resumed edit.");
            Check(1.44f);
            if ((string)UnitySceneFleet.Run(root, request)["reason"] != "geometry")
                throw new Exception("Superseded geometry unexpectedly resolved.");
            Undo.PerformUndo();
            if (stamp != UnitySelectionStamp.Capture(root)) throw new Exception("Resume undo failed.");
        }
        Debug.Log("SCRIPT_PASS Restore");
    }

    private static void RestoreBookmark()
    {
        AssetDatabase.ImportAsset(MeshPath,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
        var root=EditorSceneManager.OpenScene(MachinePath).GetRootGameObjects().Single();
        var left=root.transform.GetChild(0);
        var right=root.transform.GetChild(1);
        var entry=JObject.Parse(File.ReadAllText("bookmark.json"));
        var request=new JObject { ["mode"]="scene",["action"]="resolve",["bookmark"]=entry["bookmark"] };
        JObject Resolve(GameObject selected)=>UnityModelAgent.Run(selected,request.ToString());
        var result=Resolve(root);
        if (!(bool)result["resolved"] || !(bool)result["renamed"] || (string)result["nodeId"]!=PartId(right) ||
            result["ticket"]!=null || (string)Resolve(left.gameObject)["reason"]!="root")
            throw new Exception("Bookmark lost across restart: "+result);
        try
        {
            UnityEditPreview.Apply(root,(string)entry["ticket"]);
            throw new Exception("Stale ticket accepted.");
        }
        catch (InvalidOperationException e) when (e.Message.Contains("shape.preview.stale")) { }
        var legacy = (JObject)entry["bookmark"].DeepClone();
        legacy["version"] = 1;
        legacy.Remove("basis");
        legacy.Remove("collision");
        var old = UnitySceneFleet.Run(root, new JObject { ["action"]="resolve", ["bookmark"]=legacy });
        if ((string)old["reason"]!="legacy" || old["nodeId"]!=null || !old["candidates"].HasValues)
            throw new Exception("Legacy bookmark silently trusted.");
        var malformed = (JObject)entry["bookmark"].DeepClone();
        malformed["basis"][1] = new JArray(0,1);
        try
        {
            UnitySceneFleet.Run(root, new JObject { ["action"]="resolve", ["bookmark"]=malformed });
            throw new Exception("Incomplete basis accepted.");
        }
        catch (ArgumentException) { }
        root.transform.SetPositionAndRotation(new Vector3(10000,0,500), Quaternion.Euler(0,30,0));
        if (!(bool)Resolve(root)["resolved"]) throw new Exception("Rigid assembly motion rejected.");
        root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        right.localScale = new Vector3(-1,1,1);
        if ((string)Resolve(root)["reason"]!="pose") throw new Exception("Mirror accepted.");
        right.localScale = Vector3.one;
        var trigger = right.gameObject.AddComponent<BoxCollider>();
        trigger.isTrigger = true;
        if ((string)Resolve(root)["reason"]!="collision") throw new Exception("New trigger accepted.");
        UnityEngine.Object.DestroyImmediate(trigger);
        var stamp=UnitySelectionStamp.Capture(root);
        UnityEditPreview.Apply(root,Layout(root,PartId(left),(string)result["nodeId"]));
        if (left.position.x!=-2 || right.position.x==2) throw new Exception("Wrong twin moved.");
        Undo.PerformUndo();
        if (stamp!=UnitySelectionStamp.Capture(root)) throw new Exception("Undo lost the twins.");
        right.localPosition=Vector3.left*2;
        left.localPosition=Vector3.right*2;
        if ((string)Resolve(root)["reason"]!="pose") throw new Exception("Swapped twins accepted.");
        right.localPosition=Vector3.right*2;
        right.GetComponent<MeshFilter>().sharedMesh=null;
        if ((string)Resolve(root)["reason"]!="geometry") throw new Exception("Missing mesh accepted.");
        UnityEngine.Object.DestroyImmediate(right.gameObject);
        UnityEngine.Object.Instantiate(left,root.transform).name="Twin";
        var missing=Resolve(root);
        if ((bool)missing["resolved"] || missing["nodeId"]!=null || ((JArray)missing["candidates"]).Count!=2)
            throw new Exception("Ambiguous twin resolution: "+missing);
        Debug.Log("BOOKMARK_PASS Restore");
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
        var chair = Selection.activeGameObject.GetComponentInChildren<MeshFilter>();
        if (chair.transform.TransformVector(Vector3.up).normalized.y < 0.999f)
            throw new Exception("Chair was imported upside down.");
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
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
        Run("scene-import-fbx", source: "hybrid-lamp.fbx");
        var source = Selection.activeGameObject;
        var original = source.GetComponentInChildren<MeshFilter>().sharedMesh;
        var mapping = Run("scene-hybrid");
        File.WriteAllText("lamp-map.json", mapping.ToString());
        if ((int)mapping["parametric"] != 2 || (int)mapping["preserved"] != 1 ||
            !mapping.ToString().Contains("lowpoly/lathe-profile")) throw new Exception(mapping.ToString());
        var profile = mapping["parts"].Single(p => (string)p["type"] == "lowpoly/extruded-profile");
        if ((string)profile["mode"] != "parametric" ||
            (string)mapping["parts"].Single(p => (string)p["mode"] == "original")["target"] == null)
            throw new Exception("Missing hybrid mapping.");
        string id = (string)profile["id"];
        var edit = new JObject { ["nodeId"] = id, ["parameters"] = new JObject { ["profileDepth"] = 0.025 } };
        var task = new JObject { ["minSilhouetteIoU"] = 0.85f, ["steps"] = new JArray(new JObject
            { ["geometry"] = new JObject { ["edits"] = new JArray(edit) } }) };
        File.WriteAllText("lamp-task.json",task.ToString());
        File.WriteAllText("lamp-result.json",Run("scene-task",source:"lamp-task.json").ToString());
        var hybrid = Selection.activeGameObject;
        var raw = hybrid.GetComponentsInChildren<MeshFilter>().Single(f => f.name.EndsWith(" Original")).sharedMesh;
        if (raw.triangles.Length != 384*3 || !raw.vertices.SequenceEqual(original.vertices))
            throw new Exception("Unexpected lamp residual.");
        File.WriteAllText("raw-indices.json",JArray.FromObject(raw.triangles).ToString());
        Run("scene-persist");
        if (!UnityEditor.SceneManagement.EditorSceneManager.SaveScene(
            UnityEngine.SceneManagement.SceneManager.GetActiveScene(), "Assets/Hybrid.unity"))
            throw new Exception("Could not save hybrid.");
        var person=Character("{'mode':'character','action':'create','options':{'height':1.82,'build':1.08}}");
        if (!(bool)person["analysis"]["rig"]["complete"]) throw new Exception("Incomplete character.");
        var preview=Character("{'mode':'character','action':'preview','edits':["+
            "{'kind':'legLength','factor':1.08},{'kind':'pose','bone':'LeftUpperArm','euler':[0,0,43],'mirror':true},"+
            "{'kind':'blendShape','name':'Smile','weight':80}]}");
        var applied=Character("{'mode':'character','action':'apply','ticket':'"+preview["ticket"]+"'}");
        if (!(bool)applied["applied"] || (int)applied["verification"]["movedVertices"]<100)
            throw new Exception("Character preview did not deform the skin.");
        var variant=Character("{'mode':'character','action':'save'}");
        File.WriteAllText("person.json",new JObject {
            ["prefab"]=variant["prefab"],["original"]=person["prefab"],
            ["leg"]=applied["after"]["rig"]["measurements"]["leftLegLength"]
        }.ToString());
        SaveBookmark();
        ResumeTrial.Save();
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
        scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Hybrid.unity");
        var hybrid = scene.GetRootGameObjects().Single(g => g.name.EndsWith(" Hybrid"));
        var original = scene.GetRootGameObjects().Single(g => g != hybrid).GetComponentInChildren<MeshFilter>().sharedMesh;
        var raw = hybrid.GetComponentsInChildren<MeshFilter>().Single(f => f.name.EndsWith(" Original")).sharedMesh;
        if (!raw.vertices.SequenceEqual(original.vertices) || !raw.normals.SequenceEqual(original.normals) ||
            !raw.triangles.SequenceEqual(JArray.Parse(File.ReadAllText("raw-indices.json")).Values<int>()))
            throw new Exception("Residual geometry lost on reload.");
        Selection.activeGameObject = hybrid;
        var request = JObject.Parse(File.ReadAllText("lamp-task.json"));
        string node = (string)request["steps"][0]["geometry"]["edits"][0]["nodeId"];
        File.WriteAllText("query.json",new JObject { ["nodeId"] = node }.ToString());
        var geometry = Run("scene-geometry",source:"query.json");
        if (Mathf.Abs((float)geometry["geometry"]["parameters"]["profileDepth"]-0.025f) > 1e-5f)
            throw new Exception("Profile depth lost on reload.");
        var contacts = Run("scene-contacts");
        File.WriteAllText("lamp-contacts.json",contacts.ToString());
        if ((int)contacts["total"] != 2 || contacts["pairs"].Any(p => (int)p["transversePairs"] > 0))
            throw new Exception("Expected two lamp joints without transverse crossings: " + contacts);
        Run("scene-review","lamp.png");
        Run("scene-export","lamp.glb");
        var person=JObject.Parse(File.ReadAllText("person.json"));
        foreach (string key in new[]{"original","prefab"})
        {
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)person[key]);
            var actor=(GameObject)PrefabUtility.InstantiatePrefab(prefab);
            Selection.activeGameObject=actor;
            var info=Character("{'mode':'character','action':'analyze'}")["analysis"];
            var animator=actor.GetComponent<Animator>();
            if (!(bool)info["skin"]["valid"] || !(bool)info["rig"]["complete"] ||
                !animator.avatar.isValid || !animator.avatar.isHuman || !animator.GetBoneTransform(HumanBodyBones.Head))
                throw new Exception("Character skin or avatar lost on reload.");
            var mouth=actor.GetComponentsInChildren<SkinnedMeshRenderer>().Single(r=>r.name=="Mouth");
            float smile=mouth.GetBlendShapeWeight(mouth.sharedMesh.GetBlendShapeIndex("Smile"));
            float leg=(float)info["rig"]["measurements"]["leftLegLength"];
            float pose=Quaternion.Angle(Quaternion.identity,animator.GetBoneTransform(HumanBodyBones.LeftUpperArm).localRotation);
            bool edited=key=="prefab";
            if (smile!=(edited?80:0) || Mathf.Abs(pose-(edited?43:0))>0.005f ||
                Mathf.Abs(leg*(edited?1:1.08f)-(float)person["leg"])>1e-4f)
                throw new Exception($"Character state changed on reload: {key} {smile} {pose} {leg}");
            UnityEngine.Object.DestroyImmediate(actor);
        }
        Debug.Log("CHARACTER_PASS Restore");
        RestoreBookmark();
        ResumeScript();
        ResumeTrial.Restore();
        Debug.Log("AGENT_PASS Restore");
    }
}
