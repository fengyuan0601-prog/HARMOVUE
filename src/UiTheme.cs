// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LocalMedia;

// Shared native UI primitives. No additional rendering runtime or playback surface.
static class UiTheme
{
    // Black is a rendering sentinel for the DWM-backed canvas, not the visible
    // theme background. It also remains the actual opaque video-surface color.
    public static readonly Color Background = Color.Black;
    public static readonly Color Sidebar = Color.Black;

    // Colour roles. Contrast targets are measured against the effective glass
    // substrate (Glass), not against Surface: Ink >= 7:1, Muted/Warning >= 4.5:1,
    // Track (slider tracks, off toggles, progress rails) >= 3:1, Disabled is
    // legible but visibly weaker than Muted. Focus is the keyboard focus ring.
    internal sealed record Palette(Color Surface, Color Elevated, Color Border, Color Ink, Color Muted, Color Accent, Color AccentSoft,
        Color Caption, Color Warning, Color Track, Color Disabled, Color DisabledFill, Color Glass, Color Focus, Color PrimaryInk, Color SelectionInk);
    static readonly Palette Dark = new(Color.FromArgb(23, 26, 30), Color.FromArgb(34, 38, 43), Color.FromArgb(57, 63, 70), Color.FromArgb(243, 245, 247),
        Color.FromArgb(164, 171, 179), Color.FromArgb(235, 240, 244), Color.FromArgb(49, 56, 64), Color.FromArgb(20, 22, 25), Color.FromArgb(219, 163, 130),
        Color.FromArgb(120, 128, 138), Color.FromArgb(128, 135, 144), Color.FromArgb(52, 58, 66), Color.FromArgb(20, 23, 27), Color.FromArgb(243, 245, 247),
        Color.FromArgb(24, 28, 33), Color.FromArgb(243, 245, 247));
    static readonly Palette Light = new(Color.FromArgb(248, 249, 250), Color.FromArgb(239, 242, 245), Color.FromArgb(207, 212, 218), Color.FromArgb(31, 35, 40),
        Color.FromArgb(78, 85, 94), Color.FromArgb(44, 51, 59), Color.FromArgb(220, 225, 231), Color.FromArgb(243, 245, 247), Color.FromArgb(122, 68, 34),
        Color.FromArgb(112, 119, 128), Color.FromArgb(110, 116, 124), Color.FromArgb(208, 213, 219), Color.FromArgb(216, 221, 228), Color.FromArgb(31, 35, 40),
        Color.FromArgb(250, 251, 252), Color.FromArgb(31, 35, 40));
    // Snapshot system colours by value: KnownColor equality ignores the
    // actual RGB, so a changed high-contrast theme would otherwise look equal.
    static Color Sys(Color color) => Color.FromArgb(255, color.R, color.G, color.B);
    static Palette BuildHighContrast() => new(Sys(SystemColors.Window), Sys(SystemColors.Control), Sys(SystemColors.WindowText), Sys(SystemColors.WindowText),
        Sys(SystemColors.WindowText), Sys(SystemColors.Highlight), Sys(SystemColors.Highlight), Sys(SystemColors.ActiveCaption), Sys(SystemColors.WindowText),
        Sys(SystemColors.WindowText), Sys(SystemColors.GrayText), Sys(SystemColors.Control), Sys(SystemColors.Window), Sys(SystemColors.Highlight),
        Sys(SystemColors.HighlightText), Sys(SystemColors.HighlightText));
    static bool highContrast = SystemInformation.HighContrast;
    static Palette? highContrastPalette, previousPalette;
    // Controls hosted on the dark video overlay paint with the dark roles even
    // in the light theme (see OverlayScope). UI-thread only.
    [ThreadStatic] static Palette? scoped;
    static bool isLight;
    static Palette Current => scoped ?? (highContrast ? highContrastPalette ??= BuildHighContrast() : isLight ? Light : Dark);
    public static bool IsLight => scoped is null && isLight;
    // Cached at the last appearance change; WM_SETTINGCHANGE re-applies it.
    public static bool HighContrast => highContrast;
    // Raised after SetLight changed any colour role (theme or system contrast).
    public static event Action? AppearanceChanged;
    public static void SetLight(bool value)
    {
        previousPalette = Current;
        isLight = value;
        highContrast = SystemInformation.HighContrast;
        highContrastPalette = null;
        // .NET 10 updates application system colors in place. Existing native
        // scrollbars also retain a per-HWND theme; refresh those below separately.
        Application.SetColorMode(!value && !highContrast ? SystemColorMode.Dark : SystemColorMode.Classic);
        ReleaseGlyphCache();
        if (previousPalette != Current) AppearanceChanged?.Invoke();
    }
    // True when the system high-contrast state or its colours differ from the
    // palette last applied. MainWindow re-runs its appearance pass on
    // WM_SETTINGCHANGE / WM_SYSCOLORCHANGE when this reports a change.
    public static bool SystemAppearanceChanged
    {
        get
        {
            bool now = SystemInformation.HighContrast;
            return now != highContrast || now && BuildHighContrast() != Current;
        }
    }
    public static Color Surface => Current.Surface;
    public static Color Elevated => Current.Elevated;
    public static Color Border => Current.Border;
    public static Color Ink => Current.Ink;
    public static Color Muted => Current.Muted;
    public static Color Accent => Current.Accent;
    // Reserve sea-glass for active controls and playback.
    public static Color Signal => highContrast ? Sys(SystemColors.Highlight) : IsLight ? Color.FromArgb(0, 92, 91) : Color.FromArgb(119, 231, 212);
    public static Color AccentSoft => Current.AccentSoft;
    public static Color CaptionBackground => Current.Caption;
    public static Color Warning => Current.Warning;
    public static Color PrimaryInk => Current.PrimaryInk;
    // Text drawn on an AccentSoft selection (HighlightText in high contrast).
    public static Color SelectionInk => Current.SelectionInk;
    // Slider tracks, off-state toggles, unplayed progress: >= 3:1 on glass.
    public static Color Track => Current.Track;
    public static Color Disabled => Current.Disabled;
    public static Color DisabledFill => Current.DisabledFill;
    // Approximate opaque colour of the glass substrate, for blended text.
    public static Color Glass => Current.Glass;
    public static Color Focus => Current.Focus;
    // Controls drawn over video use one dark translucent material in both
    // themes; video pictures are not part of the light/dark application chrome.
    public static Color OverlaySurface => highContrast ? Sys(SystemColors.Control) : Color.FromArgb(21, 24, 30);
    public static Color OverlayElevated => highContrast ? Sys(SystemColors.Window) : Color.FromArgb(33, 37, 44);
    // Opaque detail sheet over the video library (no glass behind it).
    public static Color DetailSurface => highContrast ? Sys(SystemColors.Window) : isLight ? Color.FromArgb(244, 246, 249) : OverlayElevated;
    public static Color OverlayInk => highContrast ? Sys(SystemColors.ControlText) : Color.FromArgb(243, 245, 247);
    public static Color OverlayMuted => highContrast ? Sys(SystemColors.ControlText) : Color.FromArgb(170, 177, 186);
    public readonly struct Scope : IDisposable
    {
        readonly Palette? previous; readonly bool active;
        internal Scope(Palette? previous, bool active) { this.previous = previous; this.active = active; }
        public void Dispose() { if (active) scoped = previous; }
    }
    // Within the returned scope, a control inside a dark video overlay reads
    // the dark palette (Ink, Muted, Track, Accent, IsLight=false). Elsewhere
    // the scope is inert. Use: using var scope = UiTheme.OverlayScope(this);
    public static Scope OverlayScope(Control control)
    {
        if (!isLight || highContrast || scoped != null || !OnDarkOverlay(control)) return default;
        var previous = scoped; scoped = Dark;
        return new Scope(previous, true);
    }
    public static bool OnDarkOverlay(Control? control)
    {
        for (; control != null; control = control.Parent)
            if (control is VideoControlSurface { DarkOverlay: true }) return true;
        return false;
    }
    // Maps a colour assigned from the application palette (for example a
    // label's ForeColor) to the role in effect within an OverlayScope.
    public static Color Resolve(Color color)
    {
        if (scoped is not { } target || color.IsEmpty) return color;
        Palette source = Light;
        int argb = color.ToArgb();
        if (argb == source.Ink.ToArgb()) return target.Ink;
        if (argb == source.Muted.ToArgb()) return target.Muted;
        if (argb == source.Surface.ToArgb() || argb == source.Elevated.ToArgb()) return OverlayElevated;
        if (argb == source.Accent.ToArgb()) return target.Accent;
        if (argb == source.Warning.ToArgb()) return target.Warning;
        return color;
    }
    // The "now playing" badge over artwork stays dark regardless of theme.
    public static Color ArtworkBadge => highContrast ? Sys(SystemColors.Highlight) : Color.FromArgb(224, 24, 30, 38);
    public static Color ArtworkBadgeInk => highContrast ? Sys(SystemColors.HighlightText) : Color.White;

