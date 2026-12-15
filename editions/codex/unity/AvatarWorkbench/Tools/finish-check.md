# 收尾检查与回复闸门

回复 `addressed` 之前必须在 Unity 跑一次收尾检查。回复工具（MCP `feedback_ack`、`codex_feedback.py ack`）会核对检查时间晚于这条请求；没有检查就拒绝，并返回 `FINISH_CHECK_REQUIRED`。检查结果会自动附到请求上，用户在工作台卡片上直接看到，所以回复里不要写与检查结果矛盾的结论。

本文件随插件装在工程的 `Assets/AvatarWorkbench/Tools/finish-check.md`，内容与 Skill 里的 `references/finish-check.md` 相同；复用的旧 Skill 里没有时读工程里这份。

## 调用

通过 `execute_editor_command` 执行，只替换 JSON。`candidate_prefab` 填本次交付的修改版本（处理后或编辑版均可）；场景里正在编辑的角色会一并检查。`base` 可省略，会从身体网格推断。

```csharp
using System;
using System.Linq;
using System.Reflection;
public class EditorCommand {
    public static object Execute() {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("AvatarWorkbench.WorkbenchFinishCheck"))
            .First(t => t != null);
        return type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
            .Invoke(null, new object[] { @"{""project"":""D:/实际工程"",""candidate_prefab"":""Assets/实际路径.prefab""}" });
    }
}
```

检查只读：不保存、不修改场景或资产。修好问题后再跑一次，用最新结果回复。

## 结果怎么处理

| 代码 | 级别 | 含义 | 处理 |
|---|---|---|---|
| `MULTIPLE_ACTIVE_AVATARS` | 问题 | 场景里同时有多个激活的角色，常见是测试用的处理后副本 | 删除测试副本，或停用并标成 EditorOnly，然后保存场景 |
| `UNSAVED_SCENE` | 问题/提醒 | 有角色的场景没保存（问题）；其他场景有未保存改动（提醒） | 保存交付所在的场景；临时场景不需要保留时说明即可 |
| `CANDIDATE_MISSING` | 问题 | 指定的修改版本不存在 | 核对路径，确认已经保存 Prefab |
| `NO_AVATAR` | 问题 | 场景和指定修改版本里都没有角色 | 传入正确的 `candidate_prefab` |
| `MISSING_SCRIPT` | 问题 | 组件脚本丢失 | 补装缺的依赖，或移除确认无用的空组件 |
| `MA_MERGE_ANIMATOR_EMPTY` | 问题 | Merge Animator 没有指定控制器（NDMF MA-1300），功能不会生效 | 按作者说明指定控制器；素材缺必要文件时如实写缺口 |
| `MA_TOGGLE_TARGET_EMPTY` | 问题 | MA 开关有空目标 | 补上目标或删除空行 |
| `MA_MENU_SOURCE_MISSING` | 问题 | 菜单收集路径被普通父节点隔断，下面的菜单项无法从此处进入 | 对照正常槽位补上子菜单来源，或按原设计使用 MA Menu Group 平铺；再实际操作入口 |
| `EMPTY_SUBMENU` | 提醒 | 子菜单或菜单组的来源下没有可收集的直接子项 | 确认收集目标与是否应留空 |
| `OTHER_BODY_MESH` | 提醒 | 网格来自其他体型的素材 | 对照请求里的 `compatibility.decision`；允许安装时在回复里说明贴合风险，按用户指定范围复查实际贴合和动作，保留手动修改 |
| `BODY_MASK_KEPT` | 问题 | 某个菜单状态（多半是新加的衣柜项）隐藏了原装衣物，但身体上给那件衣物准备的遮罩形态键还在生效，换装后会缺腿、缺腰或变形 | 在这个状态里把列出的形态键复位：给这套衣服的菜单项加 MA Shape Changer（Set，值 0）；新衣服自己需要遮罩时按新衣服的范围另设。改完在工作台实际切换这个状态和原装，看腿脚 |
| `BODY_MASK_UNCHECKED` | 提醒 | 没能推算换装后的身体遮罩 | 在工作台逐个切换衣服看腿脚，回复里写明 |

`BODY_MASK_KEPT` 是按菜单默认值和每个开关静态推算的：衣物和遮罩的对应关系取自原作者自己的开关动画（脱掉这件时把哪些形态键归零）和 MA Shape Changer。它能指出“哪个状态、哪些形态键”，最终是否贴合仍以工作台实际切换的图为准。

