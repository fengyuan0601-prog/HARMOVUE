# 构建

需要 Windows x64、global.json 指定的 .NET SDK 10.0.402，以及 Windows PowerShell 5.1 或 PowerShell 7（两者都受支持，CI 分别运行）。脚本不自动安装工具，不更改系统安全策略，也不写入用户级环境变量；进程内设置的变量在脚本结束时恢复。默认缓存和输出放在仓库的 `.cache`、`artifacts`（均被 git 忽略），可用参数指向任意位置。

执行策略阻止本地脚本时，可只对当次调用放行，例如：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build.ps1 -SourceOnly
```

## 无播放内核的源码构建

```powershell
.\tools\build.ps1 -SourceOnly
.\tools\test.ps1
```

`build.ps1` 每次输出到新的 `artifacts\app-<时间>` 目录，并把路径记在 `artifacts\last-build.txt`，`test.ps1` 不带参数时使用它。源码构建用于验证托管代码、拼音搜索、字幕文本处理、文件引用、歌单和 SQLite 备份/恢复等数据逻辑，`SourceOnly` 明确排除本地可能存在的 libmpv 和预热 helper。该产物不能用于验收真实播放。

直接用 `dotnet build src/LocalMedia.csproj -c Release` 也可编译应用代码；原生依赖为运行时输入。

## 输出目录

输出目录必须不存在或为空。脚本从不清空、删除或覆盖已有文件；目录非空时会停止并说明原因，请换一个 `-OutputDirectory`，或在确认其中没有 `Data` 之后自行移走旧目录。不要把含有个人 `Data` 的安装目录当作输出目录。

## 可播放构建

正式内核是 R3 `libmpv-2.dll`（67,378,641 字节，SHA256 `649375F4CBE1BD0455F00C8CBCB6BA7EE85F431DE6432202D53A30F0C7F99F19`，权威记录在 `DEPENDENCIES.json`）。`build.ps1` 默认核对这个摘要，不一致即停止：

```powershell
.\tools\build.ps1 -NativeLibrary 'D:\deps\libmpv-2.dll' `
  -WarmupHelper 'D:\deps\Harmovue.NativePrewarm.exe' `
  -OutputDirectory 'D:\build\HARMOVUE'
```

使用自备内核时显式加 `-AllowUnpinnedNative`（或用 `-ExpectedNativeSHA256` 指定经你核对的摘要）。`BUILD_PROVENANCE.json` 会记录内核摘要、是否与 R3 一致、是否跳过核对；这样的构建不能作为正式安装包发布，其许可与对应源码由构建者负责。从 [mpv 的安装页](https://mpv.io/installation/) 查找上游说明，内核必须是 AMD64。

`BUILD_PROVENANCE.json` 随载荷进入安装包，只记录版本、源码提交、是否有未提交的修改、SDK、锁文件摘要、内核与 helper 摘要，不记录本机路径。它不是公开分发的放行记录。

## 测试

```powershell
.\tools\test.ps1 -Application D:\build\HARMOVUE\LocalMedia.exe -MediaSample D:\samples\short.mp4
```

每项测试使用新的 `LOCALMEDIA_DATA`、TEMP 和单文件解压目录，结果写入 `-WorkDirectory`（默认 `artifacts\tests-<guid>`）的 `RESULTS.json`。

| 开关 | 何时运行 | 需要 |
| --- | --- | --- |
| `--test-search` | 总是 | — |
| `--test-online-music` | 总是 | 十一个曲库的合成响应、权限、文件与备份样本，无需联网 |
| `--test-library-data` | 总是 | — |
| `--test-playback-transitions` | 应用旁有 `libmpv-2.dll` | `-MediaSample`：约 2 秒、含音视频的本地 .mp4，会被复制，原件不改 |
| `--test-subtitle-service` | 同上 | 同上 |

有内核但不想跑播放测试时加 `-SkipPlayback`。播放测试使用 null 输出，不代表听音、可见画面或冷启动验收。

`LOCALMEDIA_DATA` 环境变量让应用使用指定的资料库目录，仅供开发和测试。不要把它指向个人资料库；未设置时应用使用默认资料库。

如需检查公网来源，先为每次测试指定新的空目录作为 `LOCALMEDIA_DATA`。以下两项需要固定播放内核和外网，均先执行在线音乐的离线检查。常规构建、回归及 CI 不运行公网测试。

- `LocalMedia.exe --test-online-live` 查询[十一个曲库](ONLINE_MUSIC.md)，执行在线解码、下载、回放及备份恢复。结果写入 `online-live.txt`。
- `LocalMedia.exe --test-online-cn` 仅查询网易云音乐、酷我音乐和 5sing，以「古琴」「高山流水」检查试听、跳转、保存、回放及署名。结果写入 `online-cn.txt`。

公开曲目、下载设置、限流与网络变化都可能使测试失败。请核对每家结果，用新的隔离目录复测。不要分发测试音频。

## 可选预热辅助程序

提供已有的 x64 MinGW-w64 GCC：

```powershell
.\tools\build.ps1 -NativeLibrary 'D:\deps\libmpv-2.dll' `
  -HelperCompiler 'D:\tools\mingw64\bin\gcc.exe'
```

helper 源码为 `tools/native-prewarm/native-prewarm.c`，只使用 Windows 系统 API，不含解码器，编译结果放在 `.cache\helper-<时间>`。正式 helper 的 SHA256 是 `0D51D01299885E7CEEBF82988F18A0871D6F76DD5F5EB65142A0F60994C282E9`。缺失时应用回退到正常加载路径；不能把原有优化内核与 helper 组合的历史耗时写成任意构建的保证。

## 缓存、工具与离线还原

