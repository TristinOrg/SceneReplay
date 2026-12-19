# SceneReplay 原生 MCP 建模工具

本仓库的 Unity 工程在 `Assets/Editor/SceneReplayNativeTools.cs` 注册项目级工具，使用清单锁定的 Coplay Unity MCP 10.1.0。只安装 SceneReplay 的 UPM 包不会自动安装这层集成。工具直接调用 Unity 编辑器内的 C# 实现，无须通过命令行生成 request.json。

## 调用流程

连接 Coplay 后重新获取工具列表。先调用 `scenereplay_status` 核对工程目录和选中对象，多开编辑器时必须确认目标实例。下面的名称均省略 `scenereplay_` 前缀。

| 工具 | 行为 |
| --- | --- |
| status、context | 读取工程、当前选择和紧凑上下文 |
| agent | 对选中静态模型执行分析、混合重建或带质量检查的组合编辑 |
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

部分相邻环顶点数不同的开放旋转体需要混合副本保存原始三角形和表面数据。使用 `python tools/benchmark_fbx.py --editor <Unity.exe>` 测试本机样本，或重复传入 `--fbx <模型路径>` 测自有静态 FBX。按组汇总的 `coverage` 以源三角形数加权。`probeTriangles` 仅统计实际改参并撤销验证的旋转体和拉伸轮廓。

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

## 在隔离工程验证

使用与仓库锁文件一致的 Coplay 源码。在 Server 目录运行 `uv sync --frozen --no-dev`，再用该虚拟环境的 Python 从 SceneReplay 根目录执行以下命令。project 必须为新的临时目录，测试会保留日志。

```text
python tools/test_mcp.py --editor <Unity.exe> --provider <MCPForUnity目录> --server <mcp-for-unity可执行文件> --project <临时工程路径>
```

测试逐一调用 21 个原生工具，保存并重新打开场景后验证参数传播和目标优化，再绑定混合 FBX 台灯，检查重建选择、支架厚度修改与部件接触。临时工程中的 result.json 和 review.png 记录联动测试，lamp.json 和 lamp.png 记录台灯测试。椅子测试从选中 FBX 直接完成组合编辑，并检查靠背和椅面的宽度比例。

安装了 HDRP 吊灯样本的编辑器可在上述命令末尾添加 `--equipment`。测试从分析结果中选取三角形数最多、首点半径为正的开放旋转体，将首点半径缩小 1%，再通过 geometry 独立回读。源资产仅复制到隔离工程，未随仓库分发。
