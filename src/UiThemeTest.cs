// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Imaging;

namespace LocalMedia;

// Headless checks for the visual design system: contrast of the palette
// roles on the glass substrate, the lyric fade floor, the shared focus ring,
// slider/button accessibility and window-bounds clamping. No window is shown.
internal static class UiThemeTest
{
    public static void Run(string data)
    {
        Directory.CreateDirectory(data);
        var log = new List<string>();
        void Check(bool ok, string label)
        {
            log.Add((ok ? "PASS " : "FAIL ") + label);
            File.WriteAllLines(Path.Combine(data, "ui-theme-test.txt"), log);
            if (!ok) throw new Exception(label);
        }
        Check(MainWindow.DurationText(25 * 3600 + 62.9) == "25:01:02"
            && MainWindow.DurationText(3600) == "01:00:00" && MainWindow.DurationText(59.99) == "00:59", "elapsed time retains complete days");
        Check(MainWindow.DurationText(double.NaN) == "—" && MainWindow.DurationText(double.MaxValue) == "—"
            && MainWindow.DurationText(-1) == "—", "invalid media durations do not throw");
        static double Luminance(Color c)
        {
            static double Channel(int v) { double s = v / 255d; return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4); }
            return .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
        }
        static double Ratio(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
        }
        static Color Blend(Color ink, Color glass, float strength) => Color.FromArgb(
            (int)(glass.R + (ink.R - glass.R) * strength), (int)(glass.G + (ink.G - glass.G) * strength), (int)(glass.B + (ink.B - glass.B) * strength));

        static bool WhiteH(Bitmap image)
        {
            Color Pixel(double x, double y) => image.GetPixel((int)(image.Width * x), (int)(image.Height * y));
            bool White(double x, double y) => Pixel(x, y) is { A: > 240, R: > 240, G: > 240, B: > 240 };
            return White(.30, .35) && White(.50, .50) && White(.70, .65)
                && Pixel(.5, .18) is { A: > 235, R: < 75, G: < 95, B: < 115 };
        }
        using (var mark = Brand.Mark())
        using (var icon = Brand.AppIcon())
        using (var shell = icon.ToBitmap())
            Check(WhiteH(mark) && WhiteH(shell), "navigation, About and the Windows app share the white H on the dark tile");

        using (var parent = new Form())
        {
            Control[] children = [new GlassTextBox(), new GlassDataGridView(), new GlassTreeView(), new UiComboBox()];
            parent.Controls.AddRange(children);
            _ = parent.Handle;
            foreach (var child in children) _ = child.Handle;
            Check(children.All(c => c.IsHandleCreated && c.Parent == parent),
                "text, grid, tree and combo boxes create real child windows on the same parent");
        }
        using (var grid = new GlassDataGridView { AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, Width = 260 })
        {
            for (int col = 0; col < 5; col++) grid.Columns.Add(new GlassGridTextColumn());
            MainWindow.FitLibraryColumns(grid);
            Check(!grid.IsHandleCreated, "fitting a detached library table never forces a child window before parenting");
        }

        using (var shelf = new VirtualMediaShelf { VideoMode = true, Size = new Size(730, 410) })
        {
            shelf.SetItems(Enumerable.Range(0, 24).Select(i => new VirtualShelfItem(i.ToString(), "视频", "")).ToArray());
            shelf.CreateControl();
            shelf.PerformLayout();
            int top = shelf.GetItemBounds(0).Top;
            int last = shelf.VisibleItemIndices[^1];
            shelf.Height = shelf.GetItemBounds(last).Bottom - 60;
            shelf.RestoreViewport(last, 0, top, reveal: true);
            Check(shelf.SelectedIndex == last && shelf.ClientRectangle.Contains(shelf.GetItemBounds(last)),
                "return to video after transport appears: selected cover, title and detail remain in view");
            shelf.RestoreViewport(0, 0, -28);
            Check(shelf.GetItemBounds(0).Top == -28, "passive restore preserves the exact clipped top row");
        }
        var colors = new[] { Color.Red, Color.Green, Color.Blue, Color.Gold };
        var art = colors.Select(color =>
        {
            var image = new Bitmap(120, 60);
            using var g = Graphics.FromImage(image); g.Clear(color);
            return image;
        }).ToArray();
        try
        {
            using var mosaic = MainWindow.CollectionImage(art);
            using var single = MainWindow.CollectionImage(art[..2]);
            Check(Enumerable.Range(0, 4).All(i => mosaic.GetPixel(120 + i % 2 * 240, 120 + i / 2 * 240).ToArgb() == colors[i].ToArgb())
                && single.GetPixel(350, 350).ToArgb() == colors[0].ToArgb(),
                "collection pictures follow item order and a partial group uses one complete cover");
        }
        finally { foreach (var image in art) image.Dispose(); }
        using (var readOnly = new SettingsDialog("信息", "", new Size(480, 320), 1, Control.DefaultFont, acceptText: null))
        using (var editable = new SettingsDialog("偏好", "", new Size(480, 320), 1, Control.DefaultFont))
        {
            Check(readOnly.CancelButton == readOnly.AcceptButton && readOnly.SaveButton.Text == "关闭",
                "informational dialogs have a single close action for Enter and Escape");
            Check(editable.CancelButton != editable.AcceptButton && editable.SaveButton.DialogResult == DialogResult.OK,
                "settings editors keep separate explicit save and cancel actions");
        }

