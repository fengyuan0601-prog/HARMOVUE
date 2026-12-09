// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    // Only the two library shells are retained. Media rows, cards and search
    // results are rebuilt from Filter on every render, so metadata/scan changes
    // do not need a second data-cache invalidation system.
    readonly Dictionary<string, LibraryActionsCache> libraryActionsCache = [];
    readonly Dictionary<string, LibraryEmptyCache> libraryEmptyCache = [];
    readonly record struct LibraryChromeEnvironment(bool Light, bool HighContrast, int Dpi, float Scale);
    sealed class LibraryActionsCache
    {
        public required FlowLayoutPanel Control { get; init; }
        public required LibraryChromeEnvironment Environment { get; init; }
        public required UiButton[] Tabs { get; init; }
        public required Button Back { get; init; }
        public required UiButton Filter { get; init; }
        public required Button Play { get; init; }
        public Button? ToggleView { get; init; }
        public UiButton? Sort { get; init; }
        public Button? Details { get; init; }
        public string[] Filters { get; set; } = [];
    }
    sealed record LibraryEmptyCache(GlassCanvas Control, LibraryChromeEnvironment Environment, Action Arrange);

    LibraryChromeEnvironment CurrentLibraryChromeEnvironment() => new(UiTheme.IsLight,
        SystemInformation.HighContrast, DeviceDpi, dpiReady ? dpiFactor : DeviceDpi / 96f);

    bool RetainLibraryChrome(Control control)
    {
        if (!libraryActionsCache.Values.Any(entry => ReferenceEquals(entry.Control, control))
            && !libraryEmptyCache.Values.Any(entry => ReferenceEquals(entry.Control, control))) return false;
        return true;
    }
    void HideLibraryChrome()
    {
        foreach (var entry in libraryActionsCache.Values) if (!entry.Control.IsDisposed) entry.Control.Visible = false;
        foreach (var entry in libraryEmptyCache.Values) if (!entry.Control.IsDisposed) entry.Control.Visible = false;
    }

    void DisposeLibraryNavigationCache()
    {
        DisposeLibraryShelves();
        DisposeFolderTrees();
        var controls = libraryActionsCache.Values.Select(entry => (Control)entry.Control)
            .Concat(libraryEmptyCache.Values.Select(entry => (Control)entry.Control)).ToArray();
        // Remove ownership before Release so it actually disposes detached HWNDs.
        libraryActionsCache.Clear(); libraryEmptyCache.Clear();
        foreach (var control in controls) if (!control.IsDisposed) Release(control);
    }

    void InvalidateLibraryChromeEnvironment()
    {
        var environment = CurrentLibraryChromeEnvironment();
        // A theme/DPI change also reaches shells currently detached from the
        // form, which the normal active-control palette walk cannot refresh.
        foreach (var pair in libraryActionsCache.ToArray())
            if (pair.Value.Environment != environment)
            {
                libraryActionsCache.Remove(pair.Key);
                if (!pair.Value.Control.IsDisposed) Release(pair.Value.Control);
            }
        foreach (var pair in libraryEmptyCache.ToArray())
            if (pair.Value.Environment != environment)
            {
                libraryEmptyCache.Remove(pair.Key);
                if (!pair.Value.Control.IsDisposed) Release(pair.Value.Control);
            }
    }

    FlowLayoutPanel LibraryActions(string mode, bool emptyLibrary)
    {
        bool music = page == "音乐库";
        string[] filters = !emptyLibrary && (!music || mode == "文件夹") ? LibraryFilterOptions(music ? "music" : "video") : [];
        if (!libraryActionsCache.TryGetValue(page, out var cached) || cached.Control.IsDisposed)
            libraryActionsCache[page] = cached = CreateLibraryActions(music);

        var panel = cached.Control;
        panel.SuspendLayout();
        try
        {
            foreach (var tab in cached.Tabs)
            {
                bool selected = tab.Text == mode;
                if (tab.Selected != selected)
                {
                    tab.Selected = selected;
                    tab.ForeColor = selected ? UiTheme.Ink : UiTheme.Muted;
                }
            }
            cached.Back.Visible = !emptyLibrary && music && group != "全部";
            cached.Play.Visible = visible.Count > 0 && (music && mode == "歌曲" || group != "全部");
            if (cached.ToggleView is { } toggle)
            {
                toggle.Visible = !emptyLibrary;
                toggle.Text = useCards ? "列表视图" : "封面视图";
            }
            if (cached.Sort is { } sort) { sort.Visible = !emptyLibrary; SetPillText(sort, "排序", videoSort); }
            if (cached.Details is { } details) details.Visible = visible.Count > 0;
            var pill = cached.Filter;
            pill.Visible = filters.Length != 0;
            cached.Filters = filters;
            if (filters.Length != 0) SetPillText(pill, music ? "文件夹" : "分类", FilterLabel(filters.Contains(group) ? group : "全部"));
            if (panel.Parent != content)
            {
                // Size detached controls before WinForms creates their HWNDs.
                // Scaling an already-visible toolbar runs native layout for
                // each child and for the layered combo box.
                if (dpiReady && !dpiScaled.Contains(panel))
                {
                    panel.Scale(new SizeF(dpiFactor, dpiFactor));
                    MarkScaled(panel);
                }
                content.Controls.Add(panel);
            }
            panel.Visible = true;
            panel.BringToFront();
        }
        finally { panel.ResumeLayout(); }
        return panel;
    }

    LibraryActionsCache CreateLibraryActions(bool music)
    {
        var panel = CreateActionsSurface();
        panel.Font = BaseFont;
        panel.SuspendLayout();
        var tabs = new List<UiButton>();
        foreach (string label in music ? new[] { "歌曲", "专辑", "歌手", "文件夹" } : new[] { "全部视频", "文件夹" })
        {
            var tab = (UiButton)Button(label, () =>
            {
                if ((music ? libraryMode : videoLibraryMode) == label && group == "全部") return;
                PushLocation();
                if (music) libraryMode = label; else videoLibraryMode = label;
                group = "全部"; Render();
            }, label.Length > 2 ? 98 : 78, 40);
            tab.Font = OwnedFont(10);
            tab.Style = UiButtonStyle.Tab;
            tab.ForeColor = UiTheme.Muted;
            tab.Margin = new Padding(0, 0, 6, 4);
            tabs.Add(tab);
        }
        var back = Button("返回", () => { if (!GoBack()) { group = "全部"; Render(); } }, 112, 40); // Glyph plus label; 88 truncated to "返…".
        ((UiButton)back).Glyph = "\uE72B";
        var filter = Pill(music ? "按文件夹筛选" : "视频分类筛选");
        var play = Button("播放全部", () => { if (visible.Count > 0) Play(visible[0]); }, 110, 40);
        var toggle = music ? null : Button("列表视图", ToggleVideoView, 104, 40);
        var details = music ? null : Button("详情", () => { if (SelectedVideo(inViewport: true) is { } item) ShowVideoDetails(item); }, 72, 40);
        UiButton? sort = null;
        if (!music)
        {
            sort = Pill("视频排序");
            sort.Click += (_, _) => ShowPillMenu(sort, ["标题", "最近添加", "时长"], videoSort, value => value, ChangeVideoSort);
        }
        var cached = new LibraryActionsCache
        {
            Control = panel, Environment = CurrentLibraryChromeEnvironment(), Tabs = tabs.ToArray(),
            Back = back, Filter = filter, Play = play, ToggleView = toggle, Details = details, Sort = sort
        };
        filter.Click += (_, _) => ShowPillMenu(filter, cached.Filters, cached.Filters.Contains(group) ? group : "全部", FilterLabel, value => { if (value == group) return; PushLocation(); group = value; Render(); });
        panel.Controls.AddRange([.. tabs, back, filter, play]);
        if (toggle != null) panel.Controls.AddRange([sort!, toggle, details!]);
        panel.ResumeLayout(performLayout: false);
        return cached;
    }

    void LibraryEmptyState()
    {
        var environment = CurrentLibraryChromeEnvironment();
        if (libraryEmptyCache.TryGetValue(page, out var cached))
        {
            if (!cached.Control.IsDisposed && cached.Environment == environment)
            {
                if (cached.Control.Parent != content) content.Controls.Add(cached.Control);
                cached.Control.Visible = true; cached.Control.BringToFront();
                layoutAlbumShelf = cached.Arrange;
                return;
            }
            libraryEmptyCache.Remove(page);
            if (!cached.Control.IsDisposed) Release(cached.Control);
        }
        var welcome = new GlassCanvas { Dock = DockStyle.Fill, Font = BaseFont };
        content.Controls.Add(welcome); welcome.BringToFront();
        var arrange = AddLibraryEmptyState(welcome, page == "音乐库" ? "把喜欢的音乐，留在这里" : "把喜欢的影像，留在这里");
        libraryEmptyCache.Add(page, new(welcome, environment, arrange));
        layoutAlbumShelf = arrange;
    }
}

