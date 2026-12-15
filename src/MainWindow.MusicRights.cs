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
        using var dialog = MusicDialog("音源详情", "选择一个音源查看歌曲，或同时搜索全部可用音源。", 664, 644);
        MusicSource? selected = null;
        void Select(MusicSource? source)
        {
            selected = source;
            dialog.DialogResult = DialogResult.OK;
        }
        MusicLine(dialog, "原项目音源  ·  RuiC-MusicDock", 0, 0, 560, 28, true);
        for (int i = 0; i < OnlineMusic.Sources.Length; i++)
        {
            var source = OnlineMusic.Sources[i];
            int y = 32 + 40 * i + (i >= 5 ? 32 : 0);
            if (i == 5) MusicLine(dialog, "补充曲库", 0, y - 30, 280, 27, true);
            var button = MusicButton(dialog, OnlineMusic.Name(source), 0, y, 164, () => Select(source));
            if (chosenSource == source) button.Style = UiButtonStyle.Primary;
            string note = source switch
            {
                MusicSource.Wikimedia => "维基共享资源，开放许可与公有领域录音",
                MusicSource.Audius => "试听公开曲目，仅下载作者开放的原文件",
                MusicSource.CcMixter => "按作品许可保存混音或原创录音",
                MusicSource.Jamendo => "通过 Openverse 搜索，按许可保存 MP3",
                MusicSource.FreeMusicArchive => "互联网档案馆收录的 FMA 专区",
                MusicSource.Archive => "带许可和校验值的 FLAC 录音",
                MusicSource.Incompetech => "Kevin MacLeod 的公开配乐",
                MusicSource.ScottBuckley => "Scott Buckley 的原创配乐",
                _ => ""
            };
            if (results.TryGetValue(source, out var result))
                note = result.Error ?? $"{result.Items.Count(t => t.CanPlay)} 首可播     {result.Items.Count(t => t.Download)} 首可下载";
            MusicLine(dialog, note, 180, y + 8, 410, 26);
        }
        MusicLine(dialog, "网易云音乐、酷我音乐、5sing 尚未接入，需取得平台授权。", 0, 399, 600, 40);
        var all = MusicButton(dialog, "搜索全部音源", 0, 0, 156, () => Select(null));
        dialog.Actions.Controls.Add(all);
        all.Top = dialog.SaveButton.Top;
        dialog.Shown += (_, _) => all.Top = dialog.SaveButton.Top;
        if (dialog.ShowDialog(this) == DialogResult.OK) SelectMusicSource(selected);
    }

    void ShowMusicOrigin(MusicOrigin origin)
    {
        using var dialog = MusicDialog("来源与许可", origin.Title, 640, 506);
        int y = 0;
        foreach (var (label, value) in new (string, string)[]
        {
            ("音源", origin.Source), ("作者与署名", origin.Author), ("专辑", origin.Collection),
            ("使用许可", origin.License), ("作品地址", origin.Page), ("许可地址", origin.LicenseUrl)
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
        MusicLine(dialog, "移植了 RuiC-MusicDock（MIT）的下载测速、文件命名与片段识别逻辑。映和使用 libmpv 播放和检查录音，按 GPL-3.0-or-later 开源。", 0, 30, 590, 56);
        Copy("复制上游项目链接", "https://github.com/HRuiCcc/RuiC-MusicDock", 0, 88, 180);
        Copy("复制映和源码链接", "https://github.com/fengyuan0601-prog/HARMOVUE", 192, 88, 180);
        MusicLine(dialog, "试听与下载", 0, 148, 600, 26, true);
        MusicLine(dialog, "搜索、试听和下载都在映和内完成。下载前重新核对来源。歌曲菜单中可查看和复制署名，Audius 只保存作者明确开放的原文件。", 0, 178, 590, 60);
        MusicLine(dialog, "按需联网", 0, 252, 600, 26, true);
        MusicLine(dialog, "提交后才会向所选曲库查询。试听数据和封面仅保留在本次会话中，已下载的录音和来源信息保存在本机。", 0, 282, 590, 58);
        Copy("复制 Audius 条款链接", "https://audius.co/documents/ApiTerms.pdf", 0, 348, 208);
        Copy("复制 Audius 隐私链接", "https://audius.co/legal/privacy-policy", 220, 348, 208);
        dialog.ShowDialog(this);
    }
}
