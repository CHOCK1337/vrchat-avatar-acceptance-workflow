# Avatar Workbench for Google Antigravity · Windows 预览版

用于 Google Antigravity 本机工作区。包内包含 Unity 工作台、两个本地 MCP 和便携 Python / Node。Antigravity 仍使用自己已登录的 Google 账号。

## 安装

1. 将 Windows x64 完整包解压到固定文件夹，运行 `Verify-Package.cmd`。保存并关闭要接入的 Unity 工程。
2. 双击 `Setup.cmd`，输入含 `Assets` 和 `ProjectSettings` 的工程根目录。先预览可在此目录运行 `Setup.cmd -Project "D:\你的 Unity 工程" -Preview`。
3. 在 **Google Antigravity App** 的左栏 **Projects** 点新建图标，选择同一个 Unity 工程并使用 **Local Checkout**。通过该项目的 **Project options → Project Settings → Customizations → Skills** 核对 `assemble-vrchat-avatar-antigravity`。使用独立 Antigravity IDE 时，从 **File → Open Folder** 打开同一目录。
4. 重开 Unity，等编译结束。运行包内 `Doctor.cmd`，检查两个 MCP、Unity 实例和 Skill。随后打开 Unity **Tools → 改模工作台（Avatar Workbench）**，底部 **发送到 → 当前 Antigravity**。

## 发送与复查

在 Unity 选中明确的角色，写一句需求，点 **发送给 Antigravity**。切到同一工程的 Antigravity 聊天，粘贴工作台复制的接手指令并发送。先用一句“只检查工作台接入。调用 `awb_workbench` 的 `workbench_status` 和 `awb_unity` 的 `list_unity_instances`，汇报是否匹配这个工程。”做只读检查。

若 Antigravity 请求批准工具调用，在聊天里核对工具后按需允许。Unity 的“看回复”会显示同一条请求的进度和结果。需要自己处理时点“我来操作”，改完后交回复查。

## 文件与排错

- 项目插件和 Skill 位于 `.agents/plugins/vrchat-avatar-workbench/`，两个 MCP 注册在同一工程的 `.agents/mcp_config.json`。Setup 保留该文件里的其他服务器及设置。MCP 使用解压包内的运行时，所以移动解压目录后要在新位置重新运行 Setup。
- 安装只写目标工程的工作台、所缺依赖和接入文件。现有工作台与本地宿主可在发送菜单切换。已修改过的安装文件由预览指出具体冲突路径。
- 若连接失败，先在 Antigravity 确认这个项目是本地工程且插件已启用，再在 Unity 的 UnityMCP 调试窗口查看 Listening 状态。工作区只加载它自己的接入配置。
- 还原本次安装可双击 `Rollback.cmd`。使用 `Rollback.cmd -Project "D:\你的 Unity 工程" -Preview` 预览目标。随包 UnityMCP-VRC 采用 CC BY-NC 4.0，许可及署名见包内 `THIRD_PARTY_NOTICES.md`。

[Google Antigravity 插件文档](https://antigravity.google/docs/plugins/) · [Google Antigravity MCP 文档](https://antigravity.google/docs/mcp/)
