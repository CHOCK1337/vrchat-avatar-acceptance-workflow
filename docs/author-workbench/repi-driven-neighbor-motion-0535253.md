# Coco Seilar 开襟邻层的动作试修

在 `0535253` 的 Lime → Repi 无 MochiFitter 衣装候选上复查领带。上轮已让静态交面归零，回放中衬衫和领带的交面峰值仍有 34 对。给多个静态结果相同的位移方案重放同一段 SDK PhysBone 动作，确认摆动中的接触区需要更大的局部间隙。

工作台从构建后的 FX 取样，以相同骨骼姿势逐帧比较试修方案。静态无交面时，也会从动作峰值定位接触三角面。试算固定邻层上端，在下部接触区分摊位移。每帧衬衫与领带的交面不能增加，身体、同套邻层和衣片内部另行逐帧复核。报告分别给出静态峰值、动作峰值和最差动作的参数、姿势及帧。

## Unity Editor 实测

从「跨本体衣装适配（无 MochiFitter）」进入衣片报告。打开驱动的衬衫，展开「驱动档位与邻层穿插」，选择领带，点「复核档位并试修邻层」。

| 起点 | 四姿势静态交面峰值 | 144 帧动骨峰值 | 试算与另存 |
| --- | ---: | ---: | ---: |
| 开襟已能归零的原候选 | 176 → 0 | 176 → 0 | 59.06 秒 |
| 上轮静态修正已完成的候选 | 0 → 0 | 34 → 0 | 59.73 秒 |

两次均采到 49 组不同的实际形态。重开保存的 Prefab 后，四件衣片与四条衣装动骨在「脱、穿、脱、穿」中同步启停。衬衫左右开襟的权重和归零结果一致，身体保持可见。相对上轮，第一份新候选调整了领带的 332 个顶点，位移最大 8.48 mm。骨权重、绑定矩阵、拓扑、形态位置帧、材质引用和其他衣片网格核对一致。

把两份另存结果的实际网格接回同一批重放帧做逐帧对照。每个状态 36 帧，共 144 帧，四组分别为双侧全开、左 0.75 与右 0.625、左 0.625 与右 0.75、双侧关闭。上轮领带交面峰值分别为 34、34、19、0，两份新结果均为 0。编辑部位对身体、裙子、内层和自身的交面验证通过。截图为左 0.75、右 0.625 抬臂的第 3 帧，沿用同一原材质和镜头。

领口和袖根仍有可见的身体穿插，候选保留 `NeedsReview`。

在实际动骨采到第 3 帧后取消，未写入候选，随后可重新试算。无一维 FX 驱动的鞋袜仍可使用原动态复核入口。

- 候选 `Assets/AvatarWorkbenchCocoTrial/coco-patched/GarmentFit/DrivenNeighborTrial 1/Preview.prefab`
- 从上轮候选继续修出的结果 `Assets/AvatarWorkbenchCocoTrial/coco-patched/GarmentFit/DrivenNeighborTrial/DrivenNeighborTrial/Preview.prefab`
- 实测入口记录 `workbench-raw.json`、`workbench-saved.json`
- 重开记录 `reopened-motion-fit.json`、`persistent-motion-fit-proof.json`
- 同机位图 `motion-fit-before.png`、`motion-fit-after.png`
- T10 按试用范围跳过

Unity 作者端回归 205/205 通过。Codex 和 Antigravity 安装包分别通过 68/68、82/82 项回归。
