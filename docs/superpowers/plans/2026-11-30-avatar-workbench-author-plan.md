# Avatar Workbench 作者端 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在现有 Avatar Workbench 中增加衣装作者端，完成受支持本体的独立版本生成、有限作者修正、可解释更新和独立衣装包交付。

**Architecture:** 保留现有装配核心，用小型作者端模块组织原资产引用、每目标生成基线和独立修正。Unity 写入串行，先生成候选，再通过受控事务更新稳定输出；预览本体与商品衣装严格分开。

**Tech Stack:** 现有 Unity Editor / C# / EditorWindow / Unity Test Framework；已有 MA 与 MochiFitter；Codex + 已配置 Unity MCP。锁定工程实际版本，不自动升级引擎，不新增服务端或付费依赖。

**Spec:** `../specs/2026-11-30-avatar-workbench-author-spec.md`

日期：2026-11-30｜计划版本：1.0｜状态：待执行，未实现、未跑软件测试。

## Global Constraints

- PC Only；在现有 Avatar Workbench 增量实现。
- 原生衣装复用作者/MA 安装；跨本体仅走源反向与目标正向 Profile 完备的 MochiFitter。
- 缺 Profile 标记不支持；禁止用猜测骨骼、缩放或新算法替代已约定路线。
- 原衣装、本体、Profile、第三方原包只读。生成、修正和导出使用本模块拥有的空间。
- 不重构原装配、菜单、PhysBone、Contact、动画核心；复用接口前先确认实际存在。
- Unity 资产写入逐目标串行；只读分析可以并行。任何 Unity API 不得放到任意后台线程运行。
- 不整工程备份；局部恢复只覆盖本次会变更的本模块文件及 `.meta`。
- 没有真实执行的测试不得报告通过。编译、逻辑、视觉、客户端验收分别记录。
- 测试与功能扩展只针对当前明确风险；不得每修一次小问题就重跑整个模型组合。
- 本计划授权目标是本地开发与验证；不含自动购买、商店发布、上传 VRChat 或对外分发付费素材。

## Review Focus

1. 共享 Mesh/Material 被意外写入，污染原资产或另一目标：由 Task 1/3 的 T02 覆盖。
2. 源、Profile、工具版本改变而旧缓存或旧验收仍被使用：由 Task 5 的 T12 覆盖。
3. 源更新与作者修正作用于同字段，或对象身份消失：由 Task 5 的 T05/T06 覆盖。
4. 转换失败、取消、重载后损坏已有效产物：由 Task 3/5 的 T07 覆盖。
5. 衣装包夹带本体、漏依赖或升级断 GUID：由 Task 2/6 的 T08/T11 覆盖。

## 1. 执行路线与阶段成果

| 顺序 | 任务 | 完成后能展示什么 |
| --- | --- | --- |
| Task 0 | 读取实际工程，绑定现有入口 | 一页集成映射和最小素材清单 |
| Task 1 | 原生单目标制作 | 真实窗口中选择、生成、预览一套衣装 |
| Task 2 | 提前跑通导出与重新导入 | 独立衣装包在消费者测试工程安装成功；达到 S1 |
| Task 3 | 第二目标与可靠生成 | 同衣装生成 A/B；受支持跨本体路线、重复执行、失败隔离 |
| Task 4 | 保存作者修正与定向预览 | A 的修正可恢复，B 不受影响；达到 S2 |
| Task 5 | 源更新、冲突、按目标重建 | 完成一次无冲突更新和一次有冲突更新 |
| Task 6 | 安装升级与客户端闭环 | 买家工程升级不丢引用，实际本地客户端检查；达到 S3 |
| Task 7 | 真实作者第二次使用 | 人工成本、返工和下一迭代决策；达到 S4 |

任务顺序按可检验成果推进，不按“先把所有架构写好”推进。估时在 Task 0 看到真实代码与素材后提供；此文不承诺固定开发天数。缺个别条件时继续独立工作，并清楚标记阶段未通过。

## 2. 实际路径与文件职责

本次计划未读取到当前仓库源码。以下是新增文件的建议相对路径，不是对现有路径的断言。

Task 0 必须把 `PKG` 解析为现有 Unity 插件/包根目录，`TESTS` 解析为其 Editor 测试目录，将映射写入 `docs/author-workbench/integration-map.md`。已有等价文件则增量修改，不复制第二套框架。原有窗口接入点也在该文件记录准确路径、类名和方法签名。

