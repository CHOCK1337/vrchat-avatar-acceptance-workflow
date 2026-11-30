# 衣装作者工具开发与验收记录

2026-11-30，本地开发候选。S1 原生生成、独立安装和 S2 双目标修正已跑通。S3 已完成买家升级和 SDK 本地构建，客户端穿戴待登录。S4 等待真实作者第二次使用。

## 分阶段结果

| 阶段 | 可运行入口与实际产物 | 本轮实测与接续 |
| --- | --- | --- |
| Task 0 · 基线 | 原工作树 `feat/antigravity-workspace`，起点 `c1c6213`。Unity 包 0.2.19，工作台 0.2.19-codex。详细版本与入口见 [集成映射](integration-map.md)。 | 读完启动包。原 Salt 场景已有未保存修改。既有 41 个已修改文件继续保留。另建 Author 和 BuyerClean 做写入。对源工程和作者工程初始素材副本复核了 372 个文件及元数据项，SHA-256 全部相同。 |
| Task 1 · 原生衣装 | Unity「Tools → Avatar Workbench → 作者工具」。选择 Chiffon、Glitch 黑色原生 Prefab，点「生成当前目标并预览」。产物为独立 Outfit.prefab。 | 复用源 MA 装配，10 个蒙皮、6 个衣装 PhysBone。同输入重复生成复用已有结果。实测 NDMF 处理后站姿、前伸、举臂均可渲染。 |
| Task 2 · 独立导出 | 「衣装包与安装说明 → 导出独立衣装包」。Chiffon V1 为 1.0.1。包、精确清单、INSTALL.txt 均在目标发行目录。 | 在仅有本体与声明依赖的 BuyerClean 中导入。早期候选的菜单可见却控制不到衣片，已修正 MA 对象引用和开关状态。正式接受的本地 V1、V2 各有 29 个实际包内路径。 |
| Task 3 · 第二本体 | 「增加本体 → Salt → 生成」。官方 MochiFitter 65 执行 Chiffon → Template → Salt。选定本次官方结果后接续原作业。 | 在等待状态仍可操作其他目标。拒绝过期输入，接收正确输出后沿用原作业 ID。将依赖编辑器导入器的 10 个网格保存为目标私有 Unity Mesh。Salt V2 含 39 项，可在未安装转换器的买家工程构建。 |
| Task 4 · 作者修正 | 「目标专属修正 → 保存修正 → 生成」。A 保留外套局部位移 +0.01，B 的菜单单独改为 Glitch Salt。 | B 生成前后，A 的稳定产物一致。测试覆盖重开、清除、位移、形态键与材质隔离。两套成品均完成编辑器定向姿势预览。 |
| Task 5 · 源版本更新 | 修改受控衣装副本，再点「生成当前目标」。同字段冲突在窗口选择保留作者值或采用源值。 | 无冲突时护目镜 UP 从 0 更新为 18，外套 +0.01 仍在。冲突旧值 0、来值 +0.02、作者值 +0.01；选择前上次有效 Prefab 字节不变。测试覆盖缺失或歧义路径、取消、中断与过期输入。本体引用丢失时，可在原目标重新关联，保留同一目标 ID、旧衣装及修正。 |
| Task 6 · 买家升级与验收 | 在已有 V1 的消费者工程导入 1.1.1。实际 Customer.unity 留有买家自己的 PositionConstraint 指向外套子对象。 | A 在原位升级，根 Prefab、衣片 local file ID、场景引用均保留，仍只有一个实例。两个目标的真实 FX 控制器逐个回放开、关、开，外套可见性均为 true、false、true。原有回归见下。 |
| Task 7 · 再次使用 | 重开示例 Project.asset，真实作者用自己的第二件衣装完成一次制作。 | **NotRun**。已提供[试用记录](pilot-results.md)。首次设置时间、返工与节省率须由试用者记录。 |

## 12 项验收

