// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;

namespace LocalMedia;

// These four illustrations identify search shortcuts, never an album or
// an artist. Unillustrated tracks use the same neutral record glyph.
internal static class MusicPosters
{
    static readonly (int Top, int Bottom, int Paper, int Ink)[] palettes =
    [
        (0xD79B7C, 0xB04843, 0xFFECC1, 0x57283B),
        (0x285264, 0x162B39, 0xF4BD62, 0x6FBEBB),
        (0x61739D, 0x2E3155, 0xE7E2DA, 0x26203F),
        (0x2E685E, 0x132F33, 0xF3D8A1, 0x79AB8D)
    ];

    static Color Rgb(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));

    internal static void Draw(Graphics g, Rectangle bounds, int index, float radius)
    {
        if (bounds.Width < 2 || bounds.Height < 2) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var clip = UiTheme.Round(bounds, radius);
        g.SetClip(clip, CombineMode.Intersect);
        var c = palettes[index];
        using var sky = new LinearGradientBrush(bounds, Rgb(c.Top), Rgb(c.Bottom), 80f);
        g.FillRectangle(sky, bounds);
        float w = bounds.Width, h = bounds.Height;
        g.TranslateTransform(bounds.X, bounds.Y);
        using var paper = new SolidBrush(Rgb(c.Paper));
        using var ink = new SolidBrush(Rgb(c.Ink));
        using var line = new Pen(Color.FromArgb(180, paper.Color), Math.Max(1f, w / 270));
        switch (index)
        {
            case 0:
                // Sun and overlapping foothills.
                float d = Math.Min(w * .43f, h * .64f);
                g.FillEllipse(paper, w * .72f - d / 2, h * .46f - d / 2, d, d);
                for (int i = 0; i < 6; i++)
                {
                    using var p = new GraphicsPath();
                    float y = h * (.36f + i * .088f);
                    p.AddBezier(0, y, .37f * w, y + h * .39f, .58f * w, y - .21f * h, w, y + .24f * h);
                    p.AddLine(w, h, 0, h);
                    using var hill = new SolidBrush(Color.FromArgb(75 + i * 30, ink.Color));
                    g.FillPath(hill, p);
                }
                break;
            case 1:
                // Grooves and centre label on a cropped jazz record.
                float r = w * .455f, cx = w * .72f, cy = h * .58f;
                g.FillEllipse(UiTheme.SharedBrush(Color.FromArgb(17, 29, 41)), cx - r, cy - r, r * 2, r * 2);
                for (int i = 0; i < 24; i++)
                {
                    float v = r * (1 - .027f * i);
                    line.Color = Color.FromArgb(65 + i % 4 * 23, ink.Color);
                    g.DrawEllipse(line, cx - v, cy - v, v * 2, v * 2);
                }
                g.FillEllipse(paper, cx - r * .32f, cy - r * .32f, r * .64f, r * .64f);
                g.FillEllipse(ink, cx - r * .035f, cy - r * .035f, r * .07f, r * .07f);
                break;
            case 2:
                g.TranslateTransform(.22f * w, h * .5f);
                g.RotateTransform(-18);
                for (int i = 0; i < 13; i++)
                {
                    float x = w * .074f * i, y = h * (.16f - .23f * MathF.Sin(i * .44f));
                    g.FillRectangle(paper, x, y, w * .067f, h);
                    if (i % 7 is not (2 or 6)) g.FillRectangle(ink, x + .046f * w, y, .038f * w, h * .24f);
                }
                break;
            default:
                for (int i = 0; i < 35; i++)
                {
                    float u = i / 35f;
                    line.Color = Color.FromArgb(130 + i * 3, i < 18 ? ink.Color : paper.Color);
                    g.DrawBezier(line, 0, (.8f - .43f * u) * h, .58f * w, (1.38f - 1.3f * u) * h,
                        .58f * w, (-.65f + 2.1f * u) * h, w, (.32f + .32f * u) * h);
                }
                break;
        }
        g.Restore(state);
    }

    // A small, stable set of our own illustrations where the source offers no cover.
    internal static int Style(string key)
    {
        uint hash = 2166136261;
        foreach (char c in key) hash = unchecked((hash ^ c) * 16777619);
        return (int)(hash >> 29);
    }

    internal static Bitmap Cover(string key, int size)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int style = Style(key);
        var c = palettes[style % palettes.Length];
        var box = new Rectangle(0, 0, size, size);
        if (style < palettes.Length)
        {
            Draw(g, box, style, size * .1f);
            return bitmap;
        }
        using var gradient = new LinearGradientBrush(box, Rgb(c.Top), Rgb(c.Bottom), 60);
        using var shape = UiTheme.Round(box, size * .1f);
        g.FillPath(gradient, shape);
        g.FillEllipse(UiTheme.SharedBrush(Color.FromArgb(200, 18, 22, 26)), size * .09f, size * .09f, size * .82f, size * .82f);
        using var line = new Pen(Color.FromArgb(53, Color.White), Math.Max(.8f, size / 310f));
        for (int i = 1; i <= Math.Clamp(size / 16, 3, 22); i++)
        {
            float edge = size * (.1f + .22f * i / Math.Clamp(size / 16, 3, 22));
            g.DrawEllipse(line, edge, edge, size - edge * 2, size - edge * 2);
        }
        g.FillEllipse(UiTheme.SharedBrush(Rgb(c.Paper)), size * .35f, size * .35f, size * .3f, size * .3f);
        g.FillEllipse(Brushes.Black, size * .47f, size * .47f, size * .06f, size * .06f);
        return bitmap;
    }
}

internal sealed class MusicSuggestion : Button
{
    readonly int index;
    bool hot;
    internal MusicSuggestion(int index, string label)
    {
        this.index = index;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Text = label;
        AccessibleName = "在线搜索 " + label;
        Cursor = Cursors.Hand;
        BackColor = UiTheme.Surface;
        ForeColor = UiTheme.Ink;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        DoubleBuffered = false;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e)
    {
        GlassCanvas.PaintParent(this, e.Graphics);
        float s = DeviceDpi / 96f;
        int P(float n) => (int)Math.Round(n * s);
        var box = Rectangle.Inflate(ClientRectangle, -P(5), -P(5));
        box.Height -= P(42);
        if (box.Width < 10 || box.Height < 10) return;
        var g = e.Graphics;
        MusicPosters.Draw(g, box, index, P(10));
        if (Focused && ShowFocusCues) UiTheme.FocusRing(g, box, 10 * s, s);
        var text = new Rectangle(box.X, box.Bottom + P(6), box.Width - P(26), P(35));
        var color = hot ? UiTheme.Signal : UiTheme.Ink;
        TextRenderer.DrawText(g, Text, Font, text, color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        UiTheme.Glyph(g, UiTheme.Search, new Rectangle(box.Right - P(25), text.Y, P(25), text.Height),
            hot ? UiTheme.Signal : UiTheme.Muted, 10);
    }
}
