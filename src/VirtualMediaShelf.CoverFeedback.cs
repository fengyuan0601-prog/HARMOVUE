// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LocalMedia;

internal sealed partial class VirtualMediaShelf
{
    UiMotion? rimFade;
    int pressed = -1;
    int rimIndex = -1;
    Point rimCenter;
    float rimOpacity;
    bool staticHover;
    string? playingId;

    // Windows promotes taps to mouse messages. Preserve WinForms activation
    // and skip cursor tracking for the synthesized movement.
    [DllImport("user32.dll")]
    static extern nint GetMessageExtraInfo();

    bool UseLocalRim => videoMode && !UiTheme.IsLight;

    static bool IsTouchMouseMessage() =>
        (unchecked((uint)GetMessageExtraInfo().ToInt64()) & 0xFFFFFF80u) == 0xFF515780u;

    Rectangle CoverBounds(Rectangle bounds) => new(bounds.Left, bounds.Top, edge, imageHeight);

    Point RimPoint(Rectangle cover, Point pointer)
    {
        int inset = P(2);
        int left = cover.Left + inset, right = cover.Right - inset;
        int top = cover.Top + inset, bottom = cover.Bottom - inset;
        int x = Math.Clamp(pointer.X, left, right), y = Math.Clamp(pointer.Y, top, bottom);
        if (!cover.Contains(pointer)) return new Point(x, y);

        int horizontal = Math.Min(x - left, right - x);
        int vertical = Math.Min(y - top, bottom - y);
        return horizontal < vertical
            ? new Point(x - left <= right - x ? left : right, y)
            : new Point(x, y - top <= bottom - y ? top : bottom);
    }

    Rectangle RimDamage(Point center)
    {
        int radius = P(53);
        return new Rectangle(center.X - radius, center.Y - radius, radius * 2 + 1, radius * 2 + 1);
    }

    void InvalidateRim()
    {
        if (rimIndex < 0) return;
        var damage = Rectangle.Intersect(CoverBounds(GetItemBounds(rimIndex)), RimDamage(rimCenter));
        if (!damage.IsEmpty) Invalidate(damage);
    }

    void ClearRim()
    {
        rimFade?.Stop();
        InvalidateRim();
        rimIndex = -1;
        rimOpacity = 0;
    }

    internal void ResetCoverFeedback()
    {
        ClearRim();
        if (hot >= 0 && (!UseLocalRim || staticHover)) Invalidate(CoverBounds(GetItemBounds(hot)));
        hot = -1;
        staticHover = false;
        SetPressed(-1);
        Cursor = Cursors.Default;
    }

    void LeaveRim()
    {
        if (rimIndex < 0) return;
        if (!UseLocalRim || !UiMotion.Enabled) { ClearRim(); return; }
        float initial = rimOpacity;
        rimFade ??= new UiMotion(this, "video_cover_rim");
        rimFade.Run(150, progress =>
        {
            rimOpacity = initial * (1 - (float)progress);
            InvalidateRim();
        }, () => rimIndex = -1);
    }

    void TrackPointer(int index, Point pointer)
    {
        int previous = hot;
        bool wasStatic = staticHover;
        staticHover = UseLocalRim && !UiMotion.Enabled;
        hot = index;
        if (previous != index) Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;

        if (!UseLocalRim || staticHover || wasStatic)
        {
            if (previous != index || wasStatic != staticHover)
            {
                if (previous >= 0) Invalidate(CoverBounds(GetItemBounds(previous)));
                if (index >= 0) Invalidate(CoverBounds(GetItemBounds(index)));
            }
            if (!UseLocalRim || staticHover) { ClearRim(); return; }
        }
        if (index < 0)
        {
            if (previous >= 0) LeaveRim();
            return;
        }

        var next = RimPoint(CoverBounds(GetItemBounds(index)), pointer);
        if (rimIndex == index && next == rimCenter && rimOpacity >= 1) { rimFade?.Stop(); return; }
        // Replacing the target cancels its predecessor immediately. Only an
        // exit into empty space can leave a fading edge on screen.
        ClearRim();
        rimIndex = index;
        rimCenter = next;
        rimOpacity = 1;
        InvalidateRim();
    }

    void SetPressed(int index)
    {
        if (pressed == index) return;
        int previous = pressed;
        pressed = index;
        if (previous >= 0) Invalidate(CoverBounds(GetItemBounds(previous)));
        if (index >= 0) Invalidate(CoverBounds(GetItemBounds(index)));
    }

    internal void SetPlayingVideo(string? id)
    {
        if (playingId == id) return;
        string? previous = playingId;
        playingId = id;
        if (!Visible) return;
        foreach (int index in VisibleIndices())
            if (items[index].Id == id || items[index].Id == previous)
                Invalidate(CoverBounds(GetItemBounds(index)));
    }

    void PaintCoverFeedback(Graphics graphics, int index, VirtualShelfItem item, Rectangle cover)
    {
        if (index != selected && index != pressed && index != rimIndex &&
            !(index == hot && staticHover) && item.Id != playingId) return;
        float inset = P(2);
        using var outline = UiTheme.Round(RectangleF.Inflate(cover, -inset, -inset), 5 * uiScale);
        Color focus = SystemInformation.HighContrast ? SystemColors.Highlight : UiTheme.Ink;
        if (index == selected || index == pressed || index == hot && staticHover)
        {
            int alpha = SystemInformation.HighContrast ? 255 : index == pressed ? 238 : index == selected ? 120 : 103;
            using var pen = new Pen(Color.FromArgb(alpha, focus), index == pressed ? P(2) : uiScale);
            graphics.DrawPath(pen, outline);
        }
        if (UseLocalRim && index == rimIndex && rimOpacity > 0)
        {
            int radius = P(51);
            using var falloff = new GraphicsPath();
            falloff.AddEllipse(rimCenter.X - radius, rimCenter.Y - radius, radius * 2, radius * 2);
            using var light = new PathGradientBrush(falloff)
            {
                CenterPoint = rimCenter,
                CenterColor = Color.FromArgb((int)(185 * rimOpacity), 244, 249, 255),
                SurroundColors = [Color.FromArgb(0, 244, 249, 255)]
            };
            var state = graphics.Save();
            graphics.SetClip(RimDamage(rimCenter), CombineMode.Intersect);
            using (var core = new Pen(light, Math.Max(1, 1.25f * uiScale))) graphics.DrawPath(core, outline);
            light.CenterColor = Color.FromArgb((int)(44 * rimOpacity), 244, 249, 255);
            using (var soft = new Pen(light, P(3))) graphics.DrawPath(soft, outline);
            graphics.Restore(state);
        }
        if (item.Id == playingId)
        {
            var badge = new Rectangle(cover.Left + P(8), cover.Top + P(8), P(23), P(23));
            using var shape = UiTheme.Round(badge, 6 * uiScale);
            graphics.FillPath(UiTheme.SharedBrush(UiTheme.ArtworkBadge), shape);
            badgeFont ??= new Font(UiTheme.IconFamily, UiTheme.TypeScale.GlyphSmall * UiTheme.FontScale, FontStyle.Regular);
            using var centred = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            graphics.DrawString(UiTheme.Play, badgeFont, UiTheme.SharedBrush(UiTheme.ArtworkBadgeInk), badge, centred);
        }
    }
}
