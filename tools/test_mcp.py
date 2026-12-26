"""Real Coplay stdio integration smoke in a fresh Unity project. Run with the provider's Python environment."""
import argparse
import asyncio
import base64
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

from test_unity import ROOT, prepare
from scenereplay_sdk import SceneReplay

BOOT = """
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using SceneReplay;
using SceneReplay.Unity;
using SceneReplay.Unity.Editor;
using MCPForUnity.Editor.Services.Transport.Transports;

public static class SmokeBridge
{
    // Observe the live scene separately from the batch response, including untouched roots and both FBX assets.
    private static void RecordBatch(string phase)
    {
        var state = new JObject();
        var selected = new JObject();
        foreach (var asset in Selection.objects.Cast<UnityEngine.GameObject>())
            selected[asset.GetInstanceID().ToString()] = UnitySelectionStamp.Capture(asset);
        var roots = new JObject();
        foreach (var root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
        {
            var sizes = root.GetComponentsInChildren<UnityEngine.MeshRenderer>(true).Select(r => r.bounds.size);
            roots[root.GetInstanceID().ToString()] = new JObject {
                ["stamp"] = UnitySelectionStamp.Capture(root),
                ["sizes"] = JArray.FromObject(sizes.Select(s => new[] { s.x, s.y, s.z }))
            };
        }
        state["active"] = Selection.activeInstanceID;
        state["selection"] = selected;
        state["roots"] = roots;
        File.WriteAllText(phase + ".json", state.ToString());
        File.WriteAllText(phase + ".done", "ok");
    }

    public static void Start()
    {
        var group = new ShapeNode("root","MCP graph",ShapeTypes.Group);
        int index = 0;
        foreach (string id in new[] { "a","b","c" })
        {
            var node = new ShapeNode(id,id,"lowpoly/frustum");
            node.Parameters["topWidth"] = 0.8f;
            node.Transform.Position = new ForgeVector3(index++*2,0.5f,0);
            group.Add(node);
        }
        UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Graph",group)));
        StdioBridgeHost.StartAutoConnect();
        File.WriteAllText("ready.txt",StdioBridgeHost.GetCurrentPort().ToString());
        var deadline = EditorApplication.timeSinceStartup + 300;
        EditorApplication.update += () =>
        {
            if (File.Exists("reload.request") && !File.Exists("reload.done"))
            {
                var current = Selection.activeGameObject;
                UnityGeneratedModelAssetStore.PersistSelection(current);
                var path = "Assets/Graph.unity";
                if (!UnityEditor.SceneManagement.EditorSceneManager.SaveScene(current.scene,path))
                    throw new System.Exception("Failed to save graph");
                UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
                var restored = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path);
                Selection.activeGameObject = System.Array.Find(restored.GetRootGameObjects(),g => g.name == "MCP graph");
                File.WriteAllText("reload.done","ok");
            }
            if (File.Exists("chair.request") && !File.Exists("chair.done"))
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/merged-chair.fbx");
                File.WriteAllText("chair.done","ok");
            }
            if (File.Exists("reselect.request") && !File.Exists("reselect.done"))
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/merged-chair.fbx");
                File.WriteAllText("reselect.done","ok");
            }
            if (File.Exists("lamp.request") && !File.Exists("lamp.done"))
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/hybrid-lamp.fbx");
                File.WriteAllText("lamp.done","ok");
            }
            if (File.Exists("batch.request") && !File.Exists("batch.done"))
            {
                Selection.objects = new UnityEngine.Object[] {
                    AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/merged-chair.fbx"),
                    AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/hybrid-lamp.fbx") };
                RecordBatch("batch");
            }
            foreach (var phase in new[] { "batch-rollback", "batch-commit", "batch-undo" })
            {
                if (!File.Exists(phase + ".request") || File.Exists(phase + ".done")) continue;
                if (phase == "batch-undo") Undo.PerformUndo();
                RecordBatch(phase);
            }
            if (File.Exists("equipment.request") && !File.Exists("equipment.done"))
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/CeilingLamp_Lamp_01.fbx");
                File.WriteAllText("equipment.done","ok");
            }
            if (File.Exists("turntable.request") && !File.Exists("turntable.done"))
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/platform_Turntable.fbx");
                File.WriteAllText("turntable.done","ok");
            }
            if (File.Exists("pair.request") && !File.Exists("pair.done"))
            {
                var pair = new UnityEngine.GameObject("Visual verification");
                foreach (int sign in new[]{-1,1})
                {
                    var part = UnityEngine.GameObject.CreatePrimitive(UnityEngine.PrimitiveType.Cube);
                    part.name = sign < 0 ? "Left" : "Right";
                    part.transform.SetParent(pair.transform,false);
                    part.transform.localPosition = UnityEngine.Vector3.right*sign;
                }
                Selection.activeGameObject = pair;
                File.WriteAllText("pair.done","ok");
            }
            if (File.Exists("distort.request") && !File.Exists("distort.done"))
            {
                var pair = Selection.activeGameObject.transform;
                pair.Find("Left").localScale = new UnityEngine.Vector3(.8f,1,1);
                pair.Find("Right").localScale = new UnityEngine.Vector3(1,.8f,1);
                File.WriteAllText("distort.done","ok");
            }
            if (File.Exists("character.request") && !File.Exists("character.done"))
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>("Assets/CharacterFixture.fbx");
                File.WriteAllText("character.done","ok");
            }
            if (File.Exists("stop.txt") || EditorApplication.timeSinceStartup > deadline)
            {
                StdioBridgeHost.Stop();
                EditorApplication.Exit(0);
            }
        };
    }
}
"""