| 建议文件 | 单一职责 |
| --- | --- |
| `PKG/Editor/Authoring/AuthoringModels.cs` | 产品、目标、构建/修正/导出 DTO 与状态枚举 |
| `PKG/Editor/Authoring/AuthorProject.cs` | 可持久化项目配置与版本迁移入口 |
| `PKG/Editor/Authoring/AuthoringService.cs` | 对 UI 与 MCP 暴露同一套操作入口 |
| `PKG/Editor/Authoring/AuthoringWindow.cs` | 现有窗口中的作者端视图或轻量子窗口 |
| `PKG/Editor/Authoring/Integration/ExistingAssemblyBridge.cs` | 调用实际已有的 MA/MochiFitter 装配路径 |
| `PKG/Editor/Authoring/Generation/AuthorBuildRunner.cs` | 串行作业、候选、提交、局部恢复与稳定资产映射 |
| `PKG/Editor/Authoring/Updates/AuthorPatchStore.cs` | 独立修正保存、对象定位与合法类型检查 |
| `PKG/Editor/Authoring/Updates/AuthorPatchMerger.cs` | 旧基线/新基线/作者修正的合并与冲突 |
| `PKG/Editor/Authoring/Preview/AuthorPreviewController.cs` | 临时预览、相关姿势、截图与恢复 |
| `PKG/Editor/Authoring/Export/AuthorPackageExporter.cs` | 精确清单、稳定 GUID、独立衣装包与依赖说明 |
| `TESTS/Authoring/AuthorCoreTests.cs` | 路由、隔离、幂等、事务 |
| `TESTS/Authoring/AuthorUpdateTests.cs` | 修正、冲突、失效与增量 |
| `TESTS/Authoring/AuthorExportTests.cs` | 包资产清单与升级身份 |
| `TESTS/Authoring/AuthorIntegrationTests.cs` | 本地真实素材集成测试；缺资源显式标阻塞 |

如果现有 asmdef 已覆盖相应 Editor 与测试范围，直接复用；需要新增时再创建 Editor/Test asmdef。只为测试加入必要引用，不建立新的运行时服务体系。

### 2.1 资产与证据位置

- 项目与修正：`Assets/AvatarWorkbenchAuthor/Projects/{ProductId}/`。
- 稳定生成结果：`Assets/AvatarWorkbenchAuthor/Generated/{ProductId}/{TargetId}/`。
- 候选与本次作业资源：单独拥有的 Staging 目录，禁止指向源资产；最终不能被商品引用。
- 事务恢复资料：工程 `Assets` 外的模块工作目录；只包含本次触及的生成文件。
- 本地导出：`Artifacts/AuthorWorkbench/{ProductId}/{ReleaseVersion}/{TargetId}/`。
- 测试日志与截图：`Artifacts/AuthorWorkbench/Evidence/{RunId}/`。
- 续跑记录：`docs/author-workbench/PROGRESS.md`。

若仓库已有输出规范，采用原规范并记录映射。ProductId/TargetId 为持久化生成的安全标识，不能直接把用户显示名称拼成文件系统路径。

### 2.2 最小接口合同

下面是新增模块的接口合同，不是现有第三方 API。可以适配到原有命名风格，但必须同步更新全部调用与测试。

```csharp
ValidationResult Validate(AuthorProject project, string targetId);
BuildJob StartBuild(BuildRequest request);
ValidationResult AcceptManualOutput(string jobId, UnityEngine.GameObject outputPrefab);
void SavePatches(AuthorProject project, string targetId, AuthorPatchSet patches);
PatchMergeResult CompareUpdates(AuthorBuildManifest previous,
    AuthorBuildManifest candidate, AuthorPatchSet patches);
ExportResult ExportPackage(ExportRequest request);
```

| 类型 | 本计划要求的含义 |
| --- | --- |
| `ValidationResult` | CanGenerate、路线、可定位的 Issues、缺失资源、实际转换能力 |
| `BuildRequest` | Project、TargetId、构建原因；调用者不能任意传入可写绝对路径 |
| `BuildJob` | JobId、TargetId、Status、Progress、CancelRequested、Result；返回后由 Editor 主线程作业器推进 |
| `BuildResult` | 成功/失败/待人工、实际输出引用、输入/产物指纹、Issues |
| `AuthorPatchSet` | 见规格中的独立修正模型 |
| `AuthorBuildManifest` | 规格中的 BuildManifest；使用此统一代码名 |
| `PatchMergeResult` | 可重放条目、已满足条目、冲突、失效定位；有未解决冲突不得自动覆盖有效版本 |
| `ExportRequest` | Project、TargetId、ReleaseVersion；版本字符串需验证，不能作为任意路径 |
| `ExportResult` | 本地包路径、实际包内清单、依赖说明、指纹、Issues、是否只是测试候选 |

