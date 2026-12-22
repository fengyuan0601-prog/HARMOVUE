// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// Settings › 数据: the two "clear records" actions. Both confirm first with
// Cancel focused. Media files are never touched.
public sealed partial class MainWindow
{
    void ResetBrowser()
    {
        DisposeLibraryNavigationCache();
        backStack.Clear(); videoReturn = null; pendingAnchor = null; searchReturn = null;
        group = "全部"; libraryMode = "歌曲"; videoLibraryMode = "全部视频"; albumPreview = null;
        railQueueDirty = true;
    }

    async void ClearAllSessions()
    {
        if (restoringLibrary || shuttingDown) return;
        if (!ConfirmDestructive("清空播放记录",
            "清空音乐和视频的播放队列、“继续听”“继续看”入口以及播放历史？\n\n媒体库、歌单、收藏和每个文件的观看进度都会保留。正在播放的内容会停止。此操作无法撤销。",
            "清空")) return;
        CancelPendingPlayback();
        player.Clear();
        if (await RunLibraryOperation("清空播放记录", () => Task.Run(store.ClearSessions), "播放记录已清空。媒体库、歌单、收藏和观看进度均已保留。") && !shuttingDown)
        {
            RefreshQueue(); UpdatePlayerChrome(); RefreshCurrentPage();
        }
    }

    async void ResetWholeLibrary()
    {
        if (restoringLibrary || shuttingDown || busyOperation != null) return;
        if (!ConfirmDestructive("清空资料库",
            "移除所有媒体记录、歌单、收藏、播放队列、观看进度和媒体目录，回到首次使用时的欢迎页？\n\n电脑上的音乐和视频文件不会被删除或修改。清空前会自动保存一份经过校验的备份，之后可在“恢复备份”中恢复。",
            "清空")) return;
        if (ActiveTransfers > 0)
        {
            ShowNotice(QueueNotice, "请先完成或取消音乐下载，再清空资料库。", NoticeLevel.Info);
            return;
        }
        // Stop everything that reads or writes the library first.
        CancelScans(); CancelVideoFileCheck(); openingFiles?.Cancel();
        if (scanCompletion != null) { status.Text = "正在停止扫描…"; await Task.WhenAny(scanCompletion, Task.Delay(TimeSpan.FromSeconds(10))); }
        if (scan != null) { ShowNotice(QueueNotice, "扫描仍在结束中，请稍后再清空资料库。", NoticeLevel.Info); return; }
        CancelPendingPlayback();
        player.Clear();
        string? backup = null;
        bool done = await RunLibraryOperation("清空资料库", async () => backup = await Task.Run(store.ResetLibrary));
        if (!done || shuttingDown || IsDisposed) return;
        UpdateWatchers();
        ResetBrowser();
        RefreshQueue(); UpdatePlayerChrome();
        Navigate("音乐库");
        status.Text = $"资料库已清空。清空前的备份“{Path.GetFileName(backup)}”保存在数据文件夹，可在 恢复备份 中恢复。";
        messageUntil = DateTime.Now.AddSeconds(20);
    }
}
