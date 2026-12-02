// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

sealed class ImmersiveLyrics : Control
{
    readonly System.Windows.Forms.Timer motion = new() { Interval = 16 };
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
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleName = "同步歌词";
        plain.AccessibleName = "纯文本歌词";
        plain.Visible = false;
        Controls.Add(plain);
        motion.Tick += (_, _) =>
        {
            float distance = Math.Max(0, cursor) - center;
            if (Math.Abs(distance) < .025f || !Visible)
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
        current = cursor = -1;
        center = 0;
        follows = true;
        Browsing?.Invoke(false);
        plain.BackColor = UiTheme.Surface;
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
        if (animate && Visible && Math.Abs(Math.Max(0, cursor) - center) <= 8 && Math.Abs(Math.Max(0, cursor) - center) > .025f)
            motion.Start();
        else { center = Math.Max(0, index); motion.Stop(); Invalidate(); }
    }

    void Browse(int offset)
    {
        if (lines.Count == 0) return;
        follows = false;
        Browsing?.Invoke(true);
        MoveTo(Math.Clamp(cursor + offset, 0, lines.Count - 1), animate: true);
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
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
        if (lines.Count == 0)
        {
            using var ink = new SolidBrush(UiTheme.Muted);
            e.Graphics.DrawString(message, Font, ink, ClientRectangle, format);
            return;
        }
        int visible = Height / Row / 2 + 2;
        int origin = (int)center;
        for (int i = Math.Max(0, origin - visible); i < Math.Min(lines.Count, origin + visible + 1); i++)
        {
            int y = (int)(Height / 2f + (i - center) * Row - Row / 2f);
            var row = new Rectangle(0, y, Width, Row);
            float strength = i == current ? 1 : Math.Clamp(.72f - .115f * Math.Abs(i - center), .28f, .68f);
            Color ink = UiTheme.Ink;
            Color foreground = Color.FromArgb(
                (int)(BackColor.R + (ink.R - BackColor.R) * strength),
                (int)(BackColor.G + (ink.G - BackColor.G) * strength),
                (int)(BackColor.B + (ink.B - BackColor.B) * strength));
            if (i == current || i == hover)
            {
                using var fill = new SolidBrush(Color.FromArgb(i == current ? 15 : 10, UiTheme.Accent));
                var plate = Rectangle.Inflate(row, -8, -3);
                if (plate.Width > 0) { using var edge = UiTheme.Round(plate, 9 * DeviceDpi / 96f); e.Graphics.FillPath(fill, edge); }
            }
            if (i == cursor && Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(row, -2, -2), foreground, BackColor);
            row.Inflate(-(int)(12 * DeviceDpi / 96f), -3);
            if (row.Width > 0)
            {
                using var inkBrush = new SolidBrush(foreground);
                e.Graphics.DrawString(lines[i].Text, Font, inkBrush, row, format);
            }
        }
    }
    protected override void Dispose(bool disposing) { if (disposing) motion.Dispose(); base.Dispose(disposing); }
}
