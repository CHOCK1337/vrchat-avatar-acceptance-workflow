# Repi 两件新衣装的骨骼与动骨复核

在 Unity 2022.3.22f1 打开「Tools → Avatar Workbench → 作者 → 跨本体衣装适配（无 MochiFitter）」。输入 Lime 原本体、Repi 目标本体和原衣预制体，生成候选。两件衣装按名称、Prefab 和 FBX GUID 与已有试穿记录查重。

| 衣装 | 原始行为 | 更新后生成 | 重开后穿脱（衣片／PhysBone） |
| --- | --- | --- | --- |
| Lime KnitDress | KGRibbon_L.003 被认作 Jaw，缺少对应角色时中止 | 66.9 秒 | 6／36 → 0／0 → 6／36 |
| Ribbon Cardigan | 能生成候选 | 78.7 秒 | 7／12 → 0／0 → 7／12 |

候选重开后各执行两轮穿脱。身体每次都在显示。每件保留 2 个原衣形态键，实际从 0 调至 100 时，4 个键都产生了网格位移。

KnitDress 的 Humanoid 把 KGRibbon 标成 Head，左右丝带标成两眼，左侧末端标成 Jaw。实际丝带在源本体颈部下方，最近的可确认锚点是 Chest，眼部标记与下颌标记由衣装自身的 PhysBone 链控制。适配时保留这条胸部附件链及其 9 个参与蒙皮的骨骼。目标转头 35° 时绑点偏移 0 mm，胸部转动 22° 时绑点跟随移动 8.916 mm。新增回归也覆盖锚点位于颈部上方和未受衣装动骨控制的情况。

| 动骨取样 | 已取样 | 初始交面 | 峰值 | 回放后复位 |
| --- | --- | --- | --- | --- |
| KnitDress 胸前丝带 KGRibbon_L.002 对身体 | 36 帧，2 个相关骨骼有位移或转动 | 0 | 0 | 0 |
| Ribbon Cardigan 左袖口 LeftHandribon 对身体 | 36 帧，6 个相关骨骼有位移或转动 | 0 | 第 18 帧，85 对 | 0 |

选定骨链与其他网格比较时，动骨检查现在保留发生交面的衣面索引。袖口样例在原预览成功高亮 36 个在取样中相交过的衣面。真正的腕部接触在静态读数里没有出现，回放定位后仍需处理。

两套候选维持 NeedsReview。KnitDress 领口的邻近露肤标记覆盖开口，按三角面朝向和原材质深度重测时仍有 5,771 像素，保留人工判断。Ribbon Cardigan 正面仍能看到小腿穿出袜面。低风险的后续排查入口是分别复核袖口骨链的碰撞范围和袜片对小腿的包络。

本机复查候选在测试工程的 Assets/AvatarWorkbenchNovelCheck 下。KnitDress 打开 knit-release/GarmentFit/Preview.prefab，Ribbon Cardigan 打开 ribbon-release/GarmentFit/Preview.prefab。使用对应的 FitReport.json 进入衣片和动作核对。保留了两件源衣及其必要依赖和两份最终候选，移除了两组重复试算。

Unity EditMode 187/187 通过。Codex 安装回归 68 项，Antigravity 82 项，均已验证新装和覆盖安装。共核验 879 个本地文件的 SHA-256。837 个旧资产和状态文件、39 个新导入文件与初始快照完全一致。3 份新导入材质由 lilToon 在测试副本中迁移，已逐项对照原包并在迁移后复核。T10 按约定跳过。
