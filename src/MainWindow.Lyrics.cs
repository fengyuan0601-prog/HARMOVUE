// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net.Http;
using System.Text.Json;

namespace LocalMedia;

public sealed partial class MainWindow
{
    void ShowLyrics(Media media)
    {
        if (media.Kind != "music") return;
        int P(int value) => (int)(value * dpiFactor);
        int height = Math.Clamp((int)(Screen.FromControl(this).WorkingArea.Height / dpiFactor) - 72, 360, 520);
        using var dialog = new SettingsDialog("歌词", "搜索时向 LRCLIB 发送歌名和歌手。", new Size(640, height), dpiFactor, Font, "保存歌词");
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        dialog.FormClosed += (_, _) => lifetime.Cancel();

        string QueryField(string value) => string.Concat(value.Take(OnlineLyrics.QueryLength).Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        var title = SettingsTextInput(QueryField(media.Title));
        var artist = SettingsTextInput(QueryField(media.Artist));
        title.AccessibleName = "歌名"; artist.AccessibleName = "歌手";
        title.MaxLength = artist.MaxLength = OnlineLyrics.QueryLength;
        var find = new UiButton { Text = "搜索", AccessibleName = "搜索歌词", Dock = DockStyle.Fill, Style = UiButtonStyle.Secondary, Margin = new Padding(0, 0, 0, P(4)) };
        var query = new TableLayoutPanel { Dock = DockStyle.Top, Height = P(64), ColumnCount = 3, RowCount = 2, TabIndex = 0 };
        query.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        query.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        query.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, P(84)));
        query.RowStyles.Add(new RowStyle(SizeType.Absolute, P(22)));
        query.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        void AddField(string label, TextBox input, int column)
        {
            query.Controls.Add(new Label { Text = label, ForeColor = UiTheme.Muted, Dock = DockStyle.Fill, Margin = Padding.Empty }, column, 0);
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(0, P(4), P(12), 0);
            input.TabIndex = column;
            query.Controls.Add(input, column, 1);
        }
        AddField("歌名", title, 0);
        AddField("歌手", artist, 1);
        find.TabIndex = 2;
        query.Controls.Add(find, 2, 1);

