// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Imaging;

namespace LocalMedia;

static class Brand
{
    static Stream Resource(string name) => typeof(Brand).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException("品牌资源缺失：" + name);
    public static Icon AppIcon() { using var stream = Resource("Brand.Icon"); using var icon = new Icon(stream); return (Icon)icon.Clone(); }
    public static Bitmap Mark()
    {
        // The Windows icon is the single source for the approved white H.
        using var stream = Resource("Brand.Icon");
        using var icon = new Icon(stream, 256, 256);
        return icon.ToBitmap();
    }

    public static void DrawLogo(Graphics graphics, Rectangle bounds, Color ink)
    {
        using var mark = Mark();
        using var stream = Resource("Brand.Wordmark");
        using var source = Image.FromStream(stream);
        // Use only the lettering of the original lock-up, preserving its type.
        var text = new RectangleF(source.Width * .261f, source.Height * .298f, source.Width * .724f, source.Height * .407f);
        var state = graphics.Save();
        try
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(mark, bounds.Left, bounds.Top, bounds.Height, bounds.Height);
            int left = bounds.Left + (int)(bounds.Height * 1.30);
            int height = (int)Math.Round((bounds.Right - left) * text.Height / text.Width);
            var target = new Rectangle(left, bounds.Top + (bounds.Height - height) / 2, bounds.Right - left, height);
            using var tint = new ImageAttributes();
            tint.SetColorMatrix(new ColorMatrix
            {
                Matrix00 = 0, Matrix11 = 0, Matrix22 = 0,
                Matrix40 = ink.R / 255f, Matrix41 = ink.G / 255f, Matrix42 = ink.B / 255f
            });
            graphics.DrawImage(source, target, text.X, text.Y, text.Width, text.Height, GraphicsUnit.Pixel, tint);
        }
        finally { graphics.Restore(state); }
    }
}
