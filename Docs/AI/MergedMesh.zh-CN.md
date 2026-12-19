## 从合并 FBX 到可编辑的参数模型

本仓库的 `Samples/agent/merged-chair.fbx` 只有一个静态网格，内部由六个封闭体组成。以下命令在仓库根目录运行，需要连接当前 Unity 编辑器并在普通场景的编辑模式操作。

```powershell
python tools/scenereplay.py scene-import-fbx Samples/agent/merged-chair.fbx
python tools/scenereplay.py scene-regions -o regions.json
python tools/scenereplay.py scene-plan "把靠背加宽5%"
```

核对结果中的 `edit` 和 `evidence`。确认目标后，把下一条命令中的 TICKET 替换为返回的票据。不要在应用前切换选择或发起其他预览。

```powershell
python tools/scenereplay.py scene-apply TICKET
python tools/scenereplay.py scene-persist
python tools/scenereplay.py scene-fit-report -o fit.json
python tools/scenereplay.py scene-reconstruct -o chair.json
python tools/scenereplay.py scene-create chair.json
python tools/scenereplay.py scene-review chair.png
python tools/scenereplay.py scene-export chair.glb
```

- `scene-persist` 会新建网格资产，场景需要另行保存。重建使用网格局部坐标，创建的新模型与原实例可能重叠。检查时请选中目标根节点。
- `scene-fit-report` 按部件列出原始网格的拟合残差。若部分几何体无法拟合，保留原网格，通过 `scene-surfaces` 和 `scene-vertices` 进行局部修改。
- 该工作流适合结构清晰的静态硬表面模型。连续曲面、骨骼蒙皮、贴图、导入器变换和完整建模历史均超出当前参数重建范围。
- 自动验收命令为 `python tools/test_unity.py --editor "<Unity.exe 路径>" --agent-smoke`。它会在独立工程中导入样例、编辑并保存，重启后比较网格与质量基线，再重建并验证 GLB。