        var hint = new Label
        {
            Text = "正在读取歌词…", ForeColor = UiTheme.Muted, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
        };
        var tools = new Panel { Dock = DockStyle.Top, Height = P(32) };
        var adjust = new UiButton { Text = "校准", Dock = DockStyle.Right, Width = P(68), Style = UiButtonStyle.Quiet, AccessibleName = "校准歌词时间" };
        var local = new UiButton { Text = "恢复本地歌词", Dock = DockStyle.Right, Width = P(118), Style = UiButtonStyle.Quiet, Visible = media.DownloadedLyrics != null };
        tools.Controls.AddRange([hint, adjust, local]);
        var results = new SettingsChoiceList { Dock = DockStyle.Fill, AccessibleName = "可下载的歌词", Font = Font, Visible = false };
        var preview = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
            Font = Font, BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink, AccessibleName = "歌词预览",
            Margin = new Padding(0, P(8), 0, 0)
        };
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, TabIndex = 2 };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(results, 0, 0); body.Controls.Add(preview, 0, 1);
        dialog.Body.Controls.Add(body); dialog.Body.Controls.Add(tools); dialog.Body.Controls.Add(query);

        adjust.Click += (_, _) => Try(() => AdjustLyricsTiming(dialog, media));
        local.Click += (_, _) => Try(() =>
        {
            store.SaveLyrics(media, null);
            if (player.Current?.Id == media.Id && page == "正在播放") ReadLyrics(media);
            status.Text = "已恢复本地歌词";
            messageUntil = DateTime.Now.AddSeconds(4);
            dialog.DialogResult = DialogResult.Cancel;
        });

        dialog.SaveButton.Enabled = false;
        bool startedSearch = false, searchingLyrics = false;
        void UpdateSearchButton() => find.Enabled = !searchingLyrics && !string.IsNullOrWhiteSpace(title.Text);
        void ResultListVisible(bool visible)
        {
            body.RowStyles[0].SizeType = visible ? SizeType.Percent : SizeType.Absolute;
            body.RowStyles[0].Height = visible ? 58 : 0;
            body.RowStyles[1].Height = visible ? 42 : 100;
            results.Visible = visible;
        }
        title.TextChanged += (_, _) => UpdateSearchButton();
        UpdateSearchButton();
        results.SelectedIndexChanged += (_, _) =>
        {
            var selected = results.SelectedItem as LyricsMatch;
            dialog.SaveButton.Enabled = selected != null && !searchingLyrics;
            preview.Text = selected == null ? "" : LocalLyrics.Parse(selected.Lyrics.Text, selected.Lyrics.Timed, trackRelative: true, token).Preview;
        };
        dialog.Shown += async (_, _) =>
        {
            find.Focus();
            using var localTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            localTimeout.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                var result = await LocalLyrics.ReadTrackAsync(media.Path, media.DownloadedLyrics, localTimeout.Token);
                if (token.IsCancellationRequested || startedSearch || dialog.IsDisposed) return;
                hint.Text = media.DownloadedLyrics != null ? "已保存 · LRCLIB" : result.Text == "没有本地歌词" ? "暂无歌词" : "本地歌词";
                preview.Text = result.Text == "没有本地歌词" ? "" : result.Preview;
            }
            catch (OperationCanceledException)
            {
                if (!token.IsCancellationRequested && !dialog.IsDisposed && !startedSearch) hint.Text = "暂时无法读取本地歌词";
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested || dialog.IsDisposed || startedSearch) return;
                Diagnostics.Log(store.DirectoryPath, error);
                hint.Text = "暂时无法读取本地歌词";
            }
        };
        find.Click += async (_, _) =>
        {
            if (searchingLyrics || string.IsNullOrWhiteSpace(title.Text)) return;
            startedSearch = searchingLyrics = true;
            title.ReadOnly = artist.ReadOnly = true;
            UpdateSearchButton();
            dialog.SaveButton.Enabled = false;
            results.Items.Clear();
            ResultListVisible(false);
            preview.Clear();
            hint.Text = "正在搜索…";
            try
            {
                var matches = await OnlineLyrics.Shared.SearchAsync(title.Text, artist.Text, media.Album, media.Duration, token);
                if (token.IsCancellationRequested || dialog.IsDisposed) return;
                hint.Text = matches.Count == 0 ? "没有找到歌词，可以修改歌名或歌手再试" : $"{matches.Count} 个版本";
                if (matches.Count == 0) return;
                ResultListVisible(true);
                // Owner-drawn row heights are measured when items are inserted.
                // Lay out the list first so it is measured at its visible width.
                body.PerformLayout();
                results.Items.AddRange(matches.Cast<object>().ToArray());
                results.SelectedIndex = 0;
                results.Focus();
            }
            catch (OperationCanceledException)
            {
                if (!token.IsCancellationRequested && !dialog.IsDisposed) hint.Text = "搜索超时，请重试";
            }
            catch (LyricsServiceException error)
            {
                if (!token.IsCancellationRequested && !dialog.IsDisposed) hint.Text = error.Message;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException)
            {
                if (!token.IsCancellationRequested && !dialog.IsDisposed) hint.Text = "歌词服务暂不可用，请检查网络后重试";
            }
            finally
            {
                if (!token.IsCancellationRequested && !dialog.IsDisposed)
                {
                    searchingLyrics = false;
                    title.ReadOnly = artist.ReadOnly = false;
                    UpdateSearchButton();
                    dialog.SaveButton.Enabled = results.SelectedItem is LyricsMatch;
                }
            }
        };
        void SearchFromField(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = e.SuppressKeyPress = true;
            if (find.Enabled) find.PerformClick();
        }
        title.KeyDown += SearchFromField;
        artist.KeyDown += SearchFromField;

        if (dialog.ShowDialog(this) != DialogResult.OK || results.SelectedItem is not LyricsMatch choice) return;
        store.SaveLyrics(media, choice.Lyrics);
        status.Text = "歌词已保存";
        messageUntil = DateTime.Now.AddSeconds(4);
        if (player.Current?.Id == media.Id && page == "正在播放") ReadLyrics(media);
    }

    void AdjustLyricsTiming(Form owner, Media media)
    {
        using var dialog = new SettingsDialog("歌词校准", "负数提前，正数延后，单位毫秒。", new Size(420, 218), dpiFactor, Font, "应用");
        var time = new NumericUpDown
        {
            Width = (int)(160 * dpiFactor), Dock = DockStyle.Top,
            Minimum = -SavedLyrics.MaximumAdjustmentMilliseconds, Maximum = SavedLyrics.MaximumAdjustmentMilliseconds, Increment = 100,
            Value = Math.Clamp(media.LyricsDelayMilliseconds, -SavedLyrics.MaximumAdjustmentMilliseconds, SavedLyrics.MaximumAdjustmentMilliseconds),
            BackColor = UiTheme.Elevated, ForeColor = UiTheme.Ink, AccessibleName = "歌词偏移（毫秒）"
        };
        dialog.Body.Controls.Add(time);
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        store.AdjustLyrics(media, (int)time.Value);
        if (player.Current?.Id == media.Id && page == "正在播放") ReadLyrics(media);
    }
}
