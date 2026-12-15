// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;

namespace LocalMedia;

public sealed partial class MainWindow
{
    const string OnlinePage = "在线音乐";
    readonly TextBox onlineQuery = new GlassTextBox
    {
        AccessibleName = "搜索在线音乐", PlaceholderText = "搜索歌名或歌手", MaxLength = 100, BorderStyle = BorderStyle.None,
        BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink, Visible = false
    };
    TextBox HeaderSearch => page == OnlinePage ? onlineQuery : search;
    GlassCanvas? onlineHost;
    OnlineTrackGrid onlineGrid = null!;
    UiButton resultsTab = null!, availableTab = null!, downloadsTab = null!, sourcePicker = null!, listenAll = null!, folderPicker = null!;
    UiButton onlineStatusAction = null!, musicRights = null!, officialSearch = null!;
    Label onlineStatus = null!, onlinePrompt = null!, onlineHint = null!;
    readonly List<MusicSuggestion> suggestions = [];
    enum OnlineTab { Search, Downloadable, Downloads }
    OnlineTab onlineTab;
    MusicSource? chosenSource;
    string submittedQuery = "";
    readonly Dictionary<MusicSource, MusicResults> results = [];
    CancellationTokenSource? lookup;
    readonly OnlineCovers onlineCovers = new();
    CancellationTokenSource? coverLookup;
    int expectedSources;
    readonly Dictionary<string, DownloadJob> downloads = [];
    readonly SemaphoreSlim downloadSlots = new(2);
    int ActiveTransfers => downloads.Values.Count(d => d.Active);
    bool DownloadsOpen => onlineTab == OnlineTab.Downloads;

