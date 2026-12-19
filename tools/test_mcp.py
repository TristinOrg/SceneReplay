"""Real Coplay stdio integration smoke in a fresh Unity project. Run with the provider's Python environment."""
import argparse
import asyncio
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

from test_unity import ROOT, prepare

BOOT = """
using System.IO;
using UnityEditor;
using SceneReplay;
using SceneReplay.Unity;
using SceneReplay.Unity.Editor;
using MCPForUnity.Editor.Services.Transport.Transports;

public static class SmokeBridge
{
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
                    if len(names) >= 12:
                        break
                    await asyncio.sleep(1)
                print("Native tools", names, flush=True)
                if len(names) < 12:
                    raise RuntimeError("Missing native tools")

                async def call(name, **args):
                    result = await client.call_tool("scenereplay_" + name, args)
                    data = result.structuredContent or json.loads(result.content[0].text)
                    if result.isError:
                        raise RuntimeError(str(result.content))
                    if "result" in data:
                        data = data["result"]
                    if data.get("success") is False:
                        raise RuntimeError(str(data))
                    return data.get("data", data)

                status = await call("status")
                print("Status", status, flush=True)
                if Path(status["project"]).resolve() != (project / "Assets").resolve():
                    raise RuntimeError("Wrong instance")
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
                print("MCP graph propagation passed", flush=True)


def main():
    parser = argparse.ArgumentParser()
    for flag in ("editor", "project", "provider", "server"):
        parser.add_argument("--" + flag, type=Path, required=True)
    args = parser.parse_args()
    project = args.project.resolve()
    project.mkdir(parents=True, exist_ok=False)
    prepare(project)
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
