# 架构说明

HARMOVUE 是单进程的 .NET 10 WinForms 应用（`src/`，单个 `LocalMedia` 项目），自包含发布为单文件 `LocalMedia.exe`，旁边放原生 `libmpv-2.dll`、`e_sqlite3.dll` 和可选的 `Harmovue.NativePrewarm.exe`。

## 模块

| 模块 | 主要文件 | 职责 |
| --- | --- | --- |
| 启动与单实例 | `Program.cs`、`StartupWindow.cs`、`SingleInstanceInbox.cs` | 解析参数与测试开关；按资料库路径建立互斥量，后到的实例经命名管道把参数交给首个实例 |
| 资料库 | `Domain.cs`（`Store`、`Media`、`AppState`）、`Store.*.cs` | SQLite 持久化、备份/恢复、重定位、失效记录清理、歌词存储 |
| 扫描与监听 | `Domain.cs`（`Scanner`）、`DirectoryMonitor.cs`、`MediaText.cs`、`WavPackInfo.cs` | 枚举媒体目录、读取标签（TagLib）、解析 CUE/M3U、合并文件系统变更 |
| 播放服务 | `Playback.cs`、`Playback.Queue.cs`、`Playback.Subtitles.cs`、`Mpv.CueLoadGuard.cs`、`NativeWarmup.cs` | libmpv P/Invoke 封装（`Mpv`）、音乐与视频两份队列和会话、字幕、无缝切换 |
| 在线音乐 | `OnlineMusic.cs`、`MusicSources.cs`、`MusicDockSources.cs`、`KuwoMusic.cs`、`FiveSingMusic.cs`、`ArtistCatalogs.cs`、`MusicHttp.cs`、`MusicAudio.cs`、`Mpv.MusicStream.cs`、`MusicDownload.cs`、`MusicDockDownload.cs` | [曲库查询](ONLINE_MUSIC.md)、来源与权限筛选、临时地址解析、应用内音频读取、临时播放队列和文件下载 |
| 在线音乐界面 | `MainWindow.OnlineMusic.cs`、`MainWindow.MusicRights.cs`、`OnlineTrackGrid.cs`、`MusicPosters.cs`、`OnlineCovers.cs` | 聚合搜索和筛选、下载进度、应用内来源与署名、开源声明、自绘封面与会话封面 |
| 媒体补全 | `Enrichment.cs`、`ArtworkCache.cs`、`ArtworkProviders.cs`、`MediaCache.cs`、`OnlineLyrics.cs` | 探测时长与轨道、缩略图、在线封面（默认关闭）与本地缓存、手动歌词搜索 |
| 界面 | `MainWindow*.cs`、`LibraryViews.cs`、`VirtualMediaShelf*.cs`、`Ui*.cs`、`GlassCanvas.cs` 等 | 主窗口与各页面、深浅主题与玻璃材质、迷你播放器、桌面歌词 |
| 系统集成 | `SystemIntegration.cs`、`ProcessSpectrum.cs`、`ProcessAudio.Interop.cs` | 系统媒体控件（SMTC）、本进程音频频谱 |
| 诊断与测试 | `Diagnostics.cs`、`UiPerformance.cs`、`*Test.cs` | `error.log`、性能记录；由 `--test-*` 开关运行的无界面回归 |

## 线程模型

- **UI 线程**：WinForms 消息循环。所有控件、页面状态和 `Store.State` 的修改都在这里进行。
- **mpv 事件泵**：没有独立线程。主窗口的 200 ms `System.Windows.Forms.Timer` 调用 `Playback.Tick()`，在 UI 线程上 `Poll()` libmpv 事件队列、推进队列和保存检查点。libmpv 自己的解码、音频和渲染线程在原生侧。首次创建内核在后台任务中完成（`Task.Run(CreateEngine)`），完成前播放请求排队。
- **扫描线程**：`Scanner.Scan` 在 `Task.Run` 中枚举目录、读取标签并分批写入资料库，经 `IProgress` 回报进度；写库通过 `Store` 内部的 `gate` 锁串行化。
- **后台工作**：目录监听的变更合并（`DirectoryMonitor` 的 drain 任务）、媒体探测与缩略图（受全局闸限制的独立 `Mpv` 实例）、在线封面工作队列（全局串行）、搜索索引构建、封面解码、缓存统计与清理。结果通过 `BeginInvoke`/`await` 回到 UI 线程再更新界面。
- **命名管道接收**：`SingleInstanceInbox` 异步等待后续实例的参数，转交 UI 线程处理。

## 数据流

1. 用户添加媒体目录 → `State.Roots` → 扫描线程生成 `Media` 记录（路径身份、标签、CUE 分轨）→ `Store.Upsert` 写库。
2. `DirectoryMonitor` 监听目录变化，能核实的改名/移动沿用原记录，其余触发受影响目录的增量扫描。
3. 界面从 `Store.Media` 构建库视图和搜索文档；播放请求交给 `Playback`，它维护音乐与视频各自的 `Session`（队列、位置、历史）并驱动 libmpv。
4. 播放进度、会话与设置通过检查点写回资料库；收藏、歌单、观看状态只改资料库，**不写回媒体文件**。

## 持久化

资料库目录（默认见 README 的“数据位置”，开发时由 `LOCALMEDIA_DATA` 指定）：

| 路径 | 内容 |
| --- | --- |
| `library.db` | SQLite，WAL 模式，`busy_timeout=5000` |
| `cache\` | 缩略图、在线封面、系统媒体控件封面，256 MiB LRU |
| `error.log` | 异常记录，1 MiB 轮转 |
| `before-restore-*.db` | 每次恢复备份前自动另存的数据库 |

SQLite 结构：

```sql
CREATE TABLE media(id TEXT PRIMARY KEY, identity TEXT UNIQUE NOT NULL, body TEXT NOT NULL);
CREATE TABLE state(id INTEGER PRIMARY KEY CHECK(id=1), body TEXT NOT NULL);
CREATE TABLE migration_history(version INTEGER PRIMARY KEY, applied_utc TEXT NOT NULL);
CREATE INDEX media_kind ON media(json_extract(body,'$.Kind'));
```

- `media.body` 是一条 `Media` 记录的 JSON（`System.Text.Json`），`identity` 是路径身份键；`state` 只有一行，`body` 是整个 `AppState`（媒体目录、两份会话与队列、歌单、设置、快捷键）的 JSON。
- 加载时一次读入全部记录；保存只写有变化的行。

### 迁移策略

- 结构版本记录在 `PRAGMA user_version`，当前为 **2**；每次迁移在同一事务里写 `migration_history`。
- 打开时 `user_version` 大于程序支持的版本即拒绝打开，不修改数据库（“由更新版本创建”）。
- **规则**：凡是改变表结构，或改变 `Media` / `AppState` 的 JSON 形状、使旧版本读写会丢字段的修改，都必须递增 `user_version` 并添加迁移步骤；同时更新 `Store.Restore.cs` 中备份恢复使用的结构定义和校验。仅增加可忽略的可选字段时，也要确认旧版本整体回写不会丢失新数据，否则同样递增版本。
- 备份文件是同结构的 SQLite 数据库，恢复时按不可信输入校验结构、版本和字段后，只复制类型化记录。

## 构建与发布

见 [BUILD.md](BUILD.md) 与 [RELEASING.md](RELEASING.md)。安装器（`tools/installer.nsi`）按载荷生成精确的文件清单，卸载只删除这些文件，不触碰资料库。
