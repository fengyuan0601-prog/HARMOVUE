// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace LocalMedia;

internal sealed record VirtualShelfItem(string Id, string Title, string Detail,
    object? Tag = null, string Glyph = UiTheme.Music, double Progress = 0);

// A single HWND represents the entire shelf. Requests are scoped to the
// visible items, while completed pictures survive scrolling and navigation.
internal sealed partial class VirtualMediaShelf : GlassCanvas
{
    const int CacheLimit = 64;
    IReadOnlyList<VirtualShelfItem> items = [];
    readonly Dictionary<int, Bitmap?> covers = [];
    readonly Dictionary<int, CancellationTokenSource> requested = [];
    readonly HashSet<int> reload = [];
    readonly Dictionary<string, (string Text, Color? Color)> details = new(StringComparer.Ordinal);
    bool videoMode, arranging, disposed, initialized;
    float uiScale = 1;
    int columns = 1, edge = 200, imageHeight = 200, rowHeight = 290, gap = 28, selected = -1, hot = -1;
    int generation, contentHeight;
    Control? footer;
    Font? titleFont, detailFont, glyphFont, badgeFont;

    public VirtualMediaShelf()
    {
        AutoScroll = true; TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "媒体封面";
        SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
        initialized = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool VideoMode { get => videoMode; set { if (videoMode == value) return; videoMode = value; ResetFonts(); ArrangeShelf(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float UiScale { get => uiScale; set { float next = Math.Clamp(value, .5f, 4); if (Math.Abs(next - uiScale) < .001f) return; uiScale = next; ArrangeShelf(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<VirtualShelfItem, CancellationToken, Task<Bitmap?>>? CoverLoader { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<VirtualShelfItem>? ItemClick { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<VirtualShelfItem>? ItemDoubleClick { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<VirtualShelfItem, Keys>? ItemActivate { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<VirtualShelfItem, Point>? ItemContextMenu { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Control? Footer
    {
        get => footer;
        set { if (ReferenceEquals(footer, value)) return; if (footer != null && footer.Parent == this) Controls.Remove(footer); footer = value; if (value != null && value.Parent != this) Controls.Add(value); ArrangeShelf(); }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex { get => selected; set => SelectItem(value, true); }
    internal void SelectWithoutScrolling(int index) => SelectItem(index, false);

    internal void AlignAnchor(int top, int topOffset)
    {
        int y = GetItemBounds(top).Top - AutoScrollPosition.Y;
        AutoScrollPosition = new Point(0, Math.Max(0, y - topOffset));
    }

    internal void RestoreViewport(int index, int top, int topOffset, bool reveal = false)
    {
        if (index < 0 || index >= items.Count) return;
        bool anchored = (uint)top < (uint)items.Count;
        if (anchored) AlignAnchor(top, topOffset);
        // A transport bar can shorten the viewport while playing. Keep the
        // saved offset on passive refresh, reveal the selection on return.
        SelectItem(index, reveal || !anchored);
    }

    internal event Action? ViewportScrolled;
    public int ContentHeight => contentHeight;
    internal IReadOnlyList<VirtualShelfItem> Items => items;
    public int ItemCount => items.Count;
    public int CoverCacheCount => covers.Count;
    public int PendingCoverCount => requested.Count;
    public int LastPaintedItemCount { get; private set; }
    public IReadOnlyList<int> VisibleItemIndices => VisibleIndices();

    public void SetItems(IReadOnlyList<VirtualShelfItem> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ResetCoverFeedback();
        RestartCoverRequests();
        foreach (var image in covers.Values) image?.Dispose();
        covers.Clear(); reload.Clear(); details.Clear();
        items = value.ToArray(); selected = -1; hot = -1;
        AutoScrollPosition = Point.Empty;
        ArrangeShelf();
        AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
    }

    public void UpdateDetail(string id, string text, Color? color = null)
    {
        if (disposed) return;
        details[id] = (text, color);
        foreach (int index in VisibleIndices()) if (items[index].Id == id) Invalidate(GetItemBounds(index));
    }

    internal void RefreshCovers(Predicate<VirtualShelfItem> predicate)
    {
        if (disposed) return;
        for (int index = 0; index < items.Count; index++)
            if (predicate(items[index]) && (covers.ContainsKey(index) || requested.ContainsKey(index))) reload.Add(index);
        PumpCovers();
    }

    int P(float value) => Math.Max(1, (int)Math.Round(value * uiScale));
    // Room for the keyboard focus ring (and its gap) left of the first column.
    int FocusMargin => (int)Math.Ceiling(UiTheme.FocusInset(uiScale)) + P(LabelPad);
    const float LabelPad = 5;

    public void ArrangeShelf()
    {
        if (arranging || disposed || IsDisposed) return;
        arranging = true;
        try
        {
            int width = Math.Max(P(120), ClientSize.Width - P(videoMode ? 20 : 24) - FocusMargin);
            gap = P(videoMode ? 24 : 28);
            columns = videoMode ? Math.Clamp((width + gap) / P(224), 1, 5) : Math.Clamp((width + gap) / (P(176) + gap), 1, 6);
            edge = Math.Max(P(60), Math.Min(P(videoMode ? 260 : 200), (width - (columns - 1) * gap) / columns));
            imageHeight = videoMode ? Math.Max(1, edge * 9 / 16) : edge;
            rowHeight = imageHeight + P(videoMode ? 82 : 90);
            int rows = (items.Count + columns - 1) / columns;
            contentHeight = rows == 0 ? P(12) : P(12) + rows * rowHeight - (videoMode ? 0 : P(32));
            int footerHeight = footer == null ? 0 : P(54);
            Size minimum = new(0, contentHeight + footerHeight);
            if (AutoScrollMinSize != minimum) AutoScrollMinSize = minimum;
            if (footer != null)
                footer.SetBounds(AutoScrollPosition.X + FocusMargin, AutoScrollPosition.Y + contentHeight, P(220), P(42));
        }
        finally { arranging = false; }
        Invalidate();
        if (IsHandleCreated) PumpCovers();
    }

    public Rectangle GetItemBounds(int index)
    {
        if (index < 0 || index >= items.Count) return Rectangle.Empty;
        return new Rectangle(AutoScrollPosition.X + FocusMargin + index % columns * (edge + gap),
            AutoScrollPosition.Y + P(12) + index / columns * rowHeight, edge, imageHeight + P(58));
    }

    int[] VisibleIndices()
    {
        if (disposed || items.Count == 0 || ClientSize.Height <= 0 || ClientSize.Width <= 0) return [];
        int firstRow = Math.Max(0, (-AutoScrollPosition.Y - P(12)) / Math.Max(1, rowHeight));
        int lastRow = Math.Max(firstRow, (-AutoScrollPosition.Y + ClientSize.Height - P(12)) / Math.Max(1, rowHeight));
        int start = Math.Min(items.Count, firstRow * columns), end = Math.Min(items.Count, (lastRow + 1) * columns);
        var visible = new List<int>(Math.Max(0, end - start));
        for (int index = start; index < end; index++) if (GetItemBounds(index).IntersectsWith(ClientRectangle)) visible.Add(index);
        return visible.ToArray();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); if (initialized) ResetCoverFeedback(); ArrangeShelf(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ArrangeShelf(); }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!initialized || disposed) return;
        if (!Visible)
        {
            // A parked page keeps completed artwork, but must not compete
            // with the foreground shelf for disk/thumbnail worker slots.
            RestartCoverRequests(); ResetCoverFeedback();
            return;
        }
        // Missing artwork may now be available (for example a reconnected
        // media drive). Retry missing covers as they come into view.
        foreach (int index in covers.Where(pair => pair.Value == null).Select(pair => pair.Key).ToArray())
            covers.Remove(index);
        Invalidate(); PumpCovers();
    }

    void RestartCoverRequests()
    {
        generation++;
        foreach (var (index, request) in requested.ToArray())
        {
            if (covers.ContainsKey(index)) reload.Add(index);
            request.Cancel();
        }
        requested.Clear();
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ResetFonts(); }
    void ResetFonts() { titleFont?.Dispose(); detailFont?.Dispose(); glyphFont?.Dispose(); badgeFont?.Dispose(); titleFont = detailFont = glyphFont = badgeFont = null; Invalidate(); }
    protected override void OnScroll(ScrollEventArgs e) { ResetCoverFeedback(); base.OnScroll(e); ViewportScrolled?.Invoke(); PumpCovers(); AccessibilityNotifyClients(AccessibleEvents.Reorder, -1); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var before = AutoScrollPosition;
        ResetCoverFeedback();
        base.OnMouseWheel(e);
        if (before != AutoScrollPosition) ViewportScrolled?.Invoke();
        PumpCovers();
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (selected < 0 && items.Count > 0) SelectItem(0, false); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var measurement = UiPerformance.MeasurePaint("paint_virtual_shelf");
        base.OnPaint(e);
        float fontScale = UiTheme.FontScale;
        titleFont ??= new Font(Font.FontFamily, (videoMode ? UiTheme.TypeScale.Body : UiTheme.TypeScale.Emphasis) * fontScale, videoMode ? FontStyle.Regular : FontStyle.Bold);
        detailFont ??= new Font(Font.FontFamily, UiTheme.TypeScale.Label * fontScale, FontStyle.Regular);
        glyphFont ??= new Font(UiTheme.IconFamily, (videoMode ? 25 : UiTheme.TypeScale.GlyphHero) * fontScale, FontStyle.Regular);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int drawn = 0;
        foreach (int index in VisibleIndices())
        {
            Rectangle bounds = GetItemBounds(index);
            if (!bounds.IntersectsWith(e.ClipRectangle)) continue;
            PaintItem(e.Graphics, index, bounds); drawn++;
        }
        LastPaintedItemCount = drawn;
        PumpCovers();
    }

    void PaintItem(Graphics graphics, int index, Rectangle bounds)
    {
        VirtualShelfItem item = items[index];
        var cover = CoverBounds(bounds);
        var state = graphics.Save();
        using (var rounded = UiTheme.Round(cover, UiTheme.Corner.Cover * uiScale))
        {
            graphics.SetClip(rounded, CombineMode.Intersect);
            using var background = new LinearGradientBrush(cover, UiTheme.Elevated, UiTheme.Surface, 120f);
            graphics.FillRectangle(background, cover);
            if (covers.TryGetValue(index, out var image) && image != null)
            {
                float scale = Math.Min(cover.Width / (float)image.Width, cover.Height / (float)image.Height);
                float width = image.Width * scale, height = image.Height * scale;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(image, cover.Left + (cover.Width - width) / 2, cover.Top + (cover.Height - height) / 2, width, height);
            }
            else
            {
                using var centred = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString(item.Glyph, glyphFont!, UiTheme.SharedBrush(UiTheme.Muted), cover, centred);
            }
            if (double.IsFinite(item.Progress) && item.Progress > 0)
            {
                int height = P(2);
                using var track = new SolidBrush(UiTheme.Track); using var fill = new SolidBrush(UiTheme.Ink);
                graphics.FillRectangle(track, cover.Left, cover.Bottom - height, cover.Width, height);
                graphics.FillRectangle(fill, cover.Left, cover.Bottom - height, (float)(cover.Width * Math.Clamp(item.Progress, 0, 1)), height);
            }
            graphics.Restore(state);
            if (!videoMode && (index == hot || index == selected && Focused) || videoMode && !UseLocalRim && index == hot)
            {
                using var rim = new Pen(Color.FromArgb(UiTheme.IsLight ? 95 : 65, UiTheme.Ink), Math.Max(1, uiScale));
                graphics.DrawPath(rim, rounded);
            }
        }
        if (videoMode) PaintCoverFeedback(graphics, index, item, cover);
        var title = new Rectangle(bounds.Left, cover.Bottom + P(videoMode ? 10 : 11), edge, P(videoMode ? 25 : 24));
        var detail = new Rectangle(bounds.Left, cover.Bottom + P(videoMode ? 36 : 37), edge, P(videoMode ? 22 : 21));
        // GDI+ text keeps its alpha on the Acrylic surface (GDI text does not),
        // so titles stay crisp in the light theme. Typographic layout starts
        // the first glyph exactly at the cover's left edge.
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(item.Title, titleFont!, UiTheme.SharedBrush(UiTheme.Ink), title, LabelFormat);
        var text = details.TryGetValue(item.Id, out var changed) ? changed.Text : item.Detail;
        graphics.DrawString(text, detailFont!, UiTheme.SharedBrush(UiTheme.HighContrast ? UiTheme.Ink : changed.Color ?? UiTheme.Muted), detail, LabelFormat);
        // Keyboard focus: the shared ring, outset from the labels with a gap
        // so it never touches the first glyph. Selection without keyboard cues
        // is shown on the artwork (rim or cover outline) instead.
        if (index == selected && Focused && ShowFocusCues)
        {
            var labels = RectangleF.Union(title, detail);
            labels.Inflate(P(LabelPad), -P(1));
            UiTheme.FocusRing(graphics, labels, UiTheme.Corner.Small * uiScale, uiScale);
        }
    }

    static readonly StringFormat LabelFormat = CreateLabelFormat();
    static StringFormat CreateLabelFormat()
    {
        var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.LineAlignment = StringAlignment.Center;
        format.Trimming = StringTrimming.EllipsisCharacter;
        format.FormatFlags |= StringFormatFlags.NoWrap;
        format.FormatFlags &= ~StringFormatFlags.LineLimit;
        return format;
    }

    int HitIndex(Point point)
    {
        if (!ClientRectangle.Contains(point)) return -1;
        int x = point.X - AutoScrollPosition.X - FocusMargin, y = point.Y - AutoScrollPosition.Y - P(12);
        if (x < 0 || y < 0) return -1;
        int column = x / Math.Max(1, edge + gap), row = y / Math.Max(1, rowHeight);
        int index = row * columns + column;
        return column < columns && index < items.Count && GetItemBounds(index).Contains(point) ? index : -1;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (videoMode && IsTouchMouseMessage()) return;
        int index = HitIndex(e.Location);
        if (pressed >= 0 && index != pressed) SetPressed(-1);
        TrackPointer(index, e.Location);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        TrackPointer(-1, Point.Empty);
        SetPressed(-1);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        Focus();
        int index = HitIndex(e.Location);
        if (index < 0) return;
        if (videoMode && e.Button == MouseButtons.Left)
        {
            if (IsTouchMouseMessage()) ResetCoverFeedback();
            SetPressed(index);
        }
        SelectItem(index, false);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        SetPressed(-1);
        base.OnMouseUp(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) SetPressed(-1);
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        // Workers for this handle can no longer post back. Retire them by
        // generation so outstanding work is released and a recreated handle
        // resumes loading artwork for the page.
        if (!disposed) { ResetCoverFeedback(); RestartCoverRequests(); }
        base.OnHandleDestroyed(e);
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e); int index = HitIndex(e.Location); if (index < 0) return;
        if (e.Button == MouseButtons.Right) ItemContextMenu?.Invoke(items[index], e.Location);
        else if (e.Button == MouseButtons.Left) ItemClick?.Invoke(items[index]);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); int index = HitIndex(e.Location); if (e.Button == MouseButtons.Left && index >= 0) ItemDoubleClick?.Invoke(items[index]); }
    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown or Keys.Enter or Keys.Space || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int next = selected < 0 ? 0 : selected;
        switch (e.KeyCode)
        {
            case Keys.Left: next--; break;
            case Keys.Right: next++; break;
            case Keys.Up: next -= columns; break;
            case Keys.Down: next += columns; break;
            case Keys.Home: next = 0; break;
            case Keys.End: next = items.Count - 1; break;
            case Keys.PageUp: next -= Math.Max(1, ClientSize.Height / rowHeight) * columns; break;
            case Keys.PageDown: next += Math.Max(1, ClientSize.Height / rowHeight) * columns; break;
            case Keys.Enter:
            case Keys.Space:
                if (selected >= 0 && selected < items.Count) ActivateItem(selected, e.KeyData);
                e.Handled = e.SuppressKeyPress = true; base.OnKeyDown(e); return;
            case Keys.Apps:
                if (selected >= 0) ItemContextMenu?.Invoke(items[selected], GetItemBounds(selected).Location);
                e.Handled = e.SuppressKeyPress = true; base.OnKeyDown(e); return;
            case Keys.F10 when e.Shift:
                if (selected >= 0) ItemContextMenu?.Invoke(items[selected], GetItemBounds(selected).Location);
                e.Handled = e.SuppressKeyPress = true; base.OnKeyDown(e); return;
            default: base.OnKeyDown(e); return;
        }
        if (items.Count > 0) SelectItem(Math.Clamp(next, 0, items.Count - 1), true);
        e.Handled = e.SuppressKeyPress = true; base.OnKeyDown(e);
    }
    void ActivateItem(int index, Keys keys)
    {
        if (ItemActivate != null) ItemActivate(items[index], keys);
        else if (ItemDoubleClick != null) ItemDoubleClick(items[index]); else ItemClick?.Invoke(items[index]);
    }
    void SelectItem(int index, bool scroll)
    {
        int next = items.Count == 0 ? -1 : Math.Clamp(index, 0, items.Count - 1);
        int previous = selected; selected = next;
        if (scroll && next >= 0)
        {
            Rectangle bounds = GetItemBounds(next); int y = -AutoScrollPosition.Y;
            int inset = Math.Clamp((ClientSize.Height - bounds.Height) / 2, 0, P(6));
            if (bounds.Top < 0 || bounds.Height > ClientSize.Height) y += bounds.Top - inset;
            else if (bounds.Bottom > ClientSize.Height) y += bounds.Bottom - ClientSize.Height + inset;
            if (y != -AutoScrollPosition.Y) ResetCoverFeedback();
            AutoScrollPosition = new Point(0, Math.Max(0, y));
        }
        if (previous >= 0) Invalidate(GetItemBounds(previous)); if (next >= 0) Invalidate(GetItemBounds(next));
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, -1);
        PumpCovers();
    }

    void PumpCovers()
    {
        if (disposed || !Visible || !IsHandleCreated || CoverLoader is not { } loader) return;
        var visible = VisibleIndices();
        foreach (var (index, request) in requested.ToArray())
        {
            if (visible.Contains(index) && !reload.Contains(index)) continue;
            requested.Remove(index);
            if (covers.ContainsKey(index)) reload.Add(index);
            request.Cancel();
        }
        foreach (int index in visible)
        {
            if (requested.ContainsKey(index) || covers.ContainsKey(index) && !reload.Contains(index)) continue;
            reload.Remove(index);
            var request = new CancellationTokenSource();
            requested[index] = request;
            _ = Load(index, request, loader);
        }
    }

    // Request ownership and all bitmaps live on the UI thread. Only the
    // visible window is queued. FileProbePool bounds native I/O across pages.
    async Task Load(int index, CancellationTokenSource request, Func<VirtualShelfItem, CancellationToken, Task<Bitmap?>> loader)
    {
        Bitmap? image = null;
        try
        {
            image = await loader(items[index], request.Token);
            if (request.IsCancellationRequested || disposed) return;
            if (covers.Remove(index, out var previous)) previous?.Dispose();
            covers[index] = image; image = null;
            Invalidate(GetItemBounds(index));
            if (covers.Count > CacheLimit)
                foreach (int old in covers.Keys.Where(i => !ClientRectangle.IntersectsWith(GetItemBounds(i))).Take(covers.Count - CacheLimit).ToArray())
                    if (covers.Remove(old, out var evicted)) evicted?.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { UiPerformance.Record("cover_failure", 0, error.GetType().Name); }
        finally
        {
            if (requested.GetValueOrDefault(index) == request) requested.Remove(index);
            request.Dispose();
            image?.Dispose();
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new ShelfAccessibility(this);
    sealed class ShelfAccessibility(VirtualMediaShelf owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.List;
        bool FooterVisible => owner.footer is { IsDisposed: false, Visible: true } && owner.footer.Bounds.IntersectsWith(owner.ClientRectangle);
        public override int GetChildCount() => owner.VisibleIndices().Length + (FooterVisible ? 1 : 0);
        public override AccessibleObject? GetChild(int index) { var visible = owner.VisibleIndices(); return index >= 0 && index < visible.Length ? new ItemAccessibility(owner, this, visible[index]) : index == visible.Length && FooterVisible ? owner.footer!.AccessibilityObject : null; }
        public override AccessibleObject? GetFocused() => owner.Focused && owner.selected >= 0 ? new ItemAccessibility(owner, this, owner.selected) : null;
        public override AccessibleObject? GetSelected() => owner.selected >= 0 ? new ItemAccessibility(owner, this, owner.selected) : null;
        public override AccessibleObject? HitTest(int x, int y) { int index = owner.IsHandleCreated ? owner.HitIndex(owner.PointToClient(new Point(x, y))) : -1; return index >= 0 ? new ItemAccessibility(owner, this, index) : base.HitTest(x, y); }
    }
    sealed class ItemAccessibility(VirtualMediaShelf owner, AccessibleObject parent, int index) : AccessibleObject
    {
        readonly int revision = owner.generation;
        bool Valid => !owner.disposed && owner.generation == revision && index >= 0 && index < owner.items.Count;
        public override string? Name { get => Valid ? owner.items[index].Title : ""; set { } }
        public override string? Description => Valid ? (owner.details.TryGetValue(owner.items[index].Id, out var status) ? status.Text : owner.items[index].Detail) + (owner.items[index].Id == owner.playingId ? " · 播放中" : "") : "";
        public override AccessibleRole Role => AccessibleRole.ListItem;
        public override AccessibleObject? Parent => parent;
        public override Rectangle Bounds => Valid && owner.IsHandleCreated ? owner.RectangleToScreen(Rectangle.Intersect(owner.GetItemBounds(index), owner.ClientRectangle)) : Rectangle.Empty;
        public override string? DefaultAction => "打开";
        public override AccessibleStates State => !Valid ? AccessibleStates.Unavailable : AccessibleStates.Focusable | AccessibleStates.Selectable | (owner.selected == index ? AccessibleStates.Selected : 0) | (owner.Focused && owner.selected == index ? AccessibleStates.Focused : 0) | (!owner.GetItemBounds(index).IntersectsWith(owner.ClientRectangle) ? AccessibleStates.Offscreen : 0);
        public override void DoDefaultAction() => Dispatch(() => { owner.SelectItem(index, true); owner.ActivateItem(index, Keys.Enter); });
        public override void Select(AccessibleSelection flags) => Dispatch(() => { if ((flags & AccessibleSelection.TakeFocus) != 0) owner.Focus(); owner.SelectItem(index, true); });
        void Dispatch(Action action) { if (!Valid || !owner.IsHandleCreated) return; try { if (owner.InvokeRequired) owner.BeginInvoke(action); else action(); } catch (InvalidOperationException) { } }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            RestartCoverRequests();
            rimFade?.Dispose();
            foreach (var image in covers.Values) image?.Dispose(); covers.Clear();
            titleFont?.Dispose(); detailFont?.Dispose(); glyphFont?.Dispose(); badgeFont?.Dispose(); titleFont = detailFont = glyphFont = badgeFont = null;
            items = []; details.Clear(); selected = hot = -1;
            ItemClick = ItemDoubleClick = null; ItemActivate = null; ItemContextMenu = null; CoverLoader = null;
        }
        base.Dispose(disposing);
    }
}
