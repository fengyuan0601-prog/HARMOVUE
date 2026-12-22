// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    static string ProductVersionLabel => Application.ProductVersion.Split('+')[0];
    readonly List<(string Value, UiButton Button)> settingsThemeChoices = [];
    GlassCanvas? settingsPanel; int settingsScrollY;

    string settingsGroup = "常规";
    void BuildSettingsPage()
    {
        PageTabs(ref settingsTabs, "设置分类", ["常规", "媒体库", "播放", "数据", "关于"], settingsGroup, name =>
        {
            if (settingsGroup == name) return;
            settingsGroup = name;
            settingsPanel = null;
            Render();
        });
        var panel = new GlassCanvas { Dock = DockStyle.Fill, AutoScroll = true, AccessibleName = settingsGroup + "设置", Font = BaseFont };
        settingsPanel = panel;
        int restoreScroll = settingsScrollY;
        var rows = new List<SettingsRow>();
        SettingsRow Row(string title, string description, Control action, int width = 120)
        {
            var row = new SettingsRow(title, description, action, width, OwnedFont(10.5f), OwnedFont(9));
            rows.Add(row);
            panel.Controls.Add(row);
            return row;
        }
        UiButton Action(string title, Action action, int width = 120) => (UiButton)Button(title, action, width, 36);
        static UiButton Named(UiButton button, string name) { button.AccessibleName = name; return button; }
        void Toggle(string title, string description, bool value, Action<bool> set)
        {
            var toggle = new SettingsToggle { Checked = value, AccessibleName = title };
            toggle.CheckedChanged += (_, _) => Try(() => { set(toggle.Checked); store.SaveState(); UpdatePlayerChrome(); });
            Row(title, description, toggle, 52);
        }
        SettingsActionGroup ActionsFor(params (string Title, Action Action, int Width)[] entries)
        {
            var group = new SettingsActionGroup();
            foreach (var entry in entries) group.Add(Action(entry.Title, entry.Action, entry.Width), entry.Width);
            return group;
        }

        settingsThemeChoices.Clear();
        if (settingsGroup == "常规")
        {
            var themeActions = new SettingsActionGroup();
            foreach (var (value, label) in new[] { ("dark", "深色"), ("light", "浅色") })
            {
                var theme = Action(label, () => SetAppearance(value), 76);
                theme.Style = UiButtonStyle.Tab; theme.Selected = (store.State.Theme == "light" ? "light" : "dark") == value;
                theme.AccessibleName = label + "主题";
                settingsThemeChoices.Add((value, theme));
                themeActions.Add(theme, 76);
            }
            Row("主题", "切换后立即生效，正在播放的内容会继续。", themeActions, 160);
            Toggle("桌面歌词", "锁定后可从任务栏托盘解锁或关闭。", store.State.DesktopLyrics, SetDesktopLyrics);
            Toggle("关闭后继续播放", "开启后，关闭主窗口会让映和留在系统托盘。", store.State.CloseToTray, value => store.State.CloseToTray = value);
            Row("键盘快捷键", "仅在播放器窗口内生效。", Action("编辑快捷键", EditShortcuts));
        }
        else if (settingsGroup == "媒体库")
        {
            Row("媒体目录", "映和只读取媒体文件。暂停或移除目录会保留原件。", Action("添加目录", AddRoot));
            foreach (var root in store.State.Roots.ToArray())
            {
                var actions = ActionsFor((root.Paused ? "启用" : "暂停", () => ToggleRoot(root), 64),
                    ("重新关联", () => { using var folder = new FolderBrowserDialog { Description = "选择这个媒体目录的新位置" }; if (folder.ShowDialog(this) == DialogResult.OK) RelinkRoot(root, folder.SelectedPath); }, 92),
                    ("移除", () => RemoveRoot(root), 64));
                var rootStatus = Row(root.Path, root.Paused ? "已暂停" : "正在检查…", actions, 236);
                if (!root.Paused) RefreshRootAvailability(root.Path, rootStatus);
            }
            Row("重新扫描", "检查新增、变更和已缺失的视频。", ActionsFor(("开始扫描", () => { _ = ScanAll(); }, 108), ("取消扫描", () => CancelScans(), 108)), 224);
            Row("缺失视频", "为已移动的影片恢复收藏和观看进度。", Action("重新关联", RecoverMissingVideo));
            Row("失效记录", "移除文件已确认不存在的记录。离线磁盘上的记录会保留，媒体文件不受影响。", Action("检查并清理", CleanStaleRecords));
            Toggle("在线补封面", "向外部服务发送专辑名、歌手或符合条件的片名。", store.State.ArtworkEnabled, value =>
            {
                store.State.OnlineArtworkConsent = value;
                store.State.OnlineArtwork = value;
                artwork.SetEnabled(value);
                if (value) RefreshArtwork();
            });
            Toggle("自动检查目录", "每 10 分钟检查未实时监听的目录。", store.State.PeriodicScan, value => store.State.PeriodicScan = value);
            Toggle("实时监听变化", "文件变化时更新播放器记录。", store.State.WatchFolders, value => { store.State.WatchFolders = value; UpdateWatchers(); });
        }
        else if (settingsGroup == "播放")
        {
            Row("默认播放器", "在 Windows 设置中把音乐和视频文件交给 HARMOVUE 打开，资源管理器会分别显示 HARMOVUE 的音乐和视频图标。",
                Named(Action("设为默认", OpenDefaultAppsSettings, 108), "在 Windows 设置中把 HARMOVUE 设为默认播放器"), 108);
            Toggle("视频连续播放", "当前视频结束后播放队列中的下一项。", store.State.AutoNext, value => { store.State.AutoNext = value; player.ApplyEndPolicy(); });
            Toggle("随机播放", "上一首仍返回实际听过的歌曲。", store.State.Shuffle, value => store.State.Shuffle = value);
            string RepeatName() => store.State.Repeat switch { "all" => "列表循环", "one" => "单曲循环", _ => "关闭" };
            UiButton? repeat = null;
            repeat = Action(RepeatName(), () =>
            {
                string? value = Choose("循环播放", [new Choice("off", "关闭循环"), new Choice("all", "列表循环"), new Choice("one", "单曲循环")], store.State.Repeat);
                if (value == null) return;
                store.State.Repeat = value; player.ApplyRepeatPolicy(); store.SaveState();
                repeat!.Text = RepeatName(); UpdatePlayerChrome();
            });
            Row("循环模式", "应用于当前播放队列。", repeat);
            Row("音频输出", "切换输出设备后暂停，点击播放继续。", Action("选择设备", ChooseDevice));
            Row("字幕与音轨语言", "按顺序优先匹配。留空时由播放内核自动选择。", Action("编辑语言", EditLanguagePreferences));
        }
        else if (settingsGroup == "数据")
        {
            Toggle("记录播放历史", "关闭后停止记录，已有历史会保留。", store.State.RecordHistory, value => store.State.RecordHistory = value);
            Row("备份与恢复", "备份媒体库、歌单、收藏、进度和设置，媒体原文件另行保管。", ActionsFor(("导出备份", ExportSettingsBackup, 108), ("恢复备份", RestoreSettingsBackup, 108)), 224);
            Row("播放记录", "仅清除播放器记录，不改变文件、歌单或收藏。", ActionsFor(("清除历史", ClearPlayHistory, 108), ("清除进度", ClearResumeProgress, 108)), 224);
            Row("清空播放记录", "清空两个队列、续播列表和历史。保留媒体库、歌单、收藏和进度。", Named(Action("清空…", ClearAllSessions, 120), "清空播放记录"));
            Row("清空资料库", "自动备份后移除所有记录、歌单、收藏、进度和媒体目录。保留媒体原件。", Named(Action("清空…", ResetWholeLibrary, 120), "清空资料库"));
            string cache = Path.Combine(store.DirectoryPath, "cache");
            SettingsRow? cacheDetail = null;
            async void RefreshCacheSize()
            {
                try { long size = await MediaCache.GetSizeAsync(cache); if (!panel.IsDisposed && cacheDetail is { IsDisposed: false }) cacheDetail.SetDetail($"{size / 1048576d:0.0} / {MediaCache.MaximumBytes / 1048576} MiB"); }
                catch (Exception error) { Diagnostics.Log(store.DirectoryPath, error); if (cacheDetail is { IsDisposed: false }) cacheDetail.SetDetail("暂时无法读取"); }
            }
            async void ClearCache()
            {
                try { await MediaCache.ClearAsync(cache); if (!panel.IsDisposed) { RefreshCacheSize(); status.Text = "缓存已清理；正在使用的字幕会保留。"; } }
                catch (Exception error) { Diagnostics.Log(store.DirectoryPath, error); if (!IsDisposed) status.Text = "缓存暂时无法清理。"; }
            }
            cacheDetail = Row("缓存", "正在计算…", Action("清理缓存", ClearCache));
            RefreshCacheSize();
            Row("数据位置", store.DirectoryPath, Named(Action("打开文件夹", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + store.DirectoryPath + "\"") { UseShellExecute = false }), 120), "打开数据文件夹"));
        }
        else if (settingsGroup == "关于")
        {
            Row("HARMOVUE", $"版本 {ProductVersionLabel} · IDEORIN", Action("版本信息", AboutBrand));
            Row("在线音乐", "下载功能整合开源项目，音乐按来源许可使用。", Action("开源与版权", ShowMusicRights, 136));
            Toggle("检查新版本", "默认关闭。开启后每天最多通过 HTTPS 查询一次 GitHub。仅发送应用名称和版本号，不上传媒体库或个人资料。", store.State.CheckUpdates,
                value => { store.State.CheckUpdates = value; if (value && IsHandleCreated) BeginInvoke(() => CheckForUpdate(force: true)); });
        }

        bool arranging = false;
        int lastWidth = -1;
        float lastScale = 0;
        void Arrange()
        {
            if (arranging || panel.IsDisposed || dpiReady && !dpiScaled.Contains(panel)) return;
            float scale = dpiReady ? dpiFactor : 1;
            if (panel.Width == lastWidth && lastScale == scale || !IsHandleCreated) return;
            lastWidth = panel.Width; lastScale = scale;
            int yScroll = -panel.AutoScrollPosition.Y;
            arranging = true;
            panel.SuspendLayout();
            try
            {
                panel.AutoScroll = false; panel.AutoScrollMinSize = Size.Empty;
                int P(float value) => (int)(value * scale);
                int width = Math.Max(P(220), Math.Min(P(960), panel.ClientSize.Width - P(24)));
                using var graphics = CreateGraphics();
                int y = P(4);
                foreach (var row in rows)
                {
                    int height = row.Arrange(graphics, width, scale);
                    row.SetBounds(0, y, width, height);
                    y += height;
                }
                panel.AutoScrollMinSize = new Size(0, y + P(24));
            }
            finally
            {
                panel.ResumeLayout(); panel.AutoScroll = true;
                if (yScroll > 0) panel.AutoScrollPosition = new Point(0, yScroll);
                arranging = false;
            }
        }
        if (dpiReady)
        {
            panel.Scale(new SizeF(dpiFactor, dpiFactor));
            MarkScaled(panel);
        }
        panel.Width = content.DisplayRectangle.Width;
        Arrange();
        panel.Resize += (_, _) => Arrange();
        content.Controls.Add(panel); panel.BringToFront();
        if (restoreScroll > 0 && IsHandleCreated)
            BeginInvoke(() => { if (!panel.IsDisposed) panel.AutoScrollPosition = new Point(0, restoreScroll); });
    }

    async void RefreshRootAvailability(string path, SettingsRow target)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(coverLifetime.Token);
        cancel.CancelAfter(TimeSpan.FromSeconds(6));
        try { bool online = await BackgroundPaths.DirectoryExistsAsync(path, cancel.Token); if (!target.IsDisposed && !cancel.IsCancellationRequested) target.SetDetail(online ? "可用" : "离线"); }
        catch (OperationCanceledException) { if (!target.IsDisposed) target.SetDetail("暂时无法检查"); }
        catch (Exception error) { Diagnostics.Log(store.DirectoryPath, error); if (!target.IsDisposed) target.SetDetail("暂时无法检查"); }
    }
    // Destructive confirmations default to Cancel: Enter or Esc never
    // removes data, only an explicit click or Tab to the action does.
    bool ConfirmDestructive(string title, string description, string acceptText, IWin32Window? owner = null)
    {
        using var dialog = new SettingsDialog(title, "", new Size(560, 260), dpiFactor, BaseFont, acceptText);
        dialog.Body.Controls.Add(new Label { Text = description, ForeColor = UiTheme.Ink, BackColor = UiTheme.Surface, Font = BaseFont, Dock = DockStyle.Fill });
        dialog.AcceptButton = null;
        dialog.Shown += (_, _) => (dialog.CancelButton as Control)?.Focus();
        return dialog.ShowDialog(owner ?? this) == DialogResult.OK;
    }
    void ClearPlayHistory()
    {
        if (!ConfirmDestructive("清除播放历史", "清除所有歌曲和视频的最近播放时间？\n\n歌单、收藏和续播进度不受影响。此操作无法撤销。", "清除")) return;
        foreach (var media in store.Media) media.LastPlayed = null;
        _ = RunLibraryOperation("清除播放历史", () => Task.Run(store.Save), "播放历史已清除。");
    }
    void ClearResumeProgress()
    {
        if (!ConfirmDestructive("清除续播进度", "清除所有歌曲和视频的续播位置？之后会从头开始播放。\n\n观看状态、歌单和收藏不受影响。此操作无法撤销。", "清除")) return;
        foreach (var media in store.Media) media.Position = 0;
        store.State.Music.Position = store.State.Video.Position = 0;
        _ = RunLibraryOperation("清除续播进度", () => Task.Run(store.Save), "续播进度已清除。");
    }
    async void RelinkRoot(Root root, string target)
    {
        string from = root.Path;
        if (scan != null) { status.Text = "正在扫描，完成或取消后再重新关联。"; return; }
        if (await RunLibraryOperation("重新关联媒体目录", () => Task.Run(() => store.Relink(from, target)), "媒体目录已重新关联。") && !shuttingDown)
        { UpdateWatchers(); RefreshCurrentPage(); RequestVideoFileCheck(force: true); }
    }
    void ToggleRoot(Root root)
    {
        CancelScans(resume: true);
        root.Paused = !root.Paused;
        try { store.SaveState(); }
        catch { root.Paused = !root.Paused; throw; }
        UpdateWatchers(); Render();
        if (!root.Paused) _ = ResumeRoot();

        async Task ResumeRoot()
        {
            int generation = scanGeneration;
            if (scanCompletion != null) await scanCompletion;
            if (generation == scanGeneration && !root.Paused && store.State.Roots.Contains(root))
                await ScanRoot(root.Path, root);
        }
    }

    void RemoveRoot(Root root)
    {
        if (!ConfirmDestructive("移除媒体目录", $"不再扫描和监听“{root.Path}”？\n\n目录中的文件不会被删除，已有记录、收藏和歌单也会保留。", "移除")) return;
        CancelScans(resume: true);
        store.State.Roots.Remove(root); store.SaveState(); UpdateWatchers(); Render();
    }

    bool cleaningRecords;
    async void CleanStaleRecords()
    {
        if (cleaningRecords || restoringLibrary || shuttingDown) return;
        if (scan != null || applyingDirectoryRenames != null) { status.Text = "正在扫描，请在扫描完成后再清理失效记录。"; return; }
        cleaningRecords = true;
        try
        {
            status.Text = "正在检查失效记录…";
            var stale = await Task.Run(() => store.FindStaleRecords(coverLifetime.Token), coverLifetime.Token);
            if (shuttingDown || restoringLibrary) return;
            // The loaded queue belongs to the playback service; leave it intact.
            var loaded = player.Current == null ? new HashSet<string>() : player.Session.Queue.ToHashSet(StringComparer.Ordinal);
            int kept = stale.RemoveAll(m => loaded.Contains(m.Id));
            string keptNote = kept == 0 ? "" : $"当前播放队列中的 {kept} 条暂未处理，停止播放后可再清理。";
            if (stale.Count == 0) { status.Text = "没有可清理的失效记录。" + keptNote; return; }
            string sample = string.Join("、", stale.Take(3).Select(m => "“" + m.Title + "”")) + (stale.Count > 3 ? " 等" : "");
            if (!ConfirmDestructive("清理失效记录",
                $"将移除 {stale.Count} 条文件已不存在的记录，例如 {sample}。\n\n它们在歌单、收藏和队列中的引用会一并移除，媒体文件本身不受影响。此操作无法撤销，如需保留可先导出备份。",
                "移除记录")) { status.Text = "已取消清理。"; return; }
            // The question can stay open for a long time. Remove only what is
            // still missing now; a reconnected file keeps its record.
            status.Text = "正在复核失效记录…";
            var confirmed = (await Task.Run(() => store.FindStaleRecords(coverLifetime.Token), coverLifetime.Token)).ToHashSet();
            if (shuttingDown || restoringLibrary) return;
            if (player.Current != null) confirmed.RemoveWhere(m => player.Session.Queue.Contains(m.Id));
            stale.RemoveAll(m => !confirmed.Contains(m));
            if (stale.Count == 0) { status.Text = "这些文件已重新找到，没有移除任何记录。"; return; }
            int removed = store.RemoveRecords(stale);
            status.Text = $"已移除 {removed} 条失效记录。" + keptNote;
            Render();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Diagnostics.Log(store.DirectoryPath, error); if (!shuttingDown) status.Text = "清理失败：" + UserMessage(error); }
        finally { cleaningRecords = false; }
    }

    void ExportSettingsBackup()
    {
        using var dialog = new SaveFileDialog { Filter = "HARMOVUE 数据库备份|*.db", InitialDirectory = store.DirectoryPath, FileName = "HARMOVUE-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".db" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string file = dialog.FileName;
        _ = RunLibraryOperation("导出备份", () => Task.Run(() => store.Backup(file)), "备份完成；不包含媒体原文件或缓存。");
    }
    async void RestoreSettingsBackup()
    {
        if (restoringLibrary || shuttingDown) return;
        using var dialog = new OpenFileDialog { Filter = "数据库备份|*.db", InitialDirectory = store.DirectoryPath };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!ConfirmDestructive("恢复备份", $"用“{Path.GetFileName(dialog.FileName)}”替换当前的媒体库、歌单、收藏、进度和设置？\n\n当前播放会停止。恢复前的数据会自动另存一份，之后可以用“恢复备份”选择它来撤销。", "恢复")) return;
        if (ActiveTransfers > 0)
        {
            ShowNotice(OnlinePage, "请先完成或取消音乐下载，再恢复资料库。", NoticeLevel.Info);
            return;
        }
        restoringLibrary = true;
        try
        {
            CancelPendingPlayback(); openingFiles?.Cancel(); CancelScans(); CancelVideoFileCheck();
            if (scanCompletion != null) await scanCompletion;
            if (shuttingDown) return;
            await Task.Run(() => store.ValidateBackup(dialog.FileName));
            if (shuttingDown) return;
            timer.Stop(); main.Enabled = nav.Enabled = nowRail.Enabled = playerBar.Enabled = false;
            player.Clear();
            var work = Task.Run(() => store.Restore(dialog.FileName));
            restoreWork = work;
            int skippedReferences = await work;
            if (shuttingDown) return;
            downloads.Clear();
            ResetBrowser(); RefreshQueue();
            player.ApplySettings(); artwork.SetEnabled(store.State.ArtworkEnabled); volume.Value = Math.Clamp(store.State.Volume, 0, 100); UpdateWatchers(); ApplyAppearance();
            string snapshot = store.LastRestoreSnapshot is { } saved ? $"恢复前的数据已保存为 {Path.GetFileName(saved)}（数据位置文件夹内）。" : "";
            status.Text = (skippedReferences == 0 ? "恢复完成。" : $"恢复完成，已跳过 {skippedReferences} 条媒体类型不符的歌单或队列引用。") + snapshot;
            if (RestoreHeldNetworkLocations > 0) status.Text += $"已暂停 {RestoreHeldNetworkLocations} 项网络目录、媒体或附件。确认位置后，可在设置的媒体库页面启用或添加相应目录。";
            messageUntil = DateTime.Now.AddSeconds(15);
            ShowQuarantineNotice();
        }
        catch (Exception error) { Diagnostics.Log(store.DirectoryPath, error); if (!shuttingDown) status.Text = "恢复失败：" + UserMessage(error); }
        finally { restoreWork = null; restoringLibrary = false; if (!shuttingDown && !IsDisposed) { main.Enabled = nav.Enabled = nowRail.Enabled = playerBar.Enabled = true; timer.Start(); RequestVideoFileCheck(force: true); } }
    }
    TextBox SettingsTextInput(string value) => new() { Text = value, BorderStyle = BorderStyle.FixedSingle, BackColor = UiTheme.Elevated, ForeColor = UiTheme.Ink, Font = BaseFont };
    void SetAppearance(string value)
    {
        if (value is not ("dark" or "light")) return;
        store.State.Theme = value;
        store.SaveState();
        ApplyAppearanceCore(rebuild: page != "设置");
    }
    void ApplyAppearance() => ApplyAppearanceCore(rebuild: true);
    void ApplyAppearanceCore(bool rebuild)
    {
        bool previousLight = UiTheme.IsLight;
        UiTheme.SetLight(store.State.Theme == "light");
        UiTheme.RefreshControlColors(this, previousLight);
        if (musicMini is { IsDisposed: false } mini)
        {
            UiTheme.RefreshControlColors(mini, previousLight);
            UiTheme.WindowChrome(mini, true);
        }
        if (!Contains(stage)) UiTheme.RefreshControlColors(stage, previousLight);
        UiTheme.WindowChrome(this, !immersiveVideo);
        // Recreate only the browsing controls. The playback engine, its video
        // handle and both media sessions remain alive during theme changes.
        railQueueDirty = true;
        if (rebuild) Render();
        else
            foreach (var choice in settingsThemeChoices)
                if (!choice.Button.IsDisposed) choice.Button.Selected = store.State.Theme == choice.Value;
        UpdatePlayerChrome(); Invalidate(true);
    }
    void EditLanguagePreferences()
    {
        using var dialog = new SettingsDialog("首选语言", "用逗号分隔语言代码，例如 zh, eng；越靠前优先级越高。", new Size(600, 360), dpiFactor, BaseFont);
        var subtitles = SettingsTextInput(store.State.SubtitleLanguages); subtitles.AccessibleName = "字幕首选语言";
        var audio = SettingsTextInput(store.State.AudioLanguages); audio.AccessibleName = "音轨首选语言";
        AddDialogField(dialog.Body, "字幕", subtitles, 0); AddDialogField(dialog.Body, "音轨", audio, 78);
        dialog.Shown += (_, _) => { subtitles.Focus(); subtitles.SelectAll(); };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        static string Normalize(string value) => string.Join(',', value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        store.State.SubtitleLanguages = Normalize(subtitles.Text); store.State.AudioLanguages = Normalize(audio.Text);
        player.SetEngineOption("slang", store.State.SubtitleLanguages); player.SetEngineOption("alang", store.State.AudioLanguages); store.SaveState();
    }
    void AddDialogField(Panel host, string title, Control field, int top)
    {
        int P(float value) => (int)(value * dpiFactor);
        var label = new Label { Text = title, ForeColor = UiTheme.Muted, Font = BaseFont, AutoSize = false };
        host.Controls.Add(label); host.Controls.Add(field);
        void Arrange() { label.SetBounds(0, P(top), host.Width, P(26)); field.SetBounds(0, P(top + 30), host.Width, P(32)); }
        host.Resize += (_, _) => Arrange(); Arrange();
    }
    void EditShortcutPreferences()
    {
        using var dialog = new SettingsDialog("键盘快捷键", "点击右侧输入框，再按下需要的按键或组合键。", new Size(600, 580), dpiFactor, BaseFont);
        var inputs = new Dictionary<string, ShortcutCapture>();
        var rows = new List<Control>();
        void Populate(Dictionary<string, string> bindings)
        {
            foreach (var old in rows) { dialog.Body.Controls.Remove(old); old.Dispose(); }
            rows.Clear(); inputs.Clear(); int index = 0;
            foreach (var entry in bindings)
            {
                var input = new ShortcutCapture(Enum.TryParse<Keys>(entry.Value, out var key) ? key : Keys.None) { AccessibleName = entry.Key, Font = BaseFont };
                var label = new Label { Text = entry.Key, ForeColor = UiTheme.Ink, TextAlign = ContentAlignment.MiddleLeft, Font = BaseFont };
                int row = index++; dialog.Body.Controls.Add(label); dialog.Body.Controls.Add(input); inputs.Add(entry.Key, input); rows.Add(label); rows.Add(input);
                void Arrange() { if (input.IsDisposed) return; int y = (int)(row * 46 * dpiFactor); y += dialog.Body.AutoScrollPosition.Y; label.SetBounds(0, y, (int)(185 * dpiFactor), (int)(34 * dpiFactor)); input.SetBounds((int)(200 * dpiFactor), y + ((int)(34 * dpiFactor) - input.PreferredHeight) / 2, Math.Max(80, dialog.Body.ClientSize.Width - (int)(200 * dpiFactor)), input.PreferredHeight); }
                dialog.Body.ClientSizeChanged += (_, _) => Arrange(); Arrange();
            }
        }
        Populate(store.State.Shortcuts);
        var error = new Label { ForeColor = UiTheme.Warning, Font = BaseFont, Dock = DockStyle.Bottom, Height = (int)(32 * dpiFactor) };
        var reset = new UiButton { Text = "恢复默认", AccessibleName = "恢复默认快捷键", Style = UiButtonStyle.Secondary, Font = BaseFont };
        var resetRow = new Panel { Dock = DockStyle.Bottom, Height = (int)(44 * dpiFactor), BackColor = dialog.Body.BackColor };
        resetRow.Controls.Add(reset); resetRow.Resize += (_, _) => reset.SetBounds(0, (int)(4 * dpiFactor), (int)(120 * dpiFactor), (int)(36 * dpiFactor));
        reset.Click += (_, _) => { Populate(new AppState().Shortcuts); error.Text = "已恢复默认快捷键，保存后生效。"; };
        dialog.Body.Controls.Add(error); dialog.Body.Controls.Add(resetRow);
        dialog.SaveButton.DialogResult = DialogResult.None;
        dialog.SaveButton.Click += (_, _) =>
        {
            var keys = inputs.Values.Select(input => input.Binding).ToList();
            if (keys.Contains(Keys.None) || keys.Distinct().Count() != keys.Count) { error.Text = "每项都需要有效且不重复的快捷键。"; return; }
            dialog.DialogResult = DialogResult.OK; dialog.Close();
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        store.State.Shortcuts = inputs.ToDictionary(entry => entry.Key, entry => entry.Value.Binding.ToString()); store.SaveState();
    }
    string? ChooseSetting(string title, IEnumerable<Choice> options, string selected)
    {
        using var dialog = new SettingsDialog(title, "", new Size(640, 460), dpiFactor, BaseFont, "确定");
        var list = new SettingsChoiceList { Dock = DockStyle.Fill, Font = BaseFont, AccessibleName = title };
        dialog.Body.Controls.Add(list);
        foreach (var option in options) { list.Items.Add(option); if (option.Id == selected) list.SelectedItem = option; }
        dialog.SaveButton.Enabled = list.SelectedIndex >= 0;
        list.SelectedIndexChanged += (_, _) => dialog.SaveButton.Enabled = list.SelectedIndex >= 0;
        list.DoubleClick += (_, _) => { if (list.SelectedItem != null) { dialog.DialogResult = DialogResult.OK; dialog.Close(); } };
        dialog.Shown += (_, _) => list.Focus();
        return dialog.ShowDialog(this) == DialogResult.OK ? (list.SelectedItem as Choice)?.Id : null;
    }
    string? PromptSetting(string description, string value)
    {
        using var dialog = new SettingsDialog("编辑", "", new Size(620, 350), dpiFactor, BaseFont, "确定");
        var instructions = new TextBox { Text = description, ReadOnly = true, TabStop = false, Multiline = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = UiTheme.Surface, ForeColor = UiTheme.Muted, Font = BaseFont };
        var input = SettingsTextInput(value); input.Dock = DockStyle.Bottom;
        dialog.Body.Controls.Add(instructions); dialog.Body.Controls.Add(input);
        dialog.Shown += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog(this) == DialogResult.OK ? input.Text : null;
    }
}