        bool previous = UiTheme.IsLight;
        try
        {
            if (UiTheme.HighContrast) log.Add("NOTE high contrast is on: palette checks use system colours");
            foreach (bool light in new[] { false, true })
            {
                UiTheme.SetLight(light);
                string theme = light ? "light" : "dark";
                // The Acrylic substrate varies with the wallpaper; check the
                // Glass role and a brighter (light) or deeper (dark) extreme.
                Color[] substrates = light ? [UiTheme.Glass, Color.FromArgb(244, 246, 249)] : [UiTheme.Glass, Color.FromArgb(12, 14, 17)];
                if (UiTheme.HighContrast) substrates = [UiTheme.Surface];
                double Min(Color ink) => substrates.Min(s => Ratio(ink, s));
                Check(UiTheme.HighContrast || Min(UiTheme.Signal) >= 4.5 && Ratio(UiTheme.PrimaryInk, UiTheme.Signal) >= 4.5,
                    $"{theme}: active tabs and primary actions stay readable");
                Check(Min(UiTheme.Ink) >= 7, $"{theme}: ink on glass >= 7:1 ({Min(UiTheme.Ink):0.0})");
                Check(Min(UiTheme.Muted) >= 4.5, $"{theme}: muted text on glass >= 4.5:1 ({Min(UiTheme.Muted):0.0})");
                Check(Min(UiTheme.Warning) >= 4.5, $"{theme}: warning text on glass >= 4.5:1 ({Min(UiTheme.Warning):0.0})");
                Check(Min(UiTheme.Track) >= 3, $"{theme}: slider track / off toggle >= 3:1 ({Min(UiTheme.Track):0.0})");
                Check(UiTheme.HighContrast || Ratio(UiTheme.Disabled, UiTheme.DisabledFill) >= 3 && UiTheme.Disabled != UiTheme.PrimaryInk && UiTheme.DisabledFill != UiTheme.Accent,
                    $"{theme}: disabled primary text readable on its flat fill and distinct from the enabled button");
                Check(UiTheme.HighContrast || Ratio(UiTheme.PrimaryInk, UiTheme.Accent) >= 7, $"{theme}: primary button text on accent >= 7:1");
                if (!UiTheme.HighContrast)
                {
                    double near = Enumerable.Range(1, 2).Min(d => Min(Blend(UiTheme.Ink, UiTheme.Glass, ImmersiveLyrics.Strength(10 + d, 10, 10))));
                    double far = Enumerable.Range(3, 8).Min(d => Min(Blend(UiTheme.Ink, UiTheme.Glass, ImmersiveLyrics.Strength(10 + d, 10, 10))));
                    Check(near >= 4.5, $"{theme}: lyrics within two lines of the current one >= 4.5:1 ({near:0.0})");
                    Check(far >= 3, $"{theme}: distant lyrics stay readable >= 3:1 ({far:0.0})");
                }
            }
            Check(ImmersiveLyrics.Strength(4, 4, 4) == 1 && ImmersiveLyrics.Strength(5, 4, 4) > ImmersiveLyrics.Strength(7, 4, 4), "lyric emphasis is full on the current line and fades with distance");

            // Focus ring: outside the face, with an untouched gap.
            using (var bitmap = new Bitmap(60, 60, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    UiTheme.FocusRing(graphics, new RectangleF(20, 20, 20, 20), 4, 2);
                }
                bool faceClear = bitmap.GetPixel(30, 21).A == 0 && bitmap.GetPixel(30, 30).A == 0;
                bool gapClear = bitmap.GetPixel(30, 19).A < 64;
                bool ring = bitmap.GetPixel(30, 15).A > 128 || bitmap.GetPixel(30, 16).A > 128;
                Check(faceClear && gapClear && ring, "focus ring is drawn outside the control face with a gap");
                Check(Math.Abs(UiTheme.FocusInset(2) - 2 * UiTheme.FocusInset(1)) < .01f && UiTheme.FocusInset(1) >= 2.5f, "focus inset reserves ring and gap and scales with DPI");
            }

            // Slider: readable value, range, keyboard paging, accessible setter.
            using (var slider = new TimelineSlider { Minimum = 0, Maximum = 100, Value = 40, AccessibleName = "音量" })
            {
                Check(slider.AccessibilityObject.Value == "40%" && slider.AccessibilityObject.Role == AccessibleRole.Slider, "slider exposes a readable percent value and the slider role");
                slider.Step(Keys.PageUp); bool up = slider.Value == 50;
                slider.Step(Keys.PageDown); slider.Step(Keys.PageDown); bool down = slider.Value == 30;
                slider.Step(Keys.End); bool end = slider.Value == 100;
                slider.Step(Keys.Home); bool home = slider.Value == 0;
                Check(up && down && end && home, "slider PageUp/PageDown step 10% and Home/End reach the ends");
                slider.AccessibilityObject.Value = "75%";
                Check(slider.Value == 75 && (slider.AccessibilityObject.Description ?? "").Contains("0%"), "slider value settable through accessibility and range described");
            }
            using (var timeline = new TimelineSlider { Minimum = 0, Maximum = 10000, Value = 5000, ValueText = value => $"{value / 100}s" })
                Check(timeline.AccessibilityObject.Value == "50s", "timeline slider reports its time text instead of a bare number");

            // Play button name follows playback state.
            using (var play = new UiButton { Text = "播放 / 暂停", Glyph = UiTheme.Play })
            {
                bool paused = play.AccessibleName == "播放";
                play.Glyph = UiTheme.Pause;
                Check(paused && play.AccessibleName == "暂停", "play button accessible name reflects 播放/暂停");
            }
            using (var tab = new UiButton { Text = "音乐", Style = UiButtonStyle.Navigation, Selected = true })
                Check((tab.AccessibilityObject.State & AccessibleStates.Selected) != 0, "selected navigation button exposes the selected state");
            using (var toggle = new UiButton { Text = "随机播放", Style = UiButtonStyle.Quiet, Selected = true })
                Check((toggle.AccessibilityObject.State & AccessibleStates.Checked) != 0, "selected toggle button exposes the checked state");
            using (var disabled = new UiButton { Text = "回到当前", Enabled = false })
                Check((disabled.AccessibilityObject.State & AccessibleStates.Unavailable) != 0, "disabled button reports unavailable");

            // Restored window bounds are reachable on a connected screen.
            var area = Screen.PrimaryScreen!.WorkingArea;
            var lost = UiTheme.ClampToWorkArea(new Rectangle(area.Right + 4000, area.Bottom + 4000, 800, 600));
            var huge = UiTheme.ClampToWorkArea(new Rectangle(area.Left - 50, area.Top - 50, area.Width * 3, area.Height * 3));
            Check(Screen.AllScreens.Any(s => s.WorkingArea.Contains(lost)) && lost.Size == new Size(800, 600), "off-screen restore bounds move into a work area with their size kept");
            Check(Screen.AllScreens.Any(s => s.WorkingArea.Contains(huge)), "oversized restore bounds shrink to the work area");

            // The splash remembers the theme of the last session.
            UiTheme.SetLight(true); StartupWindow.RememberTheme(data);
            bool savedLight = StartupWindow.SavedLight(data);
            UiTheme.SetLight(false); StartupWindow.RememberTheme(data);
            Check(ShortcutCapture.Describe(Keys.Control | Keys.Right) == "Ctrl + →" && ShortcutCapture.Describe(Keys.Space) == "空格"
                && ShortcutCapture.Describe(Keys.Shift | Keys.D1) == "Shift + 1" && ShortcutCapture.Describe(Keys.F11) == "F11"
                && ShortcutCapture.Describe(Keys.None) == "未设置", "shortcuts are shown the way they are read");
            Check(savedLight && !StartupWindow.SavedLight(data) && !StartupWindow.SavedLight(Path.Combine(data, "missing")), "startup window follows the saved theme and defaults to dark");
        }
        finally { UiTheme.SetLight(previous); }
    }
}
