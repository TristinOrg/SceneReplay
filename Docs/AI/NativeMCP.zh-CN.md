# SceneReplay 原生 MCP 建模工具

本仓库的 Unity 工程在 `Assets/Editor/SceneReplayNativeTools.cs` 注册项目级工具，使用清单锁定的 Coplay Unity MCP 10.1.0。只安装 SceneReplay 的 UPM 包不会自动安装这层集成。工具直接调用 Unity 编辑器内的 C# 实现，无须通过命令行生成 request.json。

## 调用流程

连接 Coplay 后重新获取工具列表。先调用 `scenereplay_status` 核对工程目录和选中对象，多开编辑器时必须确认目标实例。下面的名称均省略 `scenereplay_` 前缀。

| 工具 | 行为 |
| --- | --- |
| status、context | 读取工程、当前选择和紧凑上下文 |
| agent | 分析与编辑静态模型或蒙皮人物，也可创建 Humanoid 人物 |
| bind | 将普通场景对象绑定到可编辑 ID |
| regions、fit_report | 分析单个静态网格，查看重建候选、误差和保留理由 |
| hybrid | 创建并选中混合副本，保留无法拟合的部件 |
| geometry | 传入 nodeId 查询几何，或传入 edits 预览修改 |
| infer | 从同级重复几何和面接触推断依赖，返回 graph、assembly 和证据，默认不安装 |
| plan | 只读解析 instruction，列出操作、混合副本和验收策略。执行时校验目标与可行性 |
| model | instruction 传入「把椅子加宽20%，保持腿部比例」或「tabletop deeper 10%」，成功后直接应用，支持一次撤销 |
| compare | json 传入 candidates 数组，每项为一组几何编辑。以四视图最低和平均轮廓重叠率择优，仅暂存预览 |
| graph、graph_read | 预览安装参数关系，或读取当前依赖图 |
| apply | 消费单次票据，写入对应预览 |
| topology、contacts | 检查边界和拓扑，识别三角面接触 |
| review | 直接返回四视图 PNG 的 Base64 数据和各视角像素覆盖量 |
| optimize | 传入 goals 连续参数目标，自动尝试、检查轮廓并在失败时减小步长 |
| score | 读取质量分数、隐藏部件和放置问题 |
| task | 自动应用多步任务并验收，失败回滚。MCP 不接受 PNG 路径 |

## 静态模型的分析、试改与验收（P18–P41）

先用 `python tools/scenereplay_doctor.py --require-mcp` 检查当前仓库的依赖、锁文件与桥接脚本。它不会启动 Unity。下文每个 JSON 对象单独序列化后传给 `scenereplay_agent` 的 `json` 字符串参数。请换成当前选择的 ID、尺寸和参考图。

**先预览，再提交。** 下列静态编辑请求返回 `ticket` 时，保持原选择，用 `scenereplay_apply` 传入 `{"ticket":"返回的票据"}`。票据单次有效。新预览可能清除旧票据，源对象或材质变动后应重新预览。应用后可用 Unity Undo 撤销。`character` 和 `agent/preview` 各有独立应用入口。

### 从未知 FBX 选到可编辑部件

1. 选中 Project 中的静态 FBX 或场景根对象，发送 `{"mode":"semantics","offset":0,"maxParts":32}`。按 `truncated` 翻页，或用 `focus` 缩小范围。结果按连通区域列出 `parts`，位置和尺寸均在根对象局部空间。检查 `candidates` 的角色、置信度和证据，以及 `ambiguous`、`skipped`。角色是推断结果，有歧义时用 ID 选取。
2. 对 `route=parametric` 的部件，可用 `{"mode":"reconstruct"}` 创建混合副本，再用 `scenereplay_geometry` 查询部件，例如 `{"nodeId":"m0.r0"}`。旋转轮廓、斜椭圆截面弯管及带内部端盖采样的截面笼可保留源三角形和 UV。改参时保持控制点与拓扑对应。用试改和回读确认可编辑范围，`candidateTriangles` 只统计候选。
3. 对 `route=original`，先读 `reason` 与 `rejections`。在原场景对象上使用返回的 `focus` 和 `region`。在混合副本上用 `residualId`（如 `m0.raw`）定位保留网格，重新扫描确认区域编号。Project 资产需先实例化才能做以下局部操作。

### 网格、笔刷和材质

以下四种模式适用于普通场景静态网格或混合副本保留的原始网格。选中层级内只有一个 MeshFilter 时可省略 `focus`。单网格上限为 60 万顶点、20 万三角面、256 个槽。蒙皮、含 BlendShape 或已绑定参数曲面的网格需改用相应的专用入口。

| 目的 | 单次请求 |
| --- | --- |
| 平移一个连通区域 | `{"mode":"mesh","focus":"unity:123","steps":[{"kind":"translate","region":"r0","value":[0,0.02,0]}]}` |
| 固定边界并沿表面鼓起 | `{"mode":"sculpt","brushes":[{"kind":"inflate","center":[0,0,0],"radius":0.15,"strength":0.1,"pinBoundary":true}]}` |
| 去重、修正绕序并尝试保留八成三角面 | `{"mode":"cleanup","repair":true,"ratio":0.8,"maxError":0.001}` |
| 修改槽 0 的颜色与 UV | `{"mode":"style","slot":0,"color":"#168B92","uv":{"channel":0,"rotation":90}}` |

- `mesh` 和 `sculpt` 每次支持 1–16 步，坐标和距离按网格局部空间计算。`mesh` 的每步选区从 `region`、`vertices` 或 `box` 中任选一种，省略时作用于整个网格。`rotate` 使用欧拉角度数，`scale` 使用各轴倍率，可指定 `pivot`。正的 `radius` 让影响沿连通表面衰减。笔刷还可用 `grab` 配 `delta`、`flatten` 配 `normal` 或 `smooth`。
- 减面保护边界、接缝和锐边。核对 `changes` 中的 `afterTriangles`、`maxPlaneError` 和 `nonManifoldEdges`。目标比例可能无法达到，保留原顶点编号也可能不减少顶点内存。
- `style` 复制材质后修改。可追加 `"texture":{"fromSlot":1,"tiling":[2,2]}` 复用已有二维贴图。跨槽共享顶点时拒绝仅改一个槽的 UV，已烘焙光照贴图的 UV 也受保护。

