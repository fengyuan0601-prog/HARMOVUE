// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    void BuildVideoShelf()
    {
        string key = ShelfKey(videoLibraryMode);
        if (videoShelfKey != key) { videoShelfKey = key; videoShelfPage = 0; }
        int anchor = VideoIndex((switchAnchor ?? coverAnchor)?.Item);
        if (anchor >= 0) videoShelfPage = anchor / VideoPageSize;
        videoShelfPage = Math.Clamp(videoShelfPage, 0, Math.Max(0, (visible.Count - 1) / VideoPageSize));
        var entries = visible.Skip(videoShelfPage * VideoPageSize).Take(VideoPageSize).ToArray();
        // Neither sorting nor clearing progress changes the library revision.
        var progress = new HashCode();
        foreach (var m in entries) progress.Add(m.Duration > 0 ? (int)(m.Position / m.Duration * 100) : 0);
        var shelf = AcquireShelf("video", $"{ShelfSource(key, videoShelfPage)}|{videoSort}|{progress.ToHashCode()}", true, out bool unchanged);
        shelf.SetPlayingVideo(player.Current is { Kind: "video" } current && !player.Paused ? current.Id : null);
        if (unchanged) { ShowShelf(shelf); return; }
        var items = entries.Select(m => new VirtualShelfItem(m.Id, m.Title, m.Watch + " · " + DurationText(m.Duration), m, UiTheme.Video, m.Duration > 0 ? m.Position / m.Duration : 0)).ToArray();
        shelf.SetItems(items);
        shelf.CoverLoader = (item, cancel) => LoadShelfCover(shelf, item, (Media)item.Tag!, cancel);
        void Open(VirtualShelfItem item) { var media = (Media)item.Tag!; Play(media, media.Position > 0); }
        shelf.ItemDoubleClick = Open;
        shelf.ItemActivate = (item, _) => Open(item);
        shelf.ItemContextMenu = (item, point) => { var menu = Menu((Media)item.Tag!); UiMenus.DisposeAfterClose(menu, this); menu.Show(shelf, point); };
        SetShelfFooter(shelf, ShelfPager(shelf, visible.Count, videoShelfPage, value => { drawnVideoContext = null; coverAnchor = null; CloseVideoDetails(false); videoShelfPage = value; Render(); }));

        ShowShelf(shelf);
    }
}
