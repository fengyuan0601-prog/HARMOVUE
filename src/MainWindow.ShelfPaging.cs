// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    static readonly FileProbePool shelfProbes = new();
    int videoShelfPage, musicShelfPage;
    string videoShelfKey = "", musicShelfKey = "";
    readonly Dictionary<string, (VirtualMediaShelf Shelf, string Source)> libraryShelves = [];
    string ShelfKey(string mode) => string.Join('\u001f', page, mode, group, page == "首页" ? search.Text.Trim() : "");
    // What a shelf shows, not when the library last changed: playing a song
    // bumps store.Revision (LastPlayed) but must not reset the album wall.
    internal static string ShelfSignature(IEnumerable<VirtualShelfItem> items)
    {
        var hash = new HashCode(); int count = 0;
        void Cover(Media m) => hash.Add((m, m.Path, m.CoverPath, m.Size, m.ModifiedUtc, m.NetworkHold, m.CueTrackMissing));
        foreach (var item in items)
        {
            hash.Add(item.Id); hash.Add(item.Title); hash.Add(item.Detail); count++;
            if (item.Tag is ShelfAlbum album)
            {
                foreach (var track in album.Items) hash.Add((track, track.Id));
                if (album.Items.FirstOrDefault() is { } first) Cover(first);
            }
            if (item.Tag is CollectionTile tile)
            {
                hash.Add(tile.List);
                foreach (var medium in tile.Art) Cover(medium);
            }
        }
        return count + ":" + hash.ToHashCode().ToString("x8");
    }
    string ShelfSource(string key, int index) => $"{key}|{index}|{store.Revision}|{searchRevision}|{searchPending}";
    VirtualMediaShelf AcquireShelf(string name, string source, bool video, out bool unchanged)
    {
        if (libraryShelves.TryGetValue(name, out var cached) && !cached.Shelf.IsDisposed)
        {
            unchanged = cached.Source == source;
            if (!unchanged) { foreach (Control child in cached.Shelf.Controls.Cast<Control>().ToArray()) Release(child); cached.Shelf.Footer = null; libraryShelves[name] = (cached.Shelf, source); }
            return cached.Shelf;
        }
        unchanged = false;
        var shelf = new VirtualMediaShelf { Dock = DockStyle.Fill, VideoMode = video, UiScale = DeviceDpi / 96f, Font = OwnedFont(11) };
        if (video) shelf.ViewportScrolled += () => { if (videoDetails != null) CloseVideoDetails(false); };
        libraryShelves[name] = (shelf, source); return shelf;
    }
    void ShowShelf(VirtualMediaShelf shelf)
    {
        cards = shelf; layoutAlbumShelf = shelf.ArrangeShelf;
        if (shelf.Parent != content) content.Controls.Add(shelf);
        shelf.Visible = true; shelf.BringToFront();
    }
    void SetShelfFooter(VirtualMediaShelf shelf, Control? footer)
    {
        if (footer != null && dpiReady && dpiScaled.Contains(shelf)) { footer.Scale(new SizeF(dpiFactor, dpiFactor)); MarkScaled(footer); }
        shelf.Footer = footer;
    }
    bool RetainLibraryShelf(Control control) => libraryShelves.Values.Any(entry => ReferenceEquals(entry.Shelf, control));
    void HideLibraryShelves() { foreach (var entry in libraryShelves.Values) if (!entry.Shelf.IsDisposed) entry.Shelf.Visible = false; }
    void DisposeLibraryShelves() { foreach (var entry in libraryShelves.Values) entry.Shelf.Dispose(); libraryShelves.Clear(); }
    Control? ShelfPager(Control shelf, int count, int current, Action<int> select)
    {
        int pages = (count + 59) / 60;
        if (pages <= 1) return null;
        var host = new GlassFlowPanel { WrapContents = false, AutoSize = false, Margin = Padding.Empty };
        var previous = Button("‹", () => select(current - 1), 46, 36); previous.AccessibleName = "上一页"; previous.Enabled = current > 0;
        var next = Button("›", () => select(current + 1), 46, 36); next.AccessibleName = "下一页"; next.Enabled = current + 1 < pages;
        var index = Caption($"{current + 1} / {pages}", 9, UiTheme.Muted); index.TextAlign = ContentAlignment.MiddleCenter; index.Size = new Size(86, 36);
        host.Controls.AddRange([previous, index, next]); shelf.Controls.Add(host);
        return host;
    }
    void AttachMediaMenu(Media media, params Control[] targets)
    {
        var context = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
        context.Opening += (_, _) =>
        {
            foreach (ToolStripItem item in context.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
            context.Items.Clear();
            using var source = Menu(media);
            while (source.Items.Count > 0) context.Items.Add(source.Items[0]);
            context.BackColor = UiTheme.Surface; context.ForeColor = UiTheme.Ink;
        };
        foreach (Control target in targets) target.ContextMenuStrip = context;
    }
    async Task<Bitmap?> LoadShelfCover(VirtualMediaShelf shelf, VirtualShelfItem item, Media media, CancellationToken cancel)
    {
        var source = CoverSource.From(media, store.DirectoryPath);
        string cue = media.Cue;
        bool online = !media.CueTrackMissing && !HeldOffline(media) &&
            await shelfProbes.RunAsync(source.Path, () => File.Exists(source.Path) && (cue.Length == 0 || File.Exists(cue)), cancel, cue);
        cancel.ThrowIfCancellationRequested();
        shelf.UpdateDetail(item.Id, online ? item.Detail : "文件离线");
        return await Task.Run(() => ReadCover(source, cancel), cancel);
    }
}
