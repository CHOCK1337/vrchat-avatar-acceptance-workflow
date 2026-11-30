# 作者工具集成映射

2026-11-30。仓库为 CHOCK1337/vrchat-avatar-acceptance-workflow 的 feat/antigravity-workspace 工作树，起始提交 c1c6213。保留已有工作树修改。作者工具位于 editions/codex/unity/AvatarWorkbench/Editor/Authoring，测试位于同包 Tests/Editor，使用 AvatarWorkbench.Editor 程序集。原有 Codex 完整发行版 0.1.8，Unity 包 0.2.19，工作台标记 0.2.19-codex。

- 环境使用 Unity 2022.3.22f1、VRChat Avatars 3.10.4、MA 1.18.1、NDMF 1.14.3、UnityMCP-VRC 编辑器包 1.0.0。源 Salt 工程的场景有未保存修改。单独建立 Author 与 BuyerClean，买家工程没有作者插件和衣装源文件。
- 原生衣装是 Chiffon 对应的 Glitch 黑色作者 Prefab。Unity 在原件上解析到 10 个蒙皮、6 个 PhysBone、3 个碰撞体、1 个 MA Merge Armature、5 个 MA BlendShape Sync。Chiffon 使用作者提供的 kisekae 本体。第二本体 Salt 使用自己的 kisekae Prefab。
- 原生安装复用作者 Prefab 的 MA 配置，只在缺配置时使用安装版的 nadena.dev.modular_avatar.core.editor.SetupOutfit.SetupOutfitUI(GameObject)。预览在本体副本上使用 nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(GameObject, INDMFPlatformProvider) 并检查返回上下文的 Successful，交给现有 WorkbenchPreview.Load / Render / Capture。预览副本不会成为商品。
- 跨本体的 MochiFitter 安装版本为 65。SuperMochiFitter 程序文件版本 1.0.0.0，Unity 窗口程序集版本 0.0.0.0，公开静态入口仅 ShowWindow()。Chiffon 反向 config_chiffon2template、Salt 正向 config_template2salt 均随本地安装存在。官方 CLI 接受 OMOCHI；输入 Prefab 和输出 Prefab 的转换仍需官方窗口。本模块保存待转换作业，明确选择输出再继续。
- 作者源在 Assets/AvatarWorkbenchAuthor/Projects，候选和最终衣装各有独立目录。发行候选在工程外 Artifacts/AuthorWorkbench。验证工程与素材证据位于工作区 verification/avatar-author-20261130。真实素材只供本地检查。
- 运行入口为改模工作台的作者工具；用工程内 Test Runner 运行 AvatarWorkbench.Authoring.Tests。具体证据随阶段写入 PROGRESS.md。