`StartBuild` 不代表构建已完成。UI 和 MCP 必须读取作业结果，不得把“作业已提交”报告成“衣装生成成功”。缺真实转换入口时不能用 mock 返回成功。

`AcceptManualOutput` 消费既有等待作业：检查指定输出可读、当前输入指纹未变，复制/映射为本作业候选后恢复同一作业。它不会自行选择第三方目录的最新文件，也不会移除人工转换来源标记。

## 3. 逐任务执行

### Task 0 — 确认实际基线与最短通路

**Files:** Read 现有 `AGENTS.md`、包定义、Unity `ProjectVersion.txt`、装配和窗口入口；Create `docs/author-workbench/integration-map.md`、`PROGRESS.md`。

**Interfaces:** 产生 `PKG/TESTS` 实际路径、现有装配函数/工具调用、测试命令、素材引用和输出写入范围，供所有后续任务使用。

- [ ] 读取当前分支/提交、未提交修改与相关指令。保留用户现有改动，不重置或切回历史 tag。
- [ ] 找到原生装配、跨本体转换、菜单安装、预览与测试入口；记录实际签名/工具 schema，而不只记名称。
- [ ] 若没有找到实际仓库或 Unity 工程，一次性说明缺少的路径；不要依据本文建议目录另造一个冒充旧项目的仓库。可继续资料与数据模型设计，但集成任务保持 Blocked。
- [ ] 检查实际 Unity、SDK、MA、MochiFitter、MCP 版本与模式。MochiFitter 未装时原生路线仍可开发。
- [ ] 读取现有资产，选择 A＋衣装 C 的原生样例；找到 B 及 A→B 所需 Profile。缺项一次列清，不为凑样例下载或购买素材。
- [ ] 在现有流程中做一次最小原生生成观察，确认原有结果和写入目录；若原流程本身失败，保留错误基线，先处理直接阻塞再集成。
- [ ] 确认跨本体入口的自动化能力：真实可调用、稳定人工步骤、或不可用。不能只凭商品页推测 API。
- [ ] 记录准确测试运行方式，创建不超过一页的集成映射，开始 Task 1。文档增补可作一次小提交，但不为只读探查编写无意义测试。

**门槛：** 能回答“复用哪里、改哪里、素材是什么、输出写哪里、怎么验证”。本轮未提供源码与素材，因此此任务不可省略。

### Task 1 — 原生单目标的可运行闭环

**Files:** Models、AuthorProject、Service、Window、Bridge、Runner 的最小实现；`AuthorCoreTests.cs`。

**Interfaces:** 消费 Task 0 的原生装配入口；实现 `Validate`、`StartBuild`；产生持久项目和独立目标输出。

- [ ] 先写 `NativeRoute_UsesExistingAssembly` 与 `Build_DoesNotMutateInputs`。断言原生路线未调用跨本体转换；原衣装、本体及相关 `.meta` 在操作前后不变。
- [ ] 运行这两项，确认失败来自未实现功能而非测试素材损坏；补最小实现后再次运行。
- [ ] 实现 AuthorProject 保存与重新打开；ProductId/TargetId 创建一次后不因重命名而变化。
- [ ] 实现原生 Bridge：在受控目标副本上调用已有安装入口，结果保存为独立衣装资产。需要修改的共享对象先复制到目标范围。
- [ ] 接入真实窗口：源衣装、目标本体、生成按钮、进度和结果。缺字段时给具体原因；无需先搭完整设计系统。
- [ ] 对同一输入生成两次，确认没有重复衣装实例、菜单或组件；若指纹相同且产物完好，第二次可以直接复用。
- [ ] 打开真实预览，做一个与衣装相关的动作，保存 1–2 张必要截图和实际输出位置。编译通过不能替代这个步骤。
- [ ] 运行本任务测试与已有原生装配冒烟测试；通过后提交本任务代码，并进入 Task 2。

**门槛：** 用户能在 Unity 中选择自己的原生衣装，得到可预览的独立结果。只生成空 Prefab、假截图或模拟对象不算完成。

### Task 2 — 提前验证独立衣装包可安装

**Files:** Exporter、Service 导出入口、Window 导出状态；`AuthorExportTests.cs`。

**Interfaces:** 消费 Task 1 输出；实现 `ExportPackage`；产生本地 `.unitypackage`、`ExportManifest` 和安装说明。

