# ORBIT 与 GLAMCORE08 的跨本体形态联动

按商品名、源 Prefab 和 FBX GUID 排重后首次导入两套 Lime 版。ORBIT 有 6 个蒙皮部件。GLAMCORE08 White 有 25 个，原包包括 MA Merge Animator、原菜单、双包挂点以及 20 条衣装 PhysBone。主试穿目标为 Repi，沿用工作台无 MochiFitter 的生成入口。原包及已有工程资产保持一致。关闭隔离工程时核对到 15 个新导入材质的文件格式和 lilToon 版本自动升级，已逐份对照原包。

在「Tools → Avatar Workbench → 作者 → 跨本体衣装适配（无 MochiFitter）」选实际的源身体、目标身体和原衣。适配报告记录每条识别到的源身体同步规则。目标同名唯一、形态帧权重一致时，重绑实际目标身体和形态，允许键名大小写不同。衣片键名和已有的 MA 映射曲线保留。报告会显示缺少对应键、重名、权重范围不同或衣片驱动有歧义的具体位置。

## ORBIT 腰围故障复现

在临时 Unity 编辑器预览中给实际本体加一条 FX 试验曲线，让本体腰围按 0、50、100 变化，再经过真实 MA/NDMF 构建。这条采样曲线只存在于测试副本。Lime 原衣在 `Body_Base/Waist_slim` 上会同步驱动 `Blouse` 和 `Dress`。旧版 Repi 候选的源路径和键名都仍用 Lime 写法。目标 `Body_base/waist_slim` 达到 100 时，两件衣片的权重都停在 0。编译的试验曲线只写到了身体。

把相同候选的绑定在独立副本上重绑，保持各渲染器的网格引用，再重开做同一组构建取样。两件衣片保留键名 `Waist_slim`，跟随 Repi 的 0、50、100。100 档的最大顶点位移为 2.477 mm 和 6.926 mm。整衣关闭时两件衣片隐藏，身体仍为 100，穿回时衣片继续处在 100。六条胸型联动因 Repi 缺少同名键标为 NeedsReview。

用更新后的常规入口重新生成并重开，耗时 194.75 秒。构建后的 FX 试验曲线同时写入身体、上衣和裙装。先在 100 档、再在 50 档穿脱，两次脱衣均隐藏衣片并保持当前身体权重，两次穿回均恢复衣片的当前值。回到 0 时两件衣片顶点回到试验起点。

| 腰围 | 旧绑定的身体与上衣／裙装交面 | 重绑后的身体与上衣／裙装交面 |
| --- | --- | --- |
| 0 | 1440 / 245 | 1440 / 245 |
| 50 | 1440 / 245 | 1490 / 309 |
| 100 | 1440 / 241 | 1498 / 394 |

同档位对照测得衣片跟随后的交面增加，保留外观复核。Unity SDK 站立和抬臂各回放 36 帧，实际注册 34 条动骨链。默认腰围下，上衣与身体交面的回放峰值分别为 1592 和 1517。

ORBIT 的可重开结果在隔离工程的 `Assets/AvatarWorkbenchDrivenShapes/orbit-mapped/GarmentFit/Preview.prefab`。GLAMCORE08 的复核副本在 `Assets/AvatarWorkbenchDrivenShapes/glam-rebound-copy/Preview.prefab`。

## GLAMCORE08 的原菜单与缺键

重开 Repi 候选，从构建后的原菜单读取并采样 Jacket、Skirt、Chain、Bag/None、Bag/Hand、Bag/Shoulder。外套、裙子和链条独立切换。无包时两包都隐藏，手持和肩挂互斥。实际构建层级中手持包在左手，肩挂包在胸骨。按蒙皮顶点取景，两档近景都能看到对应的包。切换包前后的启用动骨数为 33、35、35。原菜单保留了这些动作，本轮的 GLAMCORE08 候选仍缺少经验证的整衣开关。

上衣引用的 `Breasts_big` 与 `Breasts_small` 在 Repi 没有同名目标，报告分别标为 NeedsReview。另用 Salt 的真实身体在临时预览做联动对照。两键均重绑到 Salt 的 `Body_base`，上衣通过编译后的曲线达到 0、50、100。大胸型与小胸型分别测到最大位移 33.196 mm、15.970 mm，原 Salt 内搭仍收到其对应曲线。Salt 这一项覆盖形态绑定与构建取样。

两套 Repi 候选仍需外观复核。GLAMCORE08 原包的白色款副纹理遮罩和包的 Matcap 引用在本地原包中缺失。已移除用于隔离形态问题的额外 ORBIT 验证副本，保留原基线、正式候选和取样。

Unity Authoring EditMode 254/254，已有的 253 项都通过，加测同名唯一和帧权重。Codex 和 Antigravity 的 Windows 包通过解包严格校验、新装和升级，回归分别为 68/68 和 82/82。验证范围为 Unity 编辑器，按约定跳过 T10 和进游戏。
