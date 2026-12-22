// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;

namespace LocalMedia;

// Themed replacements for native message boxes and hand-typed fields, plus
// the long-running library operations that must not block the UI thread.
public sealed partial class MainWindow
{
    // ---- Text helpers -------------------------------------------------------

    // Shortens a path in the middle so the file name stays readable:
    // "E:\Media\…\Season 1\Episode.mkv". Measured with the given function.
    internal static string MiddleEllipsis(string path, int width, Func<string, int> measure)
    {
        if (width <= 0 || measure(path) <= width) return path;
        string name = Path.GetFileName(path);
        string directory = path.Length > name.Length ? path[..^name.Length] : "";
        const string mark = "…";
        if (name.Length == 0 || measure(mark + name) > width)
        {
            // Not even the name fits: keep its end, including the extension.
            for (int keep = name.Length - 1; keep > 0; keep--)
                if (measure(mark + name[^keep..]) <= width) return mark + name[^keep..];
            return mark;
        }
        int low = 0, high = directory.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (measure(directory[..middle] + mark + Path.DirectorySeparatorChar + name) <= width) low = middle; else high = middle - 1;
        }
        return low == 0 ? mark + Path.DirectorySeparatorChar + name : directory[..low] + mark + Path.DirectorySeparatorChar + name;
    }
    static string MiddleEllipsis(string path, Font font, int width) =>
        MiddleEllipsis(path, width, text => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width);

    // Keeps a label's path text middle-ellipsized as it resizes.
    internal void BindPathLabel(Label label, string path, string prefix = "")
    {
        label.AutoEllipsis = false;
        label.AccessibleName = prefix + path;
        tips.SetToolTip(label, path);
        void Fit()
        {
            if (label.IsDisposed) return;
            int used = prefix.Length == 0 ? 0 : TextRenderer.MeasureText(prefix, label.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            string text = prefix + MiddleEllipsis(path, label.Font, Math.Max(0, label.ClientSize.Width - used - (int)(12 * label.DeviceDpi / 96f)));
            if (text != label.Text) label.Text = text;
        }
        // Changing Text inside a table cell's resize re-enters the table's
        // layout and can leave the label at its default width ("…kv"), so the
        // text is refitted after the layout pass that resized it.
        bool queued = false;
        label.Resize += (_, _) =>
        {
            if (!label.IsHandleCreated) { Fit(); return; }
            if (queued) return;
            queued = true;
            label.BeginInvoke(() => { queued = false; Fit(); });
        };
        Fit();
    }

    internal static string VideoStatusText(Media m, bool playing) => playing ? "播放中" : m.Watch == "未看完" && m.Position > 0 ? $"未看完 · {Time(m.Position)}" : m.Watch;
    internal static string SizeText(long bytes) => bytes <= 0 ? "未知" : bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0#} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024):N0} KB";

    // Older probes stored both labels even on files with only one stream.
    static string CodecText(string value)
    {
        const string audioOnly = "视频： / ", videoOnly = " / 音频：";
        if (value.StartsWith(audioOnly, StringComparison.Ordinal)) value = value[audioOnly.Length..];
        if (value.EndsWith(videoOnly, StringComparison.Ordinal)) value = value[..^videoOnly.Length];
        return value is "" or "音频：" or "视频：" ? "未知" : value;
    }

    // Video detail card lines: every value has its field name.
    internal static string[] VideoDetailLines(Media media)
    {
        string dimensions = media.Width > 0 && media.Height > 0 ? $"{media.Width} × {media.Height}" : "";
        string watch = media.Watch == "未看完" && media.Position > 0 ? $"未看完（{Time(media.Position)}）" : media.Watch;
        var first = new[] { ("时长", DurationText(media.Duration)), ("观看", watch), ("画面", dimensions) };
        var second = new[] { ("格式", CodecText(media.Codec)), ("分类", media.Category.Length > 0 ? media.Category : "未分类"), ("大小", media.Size > 0 ? SizeText(media.Size) : "") };
        static string Join((string Label, string Value)[] fields) => string.Join("   ", fields.Where(f => f.Value.Length > 0 && f.Value != "—").Select(f => f.Label + "  " + f.Value));
        return [Join(first), Join(second)];
    }

    // ---- Media details (was a native MessageBox) ---------------------------

    void ShowMediaDetails(Media m)
    {
        bool video = m.Kind == "video";
        using var dialog = new SettingsDialog(video ? "视频详情" : "音乐详情", m.Title, new Size(620, 540), dpiFactor, BaseFont, acceptText: null);
        string Known(int value, string unit) => value > 0 ? value.ToString("N0", CultureInfo.CurrentCulture) + unit : "未知";
        var rows = new List<(string Label, string Value)>();
        if (video)
        {
            rows.Add(("分类", m.Category.Length > 0 ? m.Category : "未分类"));
            rows.Add(("观看", m.Watch + (m.Position > 0 && m.Watch == "未看完" ? $"（{Time(m.Position)}）" : "")));
            rows.Add(("画面", m.Width > 0 && m.Height > 0 ? $"{m.Width} × {m.Height}" : "未知"));
        }
        else
        {
            rows.Add(("歌手", m.Artist.Length > 0 ? m.Artist : "未知歌手"));
            rows.Add(("专辑", m.Album.Length > 0 ? m.Album : "未知专辑"));
            rows.Add(("采样率", Known(m.Rate, " Hz")));
            rows.Add(("位深", Known(m.Bits, " bit")));
            rows.Add(("声道", Known(m.Channels, "")));
        }
        rows.Add(("时长", DurationText(m.Duration)));
        rows.Add(("格式", CodecText(m.Codec)));
        if (m.FormatNote.Length > 0) rows.Add(("格式说明", m.FormatNote));
        rows.Add(("大小", SizeText(m.Size)));
        if (m.Cue.Length > 0) rows.Add(("CUE 起点", Time(m.Start)));
        if (player.Current?.Id == m.Id && !video)
        {
            string output = player.ReadEngineProperty("audio-out-params");
            if (!string.IsNullOrWhiteSpace(output)) rows.Add(("当前输出", output));
            string device = player.ReadEngineProperty("audio-device");
            if (!string.IsNullOrWhiteSpace(device)) rows.Add(("输出设备", device is "auto" ? "跟随 Windows 默认设备" : device));
        }
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, BackColor = UiTheme.Surface };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, (int)(92 * dpiFactor)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Label Cell(string text, Color color) => new() { Text = text, ForeColor = color, BackColor = UiTheme.Surface, Font = BaseFont, AutoSize = false, Dock = DockStyle.Fill, Height = (int)(30 * dpiFactor), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = Padding.Empty };
        foreach (var (label, value) in rows)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, (int)(30 * dpiFactor)));
            table.Controls.Add(Cell(label, UiTheme.Muted)); var cell = Cell(value, UiTheme.Ink); tips.SetToolTip(cell, value); table.Controls.Add(cell);
        }
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, (int)(30 * dpiFactor)));
        table.Controls.Add(Cell("位置", UiTheme.Muted));
        var location = Cell("", UiTheme.Ink); table.Controls.Add(location); BindPathLabel(location, m.Path);
        var reveal = new UiButton { Text = "打开所在文件夹", AccessibleName = "打开所在文件夹", Style = UiButtonStyle.Secondary, Dock = DockStyle.Bottom, Height = (int)(36 * dpiFactor), Width = (int)(150 * dpiFactor) };
        var revealHost = new Panel { Dock = DockStyle.Bottom, Height = (int)(44 * dpiFactor), BackColor = UiTheme.Surface };
        reveal.Dock = DockStyle.Left; revealHost.Padding = new Padding(0, (int)(8 * dpiFactor), 0, 0); revealHost.Controls.Add(reveal);
        reveal.Click += (_, _) => Try(() =>
        {
            if (!File.Exists(m.Path)) { ShowNotice(OpenNotice, "文件离线或已缺失，无法打开所在文件夹。", NoticeLevel.Info); return; }
            OpenInExplorer(m.Path, true);
        });
        dialog.Body.Controls.Add(table); dialog.Body.Controls.Add(revealHost);
        dialog.ShowDialog(this);
    }

    // A drive root has nothing to quote, and its last backslash would escape
    // the closing quote.
    static string Quoted(string path) => Path.GetFullPath(path) is var full && full.EndsWith('\\') ? full : "\"" + full + "\"";
    // Explorer splits its command line at commas, so the path is always quoted.
    static void OpenInExplorer(string path, bool select) => System.Diagnostics.Process.Start(
        new System.Diagnostics.ProcessStartInfo("explorer.exe", (select ? "/select," : "") + Quoted(path)) { UseShellExecute = false });

    // ---- Number stepper and choices ----------------------------------------

    sealed class SettingsStepper : Panel
    {
        readonly TextBox input;
        readonly UiButton down, up;
        readonly double minimum, maximum, step;
        readonly string unit;
        double value;
        public SettingsStepper(double value, double minimum, double maximum, double step, string unit, string name, Font font)
        {
            this.minimum = minimum; this.maximum = maximum; this.step = step; this.unit = unit;
            BackColor = UiTheme.Surface;
            input = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = UiTheme.Elevated, ForeColor = UiTheme.Ink, Font = font, TextAlign = HorizontalAlignment.Center, AccessibleName = name };
            down = new UiButton { Text = "减少" + name, AccessibleName = "减少" + name, IconOnly = true, Glyph = "\uE738", Style = UiButtonStyle.Secondary };
            up = new UiButton { Text = "增加" + name, AccessibleName = "增加" + name, IconOnly = true, Glyph = "\uE710", Style = UiButtonStyle.Secondary };
            down.Click += (_, _) => Step(-1); up.Click += (_, _) => Step(1);
            input.KeyDown += (_, e) =>
            {
                if (e.KeyCode is Keys.Up or Keys.PageUp) { Step(e.KeyCode == Keys.PageUp ? 10 : 1); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode is Keys.Down or Keys.PageDown) { Step(e.KeyCode == Keys.PageDown ? -10 : -1); e.Handled = e.SuppressKeyPress = true; }
            };
            input.Leave += (_, _) => Commit();
            Controls.AddRange([input, down, up]);
            Value = value;
        }
        // Buttons and arrow keys land on whole steps; a typed value is kept.
        void Step(int count) => Value = Math.Round((Value + count * step) / step) * step;
        void Commit() { if (TryRead(out double typed)) Value = typed; else Value = value; }
        bool TryRead(out double typed) => double.TryParse(input.Text.Replace(unit, "").Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out typed) && double.IsFinite(typed);
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public double Value
        {
            get { if (TryRead(out double typed)) return Math.Clamp(typed, minimum, maximum); return value; }
            set { this.value = Math.Clamp(Math.Round(value, 2), minimum, maximum); input.Text = this.value.ToString("0.##", CultureInfo.CurrentCulture) + unit; down.Enabled = this.value > minimum; up.Enabled = this.value < maximum; }
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int h = Height, button = h;
            down.SetBounds(0, 0, button, h); up.SetBounds(Width - button, 0, button, h);
            input.SetBounds(button + 8, Math.Max(0, (h - input.PreferredHeight) / 2), Math.Max(20, Width - button * 2 - 16), input.PreferredHeight);
        }
        public new void Focus() { input.Focus(); input.SelectAll(); }
    }

    void AddDialogRow(Panel host, string title, Control field, int top, int fieldWidth = 220)
    {
        int P(float value) => (int)(value * dpiFactor);
        var label = new Label { Text = title, ForeColor = UiTheme.Ink, BackColor = UiTheme.Surface, Font = BaseFont, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
        host.Controls.Add(label); host.Controls.Add(field);
        void Arrange() { label.SetBounds(0, P(top), Math.Max(P(80), host.Width - P(fieldWidth) - P(16)), P(36)); field.SetBounds(host.Width - P(fieldWidth), P(top), P(fieldWidth), P(36)); }
        host.Resize += (_, _) => Arrange(); Arrange();
    }

    void EditSubtitleAppearance()
    {
        if (BitmapSubtitleSelected())
        {
            ShowNotice(PlaybackNotice, "当前是图形字幕，字体和字号由字幕本身决定；可在“同步调整”中校准时间。", NoticeLevel.Info, seconds: 8);
            return;
        }
        using var dialog = new SettingsDialog("字幕外观", "默认保留 ASS/SSA 字幕自带的样式和字体。", new Size(560, 330), dpiFactor, BaseFont);
        var size = new SettingsStepper(store.State.SubtitleSize, 12, 120, 1, "", "字号", BaseFont);
        var position = new SettingsStepper(store.State.SubtitlePosition, 0, 100, 1, "%", "垂直位置", BaseFont);
        var overrideAss = new SettingsToggle { Checked = store.State.OverrideAss, AccessibleName = "覆盖 ASS 字幕样式" };
        AddDialogRow(dialog.Body, "字号", size, 0);
        AddDialogRow(dialog.Body, "垂直位置（100 为底部）", position, 48);
        AddDialogRow(dialog.Body, "覆盖 ASS 字幕样式", overrideAss, 96, 52);
        dialog.Shown += (_, _) => size.Focus();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        store.State.SubtitleSize = size.Value;
        store.State.SubtitlePosition = position.Value;
        store.State.OverrideAss = overrideAss.Checked;
        player.SetEngineOption("sub-font-size", size.Value);
        ApplyVideoSubtitlePosition();
        player.SetEngineOption("sub-ass-override", overrideAss.Checked ? "force" : "no");
        store.SaveState();
    }

    void ChooseAspectRatio()
    {
        string current = player.ReadEngineProperty("video-aspect-override");
        if (string.IsNullOrWhiteSpace(current) || current is "-1" or "-1.000000" or "no") current = "-1";
        var value = Choose("画面比例", [new Choice("-1", "自动（按原始比例）"), new Choice("16:9", "16:9 宽屏"), new Choice("4:3", "4:3 标准"), new Choice("21:9", "21:9 超宽"), new Choice("2.35:1", "2.35:1 电影"), new Choice("1:1", "1:1 方形")], current);
        if (value != null) player.Engine.Set("video-aspect-override", value);
    }

    void ChooseStopTimer()
    {
        string selected = player.StopAtEnd ? "end" : player.StopAt is { } at ? "active" : "";
        var options = new List<Choice>();
        if (player.StopAt is { } until) options.Add(new Choice("active", $"保持当前定时（{until:HH:mm} 暂停）"));
        if (player.StopAtEnd || player.StopAt != null) options.Add(new Choice("off", "取消定时"));
        string item = player.Current?.Kind == "video" ? "本集" : "本曲";
        options.Add(new Choice("end", item + "结束后停止"));
        foreach (int minutes in new[] { 15, 30, 45, 60, 90, 120 }) options.Add(new Choice(minutes.ToString(CultureInfo.InvariantCulture), minutes + " 分钟后暂停"));
        options.Add(new Choice("custom", "自定义时长…"));
        string? value = Choose("定时停止", options, selected);
        if (value is null or "active") return;
        double chosen;
        if (value == "off") { player.StopAtEnd = false; player.StopAt = null; status.Text = "已取消定时停止。"; return; }
        if (value == "end") { player.StopAtEnd = true; player.StopAt = null; status.Text = item + "结束后停止。"; return; }
        if (value == "custom")
        {
            using var dialog = new SettingsDialog("自定义定时", "", new Size(500, 220), dpiFactor, BaseFont, "开始定时");
            var minutes = new SettingsStepper(30, 1, 600, 5, " 分钟", "分钟数", BaseFont);
            AddDialogRow(dialog.Body, "多少分钟后暂停", minutes, 0, 240);
            dialog.Shown += (_, _) => minutes.Focus();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            chosen = minutes.Value;
        }
        else chosen = double.Parse(value, CultureInfo.InvariantCulture);
        player.StopAtEnd = false; player.StopAt = DateTime.Now.AddMinutes(chosen);
        status.Text = $"将在 {player.StopAt:HH:mm} 暂停。";
    }

    // Returns the entered name, or null when cancelled. Empty and duplicate
    // names are rejected in the dialog.
    string? PromptListName(string title, string value, bool videoList, MediaList? editing = null, IWin32Window? owner = null)
    {
        string noun = videoList ? "集合" : "歌单";
        using var dialog = new SettingsDialog(title, "", new Size(560, 250), dpiFactor, BaseFont, "确定");
        var input = SettingsTextInput(value); input.AccessibleName = noun + "名称"; input.MaxLength = 80;
        var error = new Label { ForeColor = UiTheme.Warning, BackColor = UiTheme.Surface, Font = BaseFont, AutoSize = false };
        AddDialogField(dialog.Body, noun + "名称", input, 0);
        dialog.Body.Controls.Add(error);
        void ArrangeError() => error.SetBounds(0, (int)(70 * dpiFactor), dialog.Body.Width, (int)(28 * dpiFactor));
        dialog.Body.Resize += (_, _) => ArrangeError(); ArrangeError();
        dialog.SaveButton.DialogResult = DialogResult.None;
        dialog.SaveButton.Click += (_, _) =>
        {
            string name = input.Text.Trim();
            string? problem = ValidateListName(name, videoList, editing);
            if (problem != null) { error.Text = problem; input.Focus(); return; }
            dialog.DialogResult = DialogResult.OK; dialog.Close();
        };
        input.TextChanged += (_, _) => error.Text = "";
        dialog.Shown += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog(owner ?? this) == DialogResult.OK ? input.Text.Trim() : null;
    }
    string? ValidateListName(string name, bool videoList, MediaList? editing) =>
        ValidateListName(name, videoList, editing, store.State.Lists);
    internal static string? ValidateListName(string name, bool videoList, MediaList? editing, IEnumerable<MediaList> lists)
    {
        string noun = videoList ? "集合" : "歌单";
        if (string.IsNullOrWhiteSpace(name)) return noun + "名称不能为空。";
        if (lists.Any(l => l != editing && l.Video == videoList && l.Name.Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase))) return $"已有同名{noun}。";
        return null;
    }

    // ---- Long-running library operations off the UI thread -----------------

    string? busyOperation;
    // Runs work on the thread pool with an in-progress notice; one at a time.
    async Task<bool> RunLibraryOperation(string progress, Func<Task> work, string? done = null)
    {
        if (busyOperation != null) { ShowNotice(QueueNotice, $"正在{busyOperation}，完成后再试。", NoticeLevel.Info); return false; }
        if (shuttingDown || restoringLibrary) return false;
        busyOperation = progress;
        ShowNotice("busy", "正在" + progress + "…", NoticeLevel.Info, seconds: 3600);
        try
        {
            await work();
            if (done != null && !shuttingDown) { status.Text = done; messageUntil = DateTime.Now.AddSeconds(8); }
            return true;
        }
        catch (Exception error) { ReportError(error, progress + "失败："); return false; }
        finally { busyOperation = null; DismissNotice("busy"); }
    }

    async Task ImportPlaylistFile(string file)
    {
        PlaylistFiles.ImportResult? prepared = null;
        bool ok = await RunLibraryOperation("导入歌单", async () => prepared = await PlaylistFiles.ImportAsync(store, file, coverLifetime.Token));
        if (!ok || prepared == null || shuttingDown) return;
        // Imported names follow the same uniqueness rule as names typed by hand.
        bool renamed = false;
        foreach (var list in prepared.Lists)
            if (ValidateListName(list.Name, list.Video, list) != null) { list.Name = UniqueListName(list.Name, list.Video); renamed = true; }
        if (renamed) store.SaveState();
        if (page == "歌单与集合") RefreshCurrentPage();
        int count = prepared.Lists.Sum(l => l.Items.Count);
        string detail = string.Join("，", new[] { prepared.Offline > 0 ? $"离线 {prepared.Offline} 项" : "", prepared.Skipped > 0 ? $"跳过 {prepared.Skipped} 项（网络地址、不支持或无效路径）" : "" }.Where(s => s.Length > 0));
        ShowNotice(OpenNotice, count == 0 ? "歌单中没有可导入的本地影音文件。" : $"已导入“{Path.GetFileNameWithoutExtension(file)}”，共 {count} 项" + (detail.Length > 0 ? "；" + detail : "") + "。音乐与视频分别保存。",
            NoticeLevel.Info, count > 0 && page != "歌单与集合" ? "查看歌单" : null, count > 0 && page != "歌单与集合" ? () => Navigate("歌单与集合") : null, 10);
    }
    string UniqueListName(string name, bool videoList)
    {
        for (int n = 2; ; n++) { string candidate = $"{name} ({n})"; if (ValidateListName(candidate, videoList, null) == null) return candidate; }
    }
}