- [ ] 写 `Export_ExcludesAvatarAndTestSentinels`：在本体/测试资源放可识别哨兵，断言实际导出包没有它们，同时本商品必要资产确实在包中。
- [ ] 写 `Export_RejectsUndeclaredExternalReferences`：未声明外部依赖或预览场景引用必须阻止“可交付”状态。
- [ ] 实现从独立衣装根出发的依赖分类，形成显式文件列表。不给 `ExportPackage` 传整个 Assets 文件夹，不用 `IncludeDependencies` 自动扫入所有依赖。
- [ ] 输出包含版本、目标、依赖和安装步骤的简短说明；本体、Profile、测试场景、作者端配置不进入商品包。
- [ ] 建一个可复用的消费者测试工程，版本与开发工程一致，只安装声明的依赖与作者已有目标本体；导入包并按买家步骤安装。
- [ ] 检查 Missing Script、缺材质、丢引用和场景对象引用，执行本地 SDK 构建或其可用验证入口。缺 SDK/环境明确标 Blocked。
- [ ] 保存实际导出包清单、导入结果和一张安装后的截图；运行两项测试，提交。

**门槛 S1：** 独立包在消费者工程能安装。若只在开发工程里正常，不能进入“商品交付已完成”。这一步必须早做，以免后续功能都建立在错误导出结构上。

### Task 3 — 第二目标、Profile 路线与可靠重试

**Files:** Bridge、Runner、Models、Service、Window；`AuthorCoreTests.cs`、`AuthorIntegrationTests.cs`。

**Interfaces:** 扩展 `Validate` 与 `StartBuild` 支持明确的第二目标；保持同一作业接口和每目标输出身份。

- [ ] 写 `Route_MissingProfile_BlocksBeforeMutation`：源缺反向数据、目标缺正向数据分别失败；不是简单检查“存在名为 Profile 的文件”。
- [ ] 写 `Targets_AreIsolated`：改变 A 专属材质或对象，源与 B 不改变。只读共享纹理可以复用，写操作必须先分离。
- [ ] 写 `RepeatedBuild_IsSemanticallyIdempotent`：两次及一次失败重试后，稳定对象、组件/菜单数和关键引用一致。忽略时间戳，不比较压缩包字节是否完全相同。
- [ ] 写 `CancelledOrFailedJob_PreservesLastGoodOutput`：在候选生成与提交边界注入失败，旧有效输出和旧导出包仍可用。
- [ ] 实现按目标的串行队列与状态。一个目标缺依赖或失败，其他独立目标可继续；第二次点击不能启动重叠写入。
- [ ] 用已确认的 MochiFitter 入口生成 B。记录输入、Profile、工具版本与真实输出；只能人工触发时保留 NeedsManualStep，不能宣称全自动跨本体通过。
- [ ] 若采用人工步骤，提供“选择转换结果并继续”及 `AcceptManualOutput`；写 `ManualOutput_RejectsStaleInput_ResumesValidJob`，验证旧输入结果被拒绝、有效指定结果能恢复后续处理。
- [ ] 完成候选提交与本模块局部恢复。关闭/重载后发现未完成作业，给出恢复或丢弃候选的准确状态，不清理第三方全部输出。
- [ ] 在真实 A/B 上检查同一衣装及必要动作；跑相关自动测试，提交。

**门槛：** A/B 真正各自生成且重复执行稳定。借助人工入口完成时标为“含人工转换步骤的双目标闭环”；缺 Profile 或连人工结果都不可获得时，跨本体项保持阻塞。全自动状态单独记录。

### Task 4 — 保存作者修正与定向预览

**Files:** PatchStore、PreviewController、Models、Window；`AuthorUpdateTests.cs`。

**Interfaces:** 实现 `SavePatches`；产生目标专属 `AuthorPatchSet` 与带指纹的视觉记录。

- [ ] 写 `SavedPatch_ReplaysAfterReopen`：A 袖口 localPosition.x 从 0 改为 0.01，保存、关窗/重新加载后仍得到 0.01；B 仍为原值。
- [ ] 写 `UnsupportedMeshEdit_IsNotClaimedReplayable`：任意拓扑/权重改动不能被包装成已支持的属性补丁。
- [ ] 实现规格限定的 Transform、已有 BlendShape、材质覆盖和有限菜单修正；同一属性再次编辑更新条目，不能叠加偏移。
- [ ] 保存对象稳定身份、旧基线值、作者值及结构指纹。材质编辑前复制到目标专属位置；清除修正后能回到生成基线。
- [ ] 基线与应用修正后的最终产物分开保存；预览/导出取最终产物。保存或清除修正使旧最终产物过期，重建后再导出；验证导出的袖口确实为修正值。
- [ ] 复用现有圈选/定位能力；若尚不存在，先允许从场景选中对象＋属性面板保存，不另建一套自动网格雕刻器。
- [ ] 预览控制器用临时副本，动作结束恢复姿势。对每目标的修改前后固定机位；跨目标采用相同姿势和取景规则，不改变本体 Scale 冒充适配。
- [ ] 为当前衣装选择 3 个以内必要姿势；通常双目标最多 6 张对照图。增加姿势必须对应具体风险。
- [ ] 运行修正持久化和隔离测试；真实检查袖口/领口等被改部位，提交。

