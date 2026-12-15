# 改模工作台 · Codex、DSH 与 Antigravity

三版共用衣装作者工具，接入方式随客户端而异。每个 Unity 工程先选自己常用的一版安装。

| 客户端 | 文档 | 完整包 | Unity 工作台 |
|---|---|---|---|
| Codex | [用户手册](codex/docs/USER_GUIDE.md) · [Agent 手册](codex/docs/AGENT_GUIDE.md) · [案例](codex/docs/EXAMPLES.md) | [0.1.9](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/codex-v0.1.9) | `0.2.19-codex` |
| DSH | [用户手册](dsh/docs/USER_GUIDE.md) · [Agent 手册](dsh/docs/AGENT_GUIDE.md) · [案例](dsh/docs/EXAMPLES.md) | [0.3.8](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/dsh-v0.3.8) | `0.2.18-dsh` |
| Google Antigravity | [安装和接入](codex/antigravity/START_HERE.md) · [会话与工作台](codex/antigravity/host.md) | [0.1.0-preview.5](https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases/tag/antigravity-v0.1.0-preview.5) | 与 Codex 共用 `0.2.19-codex` |

## 安装与接入

下载 Full ZIP 和同名 `.sha256`，完整解压到固定可写目录。运行 `Verify-Package.cmd` 后保存并关闭目标工程，运行 `Setup.cmd`，输入工程根目录。重开 Unity，按包内 `START_HERE.md` 运行 `Doctor.cmd`。完整包自带 Python、Node、两个本地 MCP 及工作台。请自行准备客户端和账号、Unity、VRChat SDK、已获授权的素材及其依赖。

- **Codex** 可绑定当前桌面会话。未绑定时可以复制接手指令。
- **DSH** 将任务保存到收件箱。把接手指令粘贴到 DSH 会话并发送。
- **Antigravity** 在本机工作区打开相同工程，检查项目插件和两个 MCP，再粘贴并发送工作台复制的指令。预览版基于 Codex 目录的 Unity 和 MCP 代码，可在该目录备齐运行时后执行 `py -3 pack.py --full --antigravity` 打包。

<a id="upgrade"></a>

## 从旧版升级

保留旧解压目录，另选新目录解压，关闭工程后从新目录运行 Setup，仍选同一工程。遇到已修改文件时先核对冲突，保留自己的改动。确认新版本已接入再处理旧目录。

Codex 默认复用已有的 `assemble-vrchat-avatar`。希望在这个项目改用随包的新工作流时，在**新解压目录**打开 PowerShell，运行下面的命令并按提示输入工程路径。旧 Skill 文件保留在原处。

```powershell
.\Setup.cmd -Skill ".\skills\assemble-vrchat-avatar\SKILL.md"
```

## 作者工具与验证

打开 Unity 的 **Tools → Avatar Workbench → 作者工具**。可先读[作者工具说明](codex/docs/AUTHOR_TOOLS.md)、[DSH 跨本体适配与接手](dsh/skills/assemble-vrchat-avatar/references/cross-body-fit.md)和[本次发包记录](RELEASE_20261215.md)。保留[原 Codex 验证](codex/release/VERIFICATION_20261112.md)和[原 DSH 验证](dsh/release/VERIFICATION_20261112.md)。

公开发行包不附用户截图、商业模型、衣服源文件、账号信息、个人安装配置或任务与反馈数据。

## 许可

项目自有代码与核心工作流采用 MIT。完整工作台随附 UnityMCP-VRC 等第三方组件，需遵守对应非商业许可等条件。请阅读各版 `THIRD_PARTY_NOTICES.md`、`licenses/` 和仓库根目录说明。
