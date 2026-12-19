## 从单网格台灯 FBX 恢复混合模型

仓库样例 `Samples/agent/hybrid-lamp.fbx` 是为自动测试制作的静态模型，包含多层旋转底座、L 形支架和带波浪边的开口灯罩。所有面都在同一个网格内。测试通过 Unity 自带 FBX 导入器执行。

在仓库根目录连接 Unity 编辑器，打开普通场景并进入编辑模式。使用新的输出文件名。

```powershell
python tools/scenereplay.py scene-import-fbx Samples/agent/hybrid-lamp.fbx
python tools/scenereplay.py scene-topology -o topology.json
python tools/scenereplay.py scene-hybrid -o lamp-map.json
```

重建生成独立副本，原模型仍在场景中，检查时可暂时隐藏原模型。映射文件的 `parts` 数组记录每个区域的处理结果。

- `mode=parametric` 表示可编辑部件。找到 `lowpoly/extruded-profile` 的 ID，修改下方示例的 nodeId。
- `mode=original` 表示保留源几何。对应目标在 `target` 或该条记录的 `id` 中。保留部分使用原始顶点缓冲和对应的三角索引，可能含有未使用的顶点。区域编号依赖源三角面顺序，重新导入后请重新读取映射。
- 若选中层级含有蒙皮渲染器，当前流程会拒绝处理。骨骼、动画、脚本和完整的渲染器设置均不属于当前静态模型重建范围。

将以下任务保存为 `lamp-task.json`。它把支架的拉伸深度改为 0.025 个局部单位，单位比例为 1 时对应 2.5 厘米。

```json
{"minSilhouetteIoU":0.85,"steps":[{"geometry":{"edits":[{"nodeId":"m0.r0","parameters":{"profileDepth":0.025}}]}}]}
```

```powershell
python tools/scenereplay.py scene-task lamp-task.json -o lamp-result.json
python tools/scenereplay.py scene-review lamp.png
python tools/scenereplay.py scene-persist
python tools/scenereplay.py scene-export lamp.glb
```

任务中的 minSilhouetteIoU 要求等距、正面、顶部和右侧四幅轮廓的交并比都不低于 0.85。任务通过后，请在 Unity 保存场景，以便下次继续编辑。自动验收依据可见性、支撑和包围盒等指标，不能替代人工检查。若结果中出现重叠警告，可用 `scene-contacts` 补充检查三角面接触。GLB 用于交付几何，后续参数编辑依赖 Unity 工程和绑定信息。

本样例的包围盒检查会报告灯罩与支架重叠、灯罩下方有间隙。灯罩从上方悬挂，轴对齐包围盒无法描述这种装配关系。请结合 `lamp-contacts.json` 阅读结果。contactPairs 统计接触的三角面组合，transversePairs 还要求双方都跨越对方平面，且两条截线的重叠长度大于容差。仅端点相触不计为穿插。

执行 `python tools/test_unity.py --editor "<Unity.exe 路径>" --agent-smoke` 可在临时项目中验证导入、任务执行、持久化、重启和导出。