    void BuildOnlineSearch()
    {
        onlineQuery.BackColor = UiTheme.Surface;
        onlineQuery.ForeColor = UiTheme.Ink;
        searchShell.Controls.Add(onlineQuery);
        tips.SetToolTip(onlineQuery, "输入关键词后按 Enter 搜索在线音乐");
        onlineQuery.TextChanged += (_, _) =>
        {
            if (page != OnlinePage || searchClear == null) return;
            searchClear.Visible = onlineQuery.TextLength > 0;
            LayoutSearch();
        };
        onlineQuery.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            SubmitOnlineSearch();
        };
    }

    void LayoutOnlineSearch(int width, float scale)
    {
        bool online = page == OnlinePage;
        bool expanded = searchExpanded || search.TextLength > 0 || width >= 760 * scale;
        onlineQuery.Visible = online;
        search.Visible = !online && expanded;
        searchClear.Visible = HeaderSearch.TextLength > 0;
        searchShell.Width = (int)(scale * (online ? Math.Clamp(width / scale - 386, 190, 420)
            : expanded ? (width < 640 * scale ? 170 : 228) : 44));
        addMediaButton.Text = online ? "搜索" : "导入";
        addMediaButton.Glyph = online ? "" : UiTheme.Add;
        addMediaButton.AccessibleName = online ? "搜索在线音乐" : "打开文件或添加媒体目录";
    }

    void BuildOnlinePage()
    {
        visible = [];
        if (onlineHost == null)
        {
            var host = onlineHost = new GlassCanvas { Dock = DockStyle.Fill };
            resultsTab = TabButton("搜歌曲", () => SetOnlineTab(OnlineTab.Search));
            availableTab = TabButton("可下载", () => SetOnlineTab(OnlineTab.Downloadable));
            downloadsTab = TabButton("下载管理", () => SetOnlineTab(OnlineTab.Downloads));
            sourcePicker = (UiButton)Button("公开曲库", ChooseSource);
            sourcePicker.Glyph = "\uE71C";
            listenAll = (UiButton)Button("播放全部", () => PlayOnline(null));
            listenAll.Glyph = UiTheme.Play;
            folderPicker = (UiButton)Button("下载目录", () => ChooseMusicFolder());
            folderPicker.Glyph = UiTheme.Folder;
            onlineStatus = Caption("", 9.5f, UiTheme.Muted);
            musicRights = (UiButton)Button("开源与版权", ShowMusicRights);
            officialSearch = (UiButton)Button("去官网搜索", ShowOfficialMusic);
            musicRights.Style = officialSearch.Style = UiButtonStyle.Quiet;
            musicRights.Font = officialSearch.Font = OwnedFont(9.5f);
            onlineStatusAction = (UiButton)Button("音源详情", OnlineStatusClick);
            onlineStatusAction.Style = UiButtonStyle.Quiet;
            onlineStatusAction.Font = OwnedFont(9.5f);
            onlinePrompt = Caption("", 15f, bold: true);
            onlineHint = Caption("", 10f, UiTheme.Muted);
            onlineGrid = new OnlineTrackGrid { Execute = OnlineAction, Job = JobFor, AlbumCover = onlineCovers.Get };
            host.Controls.AddRange([resultsTab, availableTab, downloadsTab, sourcePicker, listenAll, folderPicker, musicRights, officialSearch,
                onlineStatus, onlineStatusAction, onlinePrompt, onlineHint, onlineGrid]);
            foreach (string keyword in new[] { "二胡", "Jazz", "Piano", "古筝" })
            {
                var card = new MusicSuggestion(suggestions.Count, keyword) { Font = OwnedFont(11f, FontStyle.Bold) };
                card.Click += (_, _) => { onlineQuery.Text = keyword; SubmitOnlineSearch(); };
                suggestions.Add(card);
                host.Controls.Add(card);
            }
            host.Resize += (_, _) => LayoutOnlinePage();
            content.Controls.Add(host);
        }
        onlineHost.Visible = true;
        onlineHost.BringToFront();
        RestoreMusicDownloads();
        UpdateOnlineView();
        if (!DownloadsOpen && onlineQuery.TextLength == 0 && IsHandleCreated)
            BeginInvoke(() => { if (!shuttingDown && page == OnlinePage && !DownloadsOpen) onlineQuery.Focus(); });
    }

    void LayoutOnlinePage()
    {
        if (onlineHost is not { IsDisposed: false } host || onlineGrid == null) return;
        float scale = host.DeviceDpi / 96f;
        int P(float x) => (int)Math.Round(x * scale);
        int w = host.ClientSize.Width, h = host.ClientSize.Height;
        if (w <= P(320) || h <= P(130)) return;
        host.SuspendLayout();
        try
        {
            resultsTab.SetBounds(0, 0, P(86), P(42));
            availableTab.SetBounds(P(90), 0, P(86), P(42));
            downloadsTab.SetBounds(P(180), 0, P(136), P(42));
            folderPicker.SetBounds(w - P(136), 0, P(136), P(40));
            sourcePicker.SetBounds(w - P(168), 0, P(168), P(40));
            listenAll.SetBounds(sourcePicker.Left - P(145), 0, P(135), P(40));
            listenAll.Visible = !DownloadsOpen && onlineGrid.Items.Any(t => t.CanPlay) && listenAll.Left > downloadsTab.Right;
            onlineStatusAction.SetBounds(w - P(115), P(46), P(115), P(36));
            musicRights.SetBounds(w - P(235), P(46), P(118), P(36));
            officialSearch.SetBounds(w - P(355), P(46), P(118), P(36));
            officialSearch.Visible = !DownloadsOpen && w > P(625);
            onlineStatus.SetBounds(P(8), P(46), Math.Max(1, (officialSearch.Visible ? officialSearch : musicRights).Left - P(10)), P(36));
            onlineGrid.SetBounds(0, P(88), w, Math.Max(1, h - P(88)));
            int start = P(93);
            int spacing = P(12);
            int tileWidth = (w - spacing * 3) / 4;
            int tileHeight = Math.Max(P(85), Math.Min((int)(tileWidth * .82f) + P(46), h - start - P(86)));
            onlinePrompt.SetBounds(P(6), start, w - P(12), P(38));
            onlineHint.SetBounds(P(7), start + P(42), w - P(14), P(28));
            for (int i = 0; i < suggestions.Count; i++)
                suggestions[i].SetBounds(i * (tileWidth + spacing), start + P(78), tileWidth, tileHeight);
            onlineGrid.SizeColumns();
        }
        finally { host.ResumeLayout(); }
    }

    void SetOnlineTab(OnlineTab tab)
    {
        onlineTab = tab;
        if (DownloadsOpen) RestoreMusicDownloads();
        UpdateOnlineView(true);
    }

    void ResetOnlineSearch()
    {
        lookup?.Cancel(); lookup = null;
        coverLookup?.Cancel();
        submittedQuery = onlineQuery.Text = "";
        expectedSources = 0;
        results.Clear();
        SetOnlineTab(OnlineTab.Search);
    }

    async void SubmitOnlineSearch()
    {
        if (page != OnlinePage || shuttingDown || restoringLibrary) return;
        string query = onlineQuery.Text.Trim();
        if (query.Length == 0) { ResetOnlineSearch(); onlineQuery.Focus(); return; }
        lookup?.Cancel();
        coverLookup?.Cancel(); coverLookup?.Dispose(); coverLookup = new();
        var artworkToken = coverLookup.Token;
        using var request = new CancellationTokenSource();
        lookup = request;
        if (DownloadsOpen) onlineTab = OnlineTab.Search;
        submittedQuery = query;
        results.Clear();
        var sources = chosenSource is { } single ? new[] { single } : OnlineMusic.Sources;
        expectedSources = sources.Length;
        UpdateOnlineView(true);
        try
        {
            // Observe each result independently. Cancellation of an older
            // query cannot publish into this page, even on a late response.
            await Task.WhenAll(sources.Select(async source =>
            {
                MusicResults result = await OnlineMusic.SearchAsync(source, query, request.Token);
                if (!ReferenceEquals(lookup, request) || request.IsCancellationRequested || shuttingDown || IsDisposed) return;
                results[source] = result;
                foreach (var t in result.Items.Where(t => t.CanPlay && t.Artwork.Length != 0).Take(12))
                    _ = LoadOnlineCover(t, artworkToken);
                if (!DownloadsOpen) UpdateOnlineView();
            }));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { if (ReferenceEquals(lookup, request) && !shuttingDown) ShowNotice(OnlinePage, OnlineMusic.Message(error)); }
        finally
        {
            if (ReferenceEquals(lookup, request))
            {
                lookup = null;
                if (!shuttingDown && !IsDisposed) UpdateOnlineView();
            }
        }
    }

    async Task LoadOnlineCover(OnlineTrack track, CancellationToken token)
    {
        await onlineCovers.LoadAsync(track, token);
        if (shuttingDown || IsDisposed || token.IsCancellationRequested || onlineCovers.Get(track) == null) return;
        if (page == OnlinePage) onlineGrid.RefreshTrack(track.Key);
        if (player.Current is { StreamTrack: { } current } item && current.Key == track.Key)
            LoadCover(item, footerCover);
    }

    internal static int MatchQuality(OnlineTrack t, string query)
    {
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        if (t.Title.Equals(query, cmp)) return 5;
        if (t.Title.StartsWith(query, cmp)) return 4;
        if (t.Title.Contains(query, cmp) || t.Artist.Equals(query, cmp)) return 3;
        if (t.Artist.Contains(query, cmp) || query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(k => t.Label.Contains(k, cmp))) return 2;
        return t.Album.Contains(query, cmp) ? 1 : 0;
    }

    void UpdateOnlineView(bool reset = false)
    {
        if (page != OnlinePage || onlineHost == null || onlineHost.IsDisposed || shuttingDown) return;
        bool saving = onlineTab == OnlineTab.Downloadable;
        resultsTab.Selected = onlineTab == OnlineTab.Search;
        availableTab.Selected = saving;
        downloadsTab.Selected = DownloadsOpen;
        int active = ActiveTransfers;
        downloadsTab.Text = active == 0 ? "下载管理" : $"下载管理 ({active})";
        sourcePicker.Visible = !DownloadsOpen;
        folderPicker.Visible = DownloadsOpen;
        sourcePicker.Text = chosenSource is { } source ? OnlineMusic.Name(source) : "公开曲库";
        sourcePicker.AccessibleName = "选择音源，当前为" + sourcePicker.Text;
        var tracks = DownloadsOpen
            ? downloads.Values.OrderByDescending(j => j.Active).ThenByDescending(j => j.Local == null)
                .ThenByDescending(j => j.Local?.Added).Select(j => j.Track).ToList()
            : results.Values.SelectMany(r => r.Items).Where(t => !saving || t.Download)
                .OrderByDescending(t => t.CanPlay).ThenByDescending(t => MatchQuality(t, submittedQuery))
                .ThenBy(t => t.Source).ToList();
        onlineGrid.Replace(tracks, DownloadsOpen, reset);
        onlineGrid.Visible = tracks.Count > 0;
        bool initial = !DownloadsOpen && submittedQuery == "";
        bool busy = lookup != null && !DownloadsOpen;
        int failed = results.Values.Count(r => r.Error != null);
        string state = busy ? $"搜索中  {results.Count} / {expectedSources}" : failed > 0 ? $"{failed} 个音源暂不可用" : "";
        int playable = tracks.Count(t => t.CanPlay);
        pageDescription.Text = DownloadsOpen ? $"已下载 {downloads.Values.Count(j => j.Local != null)} 首" :
            initial ? "开源项目整合  ·  按需联网" : $"{playable} 首可播   ·   {tracks.Count(t => t.Download)} 首可下载";
        string location = string.IsNullOrEmpty(store.State.MusicDownloadFolder) ? "首次下载时选择保存目录" : store.State.MusicDownloadFolder;
        onlineStatus.Text = DownloadsOpen ? location :
            initial ? "搜索时仅向所选音源发送关键词" :
            $"“{submittedQuery}”  ·  {tracks.Count} 条结果" + (state == "" ? "" : "     " + state);
        tips.SetToolTip(onlineStatus, onlineStatus.Text);
        onlineStatusAction.Text = DownloadsOpen ? "打开目录" : busy ? "停止搜索" : "音源详情";
        onlineStatusAction.AccessibleName = onlineStatusAction.Text;
        onlineStatusAction.Enabled = !DownloadsOpen || !string.IsNullOrEmpty(store.State.MusicDownloadFolder);
        onlinePrompt.Visible = onlineHint.Visible = tracks.Count == 0;
        onlinePrompt.Text = DownloadsOpen ? "还没有下载的歌曲" : initial ? "试试这些关键词" :
            busy ? "正在查找歌曲…" : failed == expectedSources ? "暂时连不上音源" :
            saving ? "没有可下载的歌曲" : "没有找到匹配的歌曲";
        onlineHint.Text = DownloadsOpen ? "点歌曲旁的“下载”，保存后会自动加入音乐库。" :
            initial ? "选一个关键词开始听歌。下载前请核对作品许可。" :
            busy ? "先返回的歌曲会直接显示在这里。" :
            failed == expectedSources ? "请检查网络，或换个音源再搜索。" :
            saving ? "切换到“搜歌曲”查看仅支持播放的结果。" : "换个关键词或音源再试。";
        foreach (var item in suggestions) item.Visible = initial;
        LayoutOnlinePage();
        TickOnlineMusic();
    }

    void TickOnlineMusic()
    {
        if (page != OnlinePage || onlineHost == null || !onlineGrid.Visible || shuttingDown) return;
        string? key = DownloadsOpen ? player.Current?.MusicOrigin?.Key : player.Current?.StreamTrack?.Key ?? player.Current?.MusicOrigin?.Key;
        if (onlineGrid.Playing == key && onlineGrid.Paused == player.Paused && onlineGrid.Buffering == player.Opening) return;
        onlineGrid.Playing = key; onlineGrid.Paused = player.Paused; onlineGrid.Buffering = player.Opening;
        onlineGrid.Invalidate();
    }

    void ChooseSource()
    {
        var menu = OnlineMenu();
        void Add(MusicSource? value, string label)
        {
            var item = new ToolStripMenuItem(label) { Checked = chosenSource == value };
            item.Click += (_, _) =>
            {
                chosenSource = value;
                if (onlineQuery.Text.Trim().Length > 0) SubmitOnlineSearch();
                else ResetOnlineSearch();
            };
            menu.Items.Add(item);
        }
        Add(null, "公开曲库 · 3 家");
        menu.Items.Add(new ToolStripSeparator());
        foreach (var source in OnlineMusic.Sources)
        {
            Add(source, OnlineMusic.Name(source) + (source == MusicSource.Audius ? " · 仅播放" : ""));
        }
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(sourcePicker, new Point(0, sourcePicker.Height));
    }

    void OnlineStatusClick()
    {
        if (DownloadsOpen)
        {
            if (store.State.MusicDownloadFolder is { } path && MusicDownload.LocalFolder(path)) LocateMusic(path, false);
            else ChooseMusicFolder();
            return;
        }
        if (lookup != null)
        {
            lookup.Cancel(); lookup = null;
            expectedSources = results.Count;
            if (expectedSources == 0) ResetOnlineSearch();
            else UpdateOnlineView();
            return;
        }
        var menu = OnlineMenu();
        foreach (var source in OnlineMusic.Sources)
        {
            if (chosenSource != null && source != chosenSource) continue;
            var r = results.GetValueOrDefault(source);
            string info = r?.Error ?? (r == null ? source == MusicSource.Audius ? "在线播放" : "按作品许可下载" :
                $"{r.Items.Count} 条结果   {r.Items.Count(t => t.CanPlay)} 可播   {r.Items.Count(t => t.Download)} 可下载");
            var item = new ToolStripMenuItem($"{OnlineMusic.Name(source)}    {info}");
            item.Click += (_, _) => { chosenSource = source; if (onlineQuery.TextLength > 0) SubmitOnlineSearch(); else UpdateOnlineView(); };
            menu.Items.Add(item);
        }
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(onlineStatusAction, new Point(0, onlineStatusAction.Height));
    }

    void PlayOnline(OnlineTrack? track)
    {
        if (track != null && (DownloadsOpen ? player.Current?.MusicOrigin?.Key :
            player.Current?.StreamTrack?.Key ?? player.Current?.MusicOrigin?.Key) == track.Key)
        { TogglePlayback(); return; }
        if (track != null && JobFor(track)?.Local is { } local && (DownloadsOpen || !track.CanPlay))
        {
            var list = downloads.Values.Select(d => d.Local).OfType<Media>().OrderByDescending(m => m.Added).ToList();
            _ = PlayWithFeedback(list, list.IndexOf(local), false);
            return;
        }
        if (track is { CanPlay: false }) { OpenMusicPage(track.Page); return; }
        var queue = onlineGrid.Items.Where(t => t.CanPlay).ToList();
        int index = track == null ? 0 : queue.FindIndex(t => t.Key == track.Key);
        if (index < 0 && track != null) { queue = [track]; index = 0; }
        if (queue.Count > 0) Transport(() => player.PlayStreams(queue, index));
    }

    static ContextMenuStrip OnlineMenu() => new() { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };

    void OnlineAction(OnlineTrack track, OnlineTrackGrid.Part part, Point where) => Try(() =>
    {
        if (part == OnlineTrackGrid.Part.Play) { PlayOnline(track); return; }
        if (part == OnlineTrackGrid.Part.Download)
        {
            var job = JobFor(track);
            if (job?.Local != null) LocateMusic(job.Local.Path, true);
            else if (job?.Active == true && DownloadsOpen) { job.Cancellation!.Cancel(); onlineGrid.Invalidate(); }
            else if (job?.Active == true) SetOnlineTab(OnlineTab.Downloads);
            else if (track.Download) StartMusicDownload(track);
            else if (!track.CanPlay) OpenMusicPage(track.Page);
            else ShowNotice(OnlinePage, "该音源仅开放在线播放。", NoticeLevel.Info);
            return;
        }
        var menu = OnlineMenu();
        AddOnlineActions(menu, track);
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(onlineGrid, where);
    });

    void AddOnlineActions(ContextMenuStrip menu, OnlineTrack track)
    {
        void Add(string label, Action action) => menu.Items.Add(label, null, (_, _) => Try(action));
        var job = JobFor(track);
        if (track.CanPlay || job?.Local != null) Add("播放 / 暂停", () => PlayOnline(track));
        if (job?.Local != null) Add("打开所在文件夹", () => LocateMusic(job.Local.Path, true));
        else if (job?.Active == true) Add("取消下载", () => job.Cancellation?.Cancel());
        else if (track.Download) Add("下载到本机", () => StartMusicDownload(track));
        if (track.Download) Add("选择下载目录…", () => ChooseMusicFolder());
        AddMusicOrigin(menu, job?.Local?.MusicOrigin ?? track.Origin);
    }

    void AddMusicOrigin(ContextMenuStrip menu, MusicOrigin origin)
    {
        string label = origin.Source + (origin.License == "" ? "" : " · " + origin.License);
        if (origin.Page.Length != 0)
            menu.Items.Add("打开来源页    " + label, null, (_, _) => Try(() => OpenMusicPage(origin.Page)));
        else menu.Items.Add(new ToolStripMenuItem(label) { Enabled = false });
        if (!string.IsNullOrWhiteSpace(origin.LicenseUrl) && OnlineMusic.ReadLicense(origin.LicenseUrl) != "")
        {
            menu.Items.Add("查看作品许可", null, (_, _) => Try(() => OpenMusicPage(origin.LicenseUrl)));
            if (!string.IsNullOrWhiteSpace(origin.Title))
                menu.Items.Add("复制来源与署名", null, (_, _) => Try(() =>
                {
                    Clipboard.SetText(origin.Attribution());
                    ShowNotice(page, "已复制来源、署名和许可信息，请按原始作品页的要求使用。", NoticeLevel.Info);
                }));
        }
    }

    static void OpenMusicPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo != "" ||
            uri.IdnHost is not ("music.163.com" or "y.qq.com" or "www.kugou.com" or "music.apple.com" or "www.jamendo.com"
                or "archive.org" or "commons.wikimedia.org" or "freemusicarchive.org" or "audius.co"
                or "5ssearch.kugou.com" or "dig.ccmixter.org" or "creativecommons.org" or "www.creativecommons.org"))
            throw new InvalidDataException("来源页地址无效。");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    DownloadJob? JobFor(OnlineTrack track) => downloads.GetValueOrDefault(track.Key);

    void RestoreMusicDownloads()
    {
        foreach (var pair in downloads.ToArray())
            if (pair.Value.Local is { } local && (!ReferenceEquals(store.FindById(local.Id), local)
                || local.MusicOrigin?.Key != pair.Key)) downloads.Remove(pair.Key);
        foreach (var media in LibrarySnapshot())
        {
            if (media.NetworkHold || media.MusicOrigin is not { } info ||
                downloads.ContainsKey(info.Key)) continue;
            var parts = info.Key.Split(':', 2);
            if (parts.Length != 2 || !Enum.TryParse<MusicSource>(parts[0], out var source) || !Enum.IsDefined(source)) continue;
            var track = new OnlineTrack(source, parts[1], media.Title,
                string.IsNullOrWhiteSpace(info.Author) ? media.Artist : info.Author, media.Album, media.Duration,
                Path.GetExtension(media.Path).TrimStart('.').ToUpperInvariant(), false, info.Page, info.License, CanPlay: false, LicenseUrl: info.LicenseUrl ?? "");
            downloads[track.Key] = new(track) { Local = media };
        }
    }

    static void LocateMusic(string path, bool file)
    {
        if (!MusicDownload.LocalFolder(file ? Path.GetDirectoryName(path) ?? "" : path) || file && !File.Exists(path))
            throw new FileNotFoundException("保存位置已移动或暂时离线。");
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        if (file) info.ArgumentList.Add("/select,");
        info.ArgumentList.Add(Path.GetFullPath(path));
        Process.Start(info);
    }

    bool ChooseMusicFolder()
    {
        using var picker = new FolderBrowserDialog
        {
            Description = "选择音乐下载目录 · 请按每首录音的许可使用，保存后自动入库",
            UseDescriptionForTitle = true, ShowNewFolderButton = true, AddToRecent = false
        };
        if (store.State.MusicDownloadFolder is { } directory && MusicDownload.LocalFolder(directory))
            picker.InitialDirectory = directory;
        if (picker.ShowDialog(this) != DialogResult.OK) return false;
        string folder = Path.GetFullPath(picker.SelectedPath);
        if (!MusicDownload.LocalFolder(folder))
        {
            ShowNotice(OnlinePage, "请选择本机或已连接移动盘上的目录。");
            return false;
        }
        store.State.MusicDownloadFolder = folder;
        store.SaveState();
        UpdateOnlineView();
        return true;
    }

    void StartMusicDownload(OnlineTrack track)
    {
        if (shuttingDown || restoringLibrary || !track.Download || JobFor(track) is { Active: true } or { Local: not null }) return;
        if (!MusicDownload.LocalFolder(store.State.MusicDownloadFolder))
            if (!ChooseMusicFolder()) return;
        string folder = store.State.MusicDownloadFolder;
        if (shuttingDown || restoringLibrary || string.IsNullOrEmpty(folder)) return;
        var job = new DownloadJob(track) { Cancellation = new CancellationTokenSource() };
        downloads[track.Key] = job;
        job.Work = DownloadAndImport(job, folder);
        UpdateOnlineView();
    }

    async Task DownloadAndImport(DownloadJob job, string folder)
    {
        var cancel = job.Cancellation!;
        var token = cancel.Token;
        var progress = new Progress<Transfer>(value =>
        {
            if (!job.Active || shuttingDown || IsDisposed) return;
            job.Transfer = value;
            if (page == OnlinePage) onlineGrid.RefreshTrack(job.Track.Key);
        });
        try
        {
            await downloadSlots.WaitAsync(token);
            try
            {
                var local = await Task.Run(() => MusicDownload.SaveAsync(job.Track, folder, progress, token), token);
                job.Local = local;
                if (IsDisposed || restoringLibrary) return;
                store.Upsert([local]);
                job.Local = store.FindById(local.Id) ?? LibrarySnapshot().FirstOrDefault(m => string.Equals(m.Path, local.Path, StringComparison.OrdinalIgnoreCase)) ?? local;
                if (shuttingDown) return;
                if (page != OnlinePage) RefreshCurrentPage();
                ShowNotice(OnlinePage, $"已下载并添加到音乐库 · {job.Track.Title}", NoticeLevel.Info,
                    "打开目录", () => Try(() => LocateMusic(local.Path, true)), 6);
            }
            finally { downloadSlots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { job.Failure = "已取消"; }
        catch (Exception error)
        {
            job.Failure = job.Local != null ? "已保存，加入音乐库失败" : OnlineMusic.Message(error);
            if (!shuttingDown && !IsDisposed)
                ShowNotice(OnlinePage, job.Failure + " · " + job.Track.Title, NoticeLevel.Warning,
                    "查看下载", () => { Navigate(OnlinePage); SetOnlineTab(OnlineTab.Downloads); });
        }
        finally
        {
            job.Cancellation = null;
            cancel.Dispose();
            if (!shuttingDown && !IsDisposed) { UpdateOnlineView(); updateStreamAction?.Invoke(); }
        }
    }

    void CancelOnlineWork()
    {
        lookup?.Cancel();
        coverLookup?.Cancel(); coverLookup?.Dispose(); coverLookup = null;
        onlineCovers.Dispose();
        foreach (var job in downloads.Values.ToArray()) job.Cancellation?.Cancel();
    }

    Task FinishOnlineWorkAsync() => Task.WhenAll(downloads.Values.Select(d => d.Work).OfType<Task>());
}