public sealed partial class MainWindow
{
    // Filter and sort controls are pills with the same height, radius and
    // border as the other toolbar buttons. The prefix names what they change.
    UiButton Pill(string accessibleName)
    {
        var pill = (UiButton)Button("", () => { }, 120, 40);
        pill.Style = UiButtonStyle.Secondary; pill.AccessibleName = accessibleName;
        pill.AccessibleRole = AccessibleRole.ButtonDropDown;
        pill.Font = OwnedFont(9.5f);
        return pill;
    }
    void SetPillText(UiButton pill, string prefix, string value)
    {
        string text = prefix + "：" + value + "  ▾";
        if (pill.Text == text) return;
        pill.Text = text;
        pill.AccessibleDescription = prefix + "：" + value;
        // Text is measured in device pixels; a pill not yet DPI-scaled is
        // still in logical units and is scaled with its toolbar later.
        float device = (pill.IsHandleCreated ? pill.DeviceDpi : systemDpi) / 96f; // A pill without a window still has its logical font.
        float logical = TextRenderer.MeasureText(text, pill.Font).Width / device + 36;
        float scale = dpiReady && dpiScaled.Contains(pill) ? dpiFactor : 1;
        pill.Width = (int)(Math.Clamp(logical, 96, 260) * scale);
        tips.SetToolTip(pill, pill.AccessibleDescription);
    }
    // "目录：E:\媒体\电影" shows as "电影"; "分类：课程" as "课程".
    internal static string FilterLabel(string option) =>
        option.StartsWith("目录：", StringComparison.Ordinal) || option.StartsWith("文件夹：", StringComparison.Ordinal)
            ? Path.GetFileName(option[(option.IndexOf('：') + 1)..].TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : option[(option.IndexOf('：') + 1)..]
            : option.StartsWith("分类：", StringComparison.Ordinal) ? option[3..] : option;
    void ShowPillMenu(UiButton pill, IReadOnlyList<string> options, string selected, Func<string, string> label, Action<string> choose)
    {
        var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink, ShowCheckMargin = true, ShowImageMargin = false };
        string? previousGroup = null;
        foreach (var option in options)
        {
            string section = option.StartsWith("目录：", StringComparison.Ordinal) ? "folder" : option.StartsWith("分类：", StringComparison.Ordinal) ? "category" : option is "未看" or "未看完" or "已看" ? "watch" : "all";
            if (previousGroup != null && section != previousGroup) menu.Items.Add(new ToolStripSeparator());
            previousGroup = section;
            string value = option;
            var item = new ToolStripMenuItem(label(option)) { Checked = option == selected };
            if (section == "folder") item.ToolTipText = option[3..];
            item.Click += (_, _) => Try(() => choose(value));
            menu.Items.Add(item);
        }
        menu.ShowItemToolTips = true;
        UiMenus.DisposeAfterClose(menu, this);
        menu.Show(pill, new Point(0, pill.Height + (int)(4 * (dpiReady ? dpiFactor : 1))));
    }
}