```powershell
.\tools\build.ps1 -SourceOnly `
  -DotNet 'D:\tools\dotnet\dotnet.exe' `
  -CacheRoot 'D:\cache\HARMOVUE' `
  -PackageCache 'D:\cache\nuget' `
  -NuGetSource 'D:\offline\nuget-feed'
```

| 参数 | 默认 | 说明 |
| --- | --- | --- |
| `-DotNet` | `dotnet` | SDK 的 `dotnet.exe` |
| `-CacheRoot` | `.cache` | CLI 主目录、NuGet HTTP/插件缓存、日志 |
| `-PackageCache` | `.cache\packages` | `NUGET_PACKAGES` |
| `-TempDirectory` | `.cache\temp` | 构建进程的 TEMP/TMP |
| `-LogDirectory` | `.cache\logs\build-<时间>` | `restore.log`、`publish.log` |
| `-NuGetSource` | — | 只含 `.nupkg` 的离线目录；脚本生成只含该源的 NuGet.Config |
| `-NuGetConfig` | — | 自备 NuGet.Config（与 `-NuGetSource` 二选一） |

还原始终使用 `--locked-mode`。不要修改锁文件来掩盖还原失败；构建结束时脚本核对锁文件未被改动。

构建设置 `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false`、`DOTNET_NOLOGO`、`DOTNET_CLI_TELEMETRY_OPTOUT` 等进程变量，避免 SDK 首次运行把 `.dotnet\tools` 写入用户 PATH，结束后恢复调用者原有的值。

## 安装器

`tools/installer.nsi` 与相关 NSIS 文件保留安装路径、文件占用预检、相同原生库保留、旧布局迁移和 Data 保护逻辑。使用 `tools/Compile-Installer.ps1` 生成与准确载荷相符的预检/卸载清单，不直接调用 makensis：

```powershell
.\tools\Compile-Installer.ps1 -PayloadDirectory D:\build\HARMOVUE `
  -EvidenceDirectory D:\build\installer-evidence `
  -MakeNsis 'D:\tools\nsis\makensis.exe' `
  -InstallerOutput D:\build\HARMOVUE-x.y.z-win-x64-Setup.exe
```

- `-MakeNsis` 省略时依次使用 `MAKENSIS` 环境变量和 PATH 上的 makensis。正式安装包使用 NSIS 3.04。
- 版本号取自载荷 `LocalMedia.exe` 的产品版本，与 `src/LocalMedia.csproj` 不一致时拒绝编译；文件版本写入 Setup.exe 的版本资源。
- 载荷必须含 `libmpv-2.dll`、`e_sqlite3.dll`、`icons\audio.ico` 和 `icons\video.ico`，不得含 `Data`、资料库文件或目录链接。`*.pdb` 不进入安装包。
- `-TestOnly` 生成不写注册表、快捷方式和文件关联的测试安装器。CI 对源码构建使用 `-TestOnly -AllowMissingNative`，以标记过的占位文件代替内核，仅检查脚本可编译。
- 压缩使用 NSIS 的 solid LZMA。

安装器行为：

- 新安装默认 `%LOCALAPPDATA%\Programs\HARMOVUE`；已登记的安装沿用原目录；卸载后重装时，若上次目录仍有 `Data\library.db` 则沿用该目录。
- 目录页拒绝磁盘根目录、目录链接和含其他文件的非空目录，并停在目录页让用户重选；静默安装以退出码 87 结束。
- 资料库：新安装由应用使用 `%LOCALAPPDATA%\HARMOVUE\Data`，已有 `<安装目录>\Data` 的安装继续使用原位置。安装和卸载都不删除这两处中的任何文件。
- 卸载只删除生成清单中列出的程序文件、空的程序子目录、快捷方式、我们写入的文件关联和注册项，保留 `HARMOVUE.install` 标记与 `HKCU\Software\LocalMedia\LastInstallDir`。
- 文件关联：音频扩展名（含 `.cue`）指向 `LocalMedia.Audio`（“HARMOVUE 音乐”，`icons\audio.ico`），视频扩展名指向 `LocalMedia.Video`（“HARMOVUE 视频”，`icons\video.ico`），只写 `OpenWithProgids`，不改用户的默认程序选择。升级时移除 1.1.1 及更早版本的 `LocalMedia.Media` 值和键。写入或移除后通知资源管理器刷新图标。
- 降级：已登记版本比安装包新时，交互安装提示并默认不继续；静默安装返回 1638，除非加 `/ALLOWDOWNGRADE`。
- 静默参数与退出码见 [README](../README.md#静默安装与退出码)。

正式发布由 [release.ps1](../tools/release.ps1) 串联构建、测试、编译安装器和生成校验文件，流程见[发布手册](RELEASING.md)。正式二进制及其[原生分发材料](NATIVE_RUNTIME.md)由版本 Release 提供；构建本身不被当作真实播放、界面或安装验收。

## 使用修改版 TagLibSharp

托管依赖源码包保留 TaglibSharp-2.3.0.0 的完整对应源码、原许可和构建文件。可在独立 checkout 中按其上游入口编译适用 .NET target。将本应用 `src/LocalMedia.csproj` 的 TagLibSharp `PackageReference` 替换为修改项目的 `ProjectReference`，或指向修改程序集的普通 `Reference`（`Private=true`），为该 checkout 重新生成锁文件，再执行正常 publish。不要用旧锁文件伪装依赖未变。

TagLibSharp 会进入单文件应用，不能仅把另一个同名 DLL 放到安装目录就声称替换成功；应重新发布应用、保留 LGPL 文本并实际验证标签读取。完整应用源码和构建入口已提供，未设置阻止重新发布/调试修改版的条款。正式包使用原锁定 NuGet 2.3.0，未声称验证过任意修改版 TagLibSharp。