    // Type scale in points (multiplied by FontScale by the font factories).
    // Six steps replace the earlier spread of 18 sizes in the owned surfaces.
    public static class TypeScale
    {
        public const float Caption = 8.5f, Label = 9.5f, Body = 10.5f, Emphasis = 12f, Lyric = 13f, Title = 15f, Section = 18f, Heading = 21f, Display = 24f;
        public const float GlyphSmall = 10f, Glyph = 12f, GlyphLarge = 15f, GlyphHero = 30f;
    }
    // Corner radii in logical pixels. Inner radius = outer radius - padding.
    public static class Corner
    {
        public const float Small = 4f, Control = 8f, Cover = 7f, Card = 12f, Panel = 16f, Window = 24f;
    }
    // Motion durations (ms) and the frame cadence of continuous effects.
    public static class Durations
    {
        public const int Feedback = 140, Fade = 150, Enter = 170, Frame = 16, Ambient = 66, Spectrum = 42, Startup = 32;
    }

    // Owner-drawn surfaces read the palette at paint time; native HWND controls
    // retain their assigned colors. Update only former palette colors, keeping
    // transparent hosts, black video and media artwork unchanged.
    public static void RefreshControlColors(Control root, bool previousLight)
    {
        if (root.IsDisposed) return;
        Palette old = previousPalette ?? (previousLight ? Light : Dark);
        Palette now = Current;
        Color[] before = [old.Surface, old.Elevated, old.Border, old.Ink, old.Muted, old.Accent, old.AccentSoft, old.Caption, old.Warning, old.Track, old.Disabled];
        Color[] after = [now.Surface, now.Elevated, now.Border, now.Ink, now.Muted, now.Accent, now.AccentSoft, now.Caption, now.Warning, now.Track, now.Disabled];
        bool schemeChanged = previousLight != IsLight || old != now;
        Color Map(Color color)
        {
            if (color.IsEmpty || color.A != 255 || color.ToArgb() == Color.Black.ToArgb()) return color;
            for (int index = 0; index < before.Length; index++) if (color.ToArgb() == before[index].ToArgb()) return after[index];
            return color;
        }
        // Capture the entire tree before setting any color. A child's effective
        // ForeColor/BackColor can inherit from its parent; reading it after the
        // parent changes would map the new palette a second time. In particular,
        // Light.Caption and Dark.Ink intentionally share the same RGB value.
        var updates = new List<Action>();
        var controls = new HashSet<Control>(ReferenceEqualityComparer.Instance);
        var items = new HashSet<ToolStripItem>(ReferenceEqualityComparer.Instance);
        var styles = new HashSet<DataGridViewCellStyle>(ReferenceEqualityComparer.Instance);
        void CaptureCellStyle(DataGridViewCellStyle style)
        {
            if (!styles.Add(style)) return;
            Color background = Map(style.BackColor), foreground = Map(style.ForeColor);
            Color selectedBackground = Map(style.SelectionBackColor), selectedForeground = Map(style.SelectionForeColor);
            // A selection keeps a legible ink when AccentSoft becomes Highlight.
            if (selectedBackground.ToArgb() == now.AccentSoft.ToArgb() && selectedForeground.ToArgb() == now.Ink.ToArgb()) selectedForeground = now.SelectionInk;
            else if (selectedForeground.ToArgb() == old.SelectionInk.ToArgb() && selectedBackground.ToArgb() == now.AccentSoft.ToArgb()) selectedForeground = now.SelectionInk;
            updates.Add(() =>
            {
                style.BackColor = background; style.ForeColor = foreground;
                style.SelectionBackColor = selectedBackground; style.SelectionForeColor = selectedForeground;
            });
        }
        void CaptureMenuItems(ToolStripItemCollection collection)
        {
            foreach (ToolStripItem item in collection)
            {
                if (!items.Add(item)) continue;
                Color background = Map(item.BackColor), foreground = Map(item.ForeColor);
                updates.Add(() => { if (!item.IsDisposed) { item.BackColor = background; item.ForeColor = foreground; } });
                if (item is ToolStripDropDownItem dropDown) CaptureMenuItems(dropDown.DropDownItems);
            }
        }
        void CaptureControl(Control control)
        {
            if (control.IsDisposed || !controls.Add(control)) return;
            Color background = Map(control.BackColor), foreground = Map(control.ForeColor);
            updates.Add(() =>
            {
                if (control.IsDisposed) return;
                control.BackColor = background; control.ForeColor = foreground; control.Invalidate();
            });
            if (schemeChanged && (control is ScrollableControl { AutoScroll: true } or ListBox or ScrollBar
                || control is TextBox { Multiline: true } textBox && textBox.ScrollBars != ScrollBars.None))
                updates.Add(() => RefreshNativeScrollTheme(control));
            if (control is DataGridView grid)
            {
                Color gridBackground = Map(grid.BackgroundColor), gridLines = Map(grid.GridColor);
                updates.Add(() => { if (!grid.IsDisposed) { grid.BackgroundColor = gridBackground; grid.GridColor = gridLines; } });
                CaptureCellStyle(grid.DefaultCellStyle); CaptureCellStyle(grid.RowsDefaultCellStyle); CaptureCellStyle(grid.AlternatingRowsDefaultCellStyle);
                CaptureCellStyle(grid.ColumnHeadersDefaultCellStyle); CaptureCellStyle(grid.RowHeadersDefaultCellStyle);
                foreach (DataGridViewColumn column in grid.Columns) CaptureCellStyle(column.DefaultCellStyle);
            }
            if (control is ToolStrip strip) CaptureMenuItems(strip.Items);
            if (control.ContextMenuStrip is { } menu) CaptureControl(menu);
            foreach (Control child in control.Controls) CaptureControl(child);
        }
        CaptureControl(root);
        foreach (Action update in updates) update();
    }
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(nint window, string? subAppName, string? subIdList);
    static void RefreshNativeScrollTheme(Control control)
    {
        // Never create/recreate a handle for a theme change, and never touch the
        // playback surface. NULL removes .NET 10's retained DarkMode_Explorer
        // association; the API sends WM_THEMECHANGED to this existing HWND.
        if (control.IsDisposed || !control.IsHandleCreated) return;
        bool dark = !IsLight && !highContrast && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        SetWindowTheme(control.Handle, dark ? "DarkMode_Explorer" : null, null);
        control.Invalidate();
    }
    public static string IconFamily => IconFont.Family;
    // Point sizes are converted at the system DPI. When the main window sits
    // on a screen with another scale, fonts are multiplied by this ratio.
    public static float FontScale { get; set; } = 1;
    static class IconFont
    {
        internal static readonly string Family = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons")
            ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    }
    public const string Home = "\uE80F", Music = "\uE8D6", Video = "\uE714", Queue = "\uE8FD", Library = "\uE8F1", Favorite = "\uE734", Settings = "\uE713";
    public const string Play = "\uE768", Pause = "\uE769", Previous = "\uE892", Next = "\uE893", Search = "\uE721", Add = "\uE710", Open = "\uE8E5", Folder = "\uE8D5", More = "\uE712", Volume = "\uE767", Fullscreen = "\uE740";
    public static GraphicsPath Round(RectangleF rectangle, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(rectangle.Width, rectangle.Height));
        var path = new GraphicsPath();
        if (d <= 0) { path.AddRectangle(rectangle); return path; }
        path.AddArc(rectangle.X, rectangle.Y, d, d, 180, 90);
        path.AddArc(rectangle.Right - d, rectangle.Y, d, d, 270, 90);
        path.AddArc(rectangle.Right - d, rectangle.Bottom - d, d, d, 0, 90);
        path.AddArc(rectangle.X, rectangle.Bottom - d, d, d, 90, 90);
        path.CloseFigure(); return path;
    }

    // Glyph fonts and brushes are cached by their effective size and colour.
    // FontScale is read on every call, so a DPI move still produces new sizes;
    // the whole cache is released on appearance changes and when it grows.
    static readonly Dictionary<(string Family, float Size, FontStyle Style), Font> fontCache = [];
    static readonly Dictionary<int, SolidBrush> brushCache = [];
    static readonly StringFormat glyphFormat = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    // Returns a shared font. Callers must not dispose it.
    public static Font SharedFont(string family, float points, FontStyle style = FontStyle.Regular)
    {
        var key = (family, MathF.Round(points, 2), style);
        if (fontCache.TryGetValue(key, out var font)) return font;
        if (fontCache.Count >= 96) ReleaseFonts();
        return fontCache[key] = new Font(family, key.Item2, style, GraphicsUnit.Point);
    }
    // Returns a shared brush. Callers must not dispose it.
    public static SolidBrush SharedBrush(Color color)
    {
        int key = color.ToArgb();
        if (brushCache.TryGetValue(key, out var brush)) return brush;
        if (brushCache.Count >= 128) brushCache.Clear();
        return brushCache[key] = new SolidBrush(color);
    }
    // An overflowing cache only drops its references (GDI+ finalizers free
    // them): a caller may still hold one of them within the current paint.
    // Brushes are disposed only between paints, at an appearance change.
    static void ReleaseFonts() => fontCache.Clear();
    static void ReleaseGlyphCache() { foreach (var value in brushCache.Values) value.Dispose(); brushCache.Clear(); }
    public static void Glyph(Graphics graphics, string glyph, Rectangle bounds, Color color, float points = 13)
    {
        var font = SharedFont(IconFamily, points * FontScale);
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(glyph, font, SharedBrush(color), bounds, glyphFormat);
    }

    // One keyboard focus treatment for every owner-drawn control: a ring
    // outside the visual face, separated from it by a clear gap, in the Focus
    // role (Ink, or Highlight in high contrast). Controls reserve FocusInset
    // around their face so the ring never overlaps fills or text.
    public const float FocusWidth = 1.5f, FocusGap = 1.5f;
    // A rectangle restored after video or fullscreen must be reachable on a
    // connected screen: keep its size where it fits and move it into the
    // work area of the screen it mostly lies on.
    internal static Rectangle ClampToWorkArea(Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return bounds;
        var area = Screen.FromRectangle(bounds).WorkingArea;
        int width = Math.Min(bounds.Width, area.Width), height = Math.Min(bounds.Height, area.Height);
        int x = Math.Clamp(bounds.X, area.Left, area.Right - width), y = Math.Clamp(bounds.Y, area.Top, area.Bottom - height);
        return new Rectangle(x, y, width, height);
    }
    public static float FocusInset(float scale) => (FocusWidth + FocusGap) * scale;
    public static void FocusRing(Graphics graphics, RectangleF face, float faceRadius, float scale)
    {
        float width = Math.Max(1f, FocusWidth * scale), offset = FocusGap * scale + width / 2;
        var ring = RectangleF.Inflate(face, offset, offset);
        if (ring.Width <= 1 || ring.Height <= 1) return;
        var smoothing = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(ring, faceRadius <= 0 ? 0 : faceRadius + offset);
        using var pen = new Pen(Focus, width);
        graphics.DrawPath(pen, path);
        graphics.SmoothingMode = smoothing;
    }
    [DllImport("user32.dll")] static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    // Public mirror of Control.ShowFocusCues for code outside a control
    // subclass: focus cues stay hidden after mouse activation until the user
    // presses a keyboard navigation key (Windows UI state, WM_QUERYUISTATE).
    public static bool FocusCuesVisible(Control control)
    {
        if (!control.IsHandleCreated || control.IsDisposed) return false;
        if (SystemInformation.MenuAccessKeysUnderlined) return true;
        return (SendMessage(control.Handle, 0x0129, 0, 0) & 1) == 0;
    }

    // This is a material surface, not decorative artwork: a translucent body
    // and a quiet rim. Children repaint this exact
    // surface through GlassCanvas so no rectangular control patches appear.
    public static void GlassPlate(Graphics graphics, RectangleF bounds, float radius, bool prominent = false, float deviceScale = 1f, float opacity = 1f)
    {
        if (bounds.Width <= 1 || bounds.Height <= 1) return;
        using var path = Round(bounds, radius);
        if (highContrast)
        {
            using var solid = new SolidBrush(SystemColors.Window);
            using var outline = new Pen(SystemColors.WindowText);
            graphics.FillPath(solid, path); graphics.DrawPath(outline, path); return;
        }
        // Keep one material geometry and light direction across themes. Light
        // glass needs more white transmission against its brighter substrate;
        // equal alpha values made its body and rim visually disappear.
        float scale = Math.Clamp(deviceScale, 1f, 4f);
        int Alpha(int alpha) => (int)(alpha * Math.Clamp(opacity, 0, 1));
        // Draw only outside the body. A centred stroke beneath translucent
        // fill otherwise survives as an etched inner line next to the gloss.
        var shadowState = graphics.Save();
        try
        {
            using var interior = new Region(path);
            graphics.ExcludeClip(interior);
            using var shadow = new Pen(Color.FromArgb(Alpha(IsLight ? (prominent ? 16 : 10) : 20), Color.Black), 3f * scale);
            graphics.DrawPath(shadow, path);
        }
        finally { graphics.Restore(shadowState); }
        using (var fill = new LinearGradientBrush(bounds,
            Color.FromArgb(Alpha(IsLight ? (prominent ? 82 : 44) : (prominent ? 28 : 16)), 248, 250, 252),
            Color.FromArgb(Alpha(IsLight ? (prominent ? 28 : 12) : (prominent ? 10 : 4)), 228, 233, 239), LinearGradientMode.Vertical))
            graphics.FillPath(fill, path);
        GlassRim(graphics, bounds, radius, prominent, deviceScale, opacity);
    }
    public static void GlassRim(Graphics graphics, RectangleF bounds, float radius, bool prominent = false, float deviceScale = 1f, float opacity = 1f)
    {
        if (bounds.Width <= 1 || bounds.Height <= 1 || highContrast) return;
        using var path = Round(bounds, radius);
        float scale = Math.Clamp(deviceScale, 1f, 4f);
        // One continuous reflection on the same path in both themes. A second
        // dark outline made light glass look etched rather than transparent.
        using var reflection = new LinearGradientBrush(bounds, Color.White, Color.White, 125f);
        int A(int value) => (int)(value * (IsLight ? .85f : .42f) * (prominent ? 1 : .66f) * Math.Clamp(opacity, 0, 1));
        reflection.InterpolationColors = new ColorBlend
        {
            Positions = [0f, .20f, .48f, .76f, 1f],
            Colors = [Color.FromArgb(A(IsLight ? 240 : 210), 255, 255, 255), Color.FromArgb(A(IsLight ? 205 : 115), 250, 253, 255),
                Color.FromArgb(A(IsLight ? 145 : 62), 238, 245, 250), Color.FromArgb(A(IsLight ? 205 : 130), 250, 253, 255), Color.FromArgb(A(IsLight ? 235 : 190), 255, 255, 255)]
        };
        using var rim = new Pen(reflection, 1.1f * scale);
        graphics.DrawPath(rim, path);
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [StructLayout(LayoutKind.Sequential)] struct FrameMargins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(nint window, ref FrameMargins margins);
    // Rounded DWM corners (Windows 11) for pop-up surfaces such as menus.
    public static void RoundedPopup(nint window, bool small = true)
    {
        if (window == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        try
        {
            int preference = small ? 3 : 2; DwmSetWindowAttribute(window, 33, ref preference, sizeof(int));
            int border = ColorTranslator.ToWin32(highContrast ? SystemColors.WindowFrame : Border); DwmSetWindowAttribute(window, 34, ref border, sizeof(int));
        }
        catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
    }
    public static void WindowChrome(Form form, bool glass = true)
    {
        // Applies only to this application's title bar, never to system preferences.
        try
        {
            bool highContrast = SystemInformation.HighContrast;
            int dark = highContrast || IsLight ? 0 : 1; DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
            bool enabled = glass && !highContrast && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
            int backdrop = enabled ? 3 : 1; int backdropResult = DwmSetWindowAttribute(form.Handle, 38, ref backdrop, sizeof(int));
            // A default caption color inherits the Windows accent. Keep the native
            // caption and its hit testing, but give it our neutral surface color.
            int color = ColorTranslator.ToWin32(highContrast ? SystemColors.ActiveCaption : CaptionBackground);
            int captionResult = DwmSetWindowAttribute(form.Handle, 35, ref color, sizeof(int));
            int textColor = ColorTranslator.ToWin32(highContrast ? SystemColors.ActiveCaptionText : Ink);
            int textResult = DwmSetWindowAttribute(form.Handle, 36, ref textColor, sizeof(int));
            int borderColor = ColorTranslator.ToWin32(highContrast ? SystemColors.ActiveBorder : Border);
            int borderResult = DwmSetWindowAttribute(form.Handle, 34, ref borderColor, sizeof(int));
            var margins = enabled ? new FrameMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new FrameMargins();
            int frameResult = DwmExtendFrameIntoClientArea(form.Handle, ref margins);
            if (Environment.GetEnvironmentVariable("LOCALMEDIA_UI_TRACE") == "1" && Environment.GetEnvironmentVariable("LOCALMEDIA_DATA") is string data)
                File.AppendAllText(Path.Combine(data, "backdrop.log"), $"{DateTime.UtcNow:o} Acrylic={enabled} backdrop={backdropResult:X8} frame={frameResult:X8} caption={captionResult:X8} text={textResult:X8} border={borderResult:X8}{Environment.NewLine}");
        }
        catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
    }
}

enum UiButtonStyle { Secondary, Quiet, Primary, Navigation, Tab, Circle }

sealed class UiButton : Button
{
    // An opaque search field or message strip sits above the acrylic frame.
    // Keep its child buttons on the same solid material as the text field.
    NativeChildLayer? solidLayer;
    protected override CreateParams CreateParams => solidLayer?.Configure(base.CreateParams) ?? base.CreateParams;
    protected override void CreateHandle()
    {
        if (Parent is SurfacePanel { SolidSurface: true }) solidLayer ??= new();
        if (solidLayer != null) solidLayer.Create(base.CreateHandle);
        else base.CreateHandle();
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        solidLayer?.Activate(Handle, RecreateHandle);
    }

    bool hot, selected, pressed;
    double selectionAmount;
    UiMotion? selectionMotion;
    string glyph = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph
    {
        get => glyph;
        set
        {
            if (glyph == value) return;
            glyph = value;
            // A play/pause toggle announces the action it will perform.
            if (PlaybackToggle && (value == UiTheme.Play || value == UiTheme.Pause))
            {
                AccessibleName = value == UiTheme.Pause ? "暂停" : "播放";
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            }
            Invalidate();
        }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public UiButtonStyle Style { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IconOnly { get; set; }
    // Reports 播放/暂停 from the current glyph instead of a fixed name. A
    // button created with the combined name "播放 / 暂停" opts in implicitly.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PlaybackToggle { get; set; }
    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (Text == "播放 / 暂停") PlaybackToggle = true;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            if (Style is UiButtonStyle.Navigation or UiButtonStyle.Tab)
            {
                selectionMotion ??= new UiMotion(this, "navigation_motion");
                double from = selectionAmount, target = value ? 1 : 0;
                selectionMotion.Run(UiTheme.Durations.Feedback, progress => { selectionAmount = from + (target - from) * progress; Invalidate(); });
            }
            else { selectionAmount = value ? 1 : 0; Invalidate(); }
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }
    protected override void Dispose(bool disposing) { if (disposing) selectionMotion?.Dispose(); base.Dispose(disposing); }
    public UiButton()
    {
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        // The shared WinForms BufferedGraphics surface does not preserve the
        // per-HWND alpha required by the extended DWM frame. Draw the complete
        // face directly, like GlassCanvas, rather than reusing an opaque buffer.
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        DoubleBuffered = false;
        BackColor = UiTheme.Surface; ForeColor = UiTheme.Ink; Cursor = Cursors.Hand; UseVisualStyleBackColor = false;
    }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) hot = pressed = false; base.OnEnabledChanged(e); Invalidate(); }
    // Button's native flat-background pass paints edge fragments before our
    // owner-drawn face. Replace that pass as well as OnPaint.
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var measurement = UiPerformance.MeasurePaint("paint_button");
        using var scope = UiTheme.OverlayScope(this);
        var g = e.Graphics;
        // Button invalidations can invoke OnPaint without another background
        // pass. Always replace this control's pixels before drawing its face.
        GlassCanvas.PaintParent(this, g);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        g.CompositingMode = CompositingMode.SourceOver;
        // The face leaves room for the shared focus ring and its gap.
        float inset = UiTheme.FocusInset(s);
        var bounds = new RectangleF(inset, inset, Math.Max(1, Width - 2 * inset), Math.Max(1, Height - 2 * inset));
        float radius = Style switch
        {
            UiButtonStyle.Navigation => 15 * s,
            UiButtonStyle.Circle => bounds.Height / 2f,
            _ => Math.Min(bounds.Height / 2f, 10 * s)
        };
        using var path = UiTheme.Round(bounds, radius);
        bool primary = Style is UiButtonStyle.Primary or UiButtonStyle.Circle;
        bool enabled = Enabled;
        bool active = enabled && (Selected || hot || pressed) || selectionAmount > .001;
        bool highContrast = UiTheme.HighContrast;
        if (highContrast)
        {
            using var fill = new SolidBrush(!enabled ? SystemColors.Control : primary || Selected ? SystemColors.Highlight : SystemColors.Control);
            g.FillPath(fill, path);
            if (active || primary || Style == UiButtonStyle.Secondary)
            { using var outline = new Pen(enabled ? SystemColors.ControlText : SystemColors.GrayText); g.DrawPath(outline, path); }
        }
        else if (primary && !enabled)
        {
            // Disabled primary: a flat neutral fill, no accent and no gloss.
            using var fill = new SolidBrush(UiTheme.DisabledFill);
            g.FillPath(fill, path);
        }
        else if (primary)
        {
            Color top = UiTheme.IsLight ? Color.FromArgb(0, 96, 93) : Color.FromArgb(148, 242, 221);
            Color bottom = UiTheme.IsLight ? Color.FromArgb(0, 74, 75) : Color.FromArgb(99, 213, 204);
            if (pressed) top = bottom;
            else if (hot) bottom = top;
            using var fill = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical);
            g.FillPath(fill, path);
            UiTheme.GlassRim(g, bounds, radius, true, s);
        }
        else if (Style is UiButtonStyle.Navigation or UiButtonStyle.Tab)
        {
            if (hot || pressed || Style == UiButtonStyle.Navigation && selectionAmount > 0)
            {
                var tint = UiTheme.IsLight ? Color.Black : Color.White;
                using var fill = new SolidBrush(Selected ? Color.FromArgb(pressed ? 48 : 33, UiTheme.Signal)
                    : Color.FromArgb(pressed ? 26 : hot ? 16 : (int)(16 * selectionAmount), tint));
                g.FillPath(fill, path);
            }
            if (selectionAmount > 0 && Style == UiButtonStyle.Tab)
            {
                float line = Math.Min(42 * s, bounds.Width * .60f) * (float)selectionAmount;
                using var bar = new Pen(UiTheme.Signal, 2.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(bar, (Width - line) / 2, bounds.Bottom - s, (Width + line) / 2, bounds.Bottom - s);
            }
        }
        else if (Style == UiButtonStyle.Secondary || active)
        {
            using var fill = new SolidBrush(Selected ? Color.FromArgb(32, UiTheme.Signal)
                : Color.FromArgb(!enabled ? 7 : pressed ? 37 : hot ? 28 : 16, UiTheme.IsLight ? Color.Black : Color.White));
            g.FillPath(fill, path);
        }
        Color ink = !enabled ? UiTheme.Disabled : Style switch
        {
            UiButtonStyle.Primary or UiButtonStyle.Circle => UiTheme.PrimaryInk,
            _ when selected => UiTheme.Signal,
            UiButtonStyle.Navigation => hot ? UiTheme.Ink : UiTheme.Muted,
            UiButtonStyle.Quiet or UiButtonStyle.Tab when hot => UiTheme.Ink,
            UiButtonStyle.Tab => UiTheme.Muted,
            _ => UiTheme.Resolve(ForeColor)
        };
        if (highContrast) ink = !enabled ? SystemColors.GrayText : primary || Selected ? SystemColors.HighlightText : SystemColors.ControlText;
        if (IconOnly) UiTheme.Glyph(g, Glyph, ClientRectangle, ink, Style == UiButtonStyle.Circle ? UiTheme.TypeScale.GlyphLarge : Style == UiButtonStyle.Navigation ? UiTheme.TypeScale.GlyphLarge : UiTheme.TypeScale.Glyph);
        else if (Style == UiButtonStyle.Navigation && Width < 110 * s)
        {
            UiTheme.Glyph(g, Glyph, new Rectangle(0, (int)(9 * s), Width, (int)(27 * s)), ink, UiTheme.TypeScale.GlyphLarge);
            var labelFont = UiTheme.SharedFont(Font.FontFamily.Name, UiTheme.TypeScale.Caption * UiTheme.FontScale);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(Text, labelFont, UiTheme.SharedBrush(ink), new RectangleF(4 * s, Height - 30 * s, Width - 8 * s, 24 * s), format);
        }
        else
        {
            var textBounds = new Rectangle((int)(12 * s), 0, Math.Max(0, Width - (int)(24 * s)), Height);
            if (Glyph.Length > 0)
            {
                int iconWidth = (int)(22 * s);
                int iconLeft = Style == UiButtonStyle.Primary ? Math.Max((int)(12 * s), (Width - TextRenderer.MeasureText(Text, Font).Width - iconWidth - (int)(10 * s)) / 2) : (int)(14 * s);
                UiTheme.Glyph(g, Glyph, new Rectangle(iconLeft, 0, iconWidth, Height), ink, UiTheme.TypeScale.Glyph);
                textBounds.X = iconLeft + iconWidth + (int)(10 * s); textBounds.Width = Math.Max(0, Width - textBounds.X - (int)(10 * s));
            }
            using var format = new StringFormat { Alignment = Style == UiButtonStyle.Navigation || Glyph.Length > 0 ? StringAlignment.Near : StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.DrawString(Text, Font, UiTheme.SharedBrush(ink), textBounds, format);
        }
        if (Focused && ShowFocusCues) UiTheme.FocusRing(g, bounds, radius, s);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new UiButtonAccessibility(this);
    // Navigation items and tabs report Selected; toggles (shuffle, repeat,
    // queue, lyrics) report Checked. The role stays PushButton so the UIA
    // Invoke pattern used by keyboard, assistive and test clients is kept.
    sealed class UiButtonAccessibility(UiButton owner) : ButtonBaseAccessibleObject(owner)
    {
        bool Tab => owner.Style is UiButtonStyle.Navigation or UiButtonStyle.Tab;
        public override AccessibleStates State
        {
            get
            {
                var state = base.State;
                if (!owner.Enabled) state |= AccessibleStates.Unavailable;
                if (Tab) state |= AccessibleStates.Selectable | (owner.Selected ? AccessibleStates.Selected : 0);
                else if (owner.Selected) state |= AccessibleStates.Checked | AccessibleStates.Pressed;
                return state;
            }
        }
        public override string? Description => Tab ? owner.Selected ? "当前页面" : null : owner.Selected ? "已开启" : base.Description;
    }
}

sealed class SurfacePanel : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 12;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowBorder { get; set; } = true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SolidSurface { get; set; }
    public SurfacePanel() { BackColor = UiTheme.Surface; DoubleBuffered = true; ResizeRedraw = true; }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        GlassCanvas.PaintParent(this, e.Graphics);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = UiTheme.Round(new RectangleF(.5f, .5f, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), Radius * DeviceDpi / 96f);
        if (SolidSurface || UiTheme.HighContrast) { using var solid = new SolidBrush(UiTheme.HighContrast ? SystemColors.Window : BackColor); e.Graphics.FillPath(solid, path); }
        else { using var fill = new LinearGradientBrush(ClientRectangle, UiTheme.IsLight ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(22, 220, 225, 230), UiTheme.IsLight ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(9, 180, 187, 195), LinearGradientMode.Vertical); e.Graphics.FillPath(fill, path); }
        if (ShowBorder || UiTheme.HighContrast) { using var border = new Pen(UiTheme.HighContrast ? SystemColors.WindowText : UiTheme.IsLight ? Color.FromArgb(18, 71, 81, 92) : Color.FromArgb(24, 235, 242, 249)); e.Graphics.DrawPath(border, path); }
    }
}

