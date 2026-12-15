// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;

namespace LocalMedia;

internal sealed class DownloadJob(OnlineTrack track)
{
    internal readonly OnlineTrack Track = track;
    internal CancellationTokenSource? Cancellation;
    internal Task? Work;
    internal Transfer Transfer;
    internal string? Failure;
    internal Media? Local;
    internal bool Active => Cancellation != null;
    internal string Caption => Local != null ? "已下载" : Failure ?? (Cancellation?.IsCancellationRequested == true ? "取消中"
        : Transfer.Verifying ? "正在校验" : Transfer.Bytes == 0 ? "等待下载" :
        Transfer.Length > 0 ? $"{Math.Min(99, Transfer.Bytes * 100 / Transfer.Length)}%" : $"{Transfer.Bytes / 1048576d:F1} MB");
    internal string Detail => Active && Transfer.BytesPerSecond > 0 && !Transfer.Verifying
        ? $"{Transfer.BytesPerSecond / 1048576d:F2} MB/s" : Caption;
}

internal sealed class OnlineTrackGrid : GlassDataGridView
{
    internal enum Part { Track, Source, Format, Duration, Play, Download, More }
    internal Action<OnlineTrack, Part, Point>? Execute;
    internal Func<OnlineTrack, DownloadJob?> Job = _ => null;
    internal IReadOnlyList<OnlineTrack> Items = [];
    internal string? Playing;
    internal double PlayingDuration;
    internal Func<OnlineTrack, Bitmap?> AlbumCover = _ => null;
    internal bool InDownloads, Paused, Buffering;
    int hoverRow = -1, hoverCol = -1;
    string? pressedTrack;
    readonly Dictionary<int, Bitmap> discs = [];
    int coverSize;

