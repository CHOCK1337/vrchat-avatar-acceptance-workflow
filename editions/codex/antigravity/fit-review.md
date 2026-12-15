# 逐套复查穿模、形态键和 PhysBone

先确认当前工作台反馈、工程、可编辑候选和处理后的 prefab。按 [预览 API](preview-api.md) 取得当前候选路径、依赖哈希及自己的活动租约。所有预览操作只作用在临时克隆。用户点“我来操作”时停止写入、释放租约，保留已完成的证据，允许用户在 Unity 继续。任何一个部位可单独标记待处理。

<a id="manual-outfit-fit"></a>

## 适配记录与接手

按[跨本体衣装适配](cross-body-fit.md)从原衣装建立可编辑候选，逐件记录输入 Prefab／FBX、目标本体和实际使用的方法。外套、随附手机、摆带可以分别用蒙皮、刚性挂点和作者动骨链。在同一条反馈附上各部件经过的姿势、菜单回切和仍需处理的位置。

Repi 的 Grimoire、Kirameki 鞋面样例从官方转换输出开始，验证的是鞋面露肤／露袜的定位与可切换遮挡。无转换器实测要另取原衣装，单独记录这次使用的工具与新候选。

缺少可用的蒙皮工具或可编辑原件时，先保存能完成的装配、挂点或菜单。需人工处理时，在同条反馈写出候选路径、出问题的衣片／骨骼、复现动作和下一步手工操作，用 `feedback_ack` 回写 `waiting_user`，读回租约已释放。用户主动接手时立即停止写入。用户交回后，在其编辑过的候选上复查相关部位。具体回执和断开方式见[人工交接](finish-check.md)。

## 1. 决定这件衣服要测什么

对照作者原版与基体，在可编辑候选列出受覆盖的身体、袖口、下摆、鞋面、开口、配件及替换遮罩。读取穿在同一部位的 renderer、权重及作者 MA Blendshape Sync 的来源、目标与映射曲线，列出这件衣服**实际用到**的身材滑条。记录有意露出的皮肤、固定配件及作者没有给衣物配置动骨的情况。查看脚、头饰等是否另有鞋型、耳朵和尾巴控制。不能因多个网格恰好有同名形态键就替作者建立映射。

## 2. 从角色菜单切入并读回

对 `WorkbenchWindow.RunPreviewCommand(json)` 传精确 `project` 和 `{"action":"inspect","include_fit_menu":true}`，从 `fit_menu` 取作者的 `route` 数组与径向控制的 `sub_parameter`。以下请求都附上 `project,session,expected_asset_path,expected_dependency_hash`。保留返回的原始 JSON；`ok:false`、哈希变化、编辑权已交还或无法唯一定位时停止本轮写入。实际菜单调用前检查当前值，重复单击开关可能会把它关掉。

| action | 额外字段 | 核对项目 |
|---|---|---|
| `menu` | `route`，滑条另给 `value`（0–1） | 在 Gesture Manager 的真实菜单页调用开关或滑条回调 |
| `fit_sample` | `renderers` 为具体 SMR 路径数组，`parameters` 为名字数组，`probes` 可选 | 临时原生实例的实际滑条、启用衣片、全部形态键与动骨探针 |
| `select` | `pose` 取 `stand,t,ik,sit` | 坐姿需要角色有对应的原菜单 |
| `physics` | `operation` 取 `start,sway,stop` | 开启 SDK、施加两秒晃动、暂停 |
| `capture` | `focus` 取全身、上身、头部、鞋子，`yaw` 取 −180 至 180，鞋子可用 `foot_anchor:true` | 正面、斜侧、背面原图，检查脚跟和鞋尖确实在画面内 |

每套执行默认 → A → B → A → 默认，检查同组显隐、作者配件、身体遮罩和默认回切。逐个滑条取 0、0.5、1，其他滑条留在记录的中位，再交换两个相关滑条的两端，防止反向联动或残留。等正常 Editor 更新后读取 settled、参数与两端形态键，保存作者预期的不同名、反向或非等量映射。相同的两个零不能证明同步。看不见、缺失和零权重分别记录。对缺少身体滑条的模型记录所检查的菜单及对应网格。

## 3. 修复与复测

有形态但没有连动时，在编辑副本添加或纠正 MA Blendshape Sync 或 FX 曲线。包内 [修复模板](../templates/fit-sync.cs.txt) 可将**确认应当等量同步**的键写进新的 authoring prefab。将 UTF-8 JSON 编成 Base64 替换模板的 `__FIT_REPAIR_JSON__` 再通过 Unity MCP 执行。持久化写入时将自己的租约设为 busy，保存后回到 idle 再预览。参数含 `guard`（上节四个字段）、`authoring`、`authoring_hash`、新的 `new_prefab` 和 `pairs`。每个 pair 具有 `body,body_key,cloth,cloth_key`，路径相对角色根。已有自定义映射予以保留，冲突列给用户复查。目标网格缺形态时在资产副本用作者变形或局部网格转移制作，检查顶点顺序、权重与其他形态；修袖口或鞋头时核对遮罩边缘和姿势，不把整块可见身体隐藏。重新 NDMF 处理，取得新依赖哈希，从真正的衣柜重走同一组状态与机位。

## 4. 看原图和实测动骨