**门槛 S2：** 作者完成一次可保存、可恢复、只作用于目标 A 的修正。导出或重开窗口后丢失修正不得通过。

### Task 5 — 源更新、冲突与按目标重建

**Files:** PatchMerger、Runner、Service、Window、Models；`AuthorUpdateTests.cs`。

**Interfaces:** 实现 `CompareUpdates(previous, candidate, patches)`；构建只更新受影响目标，产生冲突列表与新的验收指纹。

- [ ] 写 `UnchangedSourceField_PreservesAuthorPatch`：O=0、N=0、U=0.01，合并后为 0.01；源其他字段更新正常进入产物。
- [ ] 写 `SameFieldChange_ProducesConflict`：O=0、N=0.02、U=0.01，必须产生一条准确冲突，不覆盖旧有效结果。
- [ ] 写 `SourceAlreadyContainsPatch_ResolvesWithoutConflict`：O=0、N=0.01、U=0.01，采用新值，不重复应用修正。
- [ ] 写 `MissingOrAmbiguousBinding_RequiresReview`：删除/重命名被修正对象或产生定位歧义，不绑定到相似对象。
- [ ] 写 `ChangedProfileOrAdapter_InvalidatesBuildAndReview`：即使配置名称不变，Profile 内容或适配器版本改变，也不能复用旧构建/通过记录。
- [ ] 写 `InputChangedDuringBuild_DoesNotCommitStaleCandidate`：构建前后输入指纹不同，候选不提交为当前成功版本。
- [ ] 实现规格中的三方比较。只对支持类型重放；网格、骨架、属性类型不兼容保留旧结果并标 NeedsReview。
- [ ] 用未应用修正的 O/N 做比较，再把合并后的修正应用到另一份最终候选；断言上一轮应用的 U 不会污染下一轮基线或被重复应用。
- [ ] 实现每目标完整输入指纹。A 的独立修正只使 A 失效；共享源变更可能使 A/B 都失效。第一版按目标保守重建，不做复杂的网格局部计算缓存。
- [ ] 冲突界面同时显示旧基线、新值、作者值和对象定位，提供“保留作者值”“采用源值”“打开手动修正”。选择后重建该目标，建立新的基线记录。
- [ ] 验收记录绑定输入和产物指纹；任一相关变化后回到待检查，不能沿用绿色标记。
- [ ] 使用真实 V1/V2 衣装完成一次材质或菜单等无冲突更新，以及一次明确属性冲突。检查修正和旧包保留，运行相关测试，提交。

**门槛：** 无冲突更新保留修正；冲突可以解释和解决；新增结构问题不被静默吞掉；未受影响目标可复用。对共享源变化重建所有受影响目标是合理的，不强求虚假的“只重建一个”。

### Task 6 — 买家升级、客户端验收与开发交付

**Files:** Exporter、Runner 的稳定身份与恢复补充；`AuthorExportTests.cs`、`AuthorIntegrationTests.cs`；用户安装说明。

**Interfaces:** 消费 S2/S3 生成物；输出同产品/同目标可升级的 V1、V2 包和按层次区分的测试结果。

- [ ] 写 `Upgrade_PreservesGuidAndConsumerReference`：消费者工程装 V1，场景引用其 Prefab 及一个语义未变的子对象，再装 V2，原引用仍解析，更新内容生效，无重复第二套衣装；同时检查对应 local file ID，不只检查文件 GUID。
- [ ] 写 `ExportFailure_DoesNotReplaceValidPackage`：导出失败或取消，前次有效包及其清单保持不变。
- [ ] 验证同发行版本同指纹复用、不同指纹拒绝覆盖；产生修改后的包需使用新版本，避免现有版本内容被静默替换。
- [ ] 核实候选到稳定输出的资源映射。禁止靠删除所有输出再重建获得“成功”；必要时修复事务与映射后重跑 T07/T11。
- [ ] 在消费者工程真实重复安装与升级，检查脚本、材质、骨骼绑定、关键菜单，以及本体哨兵未混入商品包。
- [ ] 进行一次本地 VRChat Build & Test：穿戴、关键开关、相关动作。仅修改同步逻辑时追加联机检查；其他玩家可见性不能由本地测试推断。
- [ ] 复用既有验收组合：一个基准模型、五件衣服、一个插件、一套妆容、三个道具，在适用的集成/发行门禁中跑一次；不在每个小改后重做该组合。若仓库已有更具体且仍有效的门禁，照其执行。
- [ ] 汇总 Passed/Failed/Blocked/NotRun。素材或客户端缺失时交付开发候选，明确缺少哪项；禁止把“预计可用”改成“测试通过”。
- [ ] 提交代码和本模块文档；交付窗口入口、示例配置、V1/V2 包位置、安装/升级步骤、测试结果与少量关键截图。

