# VeilGlow 从 Chiffon 到 Repi 的 MA 骨名适配

在 `2c82d83` 上，用商品名、Prefab 与 FBX 身份排除已试穿款。采用 VeilGlow 的黑色原版。Prefab GUID 为 `12727aa971a5de841b6a3dca1abddbd0`，FBX GUID 为 `67ccfb0df96ba104e9e61285dcd16d99`。从本地素材包只导入当前依赖的 30 份资产及其元数据。原版有四项辅助材质贴图引用在本地包中缺失，主材质仍可加载。导入期间 Unity 压缩大纹理，接口超时后等同一批导入完成再读入。随后 Unity 和 lilToon 将测试副本中的四份旧材质迁移到新格式，Shader 和纹理引用复核一致。1174 份既有文件和其余 56 个导入条目逐字节一致。

## 适配阻断和修复

原本体选 Chiffon，目标选 Repi 1.02。从「跨本体衣装适配（无 MochiFitter）」生成，原逻辑在 `UpperArm.R.1` 拒绝继续，未写入候选。原衣装的 Merge Armature 明确声明合并目标 `Armature` 和后缀 `.1`。新逻辑在所选源本体上唯一定位合并路径，逐层成对对应；仅采用可定位的源骨，同名歧义保留复核。裙摆、飘带与饰带继续按原权重和动骨链保存。

真实衣装的 31 根源合并骨获得对应。保存重开的 Prefab 上，64 个使用这些人形骨的正权重槽都指向预期的 Repi 人形骨。完整生成耗时 382.2 秒。生成中途取消也实测保住了原衣装，未留下候选目录。

## 真实菜单和动态

两轮脱、穿、脱、穿，衣片依次为 0、15、0、15，活动动骨从 17 变 38 再恢复，共有 21 条衣装链随穿脱变化。身体始终可见。原衣装的 6 个碰撞体与本体的 4 个都在构建后加载。两个 Shorts Ribbon 各有 2 个空碰撞槽，核对原 Prefab 已经如此。实际存在的根骨与碰撞体引用均落在候选中。

五个形态键都改变了实际烘焙网格，复核后恢复原权重。这里的形态是 Editor 中手动取样，穿脱来自构建后的真实菜单。

| 形态取样 | 移动顶点 |
| --- | ---: |
| UV1_Belt / `FIT` | 7986 |
| UV1_Garter / `Chain ×` | 2135 |
| UV1_Harness / `shape` | 1281 |
| UV3_Top / `BIG` | 5269 |
| UV3_Top / `SMALL` | 4659 |

| 动骨对照 | 实际移动的加权骨 | 36 帧峰值 | 最差帧 |
| --- | ---: | ---: | ---: |
| UV3_Skirt / Body_base | 50 | 406 | 13 |
| UV2_Outer / UV3_Top | 40 | 81 | 1 |
| UV1_Garter / Body_base | 16 | 997 | 28 |

## 鞋袜外观复核

原本体的 `Toe_OFF` 为 100，原版鞋头盖住脚趾，鞋口保留设计露肤。Repi 的初配还有脚趾外露、袜膝和袜口穿插。现有闭合鞋头局部试修没找到通过衣层与姿势约束的方案，原候选可取消并继续编辑。预览中尝试两种 Repi 高跟脚型的八个非零档位。`foot_high_heels` 为 100 时，脚趾框中受身体影响像素由 14153 降到 55，鞋口框也由 5129 降到 35，且产生了鞋身交面。因此保留原脚型与初配候选，继续标记 NeedsReview。

Unity 作者端回归 207/207。新增两项覆盖已声明路径及同名歧义，含分支外骨骼和独立吊饰。Codex 和 Antigravity 的新装、覆盖升级及安装回归均通过，测试分别为 68/68 和 82/82。T10 按约定跳过。

候选 `Assets/AvatarWorkbenchVeilGlowTrial/veilglow-ma-affixes/GarmentFit/Preview.prefab`。Unity 实拍来自 `veilglow-standing.png` 和 `veilglow-bend.png`。运行记录为 `saved-veilglow-runtime.json`。