每套至少检查站立与伸臂或 T 姿，长袖加屈肘，裙装加屈膝或坐姿，鞋加鞋尖/脚跟近照，有摆件时加转身。需要补充局部姿势时在隔离预览克隆的骨骼上采样，记清楚姿势来源。打开原尺寸图，逐区核对边界、皮肤穿出、鞋跟围裹、袖口和有意开口。看得到疑点就保存圈选或局部原图，记录机位及滑条状态。疑似肤色穿出时用同一条 capture 同时取正常原图与 `diagnostic_hide_renderer` 指定身体 SMR 的诊断图，只比较可疑衣面上的同一块像素。可给 `stress_pose:elbow_left/elbow_right/seated`、`focus_bone:LeftLowerArm` 与 `distance:0.52` 米单独对准关节。这是渲染克隆的屈肘／屈膝压力姿势，动骨结果另用原生 SDK 采样。身体图层只在第二张图的渲染瞬间隐藏。裁片遮挡、缺材质、缺视角或无法读图均保留为该区域待复查。

长袖对照作者原版记录实际包住肘部的侧别。在计划填入 `long_sleeves`，双侧写 `["left","right"]`，没有长袖写 `[]`。用[屈肘取图模板](../templates/fit-elbows.cs.txt)一次拍每侧前臂两个相反斜角。把含 `guard,outfit,body,sides`、可选 `distance` 的 UTF-8 JSON 编为 Base64 替换 `__FIT_ELBOW_JSON__`。从菜单选好衣服并等动画稳定后，通过 Unity MCP 执行。模板返回每个机位的原图、同帧隐藏身体图、差异图及原始回执路径。差异图中粉色代表身体隐藏后发生明显变化的像素。逐张放大读原图，区分暴露在衣料中间的皮肤、有意开口和仍保留的高光。检查镜头实际看到了肘窝和肘外侧，遮挡时调整距离、角度并补拍。把回执加入本套 `views`，受遮挡的部位写入待复查。

在处理后的衣物 SMR 上挑有正权重、属于启用的作者动骨链的骨骼，每条独立重要链至少一处。合并后它可能位于角色 Armature 下面。给 `probes` 传 `[{"renderer":"衣片实际路径","bone":"合并后骨骼实际路径"}]`。同一固定姿势开始物理后先采基准，运行 sway，再在正常更新中的多个时刻采样。需要同时看到 SDK 原生计算、采样时间增长、衣物权重/有效链和局部旋转或位置响应。观察恢复静止后的画面，确认袖子、裙摆、带子或挂件有没有甩穿。原地切换与换装后都检查。同一个有权重的骨点同时落入两条嵌套链时，只计一次该点的响应。需要区分两条链时另选独立骨点，可在 probe 内给出预期 `chain` 根路径。头发在动不能证明裙摆在动。作者没有动骨时单独附衣物带权网格与合并骨链的核对结果。

[数值复核脚本](../scripts/fit_review.py) 随包提供。用便携 Python 运行 `python fit_review.py 一套的计划.json`。计划含 `project,asset_path,dependency_hash,outfit`，`controls` 内每项含 `parameter,expected_pairs,pairs,samples`，expected_pairs 来自独立核对过的作者原件及实际覆盖区。先记录预期项，再与候选上实测的 pairs 比对，防止只枚举现存连接而漏掉丢失的一项。两个有效滑条的相反端点另存为 `cross:["cross01.json","cross10.json"]`。每个 sample 是 `{"value":0.5,"file":"mid.json"}`，file 指向上述 fit_sample 的原始返回。pair 沿用修复模板字段，线性重映射可给 `cloth_at_body_0_100:[100,0]`，非线性映射逐点另核。另给 `motion:{"probes":[...],"samples":["motion-before.json","motion-during.json"]}`，`views:[{"receipt":"capture.json"}]`。作者没有衣物动骨时，motion 可用 `scope:no_garment_chain` 和 `inventory` 文件，内含同一 asset_path、dependency_hash、outfit 与经核对的 garment_chains 空数组。数值脚本不裁决图像、菜单回切和视觉质量。最终按每套分别写已见穿模、形态键差值、动骨响应、未覆盖部位和人工接手入口。

## 5. 按真实回执收尾

Windows 工程的 `.agents/mcp_config.json` 中，`mcpServers.awb_workbench.command` 是安装器实际配置的便携 Python 路径。可直接运行以下 PowerShell，计划路径由本次任务记录提供。

```powershell
$workbenchPython = (Get-Content -LiteralPath '.agents/mcp_config.json' -Raw -Encoding UTF8 | ConvertFrom-Json).mcpServers.awb_workbench.command
$reviewScript = '.agents/plugins/vrchat-avatar-workbench/skills/assemble-vrchat-avatar-antigravity/scripts/fit_review.py'
& $workbenchPython -B -X utf8 $reviewScript $planPath
```

在计划的 `fit_parameters` 列出作者菜单中与该衣物相关的滑条。脚本也会从原始采样读回参数，排除回执自带的衣柜参数。只用于观察背景状态的参数可用 `context_parameters` 中的 `parameter,reason` 说明原因。缺少对应衣片形态的滑条仍需记录测试状态和覆盖到的可见区域。批量采样时将工作台返回的原始 JSON 直接写入当前反馈的证据目录。逐套照录 `opposite_corners` 的已测端点、`gaps`、`appearance_gaps` 及各原图所见。所有已采骨点均计入复核，零响应、未解析或共用骨点在报告中保留。局部未修时，填写可编辑副本、部位与还需做的操作，再按“我来操作”流程交还。
