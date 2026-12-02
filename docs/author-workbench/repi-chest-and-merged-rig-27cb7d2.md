# 上胸截面初配与独立动骨链

从「Tools → Avatar Workbench → 作者 → 跨本体衣装适配（无 MochiFitter）」选择原衣、原本体和目标本体，再选两侧实际的躯干身体网格。工作台在初次绑定时对齐可靠的 `Chest`、`UpperChest` 截面中心。用 MA 声明的合并路径定位共同骨骼。已确认的关节下，独立饰带、裙摆等分支保留原挂点和动骨引用。

## 上胸初配

用原版 Lime FBX 与衣装 Prefab、工作台刚绑定的网格、完整构建候选三组对照。Solnip 和 Maeum 的大片露肤在首次改变衣装版型时已出现。两套上衣和目标选定身体的起始形态权重为零。诊断试过单独对齐胸段、颈段和整段躯干，最终把改动放在有效的上胸截面，沿用既有的截面可靠性检查。新版本的两套初绑试测，在站立和抬臂测得的分层交面和取景结果与试验的胸段方案一致。

| Repi 站姿对照 | 完整生成后与身体交面 | 同机位领口近距身体遮挡 | 与 Underwear 交面 |
| --- | ---: | ---: | ---: |
| Maeum Sori | 770 → 399 | 11,590 → 0 像素 | 258 → 208 |
| Solnip Sori | 1,231 → 775 | 562 → 0 像素 | 603 → 539 |

两套中央 V 领可见。Solnip 中央仍有内搭露出的窄黑边，抬臂画面保留 16 个近距离身体遮挡像素。完整候选仍标为 `NeedsReview`。Maeum 的 `Big_Breast` 和 Solnip 的 `Breasts_big` 保留原名称和帧数，重开后按 0、50、100 与返回 0 采样实际蒙皮。两轮菜单穿脱通过。

## 已做过的裙摆修形

直接交换 Solnip 的上衣和旧围裙，在站姿把这两件衣片的交面从 80 对增至 789 对。将完整旧裙摆接到新上衣下也引入腰封、配件和上衣交面。两项试验保留原候选。

在新候选上导入可对应的旧裙摆顶点，按当前同穿部件的冲突位置收回 62 个顶点的旧位移，重查身体、同穿层和网格内部，再另存 `KeepVerifiedSkirt`。新生成版与尾巴的四姿势交面从 122 对降到 96 对，腰封从 208 降到 204，对身体和双马尾的交面保持相同。另存重开复测两组 36 帧，尾巴交面峰值均从 167 降到 136。前一轮旧组合的 84 对和峰值 120 仍在原候选可查。

Solnip 这一轮完整生成用时 229 秒，上一轮记录为 98 秒。本轮约 131 秒花在上衣和围裙的协同搜索。Maeum 完整生成用时约 34 秒。

## 新款 Date Night

选用 Chiffon 原版 `Black.prefab`，核对商品名、Prefab `199f087e5567afc4ea4751774cf0f52c` 和 FBX `09a2d0626e7dd7e4da68a2bc87f2ba99` 后，仅导入实际依赖。原路线在 `Armature.1/Hips/UpperLeg.L/Leg_ribbon_root/Armature/Hips` 处退出。腿饰中第二个 `Hips` 位于已确认的左大腿合并骨下，在源本体没有对应子路径。改用作者声明的合并目标后，保留了腿饰自身层级，并由目标左大腿带动。

实际生成得到 10 块蒙皮衣片。重开后，两轮整衣开关使 29 个衣装 PhysBone 随衣装启停，其中 8 个为腿饰组件。SDK 编辑器回放 36 帧，腿饰有 18 根受权骨移动，所选腿饰与身体的交面为 0。上衣、领饰和鞋还有各自的交面待处理。素材缺失材质引用的 GUID `322f754c5b4a0b848a918cad48bf3b1d`、`dee12ccf7f0c56b42be4bfc532ce8c99` 和 `2f5432ca9028be44fa1dffac7d58bbde`。蝴蝶结透明边缘和饰件反射的完整外观复现处于 Blocked。

## 验证与产物

- 两个新增回归分别重现上胸截面偏移漏用、已声明合并的腿饰遇同名 `Hips` 退出。Unity 作者端回归 221/221，Codex 安装回归 68/68，Antigravity 安装回归 82/82。严格包检查和从上一版升级均通过。T10 按约定跳过。
- 保留校验范围内的 1,713 个原有文件。Date Night 导入 23 个资源及各自的 `.meta`。Unity 在隔离项目迁移了 8 个新导入的材质，Shader 与贴图引用一致。
- Maeum 候选位于 `Assets/AvatarWorkbenchTorsoFitTrial/maeum-center/GarmentFit/Preview.prefab`。
- Solnip 上衣与裙摆复核候选位于 `Assets/AvatarWorkbenchTorsoFitTrial/solnip-center/GarmentFit/KeepVerifiedSkirt/Preview.prefab`。
- Date Night 候选位于 `Assets/AvatarWorkbenchTorsoFitTrial/date-merged/GarmentFit/Preview.prefab`。
