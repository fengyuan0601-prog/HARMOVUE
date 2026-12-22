// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Runtime.InteropServices;

namespace LocalMedia;

public sealed partial class MainWindow
{
    bool immersiveVideo, videoControlsVisible, miniActive, changingVideoPresentation;
    Rectangle videoFullscreenBounds;
    FormBorderStyle presentationBorder;
    FormWindowState videoFullscreenState;
    VideoControlSurface? videoOverlayTop, videoOverlayBottom;
    Label? videoOverlayTitle;
    DateTime videoInteraction;
    ContextMenuStrip? videoOptions;

    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern nint SendWindowMessage(nint window, int message, nint wParam, nint lParam);

    // Windowed video keeps a real resizable frame (snap, Win+arrows, Windows
    // 11 corners and shadow) and only removes the caption: WM_NCCALCSIZE
    // returns the default client area with its top restored. MainWindow.WndProc
    // forwards every message here first.
    bool HandleVideoFrameMessage(ref Message m)
    {
        const int WM_NCCALCSIZE = 0x0083;
        if (m.Msg != WM_NCCALCSIZE || m.WParam == 0 || !immersiveVideo || FormBorderStyle != FormBorderStyle.Sizable) return false;
        int left = Marshal.ReadInt32(m.LParam, 0), top = Marshal.ReadInt32(m.LParam, 4);
        DefWndProc(ref m);
        // A maximized window extends past the monitor by its frame; keep the
        // same inset at the top as at the sides so nothing is cut off.
        int inset = WindowState == FormWindowState.Maximized ? Math.Max(0, Marshal.ReadInt32(m.LParam, 0) - left) : 0;
        Marshal.WriteInt32(m.LParam, 4, top + inset);
        m.Result = 0;
        return true;
    }
    void RefreshWindowFrame()
    {
        if (IsHandleCreated) SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
    }
    // Native move loop from the video top bar: Aero Snap and double-click to
    // maximize behave exactly as on a caption.
    void DragVideoWindow(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !immersiveVideo || full || !IsHandleCreated) return;
        ReleaseCapture();
        SendWindowMessage(Handle, 0x00A1, 2, 0); // WM_NCLBUTTONDOWN, HTCAPTION
        videoInteraction = DateTime.UtcNow;
    }
    void SyncVideoPresentation()
    {
        if (changingVideoPresentation) return;
        if (player.Current?.Kind != "video") { if (immersiveVideo) ExitVideoPresentation(); return; }
        if (!miniActive && page == "正在播放" && Visible && !immersiveVideo) EnterVideoPresentation();
        if (videoOverlayTitle != null) videoOverlayTitle.Text = player.Current.Title;
    }
    void EnterVideoPresentation()
    {
        if (immersiveVideo || changingVideoPresentation || player.Current?.Kind != "video" || miniActive) return;
        // Leave browse fullscreen first so the presentation saves the real
        // window frame and bounds, then continue in video fullscreen.
        bool continueFullscreen = full;
        if (continueFullscreen) ExitShellFullscreen(render: false);
        using var measurement = UiPerformance.Measure("video_enter_chrome");
        if (Diagnostics.PlaybackTraceEnabled)
            Diagnostics.TracePlayback("video presentation begin", player.Current.Id, detail: video.IsHandleCreated ? video.Handle.ToInt64().ToString("X") : "none");
        presentationBorder = FormBorderStyle;
        changingVideoPresentation = true;
        SuspendLayout();
        try
        {
            immersiveVideo = true; full = false;
            playerBar.Floating = false;
            UiTheme.WindowChrome(this, false);
            if (stage.Parent != null) stage.Parent.Controls.Remove(stage);
            main.Visible = nav.Visible = nowRail.Visible = false;
            Controls.Add(stage); stage.Dock = DockStyle.Fill; stage.Visible = true; stage.BringToFront();
            // The window keeps its place, size and maximized state; only the
            // caption goes away (HandleVideoFrameMessage).
            if (FormBorderStyle != FormBorderStyle.Sizable) FormBorderStyle = FormBorderStyle.Sizable;
            RefreshWindowFrame();
            BuildVideoOverlay();
            RefreshVideoControlTint();
            if (playerBar.Parent != null) playerBar.Parent.Controls.Remove(playerBar);
            videoOverlayBottom!.Controls.Add(playerBar); playerBar.Dock = DockStyle.Fill; playerBar.Visible = true;
            videoControlsVisible = false; videoOverlayTop!.Visible = videoOverlayBottom.Visible = false;
            videoInteraction = DateTime.UtcNow;
        }
        finally
        {
            try { ResumeLayout(true); }
            finally { changingVideoPresentation = false; }
        }
        LayoutChrome();
        LayoutVideoOverlay();
        if (continueFullscreen) ToggleVideoFullscreen();
        if (Diagnostics.PlaybackTraceEnabled)
            Diagnostics.TracePlayback("video presentation end", player.Current.Id, detail: video.IsHandleCreated ? video.Handle.ToInt64().ToString("X") : "none");
    }
    void ExitVideoPresentation()
    {
        if (!immersiveVideo || changingVideoPresentation) return;
        using var measurement = UiPerformance.Measure("video_exit_chrome");
        changingVideoPresentation = true;
        SuspendLayout();
        try
        {
            bool wasFullscreen = full;
            // Restoring the caption must not grow the window by its height.
            var windowBounds = Bounds;
            immersiveVideo = false; full = false;
            videoOptions?.Close();
            if (videoOverlayTop != null) videoOverlayTop.Visible = false;
            if (videoOverlayBottom != null) videoOverlayBottom.Visible = false;
            // Reparent the bar while hidden and use its final browse height.
            // Showing 116px first used to provoke a second resize down to 88px.
            playerBar.Visible = false;
            playerBar.BackColor = UiTheme.Sidebar;
            playerBar.Floating = true;
            if (playerBar.Parent != null) playerBar.Parent.Controls.Remove(playerBar);
            playerBar.Dock = DockStyle.Bottom;
            playerBar.Height = (int)(88 * dpiFactor);
            Controls.Add(playerBar);
            if (stage.Parent != null) stage.Parent.Controls.Remove(stage);
            // Keep the browse HWNDs hidden until the frame and final geometry
            // are restored. The playback HWND is retained, never redrawn here.
            FormBorderStyle = presentationBorder;
            RefreshWindowFrame();
            if (wasFullscreen)
            {
                // Video fullscreen returns to the window it started from.
                WindowState = FormWindowState.Normal;
                Bounds = UiTheme.ClampToWorkArea(videoFullscreenBounds);
                WindowState = videoFullscreenState == FormWindowState.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            }
            else if (WindowState == FormWindowState.Normal) Bounds = UiTheme.ClampToWorkArea(windowBounds);
            UiTheme.WindowChrome(this);
        }
        finally
        {
            try
            {
                main.Visible = nav.Visible = playerBar.Visible = true;
                nowRail.Visible = queueDrawerOpen;
            }
            finally
            {
                try { ResumeLayout(true); }
                finally { changingVideoPresentation = false; }
            }
        }
        LayoutChrome();
        ApplyVideoSubtitlePosition();
        // Request the restored chrome together, without forcing synchronous
        // painting or changing Form/video redraw. Render batches content itself.
        toolbar.Invalidate(true);
        nav.Invalidate(true);
        playerBar.Invalidate(true);
        if (nowRail.Visible) nowRail.Invalidate(true);
    }
    void BuildVideoOverlay()
    {
        if (videoOverlayTop != null) return;
        videoOverlayTop = new VideoControlSurface { AccessibleName = "视频导航与全屏控制" };
        videoOverlayBottom = new VideoControlSurface { AccessibleName = "视频播放控制" };
        var bodyFont = OwnedFont(UiTheme.TypeScale.Body);
        var back = (UiButton)Button("返回", () => Navigate("视频库"), 112, 40); back.Glyph = "\uE72B"; back.Style = UiButtonStyle.Quiet; back.Font = bodyFont;
        var subtitles = (UiButton)Button("字幕", () => ChooseTrack("sid"), 76, 40); subtitles.Glyph = "\uE7F0"; subtitles.Style = UiButtonStyle.Quiet; subtitles.Font = bodyFont;
        var audio = (UiButton)Button("音轨", () => ChooseTrack("aid"), 76, 40); audio.Glyph = "\uE8D6"; audio.Style = UiButtonStyle.Quiet; audio.Font = bodyFont;
        var more = (UiButton)Button("更多", () => { }, 76, 40); more.Glyph = UiTheme.More; more.Style = UiButtonStyle.Quiet; more.Font = bodyFont;
        subtitles.AccessibleName = "字幕轨道"; audio.AccessibleName = "音轨"; more.AccessibleName = "更多视频选项";
        more.Click += (_, _) => ShowVideoOptions(more);
        var fullscreen = IconButton("全屏 / 退出全屏 · F11", UiTheme.Fullscreen, ToggleVideoFullscreen);
        var close = IconButton(store.State.CloseToTray ? "关闭窗口（保留在托盘）" : "退出 HARMOVUE", "\uE8BB", Close);
        // Same face and size as the back button so both baselines align.
        videoOverlayTitle = Caption(player.Current?.Title ?? "视频", UiTheme.TypeScale.Body, bold: true);
        videoOverlayTitle.TextAlign = ContentAlignment.MiddleLeft;
        videoOverlayTop.Controls.AddRange([back, videoOverlayTitle, subtitles, audio, more, fullscreen, close]);
        void Arrange()
        {
            int P(float value) => (int)Math.Round(value * dpiFactor);
            int width = videoOverlayTop.Width, height = videoOverlayTop.Height;
            if (width <= 0) return;
            int row = P(40), top = (height - row) / 2, edge = P(12);
            back.SetBounds(edge, top, P(140), row);
            close.SetBounds(width - edge - row, top, row, row);
            fullscreen.SetBounds(close.Left - P(4) - row, top, row, row);
            bool labelled = width >= P(720);
            int action = labelled ? P(100) : row;
            foreach (var button in new[] { subtitles, audio, more }) { button.IconOnly = !labelled; button.Width = action; }
            more.SetBounds(fullscreen.Left - P(12) - action, top, action, row);
            audio.SetBounds(more.Left - P(4) - action, top, action, row);
            subtitles.SetBounds(audio.Left - P(4) - action, top, action, row);
            int titleLeft = back.Right + P(16);
            videoOverlayTitle.SetBounds(titleLeft, top, Math.Max(P(30), subtitles.Left - P(16) - titleLeft), row);
        }
        videoOverlayTop.Resize += (_, _) => Arrange();
        // Dragging the bar (outside its buttons) moves the window.
        videoOverlayTop.MouseDown += (_, e) => DragVideoWindow(e);
        videoOverlayTitle.MouseDown += (_, e) => DragVideoWindow(e);
        stage.Controls.Add(videoOverlayTop); stage.Controls.Add(videoOverlayBottom);
        stage.Resize += (_, _) => LayoutVideoOverlay();
        void Observe(Control control)
        {
            control.MouseMove += (_, _) => { if (immersiveVideo && videoControlsVisible) videoInteraction = DateTime.UtcNow; };
            control.MouseDown += (_, _) => videoInteraction = DateTime.UtcNow;
            foreach (Control child in control.Controls) Observe(child);
        }
        Observe(videoOverlayTop); Observe(playerBar);
        seek.ValueText ??= value => player.CurrentDuration > 0 ? $"{Time(value * player.CurrentDuration / Math.Max(1, seek.Maximum))} / {Time(player.CurrentDuration)}" : "00:00";
    }
    void LayoutVideoOverlay()
    {
        if (changingVideoPresentation || videoOverlayTop == null || videoOverlayBottom == null) return;
        int P(float n) => Math.Max(1, (int)Math.Round(n * dpiFactor));
        int margin = P(16);
        int width = Math.Max(1, Math.Min(P(1440), stage.Width - margin * 2));
        int left = (stage.Width - width) / 2;
        int bottomHeight = P(100);
        videoOverlayTop.SetBounds(left, margin, width, P(64));
        videoOverlayBottom.SetBounds(left, Math.Max(0, stage.Height - bottomHeight - margin), width, bottomHeight);
        videoOverlayTop.BringToFront(); videoOverlayBottom.BringToFront(); LayoutPlayerBar();
        if (videoControlsVisible) ApplyVideoSubtitlePosition();
    }
    // The bottom control bar over video. Row one: artwork and title on the
    // left, transport centred, volume and queue on the right. Row two: the
    // timeline spans the body of the bar with the clock at its end.
    // LayoutPlayerBar (MainWindow.Chrome.cs) delegates here while video is
    // presented.
    void LayoutVideoTransport()
    {
        float s = dpiReady ? dpiFactor : 1; int w = playerBar.ClientSize.Width;
        int P(float value) => (int)Math.Round(value * s);
        transportMore.Visible = lyricsShortcut.Visible = false;
        bool compact = w < P(860), narrow = w < P(600);
        int edge = P(20), center = w / 2, rowTop = P(10), rowHeight = P(48);
        int cover = P(44);
        footerCover.SetBounds(edge, rowTop + (rowHeight - cover) / 2, cover, cover);
        int playSize = P(48), button = P(36), gap = P(10);
        transportPlay.SetBounds(center - playSize / 2, rowTop, playSize, playSize);
        transportPrevious.SetBounds(transportPlay.Left - gap - button, rowTop + (rowHeight - button) / 2, button, button);
        transportNext.SetBounds(transportPlay.Right + gap, rowTop + (rowHeight - button) / 2, button, button);
        shuffleButton.Visible = repeatButton.Visible = !compact;
        shuffleButton.SetBounds(transportPrevious.Left - P(6) - button, transportPrevious.Top, button, button);
        repeatButton.SetBounds(transportNext.Right + P(6), transportNext.Top, button, button);
        queueShortcut.SetBounds(w - edge - button, rowTop + (rowHeight - button) / 2, button, button);
        volume.Visible = !narrow;
        int volumeWidth = P(compact ? 84 : 112);
        volume.SetBounds(queueShortcut.Left - P(12) - volumeWidth, rowTop + (rowHeight - P(24)) / 2, volumeWidth, P(24));
        volumeShortcut.SetBounds((narrow ? queueShortcut.Left - P(8) : volume.Left - P(4)) - button, queueShortcut.Top, button, button);
        int textLeft = footerCover.Right + P(12);
        int textRight = (compact ? transportPrevious.Left : shuffleButton.Left) - P(16);
        int titleWidth = Math.Max(0, textRight - textLeft);
        now.Visible = footerSubtitle.Visible = titleWidth >= P(48);
        now.SetBounds(textLeft, rowTop + P(3), titleWidth, P(22)); footerSubtitle.SetBounds(textLeft, rowTop + P(25), titleWidth, P(19));
        int clockWidth = P(112), timelineTop = rowTop + rowHeight + P(8);
        clock.SetBounds(w - edge - clockWidth, timelineTop, clockWidth, P(24));
        seek.SetBounds(edge - P(8), timelineTop, Math.Max(P(60), clock.Left - P(8) - (edge - P(8))), P(24));
    }
    void ToggleVideoControls()
    {
        if (!immersiveVideo) return;
        SetVideoControls(!videoControlsVisible);
    }
    void SetVideoControls(bool visible)
    {
        if (!immersiveVideo || videoOverlayTop == null || videoOverlayBottom == null) return;
        videoControlsVisible = visible;
        videoOverlayTop.Visible = videoOverlayBottom.Visible = visible;
        videoInteraction = DateTime.UtcNow;
        if (visible) { RefreshVideoControlTint(); LayoutVideoOverlay(); UpdatePlayerChrome(); }
        else ApplyVideoSubtitlePosition();
    }
    void RefreshVideoControlTint()
    {
        if (!immersiveVideo || videoOverlayBottom == null) return;
        videoOverlayTop?.RefreshBlend();
        videoOverlayBottom.RefreshBlend();
        playerBar.BackColor = videoOverlayBottom.BackColor;
    }

    void ApplyVideoSubtitlePosition()
    {
        double position = store.State.SubtitlePosition;
        if (immersiveVideo && videoControlsVisible && videoOverlayBottom != null && stage.Height > 0)
        {
            // mpv's position is a percentage of the video viewport. Raise only
            // as far as necessary to clear our controls, keeping a deliberately
            // higher user position and restoring the exact setting on hide.
            double safe = 100 - 100d * (stage.Height - videoOverlayBottom.Top + 10 * dpiFactor) / stage.Height;
            position = Math.Min(position, Math.Clamp((int)Math.Floor(safe), 0, 100));
        }
        player.SetEngineOption("sub-pos", position);
    }
    bool videoWasPaused;
    void AutoHideVideoControls()
    {
        // Reveal the controls when playback stops on its own (pause or end of
        // the queue): otherwise a finished video leaves a black screen with
        // nothing to click. Only on the transition, so users can still hide
        // the controls over a paused frame.
        bool paused = player.Paused;
        if (immersiveVideo && paused && !videoWasPaused && !videoControlsVisible) SetVideoControls(true);
        videoWasPaused = paused;
        if (immersiveVideo && videoControlsVisible && Form.ActiveForm == this && videoOptions?.Visible != true && videoOverlayTop?.ContainsFocus != true && videoOverlayBottom?.ContainsFocus != true && openPlaybackMenus == 0 && !dragging && !player.Paused && DateTime.UtcNow - videoInteraction > TimeSpan.FromSeconds(3)) SetVideoControls(false);
    }
    void ToggleVideoFullscreen()
    {
        if (!immersiveVideo) EnterVideoPresentation();
        if (!immersiveVideo) return;
        if (!full)
        {
            videoFullscreenState = WindowState;
            videoFullscreenBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var screen = Screen.FromControl(this).Bounds;
            full = true;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen;
        }
        else
        {
            full = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            RefreshWindowFrame();
            Bounds = UiTheme.ClampToWorkArea(videoFullscreenBounds);
            if (videoFullscreenState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
        }
        SetVideoControls(videoControlsVisible);
    }
    void ShowVideoOptions(Control anchor)
    {
        if (player.Current is not Media media) return;
        videoOptions?.Dispose(); videoOptions = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink, ShowImageMargin = false };
        var menu = videoOptions;
        void Add(string title, Action action, bool enabled = true) { var item = menu.Items.Add(title, null, (_, _) => Try(action)); item.Enabled = enabled; }
        Add("播放速度…", () => { var value = Choose("播放速度", new[] { ".5", ".75", "1", "1.25", "1.5", "2" }.Select(v => new Choice(v, v + " 倍速")), player.Session.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture)); if (double.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double speed)) { player.Session.Speed = speed; player.Engine.Set("speed", speed); } });
        var entry = player.TrackEntry;
        Add("加载外挂字幕…", () =>
        {
            using var file = new OpenFileDialog { Filter = "字幕|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.idx;*.sup;*.mks|所有文件|*.*" };
            if (file.ShowDialog(this) == DialogResult.OK && entry == player.TrackEntry) player.QueueSubtitle(file.FileName);
        }, entry != null);
        Add("关闭字幕", () => { if (entry == player.TrackEntry) player.SelectTrack("sid", "no"); }, entry != null);
        Add("字幕编码…", ChooseSubtitleEncoding);
        Add("字幕外观…", SubtitleAppearance, !BitmapSubtitleSelected());
        var sync = new ToolStripMenuItem("同步调整");
        // The menu can stay open while the next video starts.
        void Sync(string label, Action action) => sync.DropDownItems.Add(label, null, (_, _) => { if (ReferenceEquals(player.Current, media)) Try(action); });
        Sync("字幕提前 0.1 秒", () => { media.SubDelay -= .1; player.Engine.Set("sub-delay", media.SubDelay); });
        Sync("字幕延后 0.1 秒", () => { media.SubDelay += .1; player.Engine.Set("sub-delay", media.SubDelay); });
        Sync("声音提前 0.1 秒", () => { media.AudioDelay -= .1; player.Engine.Set("audio-delay", media.AudioDelay); });
        Sync("声音延后 0.1 秒", () => { media.AudioDelay += .1; player.Engine.Set("audio-delay", media.AudioDelay); });
        menu.Items.Add(sync); menu.Items.Add(new ToolStripSeparator());
        bool LoopPoint(string property, out double value) => double.TryParse(player.Engine.Get(property), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= 0;
        bool hasA = LoopPoint("ab-loop-a", out double loopA), hasB = LoopPoint("ab-loop-b", out double loopB);
        string loopTitle = hasA ? hasB ? $"A-B 循环 · 关闭（{Time(loopA)}–{Time(loopB)}）" : $"A-B 循环 · 设置终点（A {Time(loopA)}）" : "A-B 循环 · 设置起点";
        Add("章节…", Chapters); Add(loopTitle, player.CycleAbLoop);
        Add("添加当前时间书签", () => store.EditMedia(media, m => m.Bookmarks.Add(m.Position)));
        Add("跳转书签…", () => { var value = Choose("时间书签", media.Bookmarks.Select((time, index) => new Choice(index.ToString(), Time(time))), ""); if (int.TryParse(value, out int index) && index >= 0 && index < media.Bookmarks.Count) SeekPlayback(media.Bookmarks[index]); });
        Add("画面比例…", ChooseAspectRatio);
        Add("定时停止…", ChooseStopTimer); Add("保存截图…", Screenshot); Add("媒体详情…", () => { using var detailsMenu = Menu(media); detailsMenu.Items.Cast<ToolStripItem>().First(x => x.Text == "音视频详情").PerformClick(); });
        menu.Items.Add(new ToolStripSeparator());
        Add("迷你播放器", () => { ExitVideoPresentation(); MiniWindow(); }); Add("返回", () => Navigate("视频库"));
        menu.Closed += (_, _) => videoInteraction = DateTime.UtcNow;
        menu.Show(anchor, new Point(0, anchor.Height));
    }
}
