// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using Microsoft.Win32;

namespace LocalMedia;

public sealed partial class MainWindow
{
    DesktopLyricsWindow? desktopLyricsWindow;
    Form? musicMini;
    PictureBox? musicMiniCover;
    Label? miniTitle, miniArtist;
    TimelineSlider? miniSeek;
    UiButton? miniPlay;
    string? miniCoverId;
    bool miniSeeking, desktopLocked, desktopSleeping;
    bool desktopSuspended => desktopLocked || desktopSleeping;

    void InitializeDesktopMusic()
    {
        SystemEvents.DisplaySettingsChanged += DesktopDisplayChanged;
        SystemEvents.SessionSwitch += DesktopSessionChanged;
        SystemEvents.PowerModeChanged += DesktopPowerChanged;
    }
    void DesktopDisplayChanged(object? sender, EventArgs args) => DesktopEvent(relocate: true);
    void DesktopSessionChanged(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            DesktopEvent(relocate: args.Reason == SessionSwitchReason.SessionUnlock, sessionLocked: args.Reason == SessionSwitchReason.SessionLock);
    }
    void DesktopPowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode is PowerModes.Suspend or PowerModes.Resume)
            DesktopEvent(relocate: args.Mode == PowerModes.Resume, sleeping: args.Mode == PowerModes.Suspend);
    }
    void DesktopEvent(bool relocate, bool? sessionLocked = null, bool? sleeping = null)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                if (shuttingDown) return;
                if (sessionLocked.HasValue) desktopLocked = sessionLocked.Value;
                if (sleeping.HasValue) desktopSleeping = sleeping.Value;
                if (relocate)
                {
                    if (desktopLyricsWindow is { } overlay) PlaceDesktopWindow(overlay, overlay.Bounds);
                    if (musicMini is { } mini) PlaceDesktopWindow(mini, mini.Bounds);
                }
                UpdateMusicExperience();
            });
        }
        catch (InvalidOperationException) { }
    }

    static void PlaceDesktopWindow(Form target, Rectangle? saved)
    {
        var desired = saved is { Width: > 0, Height: > 0 } bounds ? bounds : target.Bounds;
        var screen = saved.HasValue ? Screen.FromRectangle(desired) : Screen.FromPoint(Cursor.Position);
        var area = screen.WorkingArea;
        int w = Math.Clamp(desired.Width, 1, area.Width), h = Math.Clamp(desired.Height, 1, area.Height);
        int x = saved.HasValue ? desired.X : area.Right - w - 24;
        int y = saved.HasValue ? desired.Y : area.Bottom - h - 40;
        target.Bounds = new Rectangle(Math.Clamp(x, area.Left, area.Right - w), Math.Clamp(y, area.Top, area.Bottom - h), w, h);
    }

    void ToggleDesktopLyrics() => SetDesktopLyrics(!store.State.DesktopLyrics);
    void SetDesktopLyrics(bool enabled)
    {
        store.State.DesktopLyrics = enabled;
        if (!enabled && desktopLyricsWindow is { } overlay)
        {
            store.State.DesktopLyricsBounds = overlay.Bounds;
            desktopLyricsWindow = null;
            overlay.Dispose();
        }
        store.SaveState();
        tray.Visible = enabled || !Visible;
        UpdateMusicExperience();
    }
    void ToggleDesktopLyricsLock()
    {
        if (!store.State.DesktopLyrics) return;
        store.State.DesktopLyricsLocked = !store.State.DesktopLyricsLocked;
        desktopLyricsWindow?.SetLocked(store.State.DesktopLyricsLocked);
        store.SaveState();
    }

    void UpdateDesktopMusic(int lyricIndex)
    {
        string line = lyricIndex >= 0 && activeLyrics is { } captions ? captions.Lines[lyricIndex].Text : "";
        if (store.State.DesktopLyrics)
        {
            if (desktopLyricsWindow is null)
            {
                desktopLyricsWindow = new DesktopLyricsWindow(ToggleDesktopLyricsLock, () => SetDesktopLyrics(false), bounds =>
                {
                    store.State.DesktopLyricsBounds = bounds;
                    store.SaveState();
                });
                PlaceDesktopWindow(desktopLyricsWindow, store.State.DesktopLyricsBounds);
                desktopLyricsWindow.SetLocked(store.State.DesktopLyricsLocked);
                tray.Visible = true;
            }
            bool show = !desktopSuspended && player.Current is { Kind: "music" };
            if (show)
            {
                var overlay = desktopLyricsWindow;
                overlay.SetLine(line.Length == 0 ? (lyricStatus.Length == 0 ? player.Current!.Title : lyricStatus) : line);
                if (!overlay.Visible) overlay.Show();
            }
            else if (desktopLyricsWindow.Visible) desktopLyricsWindow.Hide();
        }
        if (musicMini is { IsDisposed: false })
        {
            var media = player.Current;
            miniTitle!.Text = media?.Title ?? "尚未播放";
            miniArtist!.Text = media?.Artist ?? "";
            var glyph = player.Paused ? UiTheme.Play : UiTheme.Pause;
            if (miniPlay!.Glyph != glyph) { miniPlay.Glyph = glyph; miniPlay.Invalidate(); }
            double duration = player.CurrentDuration;
            miniSeek!.Enabled = duration > 0;
            if (!miniSeeking && duration > 0) miniSeek.Value = Math.Clamp((int)(player.Position * 10000 / duration), 0, 10000);
            if (miniCoverId != media?.Id)
            {
                miniCoverId = media?.Id;
                musicMiniCover!.Image?.Dispose(); musicMiniCover.Image = null;
                if (media != null) LoadCover(media, musicMiniCover);
                musicMiniCover.Invalidate();
            }
        }
    }

    void MiniWindow()
    {
        if (player.Current?.Kind == "video") { OpenVideoMini(); return; }
        if (musicMini is { IsDisposed: false } existing) { existing.Show(); existing.WindowState = FormWindowState.Normal; existing.Activate(); return; }
        var mini = new Form { Text = "HARMOVUE · 迷你播放器", FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = false,
            StartPosition = FormStartPosition.Manual, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(410, 132), MinimumSize = new Size(330, 155), BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Ink, Font = Font, Icon = Brand.AppIcon() };
        musicMini = mini;
        var panel = new GlassCanvas { Dock = DockStyle.Fill, Material = GlassMaterial.Card, CornerRadius = 14 };
        var cover = new CoverPictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = UiTheme.Elevated };
        cover.Paint += (_, e) => { if (cover.Image == null) UiTheme.Glyph(e.Graphics, UiTheme.Music, cover.ClientRectangle, UiTheme.Muted, 26); };
        musicMiniCover = cover;
        miniCoverId = null;
        var title = miniTitle = Caption("", 12, bold: true);
        var artist = miniArtist = Caption("", 9, UiTheme.Muted);
        var previous = IconButton("上一首", UiTheme.Previous, () => RequestMediaCommand("previous"));
        var play = miniPlay = IconButton("播放 / 暂停", UiTheme.Play, TogglePlayback, primary: true);
        var next = IconButton("下一首", UiTheme.Next, () => RequestMediaCommand("next"));
        var lyrics = IconButton("桌面歌词", UiTheme.Music, ToggleDesktopLyrics);
        var progress = miniSeek = new TimelineSlider { Maximum = 10000, AccessibleName = "播放进度" };
        progress.MouseDown += (_, _) => miniSeeking = true;
        progress.ValueCommitted += (_, _) => { miniSeeking = false; SeekPlayback(progress.Value * player.CurrentDuration / 10000d); };
        progress.MouseCaptureChanged += (_, _) => { if (!progress.Capture) miniSeeking = false; };
        panel.Controls.AddRange([cover, title, artist, previous, play, next, lyrics, progress]);
        void LayoutMini()
        {
            int P(int n) => (int)(n * mini.DeviceDpi / 96f);
            cover.SetBounds(P(14), P(15), P(76), P(76));
            int left = P(104), right = panel.ClientSize.Width - P(13);
            title.SetBounds(left, P(13), Math.Max(1, right - left), P(27));
            artist.SetBounds(left, P(41), title.Width, P(20));
            previous.SetBounds(left, P(65), P(29), P(30));
            play.SetBounds(left + P(34), P(63), P(33), P(33));
            next.SetBounds(left + P(73), P(65), P(29), P(30));
            lyrics.SetBounds(Math.Max(left + P(110), right - P(32)), P(65), P(32), P(30));
            progress.SetBounds(P(14), P(103), Math.Max(1, right - P(14)), P(19));
        }
        panel.Resize += (_, _) => LayoutMini();
        mini.DpiChanged += (_, _) => BeginInvoke(() => { if (!mini.IsDisposed) { LayoutMini(); PlaceDesktopWindow(mini, mini.Bounds); } });
        mini.ResizeEnd += (_, _) => { if (mini.WindowState == FormWindowState.Normal) { store.State.MusicMiniBounds = mini.Bounds; store.SaveState(); } };
        mini.FormClosed += (_, _) =>
        {
            cover.Image?.Dispose();
            musicMini = null; musicMiniCover = null; miniSeeking = false;
        };
        mini.Controls.Add(panel);
        PlaceDesktopWindow(mini, store.State.MusicMiniBounds);
        LayoutMini();
        UpdateMusicExperience();
        mini.Show();
        UiTheme.WindowChrome(mini, true);
    }

    void StopDesktopMusic()
    {
        SystemEvents.DisplaySettingsChanged -= DesktopDisplayChanged;
        SystemEvents.SessionSwitch -= DesktopSessionChanged;
        SystemEvents.PowerModeChanged -= DesktopPowerChanged;
        desktopLyricsWindow?.Dispose(); desktopLyricsWindow = null;
        musicMini?.Close();
    }
}

