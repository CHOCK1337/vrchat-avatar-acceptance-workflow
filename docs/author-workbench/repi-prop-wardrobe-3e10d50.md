# Blue Dragon 与 Quiet Quill 的 Repi 无 MochiFitter 试穿

两套 Lime 版衣装按商品名、原 Prefab 和 FBX GUID 排重后首次导入。入口为「Tools → Avatar Workbench → 作者 → 衣装适配」，选择 Lime 本体、Repi 本体和对应衣装，生成独立候选。两套各有 10 个适配渲染器。

## 遇到的问题和处理顺序

1. Quiet Quill 原 Prefab 的 `Necklace_Lime01` 仍指向一个已失效的网格编号。原 FBX 中唯一对应的网格有 1,800 个顶点，86 根骨的顺序、Hips 根骨和单个材质槽均吻合。只在 `QuietQuill-SourceBinding.prefab` 副本重接。现在工作台会在开始适配前报出缺网格的部件，也可创建手动接手副本。用该原始故障输入实际接手、重接并重开，验证了可编辑和释放写入。
2. 网格修好后，笔的三根专用骨被当成衣片骨去找人形锚点。原作者的 MA Bone Proxy 明确把笔挂在右手，三根蒙皮骨也都在挂点下。适配沿用笔的网格、权重和专用骨链，把这个挂点接到 Repi 右手。重开实际构建结果，笔心相对右手的偏移与 Lime 原版差约 0.30 mm。右手转 28°，笔的蒙皮顶点最多移动约 34.3 mm，手局部坐标的最大漂移小于 0.001 mm。
3. MA 构建会把笔移到右手、取笔接触器移到头部。原先关掉整衣已能收起笔，但接触器仍启用。用唯一网格身份找回被移动的渲染器。整衣开关覆盖经确认属于该衣装且无独立开关冲突的私有接触器。构建后实测开笔和笔迹，再关整衣。笔、笔迹和取笔接触器都会停下，重新穿上后恢复。Repi 自己的两个接触器保持启用。

## 构建后重开复测

| 项目 | Blue Dragon | Quiet Quill |
| --- | --- | --- |
| 两次穿脱的可见衣片 | 10 → 0 → 10 → 0 → 10 | 9 → 0 → 9 → 0 → 9，笔默认收起 |
| 穿衣与脱衣的启用动骨数 | 32 ↔ 17 | 26 ↔ 17 |
| 一个原衣装形态键的最大蒙皮位移 | 28.332 mm | 29.215 mm |
| 形态键回到原默认值后的位移 | 0 mm | 0 mm |
| Unity SDK 动骨回放 | 站立和抬臂各 36 帧 | 站立和抬臂各 36 帧 |

在 Quiet Quill 的笔近景中，能看到 Repi 持笔与笔尖。Lime 对照以实际适配使用的 FBX 为输入，身体材质在该预览显示为粉色。原包另有找不到的贴图引用。Blue Dragon 缺反射 Cubemap，Quiet Quill 的笔材质缺原贴图。

两套保留外观复核。Blue Dragon 的露趾绑带鞋需要结合原版露肤设计复查绑带和鞋底。Quiet Quill 仍可见靴尖露脚，站立与抬臂回放中上衣仍测到局部相交。后续应从当前穿着菜单状态定位问题层，再按同机位和同动作对照局部修形。

实际候选位于隔离工程的 `Assets/AvatarWorkbenchFreshWardrobe/dragon-baseline/GarmentFit/Preview.prefab` 和 `Assets/AvatarWorkbenchFreshWardrobe/quill-final/GarmentFit/Preview.prefab`。Unity Authoring EditMode 252/252。Codex 和 Antigravity 的 Windows 包完成解包校验、新装和升级，回归分别为 68/68 和 82/82。道具通过 Unity 编辑器中的构建后控制器取样，T10 和进游戏测试按约定跳过。