sealed class UiComboBox : ComboBox
{
    readonly NativeChildLayer layer = new();
    protected override CreateParams CreateParams => layer.Configure(base.CreateParams);
    protected override void CreateHandle() => layer.Create(base.CreateHandle);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        layer.Activate(Handle, RecreateHandle);
    }
    public UiComboBox()
    {
        FlatStyle = FlatStyle.Flat; BackColor = UiTheme.Elevated; ForeColor = UiTheme.Ink;
        DrawMode = DrawMode.OwnerDrawFixed; DropDownStyle = ComboBoxStyle.DropDownList; IntegralHeight = false; DropDownHeight = 320;
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color background = selected ? UiTheme.AccentSoft : UiTheme.Elevated;
        using var brush = new SolidBrush(background); e.Graphics.FillRectangle(brush, e.Bounds);
        string text = e.Index >= 0 && e.Index < Items.Count ? GetItemText(Items[e.Index]) ?? "" : Text;
        TextRenderer.DrawText(e.Graphics, text, Font, Rectangle.Inflate(e.Bounds, -(int)(8 * DeviceDpi / 96f), 0), selected ? UiTheme.SelectionInk : UiTheme.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F || !IsHandleCreated || IsDisposed) return;
        using var graphics = Graphics.FromHwnd(Handle);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        using (var fill = new SolidBrush(UiTheme.Elevated)) graphics.FillRectangle(fill, ClientRectangle);
        graphics.CompositingMode = CompositingMode.SourceOver;
        int icon = (int)(30 * DeviceDpi / 96f), pad = (int)(10 * DeviceDpi / 96f);
        using var ink = new SolidBrush(ForeColor);
        using var format = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(Text, Font, ink, new Rectangle(pad, 0, Math.Max(1, Width - icon - pad), Height), format);
        UiTheme.Glyph(graphics, "\uE70D", new Rectangle(Width - icon, 0, icon, Height), UiTheme.Muted, 8);
    }
}