### 自由形变和局部曲面重建

这些工具适用于场景中的静态网格及混合副本的保留部分。用 `scenereplay_agent` 传入单个请求，预览成功后使用 `scenereplay_apply`。所有位置和位移都在网格局部空间内。以下数字仅作示例，实际应先读取当前控制点。

| 用途 | 请求 |
| --- | --- |
| 读取 3 × 3 × 3 自由形变控制格 | `{"mode":"lattice","action":"inspect","grid":[3,3,3]}` |
| 抬高并侧移顶部中央控制点 | `{"mode":"lattice","action":"preview","grid":[3,3,3],"controls":[{"at":[0.5,1,0.5],"delta":[0.02,0.05,0]}],"maxDisplacement":0.06}` |
| 自主寻找可重建的曲面片 | `{"mode":"patch","action":"discover","region":"r0"}` |
| 手动选择切平面和采样范围 | `{"mode":"patch","action":"inspect","seed":[0,0,0],"normal":[0,0,1],"radius":0.4,"tolerance":0.002}` |
| 检查带端部特征的直段 | `{"mode":"span","action":"inspect","axis":"auto"}` |
| 固定已有直段的低端，再加长 20% | `{"mode":"span","action":"preview","axis":"x","interval":[0,8],"anchor":"low","factor":1.2}` |
| 独立的等截面中段，沿指定轴固定高端 | `{"mode":"span","action":"preview","axis":"z","full":true,"anchor":"high","factor":1.2}` |
| 拉长沿 Z 轴识别的直段 | `{"mode":"span","action":"preview","axis":"z","factor":1.1,"maxDisplacement":0.05}` |

- `lattice` 每轴支持 2–5 个节点，`at` 是归一化格点索引。可用 `box`、`region` 和 `feather` 限定局部范围。预览检查体积雅可比采样和所有三角面方向，仍需检查相距较远的表面是否相交。
- `patch` 从边相连的面中提取局部高度场，绕过材料边界和折角。先试二次 Bézier 曲面，必要时比较三次曲面。默认最大残差为该面片较长投影边的 2%。`discover` 测试最多 144 组种子和半径，优先选择满足误差且内部采样数较多的面片。局部曲面保留边界，无法表达同一投影下的多层结构。调整控制点保留原始细节，显式设置 `refit` 为 0 到 1 可在内部按比例消除拟合残差。
- `span` 需要至少两条分离的纵向边及已连接的端部结构。每个跨越直段的三角面都要有纵向边。倍率 0.5–2 作用于两个截面之间的长度，两侧零件分别刚性平移。原始网格中的零面积三角面仍会阻止直接编辑，混合重建时将其单独保留。读取 `span.measuredLength` 核对结果。

以下示例从已连接的 Python SDK 会话获取曲面控制点并生成预览。修改前检查 `patch.controls`、`maxError` 和 `pinned`。

```python
async def preview_patch(sdk, focus):
    result = await sdk.agent("patch", action="discover", focus=focus)
    if not result["available"]:
        return result
    args = dict(result["patch"]["recipe"], action="preview")
    args["controls"] = [{"at": [1, 1], "offset": 0.002}]
    return await sdk.agent("patch", **args)
```

在编辑器示例 `Rock_A_01.fbx` 的最高细节层上，`discover` 测试 144 组候选，其中 29 组满足默认阈值。选中的三次面片覆盖 69 个三角面、47 个采样点，固定其中 23 个边界点。最大残差 0.003601，局部阈值 0.003999。控制点修改、三角形索引回读和撤销通过。不同候选可能重叠，不代表整块岩石的可重建比例。

直段使用网格局部坐标。先用 inspect 读取候选，interval 必须来自当前网格的 low 和 high。左右固定由 anchor 指定，有多个候选时需要明确区间。使用 focus 指定网格，follow 指向需随活动端一起平移的接触子树。预览、提交时都核对所选根内可见静态网格的接触面，范围不含场景其他根和运动路径。独立中段的 full 模式仅适用于两端截面一致、没有中间层的直段，须显式给轴。使用 `scenereplay_apply` 应用票据。

### 多轮视觉纠错与留出视角

`visualLoop` 在每次实测后重新定位误差，可针对多个部件依次执行不同修正。只支持静态层级、已标定的目标掩膜及可用的变换或参数控制。传入 `reference` 的格式与 `vision` 相同。若提供 `holdout`，该视角完全退出搜索，在最终验收和应用时才参与评分。搜索仍需至少两个正交视角。

已绑定模型还可传入 `checks`。例如 `[{"role":"furniture.back","axis":"y","length":0.45},{"role":"furniture.seat","preserve":true}]`。每轮在实际场景核对尺寸与保护区，保留达到几何条件的最佳连续步骤。独立视角只做验收，不用于选择步骤。通过后实改必须复现同一组测量值。失败或耗尽搜索预算时不发票据，查看 `residual` 里的最大视角误差、重合度缺口和未通过的约束数。

```python
async def preview_assembly(sdk, reference):
    return await sdk.preview_loop(reference, scope="parts", holdout="iso",
                                  maxRounds=3, maxTrials=3, passes=3, minIoU=0.95)
```

`maxRounds`、`maxTrials` 和 `passes` 各为 1–6，三者乘积不得超过 96。逐轮检查 `rounds`，并查看 `acceptedRounds`、`stop`、`budgetExhausted`。训练视角的 `metMinimum` 和独立视角的 `holdout.passed` 是两个条件。只有 `ready=true` 且有票据才可调用 `await sdk.apply(plan)`。留出视角不得退化，全部视角都须达到指定最低 IoU。

