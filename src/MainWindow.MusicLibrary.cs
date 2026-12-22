// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    readonly Panel nowRail = new GlassCanvas() { Width = 320, Visible = false };
    readonly TrackList railQueue = new() { AccessibleName = "播放队列预览" };
    Label railHeading = null!, railEmpty = null!;
    UiButton railQueueClose = null!, railQueueOpen = null!;
    List<Media>? albumPreview;
    int railWindowStart = -1;
    int railPlaybackIndex = -1;
    bool queueDrawerOpen;
    UiMotion? queueMotion, headingMotion;
    bool queueAnimating;
    int headingOffset;
    double queueReveal;
    bool railQueueDirty = true;
    Action? layoutAlbumShelf;

    void BuildNowRail()
    {
        railHeading = Caption("播放队列", 13, bold: true);
        railEmpty = Caption("队列为空", 10, UiTheme.Muted);
        railQueueOpen = (UiButton)Button("查看全部", () => { queueDrawerOpen = false; Navigate("播放队列"); }, 104, 36);
        railQueueOpen.Style = UiButtonStyle.Quiet;
        railQueueClose = IconButton("收起播放队列", "\uE711", ToggleQueueDrawer);
        railQueue.ActivateSelection = () =>
        {
            if (railQueue.SelectedItem is { Media: not null } row) SelectQueue(row.Ordinal - 1);
        };
        nowRail.Controls.AddRange([railHeading, railQueueOpen, railQueueClose, railQueue, railEmpty]);
        nowRail.Resize += (_, _) => { LayoutNowRail(); if (queueAnimating) SetQueueReveal(queueReveal); }; LayoutNowRail();
    }
    void ToggleQueueDrawer()
    {
        using var measurement = UiPerformance.Measure("queue_toggle_prepare");
        queueDrawerOpen = !queueDrawerOpen;
        // Prepare the bounded preview before starting the animation clock.
        UpdateNowRail();
        queueMotion ??= new UiMotion(this, "queue_motion");
        double from = nowRail.Visible ? queueReveal : 0;
        double target = queueDrawerOpen ? 1 : 0;
        queueAnimating = true;
        // Reserve the final width once, then reveal by clipping only the rail.
        SetQueueReveal(from);
        LayoutQueueDrawer();
        layoutImmersiveMusic?.Invoke();
        queueMotion.Run(170, progress => SetQueueReveal(from + (target - from) * progress),
            () => { queueAnimating = false; LayoutQueueDrawer(); ClearQueueRegion(); if (queueDrawerOpen) railQueue.Focus(); });
    }
    void SetQueueReveal(double value)
    {
        queueReveal = Math.Clamp(value, 0, 1);
        int width = (int)Math.Round(nowRail.Width * queueReveal);
        var previous = nowRail.Region;
        nowRail.Region = new Region(new Rectangle(nowRail.Width - width, 0, width, nowRail.Height));
        previous?.Dispose();
    }
    void ClearQueueRegion()
    {
        if (nowRail.Region is not { } previous) return;
        nowRail.Region = null;
        previous.Dispose();
    }

    void LayoutQueueDrawer()
    {
        bool show = (queueDrawerOpen || queueAnimating) && !immersiveVideo && !full;
        queueShortcut.Selected = queueDrawerOpen;
        float scale = dpiReady ? dpiFactor : 1;
        int width = Math.Min((int)((ClientSize.Width < 1080 * scale ? 264 : 296) * scale), Math.Max(1, ClientSize.Width - nav.Width));
        var padding = content.Padding;
        bool dock = show && page != "正在播放" && (ClientSize.Width >= 1110 * scale || page == "视频库" && useCards);
        int right = dock ? width + (int)(12 * scale) : padding.Left;
        if (padding.Right != right)
        {
            var shelf = cards as VirtualMediaShelf;
            var shown = shelf?.VisibleItemIndices;
            int anchor = shelf == null || shown == null || shown.Count == 0 ? -1 :
                shown.Contains(shelf.SelectedIndex) ? shelf.SelectedIndex : shown[0];
            int offset = anchor < 0 ? 0 : shelf!.GetItemBounds(anchor).Top;
            content.Padding = new Padding(padding.Left, padding.Top, right, padding.Bottom);
            if (anchor >= 0) shelf!.AlignAnchor(anchor, offset);
            if (videoDetails != null) CloseVideoDetails(false);
        }
        int top = Math.Min(toolbar.Height, Math.Max(0, ClientSize.Height - 1));
        int height = Math.Max(1, ClientSize.Height - playerBar.Height - top);
        nowRail.SetBounds(ClientSize.Width - width, top, width, height);
        if (!show)
        {
            if (nowRail.Visible) nowRail.Hide();
        }
        else if (!nowRail.Visible)
        {
            nowRail.BringToFront();
            nowRail.Show();
        }
    }
    void StopQueueMotion() { queueMotion?.Stop(); queueAnimating = false; queueReveal = queueDrawerOpen ? 1 : 0; ClearQueueRegion(); }
    void AnimateHeading()
    {
        headingMotion ??= new UiMotion(pageHeading, "heading_motion");
        headingMotion.Run(140, progress =>
        {
            headingOffset = (int)Math.Round(5 * dpiFactor * (1 - progress));
            pageHeading.Top = (int)(20 * dpiFactor) + headingOffset;
            pageHeading.ForeColor = Color.FromArgb((int)(150 + 105 * progress), UiTheme.Ink);
        });
    }
    void LayoutNowRail()
    {
        if (railHeading == null) return;
        float scale = dpiReady ? dpiFactor : 1;
        int P(float value) => (int)(value * scale);
        int width = nowRail.ClientSize.Width, inset = P(24), bodyWidth = Math.Max(P(100), width - inset * 2);
        railHeading.SetBounds(inset, P(28), bodyWidth - P(38), P(30));
        railQueueClose.SetBounds(width - inset - P(32), P(26), P(32), P(32));
        railQueue.SetBounds(inset - P(6), P(86), bodyWidth + P(12), Math.Max(P(60), nowRail.Height - P(154)));
        railEmpty.SetBounds(inset, P(96), bodyWidth, P(28));
        railQueueOpen.SetBounds(inset - P(12), Math.Max(P(152), nowRail.Height - P(54)), P(108), P(36));
    }
    Media? RailMedia() => page == "音乐库" && albumPreview?.Count > 0 ? albumPreview[0] : player?.Current;
    void SelectAlbum(List<Media> items)
    {
        albumPreview = items;
    }
    void PlayRailSelection()
    {
        var media = RailMedia();
        if (media == null) { AddRoot(); return; }
        if (media.Kind == "video") { ResumeSession("video", true); return; }
        var items = albumPreview ?? store.Media.Where(item => item.Kind == "music" && AlbumKey(item) == AlbumKey(media)).OrderBy(item => item.Disc).ThenBy(item => item.Track).ThenBy(item => item.NaturalTitle).ToList();
        if (items.Count == 0) return;
        albumPreview = null; visible = items;
        _ = PlayWithFeedback(items.Cast<Media?>().ToArray(), 0, false);
        // Playing from the album or artist wall keeps the wall and its scroll.
        if (page == "音乐库" && group == "全部" && libraryMode is "专辑" or "歌手") return;
        PushLocation();
        page = "音乐库"; group = "全部"; libraryMode = "专辑"; Render();
    }
    void UpdateNowRail()
    {
        if (railHeading == null || player == null) return;
        if (!queueDrawerOpen) return;
        using var measurement = UiPerformance.Measure("queue_drawer_update", count: player.Session.Queue.Count);
        var session = player.Session;
        const int previewSize = 32;
        int start = Math.Clamp(session.Index - 8, 0, Math.Max(0, session.Queue.Count - previewSize));
        bool selectionChanged = railPlaybackIndex != session.Index;
        if (railQueueDirty || start != railWindowStart)
        {
            var entries = new List<MediaRow>();
            for (int index = start; index < Math.Min(session.Queue.Count, start + previewSize); index++)
                if (player.QueueItem(index) is { } item)
                    entries.Add(new MediaRow(item, index + 1));
            railQueue.Read = index => entries[index];
            railQueue.RowCount = entries.Count;
            railQueue.Invalidate();
            selectionChanged = true;
            railQueueDirty = false;
            railWindowStart = start;
        }
        railHeading.Text = "播放队列" + (session.Queue.Count > 0 ? "  ·  " + session.Queue.Count : "");
        railEmpty.Visible = railQueue.RowCount == 0;
        int ordinal = player.Current == null || player.Paused ? 0 : session.Index + 1;
        if (railQueue.PlayingOrdinal != ordinal) { railQueue.PlayingOrdinal = ordinal; railQueue.Invalidate(); }
        if (selectionChanged)
        {
            int index = 0;
            while (index < railQueue.RowCount && railQueue.Read(index).Ordinal != session.Index + 1) index++;
            railQueue.SelectRow(index);
        }
        railPlaybackIndex = session.Index;
    }
    static string AlbumName(Media media) => string.IsNullOrWhiteSpace(media.Album) ? Path.GetFileName(media.Folder.TrimEnd(Path.DirectorySeparatorChar)) : media.Album;
    internal sealed record ShelfAlbum(string Key, List<Media> Items);
    void AlbumShelf(string mode)
    {
        string key = ShelfKey(mode);
        if (musicShelfKey != key) { musicShelfKey = key; musicShelfPage = 0; }
        var allGroups = visible.GroupBy(media => mode == "专辑" ? AlbumKey(media) : media.Artist).OrderBy(entry => Scanner.Natural(entry.Key)).ToList();
        musicShelfPage = Math.Clamp(musicShelfPage, 0, Math.Max(0, (allGroups.Count - 1) / 60));
        var entries = new List<VirtualShelfItem>();
        foreach (var entry in allGroups.Skip(musicShelfPage * 60).Take(60))
        {
            var items = entry.OrderBy(item => item.Disc).ThenBy(item => item.Track).ThenBy(item => item.NaturalTitle).ToList();
            string name = mode == "专辑" ? AlbumName(items[0]) : string.IsNullOrWhiteSpace(entry.Key) ? "未知歌手" : entry.Key;
            string artist = mode == "歌手" ? items.Count + " 首歌曲" : items[0].AlbumArtist.Length > 0 ? items[0].AlbumArtist : items[0].Artist.Length > 0 ? items[0].Artist : "未知歌手";
            entries.Add(new VirtualShelfItem(entry.Key, name, artist, new ShelfAlbum(entry.Key, items), UiTheme.Music));
        }
        var shelf = AcquireShelf("music-" + mode, $"{key}|{musicShelfPage}|{allGroups.Count}|{ShelfSignature(entries)}", false, out bool unchanged);
        if (unchanged) { ShowShelf(shelf); return; }
        shelf.SetItems(entries);
        shelf.CoverLoader = (item, cancel) => LoadShelfCover(shelf, item, ((ShelfAlbum)item.Tag!).Items[0], cancel);
        void Open(VirtualShelfItem item) { var album = (ShelfAlbum)item.Tag!; albumPreview = null; PushLocation(); group = (mode == "专辑" ? "专辑ID：" : "歌手：") + album.Key; Render(); }
        void PlayAlbum(VirtualShelfItem item) { SelectAlbum(((ShelfAlbum)item.Tag!).Items); PlayRailSelection(); }
        shelf.ItemClick = Open;
        shelf.ItemActivate = (item, keys) => { if ((keys & Keys.Control) != 0) PlayAlbum(item); else Open(item); };
        shelf.ItemContextMenu = (item, point) =>
        {
            var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
            menu.Items.Add("查看曲目", null, (_, _) => Open(item)); menu.Items.Add("播放专辑", null, (_, _) => PlayAlbum(item));
            if (ArtworkQuery.From(((ShelfAlbum)item.Tag!).Items[0]) is { } query && artwork.Credit(query) is { } credit)
                menu.Items.Add("在线封面来源", null, (_, _) => ShowArtworkCredit(credit));
            UiMenus.DisposeAfterClose(menu, this); menu.Show(shelf, point);
        };
        SetShelfFooter(shelf, ShelfPager(shelf, allGroups.Count, musicShelfPage, value => { musicShelfPage = value; Render(); }));

        ShowShelf(shelf);
        if (entries.Count == 0)
        {
            var arrangeEmpty = AddLibraryEmptyState(shelf, "把喜欢的音乐，留在这里");
            layoutAlbumShelf = () => { shelf.ArrangeShelf(); arrangeEmpty(); };
        }
    }
}