async def exercise(project, env, server):
    from mcp import ClientSession, StdioServerParameters
    from mcp.client.stdio import stdio_client

    params = StdioServerParameters(command=str(server), args=["--transport", "stdio"], env=env)
    with (project / "server.log").open("w", encoding="utf-8") as errors:
        async with stdio_client(params, errlog=errors) as (reader, writer):
            async with ClientSession(reader, writer) as client:
                await client.initialize()
                for _ in range(12):
                    names = sorted(t.name for t in (await client.list_tools()).tools if t.name.startswith("scenereplay_"))
                    if len(names) >= 21:
                        break
                    await asyncio.sleep(1)
                print("Native tools", names, flush=True)
                if len(names) < 21:
                    raise RuntimeError("Missing native tools")

                called = set()

                async def call(name, *, expected_error=None, **args):
                    called.add("scenereplay_" + name)
                    result = await client.call_tool("scenereplay_" + name, args)
                    data = result.structuredContent or json.loads(result.content[0].text)
                    if result.isError:
                        raise RuntimeError(str(result.content))
                    if "result" in data:
                        data = data["result"]
                    if expected_error is not None:
                        if data.get("success") is not False or data.get("error") != expected_error:
                            raise RuntimeError(f"Expected {expected_error}: {data}")
                    elif data.get("success") is False:
                        raise RuntimeError(str(data))
                    return data.get("data", data)

                status = await call("status")
                print("Status", status, flush=True)
                if Path(status["project"]).resolve() != (project / "Assets").resolve():
                    raise RuntimeError("Wrong instance")
                inferred = await call("infer")
                if inferred["proposed"] != 2:
                    raise RuntimeError(str(inferred))
                link_goal = "auto link then set #a:topWidth to 0.94"
                proposal = await call("plan", instruction=link_goal)
                if len(proposal["evidence"]) != 2 or (await call("graph_read"))["links"]:
                    raise RuntimeError(str(proposal))
                linked = await call("model", instruction=link_goal)
                follower = await call("geometry", json=json.dumps({"nodeId": "c"}))
                if not linked["accepted"] or abs(follower["geometry"]["parameters"]["topWidth"] - 0.94) > 1e-5:
                    raise RuntimeError(str(linked))
                print("Linked parameters", linked["steps"], flush=True)
                alternatives = [[{"nodeId": "a", "parameters": {"topWidth": size}}] for size in (1.4, 0.9)]
                if (await call("compare", json=json.dumps({"candidates": alternatives})))["selected"] != 1:
                    raise RuntimeError("Unexpected visual ranking")
                links = [{"from": "b/topWidth", "to": "c/topDepth", "offset": 0.1},
                         {"from": "a/topWidth", "to": "b/topWidth", "scale": 0.5}]
                preview = await call("graph", json=json.dumps({"links": links}))
                await call("apply", ticket=preview["ticket"])
                assert len((await call("graph_read"))["links"]) == 2
                preview = await call("geometry", json=json.dumps({"edits": [{"nodeId": "a", "parameters": {"topWidth": 1.2}}]}))
                assert len(preview["changes"]) == 3
                await call("apply", ticket=preview["ticket"])
                node = await call("geometry", json=json.dumps({"nodeId": "c"}))
                assert abs(node["geometry"]["parameters"]["topDepth"] - 0.7) < 1e-5
                (project / "reload.request").touch()
                for _ in range(120):
                    if (project / "reload.done").exists():
                        break
                    await asyncio.sleep(0.25)
                else:
                    raise TimeoutError("Scene reload failed")
                if len((await call("graph_read"))["links"]) != 2:
                    raise RuntimeError("Graph lost after scene reload")
                await call("score")
                await call("contacts")
                await call("context")
                goal = {"goals": [{"nodeId": "a", "parameter": "topWidth", "value": 0.9}],
                        "maxStep": 0.1, "minSilhouetteIoU": 0.65}
                outcome = await call("optimize", json=json.dumps(goal))
                if not outcome["reached"] or len(outcome["attempts"]) < 2:
                    raise RuntimeError(str(outcome))
                node = await call("geometry", json=json.dumps({"nodeId": "c"}))
                if abs(node["geometry"]["parameters"]["topDepth"] - 0.55) > 1e-5:
                    raise RuntimeError("Propagation failed after reload")
                review = await call("review")
                image = base64.b64decode(review["imageBase64"], validate=True)
                if image[:4] != bytes([137, 80, 78, 71]) or min(review["visiblePixels"]) <= 0:
                    raise RuntimeError("Invalid native review")
                (project / "review.png").write_bytes(image)
                (project / "result.json").write_text(json.dumps({"tools": names, "goal": goal, "result": outcome,
                    "final": node, "links": links}, indent=2), encoding="utf-8")
                (project / "chair.request").touch()
                for _ in range(120):
                    if (project / "chair.done").exists():
                        break
                    await asyncio.sleep(0.25)
                else:
                    raise TimeoutError("Chair selection failed")
                analysis = await call("agent", json=json.dumps({"mode": "analyze", "review": True}))
                if analysis["applied"] or analysis["analysis"]["editableMeshes"] != 6:
                    raise RuntimeError(str(analysis["analysis"]))
                (project / "agent-before.png").write_bytes(base64.b64decode(analysis["review"]["imageBase64"], validate=True))
                await call("bind")
                prediction = await call("infer")
                rules = prediction["merged"]["supportRules"]
                if len(rules) != 8 or not all(rule["mirrored"] for rule in rules):
                    raise RuntimeError(str(prediction))
                if prediction["assembly"]["renderers"] != 1:
                    raise RuntimeError("Expected a single merged mesh")
                for label in ("before", "after"):
                    if label == "after":
                        instruction = "把椅子加宽20%，保持腿部比例，再把靠背加高10%"
                        plan = await call("plan", instruction=instruction)
                        if len(plan["steps"]) != 2 or not plan["hybrid"]:
                            raise RuntimeError(str(plan))
                        chair = await call("model", instruction=instruction)
                        print("Attempts", chair["attempts"], flush=True)
                        if (not chair["accepted"] or chair["steps"][0]["moves"] != 4
                                or chair["attempts"][-1]["strategy"] != "support"):
                            raise RuntimeError(str(chair))
                        print("Chair", chair["steps"], chair["silhouetteIoU"], flush=True)
                    view = await call("review")
                    (project / f"chair-{label}.png").write_bytes(base64.b64decode(view["imageBase64"], validate=True))
                (project / "reselect.request").touch()
                for _ in range(120):
                    if (project / "reselect.done").exists():
                        break
                    await asyncio.sleep(0.25)
                else:
                    raise TimeoutError("Failed to reselect FBX")
                goal = {"mode": "edit", "instruction": "把椅子加宽15%，把靠背宽度设为椅面的90%，再把靠背加高15%", "review": True}
                goal["mode"] = "preview"
                goal["checks"] = [{"role": "furniture.seat", "axis": "x", "length": 0.598},
                                  {"role": "furniture.back", "axis": "x", "length": 0.5382}]
                # Run the same FBX request without image payloads in both response formats.
                # Reverse the second pair to share warm-up cost. Timings include MCP round trips.
                widths, elapsed = {}, {False: 0.0, True: 0.0}
                for compact in (False, True, True, False):
                    start = time.perf_counter()
                    data = await call("agent", json=json.dumps(dict(goal, review=False, compact=compact)))
                    elapsed[compact] += time.perf_counter() - start
                    widths[compact] = len(json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
                    if compact:
                        if ("analysis" in data or "after" in data or data["changes"] != full["changes"]
                                or data["validation"] != full["validation"] or not data["ticket"] or data["applied"]):
                            raise RuntimeError("Compact preview lost the measured edit")
                    else:
                        full = data
                if widths[True] >= widths[False]:
                    raise RuntimeError("Compact chair response did not reduce client context")
                print("Chair preview UTF-8 bytes", widths, "mean milliseconds",
                      {k: round(v * 500, 2) for k, v in elapsed.items()}, flush=True)
                preview = await call("agent", json=json.dumps(goal))
                if preview["applied"] or not preview["validation"]["passed"] or not preview["changes"]:
                    raise RuntimeError(str(preview["validation"]))
                run = await call("agent", json=json.dumps({"mode": "apply", "ticket": preview["ticket"]}))
                if run["after"] != preview["after"] or not run["validation"]["passed"]:
                    raise RuntimeError("Ticket did not reproduce the verified preview")
                if not run["applied"] or not run["selected"] or len(run["attempts"]) != 4:
                    raise RuntimeError(str(run["attempts"]))
                parts = {p["role"]: p["size"] for p in run["after"]["parts"]}
                if abs(parts["furniture.back"][0]/parts["furniture.seat"][0] - 0.9) > 1e-4:
                    raise RuntimeError(str(parts))
                print("Autonomous edit", run["selected"], parts, run["attempts"], flush=True)
                (project / "agent-after.png").write_bytes(base64.b64decode(run["review"]["imageBase64"], validate=True))
                follow = {"mode": "edit", "context": run["context"], "instruction": "再把它加高5%",
                          "checks": [{"role": "furniture.back", "axis": "y", "length": 0.45885}]}
                continuation = await call("agent", json=json.dumps(follow))
                if not continuation["applied"] or continuation["focus"] != run["focus"]:
                    raise RuntimeError("Follow-up affected the wrong node")
                print("Follow-up", continuation["validation"], flush=True)
                (project / "lamp.request").touch()
                for _ in range(120):
                    if (project / "lamp.done").exists():
                        break
                    await asyncio.sleep(0.25)
                else:
                    raise TimeoutError("FBX selection failed")
                status = await call("status")
                if status["selection"] != "hybrid-lamp":
                    raise RuntimeError(str(status))
                await call("bind")
                regions = await call("regions")
                topology = await call("topology")
                fits = await call("fit_report")
                mapping = await call("hybrid")
                if (regions["total"] != 3 or topology["closed"] or fits["rejected"] != 1
                        or mapping["parametric"] != 2 or mapping["preserved"] != 1):
                    raise RuntimeError(str(mapping))
                arm = next(p["id"] for p in mapping["parts"] if p["type"] == "lowpoly/extruded-profile")
                edit = {"nodeId": arm, "parameters": {"profileDepth": 0.025}}
                task = {"minSilhouetteIoU": 0.85, "steps": [{"geometry": {"edits": [edit]}}]}
                report = await call("task", json=json.dumps(task))
                contacts = await call("contacts")
                if not report["accepted"] or contacts["total"] != 2 or any(p["transversePairs"] for p in contacts["pairs"]):
                    raise RuntimeError(str(contacts))
                image = base64.b64decode((await call("review"))["imageBase64"], validate=True)
                (project / "lamp.png").write_bytes(image)
                (project / "lamp.json").write_text(json.dumps({"called": sorted(called), "mapping": mapping,
                    "task": task, "result": report, "contacts": contacts}, indent=2), encoding="utf-8")
                await check_batch(project, call, run["recipe"])
                if (project / "Assets/CeilingLamp_Lamp_01.fbx").is_file():
                    for tag, check in (("equipment", check_equipment), ("turntable", check_turntable)):
                        (project / f"{tag}.request").touch()
                        for _ in range(120):
                            if (project / f"{tag}.done").exists():
                                break
                            await asyncio.sleep(0.25)
                        else:
                            raise TimeoutError(f"Selection failed for {tag}")
                        await check(project, call)
                await check_visual_loop(project, call)
                await check_character(project, call, imported=False)
                if (project / "Assets/CharacterFixture.fbx").is_file():
                    (project / "character.request").touch()
                    for _ in range(120):
                        if (project / "character.done").exists():
                            break
                        await asyncio.sleep(0.25)
                    else:
                        raise TimeoutError("Character selection failed")
                    await check_character(project, call, imported=True)
                if set(names) != called:
                    raise RuntimeError(f"Tool coverage mismatch: {set(names) ^ called}")
                print("All native tools passed including scene reload, goal search and mixed FBX editing", flush=True)


async def check_character(project, call, imported):
    """Probe a generated character and an optional independently exported T-pose FBX."""
    async def character(action, **fields):
        return await call("agent", json=json.dumps(dict(mode="character", action=action, **fields)))

    label = "import" if imported else "character"
    if not imported:
        created = await character("create", options={"height": 1.76, "build": 1.0})
        if not created["applied"] or not (project / created["prefab"]).is_file():
            raise RuntimeError("Missing generated character prefab")
    source = await call("agent", json='{"mode":"analyze","review":true}')
    info = source["analysis"]
    if (source["mode"] != "character" or not info["skin"]["valid"] or not info["rig"]["valid"]
            or not info["rig"]["complete"] or source["asset"] != imported):
        raise RuntimeError(f"Character analysis failed: {info['rig']['risks']}")
    if info["skin"]["bindingsIncluded"] or any("bones" in row for row in info["skin"]["skins"]):
        raise RuntimeError("A compact query included repeated bind matrices")
    full = (await character("analyze", includeBindings=True))["analysis"]["skin"]
    if not full["bindingsIncluded"] or not full["valid"] or not any(
            row["bones"] and len(row["bones"][0]["bindPose"]) == 16 for row in full["skins"]):
        raise RuntimeError("Missing bind pose detail on request")
    print("Skin report bytes", label, len(json.dumps(info["skin"])), len(json.dumps(full)), flush=True)
    before = info["rig"]["measurements"]
    edits = [{"kind": "armLength", "factor": 1.06}, {"kind": "legLength", "factor": 1.08},
             {"kind": "pose", "bone": "LeftUpperArm", "euler": [0, 0, 42], "mirror": True},
             {"kind": "blendShape", "name": "Smile", "weight": 75}]
    preview = await character("preview", edits=edits, maxDisplacement=0.9)
    if preview["applied"] or preview["verification"]["movedVertices"] < 10:
        raise RuntimeError("Character preview must prove a visible deformation without committing it")
    if (await character("analyze"))["analysis"]["rig"]["measurements"] != before:
        raise RuntimeError("Character preview changed the source")
    result = await character("apply", ticket=preview["ticket"])
    edited = await character("analyze", review=True)
    current = edited["analysis"]
    after = current["rig"]["measurements"]
    if (not result["applied"] or result["after"]["rig"]["measurements"] != after
            or after != preview["after"]["rig"]["measurements"] or not current["skin"]["valid"]
            or abs(result["verification"]["maxDisplacement"] - preview["verification"]["maxDisplacement"]) > 1e-5):
        raise RuntimeError("Character apply differed from preview")
    for side in ("left", "right"):
        for field, factor in (("ArmLength", 1.06), ("LegLength", 1.08)):
            key = side + field
            if abs(before[key] * factor - after[key]) > 1e-4:
                raise RuntimeError(f"Incorrect limb length: {key}")
    if not any(shape["name"] == "Smile" and shape["weight"] == 75
               for skin in current["skin"]["skins"] for shape in skin["blendShapes"]):
        raise RuntimeError("Facial expression not preserved")
    for suffix, row in (("before", source), ("after", edited)):
        (project / f"{label}-{suffix}.png").write_bytes(base64.b64decode(row["review"]["imageBase64"], validate=True))
    if not imported:
        variant = await character("save")
        if created["prefab"] == variant["prefab"] or not (project / variant["prefab"]).is_file():
            raise RuntimeError("Missing separate character variant")
    print("Character", label, result["verification"], flush=True)


async def check_batch(project, call, recipe):
    """Replay a chair edit on mixed FBX selections and verify actual Editor state after each operation."""
    async def observe(phase):
        (project / f"{phase}.request").touch()
        for _ in range(120):
            if (project / f"{phase}.done").exists():
                return json.loads((project / f"{phase}.json").read_text(encoding="utf-8-sig"))
            await asyncio.sleep(0.25)
        raise TimeoutError(f"Missing Editor snapshot for {phase}")

    before = await observe("batch")
    request = {"mode": "batch", "recipe": recipe, "commit": True}

    async def replay(atomic):
        batch = await call("agent", json=json.dumps(dict(request, atomic=atomic)),
                           expected_error="Task rolled back" if atomic else None)
        rows = {item["source"]: item for item in batch["items"]}
        chair, lamp = rows["merged-chair"], rows["hybrid-lamp"]
        keep = not atomic
        if (len(batch["items"]) != 2 or batch["passed"] != 1 or batch["failed"] != 1 or batch["complete"]
                or batch["atomic"] != atomic or batch["committed"] != int(keep)
                or batch["accepted"] != keep or batch["applied"] != keep
                or not chair["accepted"] or not chair["validation"]["passed"] or chair["applied"] != keep
                or ("output" in chair) != keep or lamp["accepted"] or lamp["applied"] or "output" in lamp
                or "furniture.seat" not in lamp["reason"]
                or {str(item["instance"]) for item in rows.values()} != set(before["selection"])):
            raise RuntimeError(f"Unexpected per-asset decisions: {batch}")
        return chair

    await replay(atomic=True)
    if await observe("batch-rollback") != before:
        raise RuntimeError("Atomic rollback changed the scene, source assets or selection")

    chair = await replay(atomic=False)
    committed = await observe("batch-commit")
    output = committed["roots"].pop(str(chair["output"]))
    if committed != before:
        raise RuntimeError("Batch changed the selection, an input asset or an unrelated scene root")
    # In the merged fixture the widest two renderers are the seat and back. Check actual world sizes.
    sizes = sorted(output["sizes"], reverse=True)
    if (len(sizes) != 6 or abs(sizes[0][0] - 0.598) > 1e-5 or abs(sizes[1][0] - 0.5382) > 1e-5
            or abs(sizes[1][1] - 0.437) > 1e-5):
        raise RuntimeError(f"Batch chair dimensions disagree with the recipe: {sizes}")
    if await observe("batch-undo") != before:
        raise RuntimeError("One Unity Undo did not restore the pre-batch state")
    print("Batch: chair verified, lamp rejected, atomic rollback and single Undo verified", flush=True)


async def check_visual_loop(project, call):
    async def invoke(name, args):
        return await call(name.removeprefix("scenereplay_"), **args)

    async def signal(name):
        (project / (name + ".request")).touch()
        for _ in range(120):
            if (project / (name + ".done")).exists():
                return
            await asyncio.sleep(0.25)
        raise TimeoutError("Fixture not ready: " + name)

    sdk = SceneReplay(invoke)
    await signal("pair")
    ref = await sdk.capture()
    await signal("distort")
    before = await sdk.compare(ref)
    proposal = await sdk.preview_loop(ref, holdout="iso", scope="parts", maxRounds=2, maxTrials=2,
                                      passes=1, minIoU=1)
    if (not proposal["ready"] or proposal["acceptedRounds"] != 2 or proposal["holdout"]["after"]["iou"] != 1
            or (await sdk.compare(ref))["score"] != before["score"] or before["score"] >= 1):
        raise RuntimeError(f"Expected two verified preview rounds: {proposal.get('reason')}")
    edited = await sdk.apply(proposal)
    if edited["changed"] != 2 or (await sdk.compare(ref))["minIoU"] != 1:
        raise RuntimeError("Multi-round visual replay diverged")
    print("SDK multi-round holdout", before["minIoU"], "-> 1", flush=True)


async def check_turntable(project, call):
    """Round-trip a sampled multi-ring profile through a preview and native ticket."""
    async def invoke(name, args):
        return await call(name.removeprefix("scenereplay_"), **args)

    sdk = SceneReplay(invoke)
    semantic = await sdk.agent("semantics")
    if not semantic["asset"] or not semantic["parts"]:
        raise RuntimeError("FBX region scan failed")
    source = await sdk.agent("reconstruct", review=True)
    reference = await sdk.capture()
    audit = await sdk.agent("budget", action="audit")
    rows = [item async for item in sdk.inventory(limit=2)]
    if not rows or audit["metrics"]["triangles"] != sum(row["triangles"] for row in rows):
        raise RuntimeError("Inventory and rendering budget disagree")
    (part,) = [p for p in source["analysis"]["parts"] if p.get("binding") == "radialSamples"]
    if min(source["recoveryViews"]) < 0.999 or part["triangles"] / source["analysis"]["meshTriangles"] < 0.88:
        raise RuntimeError("Turntable reconstruction lost source coverage")

    async def profile():
        return (await call("geometry", json=json.dumps({"nodeId": part["id"]})))["geometry"]["profile"]

    before = await profile()
    factor = 0.86
    request = {"mode": "preview", "goal": {"kind": "latheRadius", "factor": factor},
               "review": True, "minSilhouetteIoU": 0.8}
    preview = await call("agent", json=json.dumps(request))
    if not preview["accepted"] or preview["applied"] or await profile() != before:
        raise RuntimeError(f"Turntable preview failed: {preview.get('attempts')}")
    result = await call("agent", json=json.dumps({"mode": "apply", "ticket": preview["ticket"]}))
    after = await profile()
    if (not result["applied"] or result["after"] != preview["after"] or len(before) != len(after)
            or len(before) < 3 or result["route"]["nodeId"] != part["id"]
            or abs(result["route"]["actual"] - part["radius"] * factor) > 1e-6):
        raise RuntimeError("Turntable edit did not reproduce the verified preview")
    for p, q in zip(before, after):
        if abs(q["x"] - p["x"] * factor) > 1e-6 or q["y"] != p["y"]:
            raise RuntimeError(f"Incorrect ring: {p} -> {q}")
    for label, data in (("before", source), ("after", result)):
        (project / f"turntable-{label}.png").write_bytes(base64.b64decode(data["review"]["imageBase64"], validate=True))
    print("Turntable", len(before), "rings", part["radius"], result["route"]["actual"], result["editViews"], flush=True)

    plan = await sdk.start_fit(reference, scope="geometry", minIoU=0.91, maxTrials=3, passes=6)
    for _ in range(3):
        if plan["done"]:
            break
        plan = await sdk.advance(plan["job"])
    if (not plan["ready"] or plan["selected"]["strategy"] != "geometry" or await profile() != after):
        raise RuntimeError(f"Visual planning failed: {plan.get('attempts')}")
    applied = await sdk.apply(plan)
    verified = await sdk.compare(reference)
    if (not applied["changed"] or await profile() == after or verified["minIoU"] < 0.91
            or abs(verified["score"] - plan["after"]["score"]) > 0.002 or verified["score"] <= plan["before"]["score"]):
        raise RuntimeError("SDK fit failed on the live FBX")
    print("SDK fit", len(rows), "nodes", plan["before"]["score"], "->", verified["score"], flush=True)


async def check_equipment(project, call):
    """Discover a radius from a selected industrial FBX, edit it and verify the live model."""
    inspected = await call("agent", json='{"mode":"analyze","review":true}')
    stats = inspected["analysis"]
    if (inspected["applied"] or stats["truncated"] or min(inspected["recoveryViews"]) < 0.999
            or stats["editableMeshTriangles"] / stats["meshTriangles"] < 0.87):
        raise RuntimeError(str(stats))
    shells = [part for part in stats["parts"] if part["type"] == "lowpoly/lathe-profile"
              and part["parameters"].get("openShell") == 1 and part["firstPoint"]["x"] > 0]
    goal = {"kind": "firstRadius", "factor": 0.99, "select": "largest"}
    result = await call("agent", json=json.dumps({"mode": "edit", "goal": goal,
                                                   "review": True, "minSilhouetteIoU": 0.98}))
    node = next(p for p in shells if p["id"] == result["route"]["nodeId"])
    if node["triangles"] != max(p["triangles"] for p in shells):
        raise RuntimeError("Agent did not select the largest shell")
    radius = node["firstPoint"]["x"]
    target = radius * 0.99
    print("Equipment", stats["editableMeshTriangles"], stats["meshTriangles"], result["route"], flush=True)
    if not result["accepted"] or not result["applied"]:
        raise RuntimeError(str(result.get("attempts", result.get("reason"))))
    readback = await call("geometry", json=json.dumps({"nodeId": node["id"]}))
    actual = readback["geometry"]["profile"][0]["x"]
    if abs(actual - target) > 1e-6 or abs(actual - radius) < 1e-6:
        raise RuntimeError(f"Radius mismatch: {radius} -> {actual}, expected {target}")
    for label, data in (("before", inspected), ("after", result)):
        (project / f"equipment-{label}.png").write_bytes(base64.b64decode(data["review"]["imageBase64"], validate=True))
    print("Equipment radius", radius, actual, result["editViews"], flush=True)


def main():
    parser = argparse.ArgumentParser()
    for flag in ("editor", "project", "provider", "server"):
        parser.add_argument("--" + flag, type=Path, required=True)
    parser.add_argument("--character-fbx", type=Path, help="Optional meter-scale 17-bone T-pose fixture with a unique Smile 0-100 morph")
    parser.add_argument("--equipment", action="store_true", help="Also edit the local Unity ceiling lamp and turntable samples")
    args = parser.parse_args()
    if args.equipment:
        from benchmark_fbx import INDUSTRIAL
        packages = args.editor.resolve().parent / "Data/Resources/PackageManager/BuiltInPackages"
        samples = [packages / next(path for path in INDUSTRIAL if path.endswith("/" + name))
                   for name in ("CeilingLamp_Lamp_01.fbx", "platform_Turntable.fbx")]
        for source in samples:
            if not source.is_file():
                parser.error(f"Missing Unity sample: {source}")
    project = args.project.resolve()
    project.mkdir(parents=True, exist_ok=False)
    prepare(project)
    if args.character_fbx:
        if args.character_fbx.suffix.lower() != ".fbx" or not args.character_fbx.is_file():
            parser.error("Expected an existing FBX character fixture")
        shutil.copy2(args.character_fbx, project / "Assets/CharacterFixture.fbx")
    if args.equipment:
        for source in samples:
            shutil.copy2(source, project / "Assets")
    shutil.copy2(ROOT / "Samples/agent/merged-chair.fbx", project / "Assets")
    shutil.copy2(ROOT / "Samples/agent/hybrid-lamp.fbx", project / "Assets")
    shutil.copytree(ROOT / "Assets/Editor", project / "Assets/Editor")
    (project / "Assets/Editor/SmokeBridge.cs").write_text(BOOT, encoding="utf-8")
    manifest = project / "Packages/manifest.json"
    doc = json.loads(manifest.read_text())
    doc["dependencies"]["com.coplaydev.unity-mcp"] = "file:" + args.provider.resolve().as_posix()
    manifest.write_text(json.dumps(doc), encoding="utf-8")
    status_dir = project / "status"
    status_dir.mkdir()
    env = dict(os.environ, UNITY_MCP_STATUS_DIR=str(status_dir), UNITY_MCP_TELEMETRY_ENABLED="false",
               UNITY_MCP_LOG_DIR=str(project / "logs"), UNITY_MCP_ALLOW_BATCH="1",
               UNITY_MCP_DEFAULT_INSTANCE=project.name)
    process = subprocess.Popen([str(args.editor.resolve()), "-batchmode", "-nographics", "-projectPath", str(project),
                                "-executeMethod", "SmokeBridge.Start", "-logFile", str(project / "unity.log")], env=env)
    try:
        for _ in range(240):
            if process.poll() is not None:
                raise RuntimeError("Editor stopped. See " + str(project / "unity.log"))
            if (project / "ready.txt").exists() and list(status_dir.glob("unity-mcp-status-*.json")):
                break
            time.sleep(1)
        else:
            raise TimeoutError("No isolated provider status")
        # Coplay 10.1 writes its port registry beside the default status folder.
        status = next(status_dir.glob("unity-mcp-status-*.json"))
        registry = Path.home() / ".unity-mcp" / status.name.replace("-status-", "-port-")
        if registry.is_file():
            shutil.copy2(registry, status_dir)
        asyncio.run(asyncio.wait_for(exercise(project, env, args.server.resolve()), timeout=120))
    finally:
        (project / "stop.txt").touch()
        try:
            process.wait(timeout=30)
        except subprocess.TimeoutExpired:
            process.terminate()
            process.wait(timeout=30)


if __name__ == "__main__":
    main()
