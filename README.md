# YTPlayer 易听

易听是一款面向 Windows 的网易云音乐第三方桌面客户端。你可以用键盘、鼠标或屏幕阅读器搜索音乐、播放和下载歌曲、查看桌面歌词，也可以和朋友一起听歌。

[下载最新正式版](https://github.com/ChenZ2000/YTPlayer/releases/latest) · [更新日志](changelog.md) · [中文快捷键](Languages/zh-CN/KeyboardShortcuts.md) · [English shortcuts](Languages/en-US/KeyboardShortcuts.md) · [Help translate YTPlayer](#help-translate-ytplayer)

## 系统要求

Windows 10/11 x64。主程序需要 .NET 10 桌面运行时，启动器会检查并尝试安装缺少的运行时。部分登录方式和内置文档使用 Microsoft Edge WebView2。

## 快速开始

1. 从[最新正式版](https://github.com/ChenZ2000/YTPlayer/releases/latest)下载 `YTPlayer-2.9.2.zip`，完整解压到有写入权限的文件夹。保留 `YTPlayer.exe` 和旁边的 `libs` 文件夹，运行 `YTPlayer.exe`。
2. 首次启动时，易听会根据 Windows 显示语言选择界面语言并自动保存。各地区的中文均使用简体中文，其他语言目前使用英文。可在 **文件/操作 → 界面语言 / Language** 中随时切换，设置立即生效，播放不中断。
3. 在搜索框中输入歌名，按回车搜索。用上下光标浏览结果，按回车播放，按 `Shift+F10` 打开歌曲菜单。按 `F11` 切换歌词模式。
4. 在“帮助 → 快捷键”中查阅完整按键说明。已有用户可通过“帮助 → 检查更新”升级。

**从 2.9.0 升级**　易听会保留已保存的语言。如果仍显示英文，选择 **File and actions → Language → 简体中文** 即可切换，无需删除配置文件。

### 便携包与个人数据

- 全新解压后，根目录只有 `YTPlayer.exe` 和 `libs`。后者包含主程序、更新器、依赖库和运行时配置。移动易听时请一起移动整个文件夹。
- 默认使用便携模式，设置文件 `config.json` 和账号文件 `account.json` 都保存在 `YTPlayer.exe` 旁。分享程序时，请使用原始 ZIP，避免把个人数据一起发给别人。
- 选择 **文件/操作 → 安装到当前 Windows 用户**，易听会将这两个文件移到当前用户“文档”下的 `YTPlayer` 文件夹。确认前可查看实际路径。切换 Windows 账号后，易听会使用该账号自己的数据。选择 **打包为便携版** 可将当前账号的文件移回程序目录。
- 首次下载或选择 **文件/操作 → 打开下载目录** 时，易听才会创建下载文件夹。升级前已有的下载文件夹会保留。

### Getting started in English

Download `YTPlayer-2.9.2.zip` from the [latest release](https://github.com/ChenZ2000/YTPlayer/releases/latest) and extract it to a writable folder on Windows 10 or 11 (x64). Keep the `libs` folder next to `YTPlayer.exe` and run `YTPlayer.exe`.

On first launch, YTPlayer selects Simplified Chinese if your Windows display language is Chinese. Otherwise, it selects English. To switch from Chinese to English, choose **文件/操作 → 界面语言 / Language → English**. YTPlayer saves your choice and keeps it when you update.

Choose **Help → Check for updates** to upgrade. In portable mode, `config.json` and `account.json` stay next to `YTPlayer.exe`. Choose **File and actions → Install for the current Windows user** to keep separate settings and accounts for each Windows user. Check the destination folder before you confirm. To share YTPlayer, send the original ZIP.

YTPlayer creates your download folder the first time you download a file or choose **File and actions → Open download folder**.

Enter a song title and press Enter. Use the arrow keys to browse, Enter to play and `Shift+F10` to open the context menu. Press `F11` to cycle through lyric modes. Desktop lyrics work with your screen reader even when you switch to another app. See [Keyboard shortcuts](Languages/en-US/KeyboardShortcuts.md) or open **Help → Keyboard shortcuts** in YTPlayer.

## 使用指南

### 歌词显示与朗读

在 **播放/控制 → 歌词输出模式** 中单选，也可用 `F11` 依下表顺序循环切换。每次只启用一种模式。

| 模式 | 在哪里显示 | 屏幕阅读器何时朗读 |
| --- | --- | --- |
| 应用歌词 | 主窗口歌词栏 | 仅当键盘焦点在易听内时 |
| 关闭歌词 | 隐藏歌词栏和浮窗 | 不朗读歌词 |
| 桌面歌词 | 独立浮窗 | 切到其他应用后也能朗读 |

新配置默认选择“应用歌词”。从 2.8.0 升级时，如果原来关闭了歌词朗读，升级后会保留为“关闭歌词”。想在主窗口重新看到歌词，可直接在菜单中选择“应用歌词”。

- 桌面歌词默认置顶，不抢焦点。拖动面板可以移动浮窗，拖动右侧可以调整宽度。关闭浮窗会切换到“关闭歌词”。
- 在同一菜单下打开“桌面歌词设置”，可以切换“总在最前”、重置浮窗位置和宽度。有翻译时，可选择原文、翻译或同时显示两者。
- 按左右光标、用 `F12` 跳转或拖动进度条后，歌词跟随新的播放位置。

### 相似推荐

在歌曲上按 `Shift+F10`，选择 **相似推荐**（英文界面为 **More like this**）。结果中会列出可用的相似歌曲、相关歌单和听友。按退格键返回原列表。

### 自定义下载文件名

打开 **文件/操作 → 自定义下载文件名**，选择歌曲名、歌手、专辑、发行年份、歌曲 ID 等字段。曲目序号仅用于批量下载，至少保留一个其他字段。

1. 用上下光标浏览，按空格勾选或取消勾选。按 `Ctrl+Alt+上/下` 移动当前字段。
2. 每次修改都会自动保存。浏览字段时只提示调序快捷键，文件名示例留在“预览”中，按 `Tab` 即可逐行查看。按 `Esc` 关闭。
3. 三行预览分别对应单曲、歌词和批量下载。默认格式下，第一行是 `月亮代表我的心 - 邓丽君.mp3`，第三行是 `03. 海阔天空 - Beyond.mp3`。

## 功能总览

### 登录与账号

- 可用网易云音乐手机应用扫码，或用手机号接收短信验证码登录。
- 在“微信登录”选项卡选择“加载微信登录二维码”，待二维码出现后用微信扫码确认。
- “网页登录”提供官方页面支持的登录方式，完成后自动同步登录状态。

### 搜索和浏览

- 可搜索歌曲、歌手、专辑、歌单和播客，也可以在搜索框粘贴网易云音乐网页链接。多个链接用分号分隔，易听会识别类型并在主列表中显示结果。
- 可浏览分类、榜单、精品歌单、个性推荐、收藏和最近播放，在云盘中上传、下载或删除歌曲。
- 搜索和长列表会先显示已有信息。后续补齐歌手、专辑、时长等信息时，屏幕阅读器会更新朗读当前聚焦的条目，无需来回移动焦点。
- 按退格键返回上一级，按 `F5` 刷新，按 `Ctrl+Shift+H` 返回主页并聚焦第一项。分批加载的长列表在返回时会尽量恢复原来的位置。
- 在支持的项目上按 `Ctrl+L` 收藏，按 `Ctrl+U` 取消收藏。在提供“不感兴趣”操作的歌曲上按 `Ctrl+D` 反馈。
- 在“创建和收藏的歌单”中可用鼠标拖放或按 `Ctrl+Alt+上/下` 调整歌单顺序。自建歌单中的歌曲也能这样排序，改动会自动保存。
- 按 `Delete` 可以移除项目。在“最近播放”中只清除播放记录，保留原项目及收藏。删除自建歌单需在“创建和收藏的歌单”中操作。操作完成后选中下一项，移除末项时选中新末项。

### 私人 FM

在私人 FM 歌曲的上下文菜单中展开“推荐模式”，从默认、熟悉、探索、拼图模式及 42 个场景、曲风和语言选项中选择。切换成功后立即追加歌曲，保留当前播放和列表位置，并自动保存选择。切换失败时继续使用原模式。

### 播放与控制

| 操作 | 快捷键 |
| --- | --- |
| 播放或暂停 | 空格 |
| 降低或提高音量，每次 2 个百分点 | `F1` / `F2` |
| 上一首或下一首 | `F3` / `F4` |
| 快退或快进 5 秒 | 左右光标 |
| 插播选中的歌曲、歌单、专辑、播客或节目 | `Ctrl+I` |
| 循环切换顺序播放、列表循环、单曲循环、随机播放 | `Ctrl+R` |
| 切换控制栏、列表序号 | `F7` / `F8` |
| 选择音频输出设备 | `F9` |
| 切换歌词模式 | `F11` |
| 跳转到指定时间或百分比，如 `1:02:30`、`2:30`、`30` 秒或 `50%` | `F12` |
| 隐藏到系统托盘并继续播放 | `Shift+Esc` |

在“播放/控制”菜单中，勾选“序号”“控制栏”“焦点跟随播放”表示相应功能已启用。可用音质取决于歌曲资源、账号权限和所选音质。原资源不可用时，易听会尝试匹配替代音源，播放、下载和分享结果以实际可用资源为准。

### 一起听

1. 登录后按 `Ctrl+Shift+T`，或选择“文件/操作 → 一起听”。
2. 选择“创建一起听房间”，复制邀请链接发给朋友。加入已有房间时，粘贴完整邀请链接，选择“加入房间”。收到短链接时，先在浏览器中打开再复制完整地址。
3. 房间内会同步播放、暂停、切歌和进度。按 `Esc` 关闭窗口会保持连接，再按 `Ctrl+Shift+T` 即可查看状态。要断开连接，请在窗口内退出房间。

在两端都使用新版易听时，创建房间的人仍是房主。谁按回车开始播放歌曲、建立当前队列，双方就按谁选择的次序播放。发起方按 `Ctrl+R` 可以切换顺序播放、列表循环、单曲循环和随机播放。跟随方也可以预选次序，等自己下一次回车播放时生效。顺序播放到最后一首，双方一起停止。私人 FM 按推荐顺序续播。

选中歌曲、歌单、专辑、播客或单期节目后按 `Ctrl+I`，也可以在右键菜单中选择“插播歌曲”“插播歌单”“插播专辑”“插播播客”或“插播节目”。在主页选中“喜欢的音乐”也可以直接插播这张歌单。若要插播一首歌所属的整张专辑，按 `Shift+F10` 打开歌曲菜单，展开“专辑”子菜单，选择“插播专辑”。选中播客会按节目列表顺序插播整档节目，选中单期节目只插播该期。

当前歌曲播完后，双方按插播顺序播放，随后接回原队列。单曲循环时，插播结束后回到原曲继续循环。插播、暂停、拖动进度和上下曲都保留原队列的播放发起方。重新回车播放会建立新队列，并取消之前的插播。

例如，加入方正在顺序播放 A、B、C，房主在 A 播放时插播歌单 X、Y，双方会依次听到 A、X、Y、B、C，随后停止。混用新旧版本的易听时，旧版可能把正在播放的歌曲也算进待插播数量。双方都更新后，待插播数量只包含实际点播的歌曲。其他客户端可能只识别网易云的通用播放指令。

退出房间后，易听会恢复进房前的播放队列和次序，当前歌曲不会中断。如果这首歌不在原队列中，它会作为插播歌曲继续播放，切到下一首时回到原队列。

播放操作会尽快上报。双人播放时约每秒查询一次播放状态。跟随方先到曲尾时，接下来三秒内约每 0.4 秒查询一次，以便及时接上下一首。长时间暂停或等待对方加入时约每两秒查询一次。网络异常会逐步延长重试间隔。短暂抖动和缓冲不会反复触发同步失败提示，持续停滞或连接异常时易听仍会提醒。

### 下载与分享

- 按 `Ctrl+Enter` 打开当前项目的下载选项，支持单曲、歌单、专辑、播客和分类批量下载。歌词按所选原文和翻译导出为 LRC 文件。
- 在“文件/操作 → 传输管理”中查看或取消任务，选择“打开下载目录”可直接在文件资源管理器中查看文件。
- 按 `Ctrl+S` 打开分享子菜单，可复制歌曲、歌单、专辑、歌手或播客等项目的网页链接。部分项目还提供直链。

### 评论与听歌识曲

- 在支持评论的项目上按 `Ctrl+C` 打开评论。左右光标折叠或展开回复，按回车回复，按 `Ctrl+C` 复制评论，按 `Delete` 删除自己的评论。编辑时按回车换行，按 `Shift+Enter` 发送。
- 按 `Ctrl+Shift+L` 或选择“文件/操作 → 听歌识曲”。选择麦克风识别周围的音乐，或选择系统内录识别电脑正在播放的声音。匹配成功后自动停止，按 `Esc` 可取消。

### 无障碍与设置

- 在用户信息、关于和快捷键窗口中，按 `Tab` 进入正文，使用屏幕阅读器的浏览模式按标题、列表或表格导航。按 `Tab` 或 `Shift+Tab` 离开正文。只读文本提示支持逐行浏览、选择和复制。
- 在上下文菜单中用上下光标浏览，右光标展开子菜单，回车执行。使用争渡读屏时，可展开的项目会提示“有子菜单”。
- 易听允许同时运行多个实例。每个实例保存自己修改过的设置，减少旧窗口关闭时覆盖其他窗口新设置的情况。

### 更新易听

易听启动后会在后台检查更新。也可以选择 **帮助 → 检查更新 → 立即更新**。更新器会显示进度和日志，安装并核对版本后自动重启易听。从 2.9.0 升级时无需移动更新器。

手动更新时，请先退出所有易听窗口，再将新版 ZIP 完整解压到原目录并覆盖同名程序文件。保留原有的 `libs` 文件夹、个人配置、账号和下载内容，然后运行根目录下的 `YTPlayer.exe`。

## 构建方法

在 Windows x64 上安装 .NET 10 SDK、支持 .NET 10 的 Visual Studio 或 Build Tools、.NET Framework 4.8 开发人员包和 PowerShell 7。主程序使用 .NET 10 和 Windows Forms，启动器、更新器使用 .NET Framework 4.8。

在仓库根目录运行以下命令，按需要选择 Debug 或 Release。脚本会还原 NuGet 依赖并调用 MSBuild 构建 x64 版本。

```powershell
pwsh -File .\Build-Debug.ps1
pwsh -File .\Build.ps1
```

编译后运行 `bin\Debug\YTPlayer.exe` 或 `bin\Release\YTPlayer.exe`。启动器、主程序和更新器共用 `version.txt` 中的版本号。界面、键盘和读屏回归方法见[布局测试说明](Tests/Layout/README.md)。

主程序、x64 依赖、更新器、运行时配置和调试符号都在 `libs` 中。启动器读取 `libs\YTPlayer.exe.config`。更新时，主程序将 `libs\YTPlayer.Updater.exe`、配套配置和 `libs\updater\Newtonsoft.Json.dll` 复制到临时目录，并在该目录写入更新计划。安装完成后，更新器重新启动根目录的 `YTPlayer.exe`。

安装到当前用户后，`libs\YTPlayer.storage.json` 只记录存储模式。主程序、启动器和更新器从 Windows 获取当前用户的“文档”位置，忽略旧标记中的 `UserDataDirectory`。若“文档”已重定向且新位置没有易听数据，易听会继续使用当前用户原有的 `Documents\YTPlayer` 中的配置或账号。主程序会在目录可写时自动清理旧标记中的绝对路径。

构建完成后，用 PowerShell 7 按本次 x64 构建清单打包。脚本只收集程序文件，避免把本机账号、日志或下载内容放入压缩包。Release 构建会隐藏调试符号中的本机源码路径。分发 Debug 包时可在 MSBuild 命令中加入 `/p:PortableBuild=true` 启用同样的处理。

```powershell
$version = (Get-Content -LiteralPath .\version.txt -Raw -Encoding utf8).Trim()
pwsh -File .\scripts\New-PortablePackage.ps1 -Configuration Release -DestinationPath ".\YTPlayer-$version.zip"
```

## 参与界面翻译

界面以英文原文作为词条键和缺省文本。翻译和帮助只在源码的 [Languages](Languages) 目录维护，构建时嵌入程序集。首次启动时先匹配完整的 Windows 显示语言标记，再匹配同一语言的其他地区版本，均未匹配时使用英文。匹配结果保存在 `config.json` 的 `UiLanguage` 字段中。

1. 在仓库根目录用 PowerShell 7 运行 `pwsh ./scripts/New-Language.ps1 -Locale fr-FR -Name Français`，生成以英文为底稿的 `Languages/fr-FR.json`。把示例中的语言标记和本地名称换成目标语言。已有文件不会被覆盖。
2. 在 `strings` 中只翻译右侧的值。保留左侧英文键及方括号内的用途提示。例如 `"[music category] Chinese"` 代表音乐分类，“中文”这一语言名则使用 `"Chinese"`。保留 `{0}`、`{1:F1}` 等占位符、助记键 `&`、制表符 `\t` 和换行符 `\r\n`。可调整占位符顺序。文件保存为 UTF-8。
3. 可选的帮助文档请参考 [英文帮助](Languages/en-US)，将 `About.md` 和 `KeyboardShortcuts.md` 放在同名语言目录中，例如 `Languages/fr-FR/`。保留 `{{Version}}`、`## Buttons`、`action:close` 和快捷键表格的分隔符。
4. 可运行 `pwsh ./scripts/New-Language.ps1 -Locale fr-FR -Check`，直接对照三个项目中的英文原文检查缺漏、空值和过期键。检查不会修改翻译文件。
5. 按上文构建 x64 版本，打开 **File and actions → Language** 选择新语言。切换立即生效并写入配置。缺少的词条、缺少的帮助文档以及占位符有误的译文会回退到英文。欢迎提交 `Languages/` 下的翻译文件。

### Help translate YTPlayer

English is the source language. Run `pwsh ./scripts/New-Language.ps1 -Locale fr-FR -Name Français` from the repository root in PowerShell 7. Substitute your locale code and its native name. This creates `Languages/fr-FR.json` with the English text ready to translate.

Translate only the values under `strings`. Leave the keys and their context hints intact. For example, `[music category] Chinese` refers to the music category, while `Chinese` refers to the language. Keep numbered placeholders and their formats, access keys, tabs and line breaks. Save as UTF-8. To translate help, copy the [English documents](Languages/en-US) to a folder with the same locale code.

Run `pwsh ./scripts/New-Language.ps1 -Locale fr-FR -Check` to compare the catalog with the English messages in all three projects. This reports missing, empty and obsolete entries without changing your files.

Build the x64 application, then select the language under **File and actions → Language**. Each build embeds the translations and help. On first launch, YTPlayer checks for an exact Windows display language match, then a regional variant of the same language, then English. It saves the selection in `UiLanguage` in `config.json`. Missing translations and help pages fall back to English. Please contribute the files under `Languages/` in your pull request.

## 文档

- [快捷键说明](Languages/zh-CN/KeyboardShortcuts.md)与[英文版](Languages/en-US/KeyboardShortcuts.md)随程序编译。
- [关于易听](Languages/zh-CN/About.md)与[英文版](Languages/en-US/About.md)使用文件顶部的元数据块配置项目、作者和贡献者链接，正文支持 `{{Version}}` 等占位符。
- [更新日志](changelog.md)记录各版本的新功能和体验改进。

## 鸣谢

### 人员
- 感谢[**@zjncn**](https://github.com/zjncn) 为本项目早期的无障碍交互和后端实现提供灵感。
### 代码库
- [**Binaryify/NeteaseCloudMusicApi**](https://github.com/Binaryify/NeteaseCloudMusicApi)
- [**chaunsin/netease-cloud-music**](https://github.com/chaunsin/netease-cloud-music)
- [**api-enhanced**](https://github.com/NeteaseCloudMusicApiEnhanced/api-enhanced)

也感谢 BASS、Newtonsoft.Json、QRCoder、WebView2、ClearScript 及其他依赖库的开发者。

欢迎在 [Issues](https://github.com/ChenZ2000/YTPlayer/issues) 中反馈问题，也欢迎通过 Pull Request 提交改进。

Enjoy the music 🎶

## 给开发者买点零食~

![微信扫一扫，给 ChenZ 买点零食](WeChatQRCode.jpg)