sealed class DesktopLyricsWindow : Form
{
    readonly Label text;
    readonly UiButton lockButton, closeButton;
    readonly Action<Rectangle> moved;
    bool locked;
    Point? drag;
    Point origin;

    public DesktopLyricsWindow(Action toggleLock, Action close, Action<Rectangle> save)
    {
        moved = save;
        Text = "HARMOVUE · 桌面歌词";
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(560, 104); MinimumSize = new Size(280, 80);
        Opacity = .95; BackColor = UiTheme.Surface;
        text = new Label { TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, Padding = new Padding(14, 3, 14, 3),
            Font = new Font("Microsoft YaHei UI", 14), AutoEllipsis = true, AccessibleName = "桌面当前歌词" };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        lockButton = new UiButton { Text = "锁定", Style = UiButtonStyle.Quiet, AccessibleName = "锁定并开启鼠标穿透", Size = new Size(60, 26), Margin = Padding.Empty };
        closeButton = new UiButton { Text = "关闭", Style = UiButtonStyle.Quiet, AccessibleName = "关闭桌面歌词", Size = new Size(60, 26), Margin = Padding.Empty };
        lockButton.Click += (_, _) => toggleLock(); closeButton.Click += (_, _) => close();
        FormClosing += (_, e) => {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            BeginInvoke(close);
        };
        bar.Controls.AddRange([closeButton, lockButton]);
        Controls.Add(text); Controls.Add(bar);
        void FitOverlay()
        {
            int P(int value) => (int)(value * DeviceDpi / 96f);
            bar.Height = P(31);
            lockButton.Size = closeButton.Size = new Size(P(64), P(29));
            text.Padding = new Padding(P(14), P(4), P(14), P(4));
            if (Width <= 1 || Height <= 1) return;
            using var corners = UiTheme.Round(new RectangleF(0, 0, Width, Height), P(13));
            var previous = Region;
            Region = new Region(corners);
            previous?.Dispose();
        }
        HandleCreated += (_, _) => FitOverlay();
        Resize += (_, _) => FitOverlay();
        DpiChanged += (_, _) => FitOverlay();
        foreach (Control handle in new Control[] { text, bar })
        {
            handle.MouseDown += (_, e) => { if (locked || e.Button != MouseButtons.Left) return; drag = Cursor.Position; origin = Location; handle.Capture = true; };
            handle.MouseMove += (_, _) => { if (drag is { } start) { Point now = Cursor.Position; Location = new Point(origin.X + now.X - start.X, origin.Y + now.Y - start.Y); } };
            handle.MouseUp += (_, _) => { if (drag is null) return; drag = null; handle.Capture = false; moved(Bounds); };
            handle.MouseCaptureChanged += (_, _) => { if (!handle.Capture && drag is not null) { drag = null; moved(Bounds); } };
        }
        Disposed += (_, _) => text.Font.Dispose();
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x00000080 | (locked ? 0x08080020 : 0); return p; }
    }
    public void SetLocked(bool value)
    {
        if (locked == value) return;
        locked = value;
        lockButton.Parent!.Visible = !locked;
        if (IsHandleCreated) RecreateHandle();
    }
    public void SetLine(string line)
    {
        if (text.Text != line) text.Text = line;
        if (BackColor != UiTheme.Surface) BackColor = UiTheme.Surface;
        if (text.ForeColor != UiTheme.Ink) text.ForeColor = UiTheme.Ink;
    }
}
