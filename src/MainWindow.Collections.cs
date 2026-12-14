// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    sealed record CollectionTile(MediaList List, Media[] Art);

    void BuildCollectionsPage()
    {
        var actions = Actions();
        actions.Controls.Add(Button("新建音乐歌单", () => NewList(false), 140, 36));
        actions.Controls.Add(Button("新建视频集合", () => NewList(true), 140, 36));
        actions.Controls.Add(Button("导入 M3U / M3U8", ImportList, 164, 36));
        var lists = store.State.Lists;
        int music = lists.Count(list => !list.Video);
        pageDescription.Text = $"{music} 个音乐歌单   ·   {lists.Count - music} 个视频集合";
        pageDescription.Visible = true;
        if (lists.Count == 0) { EmptyLibraryResult("还没有歌单或视频集合"); return; }

        var entries = lists.OrderBy(list => list.Video).Select((list, index) =>
        {
            // Never resolve a 100,000-track playlist just to display one tile.
            var art = store.ResolveIds(list.Items.Take(24).ToArray()).OfType<Media>()
                .Where(m => m.InLibrary && !m.CueTrackMissing && !HeldOffline(m))
                .DistinctBy(m => list.Video ? m.Id : AlbumKey(m)).Take(4).ToArray();
            string detail = list.Video ? $"视频集合 · {list.Items.Count} 部" : $"音乐歌单 · {list.Items.Count} 首";
            return new VirtualShelfItem(index.ToString(), list.Name, detail, new CollectionTile(list, art), list.Video ? UiTheme.Video : UiTheme.Music);
        }).ToArray();
        var shelf = AcquireShelf("collections", ShelfSignature(entries), false, out bool unchanged);
        if (unchanged) { ShowShelf(shelf); return; }
        shelf.AccessibleName = "歌单与集合";
        shelf.CoverLoader = CollectionArt;
        shelf.ItemClick = item => Try(() =>
        {
            var list = ((CollectionTile)item.Tag!).List;
            EditList(list);
            if (shuttingDown || page != "歌单与集合") return;
            int index = shelf.SelectedIndex;
            Render();
            if (cards is VirtualMediaShelf current) { current.SelectedIndex = Math.Max(0, index); current.Focus(); }
        });
        shelf.SetItems(entries);
        ShowShelf(shelf);
    }

    Task<Bitmap?> CollectionArt(VirtualShelfItem item, CancellationToken cancel)
    {
        var sources = ((CollectionTile)item.Tag!).Art.Select(m => CoverSource.From(m, store.DirectoryPath) with { Artwork = null }).ToArray();
        return Task.Run(async () =>
        {
            var images = new List<Bitmap>(4);
            try
            {
                foreach (var source in sources)
                {
                    if (await ReadCover(source, cancel).ConfigureAwait(false) is { } cover) images.Add(cover);
                    if (sources.Length < 4 && images.Count > 0) break;
                }
                cancel.ThrowIfCancellationRequested();
                if (images.Count == 0) return null;
                return CollectionImage(images);
            }
            finally { foreach (var image in images) image.Dispose(); }
        }, cancel);
    }

    internal static Bitmap CollectionImage(IReadOnlyList<Bitmap> images)
    {
        const int edge = 480;
        var result = new Bitmap(edge, edge);
        try
        {
            using var g = Graphics.FromImage(result);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            int half = images.Count == 4 ? edge / 2 : edge;
            for (int i = 0; i < (images.Count == 4 ? 4 : 1); i++)
            {
                var image = images[i];
                int side = Math.Min(image.Width, image.Height);
                g.DrawImage(image, new Rectangle(i % 2 * half, i / 2 * half, half, half),
                    (image.Width - side) / 2, (image.Height - side) / 2, side, side, GraphicsUnit.Pixel);
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    void NewList(bool videoList)
    {
        var n = PromptListName(videoList ? "新建视频集合" : "新建音乐歌单", "", videoList);
        if (n != null)
        {
            store.AddList(new MediaList { Name = n, Video = videoList });
            Render();
        }
    }
    void EditList(MediaList collection)
    {
        string noun = collection.Video ? "集合" : "歌单";
        int P(int n) => (int)Math.Round(n * dpiFactor);
        int height = Math.Clamp(collection.Items.Count, 4, 8) * 54 + 208;
        height = Math.Min(height, Math.Max(336, (int)(Screen.FromControl(this).WorkingArea.Height / dpiFactor) - 72));
        using var dialog = new SettingsDialog(collection.Video ? "视频集合" : "音乐歌单", " ", new Size(664, height), dpiFactor, BaseFont, "播放")
        {
            FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = true, MinimumSize = new Size(P(610), P(330))
        };
        dialog.Heading.Text = collection.Name;
        dialog.SaveButton.DialogResult = DialogResult.None;
        dialog.SaveButton.Glyph = UiTheme.Play;
        if (dialog.CancelButton is Button close) close.Text = close.AccessibleName = "关闭";
        var list = new TrackList { Dock = DockStyle.Fill, AllowDrop = true, AccessibleName = noun + "内容",
            AccessibleDescription = "拖动或按 Alt 加上下方向键排序，按 Delete 移除，按 Enter 播放。" };
        var feedback = new Label { Dock = DockStyle.Bottom, Height = P(36), ForeColor = UiTheme.Warning,
            TextAlign = ContentAlignment.MiddleLeft, Visible = false, AutoEllipsis = true, UseMnemonic = false };
        var availability = new GridFileAvailability(list);
        list.Read = i => new((uint)i < (uint)collection.Items.Count ? store.FindById(collection.Items[i]) : null, i + 1);
        list.RowDetail = (index, row) => row.Media is not { InLibrary: true } m ? "文件已缺失" : m.CueTrackMissing ? "CUE 曲目已变更"
            : availability.Get(m, index) == false ? "文件离线" : row.Detail;
        var empty = new Label { Dock = DockStyle.Fill, ForeColor = UiTheme.Muted, TextAlign = ContentAlignment.MiddleCenter,
            Text = collection.Video ? "在视频上点击右键，即可加入这个集合。" : "在歌曲上点击右键，即可加入这个歌单。" };
        dialog.Body.Controls.AddRange([list, empty, feedback]);
        var tools = new Panel { Dock = DockStyle.Right, Width = P(278) };
        dialog.Header.Controls.Add(tools); tools.SendToBack();

        bool busy = false;
        void Report(Exception e) { feedback.Text = UserMessage(e); feedback.Visible = true; }
        void Run(Action action)
        {
            if (busy) return;
            feedback.Visible = false;
            try { action(); } catch (Exception e) { Report(e); }
        }
        UiButton Command(Panel host, int x, int width, string text, Action? action, UiButtonStyle style)
        {
            var button = new UiButton { Text = text, AccessibleName = text, Style = style, Font = BaseFont, ForeColor = UiTheme.Ink };
            button.SetBounds(P(x), P(host == tools ? 5 : 24), P(width), P(36));
            if (action != null) button.Click += (_, _) => Run(action);
            host.Controls.Add(button);
            return button;
        }
        Command(tools, 0, 66, "改名", () =>
        {
            if (PromptListName("重命名" + noun, collection.Name, collection.Video, collection, dialog) is not { } name) return;
            store.EditList(collection, l => l.Name = name);
            dialog.Heading.Text = name;
        }, UiButtonStyle.Quiet);
        Command(tools, 70, 108, "导出 M3U8", () => ExportList(collection, dialog), UiButtonStyle.Quiet);
        Command(tools, 182, 96, "删除" + noun, () =>
        {
            if (!ConfirmDestructive("删除" + noun, $"删除“{collection.Name}”及其中的 {collection.Items.Count} 项条目？\n\n歌曲、视频和收藏都会保留。此操作无法撤销。", "删除", dialog)) return;
            store.RemoveList(collection); dialog.Close();
        }, UiButtonStyle.Quiet).ForeColor = UiTheme.Warning;
        var up = Command(dialog.Actions, 0, 70, "上移", null, UiButtonStyle.Secondary);
        var down = Command(dialog.Actions, 78, 70, "下移", null, UiButtonStyle.Secondary);
        var remove = Command(dialog.Actions, 156, 100, "移除所选", null, UiButtonStyle.Quiet);
        up.Click += (_, _) => Run(() => MoveTo(list.SelectedIndex, list.SelectedIndex - 1));
        down.Click += (_, _) => Run(() => MoveTo(list.SelectedIndex, list.SelectedIndex + 1));
        remove.Click += (_, _) => Run(Remove);
        void UpdateButtons()
        {
            int index = list.SelectedIndex;
            up.Enabled = !busy && index > 0;
            down.Enabled = !busy && index >= 0 && index + 1 < list.RowCount;
            remove.Enabled = !busy && index >= 0;
            tools.Enabled = !busy;
            dialog.SaveButton.Enabled = !busy && list.SelectedItem.Media != null;
        }
        void Select(int index)
        {
            int count = collection.Items.Count;
            if (list.RowCount != count) list.RowCount = count;
            if (count > 0) list.SelectRow(Math.Clamp(index, 0, count - 1));
            list.Invalidate();
            dialog.Hint.Text = collection.Video ? $"{count} 部视频" : $"{count} 首歌曲";
            list.Visible = count > 0; empty.Visible = count == 0;
            UpdateButtons();
            if (count > 0) list.Focus(); else (dialog.CancelButton as Control)?.Select();
        }
        void Remove()
        {
            int at = list.SelectedIndex;
            if (at < 0) return;
            store.EditList(collection, l => l.Items.RemoveAt(at));
            Select(at);
        }
        void MoveTo(int from, int target)
        {
            if (from < 0 || target < 0 || target >= list.RowCount || from == target) return;
            store.EditList(collection, l => { string id = l.Items[from]; l.Items.RemoveAt(from); l.Items.Insert(target, id); });
            Select(target);
        }
        async void PlaySelection()
        {
            int index = list.SelectedIndex;
            if (busy || index < 0 || index >= collection.Items.Count) return;
            busy = true; UpdateButtons();
            try
            {
                var entries = store.ResolveIds(collection.Items);
                bool resume = entries[index] is { Kind: "music", ResumeMusic: true } or { Kind: "video", Position: > 0 };
                if (await PrepareAndPlay(entries, index, resume) && !dialog.IsDisposed) dialog.Close();
            }
            catch (Exception e) { if (!dialog.IsDisposed) Report(e); }
            finally { busy = false; if (!dialog.IsDisposed) UpdateButtons(); }
        }
        dialog.SaveButton.Click += (_, _) => PlaySelection();
        list.CurrentCellChanged += (_, _) => UpdateButtons();
        list.ActivateSelection = PlaySelection;
        list.RemoveSelection = () => Run(Remove);
        list.MoveSelection = delta => Run(() => MoveTo(list.SelectedIndex, list.SelectedIndex + delta));
        EnableDragOrder(list, (from, to) => Run(() => MoveTo(from, to)));
        Select(0);
        dialog.Shown += (_, _) => Select(0);
        dialog.ShowDialog(this);
    }

    static void EnableDragOrder(TrackList list, Action<int, int> move)
    {
        int drag = -1; Point dragOrigin = Point.Empty;
        string dragToken = Guid.NewGuid().ToString("N"); const string dragFormat = "HARMOVUE.PlaylistRow";
        list.MouseDown += (_, e) => { drag = e.Button == MouseButtons.Left ? list.HitTest(e.X, e.Y).RowIndex : -1; dragOrigin = e.Location; };
        list.MouseMove += (_, e) =>
        {
            var threshold = new Rectangle(dragOrigin.X - SystemInformation.DragSize.Width / 2, dragOrigin.Y - SystemInformation.DragSize.Height / 2, SystemInformation.DragSize.Width, SystemInformation.DragSize.Height);
            if (e.Button != MouseButtons.Left || drag < 0 || threshold.Contains(e.Location)) return;
            try { list.DoDragDrop(new DataObject(dragFormat, dragToken), DragDropEffects.Move); }
            finally { drag = -1; }
        };
        void DragEffect(object? sender, DragEventArgs e) => e.Effect = drag >= 0 && Equals(e.Data?.GetData(dragFormat), dragToken) ? DragDropEffects.Move : DragDropEffects.None;
        list.DragEnter += DragEffect; list.DragOver += DragEffect;
        list.DragDrop += (_, e) =>
        {
            if (drag < 0 || drag >= list.RowCount || !Equals(e.Data?.GetData(dragFormat), dragToken)) return;
            Point point = list.PointToClient(new Point(e.X, e.Y));
            if (!list.ClientRectangle.Contains(point)) return;
            int target = list.HitTest(point.X, point.Y).RowIndex;
            if (target < 0) target = list.RowCount - 1;
            if (target == drag) return;
            move(drag, target);
        };
    }

    void ExportList(MediaList l, IWin32Window owner)
    {
        string name = string.Join("_", l.Name.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
        if (name.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            name = "HARMOVUE-" + name;
        using var f = new SaveFileDialog { Filter = "M3U8|*.m3u8", FileName = name + ".m3u8", DefaultExt = "m3u8" };
        if (f.ShowDialog(owner) != DialogResult.OK)
            return;
        PlaylistFiles.Export(store, l, f.FileName);
        status.Text = "已导出；M3U8 不保留 CUE 虚拟曲目边界。完整数据请使用备份。";
    }
    void ImportList()
    {
        using var f = new OpenFileDialog { Filter = "M3U / M3U8 歌单|*.m3u;*.m3u8" };
        if (f.ShowDialog() != DialogResult.OK)
            return;
        _ = ImportPlaylistFile(f.FileName);
    }
}