两件 `SamplesFloorSpotlight` 实例分别缩小和放大局部 X 轴后，经过两轮修正，最差视角 IoU 从 0.752991 升至 0.885280，最终达到 1。此例的参考图从扰动前的同一模型获取。独立的 MCP 测试另用两件方体，留出等轴视角验收。

预览使用 Unity Undo 临时应用修改，复测后恢复原选择内容，可能触发编辑器回调并影响已有的重做记录。批准时按已验证的顺序重放整组修改，任一步复测不一致会回滚。成功后一次 Undo 即可撤销整组。

### 多视图评估和自动纠错

在目标外形上调用 `{"mode":"vision","action":"capture"}`，保留返回的整个 `reference`。切回待修模型，保持同一世界坐标标定。也可提供外部正交轮廓，`center` 是世界中心，`span` 是正方形视野的世界边长。至少给出 `front`、`top`、`right` 中的两张，另可加 `iso`。每张须为留有背景边距的 64–1024 像素正方形 PNG，传 Base64 字符串。可用 `foreground` 指定 `white`、`dark` 或 `alpha`。默认 `auto` 优先使用透明背景，否则按浅色前景处理。比较分辨率为 160 × 160。原生 MCP 的整条 JSON 字符串最多 500,000 个 UTF-16 代码单元。

以下示例中的 `reference` 均需替换为完整标定对象。用 `compare` 检查 `constraints`、各视角的 `missingPixels`、`extraPixels`、`minIoU` 和差异图 `review.diffBase64`。相同轮廓仍可能对应不同的内部几何或材质。

```json
{"mode":"vision","action":"compare","reference":{"center":[0,1,0],"span":4,"views":{"front":"正面PNG的Base64","right":"右侧PNG的Base64"}},"review":true}
```

已知部件时把 `action` 改成 `correct`，添加 `focus` 与 `strategy`（`geometry`、`transform` 或 `auto`）。指定几何参数可传 `"coordinates":["/parameters/topWidth"]`，最多四条标量路径。需要自动定位时使用下方请求。它按轮廓差异排序，逐项从原状态试改，再复测最佳方案。

```json
{"mode":"autoFit","action":"run","scope":"auto","maxTrials":5,"passes":4,"minIoU":0.85,"reference":{"center":[0,1,0],"span":4,"views":{"front":"正面PNG的Base64","right":"右侧PNG的Base64"}},"review":true}
```

`scope` 也可限定为 `parts` 或 `geometry`。分步执行时把 `run` 改为 `start`，若 `done=false`，发送 `{"mode":"autoFit","action":"step","job":"返回的任务ID"}`。可用 `finish` 提前评选或 `cancel` 取消。选择或场景变化后重新开始。查看 `attempts` 与 `before`、`after`，仅在 `ready=true` 且收到票据后提交。纠错要求综合得分改善、每个参考视图都不退化、无新增隐藏部件或裁切，提交复测失败会回滚。

### 场景、装配与预算

在已保存且无未保存修改的场景中，用 inventory 的静态网格 ID 请求 `{"mode":"scene","action":"bookmark","nodeId":"unity:123"}`。调用方保存返回的 bookmark 对象。下次选中同一场景根，把书签原样传给 `mode=scene, action=resolve, bookmark=…`。只有 resolved 为 true 才使用返回的当前 nodeId 重新预览。若对象删除、根不符、网格内容或相对位置变化，返回原因与最多八个候选。书签没有写入权限，也不能续用旧票据。

| 目的 | 单次请求 |
| --- | --- |
| 分页读取层级 | `{"mode":"scene","action":"inventory","kind":"static","limit":50}` |
| 固定首件并按世界包围盒间隔排列 | `{"mode":"scene","action":"layout","ids":["unity:123","unity:456"],"axis":"x","gap":0.1,"maxDistance":5}` |
| 把部件的插头对准插座 | `{"mode":"assemble","links":[{"moving":"unity:123","plug":"unity:124","socket":"unity:456","gap":0.01,"twist":30}],"maxDistance":5}` |
| 检查场景预算 | `{"mode":"budget","action":"audit","maxTriangles":100000,"maxDraws":80,"maxUniqueBytes":16777216}` |
| 预览共享相同静态网格 | `{"mode":"budget","action":"deduplicate"}` |

- `inventory` 最多遍历 5 万个 Transform，每页最多 200 行。下一页沿用相同筛选与 `revision`，把 `next` 填入 `offset`。查找空插座节点时移除 `kind` 筛选。实例 ID 只在当前会话有效。
- 布局要求 2–128 个互不嵌套的独立静态目标。装配按先后顺序执行最多 64 个连接，`plug` 属于 `moving`，间距沿插座前向，扭角以度计。移动受 `maxDistance` 限制，仍需单独检查碰撞。
- 预算的 `draws` 是剔除、LOD、批处理和着色器多遍处理前的估算值。`uniqueBytes` 只统计范围内的独立顶点和索引缓冲。查看 `passed`、`failures` 和 `potentialBytes`。只有来源兼容、材质一致且缓冲逐字节相同的合格网格才会共享，应用后再审计一次。

在已绑定的静态模型上，可以用 [scene-annotate](LiveModelEditing.md) 给部件、插头和插座指定唯一角色。以下请求先预览，再通过 `scenereplay_apply` 提交。

```json
{"mode":"assemble","links":[{"moving":{"role":"drive.body"},"plug":{"role":"drive.plug"},"socket":{"role":"unit.mount"}}]}
```

显式角色均唯一时，响应中的 `recipe` 是完整的 assemble 请求。换到另一套标注好的装配体后，将它直接传入 agent 重新预览。它不含旧节点 ID，也不属于 batch 用的编辑配方。缺少或重名的角色会阻止预览。

