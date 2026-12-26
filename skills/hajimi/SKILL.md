---
name: hajimi
description: 用户明确要求唤回或退出哈基米额度挂件，或查看或刷新挂件上的 Gemini 额度时使用。
---

请以这个技能文件上两级的插件根目录为工作目录。只调用已安装插件中的 `./bin/Hajimi`。

- 显示挂件用 `./bin/Hajimi --show`，让挂件重新读取并展示额度用 `./bin/Hajimi --refresh`。
- 查看是否运行用 `./bin/Hajimi --status`，退出用 `./bin/Hajimi --exit`。
- 仅当用户明确要求把额度返回到对话时用 `./bin/Hajimi --usage`。独立进程可能无法使用桌面端的会话，取决于用户的设置和备用 CLI 登录状态。

若未运行，提示用户确认全局插件已启用并重启 Antigravity。不要读取或输出令牌、环境变量或会话内容。
