---
name: assemble-vrchat-avatar-antigravity
description: Use with the VRChat Avatar Workbench in Google Antigravity to handle a Unity Avatar edit, outfit, accessory, menu, screenshot correction, optimization request, or read-only connection check.
---

# 改模工作台 · Google Antigravity

从用户选中的角色、素材、最新需求和明确限制开始。先读取 [Antigravity 接入](references/host.md)，核对工作台、Unity 实例、原请求和候选。用户只要求检查接入时，只做只读操作。

跨模型衣装或配件缺少目标版时，先确认当前输入是作者原件、已有适配版本还是转换输出。用户排除 MochiFitter，或本机没有可用转换器且用户允许其他方法时，从原衣装建立可编辑副本，按[跨本体衣装适配](references/cross-body-fit.md)选择刚性挂点、共骨架装配或异构蒙皮修正。按[适配记录与接手](references/fit-review.md#manual-outfit-fit)保留候选和复现步骤。

1. 逐次处理候选上的实际改动。定位作者原版、已保存可编辑版本和当前预览的对象。保留作者的素材和开关，按 [安装与修复路线](references/routes.md) 使用原生适配、作者方法或用户指定方案。用户要求自己做时，按 [收尾与人工交接](references/finish-check.md) 回写 `waiting_user` 并交还编辑权。
2. 装衣服或接菜单时，先确认一件真实衣片能从本地预览菜单切过去并切回，随后再处理同批资源。按 [预览入口](references/preview-api.md) 核对同一候选、受影响的状态和默认回切。每套服装按[穿模、形态键与动骨复查](references/fit-review.md)实测，逐件记录菜单回切、每个相关身材滑条、局部原图及衣物自己的动骨。长袖使用双侧屈肘取图模板，打开每个角度的正常图和差异图。修后重烘焙，再从用户菜单复测。
3. 仅在用户要求优化或完整成品时用 [优化路线](references/optimization.md)，按本次明确授权决定是否本地 SDK 构建。头像上传和 Build & Test 分别由用户明确授权。
4. 完成后跑 [静态收尾检查](references/finish-check.md)，将修好和仍待处理的事项回复到同一个反馈 ID。菜单和外观如有实测，分别记录操作与观察。遇到无法读图、未运行菜单或没有可用素材时，记下缺口和可继续的动作。按逐套数值回执列出实测滑条、交叉端点和未动骨点。视觉缺口保留为待复查。反馈要求修复时，只有实际保存并复测的修复才能结案。仍有穿模、未修或需要用户接手时回写 waiting_user，列明已完成与待处理部位，菜单与外观观测可随交接一并保存。读回 waiting_user 和非活动租约确认交接。用户只要求审计时可以提交有缺陷的复查结论。
