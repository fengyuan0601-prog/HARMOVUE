# 第三方来源与许可

HARMOVUE 自有源代码按 GPL-3.0-or-later 发布。以下组件保留自己的版权及许可；根目录 LICENSE 不重新授权它们。`licenses/` 与 `native/LICENSE.LGPL` 保存已有许可文本，具体二进制还应保留其提供者随附的声明。

## 在线音乐

在线音乐的下载功能主要通过整合开源项目实现。映和自有代码按 GPL-3.0-or-later 开源。移植代码 `src/MusicDockDownload.cs`、`src/MusicDockSources.cs`、`src/KuwoMusic.cs` 和 `src/FiveSingMusic.cs` 保留 MIT 许可。

- 上游项目为 [RuiC-MusicDock](https://github.com/HRuiCcc/RuiC-MusicDock)，Copyright (c) 2026 HRuiCcc。对应提交 `c993ebc9f96d41f7ea6086946c2fd70e64575bc4`，附有[上游许可](https://github.com/HRuiCcc/RuiC-MusicDock/blob/c993ebc9f96d41f7ea6086946c2fd70e64575bc4/LICENSE)和[本地许可原文](licenses/RuiC-MusicDock-MIT.txt)。
- 将 [download.py](https://github.com/HRuiCcc/RuiC-MusicDock/blob/c993ebc9f96d41f7ea6086946c2fd70e64575bc4/musicdock/download.py) 的两秒滑动测速、错误页和短片段检测，以及 [textutils.py](https://github.com/HRuiCcc/RuiC-MusicDock/blob/c993ebc9f96d41f7ea6086946c2fd70e64575bc4/musicdock/textutils.py) 的文件名规范化、UTF-8 长度限制移植为 C#。结合映和的原站许可复核、摘要比对、libmpv 音轨探测、重名保护与 SQLite 记录使用。软件包没有附带上游的封面资产、应用标识或音频。
- 参考[上游曲库模块](https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4/musicdock/sources)中的 `netease.py`、`kuwo.py` 和 `fivesing.py` 移植检索、作品标识、音质与音频解析。映和不使用上游的聚合镜像，网易云只请求本平台音频，酷我使用 HTTPS 网页接口，5sing 使用 HTTPS 搜索、作品页和音频解析接口。应用另做下载状态复查、主机限制和整曲校验。
- 音乐版权归相应权利人，请按来源许可使用。

- 维基共享和互联网档案馆只展示通过许可筛选的条目。录音与作品权利需要分别核对，来源标记可能出错。查看[维基共享指引](https://commons.wikimedia.org/wiki/Commons:Reusing_content_outside_Wikimedia)、[互联网档案馆权利说明](https://archivesupport.zendesk.com/hc/en-us/articles/360014759692-Rights)和具体条目的原始页面。Openverse 用于维基共享搜索回退和 Jamendo 曲目索引。自由音乐档案仅使用互联网档案馆中相应集合中通过筛选的条目。
- 应用提供来源页、作者信息和具体许可入口。CC BY、BY-SA 等条款按作品页执行。CC0 是权利人声明，公有领域标记是来源对状态的说明。请核实所在地区权利状态和计划用途。
- Audius 遵循 [API 条款](https://audius.co/documents/ApiTerms.pdf)及[隐私政策](https://audius.co/legal/privacy-policy)。试听流与封面仅在当前会话使用。由作者单独开放下载的原文件通过官方接口获取，使用范围由相应权利人决定。
- ccMixter 使用作品标注的许可。Jamendo 依赖 Openverse 记录及专用下载响应。Incompetech 和 Scott Buckley 使用作者公开的 CC BY 4.0 作品。来源、限制与判断条件详见[在线曲库](docs/ONLINE_MUSIC.md)。
- 软件和源码包不附带曲库内容。平台名称只用于识别来源，未声明平台合作或背书。

## 运行依赖

| 组件 | 版本或来源 | 许可记录 |
| --- | --- | --- |
| .NET / Windows Desktop | SDK 10.0.402，对应运行时 10.0.13 | .NET 开源部分 MIT；分发文件和其他组成见 `dotnet-LICENSE.txt`、`dotnet-ThirdPartyNotices.txt` |
| Microsoft.Data.Sqlite / Core | NuGet 10.0.13 | MIT，上游 dotnet/efcore |
| SQLitePCLRaw bundle/config/core/provider | NuGet 3.0.5 | Apache-2.0 |
| SQLite | 由锁定 NuGet 依赖提供 | Public Domain；以实际包中内容和声明为准 |
| TagLibSharp | NuGet 2.3.0；mono/taglib-sharp | LGPL-2.1-only，见 `TagLibSharp-LGPL.txt`；[对应上游标签](https://github.com/mono/taglib-sharp/tree/TaglibSharp-2.3.0.0) |
| ToolGood.Words.Pinyin | NuGet 3.1.0.4；修订 `de86cad8127ee9706b1d4c47d57d63ee4f65155c` | MIT，见同名文本；[上游源码](https://github.com/toolgood/ToolGood.Words.Pinyin/tree/de86cad8127ee9706b1d4c47d57d63ee4f65155c) |
| Windows SDK .NET 投影 / WinRT | 由 .NET SDK 与锁文件解析 | 相关 MIT/CsWinRT 声明随 `licenses/` 保存 |
| libmpv / FFmpeg 及其组成 | 1.0.5 至今的正式版均使用同一 R3 内核，SHA256 `649375F4CBE1BD0455F00C8CBCB6BA7EE85F431DE6432202D53A30F0C7F99F19`（`tools/build.ps1` 默认核对） | FFmpeg 本次配置 LGPL-3.0-or-later；全部实际静态组成及多许可选择见 `DEPENDENCIES.json` 与 `OPEN_SOURCE.html` |
| NSIS | 3.04；自 1.1.2 起安装器使用 solid LZMA 压缩 stub（1.1.1 及更早为未压缩的 zlib stub） | `licenses/NSIS-COPYING.txt`：NSIS 本体 zlib/libpng；LZMA 压缩模块为 CPL-1.0 并附作者的链接例外，未修改，源码见 [NSIS 3.04 官方源码](https://sourceforge.net/projects/nsis/files/NSIS%203/3.04/) |

锁定的直接/传递 NuGet 版本见 `src/packages.lock.json`。第三方许可中的作者联系方式属于上游原文，保留原文不表示这些作者支持本项目。

品牌图形由项目提供者提供并纳入此次开源授权；其版权使用按根目录 GPL-3.0-or-later，商标及身份说明见 [TRADEMARKS.md](TRADEMARKS.md)。没有嵌入音乐、视频、个人数据库、第三方字体包或其他项目的数据。

本应用不禁止合法调试、替换或重新链接 LGPL 组件。安装目录的 `OPEN_SOURCE.html` 提供可离线阅读的许可索引；`licenses/native/THIRD_PARTY_TEXTS.txt` 与 `SOURCE_FILE_NOTICES.txt` 保留原文，后者包含额外源码/测试/构建上下文，不表示所有文件均链接到 DLL。

原生内核与托管依赖的对应源码、构建修改、配置、固定输入和重链接方法首次随 [v1.0.5 Release](https://github.com/fengyuan0601-prog/HARMOVUE/releases/tag/v1.0.5) 免费提供。之后各版本沿用相同内核与锁定依赖，发布说明链接到这些资产，因此 v1.0.5 Release 的资产永久保留；依赖变化时随该版本发布新的对应材料。TagLibSharp 打包进单文件应用，使用其修改版时可从完整应用源码重新发布；没有阻止 LGPL 修改验证的附加条款。第三方组件不因应用使用 GPL 而失去其原有许可。

This software is based in part on the work of the Independent JPEG Group. FFmpeg 的 `jfdctfst.c`、`jfdctint_template.c` 和 `jrevdct.c` 未修改；唯一的 FFmpeg 源树修改是在 AC3 encoder 的 Makefile 对象列表中补入其原有 `audio_frame_queue.o`。

Portions of this software are copyright © 1996–2026 The FreeType Project (https://freetype.org). All rights reserved. FreeType 选择 FTL；Highway 选择 BSD-3-Clause；可多选的 MIT/Apache crate 优先保留并使用 MIT 选项，其余按实际文件文本处理。Subrandr 的 MPL-2.0 源码保持原许可；LCEVCdec 保持 BSD-3-Clause-Clear 与 V-Nova 额外声明；GCC 运行库保留 Runtime Library Exception。
