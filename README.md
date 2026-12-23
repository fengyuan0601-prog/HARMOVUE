<picture>
  <source media="(prefers-color-scheme: dark)" srcset="brand/assets/logo/harmovue-logo-on-dark.png">
  <img src="brand/assets/logo/harmovue-logo-on-light.png" width="320" alt="HARMOVUE">
</picture>

# HARMOVUE

[官方产品页 / Official website](https://ideorin.com/software/harmovue/) · [使用教程：看完半段视频，下次从哪里接着看](https://ideorin.com/help/harmovue/)

Windows 音乐与视频播放器。管理本地曲库、歌单和视频进度，也可以在「在线」搜索音乐、试听并按来源许可下载。音乐和视频各自保留播放队列。

A Windows music and video player built with C#, WinForms and libmpv. Manage local media with separate music and video queues. Search online, listen and download tracks when the source permits.

[![CI](https://github.com/fengyuan0601-prog/HARMOVUE/actions/workflows/ci.yml/badge.svg)](https://github.com/fengyuan0601-prog/HARMOVUE/actions/workflows/ci.yml)
[![License: GPL v3+](https://img.shields.io/badge/license-GPL--3.0--or--later-blue)](LICENSE)
![Windows x64](https://img.shields.io/badge/platform-Windows%20x64-555)

![深色音乐库与播放队列](docs/images/music.png)

[查看浅色主题实机截图](docs/images/light.png)。图中为历史版本运行的合成测试库。

当前版本：**2.1.1**　·　[发布说明](RELEASE_NOTES.md)　·　[已知问题](docs/KNOWN_ISSUES.md)　·　[验证范围](docs/VALIDATION.md)

## 功能

- 音乐：歌曲、专辑、歌手、文件夹、收藏与歌单；本地歌词、手动下载歌词、封面、音频详情和 CUE 曲目识别。
- 「在线音乐」默认搜索八家音源，支持单独查询或同时查十一家。试听、查看署名、按许可下载和入库均在映和内完成。在线曲目用临时队列，不会取代本地队列。
- 视频：封面与列表、文件夹、分类与集合；观看进度、观看状态、连续播放、字幕、音轨、倍速与全屏。库视图自动隐藏已确认缺失的影片。
- 播放：使用成熟的 libmpv 内核。浏览页面时继续播放，主动播放另一类内容时切换输出，并保留两类会话。
- 数据：媒体原件只读；支持离线记录、重新定位、目录关联、数据库备份与恢复。
- 界面：共用布局的深浅主题、玻璃边缘、可收起队列。视频进入纯画面，点击后显示控件。

# 用户指南

## 系统要求

- Windows 10 22H2 或 Windows 11，64 位（x64）。程序按 Windows 10 版本 2004（内部版本 19041）及以后编译，只在仍受支持的系统版本上验证。
- 玻璃材质需要 Windows 11 22H2 及以后，深色标题栏需要 Windows 11；更早的系统使用不透明背景。实时音频频谱需要内部版本 20348 及以后。
- 安装包自带 .NET 运行时和播放内核，不需要另外安装。安装和使用都不需要管理员权限。

## 安装

在 [GitHub Release](https://github.com/fengyuan0601-prog/HARMOVUE/releases/latest) 下载 `HARMOVUE-<版本>-win-x64-Setup.exe`，用同页的 `SHA256SUMS.txt` 核对下载文件：

```powershell
Get-FileHash .\HARMOVUE-2.1.1-win-x64-Setup.exe -Algorithm SHA256
```

安装包目前**没有代码签名**。首次运行时 Windows SmartScreen 可能提示“Windows 已保护你的电脑”。核对 SHA256 与 Release 页一致后，可点“更多信息”→“仍要运行”。请只从上面的 GitHub Release 页面下载。

- 新安装默认放在 `%LOCALAPPDATA%\Programs\HARMOVUE`，也可在向导中选择一个专用的空文件夹。不能选择磁盘根目录、含其他文件的文件夹或目录链接；选错时向导停在目录页，可以重新选择。
- 已有安装原位升级，沿用原安装位置。安装前请退出 HARMOVUE（包括托盘图标）。
- 电脑上已有更新的版本时，安装程序会提示降级风险，默认不继续。

### 静默安装与退出码

| 参数 | 作用 |
| --- | --- |
| `/S` | 静默安装，不显示界面 |
| `/D=<目录>` | 指定安装目录；必须是最后一个参数，路径不加引号 |
| `/PRECHECKONLY` | 只检查目标目录和文件占用，不写入任何文件 |
| `/ALLOWDOWNGRADE` | 静默安装时允许覆盖更新的已安装版本 |

```powershell
Start-Process .\HARMOVUE-2.1.1-win-x64-Setup.exe -ArgumentList '/S' -Wait -PassThru | Select-Object ExitCode
```

| 退出码 | 含义 |
| --- | --- |
| 0 | 成功（`/PRECHECKONLY` 时表示可以安装） |
| 1 | 用户取消 |
| 2 | 安装后的播放内核或 SQLite 文件校验失败 |
| 5 | 无法创建或写入安装目录，或无法建立安装保护 |
| 87 | 安装目录无效：磁盘根目录、目录链接、含其他文件的目录或非法路径 |
| 1618 | 另一个 HARMOVUE 安装程序正在运行 |
| 1638 | 已安装更新的版本，静默安装未加 `/ALLOWDOWNGRADE` |
| 其他 | 文件被占用或无法写入时返回对应的 Windows 错误码，例如 32 |

静默卸载：`"%LOCALAPPDATA%\Programs\HARMOVUE\Uninstall.exe" /S`。卸载程序会先复制到临时目录再运行；需要等待结果时加 `_?=<安装目录>`，此时 `Uninstall.exe` 本身留在安装目录。程序文件被占用时卸载程序返回 Windows 错误码，不删除任何程序文件。

## 数据位置与备份

| 情况 | 资料库位置 |
| --- | --- |
| 1.1.2 及以后的新安装 | `%LOCALAPPDATA%\HARMOVUE\Data` |
| 从 1.1.1 及更早版本升级（安装目录里已有 `Data`） | 继续使用 `<安装目录>\Data`，不会自动搬移 |

资料库包含设置、媒体记录与路径引用、收藏、歌单、播放进度、会话、已保存的歌词和缓存。**媒体原件、外部字幕和手选封面原图不在资料库里**，需要另行保管。

- 备份：在设置中「导出备份」，把得到的 `.db` 文件放到 OneDrive、移动硬盘等其他位置。也可以在退出 HARMOVUE（包括托盘）后复制整个 `Data` 文件夹。
- 恢复：设置中的「恢复备份」。恢复前会确认，并自动另存恢复前的数据，可再次恢复该文件撤销。

## 卸载与彻底清除

从 Windows“设置 → 应用”或开始菜单卸载。卸载只删除安装程序写入的程序文件、快捷方式、文件关联和注册项。**资料库、安装目录里的其他文件和媒体都会保留**，卸载完成时会显示资料库位置。

彻底清除：

1. 如需保留，先导出备份。
2. 卸载 HARMOVUE。
3. 手动删除资料库：`%LOCALAPPDATA%\HARMOVUE` 文件夹，以及旧安装目录里的 `Data`（默认 `%LOCALAPPDATA%\Programs\HARMOVUE\Data`），再删除已空的安装目录。
4. 可选：删除注册表项 `HKEY_CURRENT_USER\Software\LocalMedia`，其中只剩上次安装位置的记录。

## 迁移到新电脑

1. 在旧电脑的设置中「导出备份」，或退出后复制整个 `Data` 文件夹。
2. 在新电脑安装 HARMOVUE，并复制媒体。
3. 在设置中「恢复备份」；或在 HARMOVUE 未运行时，把 `Data` 文件夹放到 `%LOCALAPPDATA%\HARMOVUE\Data`。
4. 媒体所在盘符或路径变了时，在设置中用「目录关联」把旧目录指向新目录，收藏、歌单和进度随记录保留。

## 联网行为

HARMOVUE 默认不联网，没有遥测和崩溃上报。在线音乐由用户主动搜索或选曲触发。其他联网入口包括在线补封面、手动搜索歌词、检查更新和外部链接。主机、触发条件和发出的信息见[联网行为](docs/NETWORK.md)。

## 使用

双击歌曲或视频播放，从右上角导入文件或目录，使用底部队列按钮展开当前队列。详细操作见[使用说明](USAGE.md)。

# 开发者指南

需要 Windows x64、[global.json](global.json) 指定的 .NET SDK **10.0.402**，以及 Windows PowerShell 5.1 或 PowerShell 7。

```powershell
git clone https://github.com/fengyuan0601-prog/HARMOVUE.git
cd HARMOVUE

# 只编译源码并运行搜索/数据测试，无需播放内核。每次输出到新的 artifacts\app-<时间> 目录。
.\tools\build.ps1 -SourceOnly
.\tools\test.ps1
```

可播放构建默认要求固定的 R3 `libmpv-2.dll`（SHA256 见 [DEPENDENCIES.json](DEPENDENCIES.json)），使用其他内核需显式加 `-AllowUnpinnedNative`：

```powershell
.\tools\build.ps1 -NativeLibrary 'D:\deps\libmpv-2.dll' -WarmupHelper 'D:\deps\Harmovue.NativePrewarm.exe'
.\tools\test.ps1 -MediaSample 'D:\samples\short.mp4'
```

脚本从不删除或覆盖已有输出，也不会把个人 `Data` 打进安装包。正式发布只用 [tools/release.ps1](tools/release.ps1)，流程见[发布手册](docs/RELEASING.md)。参数、离线还原和安装器说明见[构建文档](docs/BUILD.md)，代码结构见[架构说明](docs/ARCHITECTURE.md)。

## 参与

欢迎通过 [Issues](https://github.com/fengyuan0601-prog/HARMOVUE/issues) 反馈问题，通过 Pull Request 改进代码。提交前阅读[贡献说明](CONTRIBUTING.md)；涉及私密信息或安全问题请先看[安全说明](SECURITY.md)。

## 在线音乐与作品权利

**下载功能主要通过整合开源项目实现。** 映和移植了 HRuiCcc 的 [RuiC-MusicDock](https://github.com/HRuiCcc/RuiC-MusicDock)（[MIT](licenses/RuiC-MusicDock-MIT.txt)）的音源查询、下载测速、文件命名、错误页与试听片段识别逻辑，结合 libmpv 检查音轨，用 SQLite 保存曲目和来源。映和自有代码采用 [GPL-3.0-or-later](LICENSE)，上游许可和移植范围见[第三方声明](THIRD_PARTY_NOTICES.md)。

默认同时搜索网易云音乐、酷我音乐、5sing、Audius、ccMixter、维基共享、Jamendo 和自由音乐档案（存档子集）。「全部音源 · 11」还有互联网档案馆 FLAC、Incompetech 和 Scott Buckley。也可单选一家。录音、词曲与封面版权归相应权利人。下载可用性随地区、版本和作者设置变化，详见[使用说明](USAGE.md)和[曲库与下载条件](docs/ONLINE_MUSIC.md)。

## 许可证

HARMOVUE 自有代码采用 **GPL-3.0-or-later**，见 [LICENSE](LICENSE)。第三方组件保留各自许可，不由本项目重新授权，详见[第三方声明](THIRD_PARTY_NOTICES.md)。播放内核使用 FFmpeg（本次配置为 LGPL-3.0-or-later），对应源码与重链接材料见[运行库文档](docs/NATIVE_RUNTIME.md)。名称和标识使用说明见 [TRADEMARKS.md](TRADEMARKS.md)。