| 项目 | 状态 | 证据 |
| --- | --- | --- |
| T01 路线及依赖 | Passed | 原生 MA 和官方双阶段转换均实跑，缺 Profile 在写入前退出。 |
| T02 原资产、目标隔离 | Passed | 源文件哈希对比、A/B 实际输出和隔离测试。 |
| T03 重复生成和重试 | Passed | 重跑复用、稳定引用、组件数量与编辑器测试。 |
| T04 无冲突更新 | Passed | 护目镜 UP 为 18，外套保留 +0.01。 |
| T05 同字段冲突 | Passed | 三个值在窗口可读。解决前保留旧结果，同版本不会被不同内容替换。 |
| T06 结构变化 | Passed | 改名或多义绑定进入 NeedsReview，回归测试保留有效 Prefab。 |
| T07 失败、取消和中断恢复 | Passed | 真实编辑器测试验证作业取消可重试、事务恢复 Prefab/.meta、输入改变不提交旧候选。 |
| T08 干净安装 | Passed | 双目标均在买家工程导入；Salt 不依赖 MochiFitter、作者插件或 .omochi；10 个衣片、零缺脚本、零有效权重指向空骨骼。 |
| T09 指定姿势视觉 | Passed（本轮 Unity 观察） | 站姿、前伸、举臂有真实截图。前伸时双手从袖口伸出，举臂时袖子随肩抬起。举臂静帧的袖带横向伸展，动态下垂和美术终审待确认。 |
| T10 客户端穿戴 | **Blocked** | 官方 SDK BuildAndTest 完成，测试头像 25,755,701 字节。VRChat 桌面客户端启动到登录界面后退出，未取得客户端穿戴、菜单实操和动态表现。 |
| T11 消费者升级 | Passed | Chiffon 从 1.0.1 到 1.1.1。买家 V1 保存的根标识、衣片标识、场景对象标识与 V2 完全一致。 |
| T12 缓存和验收失效 | Passed | 实测修改转换选项拒绝旧结果。编辑器测试覆盖 Profile 同路径内容改变、修正改变与事务提交前输入改变。 |

在原 Salt Prefab 的独立 Unity 预览场景中，顺序采样了 Straight Flush、Glitch、Casual Latex、Silver Inquisition、Holy Spice、TSUBOMI 的现有换装动画，每次恰有一套开启。另解析了 3 个 GogoLoco 控制器、12 段眼妆材质动画，以及鱼抱枕、护目镜、光环的渲染引用。该组合的全套动作和道具交互仍需客户端验收。

## 产物与复查

工作区内的证据根为 `verification/avatar-author-20261130`。私有衣装与本体只在本机试验，示例衣装包的清单均标记 `localOnly=true`。

- 可重开工程为 `Author`，作者项目为 `Author/Assets/AvatarWorkbenchAuthor/Projects/811c1bf0f0e54107bc605616829216c4/Project.asset`。
- A 目标为 `d6cf289021c8422995d18d3e3e8e4a69`，B 目标为 `1ddd3e28a54742e1a5789e26cd0d2108`。两个 Prefab 位于 `Author/Assets/AvatarWorkbenchAuthor/Generated/<产品>/<目标>/Outfit.prefab`。
- 买家包位于 `Author/Artifacts/AuthorWorkbench/<产品>/<版本>/<目标>/`。本轮使用 Chiffon 1.0.1、Chiffon 1.1.1、Salt 1.1.1。早期本地 1.0.0、1.1.0 未通过开关验证，保留作问题样本。
- Unity 窗口与姿势截图位于 `Author/Artifacts/AuthorWorkbench/Evidence`。另有 `BuyerEvidence/V1.png` 和 `BuyerEvidence/V2.png`。
- `buyerfixed-v1.json`、`buyerfixed-v2.json` 记录升级前后身份；`buyer-salt-verified.json` 与 `buyer-switch-playback.json` 记录买家实际结构和开关回放。
- `mesh-compare.json` 对比官方网格与导出用 Unity Mesh 的位置、法线、切线、UV、索引、绑定矩阵、逐顶点权重和全部形态键帧。10 件衣片计 56,576 个顶点、106,324 条权重、108 个形态键，逐件摘要一致。
- `legacy-matrix.json` 为现有组合的本轮 Unity 回放记录。SDK 回调在 `BuyerEvidence/sdk-test.txt`，客户端登录与退出事件见该次本地 VRChat 日志。
- 工作树回归通过 76/76；独立解压的 Codex Windows 完整包使用自带 Python 通过 63/63，严格包校验通过；Unity Test Runner 通过 19/19。发布包自带的回归集与工作树回归集范围不同。
- 作者插件完整包为 `AvatarWorkbench_Codex_AuthorPreview_20261130_r1_Win64.zip`，57,066,656 字节，SHA-256 为 `a38abd026d193e2a206c7e73f26fb0ee04a278e9f769057f4c8180696d2da111`。基础插件沿用已有版本号，本次作者功能标为本地开发候选。

验收复读入口为 `py -3 docs/author-workbench/verify_trial.py "<证据根>"`。脚本逐包读取实际 Unity 归档，校对清单、买家对象标识和已执行的回放记录。修改代码后，在 Unity Test Runner 重新运行 AvatarWorkbench.Authoring.Tests，并用真实买家工程重新采集证据。下一次需要使用已登录的 VRChat 桌面客户端穿戴本地测试头像，再由作者确认袖带动态及第二次制作体验。