**门槛 S3：** 软件的关键闭环真实完成。S4 的作者收益试用另行记录，不由单元测试代替。

### Task 7 — 真实作者第二次使用与迭代取舍

**Files:** `docs/author-workbench/pilot-results.md`，仅记录实际观察；必要缺陷进入当前任务记录。

**Interfaces:** 输入一位自愿试用作者的真实任务；输出继续、收缩或暂缓的决策。联系作者或发送文件必须由用户授权，Codex 不自动对外联系。

- [ ] 同一作者、相同交付标准，记录原流程一次制作或更新的人工作业时间；已有可靠记录可复用，不必为计时故意重复昂贵工作。
- [ ] 工具流程记录人工操作、机器等待、工具引起的返工、一次性配置。不能只报告机器运行时间。
- [ ] 完成第二次真实制作/更新，观察是否主动复用，以及仍然最费工的步骤。
- [ ] 计算含返工的人工节省率；将首次设置单列，同时估算还要几次重复任务才能抵消首次设置成本。
- [ ] 按第 7 节的迭代规则选择下一项功能，避免在一个案例未跑通前扩充十几个本体。

**门槛 S4：** 有真实第二次使用记录。暂时没有作者时写“待试用”，保持开发结果可用，不伪造用户验证。

## 4. 测试执行方法

### 4.1 四层检查分别报告

| 层次 | 证明范围 | 运行时机 |
| --- | --- | --- |
| 编译/静态检查 | 新代码、接口与依赖可编译 | 每个代码任务 |
| EditMode 自动测试 | 状态、引用、合并、隔离、幂等与恢复 | 修改对应逻辑时跑相关组；阶段完成跑本模块组 |
| Unity 定向视觉 | 指定真实资产、姿势、开关的外观 | S1、S2、S3 的实际产物及受影响部位 |
| VRChat 本地客户端 | 本次实测模型在客户端的本地行为 | S3；涉及客户端行为修复时补测对应项 |

只有确实修改网络同步时追加联机检查。没有渲染环境时，不能用自动截图脚本执行成功来代替看过真实画面。

### 4.2 最小资产集与受控版本

| 样例 | 要求 |
| --- | --- |
| 本体 A | 已有本地工程，衣装 C 原生支持 |
| 本体 B | 已有本地工程，存在 A→B 的完整可用 Profile |
| 衣装 C v1 | 一套基线可用衣装，至少一个关键菜单和实际动态部位 |
| C v2-clean | 修改一个公共材质/菜单字段，避开作者修正字段 |
| C v2-conflict | 修改作者已覆盖的同一字段 |
| C v2-structure | 删除或改名一个补丁定位对象，仅用于受控测试副本 |
| 合成样例 | 自制最小 Mesh/Material/Prefab，用于 CI 的隔离、恢复和导出哨兵测试 |

受控变体只在测试副本制作，不修改作者真实原稿。付费模型、衣装、Profile 不提交开源仓库；测试资产的本地 GUID/路径配置不随商品分发。缺真实资产时合成样例可以验证逻辑，不能证明真实转换效果。

### 4.3 统一的 12 项高价值验收

