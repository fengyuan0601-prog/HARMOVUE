// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    CancellationTokenSource? videoFileCheck;
    bool recheckAllVideos, pendingFolders;
    readonly HashSet<string> pendingVideoPaths = new(StringComparer.OrdinalIgnoreCase);
    long nextVideoFileCheck;

    async void RequestVideoFileCheck(bool force = false, IReadOnlySet<string>? changedPaths = null, bool filesOnly = false)
    {
        if (shuttingDown || restoringLibrary || IsDisposed) return;
        if (changedPaths is { Count: 0 } || changedPaths == null && !force && Environment.TickCount64 < nextVideoFileCheck) return;
        if (videoFileCheck != null)
        {
            if (changedPaths != null)
            {
                pendingVideoPaths.UnionWith(changedPaths);
                pendingFolders |= !filesOnly;
                if (pendingVideoPaths.Count > 4096) { pendingVideoPaths.Clear(); recheckAllVideos = true; }
            }
            else recheckAllVideos |= force;
            return;
        }

        using var request = new CancellationTokenSource();
        videoFileCheck = request;
        try
        {
            bool changed = await Task.Run(() => store.RefreshVideoFiles(request.Token, changedPaths, filesOnly), request.Token);
            if (changed && !request.IsCancellationRequested && !shuttingDown && !restoringLibrary && !IsDisposed
                && page is "首页" or "视频库" or "收藏")
                RefreshCurrentPage(); // Keeps the page, group and scroll position.
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!shuttingDown && !IsDisposed) Diagnostics.Log(store.DirectoryPath, error);
        }
        finally
        {
            videoFileCheck = null;
            if (changedPaths == null) nextVideoFileCheck = Environment.TickCount64 + 15_000;
            if (recheckAllVideos || pendingVideoPaths.Count > 0)
            {
                var pending = recheckAllVideos ? null : new HashSet<string>(pendingVideoPaths, StringComparer.OrdinalIgnoreCase);
                recheckAllVideos = false;
                pendingVideoPaths.Clear();
                bool exact = !pendingFolders; pendingFolders = false;
                RequestVideoFileCheck(force: true, changedPaths: pending, filesOnly: exact);
            }
        }
    }

    void CancelVideoFileCheck()
    {
        recheckAllVideos = pendingFolders = false;
        pendingVideoPaths.Clear();
        videoFileCheck?.Cancel();
    }

    async void RecoverMissingVideo()
    {
        if (shuttingDown || restoringLibrary || applyingDirectoryRenames != null) return;
        var missing = store.MissingVideos();
        using var dialog = new SettingsDialog("重新关联视频", "选择原记录，再选择同一影片的新位置。已入库的重复记录会合并。",
            new Size(640, 430), dpiFactor, BaseFont, "选择文件");
        var filter = SettingsTextInput("");
        filter.Dock = DockStyle.Top;
        filter.PlaceholderText = "按片名或原路径搜索";
        filter.AccessibleName = "搜索缺失的视频";
        var list = new SettingsChoiceList { Dock = DockStyle.Fill, Font = BaseFont, AccessibleName = "缺失视频" };
        var empty = Caption("暂无缺失视频", 11, UiTheme.Muted);
        empty.Dock = DockStyle.Fill;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        dialog.Body.Controls.AddRange([list, empty, filter]);
        void Filter()
        {
            string query = filter.Text.Trim();
            var options = missing.Where(item => item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(100).ToArray();
            list.Visible = options.Length != 0;
            empty.Visible = !list.Visible;
            empty.Text = missing.Count == 0 ? "暂无缺失视频" : "没有匹配的视频";
            list.Items.Clear();
            list.Items.AddRange(options);
            if (options.Length != 0) list.SelectedIndex = 0;
            dialog.SaveButton.Enabled = list.SelectedIndex >= 0;
        }
        filter.TextChanged += (_, _) => Filter();
        list.SelectedIndexChanged += (_, _) => dialog.SaveButton.Enabled = list.SelectedIndex >= 0;
        dialog.Shown += (_, _) => Filter();
        if (dialog.ShowDialog(this) != DialogResult.OK || list.SelectedItem is not Media record) return;
        using var select = new OpenFileDialog { Title = "为「" + record.Title + "」选择新路径" };
        if (select.ShowDialog(this) != DialogResult.OK || applyingDirectoryRenames != null || restoringLibrary || shuttingDown) return;
        using var request = new CancellationTokenSource();
        applyingDirectoryRenames = request;
        try
        {
            string path = select.FileName;
            var scanned = await Task.Run(() =>
            {
                using var reader = new Enrichment.ProbeSession();
                return Scanner.ReadForOpen(store, path, reader, request.Token);
            }, request.Token);
            if (request.IsCancellationRequested || shuttingDown || restoringLibrary) return;
            if (player.Current?.Kind == "video") player.SavePosition();
            var recovered = store.RecoverMissingVideo(record, scanned, player.Current?.Id, request.Token);
            player.ApplyVideoRelinks([recovered]);
            status.Text = "已恢复视频关联";
            messageUntil = DateTime.Now.AddSeconds(4);
            RefreshCurrentPage();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!shuttingDown) { try { Diagnostics.Log(store.DirectoryPath, error); } catch { } ShowNotice(PlaybackNotice, "无法重新关联视频：" + UserMessage(error)); } }
        finally { applyingDirectoryRenames = null; }
    }
}
