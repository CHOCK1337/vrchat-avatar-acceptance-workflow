# VRChat Avatar Acceptance Workflow

Avatar Workbench 是面向 VRChat 改模的 Unity 编辑器工具。可以给角色装衣服和插件、检查菜单与穿模，也可以为不同本体维护同一件衣装的修正。

## 下载工作台 · Windows x64

**[下载 Windows 桌面安装包 v2026.12.20.1](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/download/desktop-v2026.12.20.1/AvatarWorkbench_Setup_20261220.1_Win64.exe)**　[发布说明和 SHA-256](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/desktop-v2026.12.20.1)　[桌面版使用与构建](installer/README.md)

使用同一个窗口管理 Codex、DSH 和 Antigravity。安装后选择工程和客户端，先预览接入，再关闭目标 Unity 工程并确认安装。重开 Unity 等待编译，在桌面端标出截图里的问题，点击“保存并复制需求”，粘贴到相应客户端继续。需要自己准备客户端、模型和 Unity 工程。Antigravity 仍为预览版。

BOOTH 日报提供免费、热门、部分免费和历史浏览。开源项目致谢 [Loliice / booth-daily](https://github.com/Loliice/booth-daily)。日报按需读取，选用商品只添加参考链接。安装包未签名，包含受非商业许可约束的 UnityMCP-VRC，详见[第三方说明](THIRD_PARTY_NOTICES.md)。

### 各客户端独立 ZIP

按你正在用的客户端选一行。打开 Release，下载附件里的 **Full ZIP** 和同名 `.sha256`。GitHub 自动生成的 Source code 包不含便携运行环境。

| 使用宿主 | 安装说明 | 完整安装包 |
|---|---|---|
| Codex | [开始使用](editions/codex/START_HERE.md) | [Codex v0.1.9](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/codex-v0.1.9) |
| DeepSeek Harness（DSH） | [开始使用](editions/dsh/START_HERE.md) | [DSH v0.3.8](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/dsh-v0.3.8) |
| Google Antigravity | [本机工作区接入](editions/codex/antigravity/START_HERE.md) | [Antigravity v0.1.0-preview.5 · 预览版](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/antigravity-v0.1.0-preview.5) |

完整解压到新的固定目录，先运行 `Verify-Package.cmd`。保存并关闭目标 Unity 工程，运行 `Setup.cmd`，再重开工程并按包内说明运行 `Doctor.cmd`。旧版用户请先看[升级说明](editions/README.md#upgrade)。

## 这次更新了什么

- **跨本体穿衣。** 有作者提供的目标版时优先使用。两端有匹配的 Profile 时可以接入 MochiFitter，自行选择这次转换的 Prefab。没有 Profile 也可以用源衣装和两侧身体网格制作候选，随时另存副本继续手调。
- **检查穿上和脱下的效果。** 在构建后的候选上切两轮换装菜单，换姿势检查袖口、鞋头和衣片。对照形态键联动和 PhysBone 表现，定位需要手修的部位。
- **更新衣装时保留修正。** 在预览中调袖口、改颜色，按目标保存。提交前对照旧图和候选图，查看哪些变化来自源衣、哪些修正会保留。绑定冲突可以定位或丢弃候选，保留上次的有效结果。
- **手动接手。** 在等待官方转换时点「停止等待，转到手动适配」，可以把已选素材带到手动窗口。日常改模时点「我来操作」，改完后交回复查。

Unity 中打开 **Tools → Avatar Workbench → 作者工具**。详见[作者工具手册](editions/codex/docs/AUTHOR_TOOLS.md)、[跨本体操作步骤](editions/codex/skills/assemble-vrchat-avatar/references/cross-body-fit.md)和[三版接入与验证](editions/README.md)。

完整包提供工作台、两个 MCP、便携 Python 和 Node。客户端、Unity、VRChat SDK、模型、衣装与适配插件由用户准备。随附 UnityMCP-VRC 受 **CC BY-NC 4.0 非商业许可**约束，请阅读包内第三方许可。

## 独立验收工作流

下面是仓库根目录的严格验收规范与命令行工具（`0.3.0-rc1`）。日常改模使用上方工作台及相应宿主的 Skill。

## 解决的问题

- 在导入前一次性预检全部衣服、插件、依赖、菜单入口和性能影响。
- 对覆盖胸部的衣服强制检查 `small / default / large` 三种状态；缺少可信适配证据时直接拒绝进入安装。
- 默认优先复用作者/插件自带的部件菜单，避免根菜单堆满衣服按钮或出现平行的重复菜单树。
- 所有合格部件安装完成后，再做一次统一的视觉、姿势、菜单、行为、尺寸和性能验收。
- 区分静态检查、Unity 已解析状态、NDMF 构建、SDK 构建、VRChat 客户端实测和远端上传，避免把低层级证据误报成最终完成。
- 在不破坏作者源文件的前提下，把纹理、材质槽、未使用对象和平台预算纳入性能优化。
- 对锯齿/毛刺、爆炸网格、穿模、部件残留、错误鞋型/脚型和衣服切换回退进行明确的失败判定。

## 仓库内容

- [`WORKFLOW.md`](WORKFLOW.md)：完整执行规范和状态机。
- [`references/workflow.md`](references/workflow.md)：任务数据、阶段和统一批量验收规则。
- [`references/clothing.md`](references/clothing.md)：根目录严格验收流程的原生衣服和 MochiFitter Profile 准入规则。
- [`references/menu-planning-and-localization.md`](references/menu-planning-and-localization.md)：菜单层级、部件菜单优先和本地化规则。
- [`references/performance-optimization.md`](references/performance-optimization.md)：PC / Android 分平台性能契约和优化边界。
- [`references/acceptance.md`](references/acceptance.md)：视觉证据、穿模和最终验收标准。
- [`scripts/workflow.py`](scripts/workflow.py)：对已记录证据进行 fail-closed 判定的命令行工具。
- [`templates/AssemblyTask.example.json`](templates/AssemblyTask.example.json)：任务记录模板。

## 推荐执行顺序

1. 用五问启动卡一次性冻结：可视化方式、体积限制、内容/胸部/性能目标、菜单结构、交付与上传权限。
2. 只读盘点 Unity 工程、Avatar、平台、SDK、全部候选衣服和插件。
3. 对所有资源统一做预检；不合格资源先拒绝，不导入后再碰运气。
4. 依次安装已通过预检的资源，每件只做灾难性冒烟检查。
5. 冻结一个精确候选版本，统一测试全部衣服、部件、胸部状态、姿势、菜单回退、尺寸和性能。
6. 发现问题时回到最后一个已接受候选，只修复可见缺陷；同一方法两次无改善就切换方法。
7. 分层记录本地验收、SDK 构建、客户端实测和上传结果；任何一层都不能替代下一层。

详细规则见 [`WORKFLOW.md`](WORKFLOW.md)。

## 本地验证

需要 Python 3.10+，不依赖第三方 Python 包。

```powershell
$env:PYTHONDONTWRITEBYTECODE = '1'
python -m unittest discover -s scripts/tests -p 'test_*.py' -v
python scripts/workflow.py -h
```

判定工具只验证记录结构和证据闭包，不会修改 Unity、不会调用模型、不会联网，也不会自动给出视觉 `PASS`。最终画面仍需由实际观察者在精确候选版本上验收。

## 数据与版权边界

仓库不包含用户的模型、衣服、纹理、截图、视频、Unity 工程、账号凭据或付费素材。作者源文件应保持只读；修改只落到任务生成的副本或明确的 revision 中。

第三方设计来源和许可见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。核心工作流与本项目自有代码采用 MIT License；`editions/` 中随附第三方组件保留各自许可，完整工作台分发包须遵守对应非商业等条件。