sealed class TimelineSlider : Control
{
    int value, minimum, maximum = 100; bool active, hot;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum { get => minimum; set { minimum = value; Value = this.value; } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => maximum; set { maximum = Math.Max(minimum + 1, value); Value = this.value; } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => value;
        set
        {
            int v = Math.Clamp(value, Minimum, Maximum); if (this.value == v) return;
            this.value = v; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty);
            // Only the focused slider reports changes; playback ticks on an
            // unfocused timeline must not flood assistive technology.
            if (Focused && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        }
    }
    // Readable value for assistive technology, e.g. "01:23 / 04:56" for a
    // timeline. Defaults to a percentage of the range ("35%").
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<int, string>? ValueText { get; set; }
    public event EventHandler? ValueChanged;
    public event EventHandler? ValueCommitted;
    public TimelineSlider() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); Height = 24; TabStop = true; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.Slider; }
    internal int Percent => (int)Math.Round(100d * (Value - Minimum) / Math.Max(1, Maximum - Minimum));
    internal string ReadableValue => ValueText?.Invoke(Value) ?? Percent.ToString(CultureInfo.InvariantCulture) + "%";
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    float Pad => 8 * DeviceDpi / 96f;
    void SetPosition(int x) { float pad = Pad; Value = Minimum + (int)(Math.Clamp((x - pad) / Math.Max(1, Width - 2 * pad), 0, 1) * (Maximum - Minimum)); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Focus(); Capture = true; active = true; SetPosition(e.X); } base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (active) SetPosition(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (active) { SetPosition(e.X); active = false; Capture = false; ValueCommitted?.Invoke(this, EventArgs.Empty); } base.OnMouseUp(e); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Step(e.KeyCode)) e.Handled = true;
        base.OnKeyDown(e);
    }
    // Keyboard stepping: 1% per arrow, 10% per page, Home/End to the ends.
    internal bool Step(Keys key)
    {
        int range = Maximum - Minimum, step = Math.Max(1, range / 100), page = Math.Max(step, range / 10);
        int? next = key switch
        {
            Keys.Left or Keys.Down => Value - step,
            Keys.Right or Keys.Up => Value + step,
            Keys.PageDown => Value - page,
            Keys.PageUp => Value + page,
            Keys.Home => Minimum,
            Keys.End => Maximum,
            _ => null
        };
        if (next is not int target) return false;
        Value = target; ValueCommitted?.Invoke(this, EventArgs.Empty);
        return true;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var scope = UiTheme.OverlayScope(this);
        float s = DeviceDpi / 96f, pad = Pad, mid = Height / 2f;
        float x = pad + (Width - 2 * pad) * (Value - Minimum) / Math.Max(1f, Maximum - Minimum);
        var g = e.Graphics; GlassCanvas.PaintParent(this, g); g.SmoothingMode = SmoothingMode.AntiAlias;
        bool enabled = Enabled;
        using var track = new Pen(enabled ? UiTheme.Track : UiTheme.DisabledFill, 2 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new Pen(enabled ? UiTheme.Accent : UiTheme.Disabled, 2 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(track, pad, mid, Math.Max(pad, Width - pad), mid); if (x > pad) g.DrawLine(fill, pad, mid, x, mid);
        bool focusRing = Focused && ShowFocusCues;
        if (enabled && (active || Focused || hot))
        {
            float radius = 4 * s;
            g.FillEllipse(UiTheme.SharedBrush(UiTheme.Ink), x - radius, mid - radius, radius * 2, radius * 2);
            if (focusRing)
            {
                // A compact ring around the thumb fits the 12 px browse timeline.
                float width = Math.Max(1f, 1.25f * s), ring = radius + 1f * s + width / 2;
                using var pen = new Pen(UiTheme.Focus, width);
                g.DrawEllipse(pen, x - ring, mid - ring, ring * 2, ring * 2);
            }
        }
    }
    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessibility(this);
    sealed class SliderAccessibility(TimelineSlider owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.Slider;
        public override string? Description => owner.ValueText == null ? "范围 0% 到 100%，方向键微调，PageUp/PageDown 每次 10%" : "方向键微调，PageUp/PageDown 每次 10%";
        public override string? Value
        {
            get => owner.ReadableValue;
            set
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                string text = value.Trim();
                if (text.EndsWith('%') && double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double percent))
                    owner.Value = owner.Minimum + (int)Math.Round((owner.Maximum - owner.Minimum) * Math.Clamp(percent, 0, 100) / 100);
                else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                    owner.Value = owner.ValueText == null ? owner.Minimum + (int)Math.Round((owner.Maximum - owner.Minimum) * Math.Clamp(number, 0, 100) / 100) : (int)number;
                else return;
                owner.ValueCommitted?.Invoke(owner, EventArgs.Empty);
            }
        }
    }
}

