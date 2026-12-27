# 哈基米额度挂件 · Antigravity（反重力）插件

「哈基米额度挂件」是 [JiaShi-cpu389](https://github.com/JiaShi-cpu389) 为 **Antigravity（反重力）桌面端** 开发的社区插件。

安装后，哈基米会出现在 Antigravity 窗口边缘。点一下她，就能查看 Gemini 剩余额度和下次重置时间。切换到其他应用时，她会自动隐藏。有新回答或需要你回答问题时，她会短暂出现。

> [Linux 分支](https://github.com/JiaShi-cpu389/antigravity-hajimi/tree/linux) 和 [macOS 分支](https://github.com/JiaShi-cpu389/antigravity-hajimi/tree/macos) **仍在测试阶段**。如需试用，请按对应分支的 README 安装。下方安装包和安装步骤仅适用于 Windows。

**[下载 Windows 正式版 v1.2.7](https://github.com/JiaShi-cpu389/antigravity-hajimi/releases/download/v1.2.7/antigravity-hajimi-1.2.7.zip)** · [安装](#安装) · [更新设置](#更新设置) · [使用说明](#怎么玩) · [额度获取原理](#额度获取原理) · [开发历史](docs/开发历史.md)

![左侧是默认的紫发哈基米，右侧是炫彩哈基米](docs/preview.png)

哈基米的原始角色设计来自 **zipzipzipe**。左图是默认的紫发「哈基米」，右图是「炫彩哈基米」，蓝紫色发丝上带有柔和的欧泊虹光。

右键点击哈基米，展开「形象与大小」即可切换。挂件会记住你的选择，两套形象均支持深色和浅色模式。

*图中额度为演示数据。实际显示以当前登录账号返回的窗口为准。*

## 安装

**正常使用只需登录反重力桌面端，无需单独安装或登录 CLI。**

1. 在 Windows 10 或 11 的 64 位桌面环境安装支持 [Sidecars](https://antigravity.google/docs/sidecars/) 的 Antigravity 桌面客户端，登录后在「设置 → 模型配额与用量」确认能看到 Gemini 额度。
2. 完整解压安装包，打开 `antigravity-hajimi` 文件夹，双击 `install.cmd`。安装程序调用 Windows 自带的 .NET Framework 4.8 编译器，在当前用户的[全局插件目录](https://antigravity.google/docs/plugins/)安装并启用挂件，无需管理员权限。
3. 切到 Antigravity，哈基米默认待在窗口右下角。若客户端没有自动加载插件，请重新打开 Antigravity。

### 备用 CLI 登录

从 v1.2.3 起，安装程序只记录检测到的 [Antigravity CLI](https://antigravity.google/docs/getting-started/?tab=cli) 路径，供备用查询使用。安装时不再启动 CLI 校验插件。CLI 可复用 Windows 凭据管理器中已有的有效登录状态。挂件不会主动发起登录。

桌面端暂时读不到额度时，挂件才会尝试备用 CLI。**只有 CLI 尚未登录、已退出或登录已过期时，才需要手动登录。** 看到气泡提示「请先运行 `agy login`」时，请按以下步骤操作。

1. 打开 PowerShell，运行 `agy login`。
2. 在浏览器中选择**与反重力桌面端相同的 Google 账号**，按提示完成授权。
3. 回到 PowerShell，运行 `agy login --status` 检查登录状态。若没有显示文字，可运行 `$LASTEXITCODE`，返回 `0` 表示已登录。确认后，右键点击哈基米，选择「刷新额度」。

若 PowerShell 找不到 `agy`，可在 `agy.exe` 所在目录打开 PowerShell，将命令中的 `agy` 换成 `.\agy.exe`。若使用 1.5.22 至 1.5.27 版，请直接运行 `agy` 并按提示登录，或升级到支持 `agy login` 的版本。详见 [官方登录说明](https://antigravity.google/docs/install/?tab=cli)和 [CLI 更新日志](https://antigravity.google/docs/changelog/?tab=cli)。

### 可选安装参数

后装 CLI 的用户可重新运行 `install.cmd` 让挂件识别它。如果此前选择了仅桌面端模式，或安装程序找不到 CLI，请用下方的 `-AgyPath` 指定路径。

如希望安装和使用时都只用桌面端，请在仓库根目录运行 `.\install.cmd -DesktopOnly`。重新安装时会保留这个选择。

自定义 CLI 和数据目录时，可在仓库根目录运行下列命令。相对路径以安装包根目录为起点。以下示例把 `Tools` 和 `HajimiData` 放在与源码文件夹同一级的位置。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Install.ps1 -AgyPath "..\Tools\agy.exe" -DataDir "..\HajimiData"
```

## 更新设置

> [!IMPORTANT]
> **自行修改源码或内置素材时，请右键点击哈基米，展开「更新与缓存」，关闭「自动检查更新」。** 只关闭「静默自动更新」会切换到提醒模式。
>
> **Fork 后，自动检查和手动更新默认仍指向原仓库 [JiaShi-cpu389/antigravity-hajimi](https://github.com/JiaShi-cpu389/antigravity-hajimi/releases/latest)。** 安装原仓库的正式版会覆盖已安装副本中的改动。要保留自己的修改，建议在自己的源码中合并上游改动，再运行 `install.cmd`。

**v1.2.0 或更早版本的用户请手动安装一次最新版。** v1.2.1 用户可在挂件内直接升级。沿用原数据目录即可保留个人设置和通过右键菜单添加的台词、形象及音效。此后默认静默更新，右键点击哈基米即可查看当前版本，展开「更新与缓存」可调整更新方式。

| 想要的效果 | 「更新与缓存」中的设置 |
| --- | --- |
| 静默更新（默认） | 同时开启「自动检查更新」和「静默自动更新」，发现正式新版后自动下载、校验并安装 |
| 只提醒 | 保留「自动检查更新」，关闭「静默自动更新」。同一新版只提醒一次，点击气泡确认后才下载 |
| 完全手动 | 关闭「自动检查更新」。需要时点击「手动更新」，有新版时确认后安装 |

挂件在反重力位于前台、没有其他提示时检查[最新正式版](https://github.com/JiaShi-cpu389/antigravity-hajimi/releases/latest)。**自动检查每 24 小时最多一次**，断网或重启也不会反复检查。点击更新气泡或菜单里的更新按钮时，挂件会先重新获取发布信息，再请你确认。已安装同版本的用户不会重复下载。若新版未自动加载，请重新打开反重力。

更新检查通过系统网络设置访问 GitHub 的[公开 Release 接口](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)，与额度查询相互独立。挂件不会向 GitHub 发送登录凭据、额度或会话内容。安装前会核对 ZIP 的 SHA-256、[作者签名](src/Publisher.cs)（RSA-PSS）和包内版本。校验失败时停止安装。

### 更新中断后如何修复

从 v1.2.2 起，如果升级过程中写入或校验失败，安装器会尝试还原旧版。从 v1.2.5 起，使用安装包覆盖安装时也会尝试还原，首次安装会先在临时目录完成编译和校验。解决文件占用、磁盘空间或权限问题后，可以右键手动重试。断电、强制结束安装进程或还原失败时，若挂件无法启动或一直要求重新安装，请按以下步骤修复。

1. 退出挂件和 Antigravity。备份原安装目录中的 `local.json`、全局 `config.json` 和个人数据目录（含 `settings.json` 和 `custom`）。
2. 从[本项目正式发行页](https://github.com/JiaShi-cpu389/antigravity-hajimi/releases/latest)下载与安装目录中 `plugin.json` 版本相同或更高的安装包，**完整解压到另一个目录**，从那里运行 `install.cmd`。自定义安装请沿用原 `-ConfigDir`、`-DataDir` 等参数。不要运行受损目录中的脚本、传入旧的 `-UpgradeFrom` 或手改版本号。
3. 普通安装会重新计算路径并启用插件。核对配置和数据位置，确认安装成功后重新打开 Antigravity，右键查看版本并检查更新。如果清单丢失、损坏或插件名称不符，先核实目录并从可信备份恢复，保留个人数据。

**安装目录是联接时**　v1.2.3 支持用 Windows 目录联接将整个 `plugins` 目录迁到其他本地磁盘。如果 v1.2.2 因此拒绝安装，可保留联接，退出 Antigravity 后解压新版安装包，从解压目录运行 `install.cmd`。挂件自身的 `antigravity-hajimi` 目录及其子目录仍需是普通目录。跨盘数据和 CLI 使用的 `hajimi-links` 不受影响。

**安装完成后仍显示旧版时**　旧进程可能还没退出。完全退出并重新打开 Antigravity，在挂件右键菜单中核对实际运行的版本。

## 怎么玩

| 操作 | 效果 |
| --- | --- |
| 左键点哈基米 | 查看 Gemini 剩余额度及本地重置时间 |
| 点气泡正文 | 有提醒时关闭提醒。平时从 39 句内置台词和个人台词中随机抽一句，每轮每句出现一次，换轮时避开最近 5 句 |
| 拖动哈基米 | 靠边自动吸附，吸附到左边时镜像，右边时恢复。拖到中间会保留原朝向，重启后记住位置和朝向 |
| 悬停后点「☰」或直接右键 | 刷新或清除额度缓存、调节角色和气泡大小、开关提醒、切换形象和音效、管理自定义内容、复位或退出 |

把鼠标移到哈基米身上，右上角会出现「☰」。点击后菜单在按钮上方展开，靠近屏幕顶端时改放在角色旁边。角色翻转时按钮移到左上角。直接右键仍在鼠标附近打开菜单。移开鼠标后按钮自动隐藏，后台提醒不显示按钮。

点「☰」和右键打开的是同一个菜单。菜单会显示当前形象、音效和更新方式。点分组标题可以展开或收起，切换分组时会自动收起上一组。退出后，可在 Antigravity 里说“显示哈基米额度挂件”来唤回。

![哈基米右键菜单，从左到右依次为收起状态、点击音效和形象与大小](docs/menu.png)

> 气泡下面的四角星藏着一个小彩蛋，试着点三次。想直接玩「接星星」，可以在右键菜单里点哈基米的头像。移动鼠标或按左右方向键接星星，空格暂停或继续，切换窗口会自动暂停。每局 20 秒，最高分只保存在本机。

### 点击音效

右键展开「点击音效」，点名称即可试听并使用，菜单会保持展开。再点一次可重听。选择「静音」可同时关闭角色和彩蛋音效，点「＋ 自定义」可导入自己的点击音效。

彩蛋复用三款内置音效。点气泡尾星和接住普通星时播放「星砂轻触」，金星播放「双星铃」，结算播放「午后和弦」。切换角色点击音效不会改变这组声音。

- **按下、松开各响一次**　嘀嘟（默认）、鸭鸭。
- **只在按下时响一次**　软糖猫爪、布丁木琴、星砂轻触、双星铃、魔法滑音、午后和弦、歪头喵、撒娇喵。

连续点击可以叠加播放。挂件会记住上次选择。

### 额度显示

点一下哈基米，就能看到当前账号的 Gemini 额度。如果账号同时有 5 小时额度和周额度，气泡会在上方显示 5 小时额度，下方显示周额度。每项余量下面都有对应的重置时间。

| 仅周额度 | 5 小时额度＋周额度 |
| :---: | :---: |
| <img src="docs/quota-weekly.png" width="320" alt="仅显示本周剩余额度、进度条和重置时间"> | <img src="docs/quota-dual.png" width="320" alt="同一气泡分别显示 5 小时和本周的剩余额度与重置时间"> |

*图中的百分比和时间均为演示数据。实际显示取决于当前账号返回的额度信息。*

### 额度获取原理

**左键查看**时，哈基米通过反重力桌面端的本地接口读取 Gemini 额度摘要，优先复用客户端已有的数据，在气泡里显示剩余额度和重置时间。读取成功时无需启动 CLI。

**右键选择「刷新额度」**会请桌面端主动更新额度，可能需要联网。只有桌面端无法返回有效额度时，挂件才会尝试已配置的官方 [`agy usage --json`](https://antigravity.google/docs/cli/commands/usage/)。挂件在启动和闲置时不会主动查询额度。如遇登录提示，请参阅[备用 CLI 登录](#备用-cli-登录)。

如果某个额度窗口已到重置时间，挂件会丢弃整份过期读数。桌面端返回过期读数时仍可使用备用 CLI。如果备用结果也过期，请稍后刷新。

## 调整大小

右键点击哈基米，展开「形象与大小」，分别拖动「角色大小」和「气泡大小」，也可以点击数字框输入百分比后按回车。范围为 60% 至 160%，每档相差 5 个百分点。调节时实时预览，松开后自动保存。旧版的大小设置会作为两项的初始值。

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

右键点击哈基米，选择「自定义内容」。修改后立即生效。

- **台词**　输入后可以先点「试说」，再点「添加」。单句最多 60 个字符、4 行，支持编辑和删除。
- **形象**　选择「导入并使用…」，支持 PNG、JPG 和 JPEG，单张最大 12 MB、1600 万像素。推荐使用透明背景的 PNG。
- **音效**　导入 WAV 或 MP3，单个文件最大 5 MB。按下角色时播放，连续点击可以叠加。建议选用短音效。

个人台词和导入副本保存在数据目录的 `custom` 文件夹里。删除素材只会移除导入副本。选择「恢复内置」可切回上次使用的内置形象或音效。升级时沿用原数据目录即可保留这些内容。

## 额度和隐私

- 桌面端读取已在 Windows 版 Antigravity 2.42.0 验证。客户端内部的 `RetrieveUserQuotaSummary` 接口可能随版本变化。仅桌面端模式下，读取失败时挂件会直接提示。
- 挂件常驻一个进程，连续点击会合并为一次查询。普通查询期间点「刷新额度」，挂件会在查询结束后补刷一次。离开额度卡片或切到其他应用会取消这次补刷。备用 CLI 的有效结果可复用 60 秒，期间仍优先尝试桌面端。挂件只为本次 CLI 查询设置 [`AGY_CLI_DISABLE_AUTO_UPDATE=true`](https://antigravity.google/docs/cli/troubleshooting/)，避免更新检查弹出 Windows Terminal。提醒事件会短暂运行钩子。
- 刷新时若上次读数距今不足 5 分钟且没有跨过重置点，会先显示该读数、读取时间和「更新中」。到达重置时间后，旧额度卡片会自动收起。右键选择「更新与缓存」→「清除额度缓存」会取消正在进行的查询并清空挂件内存中的结果，不清除 Antigravity 自己的缓存。需要最新数据时请用「刷新额度」。
- 事件处理程序从客户端传来的数据中提取事件类型和会话编号，通过本机管道通知挂件。开启提醒时，挂件只在提问事件发生后，按编号从本机 Antigravity 的 `conversation_summaries.db` 只读查询对应的标题。标题可能出现在其他应用上方。挂件不保存事件、标题或对话正文，不读屏，不读取密钥文件。
- 插件安装在用户主目录下的 `.gemini/config/plugins/antigravity-hajimi`。安装程序在 `.gemini/config/config.json` 中启用 `plugins["antigravity-hajimi"]` 和 `sidecars["antigravity-hajimi/hajimi"]`。启动程序在插件的 `bin` 目录，安装副本的 `local.json` 使用相对于插件根目录的路径。
- 如果工具或数据与插件不在同一盘，安装程序会在配置目录的 `hajimi-links` 下创建本机目录联接。移动跨盘目标后，请用新位置重新运行安装命令。迁移个人数据时，保留 `settings.json` 和整个 `custom` 文件夹。
- 默认数据目录为 `%USERPROFILE%\.gemini\antigravity\sidecar_data\antigravity-hajimi\hajimi\data`。`settings.json` 记录位置、朝向、形象、大小、音效、提醒、更新偏好和接星星的最高分。`update-state.json` 记录版本检查时间、候选版本、包大小、摘要和提醒、安装状态。启动失败时，`startup.log` 只记录异常类型。客户端自行管理运行日志。

### 额度查询走哪条网络

挂件使用 Antigravity 启动插件时提供的本机会话，仅向本机回环地址请求额度摘要，不接受重定向。会话凭据不会写入配置或日志，也不会传给备用 CLI。是否需要联网由桌面端决定，外网请求由桌面端的后台服务处理。挂件不绑定代理软件，不保存代理地址，也不修改系统网络设置。

备用 CLI 仅在需要时单独建立连接，优先使用 [Windows 系统网络设置](https://antigravity.google/docs/troubleshooting/)。若使用按应用分流的 VPN，可将 `agy.exe` 与 Antigravity 的后台服务放入同一规则，或选择仅桌面端模式。

## 修改与验证

自行维护源码时，请先[关闭自动检查更新](#更新设置)。

修改 [assets/quotes.json](assets/quotes.json) 中的 `text` 可换台词，`\n` 表示换行。内置台词和个人台词机会相同，只差换行的台词只计一次。重启挂件或增删、修改台词时会开始新一轮。重新运行 `install.cmd` 更新本机副本。只改台词时，下次点击气泡即可读取新内容。

开发者可从仓库根目录运行以下命令。离线检查使用虚构额度并将测试程序和预览图放到指定的仓库外目录。

```powershell
agy plugin validate --strict .
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Smoke.ps1 -OutputDirectory ..\hajimi-tests
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tests\UpdateRecovery.ps1
```

本地安装只要求挂件程序用于更新的三段版本号与 `plugin.json` 一致。发布时再同步核对 Windows 清单和文件版本。开发者可用上方的 `--strict` 主动查看所有警告。

要离线复测正式包升级，从 [v1.2.1](https://github.com/JiaShi-cpu389/antigravity-hajimi/releases/tag/v1.2.1) 和 [v1.2.2](https://github.com/JiaShi-cpu389/antigravity-hajimi/releases/tag/v1.2.2) 各下载 `antigravity-hajimi-版本号.zip` 与同名 `.zip.sig`，按原文件名放在同一个目录。使用 64 位 Windows PowerShell 5.1 运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tests\ReleaseUpgrade.ps1 -ReleaseDirectory ..\hajimi-releases
```

[升级测试](tests/ReleaseUpgrade.ps1) 使用[固定的发布信息](tests/fixtures/release-v1.2.2.json)、临时安装目录和模拟 CLI，调用旧版更新器验签、安装和回滚，并分别检查正式版和当前源码的进程接管。要覆盖跨盘路径，追加 `-OtherDriveDirectory` 并指定与 `%TEMP%` 不同盘的可写目录。

离线测试中的 `timeout-manual-relaunch` 由脚本在超时后再次启动挂件。要验证 [Antigravity 的重启策略](https://antigravity.google/docs/sidecars/)，需在独立 Windows 测试账号中使用桌面端。分别记录首次启动、超时退出和宿主再次启动的进程编号及时间，排除 `--hook` 提醒进程。确认新版就绪信号、右键菜单版本和唯一常驻实例后，再判定接管成功。手动重开客户端的结果单独记录。

诊断命令请指向已安装的副本。`Status` 只能检查共享的退出事件是否存在，无法区分新旧版本。可将 `Status` 换成 `Show`、`Refresh`、`Usage` 或 `Exit`。`Refresh` 会通知运行中的挂件刷新。`Usage` 在当前进程直接查询。普通终端通常没有桌面端提供的会话，只能使用已配置的备用 CLI。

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
