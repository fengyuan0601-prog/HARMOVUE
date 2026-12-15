// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    SettingsDialog MusicDialog(string title, string hint, int width, int height)
    {
        var dialog = new SettingsDialog(title, hint, new Size(width, height), dpiFactor, BaseFont, null);
        dialog.Heading.BackColor = dialog.Hint.BackColor = dialog.Header.BackColor = UiTheme.Surface;
        dialog.Shown += (_, _) => dialog.Header.Invalidate(true);
        dialog.Body.AutoScroll = true;
        return dialog;
    }

    Label MusicLine(SettingsDialog dialog, string value, int x, int y, int w, int h, bool heading = false)
    {
        int P(int n) => (int)Math.Round(n * dpiFactor);
        var text = new Label
        {
            Text = value, UseMnemonic = false, AutoEllipsis = true, BackColor = UiTheme.Surface,
            ForeColor = heading ? UiTheme.Ink : UiTheme.Muted, AccessibleName = value,
            Font = OwnedFont(heading ? 10.5f : 9.5f, heading ? FontStyle.Bold : FontStyle.Regular)
        };
        text.SetBounds(P(x), P(y), P(w), P(h));
        dialog.Body.Controls.Add(text);
        return text;
    }

    UiButton MusicButton(SettingsDialog dialog, string text, int x, int y, int w, Action action)
    {
        int P(int n) => (int)Math.Round(n * dpiFactor);
        var button = (UiButton)Button(text, action);
        button.Font = OwnedFont(9.5f);
        button.AccessibleName = text;
        button.SetBounds(P(x), P(y), P(w), P(36));
        dialog.Body.Controls.Add(button);
        return button;
    }

    void ShowMusicSources()
    {
        using var dialog = MusicDialog("音源详情", "可单独选择音源，也可同时搜索默认八家或全部曲库。", 694, 638);
        MusicSource? selected = null;
        bool all = false;
        void Select(MusicSource? source, bool includeExtra = false)
        {
            selected = source;
            all = includeExtra;
            dialog.DialogResult = DialogResult.OK;
        }
        MusicLine(dialog, "默认音源  ·  RuiC-MusicDock", 0, 0, 560, 28, true);
        MusicLine(dialog, "补充曲库", 0, 278, 280, 27, true);
        for (int i = 0; i < OnlineMusic.AllSources.Length; i++)
        {
            var source = OnlineMusic.AllSources[i];
            int x = i % 2 * 322, y = i < 8 ? 34 + i / 2 * 58 : 312 + (i - 8) / 2 * 58;
            var button = MusicButton(dialog, OnlineMusic.Name(source), x, y + 2, 142, () => Select(source));
            if (chosenSource == source) button.Style = UiButtonStyle.Primary;
            string note = source switch
            {
                MusicSource.NetEase => "曲库与独立音乐人",
                MusicSource.Kuwo => "流行、民乐与器乐",
                MusicSource.FiveSing => "原创、翻唱与伴奏",
                MusicSource.Wikimedia => "开放许可录音",
                MusicSource.Audius => "音乐人发布的作品",
                MusicSource.CcMixter => "原创与混音",
                MusicSource.Jamendo => "通过 Openverse 搜索",
                MusicSource.FreeMusicArchive => "FMA 典藏录音",
                MusicSource.Archive => "FLAC 无损录音",
                MusicSource.Incompetech => "Kevin MacLeod 配乐",
                MusicSource.ScottBuckley => "电影与氛围配乐",
                _ => ""
            };
            if (results.TryGetValue(source, out var result))
            {
                note = result.Error != null ? result.Error + "，点按重试"
                    : $"{result.Items.Count(t => t.CanPlay)} 首可播\n{result.Items.Count(t => t.Download)} 首可下载";
                if (result.Error != null) button.AccessibleDescription = result.Error;
            }
            var label = MusicLine(dialog, note, x + 154, y - 3, 156, 48);
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Cursor = Cursors.Hand;
            label.Click += (_, _) => button.PerformClick();
        }
        void GroupButton(bool extended, int offset)
        {
            var button = MusicButton(dialog, GroupLabel(extended), offset, 0, 154, () => Select(null, extended));
            if (chosenSource == null && allCatalogues == extended) button.Style = UiButtonStyle.Primary;
            dialog.Actions.Controls.Add(button);
            button.Top = dialog.SaveButton.Top;
            dialog.Shown += (_, _) => button.Top = dialog.SaveButton.Top;
        }
        GroupButton(false, 0);
        GroupButton(true, 166);
        if (dialog.ShowDialog(this) == DialogResult.OK) SelectMusicSource(selected, all);
    }

    void ShowMusicOrigin(MusicOrigin origin)
    {
        using var dialog = MusicDialog("来源与许可", origin.Title, 640, 506);
        int y = 0;
        foreach (var (label, value) in new (string, string)[]
        {
            ("音源", origin.Source), ("作者与署名", origin.Author), ("上传者", origin.Uploader),
            (origin.Key.StartsWith("FiveSing:", StringComparison.Ordinal) ? "作品类型" : "专辑", origin.Collection),
            (OnlineMusic.DynamicOrigin(origin) ? "版权说明" : "使用许可", origin.License), ("作品地址", origin.Page), ("许可地址", origin.LicenseUrl)
        })
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            int height = Math.Max(32, (int)Math.Ceiling(TextRenderer.MeasureText(value, OwnedFont(9.5f),
                new Size((int)(450 * dpiFactor), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height / dpiFactor) + 14);
            MusicLine(dialog, label, 0, y, 108, 30, true);
            MusicLine(dialog, value, 112, y + 1, 452, height);
            y += height;
        }
        if (origin.Source == OnlineMusic.Name(MusicSource.Audius))
        {
            MusicLine(dialog, "原文件的下载权限由作者设置，其他用途须另外确认。", 0, y + 4, 560, 42);
            y += 48;
        }
        MusicButton(dialog, "复制来源与署名", 0, y + 12, 170, () => { CopyMusicCredit(origin); dialog.Close(); });
        dialog.ShowDialog(this);
    }

    void ShowMusicRights()
    {
        using var dialog = MusicDialog("在线音乐 · 开源与版权",
            "下载功能主要通过整合开源项目实现。音乐版权归相应权利人，请按来源许可使用。", 664, 592);
        void Copy(string label, string address, int x, int y, int width)
        {
            UiButton? button = null;
            button = MusicButton(dialog, label, x, y, width, () => Try(() =>
            {
                Clipboard.SetText(address);
                if (button != null) button.Text = "链接已复制";
            }));
        }
        MusicLine(dialog, "开源项目整合", 0, 0, 600, 26, true);
        MusicLine(dialog, "映和按 GPL-3.0-or-later 开源。在线音乐整合了 RuiC-MusicDock（MIT）的音源查询、文件命名、下载测速与片段识别逻辑，使用 libmpv 播放。", 0, 30, 590, 56);
        Copy("复制上游项目链接", "https://github.com/HRuiCcc/RuiC-MusicDock", 0, 88, 180);
        Copy("复制映和源码链接", "https://github.com/fengyuan0601-prog/HARMOVUE", 192, 88, 180);
        MusicLine(dialog, "试听与下载", 0, 148, 600, 26, true);
        MusicLine(dialog, "搜索、试听和下载均在映和内完成。实际可用范围取决于曲目、地区和作者设置。下载前会再次核对，歌曲菜单可查看来源和署名。", 0, 178, 590, 60);
        MusicLine(dialog, "按需联网", 0, 252, 600, 26, true);
        MusicLine(dialog, "提交后才会向所选曲库查询。试听数据和封面仅保留在本次会话中，已下载的录音和来源信息保存在本机。", 0, 282, 590, 58);
        Copy("复制 Audius 条款链接", "https://audius.co/documents/ApiTerms.pdf", 0, 348, 208);
        Copy("复制 Audius 隐私链接", "https://audius.co/legal/privacy-policy", 220, 348, 208);
        dialog.ShowDialog(this);
    }
}