| ID | 用例 | 必须成立的断言 | 归属 |
| --- | --- | --- | --- |
| T01 | 路线和依赖 | 原生走已有 MA；受支持跨本体走实际 MochiFitter；缺 Profile/依赖在写入前给原因 | Task 1/3 |
| T02 | 原资产与 A/B 隔离 | 原资产及 `.meta` 不变；A 修改不污染 B；写入对象归目标所有 | Task 1/3/4 |
| T03 | 重复生成 | 两次生成及一次重试后无重复骨骼/组件/菜单，稳定引用不变 | Task 1/3 |
| T04 | 无冲突更新 | 公共更新进入受影响目标；A 修正保留；B 不获得 A 修正 | Task 5 |
| T05 | 同字段冲突 | 精确列出旧值/新值/作者值，未解决前不覆盖有效结果 | Task 5 |
| T06 | 结构变化 | 缺失/歧义绑定进入 NeedsReview，不能静默套到相似对象 | Task 5 |
| T07 | 失败/取消/重载 | 上次有效结果与包完整；不提交半成品；重试不叠加 | Task 3/5/6 |
| T08 | 干净导入 | 实际包清单不夹带本体；声明依赖安装后引用完整，可安装构建 | Task 2/6 |
| T09 | 实际视觉 | 指定姿势/部位无本轮新增明显穿模、悬浮、错位或修正丢失 | Task 1/3/4/5 |
| T10 | 客户端闭环 | 实际本地穿戴、开关、动作符合当前范围；记录已跑内容 | Task 6 |
| T11 | 消费者升级 | V1→V2 后原场景引用仍有效，GUID 稳定，无第二套重复资产 | Task 6 |
| T12 | 缓存/验收失效 | Profile、源依赖、适配器/修正改变会失效；构建中输入变更不能提交旧候选 | Task 5 |

T09 的“无新增问题”以有效基线对照。工具不能自动判断所有美术质量；模型截图或视觉模型结论只辅助定位，作者仍需确认指定部位的结果。

### 4.4 运行命令与证据

优先使用 Task 0 确认的既有 Test Runner/MCP 测试入口。不能在已被 Unity 打开的同一个工程上再启动批处理实例。

如使用关闭状态的测试工程，下列为 PowerShell 命令模板；三个路径变量由 Task 0 的实际结果赋值：

```powershell
# $AwbUnityEditor：匹配工程版本的 Unity.exe 完整路径。
# $AwbTestProject：关闭状态的测试工程路径。
# $AwbEvidence：本次证据输出目录。
& $AwbUnityEditor -batchmode -projectPath $AwbTestProject `
  -runTests -testPlatform EditMode `
  -testFilter "AvatarWorkbench.Authoring.Tests" `
  -testResults "$AwbEvidence/editmode.xml" `
  -logFile "$AwbEvidence/unity-editmode.log"
```

实际命名空间若因原仓库规范调整，必须同步修改过滤器。每次读取 XML 中实际执行数和失败数；“进程退出为 0”或“执行 0 个测试”都不是通过。图形/截图检查使用真实图形环境，不用无图形运行结果替代。

证据保留：实际运行命令/入口、结果 XML、有关错误日志、输入/产物指纹、必要截图。聊天只给简短结果卡，不粘贴全日志。

## 5. Codex 的开发与自动修复循环

每个有实质逻辑的任务：写最小失败用例 → 运行确认失败原因 → 实现 → 跑相关测试 → 查看必要真实效果 → 提交 → 下一任务。文案、布局小改不额外建立镜像实现的测试。

遇到失败先分类：

| 类型 | 下一步 |
| --- | --- |
| 本轮代码缺陷 | 固定复现，修一个原因，跑该用例与直接相关回归 |
| 原资产基线缺陷 | 标记原有问题；只有阻塞当前样例时做定向处理，不泛化为新功能 |
| 缺插件/Profile/模型/客户端 | 标 Blocked，说明最少缺项，继续独立工作 |
| 已约定不支持的输入 | 显示不支持，保留工程，不通过扩展算法消除提示 |
| 工具调用/API 不存在 | 回到实际版本接口；不能反复发送猜测调用或模拟成功 |

同一错误连续两次且没有新证据时，停止盲目重试，检查日志、输入和调用边界；有新根因假设后再继续。不能删除断言、吞掉异常、清理用户资源或换掉真实素材来把测试变绿。

测试通过且当前风险已覆盖就进入下一阶段。新增测试必须指出尚未排除的具体风险，不做无期限边界扫描。

## 6. 并行、成本和续跑

- 主代理负责集成、任务进度和唯一 Unity 写入通道。
- 可并行委派：只读代码调查、独立测试设计、导出清单审查。若两个任务会编辑同一模块，顺序执行或明确分配文件所有权。
- 沿用用户已有模型、推理强度和多代理开关；未配置时使用当前会话配置，不擅自增加大量子代理。
- 每个阶段结束提交一次有意义的变更；已有仓库提交规则优先。不为每个观察建立提交。
- 不把商业素材、Library 缓存、大日志或整个 Unity 工程加入 Git。
- `PROGRESS.md` 记录当前任务、实际提交、测试结果、阻塞、下一步和产物位置；新会话先读它，再查看 Git 差异，继续未完成项。
- 不重复读取全部素材与全部日志；根据修改范围重读。既有验收结果必须匹配输入/代码版本后才能复用。