还有“问题”时，可以在回复里写明哪些没修好以及原因，再标 `addressed`；不要把未修好的写成完成。

## 衣柜与衣片的实测记录

改衣柜时，对照一个能用的槽位，沿真实入口检查子菜单、叶项、选择参数和值、已有 Animator 的绑定路径。若新槽漏挂菜单来源，在候选上修正这个节点，保留原衣柜的互斥控制。用处理后候选的实际菜单切“原装 → 新衣 → 原装”；两套有交互时也切一次两套之间。记下入口、哪件显隐、回默认的结果。本地预览可完成这一步。

遇到袖子或其他衣片缺失，先用作者同版 Prefab 确认预期覆盖范围。用预览的 `inspect` 和相对候选的 `root_path` 对照具体衣片；`skins` 内可查网格、子网格索引数、骨骼与绑定姿势数量，以及各共享材质槽的 Shader、贴图和透明裁剪参数。若有材质属性块，渲染时还可能有额外覆盖。固定候选、姿势、网格和材质槽，每次只变一个因素。强制不透明后仍缺衣片时，先查对应网格、显隐、绑定及保存后引用。恢复正常材质后，在处理后的角色上看默认和一个受影响动作，并回切衣服再确认。

`addressed` 或 `waiting_user` 可附上本条请求的操作者实测。人工交接仍会释放租约，附带观测格式有误时回执给出 `observation_warning`。MCP 传 `observations`，例如：

```json
{"menu":{"status":"PASS","note":"在衣柜点原装→新衣→原装，衣服互斥，原装恢复"},"appearance":{"status":"FAIL","note":"同一候选的屈肘侧视图仍可见袖口缺口"}}
```

也可在 `codex_feedback.py ack` 后加 `--menu-check PASS "实际入口、顺序和结果"` 或 `--appearance-check FAIL "候选视角、姿势和现象"`。只填写实际操作或查看的项；没测可省略，也可用 `NOT_RUN` 说明原因。卡片将这些观察与静态结构检查分别展示。

## 请求里的体型决定

请求的 `compatibility` 字段来自工作台发送前的检查：所选素材在本地只有其他体型的版本。

- `decision = "skip"`：不要安装这些素材，回复里说明已跳过及原因，不要停下来再问一次。
- `decision = "install_anyway"`：照常安装，回复里说明贴合风险，收尾检查的 `OTHER_BODY_MESH` 提醒属于预期。
- `decision = "manual_fit"` 表示由用户手动适配。保留现有候选，写明需调整的衣片或绑定。
- `decision = "from_request"` 或无字段时读取用户原话。聊天里的明确选择同样有效，仅在具体方法或范围仍不清楚时问一次。

## 用户接管与复查

用户点击“我来操作”后，当前绑定进入用户编辑状态。收到 `USER_EDITING` 时结束当前写入，释放自己的租约，等待用户交回并发起复查。接管开始时还没结束的 busy 租约最多再保留 60 秒，不能续租；时间到工作台控件就交给用户，此后不要再写同一候选。用户从工作台发送新需求时会自动交回操作权，也可以手动点“交回 AI”；`workbench_status` 的 `user_editing` 变回 false 后再开始写入。

根据用户本次原话和素材范围处理跨体型请求。明确排除 MochiFitter 时，优先按用户指定的办法做。若只排除该工具，直接沿用当前任务可执行的作者方案、已适配的 Mesh/Prefab 或现有的定向编辑方法。在候选副本中只改授权范围，保留原件。没有可用方法时，完成独立可做的部分，交还该候选，指出需要用户调整的衣片或绑定。交接后停止在同一候选上写入或续租。

结束当前写入后，给 `feedback_ack` 写 `waiting_user`，备注写明候选路径或场景对象、卡住的资源、手动步骤和复查方式。该操作释放本会话的租约，保留原图和候选身份。若因绑定变化导致回执失败，仍对原绑定执行自己的 `consumer_lease disconnect`。等待期间不轮询、不重派。用户在聊天或工作台发来已改好的候选后，再读取当前对象及原请求，只检查受影响的衣片、动作、体型控制与外观。

## Unity 不可用时

确实无法连接 Unity（未打开、工程不对）时，回复备注里写“未运行收尾检查：<原因>”，回复工具会放行，并在工作台上显示“收尾检查：未运行”。
