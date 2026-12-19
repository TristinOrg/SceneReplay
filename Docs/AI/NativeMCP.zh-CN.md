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

对选中的合并椅子 FBX，先向 `scenereplay_agent` 发送一条完整预览。下面均为参数 `json` 的字符串内容。

```json
{"mode":"preview","instruction":"把椅子加宽15%，把靠背宽度设为椅面的90%，再把靠背加高15%","checks":[{"role":"furniture.seat","axis":"x","length":0.598},{"role":"furniture.back","axis":"x","length":0.5382}],"review":true}
```

`preview` 实际执行后撤回，保留四视图和 `changes` 摘要。摘要比较部件中心、包围盒和公开参数，最多 128 个部件，详细目标还应查看 `route`、`steps` 和 `validation`。确认结果后，向同一个 agent 传入 `{"mode":"apply","ticket":"上一步返回的 ticket"}`。仅最新预览有效，票据使用一次。切换目标、变更网格或材质、重导入源资产后要重新预览。应用时重算并重新验收。

每次可声明 1 至 16 个检查项。通过唯一 `role` 或 `nodeId` 指定目标。长度为世界轴包围盒尺寸，`tolerance` 默认 0.0001。形如 `{"nodeId":"m0.r2","preserve":true}` 的检查保护重建后该子树的变换、网格和材质。任一项失败则整次修改回滚。

成功修改可返回 `focus` 与 `context`。保留编辑结果的选区并发送 `{"mode":"edit","context":"上次返回的 context","instruction":"再把它加高5%"}`。英文可用 `make it taller 5%`。只记住当前编辑器内最近一次成功修改的目标，切换目标、部件被替换或姿态改变后应重新明确指定。不会记录聊天内容。

## 工业部件与故障诊断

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

命令依次运行仓库检查、Python 测试、真实 MCP、FBX 基准、全量 EditMode 和跨编辑器会话导出测试。默认清理临时工程。调试时可用 `--results <新目录>` 保留 MCP 隔离工程、截图和 EditMode 日志。验证只涉及静态模型与编辑器工作流。例子中的尺寸来自仓库测试椅子，换模型后应重新量取。

基准逐件检查四视图重建轮廓，最低 IoU 为 0.999。工业组的实改覆盖率门槛为 61%。`tools/verify_modeling.py` 为 19 件通过实改的样本另设最低覆盖率，并要求这些模型中的已拟合区域全部通过实改。用自己的静态资产验证时，可给 `tools/benchmark_fbx.py` 传入 `--fbx`、`--min-probe-coverage`、`--min-asset-probe NAME.fbx=0.6` 和 `--max-unverified-regions NAME.fbx=0`。最后一项限制已拟合但未验证的区域数，不能代替最低覆盖率。

### 本地静态 FBX 基准

Unity 2022.3.62f3 编辑器内置样本加两件仓库对照模型。每个区域分别预览、改参、回读和撤销，检查实际顶点位移、三角形方向与面积、索引、8 组 UV、颜色、材质槽及变换。撤销后还核对原网格、法线、切线和参数。实改件数表示至少有一个区域通过。覆盖率按通过区域的源三角形数加权。输出网格中实际移动的三角形另计为 `movedOutputTriangles`，不能用拟合次数或重建轮廓代替。

| 分组 | 实改件数 | 通过区域的源三角形 | P12 | P13 |
| --- | --- | --- | --- | --- |
| 工业与建筑 | 6 / 6 | 21,392 / 35,044 | 27.36% | 61.04% |
| 展示硬件 | 8 / 8 | 1,352 / 1,552 | 19.33% | 87.11% |
| 材质球 | 3 / 3 | 20,960 / 57,990 | 0% | 36.14% |
| 石块和茶壶 | 1 / 2 | 4,560 / 24,216 | 0% | 18.83% |
| 仓库对照样本 | 1 / 2 | 308 / 764 | 40.31% | 40.31% |

21 件的重建四视图最低 IoU 均为 1.0，共验证 101 次局部改参与撤销。工业组单件覆盖率中位数为 54.03%。这些结果限于上述导入版本和静态几何。仓库椅子的尺寸编辑通过 MCP 独立验证，未纳入轮廓实改。石块保留原始网格。

| 工业样本 | 通过区域的源三角形 | 覆盖率 |
| --- | --- | --- |
| platform_Turntable | 2,312 / 2,616 | 88.38% |
| CeilingLamp_Lamp_01 | 7,584 / 8,640 | 87.78% |
| ConstructionLight_Low | 1,104 / 1,954 | 56.50% |
| ConstructionLight | 6,868 / 13,322 | 51.55% |
| SamplesSpotlightModel | 3,284 / 6,990 | 46.98% |
| m_PillarsBLD_pillarRND_01 | 240 / 1,522 | 15.77% |

转台和聚光灯使用原始采样与端盖映射。施工灯的弯把手从环带恢复中心路径，在随路径旋转的截面内保留扁平端部。偏心支杆和带台阶的型材分别检验环间对应及截面笼，材质球可按有序双极点轮廓恢复。缺面、分支或对应不可靠的区域继续保留原始几何。调径不能更换控制点数量。实测弯管首段切线跨越参考轴切换阈值时会拒绝编辑，避免接缝突然旋转。

人物回归会生成信使，实测双侧四肢、姿势和表情，并在新编辑器进程重新打开原 Prefab 和变体。可追加 `--character-fbx <文件>` 验证独立导出的米制 T 姿态 FBX。该测试夹具须有完整左右骨骼链、唯一的 `Smile` 通道（0–100）和常规成人尺寸，以匹配预设操作和 0.9 的位移上限。实际导入验证使用 Blender 独立生成的 17 骨夹具。该文件不随包分发。

## 单独验证 MCP

使用与仓库锁文件一致的 Coplay 源码。在 Server 目录运行 `uv sync --frozen --no-dev`，再用该虚拟环境的 Python 从 SceneReplay 根目录执行以下命令。project 必须为新的临时目录，测试会保留日志。

```text
python tools/test_mcp.py --editor <Unity.exe> --provider <MCPForUnity目录> --server <mcp-for-unity可执行文件> --project <临时工程路径>
```

测试逐一调用 21 个原生工具，保存并重新打开场景后验证参数传播和目标优化，再绑定混合 FBX 台灯，检查重建选择、支架厚度修改与部件接触。临时工程中的 result.json 和 review.png 记录联动测试，lamp.json 和 lamp.png 记录台灯测试。椅子测试从选中 FBX 预览组合编辑，验收尺寸后应用票据，再用上次修改的部件做跟进编辑。多选椅子和台灯复用配方，验证只保留通过的模型。

安装了 HDRP 吊灯与 Shader Graph 转台样本的编辑器可在上述命令末尾添加 `--equipment`。测试将吊灯最大开放旋转体的首点半径缩小 1%，并对转台执行整段半径缩小 14% 的预览与应用。通过 geometry 逐点回读转台半径和高度，检查预览无副作用、实际结果与预览一致。源资产仅复制到隔离工程，未随仓库分发。
