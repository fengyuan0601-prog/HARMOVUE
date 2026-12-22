// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMedia;

public sealed partial class MainWindow : Form
{
    readonly UiPerformance uiPerformance;
    readonly D3D11Warmup gpuWarmup = new();
    bool mainFirstPaintObserved;
    readonly UiRedrawBatch browseRedraw;
    DataGridView? libraryGrid;
    GlassCanvas? libraryTableHost;
    GridFileAvailability? libraryAvailability;
    static readonly FileProbePool coverReaders = new();
    readonly CancellationTokenSource coverLifetime = new();
    readonly Dictionary<PictureBox, CancellationTokenSource> coverRequests = [];
    readonly ArtworkCache artwork;
    readonly HashSet<Font> ownedFonts = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<(string Family, float Size, FontStyle Style), Font> sharedFonts = [];
    // Per-monitor V2: WinForms scales an explicit font by the window DPI over the
    // system DPI when the control's window is created (and again on every DPI
    // change). Fonts for controls without a window are therefore logical sizes;
    // only paint-time fonts and fonts given to existing windows apply FontScale.
    Font OwnedFont(float size, FontStyle style = FontStyle.Regular) => OwnedFontExact(size, style);
    Font BaseFont => OwnedFontExact(10.5f, FontStyle.Regular);
    Font FontFor(Control target, Font logical) => target.IsHandleCreated
        ? OwnedFontExact((float)Math.Round(logical.Size * target.DeviceDpi / systemDpi, 2), logical.Style)
        : logical;
    Font OwnedFontExact(float size, FontStyle style)
    {
        var key = (Font.FontFamily.Name, size, style);
        if (sharedFonts.TryGetValue(key, out var existing)) return existing;
        var font = new Font(Font.FontFamily, size, style);
        sharedFonts.Add(key, font); ownedFonts.Add(font); return font;
    }
    readonly Store store; readonly Playback player = null!; SystemIntegration? integration; CancellationTokenSource thumbs = new(); readonly HashSet<Control> dpiScaled = []; bool dpiReady; float dpiFactor = 1; readonly Panel content = new GlassCanvas() { Dock = DockStyle.Fill, Padding = new Padding(32, 0, 32, 24) };
    readonly Panel video = new() { BackColor = Color.Black, Dock = DockStyle.Fill }; readonly Panel stage = new() { Dock = DockStyle.Top, Height = 280 };
    string lastError="";DateTime messageUntil;int scanTicks;
    // A large scan must not enqueue one UI callback per media file.
    sealed class ScanStatusProgress : IProgress<string>
    {
        string? latest;
        public void Report(string value) => Volatile.Write(ref latest, value);
        public string? Take() => Interlocked.Exchange(ref latest, null);
    }
    readonly ScanStatusProgress scanProgress = new();
    CancellationTokenSource? openingFiles;
    int scanGeneration;
    bool restoringLibrary;
    bool finalClosePosted, finalCloseReady, waitedForBackgroundWork;
    Task? scanCompletion, restoreWork;
    readonly Label status = new GlassLabel() { Dock = DockStyle.Bottom, Height = 26, ForeColor = Color.Silver };
    readonly Label now = new GlassLabel() { AutoSize = false, Width = 280, Height = 54, Text = "尚未播放" };
    readonly Label clock = new GlassLabel() { Width = 140, Text = "00:00 / 00:00", TextAlign = ContentAlignment.MiddleCenter };
    readonly TimelineSlider seek = new() { Minimum = 0, Maximum = 10000, Width = 260 };
    readonly TimelineSlider volume = new() { Minimum = 0, Maximum = 100, Width = 110 };
    bool compactChrome;
    readonly TextBox search = new GlassTextBox() { Width = 300, PlaceholderText = "搜索" };
    readonly System.Windows.Forms.Timer searchTimer = new() { Interval = 65 };
    readonly MediaSearch mediaSearch = new();
    SearchDocument[] searchDocuments = [];
    HashSet<string> searchMatches = [];
    string indexedQuery = "";
    bool searchPending;
    int searchRevision, searchStoreRevision = -1, searchDocumentsRevision = -1;
    NavEntry? searchReturn;
    CancellationTokenSource searchCancel = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 200 }; readonly Panel nav = new GlassCanvas() { Dock = DockStyle.Left, Width = 76 };
    readonly Panel main = new GlassCanvas() { Dock = DockStyle.Fill }; readonly Panel toolbar = new GlassCanvas() { Dock = DockStyle.Top, Height = 96 };
    string page = "首页"; List<Media> visible = []; DataGridView? grid; Panel? cards; bool dragging; bool full; FormBorderStyle priorBorder; FormWindowState priorWindowState; Rectangle priorBounds; CancellationTokenSource? scan; bool shuttingDown; string group = "全部";
    public MainWindow(string data, string[] args) : this(data, args, null) { }
    internal MainWindow(string data, string[] args, Store? preparedStore, bool deferPlayback = false, NativeWarmup? nativeWarmup = null, bool? startupVideoIntent = null)
    {
        uiPerformance = new UiPerformance(data);
        browseRedraw = new UiRedrawBatch(content);
        Disposed += (_, _) => gpuWarmup.Dispose();
        bool resourcesDisposed = false;
        Disposed += (_, _) => { if (resourcesDisposed) return; resourcesDisposed = true; queueMotion?.Dispose(); headingMotion?.Dispose(); coverLifetime.Cancel(); coverLifetime.Dispose(); browseRedraw.Dispose(); uiPerformance.Dispose(); libraryTableHost?.Dispose(); libraryGrid?.Dispose(); DisposeLibraryNavigationCache(); };
        using var startupMeasurement = UiPerformance.Measure("window_constructor");
        Diagnostics.TraceUi(data, "constructor");
        AutoScaleMode = AutoScaleMode.None;
        Text = "HARMOVUE"; Icon = Brand.AppIcon(); ShowIcon = false;
        Size = new Size(1280, 860);
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = UiTheme.Background;
        ForeColor = UiTheme.Ink;
        Font = new Font("Microsoft YaHei UI", 10.5f);
        var applicationFont = Font;
        Disposed += (_, _) => { foreach (var font in ownedFonts) font.Dispose(); ownedFonts.Clear(); applicationFont.Dispose(); };
        KeyPreview = true;
        AllowDrop = true;
        using (UiPerformance.Measure("window_store_construct_call")) store = preparedStore ?? new Store(data);
        artwork = new ArtworkCache(Path.Combine(store.DirectoryPath, "cache"), store.State.ArtworkEnabled);
        artwork.Available += OnArtworkAvailable;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += ArtworkNetworkChanged;
        Disposed += (_, _) =>
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= ArtworkNetworkChanged;
            artwork.Dispose();
        };
        Diagnostics.TraceUi(data, "store ready");
        bool previousLight = UiTheme.IsLight;
        UiTheme.SetLight(store.State.Theme == "light");
        // Nothing is playing at startup: "正在播放"/"播放队列" would open on an
        // empty page, so start in the library of the last active session.
        page = store.State.Page switch
        {
            "首页" => "音乐库",
            "正在播放" or "播放队列" => store.State.Active == "video" ? "视频库" : "音乐库",
            var saved when IsBrowsePage(saved) => saved,
            _ => "音乐库"
        };
        BuildChrome();
        UiTheme.RefreshControlColors(this, previousLight);
        Diagnostics.TraceUi(data, "chrome ready");
        using (UiPerformance.Measure("window_video_attach")) stage.Controls.Add(video);
        nint handle;
        using (UiPerformance.Measure("window_video_handle")) handle = video.Handle;
        using (UiPerformance.Measure("window_playback_construct_call")) player = new Playback(store, handle, silent: false, pcm: null, deferEngine: deferPlayback, nativeWarmup: nativeWarmup);
        Diagnostics.TraceUi(data, deferPlayback ? "playback shell ready" : "playback ready");
        video.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && e.Clicks == 1) ToggleVideoControls(); };
        Deactivate += (_, _) => ResetVideoCoverFeedback();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) ResetVideoCoverFeedback(); };
        video.DoubleClick += (_, _) => { if (immersiveVideo) ToggleVideoFullscreen(); };
        video.MouseMove += (_, _) => { if (immersiveVideo && videoControlsVisible) videoInteraction = DateTime.UtcNow; };
        Shown += (_, _) => { if (WindowState == FormWindowState.Normal && !placementRestored) { var area = Screen.FromControl(this).WorkingArea; Location = new Point(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2)); } SyncVideoPresentation(); };
        Shown += (_, _) => BeginInvoke((Action)(() => RequestVideoFileCheck(force: true)));
        Shown += async (_, _) => { await Task.Delay(TimeSpan.FromSeconds(12)); CheckForUpdate(); };
        Shown += (_, _) => ShowQuarantineNotice();
        string? lastChangedId = null;
        player.Changed += () => {
            now.Text = player.Current == null ? "尚未播放" : player.Current.Title + "\n" + player.Current.Artist;
            if (player.Current == null) { clock.Text = "00:00 / 00:00"; seek.Value = 0; }
            if (player.Current?.Id != lastChangedId) { lastChangedId = player.Current?.Id; if (player.Current != null && DateTime.Now - playbackNoticeAt > TimeSpan.FromSeconds(6)) DismissNotice(PlaybackNotice); }
            UpdatePlayerChrome(); RefreshQueue();
            if (page == "正在播放" && lastNowId != player.Current?.Id)
            {
                if (player.Current is { Kind: "music" } music && musicAtmosphere is { IsDisposed: false }
                    && updateImmersiveTrack is { } refreshTrack) refreshTrack(music);
                else Render();
            }
            SyncVideoPresentation();
        };
        player.Failed += s => { ReportPlaybackFailure(s); if (immersiveVideo) { SetVideoControls(true); if (videoOverlayTitle != null) videoOverlayTitle.Text = "无法播放 · " + s; } };
        void ObserveMainFirstPaint(object? sender, PaintEventArgs e)
        {
            Paint -= ObserveMainFirstPaint;
            mainFirstPaintObserved = true;
        }
        void StartBackgroundServices(object? sender, PaintEventArgs e)
        {
            Paint -= StartBackgroundServices;
            BeginInvoke((Action)(async () =>
            {
                if (shuttingDown || IsDisposed) return;
                // The shared entry prepares video as well as audio. Explicit audio
                // arguments skip GPU work; the ordinary library entry warms once
                // while the independent native helper is still loading the image.
                if (startupVideoIntent != false) RequestGpuWarmup();
                if (deferPlayback)
                {
                    try
                    {
                        Diagnostics.TraceUi(data, "mpv warmup begin");
                        await player.PrepareEngineAsync();
                        if (shuttingDown || IsDisposed) return;
                        Diagnostics.TraceUi(data, "mpv warmup end");
                    }
                    catch (Exception error)
                    {
                        if (shuttingDown || IsDisposed) return;
                        Try(() => Diagnostics.Log(data, error));
                        status.Text = "播放内核暂未就绪。可继续浏览，播放时会重试。";
                    }
                }
                // A play request can be waiting on the same engine task.
                // Let it submit before optional WinRT/device discovery work.
                await Task.Yield();
                if (shuttingDown || IsDisposed) return;
                Diagnostics.TraceUi(data, "system integration begin");
                Try(() => { integration = new SystemIntegration(this, player, store.DirectoryPath); HookIntegration(integration); });
                Diagnostics.TraceUi(data, "system integration end");
            }));
        }
        Paint += ObserveMainFirstPaint;
        if (deferPlayback) Paint += StartBackgroundServices;
        else Shown += (_, _) => Try(() => { integration = new SystemIntegration(this, player, store.DirectoryPath); HookIntegration(integration); });
        search.TextChanged += (_, _) =>
        {
            searchTimer.Stop();
            if (searchPending && search.Text.Trim() != indexedQuery) ResetSearch();
            searchTimer.Start();
        };
        FormClosed += (_, _) => { searchCancel.Cancel(); searchCancel.Dispose(); };
        FormClosed += (_, _) => { openingFiles?.Cancel(); openingFiles?.Dispose(); openingFiles = null; };
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); RenderSearchEdit(); };
        seek.MouseDown += (_, _) => dragging = true;
        seek.ValueCommitted += (_, _) => { dragging = false; SeekPlayback(seek.Value / 10000.0 * player.CurrentDuration); };
        DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        DragDrop += async (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) await OpenDroppedPaths(paths); };
        FormClosing += async (_, e) =>
        {
            if (finalCloseReady) return;
            if (finalClosePosted) { e.Cancel = true; return; }
            if (!shuttingDown && !exitRequested && e.CloseReason == CloseReason.UserClosing && store.State.CloseToTray)
            { e.Cancel = true; Hide(); tray.Visible = true; return; }
            // Windows is signing out or shutting down: tear down synchronously
            // and let the session end. Deferring here would veto the shutdown.
            bool sessionEnding = e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing;
            void Step(Action action) { try { action(); } catch (Exception error) { try { Diagnostics.Log(store.DirectoryPath, error); } catch { } } }
            if (!shuttingDown)
            {
                Step(SavePlacement);
                Step(gpuWarmup.Dispose);
                Step(() => nativeWarmup?.Dispose());
                shuttingDown = true;
                Step(CancelOnlineWork);
                Step(artwork.Dispose); Step(CancelPendingPlayback); Step(() => openingFiles?.Cancel()); Step(watcher.Dispose); Step(tray.Dispose); Step(() => CancelScans()); Step(CancelVideoFileCheck);
            }
            if (!sessionEnding && (scan != null || restoreWork != null || ActiveTransfers > 0) && !waitedForBackgroundWork)
            {
                e.Cancel = true; waitedForBackgroundWork = true;
                main.Enabled = nav.Enabled = playerBar.Enabled = false;
                messageUntil = DateTime.MaxValue;
                status.Text = restoreWork != null ? "正在完成资料恢复后退出…" : ActiveTransfers > 0 ? "正在取消下载…" : "正在等待当前磁盘读取结束…";
                status.Visible = true;
                // A restore is a local database copy and must finish. A scan was
                // cancelled; give a stalled network read a few seconds, no more.
                try
                {
                    if (ActiveTransfers > 0) await FinishOnlineWorkAsync();
                    if (restoreWork != null) await restoreWork;
                    if (scanCompletion != null) await Task.WhenAny(scanCompletion, Task.Delay(TimeSpan.FromSeconds(5)));
                }
                catch { }
                if (!IsDisposed) BeginInvoke(Close);
                return;
            }
            Step(CloseMusicExperience); Step(timer.Stop); Step(searchTimer.Stop); Step(searchTimer.Dispose); Step(thumbs.Cancel); Step(thumbs.Dispose);
            Step(Enrichment.ReleaseDecoders); Step(() => integration?.Dispose()); Step(player.Dispose); Step(stage.Dispose);
            Step(store.Dispose); // A failed final save is logged; it must not keep the window alive.
            if (sessionEnding) { Step(uiPerformance.Dispose); finalCloseReady = true; return; }
            // UIA disconnection makes outbound COM calls. Post this final step
            // outside the synchronous WM_CLOSE/SendMessage stack, after data
            // and playback have settled and before destroying native controls.
            e.Cancel = true; finalClosePosted = true;
            BeginInvoke((Action)(async () =>
            {
                try
                {
                    await UiAccessibility.PrepareExitAsync();
                    // Providers are now disconnected process-wide. Drop the
                    // virtual rows before HWND destruction, which otherwise asks
                    // UIA to disconnect every materialized cell again.
                    if (libraryGrid is { IsDisposed: false })
                        using (UiPerformance.Measure("shutdown_grid_clear")) libraryGrid.RowCount = 0;
                    if (queueGrid is { IsDisposed: false }) queueGrid.Rows.Clear();
                    uiPerformance.Dispose();
                }
                catch (Exception error) { try { Diagnostics.Log(store.DirectoryPath, error); } catch { } }
                finally { finalCloseReady = true; Close(); }
            }));
        };
        timer.Tick += (_, _) => Try(Tick);
        InitializeLibraryTools(); timer.Start();
        Render();
        Diagnostics.TraceUi(data, "initial render ready");
        dpiFactor = DeviceDpi / 96f;
        foreach (Control child in Controls)
        {
            child.Scale(new SizeF(dpiFactor, dpiFactor));
            MarkScaled(child);
        }
        var workArea = Screen.FromControl(this).WorkingArea;
        Size = new Size(Math.Min((int)(1280 * dpiFactor), workArea.Width - (int)(20 * dpiFactor)), Math.Min((int)(840 * dpiFactor), workArea.Height - (int)(12 * dpiFactor)));
        MinimumSize = WindowPlacement.Minimum(dpiFactor, workArea);
        // Acceptance-only initial geometry; requires an explicitly isolated data profile.
        string? testSize = args.FirstOrDefault(a => a.StartsWith("--test-window-size=", StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LOCALMEDIA_DATA")) && testSize != null)
        {
            var dimensions = testSize[19..].Split('x');
            if (dimensions.Length == 2 && int.TryParse(dimensions[0], out int width) && int.TryParse(dimensions[1], out int height) && width >= 900 && width <= 1600 && height >= 620 && height <= 1200)
                Size = new Size((int)(width * dpiFactor), (int)(height * dpiFactor));
        }
        else RestorePlacement();
        dpiReady = true;
        ApplyDpi(DeviceDpi); // Fonts follow the window's screen even when it differs from the system DPI.
        SizeChanged += (_, _) => ResponsiveChrome();
        ResponsiveChrome();
        layoutAlbumShelf?.Invoke();
        Diagnostics.TraceUi(data, "DPI ready");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LOCALMEDIA_DATA")) && args.Contains("--test-audit-window"))
            Text = "HARMOVUE · " + ProductVersionLabel + " 流畅度审计";
        if (Diagnostics.UiTraceEnabled || args.Contains("--test-audit-window"))
            Shown += (_, _) => File.WriteAllText(Path.Combine(store.DirectoryPath, "layout.json"), JsonSerializer.Serialize(new { DeviceDpi, Width, Height, FontSize = Font.Size, Nav = nav.Width, NavFont = nav.Font.Size, Button = navigationButtons[0].Width, ButtonFont = navigationButtons[0].Font.Size, Screen = Screen.FromControl(this).WorkingArea.ToString(), AutoScaleDimensions, CurrentAutoScaleDimensions }));
        if (args.Any(a => !a.StartsWith("--", StringComparison.Ordinal)))
            Shown += (_, _) => OpenPaths(args);
    }
    void ResponsiveChrome()
    {
        StopQueueMotion();
        bool compact = ClientSize.Width < 1180 * dpiFactor;
        bool modeChanged = compact != compactChrome; compactChrome = compact;
        LayoutChrome(); LayoutVideoOverlay();
        if (modeChanged && dpiReady && !full && !immersiveVideo && !changingVideoPresentation && page == "正在播放") Render();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForSystem();
    static readonly float systemDpi = Math.Max(96u, GetDpiForSystem());

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e); // Applies Windows' suggested bounds for the new screen.
        if (dpiReady && e.DeviceDpiNew != e.DeviceDpiOld) ApplyDpi(e.DeviceDpiNew);
    }

    // The shell is laid out from dpiFactor; paint-time fonts are point sizes that
    // GDI converts at the system DPI, so they follow FontScale. Moving to a screen
    // with another scale rescales both, then rebuilds the page so cached layout is
    // recomputed.
    void ApplyDpi(int dpi)
    {
        float next = dpi / 96f, layoutRatio = next / dpiFactor;
        float nextFontScale = dpi / systemDpi, fontRatio = nextFontScale / UiTheme.FontScale;
        bool layout = Math.Abs(layoutRatio - 1) > .001f, fonts = Math.Abs(fontRatio - 1) > .001f;
        if (!layout && !fonts) return;
        SuspendLayout();
        try
        {
            var detached = new List<Control>();
            if (!Contains(stage)) detached.Add(stage);
            if (fonts)
            {
                // Per-monitor V2: WinForms rescales every explicit control font itself: child
                // windows on WM_DPICHANGED_BEFOREPARENT, reparented ones when they rejoin and
                // controls without a window when it is created. Only paint-time fonts and
                // fonts handed to existing windows follow FontScale (see OwnedFont).
                UiTheme.FontScale = nextFontScale;
                sharedFonts.Clear(); // Fonts in use stay owned and are disposed with the window.
                if (IsHandleCreated) Font = OwnedFontExact(10.5f * nextFontScale, FontStyle.Regular);
            }
            if (layout)
            {
                dpiFactor = next;
                foreach (Control child in Controls.Cast<Control>().Concat(detached)) child.Scale(new SizeF(layoutRatio, layoutRatio));
                MinimumSize = WindowPlacement.Minimum(dpiFactor, Screen.FromControl(this).WorkingArea);
            }
        }
        finally { ResumeLayout(); }
        railQueueDirty = true;
        Render(); ResponsiveChrome(); layoutAlbumShelf?.Invoke(); Invalidate(true);
    }

    void MarkScaled(Control c)
    {
        dpiScaled.Add(c);
        foreach (Control child in c.Controls)
            MarkScaled(child);
    }
    void Release(Control c, bool dispose = true)
    {
        // Keep the one virtual table/its HWND between browse pages. Destroying
        // it per navigation also disconnects every materialized UIA cell.
        if (ReferenceEquals(c, onlineHost)) { c.Visible = false; return; }
        if (ReferenceEquals(c, queuePageHost)) return;
        if (ReferenceEquals(c, settingsTabs)) { if (page != "设置") { c.Visible = false; settingsThemeChoices.Clear(); } return; }
        if (ReferenceEquals(c, homeTabs)) { if (page != "首页") c.Visible = false; return; }
        if (ReferenceEquals(c, libraryTableHost)) { if (c.Parent != content) { c.Parent?.Controls.Remove(c); content.Controls.Add(c); } return; }
        if (RetainLibraryShelf(c))
        {
            if (c.Parent != content) { c.Visible = false; content.Controls.Add(c); }
            return;
        }
        if (RetainFolderTree(c))
        {
            if (c.Parent != content) { c.Visible = false; c.Parent?.Controls.Remove(c); content.Controls.Add(c); }
            return;
        }
        if (RetainLibraryChrome(c)) return;
        dpiScaled.Remove(c);
        foreach (Control child in c.Controls.Cast<Control>().ToArray())
            Release(child, dispose: false);
        if (c is PictureBox p)
            p.Image?.Dispose();
        if (c.ContextMenuStrip is { } menu)
        {
            c.ContextMenuStrip = null;
            UiMenus.DisposeDeferred(menu, this);
        }
        // Control.Dispose tears down its children as a tree. Calling Dispose
        // per child first would recalculate parent layout on every removal.
        if (dispose) c.Dispose();
        // Shared immutable fonts live until the window closes. DPI scaling can
        // replace a control's font; per-page ownership lost those originals.
    }
    static Color C(int r, int g, int b) => Color.FromArgb(r, g, b);
    Button Button(string text, Action action, int width = 115, int height = 34)
    {
        var b = new UiButton { Text = text, AccessibleName = text, Width = width, Height = height, BackColor = UiTheme.Elevated, ForeColor = ForeColor, Margin = new Padding(0, 0, 8, 8), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => Try(action);
        return b;
    }
    void Try(Action a)
    {
        try
        {
            a();
        }
        catch (Exception e) { ReportError(e); }
    }
    void Title(string title, string sub)
    {
        string previousTitle = pageHeading.Text;
        pageHeading.Text = title switch { "音乐库" => "音乐", "视频库" => "视频", "正在播放" => player?.Current?.Kind == "video" ? "正在观看" : player?.Current == null ? "正在播放" : "正在聆听", _ => title };
        bool libraryTitle = title is "音乐库" or "视频库";
        pageDescription.Visible = libraryTitle || title is "搜索结果" or "在线音乐";
        if (libraryTitle)
        {
            bool music = title == "音乐库";
            int count = LibrarySnapshot().Count(media => media.Kind == (music ? "music" : "video"));
            pageDescription.Visible = count > 0;
            pageDescription.Text = count > 0 ? count.ToString("N0") + (music ? " 首歌曲" : " 部视频") : "";
        }
        else if (title != "搜索结果") pageDescription.Text = sub;
        LayoutHeader();
        if (pageHeading.Text != previousTitle && dpiReady) AnimateHeading();
    }
    static GlassFlowPanel CreateActionsSurface() => new()
    {
        Dock = DockStyle.Top, Height = 54, MinimumSize = new Size(0, 54), AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, AutoScroll = false, Margin = Padding.Empty,
        // Without a name a screen reader borrows the text of an unrelated label.
        AccessibleName = "页面操作"
    };

    GlassFlowPanel? homeTabs, settingsTabs;
    UiButton TabButton(string label, Action select)
    {
        var tab = (UiButton)Button(label, select, label.Length > 2 ? 98 : 78, 40);
        tab.Font = OwnedFont(10);
        tab.Style = UiButtonStyle.Tab;
        tab.ForeColor = UiTheme.Muted;
        tab.Margin = new Padding(0, 0, 6, 4);
        return tab;
    }

    void PageTabs(ref GlassFlowPanel? cached, string title, string[] labels, string selected, Action<string> select)
    {
        if (cached == null)
        {
            cached = CreateActionsSurface();
            cached.AccessibleName = title;
            cached.Font = BaseFont;
            foreach (string label in labels) cached.Controls.Add(TabButton(label, () => select(label)));
            if (dpiReady) { cached.Scale(new SizeF(dpiFactor, dpiFactor)); MarkScaled(cached); }
            content.Controls.Add(cached);
        }
        foreach (UiButton tab in cached.Controls) tab.Selected = tab.Text == selected;
        cached.Visible = true;
        cached.BringToFront();
    }

    FlowLayoutPanel Actions()
    {
        var actions = CreateActionsSurface();
        content.Controls.Add(actions); actions.BringToFront(); return actions;
    }
    void Render()
    {
        if (page != "首页" || string.IsNullOrWhiteSpace(search.Text)) ResetSearch();
        bool detailHadFocus = videoDetails?.ContainsFocus == true;
        RememberVideoBrowse();
        RemoveVideoDetails();
        StopQueueMotion();
        using var measurement = UiPerformance.Measure("render_sync", page);
        long renderStarted = UiPerformance.Timestamp;
        if (immersiveVideo && page != "正在播放") ExitVideoPresentation();
        if (immersiveVideo && player.Current?.Kind == "video" && page == "正在播放") { if (videoOverlayTitle != null) videoOverlayTitle.Text = player.Current.Title; return; }
        int redrawToken = browseRedraw.Begin();
        try
        {
        foreach (var item in navigationButtons)
        {
            string route = item.AccessibleName ?? item.Text;
            item.Selected = route == page || page is "正在播放" or "播放队列" && route == (player.IsStreaming ? "在线音乐" : player.Current?.Kind == "video" ? "视频库" : "音乐库");
        }
        thumbs.Cancel();
        thumbs.Dispose();
        thumbs = new();
        store.State.Page = page;
        content.SuspendLayout();
        try
        {
        using (UiPerformance.Measure("render_release", page))
        {
        settingsScrollY = page == "设置" && settingsPanel is { IsDisposed: false, Parent: not null } settingsHost ? -settingsHost.AutoScrollPosition.Y : 0;
        InvalidateLibraryChromeEnvironment();
        if (stage.Parent != null)
            stage.Parent.Controls.Remove(stage);
        if (queuePageHost is { IsDisposed: false }) queuePageHost.Visible = false;
        foreach (Control c in content.Controls.Cast<Control>().ToArray())
            Release(c);
        if (libraryTableHost is { IsDisposed: false } retainedTable && !WantsLibraryTable()) retainedTable.Visible = false;
        HideLibraryShelves();
        HideLibraryChrome();
        grid = null;
        cards = null;
        layoutAlbumShelf = null;
        }
        using (UiPerformance.Measure("render_build", page))
        {
        Title(page == "首页" && search.Text.Trim().Length > 0 ? "搜索结果" : page, page == "首页" && search.Text.Trim().Length > 0 ? "跨音乐与视频 · " + search.Text.Trim() : page switch
        {
            "首页" => "你的音乐与影像，在同一个地方。",
            "音乐库" => "歌曲 · 专辑 · 歌手 · 文件夹",
            "视频库" => "本地影像 · 观看进度 · 分类与集合",
            "设置" => "原媒体只读 · 歌词按需联网",
            _ => "浏览页面不会中断播放"
        });
        if (page == "在线音乐")
            BuildOnlinePage();
        else if (page == "设置")
            Settings();
        else if (page == "正在播放")
            NowPlaying();
        else if (page == "播放队列")
        {
            BuildQueuePage();
        }
        else if (page == "歌单与集合")
            BuildCollectionsPage();
        else
            Library();
        }
        using (UiPerformance.Measure("render_scale", page))
        {
        if (dpiReady)
            foreach (Control child in content.Controls)
                if (!dpiScaled.Contains(child) && child != stage)
                {
                    child.Scale(new SizeF(dpiFactor, dpiFactor));
                    MarkScaled(child);
                }
        }
        }
        finally { using (UiPerformance.Measure("render_resume_layout", page)) content.ResumeLayout(); }
        using (UiPerformance.Measure("render_chrome", page)) { UpdateNowRail(); LayoutChrome(); }
        using (UiPerformance.Measure("render_arrange", page)) layoutAlbumShelf?.Invoke();
        ApplyPendingAnchor();
        FinishVideoBrowse(detailHadFocus);
        SyncVideoPresentation();
        }
        finally
        {
            browseRedraw.CompleteAfterLayout(redrawToken);
            uiPerformance.RenderDispatch(this, renderStarted, page);
        }
    }
    bool WantsLibraryTable() => page switch
    {
        "音乐库" => group != "全部" || libraryMode is not ("专辑" or "歌手"),
        "视频库" => !useCards,
        "收藏" => true,
        "首页" => search.Text.Trim().Length > 0 || group != "全部",
        _ => false
    };
    IEnumerable<Media> Filter()
    {
        if (page is "音乐库" or "视频库" && group == "全部")
            return DefaultLibraryView(page == "音乐库" ? "music" : "video");
        string term = page == "首页" ? search.Text.Trim() : "";
        if (term.Length > 0) EnsureSearch(term);
        IEnumerable<Media> q = term.Length > 0 ? store.BrowsableMedia(searchMatches) : LibrarySnapshot();
        if (page == "音乐库")
            q = q.Where(m => m.Kind == "music");
        if (page == "视频库")
            q = q.Where(m => m.Kind == "video");
        if (page == "收藏")
            q = q.Where(m => m.Favorite);
        if (group == "继续观看")
            q = q.Where(m => m.Kind == "video" && m.Watch == "未看完");
        else if (group == "最近播放")
            q = q.Where(m => m.LastPlayed != null).OrderByDescending(m => m.LastPlayed);
        else if (group == "最近添加")
            q = q.OrderByDescending(m => m.Added);
        else if (group is "未看" or "未看完" or "已看")
            q = q.Where(m => m.Watch == group);
        else if (group.StartsWith("分类："))
            q = q.Where(m => m.Category == group[3..]);
        else if (group.StartsWith("目录：")) q = q.Where(m => m.Folder.Equals(group[3..], StringComparison.OrdinalIgnoreCase) || m.Folder.StartsWith(group[3..].TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        else if (group.StartsWith("文件夹："))
            q = q.Where(m => m.Folder == group[4..]);
        else if (group.StartsWith("专辑ID：")) q = q.Where(m => AlbumKey(m) == group[5..]);
        else if (group.StartsWith("专辑："))
            q = q.Where(m => m.Album == group[3..]);
        else if (group.StartsWith("歌手："))
            q = q.Where(m => m.Artist == group[3..]);
        return group is "最近播放" or "最近添加" ? q : page == "视频库" ? q.OrderBy(m => m.NaturalTitle) : q.OrderBy(m => m.NaturalAlbum).ThenBy(m => m.Disc).ThenBy(m => m.Track).ThenBy(m => m.NaturalTitle);
    }
    void ResetSearch()
    {
        if (indexedQuery.Length == 0) return;
        searchCancel.Cancel(); searchRevision++; indexedQuery = "";
        searchMatches = []; searchPending = false;
    }
    void EnsureSearch(string term)
    {
        if (shuttingDown) return;
        int libraryRevision = store.SearchRevision;
        if (indexedQuery == term && searchStoreRevision == libraryRevision) return;
        searchCancel.Cancel(); searchCancel.Dispose(); searchCancel = new();
        indexedQuery = term; searchStoreRevision = libraryRevision; searchMatches = []; searchPending = true;
        var cached = searchDocumentsRevision == libraryRevision ? searchDocuments : null;
        _ = CompleteSearch(cached, term, ++searchRevision, libraryRevision, searchCancel.Token);
    }
    void RenderSearchEdit()
    {
        if (search.Text.Trim().Length > 0)
        {
            if (page != "首页" || searchReturn == null) searchReturn = IsBrowsePage(page) ? CaptureLocation() : null;
            if (immersiveVideo) ExitVideoPresentation();
            navigationVersion++;
            page = "首页"; group = "全部";
            EnsureSearch(search.Text.Trim());
        }
        else
        {
            // Closing search returns to the page the user was browsing.
            // Avoid constructing and then immediately disposing the dashboard.
            if (page == "首页" && searchReturn is { } previous) { searchReturn = null; RestoreLocation(previous); return; }
            searchReturn = null;
        }
        Render();
        if (page == "首页") RequestVideoFileCheck();
    }
    async Task CompleteSearch(SearchDocument[]? cached, string term, int revision, int libraryRevision, CancellationToken cancel)
    {
        SearchDocument[] documents = cached ?? [];
        HashSet<string> matches;
        async Task<HashSet<string>> BuildAndFind()
        {
            // Build the snapshot and index without waiting for the UI to finish drawing the search page.
            if (cached == null)
                documents = await Task.Run(() => store.BrowsableMedia().Select(m =>
                {
                    cancel.ThrowIfCancellationRequested();
                    return SearchDocument.From(m);
                }).ToArray(), cancel).ConfigureAwait(false);
            return await mediaSearch.FindAsync(documents, term, cancel).ConfigureAwait(false);
        }

        var query = BuildAndFind();
        bool deferred = !query.IsCompleted;
        try { matches = await query; }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            Diagnostics.Log(store.DirectoryPath, error);
            matches = documents.Where(d => d.Text.Contains(term, StringComparison.OrdinalIgnoreCase)).Select(d => d.Id).ToHashSet();
        }
        if (cancel.IsCancellationRequested || shuttingDown || IsDisposed || revision != searchRevision
            || page != "首页" || search.Text.Trim() != term) return;
        if (libraryRevision != store.SearchRevision)
        {
            ResetSearch();
            if (IsHandleCreated) BeginInvoke(() => { if (!shuttingDown && !IsDisposed && page == "首页") Render(); });
            return;
        }
        searchDocuments = documents; searchDocumentsRevision = libraryRevision;
        searchMatches = matches; searchPending = false;
        if (deferred) Render();
    }
    void EmptyLibraryResult(string headingText)
    {
        var body = new GlassCanvas { Dock = DockStyle.Fill };
        var heading = Caption(headingText, 18);
        heading.TextAlign = ContentAlignment.MiddleCenter;
        body.Controls.Add(heading);
        void Arrange()
        {
            if (body.IsDisposed || dpiReady && !dpiScaled.Contains(body)) return;
            float scale = dpiReady ? dpiFactor : 1; int P(float value) => (int)(value * scale);
            int width = Math.Max(P(80), Math.Min(P(600), body.ClientSize.Width - P(24)));
            int left = Math.Max(0, (body.ClientSize.Width - width) / 2);
            int top = Math.Max(P(24), body.ClientSize.Height / 3 - P(20));
            heading.SetBounds(left, top, width, P(40));
        }
        body.SizeChanged += (_, _) => Arrange();
        content.Controls.Add(body); body.BringToFront();
        layoutAlbumShelf = Arrange;
    }
    void Library()
    {
        using (UiPerformance.Measure("library_filter", page)) { var filtered = Filter(); visible = filtered as List<Media> ?? filtered.ToList(); }
        if (page == "视频库")
        {
            BeginVideoBrowse();
            visible = videoSort switch
            {
                "最近添加" => visible.OrderByDescending(m => m.Added).ThenBy(m => m.NaturalTitle).ToList(),
                "时长" => visible.OrderByDescending(m => m.Duration).ThenBy(m => m.NaturalTitle).ToList(),
                _ => visible
            };
        }
        string mode = page == "音乐库" ? libraryMode : videoLibraryMode;
        // Every first-run library view uses the same introduction. A selected
        // filter or an empty result in an existing library is a different state.
        bool emptyLibrary = page is "音乐库" or "视频库"
            && !LibrarySnapshot().Any(media => media.Kind == (page == "音乐库" ? "music" : "video"));
        using (UiPerformance.Measure("library_actions", page))
        {
            if (page == "首页")
            {
                PageTabs(ref homeTabs, "结果分类", ["全部", "继续观看", "最近播放", "最近添加"], group,
                    label => { if (group != label) { group = label; Render(); } });
                if (search.Text.Trim().Length > 0)
                {
                    pageDescription.Text = searchPending ? "正在搜索…" : $"{visible.Count:N0} 项结果";
                }
            }
            else if (page is "音乐库" or "视频库") LibraryActions(mode, emptyLibrary);
            else if (visible.Count > 0)
                Actions().Controls.Add(Button("播放全部", () => { if (visible.Count > 0) Play(visible[0]); }, 110, 40));
        }
        if (emptyLibrary)
        {
            if (libraryTableHost != null) libraryTableHost.Visible = false;
            LibraryEmptyState();
            return;
        }
        if (page == "首页" && group == "全部" && search.Text.Trim().Length == 0) { HomeDashboard(); return; }
        if (visible.Count == 0)
        {
            if (libraryTableHost != null) libraryTableHost.Visible = false;
            var empty = search.Text.Trim().Length > 0
                ? searchPending ? "正在搜索…" : "暂无匹配内容"
                : page == "收藏" ? "暂无收藏"
                : group != "全部" ? "暂无匹配内容"
                : "暂无内容";
            EmptyLibraryResult(empty);
            return;
        }
        if (page == "音乐库" && group == "全部" && libraryMode is "专辑" or "歌手") { GroupedMusic(libraryMode); return; }
        if (page == "视频库" && useCards) { BuildVideoShelf(); if (mode == "文件夹") AddFolderTree(); return; }
        grid = libraryGrid;
        if (grid == null)
        {
        grid = new GlassDataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, BackgroundColor = BackColor, BorderStyle = BorderStyle.None, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false, VirtualMode = true };
        grid.RowTemplate.Height = (int)(38 * DeviceDpi / 96f);
        foreach (var text in GridHeadings(page))
            grid.Columns.Add(new GlassGridTextColumn { Name = text, HeaderText = text });
        var availability = new GridFileAvailability(grid);
        libraryGrid = grid; libraryAvailability = availability;
        ThemeGrid(grid, availability);

        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= visible.Count) return;
            var item = visible[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => (item.Favorite ? "♥  " : "") + item.Title,
                1 => item.Kind == "music" ? (item.Artist.Length > 0 ? item.Artist : "未知歌手") : item.Category,
                2 => item.Kind == "music" ? AlbumName(item) : Path.GetFileName(item.Folder),
                3 => DurationText(item.Duration),
                _ => RowStatus(item, availability.Get(item, e.RowIndex))
            };
        };
        grid.Scroll += (_, e) => { if (e.ScrollOrientation == ScrollOrientation.VerticalScroll && videoDetails != null) CloseVideoDetails(false); };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Play(visible[e.RowIndex]); };
        grid.CellMouseDown += (_, e) => { if (e.RowIndex >= 0 && e.Button == MouseButtons.Right) { grid.CurrentCell = grid.Rows[e.RowIndex].Cells[0]; var menu = Menu(visible[e.RowIndex]); UiMenus.DisposeAfterClose(menu, this); menu.Show(Cursor.Position); } };
        }
        else using (UiPerformance.Measure("grid_theme", page)) ThemeGrid(grid, libraryAvailability!, initialize: false);
        using (UiPerformance.Measure("grid_row_resize", page, Math.Abs(grid.RowCount - visible.Count)))
        {
            // WinForms shrinks a nonzero RowCount by repeatedly RemoveAt.
            // A large music list -> a short video/search result otherwise
            // sends thousands of row/layout/UIA updates on the UI thread.
            // Clear has a native bulk path and retains this grid's HWND.
            if (grid.RowCount > 0 && grid.RowCount != visible.Count)
            {
                int selectedRow = grid.CurrentCell?.RowIndex ?? 0;
                int selectedColumn = grid.CurrentCell?.ColumnIndex ?? 0;
                grid.CurrentCell = null;
                grid.Rows.Clear();
                grid.RowCount = visible.Count;
                if (visible.Count > 0) grid.CurrentCell = grid.Rows[Math.Min(selectedRow, visible.Count - 1)].Cells[selectedColumn];
            }
            else grid.RowCount = visible.Count;
        }
        // Keep the native virtualized rows, but do not turn unused space under
        // a short album into an opaque slab across the entire glass page.
        var rows = grid;
        var tableHost = libraryTableHost;
        if (tableHost == null)
        {
            tableHost = libraryTableHost = new GlassCanvas { Dock = DockStyle.Fill };
            rows.Dock = DockStyle.Top;
            tableHost.Controls.Add(rows);
            tableHost.SizeChanged += (_, _) => ArrangeRows();
        }
        using (UiPerformance.Measure("grid_attach", page))
        {
            if (tableHost.Parent != content) content.Controls.Add(tableHost);
            tableHost.Visible = true;
            tableHost.BringToFront();
        }
        // The virtual grid and its HWND are reused across pages. RowCount can
        // stay unchanged even though every CellValueNeeded result and header
        // changed, so explicitly repaint the grid after attaching it again.
        rows.Invalidate(true);
        void ArrangeRows()
        {
            if (tableHost.IsDisposed || rows.IsDisposed || dpiReady && !dpiScaled.Contains(tableHost)) return;
            long desired = rows.ColumnHeadersHeight + (long)rows.RowTemplate.Height * rows.RowCount + 2;
            rows.Height = (int)Math.Min(Math.Max(1, tableHost.ClientSize.Height), desired);
        }
        layoutAlbumShelf = ArrangeRows;
        if (page is "音乐库" or "视频库" && mode == "文件夹") AddFolderTree();
    }
    bool useCards = true;
    int playbackRequest;
    static readonly FileProbePool playbackProbes = new();
    CancellationTokenSource? playbackPreparation;
    void CancelPendingPlayback() { playbackRequest++; playbackPreparation?.Cancel(); }
    void RequestGpuWarmup()
    {
        if (mainFirstPaintObserved && Visible && !Disposing && !shuttingDown && !IsDisposed && player.Current?.Kind != "video") gpuWarmup.Request();
    }
    Task<bool> PrepareAndPlay(IReadOnlyList<Media?> source, int selectedIndex, bool resume, Func<string, bool>? fileExists = null) => PrepareAndPlayCore(source, selectedIndex, resume, fileExists, null);
    async Task<bool> PrepareAndPlayCore(IReadOnlyList<Media?> source, int selectedIndex, bool resume, Func<string, bool>? fileExists, Action<string>? start)
    {
        if (selectedIndex < 0 || selectedIndex >= source.Count || source[selectedIndex] is not { } selected)
            throw new FileNotFoundException("此项记录已失联，请重新添加对应文件。");
        if (HeldOffline(selected))
            throw new FileNotFoundException("这个文件位于已暂停的网络位置。请在 设置 › 媒体库 › 媒体目录 中启用后再播放。");
        if (selected.Kind == "video") RequestGpuWarmup();
        int request = ++playbackRequest;
        int navigationAtRequest = navigationVersion;
        var origin = page != "正在播放" && IsBrowsePage(page) ? CaptureLocation() : null;
        Diagnostics.TracePlayback("play requested", selected.Id, request);
        playbackPreparation?.Cancel();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        CancellationToken token = cancellation.Token;
        playbackPreparation = cancellation;
        bool Superseded() => request != playbackRequest || shuttingDown || restoringLibrary || IsDisposed;
        try
        {
            if (selected.CueTrackMissing)
                throw new FileNotFoundException("CUE 文件中已无此曲目，请检查 CUE 并重新扫描。", selected.Cue);
            var entries = source.ToArray();
            var selection = (selected.Path, selected.Cue, selected.Kind);
            var exists = fileExists ?? File.Exists;
            status.Text = "正在准备播放…"; messageUntil = DateTime.Now.AddSeconds(5);
            // Only the chosen occurrence must be available now. libmpv opens
            // the remaining files when reached, with its CUE load guard.
            string? format = await playbackProbes.RunAsync(selection.Path, () =>
            {
                bool online = exists(selection.Path)
                    && (selection.Cue.Length == 0 || !token.IsCancellationRequested && exists(selection.Cue));
                return online && !token.IsCancellationRequested ? WavPackInfo.Describe(selection.Path) : null;
            }, token, selection.Cue);
            if (Superseded()) return false;
            if (format == null || selection != (selected.Path, selected.Cue, selected.Kind))
                throw new FileNotFoundException("文件暂时离线或位置已变更。请检查后重新播放。", selection.Path);
            cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
            await player.PrepareEngineAsync().WaitAsync(token);
            if (Superseded()) return false;
            if (selected.CueTrackMissing || selection != (selected.Path, selected.Cue, selected.Kind))
                throw new FileNotFoundException("文件位置或 CUE 曲目已变更。请检查后重新播放。", selection.Path);
            if (start == null) player.PlayAtPrepared(entries, selectedIndex, resume, format); else start(format);
            if (Superseded()) return false;
            if (status.Text == "正在准备播放…") messageUntil = DateTime.MinValue;
            albumPreview = null;
            // Open the video only if the user stayed where they asked for it;
            // a slow probe must not pull them back from another page.
            if (selected.Kind == "video" && navigationVersion == navigationAtRequest && page != "正在播放")
            {
                if (origin != null) videoReturn = origin;
                navigationVersion++; page = "正在播放"; Render();
            }
            else if (selected.Kind == "video" && page == "正在播放") SyncVideoPresentation();
            return true;
        }
        catch (OperationCanceledException) when (!Superseded()) { throw new IOException("媒体盘响应超时，请检查连接后重试。"); }
        catch (Exception) when (Superseded()) { return false; }
        finally { if (ReferenceEquals(playbackPreparation, cancellation)) playbackPreparation = null; }
    }
    void Play(Media m, bool? resume = null)
    {
        if (m.Kind == "video" && page == "视频库") CloseVideoDetails(false);
        var source = visible.Count > 0 ? visible.Cast<Media?>().ToList() : [m];
        int index = source.IndexOf(m); if (index < 0) { source.Insert(0, m); index = 0; }
        _ = PlayWithFeedback(source, index, resume ?? (m.Kind == "music" && m.ResumeMusic));
    }
    async Task PlayWithFeedback(IReadOnlyList<Media?> entries, int index, bool resume)
    { try { await PrepareAndPlay(entries, index, resume); } catch (Exception e) { if (!shuttingDown && !IsDisposed) ReportPlaybackError(e); } }
    new ContextMenuStrip Menu(Media m)
    {
        var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
        void Item(string text, Action a) => menu.Items.Add(text, null, (_, _) => Try(a));
        if (m.StreamTrack is { } online)
        {
            AddOnlineActions(menu, online);
            return menu;
        }
        if (m.MusicOrigin is { } origin) AddMusicOrigin(menu, origin);
        Item("从头播放", () => Play(m, false));
        Item("继续播放", () => Play(m, true));
        void Enqueue(bool next) => Transport(() =>
        {
            player.Append(m, next);
            if (player.IsStreaming) ShowNotice(QueueNotice, "已加入本地播放队列。现在播放的是在线音乐，回到本地播放后生效。", NoticeLevel.Info, seconds: 6);
        }, requiresEngine: false);
        Item("下一首播放", () => Enqueue(true));
        Item("加入队列", () => Enqueue(false));
        Item(m.Favorite ? "取消收藏" : "收藏", () => { store.EditMedia(m, item => item.Favorite = !item.Favorite); if (page == "收藏" || grid == null) Render(); else { int row = visible.IndexOf(m); if (row >= 0) grid.InvalidateRow(row); } });
        if (m.Kind == "music")
        {
            Item("歌词…", () => ShowLyrics(m));
            var resume = new ToolStripMenuItem();
            void RefreshResume() { resume.Text = m.ResumeMusic ? "关闭此音频记忆进度" : "记忆此音频进度"; resume.Checked = m.ResumeMusic; }
            resume.Click += (_, _) => Try(() => { store.EditMedia(m, item => item.ResumeMusic = !item.ResumeMusic); RefreshResume(); });
            menu.Opening += (_, _) => RefreshResume();
            RefreshResume(); menu.Items.Add(resume);
        }
        foreach (var list in store.State.Lists.Where(l => l.Video == (m.Kind == "video")))
        {
            var l = list;
            Item("加入「" + l.Name + "」", () => AddToList(l, m));
        }
        if (m.Kind == "video")
        {
            foreach (var state in new[] { "未看", "未看完", "已看" })
            {
                string s = state;
                Item("标记：" + s, () => { store.SetWatchState(m, s); Render(); });
            }
            if (m.WatchManual) Item("恢复自动观看状态", () => { store.ResumeAutomaticWatchState(m); Render(); });
            Item(player.Current?.Id == m.Id ? "停止并重置此视频进度" : "重置此视频进度", () =>
            {
                if (!ConfirmDestructive("重置观看进度", $"把“{m.Title}”的观看进度和状态恢复为未看？" + (player.Current?.Id == m.Id ? "\n\n正在播放的这个视频会先停止。" : ""), "重置")) return;
                if (player.Current?.Id == m.Id) player.Clear(); store.ResetVideoProgress(m); Render();
            });
            Item("设置分类", () => { var c = Prompt("分类（电影、剧集、纪录片、课程、家庭视频、音乐视频或自定义）", m.Category); if (c != null) { store.EditMedia(m, item => item.Category = c); Render(); } });
        }
        Item("更换本地封面", () => { using var f = new OpenFileDialog { Filter = "图片|*.jpg;*.jpeg;*.png" }; if (f.ShowDialog() == DialogResult.OK) { using (var check = Image.FromFile(f.FileName)) { } ChangeCover(m, Path.GetFullPath(f.FileName)); } });
        if (m.CoverPath.Length > 0 || m.HeldCoverPath != null) Item("使用自动封面", () => ChangeCover(m, ""));
        if (ArtworkQuery.From(m) is { } artworkQuery && artwork.Credit(artworkQuery) is { } credit) Item("在线封面来源", () => ShowArtworkCredit(credit));
        Item("详情", () => { if (page == "视频库" && m.Kind == "video") { ShowVideoDetails(m); return; } ShowMediaDetails(m); });
        Item("重新定位文件…", () => { using var f = new OpenFileDialog { Title = "为“" + m.Title + "”选择新位置" }; if (f.ShowDialog() == DialogResult.OK) { var relinks = store.RelinkFile(m, f.FileName); if (relinks.Count > 0) player.ApplyVideoRelinks(relinks); RefreshCurrentPage(); if (m.Kind == "video") RequestVideoFileCheck(force: true); } });
        return menu;
    }
    string? lastNowId;
    void NowPlaying() => BuildNowPlaying();
    void ChooseTrack(string property)
    {
        bool sub = property == "sid";
        var entry = player.TrackEntry;
        if (entry == null) return;
        var options = new List<Choice> { new("auto", "自动选择") };
        if (sub) options.Add(new("no", "关闭字幕"));
        foreach (var track in player.Tracks(property)) options.Add(new(track.Id, track.Label));
        string? id = Choose(sub ? "选择字幕" : "选择音轨", options, player.Engine.Get(property));
        if (id != null && entry == player.TrackEntry) player.SelectTrack(property, id);
    }
    void Chapters()
    {
        string json = player.Engine.Get("chapter-list");
        using var doc = JsonDocument.Parse(json);
        var chapters = doc.RootElement.EnumerateArray().ToArray();
        var n=Choose("章节",chapters.Select((v,i)=>new Choice(i.ToString(),Time(v.GetProperty("time").GetDouble())+" · "+(v.TryGetProperty("title",out var title)?title.GetString():"章节 "+(i+1)))),player.Engine.Get("chapter"));
        if (int.TryParse(n, out int index) && index >= 0 && index < chapters.Length)
            player.Engine.Set("chapter", index);
    }
    sealed record Choice(string Id,string Label){public override string ToString()=>Label;}
    string? Choose(string title, IEnumerable<Choice> options, string selected) => ChooseSetting(title, options, selected);
    async void ChooseDevice()
    {
        try
        {
            await player.PrepareEngineAsync();
            if (shuttingDown || IsDisposed || restoringLibrary) return;
            using var json = JsonDocument.Parse(player.Engine.Get("audio-device-list"));
            var options = json.RootElement.EnumerateArray().Select(d => new Choice(d.GetProperty("name").GetString()!,
                d.GetProperty("name").GetString() == "auto" ? "跟随 Windows 默认输出设备" : d.GetProperty("description").GetString() ?? "音频设备"));
            var name = Choose("音频输出设备", options, store.State.Device);
            if (name == null) return;
            player.SelectOutputDevice(name);
            store.State.Device = name;
            store.SaveState();
            status.Text = "输出设备已选择，点击播放恢复。";
        }
        catch (Exception error)
        {
            if (!shuttingDown && !IsDisposed) ReportError(error, "无法切换输出设备：");
        }
    }
    void Screenshot()
    {
        using var f = new SaveFileDialog { Filter = "PNG|*.png", InitialDirectory = store.DirectoryPath, FileName = "HARMOVUE-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png" };
        if (f.ShowDialog() != DialogResult.OK)
            return;
        var mode = Choose("截图内容", [new Choice("subtitles", "画面和当前字幕"), new Choice("video", "仅画面（不含字幕）")], "subtitles");
        if (mode == null) return;
        player.Engine.Command("screenshot-to-file", f.FileName, mode);
        ShowNotice(QueueNotice, "截图已保存：" + Path.GetFileName(f.FileName), NoticeLevel.Info, "打开所在文件夹", () => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + f.FileName + "\""), 6);
    }
    void Fullscreen()
    {
        if (player.Current?.Kind == "video") { ToggleVideoFullscreen(); return; }
        if (!full) EnterShellFullscreen();
        else ExitShellFullscreen(render: true);
    }
    // Browse-window fullscreen. Video uses its own presentation state; the
    // two never stack (see EnterVideoPresentation).
    void EnterShellFullscreen()
    {
        if (full || immersiveVideo) return;
        full = true;
        priorBorder = FormBorderStyle;
        priorWindowState = WindowState;
        priorBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        FormBorderStyle = FormBorderStyle.None;
        WindowState = FormWindowState.Normal;
        Bounds = Screen.FromControl(this).Bounds;
        nav.Visible = false;
        toolbar.Visible = false;
        LayoutChrome();
    }
    void ExitShellFullscreen(bool render)
    {
        if (!full || immersiveVideo) return;
        full = false;
        FormBorderStyle = priorBorder;
        Bounds = priorBounds;
        WindowState = priorWindowState;
        nav.Visible = true;
        toolbar.Visible = true;
        if (render) Render();
        LayoutChrome();
    }
    void Settings() => BuildSettingsPage();
    void AddRoot()
    {
        using var f = new FolderBrowserDialog { Description = "选择需要管理的媒体目录（原文件只读）" };
        if (f.ShowDialog() == DialogResult.OK)
            _ = ScanRoot(f.SelectedPath);
    }
    async Task ScanRoot(string root, Root? existing = null, IReadOnlySet<string>? changed = null, bool automatic = false)
    {
        if (shuttingDown || restoringLibrary || applyingDirectoryRenames != null) return;
        if (scan != null)
        {
            status.Text = "正在扫描，完成或取消后再添加目录。";
            return;
        }
        // Only an explicit Add/Open may create an entry. Retries and watch
        // work retain the original object, including while a share wakes up.
        var entry = existing ?? store.State.Roots.FirstOrDefault(r => Scanner.SameFolder(r.Path, root));
        if (entry == null)
        {
            entry = new Root { Path = root };
            store.State.Roots.Add(entry);
        }
        int generation = scanGeneration;
        bool Current() => !shuttingDown && !restoringLibrary && generation == scanGeneration
            && store.State.Roots.Contains(entry) && !entry.Paused && Scanner.SameFolder(entry.Path, root);
        if (!Current()) return;
        scan = new();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scanCompletion = completion.Task;
        try
        {
            status.Text = "扫描中…";
            scanProgress.Take();
            using var availability = CancellationTokenSource.CreateLinkedTokenSource(scan.Token);
            availability.CancelAfter(TimeSpan.FromSeconds(8));
            bool online = await BackgroundPaths.DirectoryExistsAsync(root, availability.Token);
            if (!Current() || scan.IsCancellationRequested) throw new OperationCanceledException();
            if (!online) throw new DirectoryNotFoundException("媒体目录暂时离线。");
            var moves = new Progress<List<VideoRelink>>(changes =>
            {
                if (!shuttingDown && !restoringLibrary) player.ApplyVideoRelinks(changes);
            });
            await Scanner.Scan(store, root, scanProgress, scan.Token, moves, changed);
            if (!Current()) throw new OperationCanceledException();
            status.Text = "扫描完成";
            DismissNotice(ScanNotice);
        }
        catch (OperationCanceledException) { status.Text = "扫描已取消，已索引数据保留。重新扫描可继续。"; }
        catch (Exception e)
        {
            try { Diagnostics.Log(store.DirectoryPath, e); } catch { }
            if (!Current() || automatic && e is DirectoryNotFoundException) { status.Text = "媒体目录暂时不可用。"; return; }
            ShowNotice(ScanNotice, $"扫描“{(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : root)}”未完成：{UserMessage(e)}", NoticeLevel.Warning, "重新扫描", () => _ = ScanRoot(root, entry), 0);
        }
        finally
        {
            scan.Dispose(); scan = null;
            try
            {
                if (!shuttingDown && !restoringLibrary)
                {
                    if (existing == null) UpdateWatchers();
                    RefreshCurrentPage();
                    if (existing == null) RequestVideoFileCheck(force: true);
                }
            }
            finally { completion.TrySetResult(); }
        }
    }

    // One-time catch-up after an upgrade that changed how Matroska tags are
    // read (Scanner.MatroskaTagsVersion). Watched folders are otherwise only
    // rescanned when files change, so the refresh would never run. Folders
    // without mkv/webm records are just marked; an offline folder waits for
    // a later start without a warning.
    bool matroskaRefreshStarted;
    async Task RefreshMatroskaTags()
    {
        try
        {
            int generation = scanGeneration;
            foreach (var r in store.State.Roots.Where(r => !r.Paused && r.MatroskaTags < Scanner.MatroskaTagsVersion).ToArray())
            {
                if (shuttingDown || restoringLibrary || generation != scanGeneration || scan != null || applyingDirectoryRenames != null) break;
                if (r.Paused || !store.State.Roots.Contains(r)) continue;
                if (store.PendingMatroska(r.Path)) await ScanRoot(r.Path, r, automatic: true);
                else
                {
                    int old = r.MatroskaTags;
                    r.MatroskaTags = Scanner.MatroskaTagsVersion;
                    try { store.SaveState(); }
                    catch { r.MatroskaTags = old; throw; }
                }
            }
        }
        catch (Exception error) { try { Diagnostics.Log(store.DirectoryPath, error); } catch { } }
    }
    CancellationTokenSource? applyingDirectoryRenames;
    bool resumeInterruptedScan;
    // resume: another folder was paused, enabled or removed, so changes that
    // were being read still have to be read. A cancel by the user stays one.
    void CancelScans(bool resume = false) { resumeInterruptedScan = resume; scanGeneration++; scan?.Cancel(); applyingDirectoryRenames?.Cancel(); }
    async Task ScanAll(bool changedByWatcher = false, bool periodic = false)
    {
        if (scan != null || applyingDirectoryRenames != null || shuttingDown || restoringLibrary) return;
        int generation = scanGeneration;
        var changes = watcher.TakeChanges();
        // The periodic tick can coincide with a not-yet-due batch. Never
        // consume and discard those paths simply because the root is watched.
        bool scoped = (changedByWatcher || periodic) && !changes.NeedsFullCheck;
        try { await ScanChanges(changes, scoped, generation, changedByWatcher, periodic); }
        finally
        {
            if (generation != scanGeneration && !shuttingDown && !restoringLibrary)
                watcher.Requeue(changes with { NeedsFullCheck = changes.NeedsFullCheck || resumeInterruptedScan && !scoped }, resumeInterruptedScan);
        }
    }
    async Task ScanChanges(DirectoryChanges changes, bool scoped, int generation, bool changedByWatcher, bool periodic)
    {
        if (changes.NeedsFullCheck || !changedByWatcher && !periodic) Scanner.ForgetCueScans(store);
        else if (scoped && changes.Paths.Count != 0) Scanner.InvalidateCueScans(store, changes.Paths);
        if (changes.Renames.Length != 0)
        {
            using var renameRequest = new CancellationTokenSource();
            applyingDirectoryRenames = renameRequest;
            try
            {
                var roots = store.State.Roots.Where(root => !root.Paused).Select(root => root.Path).ToArray();
                if (player.Current is { } current && changes.Renames.Any(change => change.Before.Equals(current.Path, StringComparison.OrdinalIgnoreCase)))
                    player.SavePosition();
                var moves = await Task.Run(() => Store.VerifyMoves(changes.Renames, roots, renameRequest.Token), renameRequest.Token);
                if (shuttingDown || restoringLibrary || generation != scanGeneration) return;
                foreach (var part in moves.Chunk(Store.MoveBatch))
                {
                    player.ApplyVideoRelinks(store.ApplyMoves(part, renameRequest.Token));
                    await Task.Yield();
                    if (shuttingDown || restoringLibrary) return;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Diagnostics.Log(store.DirectoryPath, error); }
            finally { applyingDirectoryRenames = null; }
        }
        if (shuttingDown || restoringLibrary || generation != scanGeneration) return;
        if (!scoped || changes.HasFolders) RefreshArtwork();
        else if (changes.Paths.Count > 0) RefreshArtwork(changed: changes.Paths);
        RequestVideoFileCheck(force: true, changedPaths: scoped && changedByWatcher ? changes.Paths : null,
            filesOnly: !changes.HasFolders);
        foreach (var r in store.State.Roots.Where(r => !r.Paused).ToArray())
        {
            if (shuttingDown || restoringLibrary || generation != scanGeneration) break;
            if (r.Paused || !store.State.Roots.Contains(r)) continue;
            string prefix = Store.FolderPrefix(r.Path);
            bool filtered = scoped && (changedByWatcher || watcher.IsWatching(r.Path));
            if (filtered && !changes.Paths.Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
            await ScanRoot(r.Path, r, filtered ? changes.Paths : null, automatic: changedByWatcher || periodic);
        }
    }
    static Bitmap DisplayCover(Image source)
    {
        double ratio = Math.Min(1, 640d / Math.Max(source.Width, source.Height));
        var image = new Bitmap(Math.Max(1, (int)(source.Width * ratio)), Math.Max(1, (int)(source.Height * ratio)));
        using var graphics = Graphics.FromImage(image);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, 0, 0, image.Width, image.Height);
        return image;
    }
    Bitmap GeneratedMusicCover(string key, PictureBox box) => MusicPosters.Cover(key,
        ReferenceEquals(box, footerCover) || ReferenceEquals(box, musicMiniCover) ? Math.Clamp(box.Width, 80, 240) : 800);

    void LoadCover(Media m, PictureBox box, Action? completed = null)
    {
        using var measurement = UiPerformance.Measure("load_cover_schedule", m.Kind);
        if (shuttingDown || box.IsDisposed) return;
        if (m.StreamTrack is { } song)
        {
            if (coverRequests.TryGetValue(box, out var prior)) prior.Cancel();
            shownCovers.Remove(box);
            box.Image?.Dispose();
            box.Image = onlineCovers.Get(song) is { } cover ? new Bitmap(cover) : GeneratedMusicCover(song.Key, box);
            completed?.Invoke();
            return;
        }
        // Snapshot only the data needed for image I/O; no Media or Control is
        // accessed by the worker. A footer request survives browse-page changes.
        var source = CoverSource.From(m, store.DirectoryPath);
        if (!shownCovers.ContainsKey(box)) box.Disposed += (_, _) => shownCovers.Remove(box);
        shownCovers[box] = (m, completed);
        bool persistent = ReferenceEquals(box, footerCover) || ReferenceEquals(box, musicMiniCover);
        var request = CancellationTokenSource.CreateLinkedTokenSource(coverLifetime.Token, persistent ? CancellationToken.None : thumbs.Token);
        if (coverRequests.TryGetValue(box, out var previous)) previous.Cancel();
        coverRequests[box] = request;
        EventHandler disposed = (_, _) => request.Cancel();
        box.Disposed += disposed;
        _ = CompleteCover(source, box, request, disposed, completed);
    }
    async Task CompleteCover(CoverSource source, PictureBox box, CancellationTokenSource request, EventHandler disposed, Action? completed)
    {
        Bitmap? image = null;
        try
        {
            image = await Task.Run(() => ReadCover(source, request.Token), request.Token);
            // This continuation runs on the UI context captured at scheduling.
            // A disposed page, superseded track or shutdown must never receive it.
            if (!request.IsCancellationRequested && !shuttingDown && !box.IsDisposed
                && (!ReferenceEquals(box, footerCover) || footerMediaId == source.Id)
                && coverRequests.TryGetValue(box, out var active) && ReferenceEquals(active, request))
            {
                if (image == null && store.FindById(source.Id)?.MusicOrigin is { } origin)
                    image = onlineCovers.Get(origin.Key) is { } cached ? new Bitmap(cached) : GeneratedMusicCover(origin.Key, box);
                Image? old = box.Image;
                box.Image = image; image = null;
                old?.Dispose();
                completed?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { UiPerformance.Record("cover_failure", 0, error.GetType().Name); }
        finally
        {
            image?.Dispose();
            box.Disposed -= disposed;
            if (coverRequests.TryGetValue(box, out var active) && ReferenceEquals(active, request)) coverRequests.Remove(box);
            request.Dispose();
        }
    }
    async Task<Bitmap?> ReadCover(CoverSource source, CancellationToken cancel)
    {
        var coverReadGate = coverReaders.ForWorker(source.Path, source.CoverPath);
        using (UiPerformance.Measure("cover_queue", source.Kind)) await coverReadGate.WaitAsync(cancel).ConfigureAwait(false);
        Bitmap? image = null;
        try
        {
            using var measurement = UiPerformance.Measure("cover_worker", source.Kind);
            cancel.ThrowIfCancellationRequested();
            image = TryLocalCover(source);
            if (image == null && source.Artwork is { } query)
            {
                var online = artwork.Read(query);
                if (online != null) image = TryCoverBytes(online.Bytes);
                else artwork.Queue(query);
            }
            if (image == null && source.Kind == "video")
            {
                string? frame = await Enrichment.Thumbnail(source, cancel).ConfigureAwait(false);
                if (frame != null) image = TryCoverFile(frame);
            }
            cancel.ThrowIfCancellationRequested();
            Bitmap? ready = image; image = null; return ready;
        }
        finally
        {
            // This image was never handed to a Control. Release it here if a
            // canceled/disposed request aborts before returning to the UI.
            image?.Dispose(); coverReadGate.Release();
        }
    }
    void Tick()
    {
        uiPerformance.Tick();
        using var measurement = UiPerformance.Measure("tick_sync", page);
        if (scan != null && scanProgress.Take() is { } progress) status.Text = "扫描：" + Path.GetFileName(progress);
        if(++scanTicks%3000==0 && scan==null && store.State.PeriodicScan && !shuttingDown)_=ScanAll(periodic: !watcher.Due, changedByWatcher: watcher.Due);
        if (!matroskaRefreshStarted && scanTicks >= 25 && scan == null && applyingDirectoryRenames == null && !shuttingDown && !restoringLibrary)
        {
            matroskaRefreshStarted = true;
            _ = RefreshMatroskaTags();
        }
        if (!shuttingDown && watcher.RequestRetry()) { status.Text = "部分目录监听暂不可用，正在重试。"; messageUntil = DateTime.Now.AddSeconds(4); }
        if (watcher.Due && scan == null && applyingDirectoryRenames == null && !shuttingDown) _ = ScanAll(changedByWatcher: true);
        if (Visible && (store.State.WatchFolders || store.State.PeriodicScan) && (page is "首页" or "视频库" or "收藏"))
            RequestVideoFileCheck();
        using (UiPerformance.Measure("playback_tick")) player.Tick();
        using (UiPerformance.Measure("player_chrome")) UpdatePlayerChrome();
        TickOnlineMusic();
        AutoHideVideoControls();
        using (UiPerformance.Measure("system_integration")) integration?.Update();
        var m = player.Current;
        if (m != null)
        {
            double duration = player.CurrentDuration;
            if (!dragging && duration > 0)
                seek.Value = Math.Clamp((int)(player.Position / duration * 10000), 0, 10000);
            clock.Text = Time(player.Position) + " / " + Time(duration);
        }
        UpdateMusicExperience();
        status.Visible = !immersiveVideo && (scan != null || DateTime.Now <= messageUntil);
        CheckNotices();
        UpdateNoticeBanner();
    }
    internal static string DurationText(double seconds) => SafeValues.Seconds(seconds) > 0 ? Time(seconds) : "—";
    static string Time(double s) => SafeValues.Clock(s);
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F) && !immersiveVideo) { searchExpanded = true; LayoutChrome(); HeaderSearch.Focus(); HeaderSearch.SelectAll(); return true; }
        if (page == "在线音乐" && onlineQuery.Focused && keyData == Keys.Escape)
        { if (onlineQuery.TextLength > 0) ResetOnlineSearch(); else ActiveControl = null; return true; }
        if (keyData == Keys.Escape && videoDetails != null) { CloseVideoDetails(true); return true; }
        // Esc in the search box clears it (and returns to the previous page);
        // a second Esc leaves the box.
        if (keyData == Keys.Escape && search.Focused) { if (search.Text.Length > 0) ClearSearch(); else ActiveControl = null; return true; }
        if (keyData == (Keys.Alt | Keys.Left) && !full) { GoBack(); return true; }
        if (keyData == Keys.Back && !immersiveVideo && !FocusedControlOwnsKey(keyData) && ActiveControl is not TextBoxBase) { if (GoBack()) return true; }
        if (keyData == (Keys.Alt | Keys.Enter) && page == "视频库" && SelectedVideo(inViewport: true) is { } details)
        { ShowVideoDetails(details); return true; }
        if (keyData == Keys.Enter && page == "视频库" && grid is { ContainsFocus: true } && SelectedVideo() is { } videoItem)
        { Play(videoItem); return true; }
        // Song lists, album/artist/folder tracks, favorites and search
        // results share this table: Enter plays, the menu key opens actions.
        if (grid is { ContainsFocus: true } table && table.CurrentRow is { Index: >= 0 } currentRow && currentRow.Index < visible.Count)
        {
            var rowMedia = visible[currentRow.Index];
            if (keyData == Keys.Enter) { Try(() => Play(rowMedia)); return true; }
            if (keyData is Keys.Apps or (Keys.Shift | Keys.F10))
            {
                var area = table.GetRowDisplayRectangle(currentRow.Index, true);
                var menu = Menu(rowMedia); UiMenus.DisposeAfterClose(menu, this);
                menu.Show(table, new Point(area.Left + (int)(24 * dpiFactor), area.Bottom));
                return true;
            }
        }
        if (immersiveVideo && keyData is Keys.Tab or (Keys.Shift | Keys.Tab) && !videoControlsVisible)
        {
            SetVideoControls(true);
            (keyData == Keys.Tab ? videoOverlayTop : videoOverlayBottom)?.SelectNextControl(null, keyData == Keys.Tab, true, true, false);
            return true;
        }
        if (keyData == Keys.Escape && queueDrawerOpen && !immersiveVideo) { ToggleQueueDrawer(); return true; }
        if (keyData == Keys.Escape && immersiveVideo && !full) { GoBack(); return true; }
        if (keyData == Keys.Escape && !full && page == "首页" && searchReturn != null && search.Text.Length > 0) { ClearSearch(); return true; }
        if (keyData == Keys.Escape && full)
        {
            Fullscreen();
            return true;
        }
        if (cards is VirtualMediaShelf { ContainsFocus: true } && keyData is Keys.Space or Keys.Enter or Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown)
            return base.ProcessCmdKey(ref msg, keyData);
        var binding = store.State.Shortcuts.FirstOrDefault(b => Enum.TryParse<Keys>(b.Value, out var k) && k == keyData);
        if (binding.Key == null)
            return base.ProcessCmdKey(ref msg, keyData);
        if (FocusedControlOwnsKey(keyData))
            return base.ProcessCmdKey(ref msg, keyData);
        Try(() => { switch (binding.Key) { case "播放暂停": TogglePlayback(); break; case "下一首": Transport(() => player.Next()); break; case "上一首": Transport(() => player.Next(true)); break; case "前进5秒": SeekPlayback((player.Current?.Position ?? 0) + 5); break; case "后退5秒": SeekPlayback(Math.Max(0, (player.Current?.Position ?? 0) - 5)); break; case "全屏": Fullscreen(); break; } });
        return true;
    }
    // Playback shortcuts must not steal keys from the control that has
    // focus: typing in a text box, Space on a button or switch, arrows in a
    // tree, list, slider or album wall. Ctrl/Alt shortcuts stay global.
    bool FocusedControlOwnsKey(Keys keyData)
    {
        if ((keyData & (Keys.Control | Keys.Alt)) != 0) return false;
        Control? focused = ActiveControl;
        while (focused is ContainerControl { ActiveControl: { } inner }) focused = inner;
        if (focused == null) return false;
        Keys key = keyData & Keys.KeyCode;
        bool arrows = key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown;
        return focused switch
        {
            TextBoxBase or ComboBox or NumericUpDown => true,
            // Only while keyboard focus cues are on: a mouse click also focuses
            // a button, and Space should still mean play/pause afterwards.
            ButtonBase or SettingsToggle => key == Keys.Space && ShowFocusCues,
            TreeView or ListBox or ListView or TimelineSlider => key == Keys.Space || arrows,
            _ => false,
        };
    }
    void EditShortcuts() => EditShortcutPreferences();
    bool BitmapSubtitleSelected() => player.Tracks("sid").Any(track => track.Selected &&
        track.Codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "xsub");
    void SubtitleAppearance() => EditSubtitleAppearance();
    string? Prompt(string text, string value) => PromptSetting(text, value);
    void ResetVideoCoverFeedback()
    {
        if (libraryShelves.TryGetValue("video", out var entry) && !entry.Shelf.IsDisposed)
            entry.Shelf.ResetCoverFeedback();
    }

    protected override void WndProc(ref Message m)
    {
        if (HandleVideoFrameMessage(ref m)) return;
        if (m.Msg == 0x001A) { ResetVideoCoverFeedback(); RefreshVideoControlTint(); }
        // High contrast switched on/off or its colours changed: rebuild the palette.
        if (m.Msg is 0x001A or 0x0015 && IsHandleCreated && UiTheme.SystemAppearanceChanged) BeginInvoke(ApplyAppearance);
        if (UiAccessibility.Exiting && m.Msg == 0x003D) { m.Result = 0; return; }
        if (m.Msg == 0x0319 && player != null && ((int)((m.LParam.ToInt64() >> 16) & 0x0fff)) == 1)
        {
            // APPCOMMAND_BROWSER_BACKWARD: the mouse back button and media keyboards.
            if (!full) GoBack();
            m.Result = 1; return;
        }
        if (m.Msg == 0x0319 && player != null && integration == null)
        {
            int cmd = (int)((m.LParam.ToInt64() >> 16) & 0xffff);
            RequestMediaCommand(cmd switch { 14 => "toggle", 11 => "next", 12 => "previous", 13 => "pause", _ => "" });
        }
        base.WndProc(ref m);
    }
}


















