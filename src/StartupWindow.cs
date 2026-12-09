// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace LocalMedia;

internal sealed class StartupWindow : Form
{
    const int DesignWidth = 416, DesignHeight = 224;
    static readonly RectangleF Track = new(158, 155, 100, 2);
    static readonly Color Silver = Color.FromArgb(237, 240, 243);
    static readonly Color Graphite = Color.FromArgb(44, 51, 59);
    readonly System.Windows.Forms.Timer animation = new() { Interval = UiTheme.Durations.Startup };
    // The splash follows the theme saved by the previous session (see
    // RememberTheme); the main store is not open yet when it appears.
    readonly bool light;
    Color Ink => light ? Graphite : Silver;
    const string ThemeHint = "startup-theme";
    internal static bool SavedLight(string data)
    {
        try { return File.ReadAllText(Path.Combine(data, ThemeHint)).Trim() == "light"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
    internal static void RememberTheme(string data)
    {
        try
        {
            string path = Path.Combine(data, ThemeHint), value = UiTheme.IsLight ? "light" : "dark";
            if (!File.Exists(path) || File.ReadAllText(path).Trim() != value) File.WriteAllText(path, value);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }
    readonly Button dismiss;
    readonly Font dismissFont = new("Segoe UI", 12f);
    Bitmap? plate;
    long animationStarted;
    bool highContrast;

    public StartupWindow(bool light = false)
    {
        this.light = light;
        Text = "HARMOVUE";
        AccessibleName = "HARMOVUE 正在启动";
        Icon = Brand.AppIcon();
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(DesignWidth, DesignHeight);
        DoubleBuffered = true;
        highContrast = SystemInformation.HighContrast;
        BackColor = highContrast ? SystemColors.Window : light ? Color.FromArgb(240, 242, 245) : Color.FromArgb(31, 33, 37);
        ForeColor = highContrast ? SystemColors.WindowText : Ink;

        dismiss = new Button
        {
            Text = "×", AccessibleName = "取消启动", Font = dismissFont,
            BackColor = Color.Transparent, ForeColor = ForeColor,
            FlatStyle = FlatStyle.Flat, Margin = Padding.Empty,
            CausesValidation = false, Cursor = Cursors.Hand
        };
        dismiss.FlatAppearance.BorderSize = 0;
        dismiss.FlatAppearance.MouseOverBackColor = highContrast ? SystemColors.Control : light ? Color.FromArgb(222, 226, 231) : Color.FromArgb(55, 59, 65);
        dismiss.FlatAppearance.MouseDownBackColor = highContrast ? SystemColors.ControlDark : light ? Color.FromArgb(208, 213, 219) : Color.FromArgb(66, 70, 76);
        dismiss.Click += (_, _) => Close();
        Controls.Add(dismiss);
        UpdateShape();

        animation.Tick += (_, _) => Invalidate(Rectangle.Inflate(Rectangle.Ceiling(ToClient(Track)), 2, 3));
    }

    protected override void OnLoad(EventArgs e)
    {
        SizeForDpi(DeviceDpi);
        CenterToScreen();
        base.OnLoad(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        SizeForDpi(e.DeviceDpiNew);
    }

    void SizeForDpi(int dpi) => ClientSize = new Size(
        (int)Math.Round(DesignWidth * dpi / 96d), (int)Math.Round(DesignHeight * dpi / 96d));

    protected override void OnShown(EventArgs e)
    {
        if (UiMotion.Enabled) animation.Start();
        base.OnShown(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Close();
        return true;
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        if (dismiss != null) UpdateShape();
    }

    RectangleF ToClient(RectangleF logical) => new(
        logical.X * ClientSize.Width / DesignWidth, logical.Y * ClientSize.Height / DesignHeight,
        logical.Width * ClientSize.Width / DesignWidth, logical.Height * ClientSize.Height / DesignHeight);

    void UpdateShape()
    {
        plate?.Dispose();
        plate = null;
        if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
        using var outline = UiTheme.Round(ClientRectangle, 25f * ClientSize.Width / DesignWidth);
        Region = new Region(outline);
        dismiss.Bounds = Rectangle.Round(ToClient(new RectangleF(363, 14, 38, 38)));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width == 0 || ClientSize.Height == 0) return;
        plate ??= RenderPlate();
        e.Graphics.DrawImageUnscaled(plate, Point.Empty);
    }

    Bitmap RenderPlate()
    {
        var image = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.ScaleTransform(ClientSize.Width / (float)DesignWidth, ClientSize.Height / (float)DesignHeight);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var bounds = new RectangleF(0, 0, DesignWidth, DesignHeight);
        using var rim = UiTheme.Round(RectangleF.Inflate(bounds, -.75f, -.75f), 24f);
        if (highContrast)
        {
            graphics.Clear(SystemColors.Window);
            using var border = new Pen(SystemColors.WindowText, 1.5f);
            graphics.DrawPath(border, rim);
            using var font = new Font("Segoe UI Semibold", 21, GraphicsUnit.Pixel);
            using var text = new SolidBrush(SystemColors.WindowText);
            using var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("HARMOVUE", font, text, new RectangleF(0, 76, DesignWidth, 48), align);
        }
        else
        {
            using var body = light
                ? new LinearGradientBrush(bounds, Color.FromArgb(250, 251, 252), Color.FromArgb(226, 230, 235), 105f)
                : new LinearGradientBrush(bounds, Color.FromArgb(43, 46, 51), Color.FromArgb(21, 23, 26), 105f);
            graphics.FillRectangle(body, bounds);
            using var reflectionShape = new GraphicsPath();
            reflectionShape.AddEllipse(-145, -160, 560, 336);
            using var reflection = new PathGradientBrush(reflectionShape)
            {
                CenterColor = light ? Color.FromArgb(150, Color.White) : Color.FromArgb(48, Silver), SurroundColors = [Color.FromArgb(0, light ? Color.White : Silver)]
            };
            graphics.FillRectangle(reflection, bounds);

            using var edge = light
                ? new LinearGradientBrush(bounds, Color.FromArgb(255, 255, 255), Color.FromArgb(178, 186, 196), 112f)
                : new LinearGradientBrush(bounds, Color.FromArgb(194, 201, 208), Color.FromArgb(67, 71, 77), 112f);
            using var outer = new Pen(edge, 1.25f);
            graphics.DrawPath(outer, rim);
            using var innerRim = UiTheme.Round(RectangleF.Inflate(bounds, -3, -3), 22f);
            using var inner = new Pen(light ? Color.FromArgb(120, Color.White) : Color.FromArgb(29, Silver));
            graphics.DrawPath(inner, innerRim);

            using var logo = Brand.Logo();
            // The approved artwork contains the separate app mark to the left of the wordmark.
            var wordmark = new RectangleF(logo.Width * .261f, logo.Height * .298f, logo.Width * .724f, logo.Height * .407f);
            if (!light) graphics.DrawImage(logo, new RectangleF(114, 91, 188, 23), wordmark, GraphicsUnit.Pixel);
            else
            {
                // The wordmark artwork is white; recolour it to graphite ink.
                using var recolour = new ImageAttributes();
                recolour.SetColorMatrix(new ColorMatrix(new[]
                {
                    new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 1, 0 }, new float[] { Graphite.R / 255f, Graphite.G / 255f, Graphite.B / 255f, 0, 1 }
                }));
                graphics.DrawImage(logo, Rectangle.Round(new RectangleF(114, 91, 188, 23)), wordmark.X, wordmark.Y, wordmark.Width, wordmark.Height, GraphicsUnit.Pixel, recolour);
            }
        }

        using var track = new SolidBrush(highContrast ? SystemColors.WindowText : Color.FromArgb(light ? 46 : 58, Ink));
        graphics.FillRectangle(track, Track);
        return image;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (animation.Enabled)
        {
            if (animationStarted == 0) animationStarted = Stopwatch.GetTimestamp();
            float phase = (float)(Stopwatch.GetElapsedTime(animationStarted).TotalMilliseconds % 1350) / 1350;
            float position = Track.Left - 34 + phase * (Track.Width + 68);
            var beam = new RectangleF(position, Track.Top, 34, Track.Height);
            var state = e.Graphics.Save();
            e.Graphics.ScaleTransform(ClientSize.Width / (float)DesignWidth, ClientSize.Height / (float)DesignHeight);
            e.Graphics.SetClip(Track, CombineMode.Intersect);
            using var light = new LinearGradientBrush(beam, Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal);
            light.InterpolationColors = new ColorBlend
            {
                Positions = [0f, .54f, 1f],
                Colors = [Color.FromArgb(0, Ink), Ink, Color.FromArgb(0, Ink)]
            };
            e.Graphics.FillRectangle(light, beam);
            e.Graphics.Restore(state);
        }
        base.OnPaint(e);
    }

    internal void Finish()
    {
        animation.Stop();
        Hide();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            animation.Dispose();
            plate?.Dispose();
            dismissFont.Dispose();
            Icon?.Dispose();
        }
        base.Dispose(disposing);
    }

    // Keep startup painting independent from the background dependency preparation.
    internal static void Run(string data, string[] args, SingleInstanceInbox inbox)
    {
        using var warmup = NativeWarmup.Begin();
        Diagnostics.TraceUi(data, "startup form begin");
        using var splash = new StartupWindow(StartupWindow.SavedLight(data));
        Diagnostics.TraceUi(data, "startup form constructed");
        void TraceFirstPaint(Form form, string phase)
        {
            if (!Diagnostics.UiTraceEnabled) return;
            void Trace(object? sender, PaintEventArgs e)
            {
                form.Paint -= Trace;
                Diagnostics.TraceUi(data, phase);
                if (phase == "main first paint") Diagnostics.FlushStartupTrace(data);
            }
            form.Paint += Trace;
        }
        TraceFirstPaint(splash, "startup first paint");
        MainWindow? window = null;
        bool ready = false, closing = false;
        void ReleasePrepared(Store? value)
        {
            try { value?.Dispose(); }
            catch (Exception error) { try { Diagnostics.Log(data, error); } catch { } }
        }
        splash.FormClosing += (_, _) => { closing = true; warmup.Dispose(); };
        splash.Shown += async (_, _) =>
        {
            Store? prepared = null;
            try
            {
                Diagnostics.TraceUi(data, splash.animation.Enabled ? "startup motion enabled" : "startup motion disabled");
                splash.Update();
                prepared = await Task.Run(() =>
                {
                    Diagnostics.TraceUi(data, "store prepare begin");
                    var store = new Store(data);
                    Diagnostics.TraceUi(data, "store prepare end");
                    return store;
                });
                Diagnostics.TraceUi(data, "startup preparation ready");
                if (closing || splash.IsDisposed) { ReleasePrepared(prepared); prepared = null; return; }
                UiMenus.Initialize();
                Diagnostics.TraceUi(data, "menus ready");
                window = new MainWindow(data, args.Where(a => a == "--test-audit-window" || a.StartsWith("--test-window-size=", StringComparison.Ordinal)).ToArray(), prepared, deferPlayback: true, nativeWarmup: warmup, startupVideoIntent: D3D11Warmup.FirstExplicitVideoIntent(args));
                prepared = null;
                bool draining = false;
                async void Drain()
                {
                    if (draining || window.IsDisposed || window.Disposing) return;
                    draining = true;
                    try
                    {
                        while (!window.IsDisposed && inbox.TryRead(out var paths))
                        {
                            window.Show();
                            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                            window.Activate();
                            try { await window.OpenPaths(paths); } catch (Exception e) { Diagnostics.Log(data, e); }
                        }
                    }
                    finally { draining = false; }
                }
                window.FormClosed += (_, _) => { StartupWindow.RememberTheme(data); ready = true; splash.Close(); };
                TraceFirstPaint(window, "main first paint");
                window.Show();
                window.Update();
                splash.Finish();
                StartupWindow.RememberTheme(data);
                inbox.Attach(() => window.BeginInvoke((Action)Drain));
            }
            catch (Exception error)
            {
                ReleasePrepared(prepared);
                if (!closing && !splash.IsDisposed)
                {
                    Diagnostics.Log(data, error); Environment.ExitCode = 1;
                    splash.Hide();
                    using (var failure = new StartupFailureWindow(data, error, splash.light)) failure.ShowDialog();
                    splash.Close();
                }
            }
        };
        Application.Run(splash);
        warmup.Dispose();
        if (ready) window?.Dispose();
    }
}

// Shown when the library cannot be opened at startup. It follows the splash
// theme, explains what happened in one line, and gives the recovery guide
// from Store.RecoveryHint as selectable text with a shortcut to the Data
// folder, instead of a bare message box.
internal sealed class StartupFailureWindow : Form
{
    // Users see a plain Chinese cause; the raw exception stays in error.log.
    static string FriendlyCause(Exception error) => error switch
    {
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 26 or 11 } => "媒体库文件已损坏，或不是 HARMOVUE 的媒体库。",
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 } => "媒体库正被其他程序占用。关闭其他 HARMOVUE 窗口后再试。",
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 } => "磁盘空间不足，媒体库无法打开。",
        Microsoft.Data.Sqlite.SqliteException => "媒体库无法读取。",
        UnauthorizedAccessException => "没有权限访问数据文件夹。",
        IOException => "数据文件夹无法读写，可能所在磁盘已断开或空间不足。",
        InvalidDataException when error.Message.Contains("更新版本", StringComparison.Ordinal) => error.Message,
        _ => "媒体库无法读取。"
    };

    public StartupFailureWindow(string data, Exception error, bool light)
    {
        bool highContrast = SystemInformation.HighContrast;
        UiTheme.SetLight(light);
        Text = "HARMOVUE · 无法打开媒体库";
        Icon = Brand.AppIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.None;
        float s = DeviceDpi / 96f;
        int P(float value) => (int)Math.Round(value * s);
        ClientSize = new Size(P(560), P(420));
        Font = new Font("Microsoft YaHei UI", UiTheme.TypeScale.Body);
        BackColor = UiTheme.Surface; ForeColor = UiTheme.Ink;
        var heading = new Label
        {
            Text = "媒体库暂时无法打开", AutoSize = false, UseMnemonic = false, ForeColor = UiTheme.Ink, BackColor = BackColor,
            Font = new Font(Font.FontFamily, UiTheme.TypeScale.Title, FontStyle.Bold), Bounds = new Rectangle(P(28), P(24), P(504), P(34))
        };
        var detail = new Label
        {
            Text = "你的媒体文件没有被修改。按下面的步骤恢复后重新打开 HARMOVUE。\n原因：" + FriendlyCause(error),
            AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = UiTheme.Muted, BackColor = BackColor,
            Font = new Font(Font.FontFamily, UiTheme.TypeScale.Label), Bounds = new Rectangle(P(28), P(62), P(504), P(46))
        };
        var plate = new SurfacePanel { Radius = (int)UiTheme.Corner.Card, BackColor = UiTheme.Surface, Bounds = new Rectangle(P(28), P(118), P(504), P(220)), Padding = new Padding(P(14)) };
        var hint = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            // Matches the middle of the plate gradient so the text field reads as part of it.
            BackColor = highContrast ? SystemColors.Window : light ? UiTheme.Surface : Color.FromArgb(33, 36, 41), ForeColor = UiTheme.Ink, Dock = DockStyle.Fill,
            Text = Store.RecoveryHint(data).ReplaceLineEndings("\r\n"), AccessibleName = "恢复指引", TabStop = true
        };
        plate.Controls.Add(hint);
        var open = new UiButton { Text = "打开数据文件夹", Glyph = UiTheme.Folder, IconOnly = false, Style = UiButtonStyle.Primary, AccessibleName = "在资源管理器中打开数据文件夹",
            Bounds = new Rectangle(P(28), P(356), P(180), P(40)) };
        var close = new UiButton { Text = "关闭", IconOnly = false, Style = UiButtonStyle.Secondary, Bounds = new Rectangle(P(432), P(356), P(100), P(40)), DialogResult = DialogResult.Cancel };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { data }, UseShellExecute = false }); }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException) { UiAccessibility.Announce(hint, "无法打开文件夹：" + data, important: true); }
        };
        Controls.AddRange([heading, detail, plate, open, close]);
        CancelButton = close;
        AcceptButton = open;
        Shown += (_, _) => { UiTheme.WindowChrome(this, false); hint.SelectionLength = 0; open.Focus(); };
    }
    protected override void Dispose(bool disposing) { if (disposing) Font?.Dispose(); base.Dispose(disposing); }
}
