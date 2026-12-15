// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;

namespace LocalMedia;

public sealed partial class MainWindow
{
    void ShowMusicRights()
    {
        int P(int value) => (int)(value * dpiFactor);
        using var dialog = new SettingsDialog("在线音乐 · 开源与版权",
            "下载功能主要通过整合开源项目实现。音乐版权归相应权利人，请按来源许可使用。",
            new Size(656, 580), dpiFactor, BaseFont, null);
        dialog.Heading.BackColor = dialog.Hint.BackColor = dialog.Header.BackColor = UiTheme.Surface;
        dialog.Shown += (_, _) => dialog.Header.Invalidate(true);
        var body = dialog.Body;
        body.AutoScroll = true;
        int width = P(580);
        void Line(string value, int y, int height, bool heading = false)
        {
            var text = new Label
            {
                Text = value, UseMnemonic = false, ForeColor = heading ? UiTheme.Ink : UiTheme.Muted,
                Font = OwnedFont(heading ? 11f : 10f, heading ? FontStyle.Bold : FontStyle.Regular)
            };
            text.SetBounds(0, P(y), width, P(height));
            body.Controls.Add(text);
        }
        void Link(string label, string url, int x, int y, int w)
        {
            var button = (UiButton)Button(label, () => Try(() => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })));
            button.Font = OwnedFont(9.5f);
            button.SetBounds(P(x), P(y), P(w), P(38));
            body.Controls.Add(button);
        }
        Line("开源项目整合", 0, 27, true);
        Line("移植了 HRuiCcc 的 RuiC-MusicDock（MIT）下载测速、文件命名和片段识别逻辑。映和使用 libmpv 检查音轨，通过 SQLite 保存曲目来源与署名。", 32, 64);
        Line("收听与隐私", 102, 27, true);
        Line("主动搜索才会发送关键词。Audius 仅供在线播放，会话结束后清除缓存。官网搜索会在浏览器中打开所选平台。", 133, 53);
        Link("Audius 接口条款", "https://audius.co/documents/ApiTerms.pdf", 0, 189, 166);
        Link("Audius 隐私政策", "https://audius.co/legal/privacy-policy", 174, 189, 166);
        Line("代码许可与来源", 245, 27, true);
        Line("映和按 GPL-3.0-or-later 开源。歌曲菜单可查看许可并复制署名。", 277, 32);
        Link("查看开源许可", Path.Combine(AppContext.BaseDirectory, "OPEN_SOURCE.html"), 0, 312, 150);
        Link("映和源码仓库", "https://github.com/fengyuan0601-prog/HARMOVUE", 158, 312, 150);
        Link("上游项目", "https://github.com/HRuiCcc/RuiC-MusicDock", 316, 312, 124);
        dialog.ShowDialog(this);
    }

    // Other platforms stay in the user's browser. Selecting a menu entry is
    // the only action that sends the query there. No unofficial media APIs.
    void ShowOfficialMusic()
    {
        string query = onlineQuery.Text.Trim();
        if (query.Length == 0) { onlineQuery.Focus(); ShowNotice(OnlinePage, "先输入歌名或歌手，再选择官网。", NoticeLevel.Info); return; }
        string q = Uri.EscapeDataString(query);
        var menu = OnlineMenu();
        void Site(string label, string url) => menu.Items.Add(label, null, (_, _) => Try(() => OpenMusicPage(url)));
        menu.Items.Add(new ToolStripMenuItem("在浏览器中搜索“" + (query.Length <= 18 ? query : query[..18] + "…") + "”") { Enabled = false });
        Site("网易云音乐", $"https://music.163.com/#/search/m/?s={q}&type=1");
        Site("QQ 音乐", $"https://y.qq.com/n/ryqq/search?w={q}&t=song");
        Site("酷狗音乐", $"https://www.kugou.com/yy/html/search.html#searchType=song&searchKeyWord={q}");
        Site("Apple Music", $"https://music.apple.com/cn/search?term={q}");
        Site("5sing", $"https://5ssearch.kugou.com/home/index?keyword={q}");
        menu.Items.Add(new ToolStripSeparator());
        Site("Jamendo", $"https://www.jamendo.com/search?q={q}");
        Site("自由音乐档案", $"https://freemusicarchive.org/search?quicksearch={q}");
        Site("ccMixter", $"https://dig.ccmixter.org/search?searchp={q}");
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(officialSearch, new Point(0, officialSearch.Height));
    }
}
