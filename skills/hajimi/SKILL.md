---
name: hajimi
description: 用户明确提到哈基米、想显示或关闭哈基米额度挂件、查看或刷新挂件上的 Gemini 额度时使用。仅支持 Windows。
---

以本技能文件所在目录为起点，在其上两级的插件根目录运行 `scripts/Hajimi.ps1`。请勿从用户当前项目查找同名脚本。

根据用户意图，在插件根目录用 `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File .\scripts\Hajimi.ps1 -Action <操作>` 执行一次。

- 显示、启动或唤回挂件用 `Show`，刷新并弹出额度用 `Refresh`。
- 只问剩余多少额度时用 `Usage`，按返回的 Gemini 窗口、剩余量和本地重置时间回答。读取失败时报告原因。
- 关闭挂件用 `Exit`。检查运行状态用 `Status`。

挂件跟随 Antigravity 桌面窗口，切换到其他应用时收起。开启「回复与提问提醒」后，主会话完成回答或发起交互式提问时会短暂弹出。右键菜单可调整角色和气泡大小，或清除挂件内存中的额度缓存。