每阶段结果卡固定为：

```text
阶段：S2 / Task 4
已完成：……
入口：Unity 菜单或窗口的实际路径
测试：编译……；EditMode……；视觉……；客户端 NotRun
产物：实际 Prefab / 包 / 截图路径
未解决：目标 B 缺……；不影响……
下一步：Task 5，验证源更新后修正保留与冲突
```

## 7. 产品迭代规则

### 7.1 记录什么

对同一作者、同一类任务和相同交付标准，分别记录：

- 人工操作时间：查找、点击、设置、检查、手工修正。
- 机器等待时间：导入、编译、转换、导出。
- 返工时间：因工具错误或更新冲突额外投入；归入相应人工/等待项，避免重复计数。
- 首次设置时间：安装与初次建立项目/Profile/修正，不藏在“之后很快”的结论里。
- 第二次任务是否愿意继续使用；为什么。

人工节省率 =（原流程人工时间 − 工具流程人工时间，后者包含返工）÷ 原流程人工时间。

若每次任务节省的人工分钟数为正，首次设置的人工分钟数 ÷ 每次节省分钟数，可作为抵消首次设置成本所需重复次数的粗估。它是同一试点的测量结果，不外推成市场平均。

### 7.2 用结果决定下一版

以下是试点内部决策目标，不是研究证明的行业门槛：

| 观察 | 决策 |
| --- | --- |
| 第二次任务人工时间减少约 30% 或以上，质量无新增问题，作者愿意继续使用 | 扩到第三个本体或第二套衣装；一次只增加一个变化因素 |
| 节省不足 30%，但最大的重复步骤有明确可自动化方案 | 只改该步骤，再测一次同类任务 |
| 两次真实任务几乎不省人工，或返工抵消收益 | 收缩功能；检查是否只剩打包价值，不继续扩平台/本体数量 |
| 时间主要耗在人工塑形/权重，而现有路线无法改善 | 保留制作辅助定位，暂停宣称“适配生产工具”；不临时启动万能拟合研发 |
| 作者仍绕回原流程 | 找到绕开的具体步骤，优先修完成任务的障碍，再做界面精修 |

### 7.3 后续功能的顺序

1. 先修独立生成、更新保留和消费者安装中的真实问题。
2. 再支持已验证作者反复使用的更多修正类型。
3. 再扩大少量明确支持的本体与衣装类别。
4. 最后考虑批量商品展示图、更多模板和发布辅助。

没有真实第二次使用数据前，不做云素材库、交易市场、自动销量分析、跨平台优化、通用蒙皮或自动雕刻。它们不属于当前执行任务。

## 8. 完成与交接

### 开发候选必须具备

- [ ] 实际可运行的作者端入口与使用说明。
- [ ] 一个可重开的 AuthorProject，以及实际 A/B 产物或明确的单路线支持声明。
- [ ] 有限作者修正可保存、恢复、清除，并与源更新按规则合并。
- [ ] 同字段冲突、结构变化和缺依赖能准确显示，旧有效结果保留。
- [ ] 本地独立衣装包、精确清单、安装与升级说明。
- [ ] 12 项测试逐项有真实状态；没跑/阻塞与通过分开。
- [ ] 没有混入目标本体、测试素材、Profile 或未确认可分发的第三方原资产。
- [ ] Git 差异、提交、产物路径和 PROGRESS 可供下一次会话续跑。

### 对外发行就绪还必须具备

- [ ] 适用素材/工具/Profile 的发行范围已由实际资料确认。
- [ ] 真实双目标、干净工程安装/升级、本地客户端及适用既有回归通过。
- [ ] 作者已确认指定姿势/开关下的商品质量。

本计划本身不授权自动上传或销售。软件开发完成、发行验收完成、真实作者收益验证完成是三个不同结论，不能合并成一句“全部完成”。

## 9. 自查与引用

执行前阅读配套规格中的 R1–R6 官方资料，并以安装版本为准。计划编写阶段已对照 MA 分发/装配文档、MochiFitter 作者资料、Unity 依赖与导出 API 检查边界；当前仓库接口与真实资产仍须 Task 0 核实。

交付前由执行代理自查：规格每项是否有任务；所有类型/路径/测试过滤器是否一致；每个完成声明是否有实际证据；本轮是否引入无关重构、额外付费依赖或不必要全量测试。发现问题定向修正，不开启无期限复审。
