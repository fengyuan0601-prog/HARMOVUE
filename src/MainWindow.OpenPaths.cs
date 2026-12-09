// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// What an open request (file dialog, drag and drop, command line, Explorer)
// contains. Only media, CUE sheets and M3U/M3U8 playlists are opened; any
// other file is skipped and reported. Pure, so it is tested headlessly.
sealed record OpenRequest(string[] Media, string[] Cues, string[] Playlists, string[] Folders, int Unsupported, int Missing)
{
    static readonly HashSet<string> playlistExtensions = new([".m3u", ".m3u8"], StringComparer.OrdinalIgnoreCase);
    // Scanner.IsMediaPath is the shared extension list.
    // MERGE (track b): replace these three checks with Scanner.Classify(path)
    // (None/Media/Cue/Playlist), Scanner.IsOpenablePath and Scanner.IsPlaylistPath.
    internal static bool IsMedia(string path) => Scanner.IsMediaPath(path);
    internal static bool IsCue(string path) => Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase);
    internal static bool IsPlaylist(string path) => playlistExtensions.Contains(Path.GetExtension(path));
    internal static bool IsOpenable(string path) => IsMedia(path) || IsCue(path) || IsPlaylist(path);

    internal static OpenRequest Classify(IEnumerable<string> paths, Func<string, bool> directoryExists, Func<string, bool> fileExists)
    {
        List<string> media = [], cues = [], playlists = [], folders = [];
        int unsupported = 0, missing = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string path;
            try { path = Path.GetFullPath(raw.Trim().Trim('"')); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { unsupported++; continue; }
            if (!seen.Add(path)) continue;
            if (directoryExists(path)) { folders.Add(path); continue; }
            if (!IsOpenable(path)) { unsupported++; continue; }
            if (!fileExists(path)) { missing++; continue; }
            (IsCue(path) ? cues : IsPlaylist(path) ? playlists : media).Add(path);
        }
        return new([.. media], [.. cues], [.. playlists], [.. folders], unsupported, missing);
    }

    // Several Explorer requests merged in one batch have no meaningful
    // order between processes; play them in natural file-name order.
    internal static string[] MergeBatch(IReadOnlyList<string[]> requests)
    {
        if (requests.Count == 1) return requests[0];
        return requests.SelectMany(r => r).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => Scanner.Natural(Path.GetDirectoryName(p) ?? "")).ThenBy(p => Scanner.Natural(Path.GetFileName(p))).ToArray();
    }
}

public sealed partial class MainWindow
{
    // Explorer starts one process per selected file ("%1"); each forwards its
    // path to this instance. Requests arriving close together are one batch.
    readonly List<string[]> pendingOpens = [];
    long lastOpenRequest, firstOpenRequest;
    bool openBatchScheduled;
    const int OpenBatchQuietMilliseconds = 650, OpenBatchLimitMilliseconds = 4000;

