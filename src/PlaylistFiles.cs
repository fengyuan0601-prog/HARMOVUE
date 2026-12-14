// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Text;

namespace LocalMedia;

public static class PlaylistFiles
{
    public sealed record ImportResult(List<MediaList> Lists, int Offline, int Skipped);
    sealed record Prepared(string Name, List<Media> Entries, int Offline, int Skipped);

    // A local playlist grants access to the local files it lists. Nothing is
    // fetched from the network: URLs, UNC paths (\host\share\...) and
    // file://host/... entries are counted as skipped. The one exception is a
    // playlist the user opened from a share: entries on that same share are
    // kept, because the user chose to read from it.
    public static ImportResult Import(Store store, string file) => Commit(store, Prepare(store, file, default));

    // Reads tags and probes the listed files off the calling thread, then
    // commits the lists on the calling (UI) thread.
    public static async Task<ImportResult> ImportAsync(Store store, string file, CancellationToken cancel = default)
    {
        var prepared = await Task.Run(() => Prepare(store, file, cancel), cancel);
        cancel.ThrowIfCancellationRequested();
        return Commit(store, prepared);
    }

    static Prepared Prepare(Store store, string file, CancellationToken cancel)
    {
        string full = Path.GetFullPath(file);
        string directory = Path.GetDirectoryName(full)!;
        string? share = SafeValues.IsNetworkPath(full) ? Path.GetPathRoot(full) : null;
        var found = new Dictionary<string, Media>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<Media>();
        int offline = 0, skipped = 0;
        using var reader = new Enrichment.ProbeSession();
        foreach (string line in MediaText.DecodePlaylist(File.ReadAllBytes(full), directory).Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0 && !s.StartsWith('#')))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                string value = line;
                if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || Uri.TryCreate(value, UriKind.Absolute, out _) && !Path.IsPathRooted(value))
                {
                    var uri = new Uri(value);
                    // Only file:///C:/... style URIs; file://host/... is a share.
                    if (!uri.IsFile || uri.IsUnc || uri.Host.Length != 0) { skipped++; continue; }
                    value = uri.LocalPath;
                }
                if (SafeValues.IsNetworkPath(value) && !SameShare(value, share)) { skipped++; continue; }
                string path = Path.GetFullPath(value, directory);
                if (!Scanner.IsMediaPath(path) || !AllowedEntry(path, directory)) { skipped++; continue; }
                // Prefer the physical-file record; M3U cannot identify a CUE virtual boundary.
                if (!found.TryGetValue(path, out var media))
                {
                    var known = store.FindPlainRecord(path);
                    media = known?.NetworkHold == true || !File.Exists(path)
                        ? known ?? new Media { Path = path, Title = Path.GetFileNameWithoutExtension(path), Kind = Scanner.IsVideoPath(path) ? "video" : "music" }
                        : Scanner.ReadForOpen(store, path, reader, cancel);
                    found[path] = media;
                }
                if (!media.Online) offline++;
                entries.Add(media);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or UriFormatException) { skipped++; }
        }
        return new(Path.GetFileNameWithoutExtension(file), entries, offline, skipped);
    }

    internal static bool AllowedEntry(string path, string folder)
    {
        string root = Path.GetPathRoot(path)!;
        string prefix = Store.FolderPrefix(folder);
        if (!root.Equals(Path.GetPathRoot(prefix), StringComparison.OrdinalIgnoreCase) && FileProbePool.Remote(path)) return false;
        return Scanner.DirectPath(path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prefix : root, path);
    }

    static bool SameShare(string path, string? share) =>
        share != null && string.Equals(Path.GetPathRoot(path), share, StringComparison.OrdinalIgnoreCase);

    static ImportResult Commit(Store store, Prepared prepared) =>
        new(store.ImportPlaylist(prepared.Name, prepared.Entries), prepared.Offline, prepared.Skipped);

    public static void Export(Store store, MediaList list, string file)
    {
        if (!Scanner.IsPlaylistPath(file)) throw new IOException("请选择以 .m3u8 或 .m3u 结尾的歌单文件。");
        AtomicOutput.Write(file, stage =>
        {
            using var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var output = new StreamWriter(stream, new UTF8Encoding(false, true));
            output.WriteLine("#EXTM3U");
            output.WriteLine("# HARMOVUE: CUE virtual boundaries are not represented in M3U8; use a database backup for complete data.");
            foreach (var media in store.ResolveIds(list.Items))
            {
                if (media == null) continue;
                if (media.Path.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
                    throw new IOException("歌单中有无效文件路径，无法导出。");
                string title = media.Title.Replace('\r', ' ').Replace('\n', ' ');
                output.WriteLine("#EXTINF:" + ((long)SafeValues.Seconds(media.Duration)).ToString(CultureInfo.InvariantCulture) + "," + title);
                output.WriteLine(media.Path);
            }
        });
    }
}
