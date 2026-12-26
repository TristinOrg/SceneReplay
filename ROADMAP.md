# SceneReplay Development Roadmap

**AI-assisted editing of existing Unity assets** · [当前任务与接手方式](#current-work) · [阶段与验收](#priorities) · [历史记录](#delivery-history)

本文件是产品方向、取舍、阶段验收与接手位置的唯一维护点。其他文档只说明用法或链接到这里。[GitHub 项目板](https://github.com/orgs/TristinOrg/projects/1)和 Issues 跟踪具体任务。方向或阶段变化时，随实现一起更新本页。

## Product direction

**让 Unity 开发者和技术美术把已有模型交给 AI，准确改到指定部件，保留其余资产，能验收、能撤销、下次还能接着改。** 优先服务项目里的静态 FBX、Prefab 和场景组合。支持用已有部件创建变体或组合新对象。

用一件事判断投入值不值得。用户选中一个合并网格，要求“把这段传送带中间加长 20%，左端固定，右端整体平移，电机和接口形状保持不变”。AI 应能指出将改哪里和依据，预览差异，在授权范围内应用，量出结果，出错时恢复。重开项目后再说“只把上一段的护栏加高”，它应能重新确认目标。这是验收目标，尚未完整验证。

### 值得积累的竞争力

| 优先自研 | 需要证明的价值 |
| --- | --- |
| 部件的语义身份与修改意图 | 改名、合并、重导入或换同类资产后仍能找对部件。出现多个可信目标时提供候选和定位依据，禁止猜测执行 |
| 可验证的局部修改 | 把目标尺寸、受保护部件、连接关系和可接受误差落实到预览与实改。能保留的原始几何就保留，过期预览不能应用 |
| 跨资产复用与失败回归 | 把一次成功编辑提炼为可迁移的配方。把误选、误改、漏改和撤销失败转成可复现测试。只留有权使用的最小样本或生成方法，客户资产默认留在本地 |

这些是竞争力假设。用同一批未参与调参的任务，对比同一 AI 直接使用 Unity MCP 和编辑器脚本的结果。固定起始场景、模型版本、权限、时间与调用预算，比较安全完成数、误改数、人工介入次数、耗时和上下文用量。相同安全性下，完成更多任务或显著减少人工介入才有持续投入的依据。

### 复用与停止边界

1. 先写出失败任务和验收方法，查现有实现与测试。能组合完成就补用例或改发现方式，不为每个动词增加 MCP 工具。
2. 语义扫描和混合保留沿用 `UnitySemanticScan`、`UnityHybridRecovery`。配方、依赖和批量操作沿用 `UnityModelRecipe`、`UnityParameterGraph`、`UnityModelBatch`。校验和反馈沿用 `UnityResultChecks`、`UnitySelectionStamp`、`UnityVisualLoop`。从 [Unity 编辑器实现](Packages/com.scenereplay.unity/Editor)、[现有 MCP 入口](Assets/Editor/SceneReplayNativeTools.cs)和 [SDK](tools/scenereplay_sdk.py) 接入。
3. Unity 负责导入、渲染、Prefab 和 Undo。模型服务负责通用理解与规划。复杂布尔、重拓扑、生成等优先评估成熟工具，先检查授权、数据去向、往返保真和可撤销性。只有通用工具无法保留任务约束且能用对照测试证明收益时，才补最小专用算法。
4. 暂缓通用 DCC/CAD 内核、自研渲染器或基础模型、从单图高保真造人、无真实使用方的新引擎适配、追求任意 FBX 全量参数化。已有能力维护兼容。Core 和 Schema 保持引擎与供应商无关，Python 和 MCP 只编排，不复制 C# 业务规则。
5. 没有可复现的用户问题、现有工具已经足够、收益只出现在调参样本上，或引入无法控制的误改时，停止扩展并记录理由。任何新增阶段都要说明哪项证据改变了优先级。

## Current work

**保留已验证的局部编辑与共享保护。首写计时较短，一次维护实测也较快，但没有证明总人时、返工轮次或人工确认成本下降。**

- **下一步**　P71 只在有授权的独立项目工单和实际复核记录时核算净成本。先记录原生和接入两侧相同的验收、失败与修复，计入安装升级、排错、人工查看、退回和恢复，分开主动操作与等待。保留放弃的任务。没有这些数据时，暂停扩大工具目录。

| 同一 GridWorld 墙体变更 | 首次交付 | 失败修正 | 两段合计 | 返工 | 按题面要求复核 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 原生 Unity 脚本 | 25.994 s | 7.114 s | 33.108 s | 1 轮 | 2 次 |
| 原接入方式 | 38.227 s | 7.871 s | 46.098 s | 1 轮 | 2 次 |
| 显式联动盒体 | 18.036 s | 8.713 s | 26.749 s | 1 轮 | 2 次 |

每种方式只测一名独立 AI 作者的一次修改和一次修复。两段是读题到写完源文件的墙钟时间，不含验收、调度和包开发。没有人工审核员参与，复核数由书签过期与自定义盒体两个测试触发。P69 修正后才复跑首版，不能回算为零返工。更值得复用的是集中修一次就能保护两份旧调用代码的能力。原生团队同样可以把已有修复封装成库。详见 [P63–P70 证据](#task-evidence)。

新会话先看这里和 `git status --short`、`git log -5 --oneline`，保留无关改动。完成一项后在这里更新证据、未解决风险和下一条能直接执行的任务，旧结论移到下方历史。使用 `python tools/scenereplay.py repository` 做仓库校验，按改动运行对应测试。`python tools/scenereplay.py verify` 需要连接 Unity MCP。按事项独立提交，沿用 `type(scope): summary`，按用户授权推送。

## Priorities

本轮各项验收目标如下，实测结果与限制见 [Task evidence](#task-evidence)。已执行评估与达到商业化条件是两个不同的判断。

### P63–P67 独立工程计时

| 阶段 | 任务 | 验收 |
| --- | --- | --- |
| P63 取样与计时 | 固定公开场景、同题输入和终止规则 | 每组独立工作，记录从首次读取任务到提交代码的墙钟时间，失败留在分母 |
| P64 首次交付 | 同场景执行预览、拒绝和撤销 | 独立读回网格与源资产，保留首轮编译失败和误判 |
| P65 返工 | 将失败反馈给原作者 | 最多两轮，单计修订时间与次数。按失败归因决定是否改包 |
| P66 迁移与确认 | 固定首组实现并测试另一个仓库 | 观察可复用性、额外确认请求和误改，不把代理决策折算成人工分钟 |
| P67 评估 | 复查运行和维护成本 | 写清结论、复验命令与局限，不用任务时间代替项目总工时 |

### P68–P70 对照复验

| 阶段 | 任务 | 验收或停止条件 |
| --- | --- | --- |
| P68 复用原有提交 | 针对 P65 中碰撞体联动的额外撤销代码，复用网格事务 | 必须显式选择，非贴合或变化的盒体禁止自动覆盖，默认行为不变，支持一次撤销/重做 |
| P69 复测维护代价 | 同一份原始委托上独立改需求，跨场景复验 | 对照原生、现有接入和新接入，计入产品新增维护量。没有额外证据时停止扩展 |
| P70 验证迁移与决策 | 复跑四仓库符合条件的目标，拆开维护与复核成本 | 同时保留基线优势和反例，区分实际审核、模拟复核和注入冲突 |

### P56–P62 真实项目返工

| 阶段 | 任务 | 验收 |
| --- | --- | --- |
| P56 复现 | 对照本地历史修复与公开 Unity 项目的实际变更 | 记录修复前后字段、旧版行为和证据边界，不发布本地资产 |
| P57 预览保护 | 检查引用仍然有效时的碰撞体变化 | 已预览的写入在碰撞体变化后失效，拒绝时保留用户当前修改 |
| P58 跨会话验证 | 原地旋转、缩放或更换触发器后复查书签 | 新记录能区分刚性移动与变形，旧记录不能被误当成完整证据 |
| P59 同题开发 | 独立实现原生与接入版续改检查 | 固定输入与隐藏用例，记录首轮通过、代码量、实际修订和漏检，不用代码行代替人时 |
| P60 成本与取舍 | 真实场景复验，带上产品侧实现与维护成本 | 如无额外安全收益或实际工时数据，不承诺节省比例，不扩展工具目录 |
| P61 历史回放 | 单一修复不代表真实频率，用两个场景全部可用历史复测 | 逐版本比较仍有效目标、失效目标、漏检与误拒，明确排除项 |
| P62 对照组返工 | 允许独立原生实现根据真实误拒修订 | 保留首轮数据，复跑原用例和全部历史。仅报告已量到的工作与限制 |

### P49–P55 现有 Unity 编辑脚本的增量价值

| 阶段 | 交付结果 | 验收或停止条件 |
| --- | --- | --- |
| P49 固定对照 | 沿用半径脚本，独立编写锚定拉伸脚本 | 提前固定样本与分母。保留 Unity 原生 Undo 和正确引用的强对照 |
| P50 修改边界 | 在临时副本上运行可信脚本，预览完整意图并校验实改 | 拦截漏改、越界和通道损坏，预览不改源资源，单次票据不重跑脚本 |
| P51 跨资产定位 | 复用既有显式角色与部件 ID | 不依赖名称或顺序，角色重复、缺失和预览过期均拒绝 |
| P52 批量回滚 | 多实例共用脚本和验收条件 | 中途异常或整体验收不符时自动恢复，成功时一组撤销、重做 |
| P53 跨会话续改 | 保存后重启编辑器，按书签继续脚本修改 | 同名重命名实例与重导入可定位，过期票据失效，撤销后保护对象完整 |
| P54 配对实测 | 同一脚本裸跑与受保护执行 | 按任务公开成功、误改、拒绝、耗时，分开历史回归和新样本 |
| P55 迁移复验与收敛 | 对比按顺序取件、原生引用与角色绑定 | 计入人工绑定与验证成本。不能证明的优势不宣传，不增加脚本执行服务 |

### P42–P48 历史阶段

| 阶段 | 交付结果 | 验收或停止条件 |
| --- | --- | --- |
| P42 任务基线 | 对同一意图建立成功、拒绝和误改对照 | 分开报告固定样本和未见任务。预先标注可编辑与应拒绝的案例，完成脚本对照，公布逐项分母 |
| P43 找对部件 | 重开场景、改名、重导入后定位上次对象 | 同名实例和左右对称件不能串改。证据不足时返回差异与候选，旧票据失效 |
| P44 保留设计意图 | 传送带中段变长，接头与电机保持刚性 | 对独立资产量取端点、截面、接触和保护区变化。冲突时不写入，保留材质和引用 |
| P45 反馈纠错 | 根据失败原因有限次试改，保留最佳合法方案 | 用未参与拟合的角度和几何约束复核。超预算、无改善或保护条件失败时恢复，报告剩余偏差 |
| P46 组合与复用 | 把已验收的部件和配方迁移到另一套资产，组合成可再编辑的变体 | 不硬编码源节点 ID。替换部件后连接仍成立，失败可定位，保存重开可续改 |
| P47 降低 AI 操作成本 | 从选择到提交只传必要的候选、差异、失败依据和可选动作 | 同一任务比较工具调用、上下文、时间与人工介入。无增益就保留现有接口 |
| P48 独立复验与收敛 | 在新的项目和来源上重跑固定任务与对照 | 公布失败清单及适用范围。重复暴露的问题回到对应阶段，无新增证据就转维护 |

**计分约定**　任务开始前固定目标、单位、容差、受保护对象和允许的联动。可执行任务必须同时满足目标达成、保护条件、实改与预览一致、撤销还原，要求持久化时还要重开复验。按全部可执行任务计成功率，不能把拒绝、超时或跳过从分母移除。应拒绝的任务单列正确拒绝和误执行。任何越界修改或恢复失败都阻止该改动发布。截图、轮廓 IoU 和三角面覆盖率不能单独证明任务成功。

## Definition of done

Every milestone should include, where applicable:

- engine-neutral versioned contracts;
- deterministic validation with stable diagnostic codes and JSON-style paths;
- Core behavior and EditMode tests;
- Draft 2020-12 JSON Schema and minimal examples;
- Unity JSON/adapter integration without leaking Unity into Core;
- Python CLI orchestration for repeatable agent workflows;
- README and changelog updates;
- repository validation and relevant Unity tests;
- independently useful commits pushed to the current branch.

## Task evidence

### P56–P62 历史成本回放

**P56–P62 已完成。受保护的续改能减少调用方重复实现。两个历史回放尚未证明相对成熟原生脚本能降低总开发或返工工时。**

| 相邻版本的旧目标复查 | 仅原生引用与归属 | 独立原生检查 | SceneReplay |
| --- | ---: | ---: | ---: |
| 应拒绝的 189 对中，首轮错误放行 | 155 | 0 | 4（P55 书签） |
| 应允许的 6,962 对中，首轮误拒 | 0 | 38 | 0 |
| 两组修订后漏检 / 误拒 | 未修订 | 0 / 0 | 0 / 0 |
| 续改检查与延迟编辑的最终调用代码 | 未测 | 143 行 | 74 行 |

- **范围**　同一项目两个场景、40 与 45 个版本，7,151 对是可判定的相邻版本部件观察，包含大量重复对象。另排除 63 条不符合条件的源观察。189 对由 152 次相对变换变化、34 次对象缺失或离开原根、2 次网格变化和 1 次碰撞体变化构成。测的是给定意图下能否沿用旧证据，未执行 7,151 次实际修改。
- **开发与返工**　首轮指把同一套客户端用于完整历史，P55 旧书签为历史基线。修复后两组都能完成，原生首次历史回放的 38 次误拒通过一次代码修订消除，不能折算成 38 次人工返工。最终接入代码少 69 行，本轮产品侧另有 111 行新增、11 行删除。投入包含不能由代码量衡量的检查设计和调试，未测计费、工时与团队复用率。
- **取舍**　已有原生检查足够时继续使用。对多次续改、触发器或坐标系变化容易漏检的任务，复用[受保护脚本](Docs/AI/LiveModelEditing.md#check-a-compiled-mesh-script)和[本地历史回放](Docs/AI/LiveModelEditing.md#repeatable-checks)。优先积累真实失败的最小回归与团队可复用的验收条件。暂缓新增建模工具和服务，保留兼容。


### P49–P55 同脚本对照

**P49–P55 已完成。建议把 SceneReplay 集中在需要验收和追溯的脚本修改。当前证据仅支持部分错误可提前拦截，尚未证明跨资产成功率、速度或人工成本领先。**

| 同一脚本的配对结果 | 直接 Unity 脚本 | 接入 SceneReplay |
| --- | ---: | ---: |
| 整件任务通过（含复放与撤销） | 25/43 | 25/43 |
| 拒绝执行 / 试改错漏 | 17 / 1 | 18 / 0 |
| 应拒绝的反例 | 3/3 | 3/3 |
| 整件任务执行中位数，含拒绝 | 0.425 ms | 3.99 ms |
| 已指定部件的跨资产迁移成功 | 32/32 | 32/32 |
| 迁移所需目标绑定 / 逐资产脚本改写 | 32 / 0 | 32 / 0 |
| 双对象写入后注入验收失败并恢复 | 32/32 | 32/32 |

[接入方式](Docs/AI/LiveModelEditing.md#check-a-compiled-mesh-script) · [任务清单和测量记录](#task-evidence)

- **用在哪里**　可信的静态网格脚本需要预览、固定约束、跨会话输入检查或整组回滚时，复用既有检查和事务。普通一次性编辑可以直接用 Unity 原生引用和 Undo。原生组手写了整组检查及撤销逻辑，保护组使用 PreviewBatch，两组都要定义验收标准。
- **证据边界**　漏改来自已知样本 barrel_03。脚本修改了局部而任务要求整体，保护组收到独立声明的目标轴，能在写场景前拒绝。同样的规则也能在直接脚本中实现。序号定位误选 16/32，正确的原生引用与显式角色均无误选。每次迁移均给定了目标，无法证明自动理解或节省人工标注。用时只计本机执行，未计开发和人工处理。
- **停止边界**　保留兼容，冻结同类几何动词和远程代码执行入口。结果来自 Unity 自带及公开资产，含回归、重复实例和人工故障，无客户生产数据。


### P42–P48 半径任务结论与边界

| 同一批半径缩小 10% 的任务 | SceneReplay | AI 编写的独立 Unity 脚本 |
| --- | ---: | ---: |
| 成功并通过复放及撤销 | 3/19 | 4/19 |
| 可编辑意图被拒绝 | 15 | 13 |
| 试改与标注不符，被验收拦下 | 0 | 1 |
| 不支持的带形变通道输入 | 1 | 1 |
| 应拒绝的反例正确拒绝 | 8/8 | 8/8 |
| 实际执行的任务耗时中位数，含拒绝 | 176.4 ms | 2.2 ms |

这是修复后的合并回归，包含用于调试的资产。首次独立组为 1/8 对 2/8，修复后的额外未见组为 0/6 对 0/6。单次脚本执行没有显示 SceneReplay 的速度或完成率优势。工具保守拒绝也有成本，不能从一例差异断言安全性领先。[分组、失败样本与复现方法](#task-evidence)记录了每次测量的边界。

- **保留**　可撤销的局部编辑、跨会话定位、显式约束、装配配方、紧凑反馈。已有调用方继续使用原入口。具备这些功能不代表已经证明竞争优势。
- **冻结**　角色生成、通用图像重建、跨引擎扩展与无失败证据的拟合分支。保留已有实现、兼容性和回归测试。没有足够的依赖证据支持直接删除公开接口。独立脚本只作为测试对照，不进入产品代码。

- **P42-01**　Unity 2022.3.62f3 与 Coplay 10.1.0 的混合 FBX 测试通过。椅子配方遇到台灯时整批回滚。部分提交只新增椅子，回读椅面宽 0.598 m、靠背宽 0.5382 m、高 0.437 m，撤销还原。仅为固定样本。旧工厂集 143 件有 93 件通过至少一种操作，已用于调参，不能当作未见资产任务成功率。

- **P42-02**　在 637ef5d 上，5 个可执行任务中，直接脚本通过 2 个，拒绝 3 个。SceneReplay 通过 0 个，拒绝 4 个，试改 1 个改变端盖拓扑（124 → 128 面），未放行。两组均正确拒绝 2/2 个反例。环境预检发现默认导入网格不可读，修正双方导入设置后才开始计分。此组从此只作回归。

  [复现入口](tools/benchmark_fbx.py) 为 `python tools/benchmark_fbx.py --editor <Unity.exe> --radius-tasks <tasks.txt>`。清单与 FBX 同目录，每行文件名去掉扩展名加一个标签。依次为 Unity 2022.3.62f3 HDRP Mesh 的 `Cylinder x` 以及 [Kenney Food Kit](https://kenney.nl/assets/food-kit) 的 `can y`、`bottle-oil y`、`soda-can y`、`barrel x`、`pizza-box reject`、`can pair`。pair 创建两个同样的实例。x、y、z 代表绕指定网格局部轴及包围盒中心，整体径向缩小 10%，高度不变。只在验收端读取标签。

  两组均在新空场景使用同一可读 FBX、一个独立受保护对象，各有一次可撤销试改和一次复放，每次 Undo 后核对场景。核对源文件、逐三角面世界坐标（0.0001 m）、绕序、材质槽和 UV0（0.00001）。按行交替先后，工具总超时 600 s。直接组由同型号 AI 在看不到样本和仓库实现时一次性编写[原生脚本](tools/fixtures/DirectRadius.cs)，另一组走 `UnityModelAgent` 的固定 `latheRadius` 请求。比较的是两段冻结代码，未测交互式大模型生成时间或人工介入成本。

- **P42-03**　发现闭合圆柱重建时重新生成了端盖。现在仅在 `latheRadius` 路径识别局部轴向的多边形端盖，复用侧壁拟合和原面绑定，保留原始端盖、UV 与材质槽。原 5 项回归两组均通过 Cylinder 和 can，均拒绝 bottle-oil、soda-can、barrel。两组阴性对照仍为 2/2，未观察到误改。未证明优于脚本。

- **P43**　复用 Unity GlobalObjectId 和网格数据指纹。在两个 Unity 进程中对同一 FBX 的同名实例做保存、重开、改名、强制重导入与二次编辑，旧票据拒绝，撤销成功。调换位置、丢失几何、目标删除时拒绝猜测。仅适用于保存过的场景，调用方保存书签。

- **P44**　沿局部轴固定一端并平移另一端，支持接触附件跟随及接触三角面对比。14 件外部模型首次自动检测为 0/14。明确指定独立中段及轴后，4/4 个指定任务通过，折合原文件集 4/14。其余 10 件仍无自动可用直段。传送带中段从 0.5 m 到 0.6 m，轨道和两种通道从 1 m 到 1.2 m。按顶点核对截面与固定端，验证材质、UV 和 Undo。跟随电机与冲突用构造夹具验收，未验证完整生产线。

  在 [FBX 基准](tools/benchmark_fbx.py) 使用 `--anchored-spans`，另为 [Factory Kit](https://kenney.nl/assets/factory-kit) 的 `conveyor-long-part-middle.fbx=x` 和 [Space Kit](https://kenney.nl/assets/space-kit) 的 `monorail_trackStraight.fbx=z`、`corridor.fbx=z`、`corridor_wall.fbx=z` 各传一次 `--module-axis`。另测 conveyor、conveyor-long、conveyor-long-sides、conveyor-long-part-end、pipe-large-long、conveyor-bars-fence、barrels_rail、corridor_window、monorail_trackSupport、pipe_straight。工厂集属于历史回归。

- **P45**　复用 UnityResultChecks，在 visualLoop 每次尝试后核对实测尺寸和保护部件，只复放连续且满足约束的最佳步骤。在已有试改事务内恢复，留出视角不参与搜索。五项专项测试覆盖约束、回放偏差和拒绝，完整 EditMode 通过。几何 checks 限已绑定模型，标定轮廓不能证明材质或遮挡背后的几何。

- **P46**　原有 assemble 新增唯一角色选择，优先复用已有显式角色标注。使用同一份双连接配方，迁移到另一套层级，保存 Prefab、重新实例化、替换驱动件后重新连接并一次撤销。缺失、重复或预览后变动的角色均拒绝。以上是结构夹具，未验证无标注工业装配体。

- **P47**　为已有 preview 和 apply 提供可选的 `compact:true`，保留默认格式、差异、验收与失败原因。真实合并椅子 FBX 相同请求，无图、正反顺序各一对，客户端 UTF-8 JSON 从 5,643 降至 1,802 字节（少 68.1%），每次一次调用、无人介入。均值 590/553 ms，只各两次，不据此推断速度。EditMode 合成椅子预览加应用共两次调用，从 9,023 减至 2,969 字节。测试覆盖保护失败、轮廓失败、过期与单次票据。字节数不等同于模型 token。

- **P48-01**　在全新工程沿用 P42 的代码与判断标准。8 个可编辑意图中，SceneReplay 通过 1 个，拒绝 5 个，另 2 个试改不符合目标。直接脚本通过 2 个，拒绝 5 个，1 个不符合。阴性对照两组均正确拒绝 2/2。每任务编辑器执行耗时中位数约 303/7 ms（含拒绝，不含模型生成代码、导入或独立验收）。没有速度优势。

  两组均完成 Space Kit 的 barrel。仅直接组完成 [cleaner_tin_01](https://polyhaven.com/a/cleaner_tin_01)。两组均拒绝 Pirate Kit 的 barrel、bottle，Platformer Kit 的 coin-gold 和 [can_rusted](https://polyhaven.com/a/can_rusted)。[barrel_03](https://polyhaven.com/a/barrel_03) 两组均未完成整件修改。[propane_tank](https://polyhaven.com/a/propane_tank) 直接组拒绝，SceneReplay 只改了 96/5,214 个三角面所属的局部旋转件。独立检查阻止放行，源文件完好。

  复现清单依次为 `pirate-barrel y`、`pirate-bottle y`、`platformer-coin-gold z`、`space-barrel y`、`pirate-crate reject`、`pirate-bottle pair`、`can_rusted z`、`barrel_03 z`、`cleaner_tin_01 z`、`propane_tank z`。Kenney 文件名前缀取自包名。Poly Haven 用最高分辨率下载项的 FBX 几何，不带外部贴图。

  修复后，自动重建得到多个网格时，单一可编辑区域不足以代表整个模型，要求显式指定范围。原组复测通过 1/8、拒绝 7/8、误改 0。直接脚本保留其原始行为，因此该对照组运行仍会触发基准的错误退出。此组已转为回归集。

- **P48-02**　额外 6 个编辑任务两组均通过 0 个、拒绝 5 个、导入范围不符 1 个。4 个反例均正确拒绝。轮辋 FBX 含形变通道，Unity 导入为非静态渲染器。首次试跑在此中断。测试器现将其计为失败并继续后续任务，未剥离形变数据。两组使用原算法、同一文件重跑，不替换困难样本。

  [Space Kit](https://kenney.nl/assets/space-kit) 和 [Poly Haven](https://polyhaven.com/license) 的任务依次为 `rocket_fuelA y`、`rocket_baseA y`、`rocket_topA y`、`small_lpg_tank z`、`rusted_wheel_rim_01 y`、`ceramic_vase_01 z`、`brass_pot_01 reject`、`wine_barrel_01 reject`、`cardboard_box_01 reject`、`rocket_fuelA pair`。两个多部件资产没有指定唯一目标。轮辋以外的五个编辑任务均未解析为可验证的单个旋转件。

  另用 Factory Kit 的一个 conveyor-long-part-middle 和两个 conveyor-long-part-end 进行三件式装配测试。沿 X 方向令两个端件的平面朝向中段，设置 `full=true, anchor=low, factor=1.2` 并指定高端为 follow。中段 0.5 → 0.6 m，低端未动，高端刚性平移 0.1 m，两个端件的网格引用和两处接触保持，预览无残留且一次 Undo 还原。此项是显式指定对象的测试，不计入自动半径统计。

- **P48-03**　最终全新工程按 P42-02、P48-01、P48-02 顺序合并清单。24 个不同源文件、27 个任务、两组共 54 条结果，核对每个源文件 SHA-256。673/673 项 Unity EditMode、57/57 项 Python、21 个原生 MCP 工具、双进程书签与仓库校验通过。项目脚本与实测工程中的 4 个包 C# 源码一致。对照基准另行计分，遇到错误或越界试改时以非零退出，本轮保留了失败记录。

- **P49**　Unity 2022.3.62f3 原有 673/673 通过。独立脚本初测发现逐个记录 MeshFilter 和 MeshCollider 时重做未恢复编辑。改成同一条 Unity Undo 记录后，有、无关联碰撞器各一例均通过修改、撤销、重做、再撤销。 [DirectRadius](tools/fixtures/DirectRadius.cs) 保持原样，[DirectStretch](tools/fixtures/DirectStretch.cs) 只依赖 Unity。两者自行处理共享网格和 Undo。输入固定为上轮 Cylinder、Food Kit 全组、Space Kit 的 barrel、rocket_fuelA 及后者重复目标、Poly Haven 的 can_rusted、barrel_03、cleaner_tin_01、propane_tank，合计 11 个半径任务和 3 个反例。另取 [Factory Kit](https://kenney.nl/assets/factory-kit) 的 structure-tall、piston-square、pipe-large-long、conveyor-long-part-middle，[Furniture Kit](https://kenney.nl/assets/furniture-kit) 的 bookcaseOpen、cabinetBed、chair、desk、kitchenFridge、doorway 和 [City Kit Commercial](https://kenney.nl/assets/city-kit-commercial) 的 building-a、building-f、building-skyscraper-b、detail-awning，按此顺序测 14 次局部 Y 底端固定拉长 20%，再分别复制同名双实例，偶数序号交换顺序。历史样本与新任务分开计。角色标注算一次人工绑定，固定序号仅作脆弱性对照。

- **P50**　[UnityScriptEdit.Preview](Packages/com.scenereplay.unity/Editor/UnityScriptEdit.cs) 接收独立的逐顶点约束。验收局部坐标、三角面、颜色和 8 个 UV 通道，复用原预览、网格复制、碰撞器与原生 Undo。9/9 EditMode 通过，包括部分移动、UV 丢失、反面、误改姿态、拒绝、异常、空操作、单次重放及保留此前的撤销。仅支持可信、同步、只访问传入对象的已编译 C#，不能隔离任意代码、文件或全局写入。脚本创建的对象须登记 Undo。预览使用编辑器 Undo，可能清空此前的重做历史。

- **P51**　14/14 脚本与装配 EditMode 通过。改名、同名重排后仍找到显式目标，标注缺失、重复、预览后改标全部拒绝。首轮 25 个实改中直接脚本通过 13、误改 1，保护组通过 12、误改 0。保护组对 can 的轴心顶点因 2.43×10⁻¹⁸ 局部单位差异误拒，barrel_03 的实际漏改被挡下。首轮不作为独立复验结果。

- **P51-02**　保持不变的坐标允许本轴跨度的 10⁻⁷ 浮点误差，移动坐标允许 10⁻⁵。12/12 脚本测试通过。配对重跑 can 已通过，barrel_03 仍被拦截，两组反例均 3/3。基准因直接组 1 个误改返回非零，保留该失败。

- **P52**　51/51 相关 EditMode 通过。PreviewBatch 每次最多 32 个对象且总计不超过 60 万顶点。模拟第二项碰撞器过期、预览后改名、全部写入后验收拒绝或抛异常，四种失败均无残留修改。成功组单步撤销、重做、再撤销通过。跨对象规则由调用方以只读函数提供。此为故障注入，不能推断项目故障率。

- **P52-02**　20/20 脚本 EditMode 通过。逐顶点拦截从有效到退化的法线、切线及无效方向符号。此项仅验证数值和向量有效性，仍需美术审核实际光照。

- **P53**　通过 test_unity.py --agent-smoke 的 Save、Restore 两个独立 Unity 进程和 GLB 验证。共享同一导入 FBX 的左右实例，右件拉到 1.20 倍，写场景、改名、强制重导入并重开。原生 GlobalObjectId 与书签均能继续到 1.44 倍再撤销，左件保持不变。书签还会拒绝几何已变化的旧目标。1 个固定场景，未证明比已有原生绑定更能找对目标。

- **P54**　使用 python tools/benchmark_fbx.py --editor <Unity.exe> --radius-tasks <tasks.txt> --script-trials，清单按 P49 顺序，拉伸标记 stretch。共 56 条记录，59/59 Python 测试通过。两组脚本相同，保护组另给期望轴与独立逐顶点规则。原始几何标准直接组 13/25，保护组 9/25。barrel_03 直接组漏改，保护组拒绝。另行诊断发现 chair、building-a、building-f、building-skyscraper-b 的直接结果分别新损坏 1、2、26、4 个被三角面引用的法线或切线，保护组均拒绝。不能将数值退化直接等同于可见破损。3/3 反例均拒绝。每任务用总时长除实调次数后取中位数，含拒绝的直接组 0.36 ms、保护组 3.34 ms。基准因直接组误改按设计返回非零，未改变评分标准。

- **P54-02**　从 afc0e97 可复现原始脚本。两组同步改用正向缩放切线、逆转置缩放法线，原生脚本独立于包。56 条重跑记录中新增退化向量归零。两组半径均 4/11、拉伸均 9/14、反例均 3/3。直接组另有 11 个拒绝和 1 个漏改，保护组 12 个拒绝。两组均拒绝 piston-square、cabinetBed、desk、kitchenFridge、doorway 的整件拉伸，因含多个网格。合并中位数 0.36 对 2.81 ms，限本机、含拒绝。首轮故障修复后的回归，不能当作独立泛化。

- **P55**　用 P49 的 14 个 stretch 行单独运行 --radius-tasks <清单> --script-transfer。每件创建两个同名链接实例，指定其中一个实例内的首个 MeshFilter，偶数序号调换实例顺序。每件一次目标绑定，原生引用与角色均无需重写脚本，各通过 14/14、28 次撤销，执行中位数 0.247 和 2.564 ms，绑定代码耗时中位数 0.001 和 0.415 ms，未计人的判断时间。按固定顺序取件 7/14，另 7 次误选。两组用同源网格构建双对象，全部写入后故意验收失败，自写 Unity Undo 事务和 PreviewBatch 均恢复 14/14。首跑漏记目标侧初始 Prefab 位姿覆盖，原生组 Undo 引起 14 个输入不一致，补记双方初始覆盖后全新项目复验。Python 61/61 通过。

- **P55-02**　追加组直接采用 [FBX 工具](tools/benchmark_fbx.py) 的 6 个 INDUSTRIAL 样本及 P49 清单外文件名按 casefold 排序的 Furniture Kit 和 City Kit Commercial 各前 6 件。清单每行写 FBX 文件名去掉扩展名再加 stretch，分别跑 --script-trials 和 --script-transfer。18 个整件任务两组均 12/18，拒绝 ConstructionLight_Low、ConstructionLight、SamplesSpotlightModel、CeilingLamp_Lamp_01、bathroomCabinet、bathroomCabinetDrawer。指定单件时两组均 18/18，刻意拒绝后均恢复 18/18，按序号组误选 9/18。6 个编辑器资产曾用于其他验收，另 12 个只在此轮追加组使用。已核验同名书架右件升高 20%，左件保持，Undo 后选区内容和四视图 PNG 与修改前逐字节一致。最终 Unity 2022.3.62f3 EditMode 693/693，两个独立进程的 --agent-smoke 及 GLB 回读通过，Python 61/61。保留按原生漏改返回非零的配对测试。

- **P56**　基线 7724cb3，Unity 2022.3.62f3 既有 693/693 通过。本地独立 Unity 项目历史提交 4927f6a 修复终点检测，父版本 8747bbb。隔离导入两个版本的场景，在旧版同一静态网格上复放唯一变更，即触发盒宽度、深度与中心位置。旧书签仍解析，选区指纹未变，旧脚本预览实际写入了网格。撤销后原地镜像也仍解析。历史修复是真实的，跨版本沿用旧指令是本轮设计的重放，未声称原项目使用过 SceneReplay。另选公开项目的[水面缩放修复](https://github.com/UnityTechnologies/open-project-1/commit/e59989b5d268ef78fc6233bad8ae415e80193692)与[陶器碰撞体更换](https://github.com/UnityTechnologies/open-project-1/commit/49a55e688752c0e564982b05682da25d6b59784a)作为字段级对照，未复制项目模型。

- **P57**　旧代码新增 8 个碰撞体变更用例全部失败。将组件身份、启用、触发及 Box、Sphere、Capsule 的形状和 MeshCollider 网格纳入现有 UnitySelectionStamp 后，51/51 相关 EditMode 通过。本地历史场景重跑，旧票据抛出 shape.mesh.stale，未写网格。此项不判断触发范围的游戏逻辑是否正确。

- **P58**　同一历史场景触发器变化返回 collision，镜像返回 pose，恢复原值后继续解析。水面缩放比例、球体改盒体等变更加入跨进程回放。25 个对照用例修复后通过。两个独立 Unity 进程的 --agent-smoke 通过，覆盖根刚性移动、重启、旧记录降级和残缺字段。旧记录无碰撞与方向证据，须重新确认并保存。书签只针对选中网格所在对象的碰撞体和根内变换，不判断完整物理交互。

- **P58-02**　脚本预览的 focus 可传入仅含 bookmark 的对象。实际重启后先取得 ID，再替换已编辑的网格，旧证据在预览时返回 geometry，回调调用 0 次。恢复原网格后能续改至 1.44 倍并撤销。之前只传节点 ID 的路径继续按当前选择预览，无法确认历史意图。

- **P59**　两个独立 AI 会话按同一验收要求编写 [原生检查](tools/fixtures/NativeResume.cs) 和 [接入检查](tools/fixtures/CheckedResume.cs)，作者不看用例。原生组只用 Unity 与通用序列化，接入组获知可用接口。P57 的两个进程实测原生 25/25、接入 12/25，P58 保持两份客户端代码不变后均为 25/25。按去除空行和整行 // 注释的物理行数，原生 108 行，接入 40 行。包含花括号，未测工时或模型用量。首版接入成本还包括产品缺陷，不能直接将差额视为节省。python tools/test_unity.py --editor <Unity.exe> --agent-smoke 通过，701/701 EditMode 与两个新进程复验完成。

- **P59-02**　原作者继续用同一套 DirectStretch 写 [原生](tools/fixtures/NativeStretchTask.cs) 与 [接入](tools/fixtures/CheckedStretchTask.cs) 的一次性调用，新增 21 和 39 行。各自 6/6 通过，包括准备前、准备后改变碰撞体和替换等价网格。两步调用代码累计 129 和 79 行。独立本地历史重放中，正常应用撤销、准备前拒绝、应用前拒绝，两组均符合预期。额外在同一场景改名一个无关物件，接入组多拒绝 1 次。它是控制实验，非原项目事故。

- **P60**　新增无关改名用例在 P59-02 失败。仅对指定书签的单部件预览，在消费票据时复核原根与保存的证据，加上对目标子树的现场指纹。普通、角色和批量预览仍核验整个选区。修复后两进程恢复 25/25，延迟任务各 7/7。本地历史场景重跑，两组都通过正常编辑与单次撤销、触发器在准备前或应用前变化、无关物件改名后继续应用，共 4/4。无关改名一例减少一次误拒，未超过原生基线。

- **P60-02**　P60 票据已经复核证据，移除客户端同一检查后，延迟调用由 39 行缩到 34 行。测试直接读回触发器，避免只依赖被测指纹。701/701 EditMode，两个 Editor 进程 25 组续改对照与 14 次延迟执行、GLB 回读通过。行数口径沿用 P59，统计四份接入文件及相对 7724cb3 变化的 Editor 生产代码。未计测试与文档。

- **P61**　python tools/test_unity.py --editor <Unity.exe> --scene-history <按文件名排序的同一场景快照目录> 在一次性空工程按固定路径逐一导入。两个场景各取 Git 历史中修改该场景的全部版本，按 git log --reverse 顺序从 000 起编号。只测 Unity 自带可读网格和同物体的 Box、Sphere、Capsule 或无碰撞体。用四个非共面点在根坐标系的位移不超过 10⁻⁵、网格引用与碰撞形状相同判定等价。A 的 40 版共 1,656 对，另排除 63 条源观察，B 的 45 版共 5,495 对，排除 0。仅检查对象引用与归属时各漏 52 和 103，换回 7724cb3 的 UnitySceneFleet 复跑各漏 3 和 1。原生首版在 B 误拒 38 对，其中 37 对层级深度变化，27 对四点位移为零，11 对有容差内漂移。对照实现和接入实现首轮代码在本提交中冻结。数字是相邻快照的潜在继续编辑决策，不代表实际事故、用户请求或独立项目数。

- **P62**　独立原生作者在收到层级重排及容差反馈后将逐级哈希改为比较合成后的坐标基和原点，新增 29、删除 15 个非空非注释行。旧记录缺少姿态证据，需重建。保留的最小回归在 76605f9 原生版本上失败，修订后两组均通过。两个历史分别重跑，确认无误拒和漏检，端到端 --agent-smoke 与 --scene-history 联跑通过。701/701 EditMode、25 组跨进程决策、中性重组和 14 次延迟编辑均通过。

- **P62-02**　[调用与复验说明](Docs/AI/LiveModelEditing.md#repeatable-checks) 已更新。原生两份客户端 122 加 21 行，接入版 40 加 34 行。计入包内改动后还无法断言项目净收益。两个历史回放均未导入项目自有脚本、依赖和自定义 FBX，未验证游戏运行时、外部模型或用户标注是否正确。Python 62/62 与仓库校验通过。

- **P63**　[BoatAttack Water](https://github.com/Unity-Technologies/BoatAttack/blob/81f0cbf7f1a5eb937576948e3a4baffaa043f3b0/Assets/scenes/Testing/Water.unity)、[MRTK ElasticSystemExamples](https://github.com/microsoft/MixedRealityToolkit-Unity/blob/44805e6591e893dd1a3dda09a8a6ede69cb9cc36/Assets/MRTK/Examples/Experimental/Elastic/Scenes/ElasticSystemExamples.unity)、[RollingJump Stage2](https://github.com/seungin/RollingJump/blob/84725c247b3dfb039f5b813c661a2d3de8558a0a/Assets/Scenes/Stage2.unity) 分别记 A、B、C。独立原生作者可复用 NativeResume，接入作者可用 CheckedResume 和包内 API。要求以同一已保存的静态立方体为目标，对未知可信回调独立复核局部 Y 拉长 20%、底端固定、XZ、UV0、索引保持。失效书签才需要复核，脚本错误直接拒绝，用户变更不能被回退，正确结果一次性应用与撤销。每次编辑只允许运行一次回调。首版和每次修订用本机 UTC 时间，从首次读题标记至最后源码写入，不含调度、Unity 验收或等待反馈。每次失败反馈最多两轮。A 组通过首轮验收的原需求实现用于 [ML-Agents GridWorld](https://github.com/Unity-Technologies/ml-agents/blob/92ff2c26fef7174b443115454fa1c6045d622bc2/Project/Assets/ML-Agents/Examples/GridWorld/Scenes/GridWorld.unity) 复验。P62 基线 701/701，A、B、C 分别回放 5、7、2 个历史快照，64、582、15 对均通过原生与接入版续改检查。

- **P64**　首版读题至交付秒数，按原生 / 接入，A 37.406 / 15.520，B 36.661 / 16.444，C 35.122 / 15.987。各自实测 10 个用例，三组各 30/30，返工均 0 轮。每个项目均一次准备前失效返回 review、一次应用前失效拒绝、六种脚本错误直接拒绝、两次安全写入并单步撤销。三组各 3 个 review，未让人实际处理。单用例运行中位数 1.57 / 2.91 ms，包含捕获、准备和首次应用，不含场景加载和判分。两组共享的 Unity 启动和运行分别为 9.13、9.95、8.02 秒。题面相同，作者未按场景单独设计。保留 [A 组原生](tools/fixtures/NativeField.cs)、[A 组接入](tools/fixtures/CheckedField.cs) 和[判分器](tools/fixtures/FieldTrial.cs) 用于复验，B、C 临时答案仅保留测量数据。

- **P65**　首版零失败，所以没有修复轮次。让六位原作者各做一次新需求，依旧用隔离场景独立判分。A 沿 X 加长 10% 固定低端，B 沿 Z 居中减薄 20%，C 保持地板顶面向下加厚 20% 并联动原来贴合的 BoxCollider，额外验证自定义盒体在调用前要求复核。原生和接入版分别 10+10+11 全通过，需修复均为 0 次。A 的标记与写入在同一工具调用，双方用时均剔除。B 为 9.066 / 5.533 秒，C 为 10.758 / 27.883 秒。C 原生在已有提交逻辑中改了 +16/−4 行，接入版需在票据外组织联合撤销，+42/−9 行（不计空行、整行 // 注释）。两组各一次观测，不能推断长期维护成本。保留 C 的[联合撤销和重做回归](Packages/com.scenereplay.unity/Tests/Editor/UnityScriptEditTests.cs)，同类 EditMode 29/29。

- **P66**　A 组首版没有失败修订，固定的两份源码与首次交付逐字节相同，未使用 P65 变更版。额外校验撤销前源数据、变换、材质引用与碰撞体，读回法线、切线，恢复过期姿态后重试旧票据。A、B、C、D 各选一个内建 Cube，原生与接入各 40/40，其中迁移各 30/30。每组 8 次应用、24 次脚本拒绝、4 次准备前复核、4 次应用期拒绝。频数由判题设计决定。跨场景用例运行中位数 1.52 / 2.79 ms。D 另有 7 版场景、54 个相邻对，50 个可续改、4 个消失。四项目合计 715 对，两组均判对，703 对稳定、11 对消失、1 对姿态改变，另排除 385 次源观察。P66 的 Python 判分负例和全套 65 项测试通过。

- **P67**　[复验入口与统计口径](Docs/AI/LiveModelEditing.md#repeatable-checks)。三组原生 / 接入读题到首次交付合计 109.189 / 47.951 秒，中位数 36.661 / 15.987 秒。只汇总首写与变更均具备有效计时的 B、C，首次交付 71.783 / 32.431 秒，新需求修改 19.824 / 33.416 秒，两轮合计 91.607 / 65.847 秒。仅各一次采样，非连续工时，不能按使用次数累加首写差额。原生也可复用已有辅助代码。四仓库中两个来自 Unity-Technologies，均为公开场景副本上的指定任务，未安装其依赖，非四个客户的生产工单。没有实际人工审核，人工时间、等待、部署与长期维护成本未知。两组均无失败返工，不能估计节省的修复时间。

- **P68**　P65 联动需求原接入用时更长，且四仓库都有能复验的目标。新增单目标重载，沿用原来的网格提交和现场核验。默认、批处理均不改盒体。显式申请时，缺失、停用、触发器、复合基本形状或自定义尺寸与偏移在回调前拒绝，退化体积拒绝发票据。37/37 脚本 EditMode 通过，包含顶面固定、联合撤销重做、晚到形状变化与单次消费，未增加 MCP 工具。

- **P69**　三位独立作者从相应 A 首版改 GridWorld 的 sW，不看判分器。沿 X 增长 25% 固定低端并联动碰撞盒。顺序按原生 / P67 接口 / P68 接口，读题到交付 25.994 / 38.227 / 18.036 秒，首次 12 / 13 / 12 项通过（各 14 项）。判分器在准备后替换物理材质引用，三者都未拦截。只改接触偏移时原生和新接入也误放行。指的是未按要求拒绝网格写入。三者均一次返工，反馈到交付另计 7.114 / 7.871 / 8.713 秒，修复后 42/42。客户端修复新增/删除 3/0、2/0、12/1 行。包内针对这两例先复现 0/2，再将材质引用和接触偏移纳入现场核验，保留原持久书签格式。712/712 EditMode。两接入脚本改回各自首版，原生保留修复，复跑仍为 42/42。没有测试原地修改材质内容。

- **P70**　按 P68 筛选条件在四个最新快照复用同一 X 向加长任务，共 36 个目标。修复后的原生、两个未修订的接入脚本共 108/108 次编辑通过，均读回网格、碰撞体、单次撤销与重做。再分别注入迟到的物理材质替换和接触偏移变化，216/216 次正确拒绝并保留用户状态。D 已纳入调试，复跑包含原 sW。只是 36 个内建网格实例，不能当作 324 个独立任务。P68–P69 生产代码合计 +47/−9 行，不计空行和整行 // 注释。实现和维护耗时未摊销。Unity 2022.3.62f3 的 EditMode 712/712、两个进程保存恢复及 GLB 读回、D 的 --field-scene 20/20 均通过。P65、P69 的临时作者答案和外部场景不入库，常规测试保留关键行为。

## Delivery history

The sections below record earlier scope, acceptance tests and integration constraints. Use [Current work](#current-work) for the next task.

### Static Unity modeling acceptance scope

The following stages target editable static Unity hierarchies and FBX assets. The user-facing entry point is `scenereplay_agent`. See [usage, limits and verification](Docs/AI/NativeMCP.zh-CN.md).

| Stage | Scope | Verification |
| --- | --- | --- |
| P9-01 through P9-04 | Source-aware candidate ranking, bore/chamfer/fillet edits, repeat arrays and coaxial constraints | Compare correspondence, measured feature values, graph propagation, collision previews and original channels after Undo |
| P9-05 through P9-08 | Retained-region diagnostics, automatic tool selection, explicit follow-up context and wider benchmark | Check independent parameter readback, ambiguous targets, stale context and 21 separate FBX outcomes |
| P10-01 through P10-03 | Full goal preview, single-use tickets, stale state rejection and postconditions | Check model and asset changes, world lengths and protected subtrees. Roll back all changes on failure |
| P11-01 through P11-03 | Versioned recipes, isolated per-selection trials and optional atomic batches | Re-evaluate roles on another model, compare accepted and committed counts and verify one native Undo |
| P12-01 through P12-02 | Recover sampled beveled sections, run live integration and publish a repeatable acceptance command | Run `python tools/verify_modeling.py --help` for inputs. Test the pinned provider and local assets without redistributing them |
| P13-01 through P13-06 | Recover source-bound radial samples, capped and polar surfaces, stepped sections, offset shafts and swept handles | Check face orientation, channel layout, displacement and exact restoration on imported regions |
| P13-07 through P13-14 | Preserve materials, guard edits, add whole-profile goals, validate native tickets and enforce asset-level coverage | Exercise the local lamp and turntable via MCP. Require at least 61% verified industrial coverage and per-asset limits |

The stopping criterion is a verified and reversible editor workflow for this bounded set of model classes. Record unsupported regions and report source-triangle coverage separately from visual fidelity. Future expansion should be driven by failing representative models or measured workflow gaps. Assembly suggestions require mechanical review. No claim of arbitrary CAD or skinned-mesh reconstruction is made.

### Character modeling in the Unity Editor

| Stage | Scope | Verification |
| --- | --- | --- |
| P14 | Humanoid and name-based bone resolution, chain measurements, bind poses, skin weights, blend channels | Exercise ambiguous and broken chains, morph-only meshes and influences beyond the first four |
| P15 | Bilateral measurements, foot preservation, mirrored pose and expression edits | Compare baked vertices in world space, reject collapsed faces and stale tickets, undo as one group |
| P16 | Original clothed Humanoid with adjustable size and colors, weighted limbs, face and outfit, persistent Prefabs | Validate Avatar, joint motion, expression deltas, saved meshes and materials |
| P17 | Agent and native MCP integration, optional external rigged FBX and independent Editor reload | Compare source and edited Prefabs, limb lengths, joint rotations, morph weights and skin bindings |

This workflow targets an existing biped rig or the supplied procedural character. Animation retargeting, automatic skinning of arbitrary meshes and cloth simulation remain outside the verified scope.

### General Unity editing and visual feedback

All stages below are available through the Unity adapter or its companion tools. Keep external generation optional. Compare a suggested edit against the live selection before committing it. See the [agent examples](Docs/AI/NativeMCP.zh-CN.md) and [isolated verification command](tools/verify_modeling.py).

| Stage | Delivered capability | Verification |
| --- | --- | --- |
| P18 | Connected mesh edits by region, indexed selection or box | Test gradual falloff, seams, point-only joins and Undo |
| P19 | Surface brushes for grab, inflate, smooth and flatten | Check pinned boundaries and reject invalid displacement |
| P20 | Semantic hypotheses and routes for static FBX regions | Check ambiguity, structural evidence and actual hybrid IDs |
| P21 | Measured rims, polar caps, section cages and oval bent handles | Require 77% industrial edit coverage and per-asset floors. Check transported displacement and Undo |
| P22 | Ingest calibrated orthographic masks and extract silhouette constraints | Compare known projections, malformed inputs and fixed-frame residuals |
| P23 | Search supported geometry or local transforms | Re-evaluate each view on apply and roll back regressions |
| P24 | Head-to-body ratio and coordinated clothing morphs | Measure actual deformed vertices, chin and floor drift |
| P25 | Clean faces, orient neighbors and simplify planar detail | Test seams, hard edges, error bounds and rejection of unsafe edits |
| P26 | Per-slot UV, color and texture adjustments | Check shared vertices, source materials and persistence |
| P27 | Optional Meshy multiview bridge | Validate inputs and mock provider calls offline. Live generation needs credentials and credits |
| P28 | Ordered socket assembly with clearance and twist | Verify transforms, stale sockets and rollback |
| P29 | Filtered scene pages and batch placement | Check revision changes, large hierarchies and world gaps |
| P30 | Rank visual errors, step through alternatives and verify the winner | Test cancellation, stale scenes and an unchanged neighbor. Jobs live in one editor session |
| P31 | Estimate rendering cost and share identical meshes | Compare buffers, materials, collider bindings and reclaimed bytes |
| P32 | Async Python client for other agents | Exercise actual Coplay transport, paged reads, visual correction and explicit ticket application |
| P33 | Setup diagnostics and usage examples | Check package lock, editor version and optional provider installation |

The visual tests use silhouettes from calibrated views. They measure projected shape only. A region may be preserved verbatim when the solver cannot derive an editable representation. The benchmark reports this separately from the reconstruction score.

### Measured surfaces and multi-round editing

| Stage | Capability | Acceptance |
| --- | --- | --- |
| P34 | Bernstein volume deformation for raw static meshes | Check indexed faces, UV seams, collider sharing, Jacobian samples and one-step Undo |
| P35 | Discover and reconstruct local quadratic or cubic patches | Enforce maximum residuals, preserve boundary points and verify a local control edit on a real rock |
| P36 | Recover periodic relief with measured angular samples | Require consistent sector geometry and preserve the original indexed surface. The six-asset industrial gate is 77% |
| P37 | Isolate invalid faces, retain thin cage offsets, handle edge-on views and infer straight spans | Verify all 143 factory assets with a separate source-triangle denominator. Measure end-preserving length changes independently |
| P38 | Replan after each measured correction | Fix two different parts, replay the exact accepted changes and undo both together |
| P39 | Hold a camera out of the optimization | Reject an otherwise successful fit on conflicting independent evidence |
| P40 | Native MCP and Python approval workflow | Run a multi-part fit over real Coplay transport, then read back all views |
| P41 | Reproducible regression checks for complete external folders | Require the expected file count and compare profile and span coverage without double counting |

[Commands and results](Docs/AI/NativeMCP.zh-CN.md) distinguish model-level editability, source-triangle coverage and projected appearance. The factory collection was used to diagnose failures. A new independently sourced dataset is needed to measure out-of-sample performance. Do not extrapolate these results to arbitrary scanned surfaces or CAD models.

## Completed foundation

### Framework and generation foundation — Complete

- Schema, Core, Unity, and Low Poly package boundaries.
- Deterministic semantic definitions, styles, capabilities, templates, validation, and generation.
- Unity hierarchy adaptation, lifecycle-safe regeneration, cached materials, and Prefab-safe mesh storage.
- Semantic rigs, canonical Humanoid roles, runtime Avatar creation, and FBX Humanoid animation integration.

### LLM editing foundation — Complete

- Structured validation diagnostics — `56c82a3`.
- Deterministic semantic definition diffs — `3ed6c1e`.
- Atomic ShapePatch add/remove/move/update operations — `3a42cce`.
- Reversible ShapePatch transactions that produce inverse operations for deterministic undo.
- Patch JSON workflow — `960e53c`.
- Declarative Quality Gate and structural metrics — `c80c2d9`.
- Quality/Patch schemas and LLM correction loop — `3639fc6`.

### Image reconstruction boundary

General image-to-3D generation stays external. Calibrated view comparison and bounded fitting of an existing selection are part of the editing workflow. Verify independent views and geometry constraints before accepting a correction.

### Automation CLI — Implemented

- C# Editor bridge and Python document commands — `46fc66d`.
- Repository verification, Unity test orchestration, instance selection, reconnect handling, and Python tests — `9cd471d`.

On 2026-08-12 the connected Unity Editor completed all three first-party EditMode assemblies with 22/22 tests passing and no compilation errors. Python tests and repository validation also passed at that revision.

## Historical milestones

### M2 — Construction Pass System

Status: Done — [#3](https://github.com/TristinOrg/SceneReplay/issues/3). Commits `fb66be1`, `1ccdc22`; live validation `792eb37`.

Goal: build and review assets in deterministic passes rather than one monolithic generation.

Initial passes:

```text
Structure -> Primary Forms -> Secondary Forms -> Details -> Appearance -> Gameplay Semantics -> Final Quality
```

Deliverables include versioned pass plans, dependencies, completion state, per-pass patches, quality policies, resumability, and reports.

### M3 — Game Semantic Metadata

Status: Done — [#4](https://github.com/TristinOrg/SceneReplay/issues/4). Commits `b28ce6e`, `784d7f0`, `cf75cb1`; live validation `792eb37`.

Goal: make generated output directly useful as a game asset rather than only a model.

Original scope:

1. generic semantic anchors and sockets;
2. hand grips, weapon sockets, mount points, and interaction points;
3. damage zones and gameplay tags;
4. Foot IK and grounding markers;
5. collider rules;
6. LOD rules.

Core owns engine-neutral contracts and validation. Engine packages compile them into native components and assets.

### M4 — Semantic Template Library

Status: Done — [#5](https://github.com/TristinOrg/SceneReplay/issues/5). Commits `12cb22d`, `0cc90ba`; live validation `792eb37`.

Expand reusable templates only after the metadata foundation exists:

1. hair;
2. clothing and armor;
3. weapons and props;
4. buildings;
5. vehicles.

Each library must publish discovery metadata, bounded parameters, detail inventories, quality policies, representative presets, and tests. Low Poly remains the first implementation, not the framework identity.

### M6 — MotionForge boundary integration

Status: Done — [#7](https://github.com/TristinOrg/SceneReplay/issues/7). Commit `56cd954`; live validation `792eb37`.

SceneReplay continues to own rest pose, stable nodes, semantic rig roles, constraints, and transform targets. MotionForge should own engine-neutral motion intent/IR, tracks, keyframes, curves, composition, and serialization. Native adapters own playback, blending, IK, retargeting, and optimization.

Do not place complete animation formats or Unity Animator ownership in SceneReplay Core.

### M7 — Engine adapters and export

Status: Portable export scope done; Unity is the first engine adapter, followed by tested Three.js and Godot integrations. Maintain conformance for existing adapters. Adapter descriptor and hierarchy/transform conformance contract v1 are implemented in Core and Unity. Game-metadata capability and stable-node reference checks are part of the shared conformance validator, and Core verifies reversible semantic edits across authored-value and structural operations. Unity's native Prefab workflow now persists complete source metadata and supports compiling reversible semantic edits; EditMode coverage saves and reloads edited and restored Prefabs. Unity Prefab compilation and initial adapter conformance are implemented in `eb652b2` and `d431b7b`; self-contained GLB export in `94cd8b9`; the licensed external FBX/USD tool boundary in `c3863b3`; GLB validation and auditable converter profiles in `cc902cc` and `d9a7ae4`.

Original scope:

1. Three.js and Godot adapters now compile all eleven current Low Poly geometry types, preserve game metadata, and apply atomic semantic patches in standalone consumers; an Unreal adapter remains conditional on a real consuming project;
2. publish adapter setup guides and conformance fixtures for additional engine teams;
3. validate each engine's metadata and reversible edits through its native asset workflow;
4. export geometry-preserving GLB with stable semantic node metadata;
5. delegate FBX/USD conversion through an explicit, verified external toolchain.

### M8 — SceneReplay Agent and MCP

Status: Done — [#9](https://github.com/TristinOrg/SceneReplay/issues/9). Commit `a29d133` plus the earlier automation commits; live MCP validation `792eb37`.

Expose stable workflows only after their local APIs and Python orchestration are mature:

- capability and template discovery;
- validate, inventory, diff, patch, and quality operations;
- staged build execution and resumability;
- concise machine-readable results with bounded output.

MCP must remain a thin orchestration surface, not a second implementation of SceneReplay rules.

### Agent editing milestone

The first live workflow supports bounded selection queries, local name and transform previews, stale-edit detection and native Unity Undo for ordinary scene instances and SceneReplay models. See [the command guide](Docs/AI/LiveModelEditing.md).

Unity preserves bound field edits through regeneration, compares world bounds, stages semantic batch edits and previews conservative ground and support corrections. The Unity agent workflow now supports parametric mesh swaps, sparse profile updates, bounded context pages, disk checkpoints, contact inference, joint resize and fit, and live GLB export. Two separate Unity sessions exercise a Japanese Town edit and verify the restored GLB through `tools/test_unity.py --agent-smoke`.

### Conditional adapter and export work

1. only evaluate Unreal when a consuming project requires it; keep native LOD and mirrored-geometry gaps visible in the feature matrix until they have engine-native implementations;
2. validate metadata and reversible edits through each engine's native asset workflow;
3. run `validate-glb` with the Khronos validator and real consuming pipelines; local structural and external-command validation landed in `cc902cc`;
4. create a pinned converter profile from `Docs/converter-profile.example.json` before publishing FBX/USD artifacts; profile enforcement and reporting landed in `d9a7ae4`.
