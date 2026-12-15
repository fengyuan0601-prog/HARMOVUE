# 发布手册

正式版本只由 `tools/release.ps1` 产出，并通过下面的人工门槛。任一项未通过就不发布；未检查的项目不写成通过。

## 1. 准备

- [ ] 所有改动已合入 `main`，CI 通过。
- [ ] 版本号一致：`src/LocalMedia.csproj` 的 `<Version>`、`tools/installer.nsi` 的 `APP_VERSION` 回退值、README 的“当前版本”、`RELEASE_NOTES.md` 第一个标题、`docs/VALIDATION.md` 第一个版本小节。`release.ps1` 会核对。
- [ ] `docs/KNOWN_ISSUES.md` 和 `docs/VALIDATION.md` 已更新，不再含 `TODO(release)`。
- [ ] 依赖未变时确认仍是 R3 内核（`DEPENDENCIES.json`）与原锁文件；依赖变化时准备新的对应源码材料，更新 `THIRD_PARTY_NOTICES.md`、`docs/NATIVE_RUNTIME.md`、`OPEN_SOURCE.html`。
- [ ] 可用磁盘空间至少 1 GB（载荷、安装包、测试资料库与缓存）。

## 2. 出包

在干净的工作区、待发布的提交上运行（Windows PowerShell 5.1 或 PowerShell 7 均可）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\release.ps1 `
  -NativeLibrary D:\deps\libmpv-2.dll `
  -WarmupHelper D:\deps\Harmovue.NativePrewarm.exe `
  -MediaSample D:\samples\short-2s.mp4 `
  -DotNet D:\tools\dotnet\dotnet.exe `
  -NuGetSource D:\offline\nuget-feed `
  -MakeNsis D:\tools\nsis-3.04\makensis.exe `
  -OutputDirectory D:\release\HARMOVUE-x.y.z
```

脚本依次：检查工作区干净且提交已带或可打 `v<版本>` 标签 → 核对版本号与 `TODO(release)` → 用固定内核与预热 helper 构建到新目录 → 以隔离 `LOCALMEDIA_DATA` 运行五组离线回归（搜索、在线音乐离线检查、资料库、播放切换和字幕）并确认测试未改动载荷 → 编译正式安装包 → 用 `git archive` 生成应用源码 zip → 写 `SHA256SUMS.txt`。

输出：

| 文件 | 用途 |
| --- | --- |
| `HARMOVUE-<版本>-win-x64-Setup.exe` | 发布资产 |
| `HARMOVUE-<版本>-application-source.zip` | 发布资产，对应提交的完整应用源码 |
| `SHA256SUMS.txt` | 发布资产 |
| `work\RELEASE_MANIFEST.json` | 版本、提交、内核与 helper 摘要、测试 PASS 数、安装包摘要、载荷清单 |
| `work\payload`、`work\tests`、`work\installer`、`work\logs` | 载荷、测试资料库与日志、安装器生成清单与 makensis 日志 |

## 3. 人工门槛（发布阻断项）

- [ ] **正式 Setup.exe 真实安装**：在干净的 Windows 账户或来宾中，用上一步生成的正式安装包（不是 `-TestOnly` 安装器）依次完成并记录：
  - [ ] 全新安装：默认目录、开始菜单与桌面快捷方式、“应用”列表中的名称/版本/发布者/大小、Setup.exe 属性页版本信息。
  - [ ] 从上一个正式版升级（安装目录内已有 `Data`、合成资料库）：资料库内容前后一致，继续使用原 `Data`。
  - [ ] 卸载：程序文件、快捷方式、文件关联移除；资料库与安装目录中的其他文件保留；卸载提示的资料库位置正确。
  - [ ] 重装：沿用保留的资料库。
  - [ ] 文件关联：音乐和视频文件在资源管理器中显示不同图标，“打开方式”可选 HARMOVUE。
  - [ ] 降级提示：在较新版本之上运行较旧安装包时出现提示，默认不继续。
  - [ ] 选择不合适的目录（非空目录、磁盘根目录）时停在目录页可重选。
- [ ] **缩放**：至少一台 100% 和一台 150% 系统缩放的机器，检查音乐库、视频库、播放页、设置、对话框的排版、截断与焦点；同时保留 200% 的检查。
- [ ] 真实播放：音乐与视频各播放一次，确认有声音和画面、字幕可见、全屏进出正常。
- [ ] 代表性截图已保存到验收记录。

## 4. 发布

- [ ] 打标签并推送：`git tag -a v<版本> <提交> -m "HARMOVUE <版本>"`，`git push origin main v<版本>`。
- [ ] 在 GitHub Release 上传安装包、应用源码 zip、`SHA256SUMS.txt`；发布说明写明依赖对应源码入口。
- [ ] **v1.0.5 Release 的依赖源码资产永久保留**：只要后续版本沿用同一内核和托管依赖，它们就是这些版本的对应源码，不得删除或替换。
- [ ] 从公开页面重新下载三项资产，核对 SHA256 与本地一致后，才把发布标记为完成。
- [ ] 把 `RELEASE_MANIFEST.json` 与验收记录归档到维护包。

## 5. 发布后

- [ ] 确认“检查新版本”（开启时）能识别新版本。
- [ ] 把发布中发现但未修复的问题写入 `docs/KNOWN_ISSUES.md`。