### 接入其他 AI 客户端

仓库中的 [Python SDK](../../tools/scenereplay_sdk.py) 不依赖特定 MCP 客户端。传入异步调用函数 `call(tool_name, arguments)`，返回 MCP CallToolResult 或解析后的 JSON。下例在同一已连接的会话里运行，`reference` 可用 `await sdk.capture()` 预先从目标模型采集。

```python
from tools.scenereplay_sdk import SceneReplay

async def fit(sdk, reference):
    plan = await sdk.start_fit(reference, scope="geometry", passes=4, minIoU=0.90)
    while not plan["done"]:
        plan = await sdk.advance(plan["job"])
    return plan
```

用 `sdk = SceneReplay(client.call_tool)` 初始化客户端，调用 `plan = await fit(sdk, reference)`。检查 `plan["ready"]` 与各视图后，调用 `await sdk.apply(plan)`。分步搜索最多试 12 个候选、每个最多 8 轮。编辑器一次只保存一项搜索，切换对象、脚本重载或开启新搜索后应重新开始。请求超时后先读回场景，SDK 不自动重发写入。用 `async for row in sdk.inventory(kind="static")` 遍历静态部件时，版本变化会中止遍历。

### 可选的 Meshy 接入

`python tools/scenereplay_meshy.py --views front.png side.png` 使用 [Meshy 多图接口](https://docs.meshy.ai/en/api/v2/multi-image-to-3d)，默认只在本地检查 1–4 张 PNG 或 JPEG，正面放第一张，每张最多 20 MiB。确认有权上传并接受服务商计费后，设置环境变量 `MESHY_API_KEY`，显式追加 `--submit --out model.fbx` 才会提交新任务并下载结果。目标文件须不存在。已有任务用 `--task <任务ID> --out model.fbx` 续查，避免重复提交。

## 人物建模与蒙皮编辑

用 `scenereplay_agent` 的 `json` 字符串，或把同一份请求交给命令行 `scene-agent`。选择已有角色时，选中场景角色的根对象、Project 中的模型或 Prefab 资源。`{"mode":"analyze"}` 会将含 SkinnedMeshRenderer 的选择送入人物分析。仅有骨骼的对象可显式指定 `{"mode":"character","action":"analyze"}`。

### 从零创建

无需预选对象。先调用下面的请求查看试生成结果。将 `design` 改为 `create` 才会创建模型资源并选中场景实例。

```json
{"mode":"character","action":"design","options":{"height":1.76,"build":1.0,"jacketColor":"#168B92","accentColor":"#F5B14A"},"review":true}
```

内置角色为原创着装信使，采用 T 姿态、17 个 Humanoid 关节和 16 个蒙皮分区，含 Avatar、材质、权重、微笑与眨眼。身高 `height` 范围为 1.4–2.2 米，体型系数 `build` 范围为 0.75–1.4。配色字段有 `jacketColor`、`trouserColor`、`accentColor`、`skinColor` 和 `hairColor`，使用 `#RRGGBB`。

### 编辑现有人物

1. 先查看 `analysis.rig` 的 `bones`、`missing`、`ambiguous`、`risks` 和 `measurements`。优先使用有效 Humanoid Avatar，其次按常见骨名匹配。完整性 `complete` 按 Unity 必需骨骼判断。`valid` 表示已识别的骨骼没有歧义或结构冲突。局部骨架只能编辑已有的完整关节链。
2. 查看 `analysis.skin.skins` 中的绑定矩阵数量、每顶点权重统计、`issues` 和 `blendShapes`。默认会校验全部绑定。需要逐骨矩阵时用 `{"mode":"character","action":"analyze","includeBindings":true}`。按实际通道名称操作。多处同名时在编辑项中填 `renderer` 相对路径或唯一名称。导入模型的分析实例会销毁，不能跨请求复用其 Unity 实例 ID。
3. 用一条预览组合多项编辑。以下示例适用于内置信使，其他角色需按骨轴和现有表情调整。

```json
{
  "mode": "character",
  "action": "preview",
  "edits": [
    {"kind":"armLength","factor":1.06},
    {"kind":"legLength","factor":1.08},
    {"kind":"pose","bone":"LeftUpperArm","euler":[0,0,42],"mirror":true},
    {"kind":"blendShape","name":"Smile","weight":75}
  ],
  "maxDisplacement": 0.9,
  "review": true
}
```

4. 检查 `changes`、`after`、`review` 和 `verification`。`movedVertices` 和 `maxDisplacement` 使用当前姿势的烘焙网格，单位为世界空间 Unity 单位。可选的位移上限不适用于纯骨架。出现无实际变形、非有限坐标、三角形塌陷或超限时撤销整组操作。预览不保留修改。
5. 用 `{"mode":"character","action":"apply","ticket":"返回的票据"}` 应用一次。更改骨骼、权重、表情或源资源后要重新预览。也可用 `edit` 直接提交一组编辑。场景对象原地修改，选中 FBX 或 Prefab 资源时创建场景实例，保留源文件。Unity Undo 可以一次撤销整组编辑。
6. 通过 `{"mode":"character","action":"save"}` 将已选实例另存为新的 Prefab 或变体。创建和另存返回 `prefab` 路径，资产保存在新建的 `Assets/SceneReplayCharacter*` 文件夹。场景 Undo 不会移除已保存的资产。另存要求所用网格、材质和 Avatar 已持久化。

一次最多 32 项。比例目标另有 `shoulderWidth`、`torsoLength`，系数为 0.5–2。腿长调整会补偿髋关节位置以保持脚踝位置。`pose` 是局部欧拉角增量，各轴范围为 ±180°，镜像按人物根节点的左右平面计算。`blendShape` 接受 0–100 范围内且不超过通道最大帧的权重。

工具只检查当前编辑姿势。运行时 Animator 可能覆盖姿势或关节位移。工具不会为无骨骼网格自动绑骨，不保证服装在所有动作中都无穿插，也不生成动画片段。使用 `review` 时受四视图 20 万三角形预算限制。跨会话验收使用原生 Prefab，现有静态 GLB 导出不用于保存蒙皮人物。

人物预览的 `edits` 还支持 `{"kind":"headRatio","heads":3.5}` 和 `{"kind":"wardrobe","name":"Width","weight":30}`。前者要求直立蒙皮角色有独立头骨，目标为 3–10 头身，须放在最后一步。后者同步 2–64 个已有同名 BlendShape，权重必须在各自的有效范围内，不会自动创建衣物形变通道。

## 直接从 FBX 开始

在 Project 窗口选中 FBX，或在场景中选中静态模型根对象。调用 `scenereplay_agent` 时，取下列一行作为 `json` 参数的字符串内容。命令行对应 `scene-agent`。

```json
{"mode":"analyze","review":true}
```

分析会临时重建、读取结果、撤销并恢复选择。已有参数模型直接读取。检查 `accepted`，重建的四视图最低轮廓 IoU 小于 0.93 时会拒绝结果。临时编辑使用 Unity Undo，可能清空已有的重做记录。启用 `review` 时，`review.imageBase64` 为四视图 PNG。

- `analysis.parts` 最多列出 128 个部件，`truncated` 标明是否截断。全量统计可用 `editableMeshTriangles / meshTriangles` 查看当前输出网格的参数化占比。
- 先查部件的 `id`、`role` 和 `type`。旋转体的 `firstPoint.x` 为首个轮廓点半径，`exampleCoordinate` 给出参数路径。保留的原始几何标为 `original`。
- `proposedLinks` 和 `linkExamples` 用于审阅建议。重复参数的推断会检查跨父节点的轴向、几何定义和角色。推断失败时查看 `inferenceUnavailable`。

只要混合副本时使用 `{"mode":"reconstruct"}`。若目标已明确，可直接在选中的原始 FBX 上调用以下操作，保留源文件。

```json
{"mode":"edit","instruction":"把椅子加宽15%，把靠背宽度设为椅面的90%，再把靠背加高15%","minSilhouetteIoU":0.5,"review":true}
```

`edit` 对每个可用的锚点和间距策略分别试算、撤销，检查质量与轮廓，再执行得分最高的合格方案。最低视图 IoU、平均 IoU、归一化质量分分别占 45%、45%、10%。装配位移超限时可尝试分步调整。检查 `attempts` 中的拒绝原因和 `selected`。仅当 `accepted` 与 `applied` 同为真时才把编辑视为完成。成功后用 `after.parts` 或 geometry 回读，可一次撤销。已有参数模型直接在场景上修改。命令行也可用 `scene-search` 单独调用方案搜索。

## 试改、回读与撤销

使用 `mode=preview` 或 `mode=apply` 时，可分别传入顶层布尔参数 `compact: true`。精简响应保留变化项、验收结果、失败诊断和请求的截图，省略全量 analysis 与 after。需要完整清单时使用默认响应。此选项不进入配方，不会续期票据。

对选中的合并椅子 FBX，先向 `scenereplay_agent` 发送一条完整预览。下面均为参数 `json` 的字符串内容。

```json
{"mode":"preview","instruction":"把椅子加宽15%，把靠背宽度设为椅面的90%，再把靠背加高15%","checks":[{"role":"furniture.seat","axis":"x","length":0.598},{"role":"furniture.back","axis":"x","length":0.5382}],"review":true}
```

`preview` 实际执行后撤回，保留四视图和 `changes` 摘要。摘要比较部件中心、包围盒和公开参数，最多 128 个部件，详细目标还应查看 `route`、`steps` 和 `validation`。确认结果后，向同一个 agent 传入 `{"mode":"apply","ticket":"上一步返回的 ticket"}`。仅最新预览有效，票据使用一次。切换目标、变更网格或材质、重导入源资产后要重新预览。应用时重算并重新验收。

每次可声明 1 至 16 个检查项。通过唯一 `role` 或 `nodeId` 指定目标。长度为世界轴包围盒尺寸，`tolerance` 默认 0.0001。形如 `{"nodeId":"m0.r2","preserve":true}` 的检查保护重建后该子树的变换、网格和材质。任一项失败则整次修改回滚。

成功修改可返回 `focus` 与 `context`。保留编辑结果的选区并发送 `{"mode":"edit","context":"上次返回的 context","instruction":"再把它加高5%"}`。英文可用 `make it taller 5%`。只记住当前编辑器内最近一次成功修改的目标，切换目标、部件被替换或姿态改变后应重新明确指定。不会记录聊天内容。

## 工业部件与故障诊断

对原生层级或 FBX 首次执行 `latheRadius` 时，自动重建若得到多个网格，即使只有一个可编辑旋转件，也会返回 `shape.goal.ambiguous`。请读取分析结果，确认该部件实际覆盖的区域，再提供 `goal.nodeId`。只有意图明确是按三角面数选择最大的可编辑候选时才使用 `select: "largest"`。

- 默认分析的 `diagnostics.counts` 按原因统计保留区域，`examples` 最多 32 个。每个例子返回证据、可用节点和下一步建议。多材质和带顶点色的轮廓模型须先验证顶点对应关系。
- `{"mode":"analyze","mechanical":true}` 专用于原始轮廓分析，临时保留网格。查看 `features` 中的贯穿圆孔、等距倒角和相切 90 度圆角，仅支持能验证双端面的封闭直挤出件。`assembly.constraints` 提供轴孔配合证据与试探行程。真实机械限位需要设计数据。
- `{"mode":"edit","goal":{"kind":"throughHole","factor":1.1}}` 将唯一孔半径放大 10%。也可指定 `fillet` 或 `chamfer`。这些目标保留源轮廓，用原三角形和 UV 编辑。因子范围为 0.5 至 1.5，不能等于 1。多目标默认拒绝。指定 `nodeId` 可缩小范围，`select:"largest"` 按测得尺寸取最大值。
- `{"mode":"edit","goal":{"kind":"firstRadius","factor":0.99,"select":"largest"}}` 从可编辑旋转体中按三角形数选择最大者，将第一个轮廓点的半径缩小 1%。首点必须为正，平局按节点 ID 排序。完成后 `route` 返回工具选择、匹配数和实际回读结果。
- `{"mode":"preview","goal":{"kind":"latheRadius","factor":0.86}}` 同时缩小旋转体所有轮廓半径，保持各截面高度。适用于含极点、端盖及密集源采样的已恢复轮廓。
- `{"mode":"preview","goal":{"kind":"tubeRadius","factor":0.9,"select":"largest"}}` 同比缩放实测弯管的二维控制截面，保持中心路径。仅匹配 `binding: "sweepSamples"`，任意扫掠轮廓不能假定有圆形截面。
- 分析结果中的 `binding` 区分逐点映射 `indexed`、旋转采样 `radialSamples` 和曲管采样 `sweepSamples`。`radius` 是局部控制轮廓的最大半径，`pathPoints` 是路径点数。两个整段调径目标均支持 `nodeId`，多候选时须指定节点或 `select:"largest"`，后者按三角形数选择。系统逐点回读，质量验收失败时在 `attempts` 返回退化项和视图分数并回滚。确认预览后用 `{"mode":"apply","ticket":"…"}` 应用。
- `repeats` 列出等距直线阵列和等角圆周阵列的驱动建议。检查 `graph.links` 后再通过 graph 和 apply 安装。命令行也提供 `scene-repeat-parts`、`scene-mechanical-assembly`、`scene-features` 和 `scene-feature`。task 的 `feature` 动作接收检查所得 `focus`、`id` 与网格局部单位绝对值 `value`。

## 批次与配方

预览或编辑成功时，`recipe` 仅保存版本、目标和验收要求。跨模型复用时优先用语义角色。显式 ID 只适合 ID 对应关系已确认的模型。在别的模型上用 `{"mode":"preview","recipe":{"version":1,"instruction":"把靠背加高10%"}}` 重新试算。

在 Unity 中多选 1 至 16 个互不包含的静态模型根对象，先做试运行。下例中的 `commit` 和 `atomic` 默认为 false。

```json
{"mode":"batch","recipe":{"version":1,"instruction":"把靠背加高10%"},"commit":false,"atomic":true}
```

`commit:true` 才写入。逐件检查 `items`，`passed` 表示通过验收的件数，`committed` 表示实际保留的件数。默认保留通过的模型，失败件独立回滚。`atomic:true` 在任何一件失败时撤销整批。成功写入后可用一次 Unity Undo 撤销整批。

## 组合建模

先给 plan 传入 instruction 查看步骤，再将同一指令交给 model。命令行对应 scene-intent 和 scene-model。一次最多六个操作，按顺序求值。

- 把椅子加宽20%，保持腿部比例，再把靠背加高10%
- make the chair 20% wider and then set the backrest height to 42cm
- 将墙体高度设为3米，然后把立柱加宽50毫米
- 把靠背宽度设为椅面的90%，再把靠背与椅面左对齐
- auto link then set #left.cup:/profile/1/x to 0.45
- #m0.r0 wider 5% 或 @building.wall taller 10%
- 已有参数节点可以用 set #a:topWidth to 0.9，自动传播已安装的参数图。

在生成模型中，使用「自动关联，然后将#a的topWidth设为0.94」或「auto link then set #a:topWidth to 0.94」可在一次事务中生成依赖并改参。先调用 plan 检查 graph 与 evidence。只引入指定驱动参数能到达的新规则，保留原有链接，跳过整数拓扑控制项。没有新规则时使用普通参数指令。自动关联限定为参数编辑，执行失败或撤销时一并恢复依赖图。

选择已绑定的原生静态模型时创建混合副本。# 后为生成模型节点 ID，@ 后为唯一角色。要求单个可见叶部件的尺寸轴与世界轴对齐。中文和英文使用限定句式，支持宽、高、深的相对百分比、长度增减和目标长度。长度单位为米、厘米或毫米，假设 1 Unity 单位等于 1 米。每次尺寸调整最多 50%。整椅加宽同步调整靠背，通过接触约束移动椅腿，整椅加高需要指定部件。

计划会先尝试固定目标部件。高度变化导致支撑问题时改用底部锚点，装配位移超限时可拆为两步。每轮都从原状态开始，最差视图轮廓 IoU 至少为 0.5，且不可新增质量问题。结果的 attempts 记录原因。无法达成时回滚整个请求，成功后一次撤销。

infer 的 constraints 列出世界包围盒接触方程，接触两侧的尺寸和中心参与求解。匹配的四棱台端面可生成带缩放系数的 graph 规则，支持轴向交换。graph 只接收参数规则。task 可用 stitch 步骤对齐原始开放边界和固定网格的对应边，参数为 anchor、moving、maxGap 和可选 smoothNormals。命令行 scene-stitch 只生成票据。scene-curvature 可按曲率变化检查表面。

对单网格 FBX 可在 bind 之后、hybrid 之前调用 infer。merged.parts 包含局部尺寸、角色与镜像 ID。merged.supportRules 根据唯一支撑面估计腿部位置，沿指定轴的相对中心偏移等于 scale × 面板尺寸 + offset。接触存在歧义时跳过。此处使用区域 ID，不能直接充当重建后的几何参数名。

infer 对显式数值参数提出同值关联，已有链接保留。审阅后把 graph 对象序列化给 graph 工具，再用 apply 安装。assembly 中的数字 align 表示沿某轴的中心偏移与两部件半尺寸差的比值，范围为 [-1,1]。命令行可用 scene-infer、scene-compare、scene-segments、scene-seam。seam 接收 anchor、moving 和可选 maxGap，以三角面接触验证小间隙平移。

## 原始网格和装配运动

task 还支持 `deform`、`patch-fit` 和 `joint` 步骤。对带孔的开放静态表面，可通过 `scene-field` 查看局部坐标系，用 `scene-deform` 预览弯曲、扭转或渐缩，用 `scene-patch-fit` 对局部连通区域拟合二次曲面。编辑沿用原有拓扑。`scene-joint` 在参考对象坐标系内预览限位转动或滑动。行程按 2 至 36 个位置采样检查碰撞，采样间仍可能漏检。

部分相邻环顶点数不同的开放旋转体需要混合副本保存原始三角形和表面数据。使用 `python tools/benchmark_fbx.py --editor <Unity.exe>` 测试本机样本，或重复传入 `--fbx <模型路径>` 测自有静态 FBX。按组汇总的 `coverage` 以源三角形数加权。`probeTriangles` 统计实际改参并撤销验证的源三角形，覆盖旋转体、挤出、扫掠、截面笼和四棱台。仅能通过变换调整的基础体不计入实改覆盖。

## 依赖传播示例

假设三个四棱台的源 ID 依次为 a、b、c。调用 graph 时把以下内容编码成一个 JSON 字符串，放在参数 `json` 里。geometry 和 task 采用相同的传参方式。

```json
{"links":[
  {"from":"b/topWidth","to":"c/topDepth","offset":0.1},
  {"from":"a/topWidth","to":"b/topWidth","scale":0.5}
]}
```

核对预览，调用 apply 并传入返回的 ticket 字符串。接着用 geometry 预览以下修改。

```json
{"edits":[{"nodeId":"a","parameters":{"topWidth":1.2}}]}
```

应得到三条修改。应用后，b 的 topWidth 为 0.6，c 的 topDepth 为 0.7。geometry 传入 `{"nodeId":"c"}` 即可回读。手动修改被驱动参数、重复驱动、生成循环或超出参数范围都会报错。安装空的 links 数组可解除关系。保存 Unity 场景来保留依赖，几何历史恢复和整模重新生成前需要先解除。

多源依赖可用 terms 代替 from 和 scale，例如 \`{"terms":{"a/topWidth":0.5,"b/topWidth":0.5},"to":"c/topDepth"}\`。一个目标只允许一个计算规则，最多可组合 16 个输入。

## 完整验收

测试环境使用 Unity 2022.3.62f3、随编辑器安装的 HDRP 和 Shader Graph 示例，以及仓库锁定的 Coplay Unity MCP 10.1.0。需要 Unity 编辑器许可和 Python 3.10 或更新版本。用 Coplay Server 的虚拟环境执行，也可以用 `--mcp-python` 指定其解释器。

```text
python tools/verify_modeling.py --editor <Unity.exe> --provider <MCPForUnity目录> --server <mcp-for-unity可执行文件> --mcp-python <Coplay环境的python>
```

命令依次运行仓库检查、Python 测试、真实 MCP、FBX 基准、全量 EditMode 和跨编辑器会话导出测试。默认清理临时工程。调试时可用 `--results <新目录>` 保留 MCP 隔离工程、截图和 EditMode 日志。验证范围包括静态模型、指定骨骼角色及编辑器内保存和重载。例子中的尺寸来自仓库测试椅子，换模型后应重新量取。

基准逐件检查四视图重建轮廓，最低 IoU 为 0.999。工业组的实改覆盖率门槛为 77%。`tools/verify_modeling.py` 为 19 件通过实改的样本另设最低覆盖率，并要求这些模型中的已拟合区域全部通过实改。用自己的静态资产验证时，可给 `tools/benchmark_fbx.py` 传入 `--fbx`、`--min-probe-coverage`、`--min-asset-probe NAME.fbx=0.6` 和 `--max-unverified-regions NAME.fbx=0`。最后一项限制已拟合但未验证的区域数，不能代替最低覆盖率。

### 本地静态 FBX 基准

Unity 2022.3.62f3 编辑器内置样本加两件仓库对照模型。每个区域分别预览、改参、回读和撤销，检查实际顶点位移、三角形方向与面积、索引、8 组 UV、颜色、材质槽及变换。撤销后还核对原网格、法线、切线和参数。实改件数表示至少有一个区域通过。覆盖率按通过区域的源三角形数加权。输出网格中实际移动的三角形另计为 `movedOutputTriangles`，不能用拟合次数或重建轮廓代替。

`--check-semantics` 对照 Project 中的原始 FBX 与独立实例的混合重建，核对每个区域的 ID、重建方式、目标节点及总面数。21 件资产共 205 个区域，125 个进入参数化重建，80 个保留原始几何。149 个区域给出有依据的角色或形状标签，56 个保持未知。没有人工标注的真值集，不能据此计算识别准确率。实改基准只计算有专门变形检验的 119 个区域。

| 分组 | 实改件数 | 当前通过区域的源三角形 | P12 | P13 | P33 | P41 |
| --- | --- | --- | --- | --- | --- | --- |
| 工业与建筑 | 6 / 6 | 27,084 / 35,044 | 27.36% | 61.04% | 72.10% | 77.29% |
| 展示硬件 | 8 / 8 | 1,352 / 1,552 | 19.33% | 87.11% | 87.11% | 87.11% |
| 材质球 | 3 / 3 | 20,960 / 57,990 | 0% | 36.14% | 36.14% | 36.14% |
| 石块和茶壶 | 1 / 2 | 7,968 / 24,216 | 0% | 18.83% | 32.90% | 32.90% |
| 仓库对照样本 | 1 / 2 | 308 / 764 | 40.31% | 40.31% | 40.31% | 40.31% |

21 件的重建四视图最低 IoU 均为 1.0，共验证 119 次局部改参与撤销（P33 为 116 次）。工业组单件覆盖率中位数从 76.32% 升至 82.93%。这些结果限于上述导入版本和静态几何。仓库椅子的尺寸编辑通过 MCP 独立验证，未纳入轮廓实改。石块保留原始网格。

| 工业样本 | 通过区域的源三角形 | 覆盖率 |
| --- | --- | --- |
| platform_Turntable | 2,312 / 2,616 | 88.38% |
| CeilingLamp_Lamp_01 | 8,640 / 8,640 | 100% |
| ConstructionLight_Low | 1,104 / 1,954 | 56.50% |
| ConstructionLight | 8,100 / 13,322 | 60.80% |
| SamplesSpotlightModel | 5,416 / 6,990 | 77.48% |
| m_PillarsBLD_pillarRND_01 | 1,512 / 1,522 | 99.34% |

新增的周期性凸纹识别要求对应扇区的顶点和三角面一致。保留各采样点相对外径的比例后，施工灯和聚光灯分别新增 892 和 924 个通过实改的源三角面。截面笼还保留原始顶点与控制点之间的微小差值，以免极薄三角面因舍入翻转。

茶壶可改参数的区域覆盖 7,968 / 9,120 个源三角面，其中倾斜椭圆截面把手新增 1,152 面。对这类非圆弯管，基准沿路径平行传输截面横轴，逐顶点验证实际偏移。

转台和聚光灯使用原始采样与端盖映射。施工灯的弯把手从环带恢复中心路径，在随路径旋转的截面内保留扁平端部。偏心支杆和带台阶的型材分别检验环间对应及截面笼，材质球可按有序双极点轮廓恢复。缺面、分支或对应不可靠的区域继续保留原始几何。调径不能更换控制点数量。实测弯管首段切线跨越参考轴切换阈值时会拒绝编辑，避免接缝突然旋转。

人物回归会生成信使，实测双侧四肢、姿势和表情，并在新编辑器进程重新打开原 Prefab 和变体。可追加 `--character-fbx <文件>` 验证独立导出的米制 T 姿态 FBX。该测试夹具须有完整左右骨骼链、唯一的 `Smile` 通道（0–100）和常规成人尺寸，以匹配预设操作和 0.9 的位移上限。实际导入验证使用 Blender 独立生成的 17 骨夹具。该文件不随包分发。

### 真实任务与独立脚本对照

从仓库根目录运行 `python tools/benchmark_fbx.py --editor <Unity.exe> --radius-tasks <清单路径>`。每行填写不带扩展名的 FBX 文件名和局部轴 x、y 或 z，反例用 reject 或 pair（将同一件资产实例化两次）。FBX 放在清单旁。临时工程只复制指定几何，脚本不会在源目录写入。可使用环境变量 `SR_SHOTS` 指定已有的空截图目录。

两组统一试改、撤销、复放和回读。控制台输出逐项 `RADIUS_RESULT` 和汇总 `RADIUS_SUMMARY`。未知范围、导入不支持或错误不能算作成功。若任一组出现误改或错误，进程返回非零状态。查看[固定清单、实测和适用边界](../../ROADMAP.md#task-evidence)。

### 独立工业资产回归

测试使用 [Kenney Factory Kit 3.0](https://kenney.nl/assets/factory-kit) 的全部 143 件静态 FBX。下载并解压后可执行下列命令。仓库不包含模型。目录参数只读取该层级，额外运行的仓库夹具单独统计。

```text
python tools/benchmark_fbx.py --editor <Unity.exe> --fbx-dir "<解压目录>/Models/FBX format" --expect-assets 143 --check-semantics --check-spans --min-iou 0.999 --min-probe-coverage 0.215
```

- 143 件均通过原始区域与重建去向核对，最差四视图 IoU 为 0.999677。薄板两侧投影都为空时改用相同视野的斜视图补测。单侧为空仍会判为不匹配。
- 79 件通过轮廓参数的实改与撤销。按源三角面加权为 6,716 / 31,113（21.59%）。零面积的 121 个三角面独立保留在分母内。
- `--check-spans` 另将识别到的直段拉长 35%，核对顶点、材质通道和撤销。40 件通过，共 48 次，和轮廓实改取并集后覆盖 93 件。两者分别计数，直段操作不计入轮廓参数覆盖率。
- 这批低多边形游戏资产已用于分析失败样本。数据可作回归基准，不能据此估算未见过的生产级 CAD 或扫描件的成功率。

## 单独验证 MCP

使用与仓库锁文件一致的 Coplay 源码。在 Server 目录运行 `uv sync --frozen --no-dev`，再用该虚拟环境的 Python 从 SceneReplay 根目录执行以下命令。project 必须为新的临时目录，测试会保留日志。

```text
python tools/test_mcp.py --editor <Unity.exe> --provider <MCPForUnity目录> --server <mcp-for-unity可执行文件> --project <临时工程路径>
```

测试逐一调用 21 个原生工具，保存并重新打开场景后验证参数传播和目标优化，再绑定混合 FBX 台灯，检查重建选择、支架厚度修改与部件接触。临时工程中的 result.json 和 review.png 记录联动测试，lamp.json 和 lamp.png 记录台灯测试。椅子测试从选中 FBX 预览组合编辑，验收尺寸后应用票据，再用上次修改的部件做跟进编辑。多选椅子和台灯复用配方，台灯因缺少椅面被拒绝。测试先验证整批回滚，再允许部分成功，从场景实际回读椅面和靠背尺寸。对比源资产、原有场景根对象和当前选择，最后调用一次 Unity Undo 检查还原。

安装了 HDRP 吊灯与 Shader Graph 转台样本的编辑器可在上述命令末尾添加 `--equipment`。测试将吊灯最大开放旋转体的首点半径缩小 1%，并对转台执行整段半径缩小 14% 的预览与应用。通过 geometry 逐点回读转台半径和高度，检查预览无副作用、实际结果与预览一致。源资产仅复制到隔离工程，未随仓库分发。
