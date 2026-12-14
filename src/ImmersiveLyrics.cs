// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;

namespace LocalMedia;

// Synchronised lyrics drawn straight onto the page's glass: the background
// comes from GlassCanvas.PaintParent (no opaque plate), text uses GDI+ so
// it stays crisp on Acrylic. Present each scroll frame in one operation.
sealed class ImmersiveLyrics : Control
{
    readonly System.Windows.Forms.Timer motion = new() { Interval = UiTheme.Durations.Frame };
    readonly RichTextBox plain = new() { BorderStyle = BorderStyle.None, ReadOnly = true, DetectUrls = false, Dock = DockStyle.Fill };
    IReadOnlyList<(double Time, string Text)> lines = [];
    string message = "";
    int current = -1, cursor = -1, hover = -1;
    float center;
    bool follows = true;
    public event Action<double>? Jump;
    public event Action<bool>? Browsing;

    public ImmersiveLyrics()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        DoubleBuffered = true;
        BackColor = Color.Transparent;
        TabStop = true;
        AccessibleName = "同步歌词";
        AccessibleRole = AccessibleRole.List;
        plain.AccessibleName = "纯文本歌词";
        plain.Visible = false;
        Controls.Add(plain);
        motion.Tick += (_, _) =>
        {
            float distance = Math.Max(0, cursor) - center;
            if (Math.Abs(distance) < .025f || !Visible || !UiMotion.Enabled)
            {
                center = Math.Max(0, cursor); motion.Stop();
            }
            else center += distance * .22f;
            Invalidate();
        };
    }

    public void ShowContent(LyricsContent? content, string status)
    {
        motion.Stop();
        lines = content is null ? [] : content.Lines;
        message = status;
        current = cursor = hover = -1;
        Cursor = Cursors.Default;
        center = 0;
        follows = true;
        Browsing?.Invoke(false);
        // The native rich edit control cannot be transparent over Acrylic;
        // give it the opaque colour closest to the glass substrate.
        plain.BackColor = UiTheme.HighContrast ? SystemColors.Window : UiTheme.Glass;
        plain.ForeColor = UiTheme.Ink;
        plain.Font = Font;
        plain.Text = lines.Count == 0 && content is not null && status.Length == 0 ? content.Text : "";
        plain.Visible = plain.TextLength != 0;
        Invalidate();
    }

    public void UpdateTime(int index, bool animate)
    {
        if (current == index) return;
        current = index;
        if (follows) MoveTo(current, animate);
        else Invalidate();
        // Assistive technology hears the current line only while the lyrics
        // have focus; the playing page does not narrate every line otherwise.
        if (Focused && IsHandleCreated && (uint)current < (uint)lines.Count) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
    }

    public void Follow()
    {
        follows = true;
        Browsing?.Invoke(false);
        MoveTo(current, animate: true);
    }

    void MoveTo(int index, bool animate)
    {
        cursor = index;
        if (animate && Visible && UiMotion.Enabled && Math.Abs(Math.Max(0, cursor) - center) <= 8 && Math.Abs(Math.Max(0, cursor) - center) > .025f)
            motion.Start();
        else { center = Math.Max(0, index); motion.Stop(); Invalidate(); }
    }

    void Browse(int offset)
    {
        if (lines.Count == 0) return;
        follows = false;
        Browsing?.Invoke(true);
        MoveTo(Math.Clamp(cursor + offset, 0, lines.Count - 1), animate: true);
        if (Focused && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, -1);
    }

    int Row => Math.Max(28, (int)((Height * 96f / DeviceDpi < 230 ? 42 : 58) * DeviceDpi / 96f));
    protected override void OnMouseWheel(MouseEventArgs e) => Browse(e.Delta > 0 ? -2 : 2);
    int RowAt(int y) => (int)Math.Round(center + (y - ClientSize.Height / 2f) / Row);
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = RowAt(e.Y);
        int next = (uint)index < (uint)lines.Count ? index : -1;
        if (hover == next) return;
        hover = next; Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Cursor = Cursors.Default; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        int index = RowAt(e.Y);
        if ((uint)index < (uint)lines.Count) { Jump?.Invoke(lines[index].Time); Follow(); }
    }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Enter or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Up: Browse(-1); break;
            case Keys.Down: Browse(1); break;
            case Keys.PageUp: Browse(-4); break;
            case Keys.PageDown: Browse(4); break;
            case Keys.End: Follow(); break;
            case Keys.Enter when (uint)cursor < (uint)lines.Count: Jump?.Invoke(lines[cursor].Time); Follow(); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = e.SuppressKeyPress = true;
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) { motion.Stop(); center = Math.Max(0, cursor); } }
    protected override void OnPaintBackground(PaintEventArgs e) => GlassCanvas.PaintParent(this, e.Graphics);

    // Line emphasis. The current line uses the signal colour; neighbours fade with
    // distance but never below 4.5:1 within two lines of the current one, and
    // never below ~3:1 further away (measured on the glass substrate).
    internal static float Strength(int index, int current, float center)
    {
        if (index == current) return 1f;
        float distance = Math.Abs(index - center);
        return Math.Clamp(.96f - .10f * distance, .58f, .86f);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float s = DeviceDpi / 96f;
        bool highContrast = UiTheme.HighContrast;
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
        if (lines.Count == 0)
        {
            g.DrawString(message, Font, UiTheme.SharedBrush(UiTheme.Muted), ClientRectangle, format);
            return;
        }
        int row = Row, visible = Height / row / 2 + 2;
        int origin = (int)center;
        Font lead = UiTheme.SharedFont(Font.FontFamily.Name, Font.SizeInPoints * 1.1f, FontStyle.Bold);
        Color ink = UiTheme.Ink, glass = UiTheme.Glass;
        for (int i = Math.Max(0, origin - visible); i < Math.Min(lines.Count, origin + visible + 1); i++)
        {
            int y = (int)(Height / 2f + (i - center) * row - row / 2f);
            var bounds = new Rectangle(0, y, Width, row);
            float strength = Strength(i, current, center);
            Color foreground = highContrast ? i == current ? SystemColors.HighlightText : SystemColors.WindowText
                : i == current ? UiTheme.Signal : Color.FromArgb(
                (int)(glass.R + (ink.R - glass.R) * strength),
                (int)(glass.G + (ink.G - glass.G) * strength),
                (int)(glass.B + (ink.B - glass.B) * strength));
            var plate = RectangleF.Inflate(bounds, -UiTheme.FocusInset(s) - 4 * s, -3 * s);
            if (plate.Width > 0 && (highContrast && i == current || i == hover))
            {
                using var edge = UiTheme.Round(plate, UiTheme.Corner.Card * s);
                Color fill = highContrast ? i == current ? SystemColors.Highlight : SystemColors.Window
                    : Color.FromArgb(UiTheme.IsLight ? 14 : 10, UiTheme.Signal);
                g.FillPath(UiTheme.SharedBrush(fill), edge);
            }
            if (i == cursor && Focused && ShowFocusCues && plate.Width > 0) UiTheme.FocusRing(g, plate, UiTheme.Corner.Card * s, s);
            var text = Rectangle.Inflate(bounds, -(int)(16 * s), -(int)(3 * s));
            if (text.Width > 0) g.DrawString(lines[i].Text, i == current ? lead : Font, UiTheme.SharedBrush(foreground), text, format);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new LyricsAccessibility(this);
    sealed class LyricsAccessibility(ImmersiveLyrics owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.List;
        int Line => (uint)owner.cursor < (uint)owner.lines.Count ? owner.cursor : owner.current;
        // The value is the line under the keyboard cursor (or the current line).
        public override string? Value
        {
            get => (uint)Line < (uint)owner.lines.Count ? owner.lines[Line].Text : owner.plain.Visible ? "纯文本歌词" : owner.message;
            set { }
        }
        public override string? Description => owner.lines.Count == 0 ? null
            : $"第 {Math.Max(0, Line) + 1} 行，共 {owner.lines.Count} 行。上下方向键浏览，Enter 跳转到该行，End 回到当前";
    }

    protected override void Dispose(bool disposing) { if (disposing) { motion.Dispose(); } base.Dispose(disposing); }
}
