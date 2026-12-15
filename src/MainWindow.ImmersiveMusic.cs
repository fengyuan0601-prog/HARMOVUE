// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    ImmersiveLyrics? immersiveLyrics;
    MusicAtmosphere? musicAtmosphere;
    Action? updateStreamAction;
    Action<Media>? updateImmersiveTrack; Action? layoutImmersiveMusic;
    LyricsContent? activeLyrics;
    string lyricStatus = "";
    (string Id, string Path, SavedLyrics? Saved)? lyricKey;
    CancellationTokenSource? lyricsRequest;

    void BuildImmersiveMusic(Media media)
    {
        var host = new MusicAtmosphere { Dock = DockStyle.Fill };
        musicAtmosphere = host;
        var cover = new CoverPictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = UiTheme.Elevated };
        cover.Paint += (_, e) => { if (cover.Image == null) UiTheme.Glyph(e.Graphics, UiTheme.Music, cover.ClientRectangle, UiTheme.Muted, 44); };
        cover.Disposed += (_, _) => { cover.Image?.Dispose(); cover.ContextMenuStrip?.Dispose(); };
        var title = Caption(media.Title, UiTheme.TypeScale.Heading, bold: true);
        var artist = Caption(media.Artist, 11, UiTheme.Muted);
        var edit = (UiButton)Button("歌词", () =>
        {
            if (media.StreamTrack is { } track)
            {
                if (track.Download && JobFor(track) is not ({ Active: true } or { Local: not null }))
                { StartMusicDownload(track); updateStreamAction?.Invoke(); }
                else { Navigate(OnlinePage); if (JobFor(track) != null) SetOnlineTab(OnlineTab.Downloads); }
            }
            else ShowLyrics(media);
        }, 82, 34);
        edit.Style = UiButtonStyle.Quiet;
        updateStreamAction = () =>
        {
            if (edit.IsDisposed) return;
            edit.Text = media.StreamTrack is not { } song ? "歌词" : !song.Download ? "在线音乐" : JobFor(song) switch
            {
                { Active: true } => "下载中",
                { Local: not null } => "已下载",
                { Failure: not null } => "重试",
                _ => "下载"
            };
            edit.AccessibleName = media.StreamTrack == null ? "歌词搜索与校准" : edit.Text;
        };
        updateImmersiveTrack = next =>
        {
            media = next;
            updateStreamAction();
            lastNowId = next.Id;
            title.Text = next.Title;
            artist.Text = next.Artist;
            tips.SetToolTip(title, next.Title);
            cover.ContextMenuStrip?.Dispose();
            cover.ContextMenuStrip = Menu(next);
            var previous = cover.Image;
            cover.Image = null;
            previous?.Dispose();
            host.SetCover(null);
            LoadCover(next, cover, () => host.SetCover(cover.Image));
            UpdateMusicExperience();
        };
        host.Disposed += (_, _) =>
        {
            if (ReferenceEquals(musicAtmosphere, host)) { updateStreamAction = null; updateImmersiveTrack = null; layoutImmersiveMusic = null; }
        };
        var lyrics = new ImmersiveLyrics { Font = OwnedFont(UiTheme.TypeScale.Lyric) };
        immersiveLyrics = lyrics;
        var follow = (UiButton)Button("回到当前", lyrics.Follow, 90, 32);
        follow.Style = UiButtonStyle.Quiet;
        follow.Enabled = false;
        lyrics.Browsing += browse => follow.Enabled = browse;
        lyrics.Jump += time =>
        {
            if (player.Current?.Id != media.Id || activeLyrics is not { } content) return;
            double position = time - content.Timeline(0, player.CurrentStart, media.LyricsDelayMilliseconds);
            double duration = player.CurrentDuration;
            if (media.Cue.Length != 0 && !content.TrackRelative && (position < 0 || duration > 0 && position >= duration)) return;
            SeekPlayback(Math.Clamp(position, 0, duration > 0 ? duration : double.MaxValue));
        };
        UiButton? effects = null;
        effects = IconButton("氛围和频谱", UiTheme.Settings, () => ShowMusicEffects(effects!));
        UiButton? more = null;
        more = IconButton("更多播放选项", UiTheme.More, () => ShowMusicOptions(more!, media));
        host.Controls.AddRange([cover, title, artist, lyrics, edit, follow, effects, more]);
        void LayoutMusic()
        {
            if (host.IsDisposed) return;
            int P(int value) => (int)(value * host.DeviceDpi / 96f);
            int w = host.ClientSize.Width, h = host.ClientSize.Height;
            if (queueDrawerOpen)
            {
                int right = host.PointToClient(PointToScreen(nowRail.Location)).X;
                w = Math.Min(w, right);
            }
            if (w <= 0 || h <= 0) return;
            int margin = Math.Min(w / 8, P(30)), left = margin, top = P(52);
            int usable = Math.Max(1, w - 2 * margin);
            bool wide = usable >= P(820);
            int coverColumn = wide ? usable * 43 / 100 : usable;
            int edge = Math.Max(1, Math.Min(Math.Min(coverColumn, P(wide ? 380 : 220)), wide ? h - P(160) : (h - top) * 37 / 100 - P(12)));
            if (wide) top = Math.Max(top, (h - edge - P(100)) / 2);
            cover.SetBounds(left + (coverColumn - edge) / 2, top, edge, edge);
            title.TextAlign = artist.TextAlign = ContentAlignment.MiddleCenter;
            title.SetBounds(left, top + edge + P(wide ? 10 : 22), coverColumn, P(39));
            artist.SetBounds(left, title.Bottom, coverColumn, P(24));
            host.SetSpectrumArea(wide
                ? new Rectangle(cover.Left, artist.Bottom + P(6), edge, Math.Min(P(28), Math.Max(0, h - artist.Bottom - P(12))))
                : new Rectangle(cover.Left, cover.Bottom + P(4), edge, P(12)));
            int lyricLeft = wide ? left + coverColumn + P(24) : left;
            int lyricTop = wide ? P(52) : artist.Bottom + P(10);
            int lyricWidth = Math.Max(1, w - margin - lyricLeft);
            int rainBottom = wide ? Math.Max(1, h - P(15)) : Math.Max(1, lyricTop);
            int rainTop = Math.Min(rainBottom, P(50));
            host.SetRainArea(new Rectangle(left, rainTop, coverColumn, rainBottom - rainTop));
            lyrics.SetBounds(lyricLeft, lyricTop, lyricWidth, Math.Max(1, h - lyricTop - P(20)));
            more.SetBounds(w - margin - P(34), P(8), P(34), P(34));
            effects.SetBounds(more.Left - P(40), P(8), P(34), P(34));
            edit.SetBounds(effects.Left - P(88), P(8), P(86), P(34));
            follow.SetBounds(edit.Left - P(97), P(8), P(94), P(34));
        }
        host.Resize += (_, _) => LayoutMusic();
        layoutImmersiveMusic = LayoutMusic;
        content.Controls.Add(host);
        host.BringToFront();
        LayoutMusic();
        lyrics.ShowContent(activeLyrics, lyricStatus);
        updateImmersiveTrack(media);
        RefreshQueue();
    }

    void ShowMusicEffects(Control anchor)
    {
        var state = store.State;
        var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
        void Option(string title, bool selected, Action update)
        {
            var item = new ToolStripMenuItem(title) { Checked = selected };
            item.Click += (_, _) => { update(); store.SaveState(); UpdateMusicExperience(); };
            menu.Items.Add(item);
        }
        Option("纯净背景", state.CleanMusicBackground, () => state.CleanMusicBackground = !state.CleanMusicBackground);
        Option("实时频谱", state.MusicSpectrum, () => state.MusicSpectrum = !state.MusicSpectrum);
        if (musicAtmosphere is { SpectrumAvailable: false })
            menu.Items.Add(new ToolStripMenuItem("频谱暂不可用，已回退静态显示") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        string[] rain = ["关闭雨窗", "细雨", "雨窗", "密雨"];
        for (int i = 0; i < rain.Length; i++)
        {
            int level = i;
            Option(rain[i], level == state.MusicRain, () => state.MusicRain = level);
        }
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    async void ReadLyrics(Media media)
    {
        lyricsRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(coverLifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(8));
        lyricsRequest = request;
        lyricKey = (media.Id, media.Path, media.DownloadedLyrics);
        if (media.StreamTrack is { } track)
        {
            lyricsRequest = null;
            PresentLyrics(null, track.Credit);
            return;
        }
        PresentLyrics(null, "正在读取歌词…");
        try
        {
            var result = await LocalLyrics.ReadTrackAsync(media.Path, media.DownloadedLyrics, request.Token);
            if (ReferenceEquals(lyricsRequest, request) && player.Current?.Id == media.Id && player.Current.Path == media.Path && !shuttingDown)
                PresentLyrics(result, result.Lines.Count == 0 && (string.IsNullOrWhiteSpace(result.Text) || result.Text == "没有本地歌词") ? "暂无歌词" : "");
        }
        catch (OperationCanceledException)
        {
            if (!shuttingDown && ReferenceEquals(lyricsRequest, request)) PresentLyrics(null, "读取歌词超时");
        }
        catch (Exception error)
        {
            if (!shuttingDown && ReferenceEquals(lyricsRequest, request))
            {
                Diagnostics.Log(store.DirectoryPath, error);
                PresentLyrics(null, "无法读取歌词");
            }
        }
        finally { if (ReferenceEquals(lyricsRequest, request)) lyricsRequest = null; }
    }

    void PresentLyrics(LyricsContent? result, string status)
    {
        activeLyrics = result; lyricStatus = status;
        if (immersiveLyrics is { IsDisposed: false } view) view.ShowContent(result, status);
    }

    void UpdateMusicExperience()
    {
        if (shuttingDown) return;
        var current = player.Current;
        bool active = current is { Kind: "music" };
        bool showPage = active && Visible && WindowState != FormWindowState.Minimized && page == "正在播放";
        if (active && (showPage || store.State.DesktopLyrics) && current is { } track &&
            lyricKey != (track.Id, track.Path, track.DownloadedLyrics)) ReadLyrics(track);
        else if (!active && lyricKey != null)
        {
            lyricKey = null;
            lyricsRequest?.Cancel(); lyricsRequest = null;
            PresentLyrics(null, "");
        }
        int index = active && activeLyrics is { } captions && current is { } media
            ? captions.FindLine(captions.Timeline(player.Position, player.CurrentStart, media.LyricsDelayMilliseconds)) : -1;
        if (immersiveLyrics is { IsDisposed: false } view) view.UpdateTime(index, showPage);
        if (musicAtmosphere is { IsDisposed: false } atmosphere)
            atmosphere.UpdateEffects(store.State.CleanMusicBackground, showPage && !player.Paused && !desktopSuspended,
                store.State.MusicRain, store.State.MusicSpectrum, current?.Id);
        UpdateDesktopMusic(index);
    }

    void CloseMusicExperience()
    {
        lyricsRequest?.Cancel(); lyricsRequest = null;
        StopDesktopMusic();
    }
}
