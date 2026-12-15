# Antigravity 会话与工作台

工作台的“发送给 Antigravity”把原话、精确候选、圈选图标识和资源选择保存在本机任务中，同时复制本条请求的接手指令。用户在当前工程的 Antigravity 聊天里粘贴并发送。

1. 在 `awb_workbench` 调用 `workbench_status`，保存返回的 `consumer_session`。在 `awb_unity` 调用 `list_unity_instances` 匹配精确 Unity 工程。宿主显示加前缀的名称时，使用插件面板列出来的实际工具。只有一个 Unity 实例与完整路径匹配才做本次写入。
2. 用 `context_select` 选提示里这个项目的准确任务绑定，然后 `task_read`、`feedback_read`。给了反馈 ID 就读取该条。读取已有原图使用 `feedback_image`，仅在用户要求或本次任务确实需要时将图片提供给当前会话。
3. 现场改动前用 `consumer_lease` 的 `connect` 和 `busy`，会话参数用本进程 `workbench_status` 给出的值。通过 `feedback_ack` 写 `seen`、`processing_feedback`。预览时改为 `idle`，保留租约。收到 `USER_EDITING` 时结束当前写入、释放自己的租约，等用户交回并发起复查。
4. 修改结束按 [收尾检查](finish-check.md) 调用 Unity 检查。回执用 `addressed` 表示已回复。附上菜单与外观的真实操作记录。收尾失败或需要用户处理时照实写，结束后用 `disconnect`。
5. 遇到连续相同故障，沿源配置、作者控制、处理后候选和当前预览找到第一处不一致。衣柜互斥可用 `scripts/emit_ma_probe.py` 生成只读查询。插件加载和 MCP 通信成功对应接入测试，角色的外观要在本次候选上实际复查。