    internal OnlineTrackGrid()
    {
        // Present the complete row in one pass. In particular the artwork,
        // title and actions must not tear while progress changes.
        DoubleBuffered = true;
        AccessibleName = "在线音乐列表";
        BackgroundColor = UiTheme.Glass;
        BorderStyle = BorderStyle.None;
        CellBorderStyle = DataGridViewCellBorderStyle.None;
        RowHeadersVisible = ColumnHeadersVisible = AllowUserToAddRows = AllowUserToDeleteRows =
            AllowUserToResizeRows = AllowUserToResizeColumns = MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        VirtualMode = ReadOnly = true;
        ScrollBars = ScrollBars.Vertical;
        DefaultCellStyle = new() { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink,
            SelectionBackColor = UiTheme.AccentSoft, SelectionForeColor = UiTheme.SelectionInk };
        foreach (string title in new[] { "歌曲和歌手", "来源", "格式", "时长", "播放", "下载", "更多" })
        {
            Columns.Add(new GlassGridTextColumn
            {
                HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = 2,
                AutoSizeMode = Columns.Count == 0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
            });
        }
        CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex < (uint)Items.Count) e.Value = Label(Items[e.RowIndex], (Part)e.ColumnIndex);
        };
        CellToolTipTextNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= (uint)Items.Count) return;
            var t = Items[e.RowIndex];
            e.ToolTipText = (Part)e.ColumnIndex switch
            {
                Part.Track => t.Label + (t.Album != "" ? "\n" + t.Album : ""),
                Part.Source => t.Credit,
                Part.Play when !t.CanPlay && Job(t)?.Local == null && t.Availability != "" => t.Availability,
                Part.Play => Label(t, Part.Play) + " · " + t.Title,
                Part.Download when Job(t)?.Local != null => "打开所在文件夹",
                Part.Download when !t.Download && t.Availability != "" => t.Availability,
                Part.Download => Job(t)?.Failure ?? (!t.Download ? "这首歌未开放下载" : Job(t)?.Active == true
                    ? Label(t, Part.Download) : "下载 " + t.SaveFormat + (OnlineMusic.DynamicSource(t.Source) ? " 音频" : " 原文件")),
                Part.More => "来源与更多操作",
                _ => ""
            };
        };
        CellMouseEnter += (_, e) =>
        {
            hoverRow = e.RowIndex; hoverCol = e.ColumnIndex;
            Cursor = e.ColumnIndex >= (int)Part.Play ? Cursors.Hand : Cursors.Default;
            if (hoverRow >= 0) InvalidateRow(hoverRow);
        };
        CellMouseLeave += (_, e) =>
        {
            hoverRow = hoverCol = -1;
            if ((uint)e.RowIndex < (uint)RowCount) InvalidateRow(e.RowIndex);
        };
        CellMouseDown += (_, e) => pressedTrack = (uint)e.RowIndex < (uint)Items.Count ? Items[e.RowIndex].Key : null;
        CellMouseClick += (_, e) =>
        {
            if ((uint)e.RowIndex >= (uint)Items.Count || e.ColumnIndex < 0) return;
            if (pressedTrack != Items[e.RowIndex].Key) return;
            var part = e.Button == MouseButtons.Right ? Part.More : (Part)e.ColumnIndex;
            if (part >= Part.Play && e.Button is MouseButtons.Left or MouseButtons.Right)
                Execute?.Invoke(Items[e.RowIndex], part, PointToClient(MousePosition));
        };
        CellMouseDoubleClick += (_, e) =>
        {
            if ((uint)e.RowIndex < (uint)Items.Count && pressedTrack == Items[e.RowIndex].Key && e.Button == MouseButtons.Left && e.ColumnIndex < (int)Part.Play)
                Execute?.Invoke(Items[e.RowIndex], Part.Play, Point.Empty);
        };
        // DataGridView repaints only the keyboard cell when it loses focus.
        // Our color changes across the entire row, including the action cells.
        void RepaintSelection(object? sender, EventArgs args)
        {
            if (CurrentCell is { RowIndex: >= 0 } cell && cell.RowIndex < RowCount) InvalidateRow(cell.RowIndex);
        }
        GotFocus += RepaintSelection;
        LostFocus += RepaintSelection;
        Resize += (_, _) => SizeColumns();
    }

    internal void SizeColumns()
    {
        if (Columns.Count != 7 || ClientSize.Width <= 0) return;
        float s = DeviceDpi / 96f;
        int P(int n) => (int)Math.Round(n * s);
        int height = P(68);
        if (RowTemplate.Height != height)
        {
            RowTemplate.Height = height;
            for (int i = 0; i < RowCount; i++) Rows[i].Height = height;
        }
        int w = (int)(ClientSize.Width / s);
        void Column(Part part, int width, bool visible)
        {
            var col = Columns[(int)part];
            if (col.Visible != visible) col.Visible = visible;
            if (visible && col.Width != P(width)) col.Width = P(width);
        }
        Column(Part.More, 42, true);
        Column(Part.Download, 92, true);
        Column(Part.Play, 64, true);
        Column(Part.Duration, 70, w >= 670);
        Column(Part.Format, InDownloads ? 136 : 100, w >= 595);
        Column(Part.Source, w < 880 ? 135 : 155, w >= 750);
    }

    internal void RefreshTrack(string key)
    {
        for (int i = 0; i < Items.Count; i++)
            if (Items[i].Key == key) { InvalidateRow(i); return; }
    }

    internal void Replace(IReadOnlyList<OnlineTrack> items, bool downloads, bool reset)
    {
        bool preserve = !reset && (ContainsFocus || FirstDisplayedScrollingRowIndex > 0);
        string? anchor = preserve && CurrentCell?.RowIndex is int row && (uint)row < (uint)Items.Count ? Items[row].Key : null;
        Items = items;
        InDownloads = downloads;
        if (RowCount != items.Count) RowCount = items.Count;
        if (items.Count > 0)
        {
            int target = anchor == null ? 0 : Math.Max(0, items.ToList().FindIndex(t => t.Key == anchor));
            if (reset || CurrentCell == null || CurrentCell.RowIndex != target) CurrentCell = Rows[target].Cells[0];
            if (!preserve) FirstDisplayedScrollingRowIndex = 0;
        }
        SizeColumns();
        Invalidate();
    }

    string Label(OnlineTrack t, Part part)
    {
        var job = Job(t);
        double duration = job?.Local?.Duration ?? (t.Key == Playing && PlayingDuration > 0 ? PlayingDuration : t.Duration);
        return part switch
        {
            Part.Track => t.Label,
            Part.Source => t.Credit,
            Part.Format => InDownloads && job != null ? job.Detail : t.SaveFormat != t.Format ? $"试听 {t.Format} · 下载 {t.SaveFormat}" : t.Format,
            Part.Duration => duration > 0 ? MainWindow.DurationText(duration) : "—",
            Part.Play => !t.CanPlay && job?.Local == null ? "不可播" : t.Key != Playing ? "播放" : Buffering ? "连接中" : Paused ? "继续播放" : "暂停",
            Part.Download => job?.Local != null ? (InDownloads ? "定位" : "已下载") : job?.Active == true ? InDownloads ? "取消" : job.Caption
                : job?.Failure != null ? "重试" : t.Download ? "下载" : t.CanPlay ? "仅播放" : "—",
            _ => "更多"
        };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (CurrentCell is { RowIndex: var row } cell && (uint)row < (uint)Items.Count)
        {
            Part? part = keyData switch
            {
                Keys.Enter => (Part)cell.ColumnIndex is Part.More or Part.Download ? (Part)cell.ColumnIndex : Part.Play,
                Keys.Control | Keys.D => Part.Download,
                Keys.Apps or (Keys.Shift | Keys.F10) => Part.More,
                _ => null
            };
            if (part != null)
            {
                var box = GetCellDisplayRectangle(cell.ColumnIndex, row, true);
                Execute?.Invoke(Items[row], part.Value, new Point(box.Left + 20, box.Bottom));
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if ((uint)e.RowIndex >= (uint)Items.Count || e.ColumnIndex < 0 || e.Graphics is not { } g)
        { base.OnCellPainting(e); return; }
        e.Handled = true;
        var track = Items[e.RowIndex];
        var part = (Part)e.ColumnIndex;
        var job = Job(track);
        bool hot = e.RowIndex == hoverRow, hover = hot && hoverCol == e.ColumnIndex;
        bool selected = CurrentCell?.RowIndex == e.RowIndex && Focused;
        bool active = track.Key == Playing;
        var area = e.CellBounds;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.SetClip(area, CombineMode.Intersect);
        float s = DeviceDpi / 96f;
        int P(float n) => (int)Math.Round(n * s);
        Color ink = selected ? UiTheme.SelectionInk : UiTheme.Ink;
        Color dim = selected && SystemInformation.HighContrast ? ink : UiTheme.Muted;
        Color signal = selected && SystemInformation.HighContrast ? ink : UiTheme.Signal;
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(UiTheme.SharedBrush(selected ? UiTheme.AccentSoft : hot ? UiTheme.Elevated : UiTheme.Glass), area);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        void TextAt(string text, Rectangle rect, float pt, Color color, bool bold = false, bool center = false)
        {
            if (rect.Width < 4) return;
            var font = UiTheme.SharedFont(Font.FontFamily.Name, pt * UiTheme.FontScale, bold ? FontStyle.Bold : FontStyle.Regular);
            TextRenderer.DrawText(g, text, font, rect, color, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping
                | (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }
        if (part == Part.Track)
        {
            int side = P(44), x = area.Left + P(12), y = area.Top + (area.Height - side) / 2;
            if (side != coverSize) { FlushDiscs(); coverSize = side; }
            int style = MusicPosters.Style(track.Key);
            if (!discs.TryGetValue(style, out var disc)) discs[style] = disc = MusicPosters.Cover(track.Key, side);
            if (AlbumCover(track) is { } cover)
            {
                var box = new Rectangle(x, y, side, side);
                var frame = g.Save();
                using var shape = UiTheme.Round(box, P(5));
                g.SetClip(shape, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(cover, box);
                g.Restore(frame);
            }
            else g.DrawImageUnscaled(disc, x, y);
            if (active) g.FillRectangle(UiTheme.SharedBrush(signal), area.X, y + P(7), P(3), side - P(14));
            x += side + P(14);
            var title = new Rectangle(x, area.Top + area.Height / 2 - P(23), area.Right - x - P(12), P(24));
            TextAt(track.Title, title, 10.8f, active ? signal : ink, true);
            string sub = track.ArtistLine == "" ? track.Provider : track.ArtistLine;
            if (!Columns[(int)Part.Source].Visible) sub = (OnlineMusic.DynamicSource(track.Source) ? track.Provider : track.Credit) + (track.ArtistLine != "" ? "  ·  " + track.ArtistLine : "");
            else if (track.Album.Length > 0 && track.Album != track.Title && track.Album != track.Provider) sub += "  ·  " + track.Album;
            if (track.Uploader != "" && track.Uploader.Replace(" ", "") != track.ArtistLine.Replace(" ", ""))
                sub += "  ·  上传者 " + track.Uploader;
            if (InDownloads && job?.Failure != null) sub = job.Failure;
            title.Offset(0, P(23));
            TextAt(sub, title, 9, dim);
            if (job is { Active: true, Transfer.Length: > 0 })
            {
                int length = (int)(Math.Max(0, area.Width - P(24)) * Math.Min(1, job.Transfer.Bytes / (double)job.Transfer.Length));
                g.FillRectangle(UiTheme.SharedBrush(signal), area.X + P(12), area.Bottom - P(3), length, P(2));
            }
        }
        else if (part == Part.Play)
        {
            string play = Label(track, part);
            if (play is "不可播" or "连接中") TextAt(play, area, 9, dim, center: true);
            else
            {
                int size = P(35);
                var circle = new Rectangle(area.Left + (area.Width - size) / 2, area.Top + (area.Height - size) / 2, size, size);
                if (hover || active) g.FillEllipse(UiTheme.SharedBrush(signal), circle);
                UiTheme.Glyph(g, play == "暂停" ? UiTheme.Pause : UiTheme.Play, circle, hover || active ? UiTheme.PrimaryInk : ink, 12);
            }
        }
        else if (part == Part.More) UiTheme.Glyph(g, UiTheme.More, area, hover ? signal : dim, 13);
        else if (part == Part.Download)
        {
            string label = Label(track, part);
            bool actionable = track.Download || job != null;
            if (label == "下载")
            {
                var box = Rectangle.Inflate(area, -P(4), -(area.Height - P(32)) / 2);
                using var shape = UiTheme.Round(box, P(12));
                g.FillPath(UiTheme.SharedBrush(hover ? signal : UiTheme.AccentSoft), shape);
                Color color = hover ? UiTheme.PrimaryInk : UiTheme.Signal;
                UiTheme.Glyph(g, "\uE896", new Rectangle(box.X + P(8), box.Y, P(22), box.Height), color, 10);
                TextAt(label, new Rectangle(box.X + P(34), box.Y, box.Width - P(36), box.Height), 9.5f, color);
            }
            else TextAt(label, area, 9.3f, actionable ? signal : dim, center: true);
        }
        else if (part == Part.Format && !InDownloads && track.Format != track.SaveFormat)
        {
            var top = new Rectangle(area.X, area.Y + area.Height / 2 - P(22), area.Width, P(22));
            TextAt("试听 " + track.Format, top, 9, dim, center: true);
            top.Offset(0, P(22));
            TextAt("下载 " + track.SaveFormat, top, 9, signal, center: true);
        }
        else if (part == Part.Source)
        {
            var top = new Rectangle(area.X, area.Y + area.Height / 2 - P(22), area.Width - P(4), P(23));
            TextAt(track.Provider, top, 9.5f, ink);
            top.Offset(0, P(22));
            string note = !InDownloads && track.Availability != "" ? track.Availability
                : OnlineMusic.DynamicSource(track.Source) ? "平台曲目" : track.License;
            TextAt(note, top, 8.5f, dim);
        }
        else TextAt(Label(track, part), Rectangle.Inflate(area, -P(3), 0), 9.2f,
            part == Part.Format && track.Format == "FLAC" && !InDownloads ? signal : dim, center: part != Part.Source);
        if (CurrentCell?.ColumnIndex == e.ColumnIndex && selected && ShowFocusCues)
            UiTheme.FocusRing(g, RectangleF.Inflate(area, -P(5), -P(5)), P(9), s);
        g.Restore(state);
    }

    void FlushDiscs() { foreach (var item in discs.Values) item.Dispose(); discs.Clear(); }
    protected override void Dispose(bool disposing) { if (disposing) FlushDiscs(); base.Dispose(disposing); }
}
