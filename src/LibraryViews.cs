// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    string libraryMode = "专辑", videoLibraryMode = "全部视频";
    readonly DirectoryMonitor watcher = new();
    readonly NotifyIcon tray = new() { Text = "HARMOVUE", Icon = Brand.AppIcon() };
    bool exitRequested;
    void ChooseSubtitleEncoding()
    {
        if (player.Current is not Media media) return;
        string? encoding = Choose("外挂字幕编码（对此文件保存）", [new Choice("gb18030", "简体中文 GB18030 / GBK（UTF-8 优先）"), new Choice("auto", "自动检测其他编码"), new Choice("utf-8", "UTF-8"), new Choice("big5", "繁体中文 Big5（UTF-8 优先）"), new Choice("shift_jis", "日文 Shift-JIS（UTF-8 优先）")], media.SubCodepage);
        if (encoding == null) return;
        store.EditMedia(media, m => m.SubCodepage = encoding); player.Engine.Set("sub-codepage", encoding);
        player.ReloadSubtitles();
        status.Text = "外挂字幕编码已对此文件保存；内嵌字幕仍由容器处理。";
        messageUntil = DateTime.Now.AddSeconds(8);
    }
    static string AlbumKey(Media m) => string.IsNullOrWhiteSpace(m.Album) ? "folder:" + m.Folder : (string.IsNullOrWhiteSpace(m.AlbumArtist) ? m.Artist : m.AlbumArtist) + "\u001f" + m.Album;

    void InitializeLibraryTools()
    {
        var menu = new ContextMenuStrip();
        void RestoreWindow() { Show(); WindowState = FormWindowState.Normal; Activate(); tray.Visible = store.State.DesktopLyrics; }
        menu.Items.Add("打开 HARMOVUE", null, (_, _) => RestoreWindow());
        menu.Items.Add("播放 / 暂停", null, (_, _) => TogglePlayback());
        menu.Items.Add("打开或关闭桌面歌词", null, (_, _) => ToggleDesktopLyrics());
        menu.Items.Add("锁定或解锁桌面歌词", null, (_, _) => ToggleDesktopLyricsLock());
        menu.Items.Add("退出 HARMOVUE", null, (_, _) => { exitRequested = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => RestoreWindow();
        InitializeDesktopMusic();
        UpdateWatchers();
        content.Resize += (_, _) => { if (!full && page == "正在播放" && player.Current?.Kind == "video" && stage.Parent == content) stage.Height = Math.Max((int)(150 * dpiFactor), content.Height - (int)(360 * dpiFactor)); };
    }

    void UpdateWatchers() => watcher.Configure(store.State.WatchFolders
        ? store.State.Roots.Where(r => !r.Paused).Select(r => r.Path) : []);

    void HomeDashboard() => BuildHomeDashboard();

    void AboutBrand()
    {
        using var dialog = new SettingsDialog("关于 HARMOVUE", "音乐与视频，在同一个地方。", new Size(620, 448), dpiFactor, BaseFont, acceptText: null);
        var details = new Label { Dock = DockStyle.Fill, Padding = new Padding(0, (int)(20 * dpiFactor), 0, 0), Font = BaseFont, ForeColor = UiTheme.Muted,
            Text = $"{ProductVersionLabel} · by IDEORIN\nGPL-3.0-or-later\n\n使用 libmpv 与 FFmpeg（LGPL-3.0-or-later）\n第三方版权、完整许可与对应源码见下方入口" };
        var actions = new SettingsActionGroup { Dock = DockStyle.Bottom, Height = (int)(40 * dpiFactor) };
        void Open(string path) => Try(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }));
        var licenses = new UiButton { Text = "开源许可", AccessibleName = "查看开源许可", Style = UiButtonStyle.Quiet };
        licenses.Click += (_, _) => Open(Path.Combine(AppContext.BaseDirectory, "OPEN_SOURCE.html"));
        var sources = new UiButton { Text = "源码仓库", AccessibleName = "打开 HARMOVUE 源码仓库", Style = UiButtonStyle.Quiet };
        sources.Click += (_, _) => Open("https://github.com/fengyuan0601-prog/HARMOVUE");
        actions.Add(licenses, 120); actions.Add(sources, 120);
        var image = new Panel { Dock = DockStyle.Top, Height = (int)(60 * dpiFactor), BackColor = UiTheme.Surface, AccessibleName = "HARMOVUE" };
        image.Paint += (_, e) =>
        {
            int h = Math.Min(image.Height, image.Width / 5);
            if (h > 0) Brand.DrawLogo(e.Graphics, new Rectangle((image.Width - 5 * h) / 2, 0, 5 * h, h), UiTheme.Ink);
        };
        dialog.Body.Controls.Add(details); dialog.Body.Controls.Add(actions); dialog.Body.Controls.Add(image);
        dialog.ShowDialog(this);
    }

    void GroupedMusic(string mode) => AlbumShelf(mode);

    // The folder tree is kept per library like the shelves, so expansion,
    // selection and keyboard focus survive the page rebuild that applies a
    // folder filter. Arrow keys move the selection; the filter follows after
    // a short pause so holding an arrow key does not rebuild every row.
    sealed class FolderTreeState
    {
        public required GlassTreeView Tree { get; init; }
        public required Dictionary<string, TreeNode> Nodes { get; init; }
        public required string Signature { get; init; }
        public bool Updating;
        public System.Windows.Forms.Timer? Pending;
    }
    readonly Dictionary<string, FolderTreeState> folderTrees = [];
    bool refocusFolderTree;
    bool RetainFolderTree(Control control) => folderTrees.Values.Any(state => ReferenceEquals(state.Tree, control));
    void DisposeFolderTrees()
    {
        foreach (var state in folderTrees.Values) { state.Pending?.Dispose(); state.Tree.Dispose(); }
        folderTrees.Clear();
    }

    void AddFolderTree()
    {
        string kind = page == "音乐库" ? "music" : "video";
        var folders = LibrarySnapshot().Where(m => m.Kind == kind).Select(m => m.Folder).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Scanner.Natural).ToArray();
        var roots = store.State.Roots.Select(r => r.Path.TrimEnd(Path.DirectorySeparatorChar)).ToArray();
        string signature = string.Join('\u001f', folders) + '\u001e' + string.Join('\u001f', roots) + '\u001e' + CurrentLibraryChromeEnvironment();
        if (!folderTrees.TryGetValue(kind, out var state) || state.Tree.IsDisposed || state.Signature != signature)
        {
            HashSet<string>? expanded = null; string? top = null;
            if (state is { Tree.IsDisposed: false } old)
            {
                expanded = old.Nodes.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                top = old.Tree.TopNode?.Tag as string;
                old.Pending?.Dispose(); old.Tree.Parent?.Controls.Remove(old.Tree); Release(old.Tree);
            }
            state = folderTrees[kind] = CreateFolderTree(kind, folders, signature, expanded, top);
        }
        var tree = state.Tree;
        state.Updating = true;
        try
        {
            if (group.StartsWith("目录：", StringComparison.Ordinal) && state.Nodes.TryGetValue(group[3..], out var current))
            { if (tree.SelectedNode != current) { tree.SelectedNode = current; current.EnsureVisible(); } }
            else if (tree.SelectedNode != null) tree.SelectedNode = null;
        }
        finally { state.Updating = false; }
        var host = new GlassCanvas { Dock = DockStyle.Fill };
        if (cards != null) host.Controls.Add(cards);
        else if (grid != null) host.Controls.Add(grid.Parent is GlassCanvas rowsHost ? rowsHost : grid);
        if (tree.Parent != null) tree.Parent.Controls.Remove(tree);
        host.Controls.Add(tree);
        tree.Visible = true;
        content.Controls.Add(host); host.BringToFront();
        void ArrangeTree()
        {
            if (host.IsDisposed || tree.IsDisposed || dpiReady && !dpiScaled.Contains(host)) return;
            float scale = dpiReady ? dpiFactor : 1;
            int preferred = (int)((host.ClientSize.Width / scale < 640 ? 120 : Math.Clamp(host.ClientSize.Width / scale * .25f, 200, 235)) * scale);
            tree.Width = Math.Max((int)(80 * scale), Math.Min(preferred, host.ClientSize.Width - (int)(160 * scale)));
        }
        host.Resize += (_, _) => ArrangeTree();
        if (IsHandleCreated) BeginInvoke((Action)(() => { ArrangeTree(); if (refocusFolderTree && !tree.IsDisposed && tree.Parent == host) { refocusFolderTree = false; tree.Focus(); } }));
    }

    FolderTreeState CreateFolderTree(string kind, string[] folders, string signature, HashSet<string>? expanded, string? top)
    {
        var tree = new GlassTreeView { Dock = DockStyle.Left, Width = 180, BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink, BorderStyle = BorderStyle.None, HideSelection = false, AccessibleName = kind == "music" ? "音乐文件夹" : "视频文件夹" };
        var nodes = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
        TreeNode Ensure(string path, string boundary)
        {
            if (nodes.TryGetValue(path, out var node)) return node;
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            node = new TreeNode(name.Length > 0 ? name : path) { Tag = path, ToolTipText = path };
            nodes[path] = node;
            string? parent = Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar));
            if (!path.Equals(boundary, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(parent) && parent != path) Ensure(parent, boundary).Nodes.Add(node); else tree.Nodes.Add(node);
            return node;
        }
        foreach (string folder in folders)
        {
            string boundary = store.State.Roots.Select(r => r.Path.TrimEnd(Path.DirectorySeparatorChar)).Where(p => folder.Equals(p, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Length).FirstOrDefault() ?? folder;
            Ensure(folder, boundary);
        }
        if (expanded == null) foreach (TreeNode node in tree.Nodes) node.Expand();
        else foreach (var pair in nodes) if (expanded.Contains(pair.Key)) pair.Value.Expand();
        if (top != null && nodes.TryGetValue(top, out var topNode)) tree.TopNode = topNode;
        var state = new FolderTreeState { Tree = tree, Nodes = nodes, Signature = signature };
        void Apply(string path)
        {
            if (tree.IsDisposed || page != (kind == "music" ? "音乐库" : "视频库") || group == "目录：" + path) return;
            refocusFolderTree = tree.ContainsFocus;
            PushLocation();
            group = "目录：" + path;
            Render();
        }
        tree.AfterSelect += (_, e) =>
        {
            if (state.Updating || e.Node?.Tag is not string path) return;
            state.Pending?.Stop();
            if (e.Action != TreeViewAction.ByKeyboard) { Apply(path); return; }
            state.Pending ??= new System.Windows.Forms.Timer { Interval = 280 };
            state.Pending.Tick -= OnPending; state.Pending.Tick += OnPending;
            state.Pending.Start();
        };
        void OnPending(object? sender, EventArgs e)
        {
            state.Pending?.Stop();
            if (!tree.IsDisposed && tree.SelectedNode?.Tag is string path) Apply(path);
        }
        tree.Disposed += (_, _) => state.Pending?.Dispose();
        return state;
    }
}