    // Entry for the single-instance inbox and command line. Returns
    // immediately so the inbox keeps draining while a batch collects.
    public Task OpenPaths(string[] paths)
    {
        paths = paths.Where(p => !p.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (paths.Length == 0 || shuttingDown) return Task.CompletedTask;
        long now = Environment.TickCount64;
        if (pendingOpens.Count == 0) firstOpenRequest = now;
        pendingOpens.Add(paths); lastOpenRequest = now;
        if (!openBatchScheduled) { openBatchScheduled = true; _ = FlushOpenBatch(); }
        return Task.CompletedTask;
    }

    async Task FlushOpenBatch()
    {
        try
        {
            while (!shuttingDown)
            {
                long now = Environment.TickCount64;
                if (now - lastOpenRequest >= OpenBatchQuietMilliseconds || now - firstOpenRequest >= OpenBatchLimitMilliseconds) break;
                await Task.Delay(120);
            }
        }
        finally { openBatchScheduled = false; }
        if (shuttingDown || IsDisposed) { pendingOpens.Clear(); return; }
        var batch = OpenRequest.MergeBatch(pendingOpens.ToArray());
        pendingOpens.Clear();
        await OpenPathsCore(batch, external: true);
    }

    void OpenFiles()
    {
        string media = string.Join(';', Scanner.Extensions.Select(s => "*" + s));
        using var f = new OpenFileDialog { Multiselect = true, Filter = $"影音、CUE 与歌单|{media};*.cue;*.m3u;*.m3u8|影音文件|{media}|CUE 与歌单|*.cue;*.m3u;*.m3u8" };
        if (f.ShowDialog() == DialogResult.OK)
            _ = OpenPathsCore(f.FileNames, external: false);
    }

    Task OpenDroppedPaths(string[] paths) => OpenPathsCore(paths, external: false);

    async Task OpenPathsCore(string[] paths, bool external)
    {
        Diagnostics.TracePlayback("file open requested");
        if (shuttingDown || restoringLibrary) return;
        openingFiles?.Cancel(); openingFiles?.Dispose();
        using var request = new CancellationTokenSource(); openingFiles = request;
        CancellationToken cancel = request.Token;
        int generation = scanGeneration;
        try
        {
            var opened = await Task.Run(() =>
            {
                var classified = OpenRequest.Classify(paths, Directory.Exists, File.Exists);
                var media = new List<Media>();
                foreach (var path in classified.Media) { cancel.ThrowIfCancellationRequested(); media.Add(Scanner.Read(path)); }
                foreach (var path in classified.Cues) { cancel.ThrowIfCancellationRequested(); media.AddRange(Scanner.Cue(path)); }
                return (Request: classified, Media: media);
            }, cancel);
            if (cancel.IsCancellationRequested || shuttingDown || !ReferenceEquals(openingFiles, request)) return;
            var list = opened.Media;
            store.Upsert(list.Where(m => m.Cue.Length == 0));
            foreach (var cue in list.Where(m => m.Cue.Length != 0).GroupBy(m => m.Cue, StringComparer.OrdinalIgnoreCase))
                store.UpsertCue(cue.Key, cue.DistinctBy(m => m.Key));
            var byKey = store.Media.ToDictionary(m => m.Key);
            var resolved = list.Select(m => byKey.GetValueOrDefault(m.Key)).OfType<Media>().ToList();
            if (resolved.Count > 0)
            {
                // Two queues: play the first item's kind, queue the rest of that kind.
                string kind = resolved[0].Kind;
                var queue = resolved.Where(m => m.Kind == kind).ToList();
                if (kind == "video") RememberVideoReturn();
                _ = PlayWithFeedback(queue.Cast<Media?>().ToList(), 0, kind == "music" && queue[0].ResumeMusic);
                if (kind == "music" && page != "音乐库") { PushLocation(); navigationVersion++; page = "音乐库"; group = "全部"; libraryMode = "歌曲"; Render(); }
                int other = resolved.Count - queue.Count;
                if (other > 0) ShowNotice(OpenNotice, $"音乐和视频使用各自的播放队列，另外 {other} 项已加入媒体库但未加入此次播放。", NoticeLevel.Info, seconds: 8);
            }
            var request0 = opened.Request;
            foreach (string playlist in request0.Playlists)
                await ImportPlaylistFile(playlist);
            string skipped = string.Join("，", new[] { request0.Unsupported > 0 ? $"{request0.Unsupported} 个文件不是影音、CUE 或歌单" : "", request0.Missing > 0 ? $"{request0.Missing} 个文件不存在" : "" }.Where(s => s.Length > 0));
            if (skipped.Length > 0) ShowNotice(OpenNotice, "已跳过：" + skipped + "。", NoticeLevel.Info, seconds: 8);
            if (resolved.Count == 0 && request0.Playlists.Length == 0 && request0.Folders.Length == 0 && skipped.Length == 0) Render();
            // Explicit files start before any folder scan in the same request.
            // A folder from the command line or Explorer becomes a permanent
            // media directory only after the user confirms it.
            foreach (string folder in request0.Folders)
            {
                if (cancel.IsCancellationRequested || shuttingDown || restoringLibrary || generation != scanGeneration) break;
                bool known = store.State.Roots.Any(r => r.Path.Equals(folder, StringComparison.OrdinalIgnoreCase));
                if (external && !known && !ConfirmAddRoot(folder)) continue;
                await ScanRoot(folder);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!shuttingDown && ReferenceEquals(openingFiles, request)) ReportError(e); }
        finally { if (ReferenceEquals(openingFiles, request)) openingFiles = null; }
    }

    bool ConfirmAddRoot(string folder)
    {
        using var dialog = new SettingsDialog("添加媒体目录", "", new Size(560, 250), dpiFactor, Font, "添加并扫描");
        dialog.Body.Controls.Add(new Label { Text = $"把“{folder}”添加为媒体目录？\n\nHARMOVUE 会扫描并持续监听其中的影音文件，原文件只读。之后可在设置中暂停或移除。", ForeColor = UiTheme.Ink, BackColor = UiTheme.Surface, Font = Font, Dock = DockStyle.Fill });
        dialog.Shown += (_, _) => (dialog.CancelButton as Control)?.Focus();
        return dialog.ShowDialog(this) == DialogResult.OK;
    }
}
