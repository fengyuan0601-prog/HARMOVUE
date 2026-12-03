// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    const int VideoPageSize = 60;
    readonly record struct VideoBrowseContext(string Mode, string Group, string Query, string Sort);
    readonly record struct VideoAnchor(string Item, string Top, int Offset);
    VideoBrowseContext? drawnVideoContext, rememberedVideoContext;
    VideoAnchor? coverAnchor, listAnchor, switchAnchor;
    bool restoreVideoFocus;
    string videoSort = "标题";
    string? detailId;
    Panel? videoDetails;
    string? videoListPlayingId;
    UiMotion? detailMotion;

    VideoBrowseContext VideoContext() => new(videoLibraryMode, group, search.Text.Trim(), videoSort);

    void RememberVideoBrowse()
    {
        if (drawnVideoContext == null) return;
        drawnVideoContext = null;
        if (cards is VirtualMediaShelf shelf)
        {
            var window = shelf.VisibleItemIndices;
            if (window.Count == 0) return;
            int start = videoShelfPage * VideoPageSize;
            int top = window[0];
            int selected = window.Contains(shelf.SelectedIndex) ? shelf.SelectedIndex : top;
            if (start + selected < visible.Count && start + top < visible.Count)
                coverAnchor = new(visible[start + selected].Id, visible[start + top].Id, shelf.GetItemBounds(top).Top);
        }
        else if (grid is { RowCount: > 0 } table)
        {
            int top = Math.Max(0, table.FirstDisplayedScrollingRowIndex);
            int selected = table.CurrentCell?.RowIndex ?? top;
            if (selected < 0 || selected >= table.RowCount || !table.Rows[selected].Displayed) selected = top;
            if (selected < visible.Count && top < visible.Count)
                listAnchor = new(visible[selected].Id, visible[top].Id, 0);
        }
    }

    void ToggleVideoView()
    {
        RememberVideoBrowse();
        switchAnchor = useCards ? coverAnchor : listAnchor;
        useCards = !useCards;
        restoreVideoFocus = true;
        Render();
    }

    void ChangeVideoSort(string sort)
    {
        if (sort == videoSort) return;
        RememberVideoBrowse();
        switchAnchor = useCards ? coverAnchor : listAnchor;
        videoSort = sort;
        Render();
    }

    void BeginVideoBrowse()
    {
        var context = VideoContext();
        if (rememberedVideoContext != context)
        {
            rememberedVideoContext = context;
            coverAnchor = listAnchor = null;
            detailId = null;
        }
        drawnVideoContext = context;
    }

    int VideoIndex(string? id) => id == null ? -1 : visible.FindIndex(m => m.Id == id);

    void FinishVideoBrowse(bool detailHadFocus)
    {
        if (drawnVideoContext == null) return;
        var anchor = switchAnchor ?? (useCards ? coverAnchor : listAnchor);
        int index = VideoIndex(anchor?.Item), top = switchAnchor != null ? -1 : VideoIndex(anchor?.Top);
        if (cards is VirtualMediaShelf shelf && index >= 0)
        {
            int start = videoShelfPage * VideoPageSize;
            if (index >= start && index < start + shelf.ItemCount)
                shelf.RestoreViewport(index - start, top >= start && top < start + shelf.ItemCount ? top - start : -1, anchor!.Value.Offset);
        }
        else if (grid is { RowCount: > 0 } table && index >= 0)
        {
            table.CurrentCell = table.Rows[index].Cells[0];
            if (top >= 0 && table.FirstDisplayedScrollingRowIndex != top)
                table.FirstDisplayedScrollingRowIndex = top;
        }
        switchAnchor = null;
        int detailIndex = VideoIndex(detailId);
        if (detailIndex >= 0)
            DisplayVideoDetails(visible[detailIndex], takeFocus: restoreVideoFocus || detailHadFocus, animate: false);
        if (restoreVideoFocus && videoDetails == null) ((Control?)cards ?? grid)?.Focus();
        restoreVideoFocus = false;
    }

    void SetVideoListPlaying(string? id)
    {
        if (videoListPlayingId == id) return;
        string? previous = videoListPlayingId;
        videoListPlayingId = id;
        if (page != "视频库" || grid == null) return;
        foreach (string? key in new[] { previous, id })
        {
            int row = VideoIndex(key);
            if (row >= 0 && row < grid.RowCount) grid.InvalidateRow(row);
        }
    }

    Media? SelectedVideo(bool inViewport = false)
    {
        int index;
        if (cards is VirtualMediaShelf shelf)
        {
            int selected = shelf.SelectedIndex;
            if (inViewport)
            {
                var displayed = shelf.VisibleItemIndices;
                if (displayed.Count == 0) return null;
                if (!displayed.Contains(selected)) selected = displayed[0];
            }
            index = selected < 0 ? -1 : videoShelfPage * VideoPageSize + selected;
        }
        else
        {
            index = grid?.CurrentCell?.RowIndex ?? -1;
            if (inViewport && grid is { } table && (index < 0 || !table.Rows[index].Displayed))
                index = table.FirstDisplayedScrollingRowIndex;
        }
        return index >= 0 && index < visible.Count ? visible[index] : inViewport ? null : visible.FirstOrDefault();
    }

    void ShowVideoDetails(Media media)
    {
        if (detailId == media.Id && videoDetails is { IsDisposed: false })
        {
            CloseVideoDetails(restoreFocus: true);
            return;
        }
        RemoveVideoDetails();
        detailId = media.Id;
        if (cards is VirtualMediaShelf shelf)
        {
            int selection = VideoIndex(media.Id) - videoShelfPage * VideoPageSize;
            if (selection >= 0 && selection < shelf.ItemCount) shelf.SelectWithoutScrolling(selection);
            shelf.ResetCoverFeedback();
        }
        else if (grid is { } table)
        {
            int row = VideoIndex(media.Id);
            if (row >= 0 && row < table.RowCount && table.Rows[row].Displayed && table.CurrentCell?.RowIndex != row)
                table.CurrentCell = table.Rows[row].Cells[0];
        }
        DisplayVideoDetails(media, takeFocus: true, animate: true);
    }

    void CloseVideoDetails(bool restoreFocus)
    {
        detailId = null;
        RemoveVideoDetails();
        if (restoreFocus) ((Control?)cards ?? grid)?.Focus();
    }

    void RemoveVideoDetails()
    {
        detailMotion?.Dispose();
        detailMotion = null;
        if (videoDetails == null) return;
        var previous = videoDetails;
        videoDetails = null;
        Release(previous);
    }

    Rectangle SelectedVideoBounds(Media media)
    {
        int row = VideoIndex(media.Id);
        if (row < 0) return Rectangle.Empty;
        Control? host = (Control?)cards ?? grid;
        if (host == null || !host.IsHandleCreated) return Rectangle.Empty;
        var bounds = host switch
        {
            VirtualMediaShelf shelf => shelf.GetItemBounds(row - videoShelfPage * VideoPageSize),
            DataGridView table when row < table.RowCount => table.GetRowDisplayRectangle(row, cutOverflow: true),
            _ => Rectangle.Empty
        };
        bounds = Rectangle.Intersect(host.ClientRectangle, bounds);
        if (bounds.Width <= 0 || bounds.Height <= 0) return Rectangle.Empty;
        return new Rectangle(content.PointToClient(host.PointToScreen(bounds.Location)), bounds.Size);
    }

    void DisplayVideoDetails(Media media, bool takeFocus, bool animate)
    {
        var source = SelectedVideoBounds(media);
        // A scroll that moves the anchor off screen leaves the browsing
        // viewport alone. The next explicit details action can open it again.
        if (source.IsEmpty) { detailId = null; return; }
        if (videoDetails != null) return;
        float scale = dpiReady ? dpiFactor : DeviceDpi / 96f;
        int P(float n) => (int)Math.Round(n * scale);
        Color fill = SystemInformation.HighContrast ? SystemColors.Window
            : UiTheme.IsLight ? Color.FromArgb(244, 246, 249) : Color.FromArgb(33, 37, 44);
        var panel = new GlassCanvas
        {
            BackColor = fill, AccessibleName = "视频详情", AccessibleRole = AccessibleRole.Pane
        };
        videoDetails = panel;
        var heading = Caption(media.Title, 14, bold: true);
        string dimensions = media.Width > 0 && media.Height > 0 ? $"{media.Width} × {media.Height}" : "";
        var meta = Caption(string.Join("  ·  ", new[] { DurationText(media.Duration), media.Watch, dimensions }.Where(x => x.Length > 0)), 10, UiTheme.Muted);
        var codec = Caption(string.Join("  ·  ", new[] { media.Codec, media.Category, media.Size > 0 ? $"{media.Size / 1048576d:N1} MB" : "" }.Where(x => x.Length > 0)), 10, UiTheme.Muted);
        var path = Caption(media.Path, 9, UiTheme.Muted);
        foreach (var label in new[] { heading, meta, codec, path })
        {
            label.BackColor = fill;
            if (SystemInformation.HighContrast) label.ForeColor = SystemColors.WindowText;
        }
        path.AccessibleName = media.Path;
        tips.SetToolTip(path, media.Path);
        var play = (UiButton)Button(media.Position > 0 ? "继续播放" : "播放", () => Play(media, media.Position > 0));
        play.Style = UiButtonStyle.Primary;
        var close = IconButton("关闭视频详情", "", () => CloseVideoDetails(restoreFocus: true));
        panel.Controls.AddRange([heading, meta, codec, path, play, close]);
        MarkScaled(panel);
        content.Controls.Add(panel);
        panel.BringToFront();

        int height = P(196), width = Math.Min(P(410), content.ClientSize.Width - P(16));
        if (width < P(170)) { CloseVideoDetails(false); return; }
        int right = Math.Max(P(8), content.ClientSize.Width - width - P(18));
        int x = cards == null ? right : source.Right + P(10);
        if (cards != null && x > right)
        {
            int left = source.Left - width - P(10);
            x = left >= P(8) ? left : Math.Max(P(8), Math.Min(source.X, right));
        }
        int headerBottom = libraryActionsCache.TryGetValue("视频库", out var actions) ? actions.Control.Bottom : 0;
        int alignedTop = cards == null ? source.Bottom + P(8) : source.Top;
        int y = Math.Clamp(alignedTop, headerBottom + P(4), Math.Max(headerBottom + P(4), content.ClientSize.Height - height - P(8)));
        var destination = new Rectangle(x, y, width, height);
        panel.Bounds = destination;
        using (var shape = UiTheme.Round(panel.ClientRectangle, P(14))) panel.Region = new Region(shape);
        panel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var rim = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : UiTheme.Border, P(1));
            using var shape = UiTheme.Round(Rectangle.Inflate(panel.ClientRectangle, -P(1), -P(1)), P(13));
            e.Graphics.DrawPath(rim, shape);
        };
        heading.SetBounds(P(16), P(12), width - P(66), P(32));
        close.SetBounds(width - P(49), P(10), P(36), P(36));
        meta.SetBounds(P(16), P(54), width - P(32), P(24));
        codec.SetBounds(P(16), P(78), width - P(32), P(24));
        path.SetBounds(P(16), P(106), width - P(32), P(25));
        play.SetBounds(P(16), P(143), P(112), P(36));
        if (takeFocus) play.Focus();
        if (animate)
        {
            int lift = Math.Clamp(destination.Y - source.Top, -P(12), P(12));
            if (lift == 0) lift = P(8);
            detailMotion = new UiMotion(panel, "video_details");
            detailMotion.Run(140, value => panel.Top = destination.Y - (int)Math.Round(lift * (1 - value)));
        }
    }
}
