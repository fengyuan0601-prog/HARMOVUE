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

    // Desktop windows are created before they have a handle, so WinForms
    // cannot auto-scale them; size them for the main window's DPI instead.
    Size DesktopSize(int width, int height) => new((int)Math.Round(width * DeviceDpi / 96f), (int)Math.Round(height * DeviceDpi / 96f));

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
                desktopLyricsWindow = new DesktopLyricsWindow(DeviceDpi / 96f, ToggleDesktopLyricsLock, () => SetDesktopLyrics(false), bounds =>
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
        if (player.Current?.Kind == "video") { OpenVideoMiniShell(); return; }
        if (musicMini is { IsDisposed: false } existing) { existing.Show(); existing.WindowState = FormWindowState.Normal; existing.Activate(); return; }
        var mini = new Form { Text = "HARMOVUE · 迷你播放器", FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = false,
            StartPosition = FormStartPosition.Manual, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = DesktopSize(410, 132), MinimumSize = DesktopSize(330, 155), BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Ink, Font = BaseFont, Icon = Brand.AppIcon() };
        musicMini = mini;
        var panel = new GlassCanvas { Dock = DockStyle.Fill, Material = GlassMaterial.Card, CornerRadius = (int)UiTheme.Corner.Panel };
        var cover = new CoverPictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = UiTheme.Elevated };
        cover.Paint += (_, e) => { if (cover.Image == null) UiTheme.Glyph(e.Graphics, UiTheme.Music, cover.ClientRectangle, UiTheme.Muted, 26); };
        musicMiniCover = cover;
        miniCoverId = null;
        var title = miniTitle = Caption("", UiTheme.TypeScale.Emphasis, bold: true);
        var artist = miniArtist = Caption("", UiTheme.TypeScale.Label, UiTheme.Muted);
        var previous = IconButton("上一首", UiTheme.Previous, () => RequestMediaCommand("previous"));
        var play = miniPlay = IconButton("播放 / 暂停", UiTheme.Play, TogglePlayback, primary: true);
        var next = IconButton("下一首", UiTheme.Next, () => RequestMediaCommand("next"));
        var lyrics = IconButton("桌面歌词", UiTheme.Music, ToggleDesktopLyrics);
        play.PlaybackToggle = true;
        var progress = miniSeek = new TimelineSlider { Maximum = 10000, AccessibleName = "播放进度" };
        progress.ValueText = value => player.CurrentDuration > 0 ? $"{Time(value * player.CurrentDuration / 10000d)} / {Time(player.CurrentDuration)}" : "00:00";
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

    // Video mini player: the same glass shell, icon buttons and timeline as
    // the music mini player, with the picture in place of the artwork.
    void OpenVideoMiniShell()
    {
        if (miniActive) return;
        if (immersiveVideo) ExitVideoPresentation();
        miniActive = true;
        var mini = new Form { Text = "HARMOVUE · 迷你播放器", FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = false,
            StartPosition = FormStartPosition.Manual, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = DesktopSize(480, 352), MinimumSize = DesktopSize(340, 290), BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Ink, Font = BaseFont, Icon = Brand.AppIcon() };
        var panel = new GlassCanvas { Dock = DockStyle.Fill, Material = GlassMaterial.Card, CornerRadius = (int)UiTheme.Corner.Panel };
        var title = Caption(player.Current?.Title ?? "尚未播放", UiTheme.TypeScale.Body, bold: true);
        var clockLabel = Caption("00:00", UiTheme.TypeScale.Label, UiTheme.Muted);
        clockLabel.TextAlign = ContentAlignment.MiddleRight;
        var previous = IconButton("上一个", UiTheme.Previous, () => Transport(() => player.Next(true)));
        var play = IconButton("播放 / 暂停", player.Paused ? UiTheme.Play : UiTheme.Pause, TogglePlayback, primary: true);
        play.PlaybackToggle = true;
        var next = IconButton("下一个", UiTheme.Next, () => Transport(() => player.Next()));
        var back = IconButton("返回主窗口", "\uE73F", () => mini.Close());
        bool seeking = false;
        var progress = new TimelineSlider { Maximum = 10000, AccessibleName = "播放进度" };
        progress.ValueText = value => player.CurrentDuration > 0 ? $"{Time(value * player.CurrentDuration / 10000d)} / {Time(player.CurrentDuration)}" : "00:00";
        progress.MouseDown += (_, _) => seeking = true;
        progress.ValueCommitted += (_, _) => { seeking = false; SeekPlayback(progress.Value * player.CurrentDuration / 10000d); };
        progress.MouseCaptureChanged += (_, _) => { if (!progress.Capture) seeking = false; };
        panel.Controls.AddRange([title, clockLabel, previous, play, next, back, progress]);
        // The playback surface moves here unchanged and goes back on close.
        stage.Controls.Remove(video);
        var videoDock = video.Dock;
        video.Dock = DockStyle.None;
        panel.Controls.Add(video);
        void LayoutShell()
        {
            int P(float n) => (int)Math.Round(n * mini.DeviceDpi / 96f);
            int w = panel.ClientSize.Width, h = panel.ClientSize.Height, edge = P(12);
            int controls = P(92);
            video.SetBounds(edge, edge, Math.Max(1, w - edge * 2), Math.Max(1, h - controls - edge));
            int row = video.Bottom + P(8);
            progress.SetBounds(edge - P(8), row, Math.Max(1, w - edge * 2 + P(16)), P(20));
            int buttons = row + P(26), size = P(34), playSize = P(38), center = w / 2;
            play.SetBounds(center - playSize / 2, buttons - P(2), playSize, playSize);
            previous.SetBounds(play.Left - P(6) - size, buttons, size, size);
            next.SetBounds(play.Right + P(6), buttons, size, size);
            back.SetBounds(w - edge - size, buttons, size, size);
            int text = Math.Max(0, previous.Left - P(12) - edge);
            title.SetBounds(edge, buttons - P(2), text, P(21));
            clockLabel.TextAlign = ContentAlignment.MiddleLeft;
            clockLabel.SetBounds(edge, buttons + P(19), text, P(18));
        }
        panel.Resize += (_, _) => LayoutShell();
        mini.DpiChanged += (_, _) => BeginInvoke(() => { if (!mini.IsDisposed) LayoutShell(); });
        var refresh = new System.Windows.Forms.Timer { Interval = 400 };
        refresh.Tick += (_, _) =>
        {
            var media = player.Current;
            title.Text = media?.Title ?? "尚未播放";
            double duration = player.CurrentDuration;
            clockLabel.Text = duration > 0 ? $"{Time(player.Position)} / {Time(duration)}" : Time(media?.Position ?? 0);
            var glyph = player.Paused ? UiTheme.Play : UiTheme.Pause;
            if (play.Glyph != glyph) play.Glyph = glyph;
            progress.Enabled = duration > 0;
            if (!seeking && duration > 0) progress.Value = Math.Clamp((int)(player.Position * 10000 / duration), 0, 10000);
        };
        mini.FormClosing += (_, _) => { panel.Controls.Remove(video); video.Dock = videoDock; stage.Controls.Add(video); };
        mini.FormClosed += (_, _) => { refresh.Dispose(); miniActive = false; Show(); Activate(); SyncVideoPresentation(); };
        mini.Controls.Add(panel);
        PlaceDesktopWindow(mini, null);
        LayoutShell();
        refresh.Start();
        mini.Show();
        UiTheme.WindowChrome(mini, true);
        Hide();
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

    public DesktopLyricsWindow(float scale, Action toggleLock, Action close, Action<Rectangle> save)
    {
        moved = save;
        Text = "HARMOVUE · 桌面歌词";
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size((int)(560 * scale), (int)(104 * scale)); MinimumSize = new Size((int)(280 * scale), (int)(80 * scale));
        Opacity = .95; BackColor = UiTheme.Surface;
        text = new DragCaption { TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, Padding = new Padding(14, 3, 14, 3),
            Font = new Font("Microsoft YaHei UI", 14), AutoEllipsis = true, UseMnemonic = false, AccessibleName = "桌面当前歌词" };
        lockButton = new UiButton { Text = "锁定", Style = UiButtonStyle.Quiet, AccessibleName = "锁定并开启鼠标穿透", Size = new Size(60, 26), Margin = Padding.Empty };
        closeButton = new UiButton { Text = "关闭", Style = UiButtonStyle.Quiet, AccessibleName = "关闭桌面歌词", Size = new Size(60, 26), Margin = Padding.Empty };
        lockButton.Click += (_, _) => toggleLock(); closeButton.Click += (_, _) => close();
        FormClosing += (_, e) => {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            BeginInvoke(close);
        };
        Controls.AddRange([text, lockButton, closeButton]);
        lockButton.BringToFront(); closeButton.BringToFront();
        void FitOverlay()
        {
            int P(int value) => (int)(value * DeviceDpi / 96f);
            closeButton.SetBounds(Math.Max(0, ClientSize.Width - P(66)), P(2), P(64), P(29));
            lockButton.SetBounds(Math.Max(0, ClientSize.Width - P(130)), P(2), P(64), P(29));
            text.Padding = new Padding(P(14), P(locked ? 4 : 29), P(14), P(4));
            FitFont();
            if (Width <= 1 || Height <= 1) return;
            using var corners = UiTheme.Round(new RectangleF(0, 0, Width, Height), P(13));
            var previous = Region;
            Region = new Region(corners);
            previous?.Dispose();
        }
        HandleCreated += (_, _) => FitOverlay();
        Resize += (_, _) => FitOverlay();
        DpiChanged += (_, _) => FitOverlay();
        Disposed += (_, _) => text.Font.Dispose();
    }
    // The line grows with the window: 14 pt at the default height, within a
    // readable range. Points already follow the monitor DPI.
    void FitFont()
    {
        float height = ClientSize.Height * 96f / Math.Max(96, DeviceDpi);
        float points = MathF.Round(Math.Clamp(14f * height / 104f, 11f, 40f) * 2) / 2;
        if (Math.Abs(text.Font.SizeInPoints - points) < .25f) return;
        var previous = text.Font;
        text.Font = new Font(previous.FontFamily, points);
        previous.Dispose();
    }
    // Let Windows perform the non-client drag, including crossing monitors
    // with different DPI. The two action buttons retain their own input.
    sealed class DragCaption : Label
    {
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x84) { message.Result = -1; return; } // HTTRANSPARENT to the form
            base.WndProc(ref message);
        }
    }
    protected override void WndProc(ref Message message)
    {
        if (!locked && message.Msg == 0x84) { message.Result = HitTest(PointToClient(new Point((short)(message.LParam.ToInt64() & 0xffff), (short)((message.LParam.ToInt64() >> 16) & 0xffff)))); return; }
        base.WndProc(ref message);
        if (!locked && message.Msg == 0x0232) moved(Bounds); // WM_EXITSIZEMOVE
    }
    // Unlocked: the edges resize, everything else drags (HTCAPTION).
    nint HitTest(Point point)
    {
        int edge = Math.Max(4, (int)(7 * DeviceDpi / 96f));
        bool left = point.X < edge, right = point.X >= ClientSize.Width - edge, top = point.Y < edge, bottom = point.Y >= ClientSize.Height - edge;
        return top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 2;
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
        lockButton.Visible = closeButton.Visible = !locked;
        if (IsHandleCreated) RecreateHandle();
    }
    public void SetLine(string line)
    {
        if (text.Text != line) text.Text = line;
        if (BackColor != UiTheme.Surface) BackColor = UiTheme.Surface;
        if (text.ForeColor != UiTheme.Ink) text.ForeColor = UiTheme.Ink;
    }
}
