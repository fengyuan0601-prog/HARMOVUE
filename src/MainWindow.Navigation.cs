// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// A back stack of browse locations: page, group (album, artist, folder,
// filter), library modes, shelf page and the first visible item. Alt+Left,
// Backspace (outside text fields), the mouse back button and the in-page
// "返回" button pop it. Leaving video playback returns to the location the
// video was started from.
public sealed partial class MainWindow
{
    sealed record NavEntry(string Page, string Group, string MusicMode, string VideoMode, int MusicPage, string? AnchorId, int AnchorOffset);
    readonly List<NavEntry> backStack = [];
    NavEntry? pendingAnchor, videoReturn;
    // Increments on every user navigation. Background work that finishes
    // later (playback preparation, scans) checks it before moving the user.
    int navigationVersion;
    readonly Dictionary<VirtualMediaShelf, IReadOnlyList<VirtualShelfItem>> shelfItems = [];

    static bool IsBrowsePage(string value) => value is "音乐库" or "视频库" or "收藏" or "首页" or "歌单与集合" or "设置" or "播放队列";

    NavEntry CaptureLocation()
    {
        string? anchor = null; int offset = 0;
        if (cards is VirtualMediaShelf { Visible: true, IsDisposed: false } shelf && shelfItems.TryGetValue(shelf, out var items))
        {
            var window = shelf.VisibleItemIndices;
            if (window.Count > 0 && window[0] < items.Count) { anchor = items[window[0]].Id; offset = shelf.GetItemBounds(window[0]).Top; }
        }
        else if (grid is { Visible: true, RowCount: > 0 } table && table.FirstDisplayedScrollingRowIndex is >= 0 and var row && row < visible.Count)
            anchor = visible[row].Id;
        return new NavEntry(page, group, libraryMode, videoLibraryMode, musicShelfPage, anchor, offset);
    }

    void PushLocation()
    {
        if (!IsBrowsePage(page)) return;
        PushEntry(CaptureLocation());
    }
    void PushEntry(NavEntry entry)
    {
        if (backStack.Count > 0 && backStack[^1] is var last && last.Page == entry.Page && last.Group == entry.Group
            && last.MusicMode == entry.MusicMode && last.VideoMode == entry.VideoMode) backStack[^1] = entry;
        else backStack.Add(entry);
        if (backStack.Count > 50) backStack.RemoveAt(0);
    }

    bool CanGoBack => backStack.Count > 0 || search.Text.Length > 0 || page is "正在播放" && player.Current?.Kind == "video";

    // Returns false when there is nowhere to go back to.
    bool GoBack()
    {
        if (search.Text.Length > 0) { ClearSearch(); return true; }
        if (immersiveVideo || page == "正在播放" && player.Current?.Kind == "video") { Navigate("视频库"); return true; }
        if (backStack.Count == 0) return false;
        var entry = backStack[^1]; backStack.RemoveAt(backStack.Count - 1);
        RestoreLocation(entry);
        return true;
    }

    void RestoreLocation(NavEntry entry)
    {
        navigationVersion++;
        if (immersiveVideo) ExitVideoPresentation();
        bool sameVideoContext = entry.Page == "视频库";
        page = entry.Page; group = entry.Group; libraryMode = entry.MusicMode; videoLibraryMode = entry.VideoMode;
        musicShelfPage = entry.MusicPage;
        if (page != "音乐库") albumPreview = null;
        detailId = null;
        // The video library keeps its own anchor for an unchanged context.
        if (sameVideoContext) restoreVideoFocus = true;
        pendingAnchor = entry.AnchorId != null && !sameVideoContext ? entry : null;
        if (page != "设置") settingsScrollY = 0;
        Render();
        if (page is "视频库" or "收藏" or "首页") RequestVideoFileCheck();
    }

    // After Render: put the first visible item of a restored location back.
    void ApplyPendingAnchor()
    {
        if (pendingAnchor is not { } entry) return;
        pendingAnchor = null;
        if (cards is VirtualMediaShelf shelf && shelfItems.TryGetValue(shelf, out var items))
        {
            int index = -1;
            for (int i = 0; i < items.Count; i++) if (items[i].Id == entry.AnchorId) { index = i; break; }
            if (index >= 0) { shelf.ArrangeShelf(); shelf.RestoreViewport(index, index, entry.AnchorOffset); }
        }
        else if (grid is { RowCount: > 0 } table)
        {
            int row = visible.FindIndex(m => m.Id == entry.AnchorId);
            if (row >= 0 && row < table.RowCount) table.FirstDisplayedScrollingRowIndex = row;
        }
    }

    // Where the user was when a video started, so leaving playback returns there.
    void RememberVideoReturn()
    {
        if (page == "正在播放" || immersiveVideo) return;
        videoReturn = IsBrowsePage(page) ? CaptureLocation() : null;
    }

    // Navigate("视频库") from the playing video goes back to its origin.
    bool TryReturnFromVideo(string destination)
    {
        if (destination != "视频库" || page != "正在播放" || videoReturn is not { } origin) return false;
        videoReturn = null;
        if (origin.Page == "视频库") return false; // The library restores its own anchor.
        RestoreLocation(origin);
        return true;
    }

    void ClearSearch()
    {
        if (search.Text.Length == 0) return;
        searchTimer.Stop();
        search.Text = "";
        searchTimer.Stop();
        RenderSearchEdit();
    }
}

public sealed partial class MainWindow
{
    // Library data changed underneath the current page (scan finished, file
    // status, relink, metadata). Rebuild only pages that show that data and
    // keep the user's place; never change the page itself.
    void RefreshCurrentPage()
    {
        if (shuttingDown || restoringLibrary || IsDisposed || immersiveVideo) return;
        switch (page)
        {
            case "正在播放": return; // Updates itself from playback events.
            case "播放队列": if (queuePageHost is { Visible: true }) UpdateQueuePage(); return;
            case "设置": Render(); return; // Restores its own scroll position.
        }
        if (page != "视频库" && pendingAnchor == null) pendingAnchor = CaptureLocation();
        string? selectedId = page != "视频库" && grid is { Visible: true, CurrentRow.Index: >= 0 and var row } && row < visible.Count ? visible[row].Id : null;
        bool hadFocus = grid?.ContainsFocus == true || cards?.ContainsFocus == true;
        Render();
        if (selectedId != null && grid is { RowCount: > 0 } table && visible.FindIndex(m => m.Id == selectedId) is >= 0 and var again && again < table.RowCount)
        {
            int first = table.FirstDisplayedScrollingRowIndex;
            table.CurrentCell = table.Rows[again].Cells[0];
            if (first >= 0 && first < table.RowCount) table.FirstDisplayedScrollingRowIndex = first;
        }
        if (hadFocus) (grid as Control ?? cards)?.Focus();
    }

    void AddToList(MediaList list, Media media)
    {
        string noun = list.Video ? "集合" : "歌单";
        if (list.Items.Contains(media.Id)) { ShowNotice(QueueNotice, $"“{media.Title}”已在{noun}“{list.Name}”中。", NoticeLevel.Info, seconds: 4); return; }
        list.Items.Add(media.Id); store.SaveState();
        ShowNotice(QueueNotice, $"已加入{noun}“{list.Name}”。", NoticeLevel.Info, seconds: 4);
    }
}