sealed class CoverPictureBox : PictureBox
{
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var scope = UiTheme.OverlayScope(this);
        var state = e.Graphics.Save();
        e.Graphics.CompositingMode = CompositingMode.SourceCopy;
        using var fill = new SolidBrush(UiTheme.Resolve(BackColor));
        e.Graphics.FillRectangle(fill, ClientRectangle);
        e.Graphics.Restore(state);
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width <= 1 || Height <= 1) return;
        using var path = UiTheme.Round(new RectangleF(0, 0, Width, Height), UiTheme.Corner.Cover * DeviceDpi / 96f);
        var previous = Region; Region = new Region(path); previous?.Dispose();
    }
    // Paint handlers (placeholder glyphs) read the overlay palette too.
    protected override void OnPaint(PaintEventArgs e) { using var scope = UiTheme.OverlayScope(this); base.OnPaint(e); }
}

readonly record struct MediaRow(Media? Media, int Ordinal)
{
    public string Detail => Media is not { } m ? "" : m.Kind == "music" ? m.Artist : m.Category;
    public override string ToString() => Media?.Title ?? "文件已缺失的记录";
}

// One shared virtual row for playlists, the queue preview and favorites.
// Never resolve offscreen files or give the native control every track title.
sealed class TrackList : GlassDataGridView
{
    Font? secondary;
    internal Func<int, MediaRow> Read = _ => default;
    internal Func<int, MediaRow, string>? RowDetail;
    internal int PlayingOrdinal;
    internal Action<int>? MoveSelection;
    internal Action? ActivateSelection, RemoveSelection;
    internal int SelectedIndex => CurrentCellAddress.Y;
    internal MediaRow SelectedItem => ReadAt(SelectedIndex);
    MediaRow ReadAt(int index) => (uint)index < (uint)RowCount ? Read(index) : default;

