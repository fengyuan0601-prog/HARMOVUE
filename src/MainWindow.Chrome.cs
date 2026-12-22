// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    readonly List<UiButton> navigationButtons = [];
    readonly ToolTip tips = new() { InitialDelay = 450, ReshowDelay = 100, AutoPopDelay = 8000 };
    readonly GlassCanvas playerBar = new() { Dock = DockStyle.Bottom, Height = 88, BackColor = UiTheme.Sidebar, Floating = true, AccessibleName = "播放控制" };
    readonly SurfacePanel searchShell = new() { Width = 220, Height = 36, Radius = 18, ShowBorder = false, SolidSurface = true, BackColor = UiTheme.Surface };
    readonly PictureBox footerCover = new CoverPictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = UiTheme.Surface, Cursor = Cursors.Hand };
    readonly Label footerSubtitle = new GlassLabel() { ForeColor = UiTheme.Muted, AutoEllipsis = true };
    UiButton transportPlay = null!, transportPrevious = null!, transportNext = null!, queueShortcut = null!, volumeShortcut = null!;
    string? footerMediaId;
    readonly Label pageHeading = new GlassLabel() { AutoEllipsis = true };
    readonly Label pageDescription = new GlassLabel() { AutoEllipsis = true, ForeColor = UiTheme.Muted };
    UiButton addMediaButton = null!, shuffleButton = null!, repeatButton = null!, transportMore = null!, lyricsShortcut = null!;
    int openPlaybackMenus;
    bool searchExpanded;
    UiButton searchClear = null!;


    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UiTheme.WindowChrome(this, !immersiveVideo); }

    void Navigate(string destination)
    {
        if (TryReturnFromVideo(destination)) return;
        // The search box holds a query only on the results page; choosing
        // another page from the rail leaves search.
        bool leavingSearch = search.Text.Length > 0 && page == "首页";
        if (search.Text.Length > 0) { searchTimer.Stop(); search.Text = ""; searchTimer.Stop(); if (leavingSearch && searchReturn is { } before) PushEntry(before); searchReturn = null; }
        if (destination != page) { if (!leavingSearch) PushLocation(); settingsPanel = null; }
        navigationVersion++;
        bool returnToVideo = destination == "视频库" && page == "正在播放" && rememberedVideoContext != null;
        if (immersiveVideo) ExitVideoPresentation();
        if (destination != "音乐库") albumPreview = null;
        page = destination;
        if (returnToVideo) restoreVideoFocus = true;
        else if (destination != "视频库" || drawnVideoContext == null) { group = "全部"; detailId = null; }
        if (destination == "视频库") RequestGpuWarmup();
        Render();
        if (destination is "视频库" or "收藏" or "首页") RequestVideoFileCheck();
    }
    void ResumeSession(string kind, bool showPage = false) => _ = ResumeWithFeedback(kind, showPage: showPage);
    Label Caption(string text, float size = 10, Color? color = null, bool bold = false) => new GlassLabel()
    {
        Text = text, ForeColor = color ?? UiTheme.Ink, Font = OwnedFont(size, bold ? FontStyle.Bold : FontStyle.Regular), AutoEllipsis = true, BackColor = Color.Transparent
    };
    UiButton IconButton(string label, string glyph, Action action, bool primary = false)
    {
        var button = new UiButton { Text = label, AccessibleName = label, IconOnly = true, Glyph = glyph, Style = primary ? UiButtonStyle.Circle : UiButtonStyle.Quiet, Width = 36, Height = 36, Margin = new Padding(0) };
        button.Click += (_, _) => Try(action); tips.SetToolTip(button, label); return button;
    }
    void BuildChrome()
    {
        main.BackColor = BackColor = UiTheme.Background; ForeColor = UiTheme.Ink;
        nav.BackColor = UiTheme.Sidebar;
        // The rail is one material surface; avoid opaque layout hosts over it.
        var rail = (GlassCanvas)nav;
        rail.Material = GlassMaterial.Rail;
        rail.CornerRadius = 26;
        rail.SurfaceInset = new Padding(10, 14, 0, 14);
        var mark = Brand.Mark();
        nav.Disposed += (_, _) => mark.Dispose();
        nav.Paint += (_, e) =>
        {
            float scale = nav.DeviceDpi / 96f;
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(mark, 32 * scale, 27 * scale, 42 * scale, 42 * scale);
        };
        var drawer = (GlassCanvas)nowRail;
        drawer.BackColor = UiTheme.Sidebar; drawer.Material = GlassMaterial.Rail;
        drawer.CornerRadius = 26; drawer.SurfaceInset = new Padding(0, 14, 10, 14);
        void Route(string route, string label, string glyph)
        {
            var button = new UiButton { Text = label, Glyph = glyph, IconOnly = false, Style = UiButtonStyle.Navigation, Width = 64, Height = 66, Margin = Padding.Empty, AccessibleName = route, Font = OwnedFont(8.5f) };
            button.Click += (_, _) => Navigate(route); tips.SetToolTip(button, route); navigationButtons.Add(button); nav.Controls.Add(button);
        }
        Route("音乐库", "音乐", UiTheme.Music); Route("视频库", "视频", UiTheme.Video);
        Route("在线音乐", "在线", "\uE753");
        Route("歌单与集合", "歌单", UiTheme.Library); Route("收藏", "收藏", UiTheme.Favorite);
        Route("设置", "设置", UiTheme.Settings);
        nav.Resize += (_, _) => LayoutNavigation();

        toolbar.BackColor = UiTheme.Background;
        search.BorderStyle = BorderStyle.None; search.BackColor = UiTheme.Surface; search.ForeColor = UiTheme.Ink; search.PlaceholderText = "搜索"; search.AccessibleName = "搜索音乐与视频";
        tips.SetToolTip(search, "搜索音乐、视频或文件 · 支持拼音 · Ctrl+F");
        searchShell.Controls.Add(search);
        BuildOnlineSearch();
        searchClear = new UiButton { Text = "清除搜索", AccessibleName = "清除搜索", IconOnly = true, Glyph = "", Style = UiButtonStyle.Quiet, Visible = false, TabStop = false };
        searchClear.Click += (_, _) =>
        {
            if (page == "在线音乐") { ResetOnlineSearch(); onlineQuery.Focus(); }
            else { ClearSearch(); search.Focus(); }
        };
        tips.SetToolTip(searchClear, "清除搜索 · Esc");
        searchShell.Controls.Add(searchClear);
        search.TextChanged += (_, _) => { bool show = search.Text.Length > 0; if (searchClear.Visible != show) { searchClear.Visible = show; LayoutSearch(); } };
        searchShell.Cursor = Cursors.Hand;
        searchShell.Click += (_, _) => { searchExpanded = true; LayoutChrome(); HeaderSearch.Focus(); };
        search.LostFocus += (_, _) => { if (search.Text.Length == 0) { searchExpanded = false; LayoutChrome(); } };
        searchShell.Paint += (_, e) => UiTheme.Glyph(e.Graphics, UiTheme.Search, new Rectangle((int)(11 * DeviceDpi / 96f), 0, (int)(24 * DeviceDpi / 96f), searchShell.Height), UiTheme.Muted, 11);
        searchShell.Resize += (_, _) => LayoutSearch();
        pageHeading.Font = OwnedFont(22, FontStyle.Bold); pageHeading.ForeColor = UiTheme.Ink;
        pageDescription.Font = OwnedFont(9);
        toolbar.Controls.Add(searchShell); toolbar.Controls.Add(pageHeading); toolbar.Controls.Add(pageDescription);
        addMediaButton = new UiButton { Text = "导入", Glyph = UiTheme.Add, AccessibleName = "打开文件或添加媒体目录", Style = UiButtonStyle.Primary, Font = OwnedFont(9.5f), Width = 88, Height = 40 };
        addMediaButton.Click += (_, _) => { if (page == "在线音乐") SubmitOnlineSearch(); else ShowAddMediaMenu(); }; toolbar.Controls.Add(addMediaButton);
        toolbar.Resize += (_, _) => LayoutHeader();
        status.ForeColor = UiTheme.Muted; status.Font = OwnedFont(8); status.Height = 20; status.Padding = new Padding(44, 0, 20, 0); status.Visible = false;
        status.TextChanged += (_, _) => { messageUntil = DateTime.Now.AddSeconds(8); status.Visible = !string.IsNullOrEmpty(status.Text); UiAccessibility.Announce(status, status.Text); };
        main.Controls.Add(content); main.Controls.Add(toolbar); main.Controls.Add(status);
        BuildNoticeBanner();
        BuildNowRail();
        Controls.Add(main); Controls.Add(nav); Controls.Add(nowRail); Controls.Add(playerBar);

        footerCover.Paint += (_, e) => { if (footerCover.Image == null) UiTheme.Glyph(e.Graphics, player?.Current?.Kind == "video" ? UiTheme.Video : UiTheme.Music, footerCover.ClientRectangle, UiTheme.Muted, 18); };
        footerCover.Click += (_, _) => Navigate("正在播放");
        now.AutoEllipsis = true; now.Height = 24; now.Text = "尚未播放"; now.Font = OwnedFont(10.5f);
        now.Cursor = Cursors.Hand; now.Click += (_, _) => Navigate("正在播放");
        footerSubtitle.Font = OwnedFont(8.5f); footerSubtitle.Text = "";
        clock.Font = OwnedFont(8.5f); clock.ForeColor = UiTheme.Muted;
        seek.BackColor = volume.BackColor = playerBar.BackColor; seek.AccessibleName = "播放进度"; volume.AccessibleName = "音量";
        transportPrevious = IconButton("上一首", UiTheme.Previous, () => Transport(() => player.Next(true)));
        transportPlay = IconButton("播放 / 暂停", UiTheme.Play, TogglePlayback, true);
        transportNext = IconButton("下一首", UiTheme.Next, () => Transport(() => player.Next()));
        queueShortcut = IconButton("播放队列", UiTheme.Queue, () => { if (immersiveVideo) Navigate("播放队列"); else ToggleQueueDrawer(); });
        shuffleButton = IconButton("随机播放", "\uE8B1", () => { store.State.Shuffle = !store.State.Shuffle; store.SaveState(); UpdatePlayerChrome(); });
        repeatButton = IconButton("循环模式", "\uE8EE", () => { store.State.Repeat = store.State.Repeat switch { "off" => "all", "all" => "one", _ => "off" }; player.ApplyRepeatPolicy(); store.SaveState(); UpdatePlayerChrome(); });
        volumeShortcut = IconButton("音量与输出设备", UiTheme.Volume, ShowVolumeMenu);
        transportMore = IconButton("更多播放选项", UiTheme.More, ShowMusicPlaybackMenu);
        lyricsShortcut = IconButton("正在播放与歌词", UiTheme.Music, () => Navigate("正在播放"));
        playerBar.Controls.AddRange([footerCover, now, footerSubtitle, transportPrevious, transportPlay, transportNext, seek, clock, volume, queueShortcut, volumeShortcut, shuffleButton, repeatButton, transportMore, lyricsShortcut]);
        playerBar.Resize += (_, _) => LayoutPlayerBar();
        volume.Value = store.State.Volume;
        volume.ValueChanged += (_, _) => Try(() => { store.State.Volume = volume.Value; player.SetEngineOption("volume", volume.Value); });
        Disposed += (_, _) => { tips.Dispose(); footerCover.Image?.Dispose(); };
        LayoutHeader(); LayoutSearch(); LayoutPlayerBar();
    }
    void LayoutSearch()
    {
        float s = dpiReady ? dpiFactor : 1;
        int clear = searchClear is { Visible: true } ? (int)(30 * s) : 0;
        var box = HeaderSearch;
        box.SetBounds((int)(42 * s), Math.Max(1, (searchShell.Height - box.PreferredHeight) / 2), Math.Max(30, searchShell.Width - (int)(56 * s) - clear), search.PreferredHeight);
        searchClear?.SetBounds(searchShell.Width - (int)(34 * s), (searchShell.Height - (int)(28 * s)) / 2, (int)(28 * s), (int)(28 * s));
    }
    void LayoutHeader()
    {
        if (addMediaButton == null) return;
        float s = dpiReady ? dpiFactor : 1;
        int P(float n) => (int)(n * s);
        int width = toolbar.ClientSize.Width;
        LayoutOnlineSearch(width, s);
        searchShell.SetBounds(Math.Max(P(186), width - searchShell.Width - P(132)), P(28), searchShell.Width, P(40));
        addMediaButton.SetBounds(width - P(120), P(28), P(88), P(40));
        pageHeading.SetBounds(P(32), P(20) + headingOffset, Math.Max(P(120), searchShell.Left - P(48)), P(41));
        pageDescription.SetBounds(P(33), P(65), Math.Max(P(120), searchShell.Left - P(48)), P(21));
        LayoutSearch();
    }
    void LayoutNavigation()
    {
        float scale = dpiReady ? dpiFactor : 1;
        int P(float n) => (int)(n * scale);
        for (int index = 0; index < navigationButtons.Count; index++)
        {
            int slot = Math.Clamp((nav.ClientSize.Height - P(170)) / 5, P(48), P(72));
            int top = index == navigationButtons.Count - 1 ? Math.Max(P(82) + 5 * slot, nav.ClientSize.Height - P(92)) : P(82) + index * slot;
            navigationButtons[index].SetBounds(P(21), top, P(64), Math.Min(P(66), slot));
        }
    }
    void LayoutChrome()
    {
        if (changingVideoPresentation) return;
        float s = dpiReady ? dpiFactor : 1;
        int P(float value) => (int)(value * s);
        bool compact = ClientSize.Width < P(1180);
        nav.Width = P(96);
        toolbar.Height = P(104);
        LayoutNavigation();
        playerBar.Floating = !immersiveVideo;
        if (!immersiveVideo) playerBar.Height = P(88);
        LayoutQueueDrawer();
        LayoutHeader(); LayoutPlayerBar();
    }
    void ShowAddMediaMenu()
    {
        var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
        menu.Items.Add("打开影音文件…", null, (_, _) => OpenFiles());
        menu.Items.Add("添加媒体目录…", null, (_, _) => AddRoot());
        menu.Items.Add("导入 M3U / M3U8…", null, (_, _) => ImportList());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("继续听", null, (_, _) => ResumeSession("music")); menu.Items.Add("继续看", null, (_, _) => ResumeSession("video", true));
        menu.Items.Add("最近播放与添加", null, (_, _) => Navigate("首页"));
        UiMenus.DisposeAfterClose(menu, this); menu.Show(addMediaButton, new Point(0, addMediaButton.Height));
    }
    void LayoutPlayerBar()
    {
        if (changingVideoPresentation || transportPlay == null) return;
        float s = dpiReady ? dpiFactor : 1; int w = playerBar.ClientSize.Width;
        int P(float value) => (int)(value * s);
        if (!immersiveVideo)
        {
            int middle = w / 2;
            footerCover.SetBounds(P(30), P(27), P(40), P(40));
            now.SetBounds(P(84), P(27), Math.Max(P(100), middle - P(200)), P(22));
            footerSubtitle.SetBounds(P(84), P(50), Math.Max(P(100), middle - P(200)), P(18));
            transportPlay.SetBounds(middle - P(20), P(27), P(40), P(40));
            transportPrevious.SetBounds(middle - P(68), P(30), P(34), P(34));
            transportNext.SetBounds(middle + P(34), P(30), P(34), P(34));
            seek.SetBounds(P(40), P(12), w - P(80), P(12));
            clock.SetBounds(w - P(290), P(35), P(102), P(22));
            lyricsShortcut.SetBounds(w - P(179), P(30), P(32), P(34));
            lyricsShortcut.Visible = true;
            volumeShortcut.SetBounds(w - P(138), P(30), P(32), P(34));
            queueShortcut.SetBounds(w - P(96), P(30), P(32), P(34));
            transportMore.SetBounds(w - P(54), P(30), P(32), P(34));
            volume.Visible = shuffleButton.Visible = repeatButton.Visible = false;
            transportMore.Visible = true;
            return;
        }
        // Video presentation has its own two-row layout (MainWindow.VideoPresentation.cs).
        LayoutVideoTransport();
    }
    void ShowVolumeMenu()
    {
        var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
        var slider = new TimelineSlider { Width = (int)(170 * DeviceDpi / 96f), Height = (int)(34 * DeviceDpi / 96f), BackColor = UiTheme.Surface, Minimum = 0, Maximum = 100, Value = volume.Value, AccessibleName = "音量" };
        var label = new ToolStripMenuItem($"音量 {volume.Value}%") { Enabled = false };
        slider.ValueChanged += (_, _) => { volume.Value = slider.Value; label.Text = $"音量 {slider.Value}%"; };
        menu.Items.Add(label); menu.Items.Add(new ToolStripControlHost(slider));
        menu.Items.Add("选择输出设备…", null, (_, _) => ChooseDevice());
        openPlaybackMenus++;
        UiMenus.DisposeAfterClose(menu, this);
        menu.Closed += (_, _) => { openPlaybackMenus--; videoInteraction = DateTime.UtcNow; store.SaveState(); };
        menu.Show(volumeShortcut, new Point(0, 0), ToolStripDropDownDirection.AboveLeft);
    }
    void ShowMusicPlaybackMenu()
    {
        var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
        menu.Items.Add(new ToolStripMenuItem("随机播放", null, (_, _) => { store.State.Shuffle = !store.State.Shuffle; store.SaveState(); UpdatePlayerChrome(); }) { Checked = store.State.Shuffle });
        var repeat = new ToolStripMenuItem("循环播放");
        foreach (var option in new[] { ("off", "关闭"), ("all", "列表循环"), ("one", "单曲循环") })
        {
            var value = option.Item1;
            repeat.DropDownItems.Add(new ToolStripMenuItem(option.Item2, null, (_, _) => Try(() => {
                store.State.Repeat = value; player.ApplyRepeatPolicy(); store.SaveState(); UpdatePlayerChrome();
            })) { Checked = store.State.Repeat == value });
        }
        menu.Items.Add(repeat);
        if (player.Current is { Kind: "music" } current)
        {
            if (current.StreamTrack is { } stream) AddOnlineActions(menu, stream);
            else menu.Items.Add("歌词搜索与校准…", null, (_, _) => ShowLyrics(current));
            menu.Items.Add("打开或关闭桌面歌词", null, (_, _) => ToggleDesktopLyrics());
            menu.Items.Add("迷你播放器", null, (_, _) => MiniWindow());
        }
        menu.Items.Add("查看播放队列", null, (_, _) => Navigate("播放队列"));
        menu.Items.Add("继续听", null, (_, _) => ResumeSession("music"));
        menu.Items.Add("继续看", null, (_, _) => ResumeSession("video", true));
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(transportMore, new Point(0, 0), ToolStripDropDownDirection.AboveLeft);
    }
    void UpdatePlayerChrome()
    {
        var media = player.Current;
        playerBar.Visible = media != null;
        now.Text = media?.Title ?? "尚未播放";
        footerSubtitle.Text = media == null ? "" : media.Artist.Length > 0 ? media.Artist : Path.GetExtension(media.Path).TrimStart('.').ToUpperInvariant();
        if (transportPlay != null)
        {
            string glyph = player.Paused ? UiTheme.Play : UiTheme.Pause;
            string? playingVideo = media?.Kind == "video" && glyph == UiTheme.Pause ? media.Id : null;
            if (libraryShelves.TryGetValue("video", out var videoShelf)) videoShelf.Shelf.SetPlayingVideo(playingVideo);
            SetListPlaying(glyph == UiTheme.Pause ? media?.Id : null);
            if (transportPlay.Glyph != glyph) { transportPlay.Glyph = glyph; transportPlay.Invalidate(); }
            shuffleButton.Selected = store.State.Shuffle; repeatButton.Selected = store.State.Repeat != "off";
            lyricsShortcut.Enabled = media?.Kind == "music";
            lyricsShortcut.Selected = page == "正在播放" && media?.Kind == "music";
            tips.SetToolTip(repeatButton, "循环：" + (store.State.Repeat == "one" ? "单曲" : store.State.Repeat == "all" ? "列表循环" : "关闭"));
        }
        if (media?.Id != footerMediaId)
        {
            footerMediaId = media?.Id; footerCover.Image?.Dispose(); footerCover.Image = null;
            if (media != null) LoadCover(media, footerCover);
            footerCover.Invalidate();
        }
        UpdateNowRail();
    }
    // One set of column names per page, used both when the table is created
    // and when it is re-themed. Video uses video terms; mixed pages name both.
    internal static string[] GridHeadings(string page) => page switch
    {
        "音乐库" => ["歌曲", "歌手", "专辑", "时长", "状态"],
        "视频库" => ["标题", "分类", "文件夹", "时长", "观看"],
        _ => ["标题", "歌手 / 分类", "专辑 / 文件夹", "时长", "状态"],
    };
    LibraryChromeEnvironment? appliedGridTheme;
    string? listPlayingId;
    void SetListPlaying(string? id)
    {
        if (listPlayingId == id) return;
        var previous = listPlayingId;
        listPlayingId = id;
        if (grid == null || !grid.Visible || grid.FirstDisplayedScrollingRowIndex < 0) return;
        int first = grid.FirstDisplayedScrollingRowIndex;
        int end = Math.Min(Math.Min(visible.Count, grid.RowCount), first + grid.DisplayedRowCount(true));
        for (int row = first; row < end; row++)
            if (visible[row].Id == id || visible[row].Id == previous) grid.InvalidateRow(row);
    }

    string RowStatus(Media m, bool? online)
    {
        if (m.CueTrackMissing) return "CUE 曲目已变更";
        if (!m.InLibrary) return "文件已缺失";
        if (online != true) return online == false ? "文件离线" : "检查中…";
        if (m.Kind == "video") return VideoStatusText(m, m.Id == listPlayingId);
        if (m.FormatNote.Contains("混合")) return "混合流（有损播放）";
        if (m.Cue.Length != 0) return "CUE · " + m.Track;
        return m.Id == listPlayingId ? "播放中" : "音乐";
    }

    internal static void FitLibraryColumns(DataGridView table)
    {
        // A minimum wider than the current fill column forces an HWND. Before
        // parenting, creation fails and Acrylic shows through the GDI cells.
        if (!table.IsHandleCreated || table.Columns.Count < 5) return;
        float scale = table.DeviceDpi / 96f;
        table.Columns[3].MinimumWidth = (int)(85 * scale);
        table.Columns[4].MinimumWidth = (int)(105 * scale);
        float width = table.ClientSize.Width / scale;
        table.Columns[2].Visible = width >= 720;
        table.Columns[1].Visible = width >= 520;
        table.Columns[4].Visible = width >= 360;
    }

    void ThemeGrid(DataGridView table, GridFileAvailability availability, bool initialize = true)
    {
        string[] headings = GridHeadings(page);
        var environment = CurrentLibraryChromeEnvironment();
        if (!initialize && appliedGridTheme == environment)
        {
            for (int i = 0; i < headings.Length; i++) if (table.Columns[i].HeaderText != headings[i]) table.Columns[i].HeaderText = headings[i];
            return;
        }
        appliedGridTheme = environment;
        table.BackgroundColor = UiTheme.Surface; table.GridColor = UiTheme.Surface;
        table.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; table.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing; table.ColumnHeadersHeight = (int)(42 * DeviceDpi / 96f);
        table.DefaultCellStyle.BackColor = UiTheme.Surface; table.AlternatingRowsDefaultCellStyle.BackColor = UiTheme.Surface;
        table.DefaultCellStyle.ForeColor = UiTheme.Ink; table.DefaultCellStyle.SelectionBackColor = UiTheme.AccentSoft; table.DefaultCellStyle.SelectionForeColor = UiTheme.Ink;
        table.DefaultCellStyle.Padding = new Padding((int)(12 * DeviceDpi / 96f), 0, 4, 0);
        table.ColumnHeadersDefaultCellStyle.BackColor = UiTheme.Surface; table.ColumnHeadersDefaultCellStyle.ForeColor = UiTheme.Muted;
        table.ColumnHeadersDefaultCellStyle.SelectionBackColor = UiTheme.Surface; table.ColumnHeadersDefaultCellStyle.SelectionForeColor = UiTheme.Muted;
        table.ColumnHeadersDefaultCellStyle.Padding = table.DefaultCellStyle.Padding;
        table.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        table.RowTemplate.Height = (int)(55 * DeviceDpi / 96f); table.AllowUserToResizeRows = false;
        table.Columns[0].FillWeight = 38; table.Columns[1].FillWeight = 20; table.Columns[2].FillWeight = 22; table.Columns[3].FillWeight = 9; table.Columns[4].FillWeight = 14;
        table.Columns[3].DefaultCellStyle.Alignment = table.Columns[3].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        if (initialize)
        {
            table.HandleCreated += (_, _) => FitLibraryColumns(table);
            table.SizeChanged += (_, _) => FitLibraryColumns(table);
            table.DpiChangedAfterParent += (_, _) => FitLibraryColumns(table);
        }
        FitLibraryColumns(table);

        for (int i = 0; i < headings.Length; i++) table.Columns[i].HeaderText = headings[i];
        if (initialize) table.RowPostPaint += (_, e) =>
        {
            if (e.RowIndex >= visible.Count || visible[e.RowIndex].Id != listPlayingId || UiTheme.HighContrast) return;
            float s = table.DeviceDpi / 96f;
            e.Graphics.FillRectangle(UiTheme.SharedBrush(UiTheme.Signal), e.RowBounds.Left + 2 * s, e.RowBounds.Top + 14 * s, 3 * s, e.RowBounds.Height - 28 * s);
        };
        if (initialize) table.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= visible.Count) return;
            var item = visible[e.RowIndex];
            bool playing = item.Id == listPlayingId;
            if (e.ColumnIndex == 4)
                e.CellStyle!.ForeColor = availability.Get(item, e.RowIndex) == false ? UiTheme.Warning : UiTheme.Muted;
            if (playing && e.ColumnIndex is 0 or 4 && !UiTheme.HighContrast)
                e.CellStyle!.ForeColor = e.CellStyle.SelectionForeColor = UiTheme.Signal;
        };
    }
}
