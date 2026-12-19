# 哈基米额度挂件 · Antigravity（反重力）插件

「哈基米额度挂件」是 [JiaShi-cpu389](https://github.com/JiaShi-cpu389) 为 **Windows 版 Antigravity（反重力）** 开发的社区插件。

安装后，哈基米会出现在 Antigravity 窗口边缘。点一下她，就能查看 Gemini 剩余额度和下次重置时间。切换到其他应用时，她会自动隐藏。有新回答或需要你回答问题时，她会短暂出现。

[安装](#安装) · [使用说明](#怎么玩) · [开发历史](docs/开发历史.md)

![左侧是默认的紫发哈基米，右侧是炫彩哈基米](docs/preview.png)

哈基米的原始角色设计来自 **zipzipzipe**。左图是默认的紫发「哈基米」，右图是「炫彩哈基米」，蓝紫色发丝上带有柔和的欧泊虹光。

右键点击哈基米，在「形象」菜单中即可切换。挂件会记住你的选择，两套形象均支持深色和浅色模式。

*图中额度为演示数据。实际显示以当前登录账号返回的窗口为准。*

## 安装

1. 使用 Windows 10 或 11 的 64 位桌面环境，安装支持 [Sidecars](https://antigravity.google/docs/sidecars/) 的 Antigravity 桌面客户端。
2. 安装 [Antigravity CLI](https://antigravity.google/docs/getting-started/?tab=cli) 1.5.22 或更高版本。用和桌面端相同的账号登录，执行 `agy usage --json` 确认可读取额度。仅使用 Gemini API 密钥的会话不支持这条命令。
3. 将整个仓库解压到本地，双击 `install.cmd`。安装程序调用 Windows 自带的 .NET Framework 4.8 编译器，在当前用户的[全局插件目录](https://antigravity.google/docs/plugins/)安装并启用挂件，无需管理员权限。
4. 切到 Antigravity，哈基米默认待在窗口右下角。若当前客户端未重新加载插件，重新打开 Antigravity 即可。

自定义 CLI 和数据目录时，可在仓库根目录运行下列命令。相对路径以安装包根目录为起点。以下示例把 `Tools` 和 `HajimiData` 放在与源码文件夹同一级的位置。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Install.ps1 -AgyPath "..\Tools\agy.exe" -DataDir "..\HajimiData"
```

## 怎么玩

| 操作 | 效果 |
| --- | --- |
| 左键点哈基米 | 查看 Gemini 剩余额度及本地重置时间 |
| 点气泡 | 有提醒时关闭提醒。平时从 42 句内置台词和个人台词中随机抽一句，每轮每句出现一次，换轮时避开最近 5 句 |
| 拖动哈基米 | 靠近窗口边缘自动吸附，左侧会镜像，位置可记住 |
| 右键 | 刷新或清除额度缓存、调节角色和气泡大小、开关提醒、切换形象和音效、管理自定义内容、复位或退出 |

默认音效为「嘀嘟」，按下和松开各响一声。连续点击可以叠加播放。右键可切换到「鸭鸭」、静音或导入自己的音效。退出后，可在 Antigravity 里说“显示哈基米额度挂件”来唤回。

### 额度显示

点一下哈基米，就能看到当前账号的 Gemini 额度。如果账号同时有 5 小时额度和周额度，气泡会在上方显示 5 小时额度，下方显示周额度。每项余量下面都有对应的重置时间。

| 仅周额度 | 5 小时额度＋周额度 |
| :---: | :---: |
| <img src="docs/quota-weekly.png" width="320" alt="仅显示本周剩余额度、进度条和重置时间"> | <img src="docs/quota-dual.png" width="320" alt="同一气泡分别显示 5 小时和本周的剩余额度与重置时间"> |

*图中的百分比和时间均为演示数据。实际显示取决于当前账号返回的额度信息。*

## 调整大小

右键点击哈基米，分别拖动「角色大小」和「气泡大小」，也可以点击数字框输入百分比后按回车。范围为 60% 至 160%，每档相差 5 个百分点。调节时实时预览，松开后自动保存。旧版的大小设置会作为两项的初始值。

## 桌面提醒

当 Antigravity 不在前台时，哈基米会在桌面右下角弹出提醒，几秒后自动收起，不会打断你在当前窗口里的输入。点击气泡可以提前关闭提醒。

| 会话提问 | 任务结束 |
| :---: | :---: |
| <img src="docs/reminder-question.png" width="320" alt="哈基米提示「哈基米插件测试」会话向你提问了一个问题"> | <img src="docs/reminder-complete.png" width="320" alt="哈基米提示 Antigravity 有新的回答"> |

- **会话提问**　主会话调用 `ask_question` 时，气泡会显示会话名。读不到标题时，显示会话编号的前 8 位。普通文字提问和操作审批不会触发这条提醒。
- **任务结束**　主会话正常完成且后台任务都已结束时，哈基米会提醒你查看新回答。取消、出错或子任务结束时不会提醒。

「回复与提问提醒」默认开启，可在右键菜单中关闭。弹出提醒不会触发额度查询。

安装程序在插件目录生成 `hooks.json`，通过 [Antigravity 的原生事件](https://antigravity.google/docs/hooks/) 接收 `Stop` 和 `PreToolUse`。更新后若未收到提醒，请重新打开 Antigravity，并检查插件的钩子是否启用。

## 自定义

右键点击哈基米，选择「自定义台词、形象和音效…」。修改后立即生效。

- **台词**　输入后可以先点「试说」，再点「添加」。单句最多 60 个字符、4 行，支持编辑和删除。
- **形象**　选择「导入并使用…」，支持 PNG、JPG 和 JPEG，单张最大 12 MB、1600 万像素。推荐使用透明背景的 PNG。
- **音效**　导入 WAV 或 MP3，单个文件最大 5 MB。按下角色时播放，连续点击可以叠加。建议选用短音效。

个人台词和导入副本保存在数据目录的 `custom` 文件夹里。删除素材只会移除导入副本。选择「恢复内置」可切回上次使用的内置形象或音效。升级时沿用原数据目录即可保留这些内容。

## 额度和隐私

- 挂件每次查询只调用一次官方 [`agy usage --json`](https://antigravity.google/docs/cli/commands/usage/)，只显示 Gemini 分组的额度。查询失败会显示提示。
- 挂件常驻一个进程，查询时才启动 CLI，收到提醒事件时会短暂运行钩子。首次跟随窗口时预读一次，之后按需查询，闲置时不轮询。连续点击共用正在进行的查询。
- 60 秒内可直接显示有效结果。刷新时，若上次读数距今不足 5 分钟且尚未到达重置时间，气泡会先显示该读数、查询时间和「更新中」。CLI 输出完整的新额度后立即预览，正常退出后才写入缓存。重置时间一到，旧读数就不再用于预览。
- 为避免短暂弹出 Windows Terminal，挂件只给本次额度查询设置 [`AGY_CLI_DISABLE_AUTO_UPDATE=true`](https://antigravity.google/docs/cli/troubleshooting/)，跳过 CLI 的后台更新检查。正常使用 CLI 时仍按原有设置更新。查询进程在独立的 Windows 桌面中运行，系统限制创建桌面时退回隐藏窗口的启动方式。
- 挂件只在进程内存里缓存额度。右键选择「清除额度缓存」会取消当前查询、清除上次结果和重试等待时间。下次点击重新查询。退出挂件也会清空缓存，个人设置、自定义内容和 CLI 登录状态不受影响。
- 事件处理程序从客户端传来的数据中提取事件类型和会话编号，通过本机管道通知挂件。开启提醒时，挂件只在提问事件发生后，按编号从本机 Antigravity 的 `conversation_summaries.db` 只读查询对应的标题。标题可能出现在其他应用上方。挂件不保存事件、标题或对话正文，不读屏，不读取密钥文件。登录和额度请求由官方 CLI 处理。
- 插件安装在用户主目录下的 `.gemini/config/plugins/antigravity-hajimi`。安装程序在 `.gemini/config/config.json` 中启用 `plugins["antigravity-hajimi"]` 和 `sidecars["antigravity-hajimi/hajimi"]`。启动程序在插件的 `bin` 目录，安装副本的 `local.json` 使用相对于插件根目录的路径。
- 如果工具或数据与插件不在同一盘，安装程序会在配置目录的 `hajimi-links` 下创建本机目录联接。移动跨盘目标后，请用新位置重新运行安装命令。迁移个人数据时，保留 `settings.json` 和整个 `custom` 文件夹。
- 默认数据目录为 `%USERPROFILE%\.gemini\antigravity\sidecar_data\antigravity-hajimi\hajimi\data`。`settings.json` 只记录位置、形象、角色与气泡大小、音效和提醒开关。启动失败时，`startup.log` 只记录异常类型。客户端自行管理运行日志。

### 额度查询走哪条网络

[Windows 版 Antigravity 2.39.0 及以上](https://antigravity.google/docs/troubleshooting/)使用系统代理。挂件优先让官方 CLI 按当前用户的 Windows 网络设置连接。挂件不绑定任何代理软件，不保存代理地址，也不修改系统或客户端设置。

从终端或安装程序手动启动挂件时，查询不会继承终端的代理变量。由 Antigravity 自动启动时，只有在 Windows 未配置手动代理、自动配置脚本或自动检测时，才会向 CLI 传递客户端提供的 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY` 和 `NO_PROXY`。查询失败时，挂件会提示错误，不会自行切换到其他线路重试。

`agy.exe` 单独建立连接。若 VPN 或网络工具按应用分流，请把 `agy.exe` 和 Antigravity 的桌面端及后台服务放在同一条规则中。按域名分流或使用自动代理脚本时，实际出口取决于各自的请求和网络规则。

## 修改与验证

修改 [assets/quotes.json](assets/quotes.json) 中的 `text` 可换台词，`\n` 表示换行。内置台词和个人台词机会相同，只差换行的台词只计一次。重启挂件或增删、修改台词时会开始新一轮。重新运行 `install.cmd` 更新本机副本。只改台词时，下次点击气泡即可读取新内容。

开发者可从仓库根目录运行以下命令。离线检查使用虚构额度并将测试程序和预览图放到指定的仓库外目录。

```powershell
agy plugin validate --strict .
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Smoke.ps1 -OutputDirectory ..\hajimi-tests
```

诊断命令请指向已安装的副本。可将 `Status` 换成 `Show`、`Refresh`、`Usage` 或 `Exit`。`Usage` 会发起一次真实查询。若同一数据目录正在查询，命令会提示稍后重试。

```powershell
Push-Location (Join-Path $HOME '.gemini\config\plugins\antigravity-hajimi')
try { powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Hajimi.ps1 -Action Status }
finally { Pop-Location }
```

## 停用和卸载

右键退出可结束当前进程。长期停用可在 Antigravity 的插件管理中禁用哈基米。卸载时先退出挂件，再运行 `agy plugin uninstall antigravity-hajimi`。依需清理自己的挂件数据目录，以及配置中若仍保留的 `antigravity-hajimi/hajimi` 条目。

## 项目声明

这是社区项目，与 Google 无隶属关系。发行包不含 Antigravity 客户端、CLI、个人配置或登录凭据。

本项目的原创代码采用 [MIT 许可证](LICENSE)。角色署名和素材说明见 [NOTICE](NOTICE)。