    public TrackList()
    {
        DoubleBuffered = VirtualMode = ReadOnly = true;
        AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = MultiSelect = false;
        ColumnHeadersVisible = RowHeadersVisible = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        BorderStyle = BorderStyle.None; CellBorderStyle = DataGridViewCellBorderStyle.None;
        BackgroundColor = UiTheme.Surface; ForeColor = UiTheme.Ink;
        ScrollBars = ScrollBars.Vertical;
        Columns.Add(new GlassGridTextColumn { HeaderText = "曲目", SortMode = DataGridViewColumnSortMode.NotSortable, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        RowTemplate.Height = (int)(54 * DeviceDpi / 96f);
        CellValueNeeded += (_, e) => e.Value = ReadAt(e.RowIndex).ToString();
        CellMouseDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.Button == MouseButtons.Left) ActivateSelection?.Invoke(); };
    }

    internal void SelectRow(int index)
    {
        CurrentCell = (uint)index < (uint)RowCount ? Rows[index].Cells[0] : null;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Enter when ActivateSelection != null: ActivateSelection(); break;
            case Keys.Delete when RemoveSelection != null: RemoveSelection(); break;
            case Keys.Alt | Keys.Up when MoveSelection != null: MoveSelection(-1); break;
            case Keys.Alt | Keys.Down when MoveSelection != null: MoveSelection(1); break;
            case Keys.Home: SelectRow(0); break;
            case Keys.End: SelectRow(RowCount - 1); break;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
        return true;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); secondary?.Dispose(); secondary = null; }
    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Graphics == null) { base.OnCellPainting(e); return; }
        using var measurement = UiPerformance.MeasurePaint("paint_queue_item");
        var g = e.Graphics; var before = g.Save();
        try
        {
            g.SetClip(e.ClipBounds, CombineMode.Intersect);
            PaintRow(g, e.CellBounds, e.RowIndex, (e.State & DataGridViewElementStates.Selected) != 0);
            e.Handled = true;
        }
        finally { g.Restore(before); }
    }
    void PaintRow(Graphics g, Rectangle bounds, int index, bool selected)
    {
        float s = DeviceDpi / 96f; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillRectangle(UiTheme.SharedBrush(BackgroundColor), bounds);
        if (selected)
        {
            using var path = UiTheme.Round(Rectangle.Inflate(bounds, -(int)(3 * s), -(int)(3 * s)), 7 * s);
            g.FillPath(UiTheme.SharedBrush(UiTheme.AccentSoft), path);
            if (Focused && ShowFocusCues)
            {
                float inset = UiTheme.FocusInset(s) + 2 * s;
                UiTheme.FocusRing(g, RectangleF.Inflate(bounds, -inset, -inset), 7 * s, s);
            }
        }
        secondary ??= new Font(Font.FontFamily, Math.Max(8, Font.Size - 1));
        var row = ReadAt(index);
        string text = row.ToString(), detail = row.Media == null ? "" : RowDetail?.Invoke(index, row) ?? row.Detail;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var format = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        void Draw(string value, Font font, Rectangle area, Color color, StringAlignment alignment = StringAlignment.Near)
        {
            format.Alignment = alignment;
            g.DrawString(value, font, UiTheme.SharedBrush(color), area, format);
        }
        bool playing = PlayingOrdinal > 0 && row.Ordinal == PlayingOrdinal && !UiTheme.HighContrast;
        if (playing) g.FillRectangle(UiTheme.SharedBrush(UiTheme.Signal), bounds.X + 4 * s, bounds.Y + 14 * s, 2.5f * s, bounds.Height - 28 * s);
        int ordinal = row.Ordinal > 0 ? row.Ordinal : index + 1;
        int numberWidth = (int)((ordinal >= 10000 ? 62 : ordinal >= 1000 ? 50 : 38) * s);
        var minor = selected && UiTheme.HighContrast ? UiTheme.SelectionInk : UiTheme.Muted;
        Draw(ordinal.ToString("00"), secondary ?? Font, new(bounds.X, bounds.Y, numberWidth, bounds.Height),
            selected ? UiTheme.SelectionInk : UiTheme.Muted, StringAlignment.Center);
        int left = bounds.X + numberWidth + (int)(4 * s), right = bounds.Right - (int)(12 * s);
        if (row.Media != null)
        {
            string duration = MainWindow.DurationText(row.Media.Duration);
            int width = (int)(Math.Max(50, duration.Length * 9) * s);
            if (right - left > width + 104 * s)
            {
                Draw(duration, secondary ?? Font, new(right - width, bounds.Y, width, bounds.Height), minor, StringAlignment.Far);
                right -= width + (int)(10 * s);
            }
            else detail = detail.Length > 0 ? $"{duration} · {detail}" : duration;
        }
        int top = bounds.Y + (int)((detail.Length > 0 ? 8 : 17) * s), room = Math.Max(0, right - left);
        Draw(text, Font, new(left, top, room, (int)(23 * s)), playing ? UiTheme.Signal : selected ? UiTheme.SelectionInk : ForeColor);
        if (detail.Length > 0) Draw(detail, secondary ?? Font, new(left, bounds.Y + (int)(30 * s), room, (int)(19 * s)), minor);
    }
    protected override void Dispose(bool disposing) { if (disposing) secondary?.Dispose(); base.Dispose(disposing); }
}
