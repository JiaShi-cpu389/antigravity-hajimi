# 哈基米额度挂件 · Linux 预览版

给 Antigravity 桌面端用的社区插件。点一下哈基米就能看 Gemini 剩余额度和重置时间。切到别的应用后，也能收到新回答或提问的气泡提醒。

[Windows 正式版](https://github.com/JiaShi-cpu389/antigravity-hajimi/tree/main) · [Linux 分支](https://github.com/JiaShi-cpu389/antigravity-hajimi/tree/linux) · [macOS 分支](https://github.com/JiaShi-cpu389/antigravity-hajimi/tree/macos)

**1.2.6-preview.1** 基于 Windows v1.2.6，用 Avalonia 重写桌面界面。目前完成了交叉编译和无界面测试，仍需在 Linux 的真实桌面上验证窗口、音效、额度读取和提醒。预览版手动更新，独立于 Windows 正式发布渠道。

<p align="center">
  <img alt="周额度" src="docs/quota-weekly.png" width="29%">
  <img alt="5 小时与周额度" src="docs/quota-dual.png" width="29%">
  <img alt="接到提问" src="docs/reminder-question.png" width="29%">
</p>

上图由预览版界面离屏渲染，额度和会话编号为示例。

## 安装

支持带图形桌面的 glibc Linux，按 `uname -m` 选择 x86_64 对应的 `linux-x64` 或 aarch64 对应的 `linux-arm64`。云端虚拟机请先进入桌面会话。纯 SSH 可运行资源检查，无法显示挂件。

- 界面需要 X11 或 XWayland、常规桌面共享库和中文字体。若图形桌面缺字，可安装 Noto CJK。透明区域需要桌面合成器。
- X11 通过活动窗口标识判断前台应用。Wayland 环境无法可靠识别时，挂件会保持显示，前台也可能弹提醒。
- 音效按顺序查找系统的 `pw-play`、`paplay` 或 `aplay`。没有播放器时静音。云桌面还需启用音频转发。

安装器需要 Python 3.9 或更高版本。请用当前桌面账户操作，先退出 Antigravity，不需要管理员权限。

### 从源码安装

准备 .NET 10 SDK 和 Git。第一次编译需要访问 NuGet。

```sh
git clone --branch linux --single-branch https://github.com/JiaShi-cpu389/antigravity-hajimi.git
cd antigravity-hajimi
dotnet run --project app/Hajimi.csproj -- --check
sh ./install.sh
```

如果从 GitHub 下载了本分支的源码压缩包，解压进入含有 `install.sh` 的目录，执行最后两行即可。

### 从预览包安装

如果手上已有对应架构的自包含包和同名 `.sha256` 文件，将二者放到同一目录。预览包自带运行时，无需另装 .NET。先核对校验值，再解压。以下以 Linux x64 为例。

```sh
pkg=antigravity-hajimi-1.2.6-preview.1-linux-x64.tar.gz
sha256sum -c "$pkg.sha256" &&
  tar -xzf "$pkg" &&
  cd antigravity-hajimi &&
  ./bin/Hajimi --check &&
  sh ./install.sh
```

安装器将挂件放在 `~/.gemini/config/plugins/antigravity-hajimi`，在同级配置目录的 `config.json` 中启用插件及其 sidecar。**重新打开 Antigravity**，检查全局插件是否启用。只把源码放进插件目录会缺少启动程序。

- 更新时退出 Antigravity，使用同分支的新源码或新包再运行一次安装脚本。
- 卸载时退出 Antigravity，在解压目录或源码根目录执行 `sh ./uninstall.sh`。个人素材和设置会保留。
- 要试装到临时目录，可给两个脚本都传入相同的 `--config-dir "$sandbox"`，其中 `sandbox` 可用 `sandbox=$(mktemp -d)` 创建。这里不会启动挂件。

## 玩一玩

<p align="center">
  <img src="docs/menu.png" width="210" alt="折叠设置">
  <img src="docs/preview.png" width="240" alt="点一下小星星">
  <img src="docs/stars.png" width="230" alt="接星星">
</p>

- **左键点角色**看额度，按住拖动，贴近左右边缘时自动转向。点气泡从 39 句内置台词和自定义台词中随机抽一句，一轮内不重复。
- **打开设置**时，把鼠标移到哈基米身上，点右上角的「☰」。菜单在按钮上方展开，靠近屏幕顶端时改放在角色旁边。角色翻转时按钮移到左上角。直接右键仍在鼠标附近打开菜单。
- 菜单里可以单独调整角色与气泡大小，切换普通或炫彩形象，选择 10 组内置音效或静音。「自定义内容」支持编辑台词、导入 PNG、JPEG 图片和 WAV 音效。
- **点气泡下的小星星**会触发飞星。点右键菜单里的头像可以玩一局 20 秒的接星星，用鼠标或方向键移动，空格暂停，满分 50 分。
- **提问和回答提醒**可在菜单关闭。提问只展示会话编号前 8 位，便于区分会话。挂件不读取对话标题，也不保存消息正文。

## 额度从哪里来

点击时优先通过 Antigravity 传给插件的本机接口读取 Gemini 额度。按返回内容显示 5 小时、周额度等周期，无法获取的周期不做估算。右键「刷新额度」会请求更新。额度结果只在内存里短暂复用，重置时间已过的结果会失效。「清除缓存」不动个人素材和设置。

正常使用无需单独安装或登录 CLI。桌面接口不可用时，挂件才会尝试从 `PATH` 或 `~/.local/bin` 调用官方 `agy usage --json`。CLI 使用本机已有的登录和网络设置。如果需要这个备用方式，且提示未登录，在终端执行 `agy login`，按提示完成登录后用 `agy usage --json` 验证。打开「仅从桌面端读取额度」即可关闭备用方式。

个人设置、最高分和自定义素材放在 `~/.gemini/antigravity/sidecar_data/antigravity-hajimi/hajimi/data-linux`。插件不带个人账号、固定代理或更新密钥。

## 验收

1. 只想试界面，可在图形桌面从源码运行 `dotnet run --project app/Hajimi.csproj -- --demo`，或在解压的预览包运行 `./bin/Hajimi --demo`。试玩使用临时配置和模拟额度，不访问账号。初始静音，可以点选音效试听，退出后不保留试玩设置。`--status` 仅检查常规挂件，不检测试玩窗口。
2. 安装后从 Antigravity 启动。点击角色，与客户端核对周期和重置时间。开启「仅从桌面端读取额度」再手动刷新，单独检查桌面接口。
3. 切换应用，观察显示与隐藏。让一个会话提问或结束，检查提醒。体验拖动、音效、自定义素材、小游戏，重开客户端确认设置保留。可在终端运行 `~/.gemini/config/plugins/antigravity-hajimi/bin/Hajimi --status` 检查挂件是否在线。

源码目录下可运行离线测试。测试使用临时目录，不需要登录。

```sh
dotnet run --project tests/Hajimi.Tests.csproj
python3 -I -B tests/install_test.py
```

### X11 窗口验收

在空闲的 X11 桌面（如 KDE/KWin）准备好 `xdotool`、`xmessage`、`xprop` 和 `xwininfo`。从源码运行以下命令。若使用包含测试脚本的预览包，可跳过编译，将最后的可执行文件路径换成 `./bin/Hajimi`。

```sh
dotnet build app/Hajimi.csproj
python3 -I -B tests/x11_smoke.py --run app/bin/Debug/net10.0/Hajimi
```

保持测试窗口在前台约半分钟。脚本在临时用户目录中模拟宿主切换、回答和提问，检查气泡收放时的角色位置、隐藏后唤醒、置顶和焦点。无需登录。混合缩放多屏、拖动中收起气泡、真实额度及宿主提醒仍需另行验证。

如果「自定义内容」的标题栏显示方框，运行 `xprop _NET_WM_NAME` 后点击该窗口。若读出的中文正确，且其他应用的标题栏也缺字，先检查桌面标题字体及中文字体回退。可用 `fc-list ':charset=54c8 57fa 7c73' family` 查看包含「哈基米」三个字的字体。

原始角色设计来自 **zipzipzipe**。参见 [项目许可](LICENSE)、[角色和音效说明](NOTICE)、[第三方依赖说明](THIRD-PARTY-NOTICES.txt) 和 [Windows 版早期开发历史](docs/开发历史.md)。
