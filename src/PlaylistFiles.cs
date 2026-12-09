// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Text;

namespace LocalMedia;

public static class PlaylistFiles
{
    public sealed record ImportResult(List<MediaList> Lists, int Offline, int Skipped);
    sealed record Prepared(MediaList Music, MediaList Video, List<Media> Pending, int Offline, int Skipped);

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
        var music = new MediaList { Name = Path.GetFileNameWithoutExtension(file) };
        var video = new MediaList { Name = music.Name, Video = true };
        var found = new Dictionary<string, Media>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<Media>();
        int offline = 0, skipped = 0;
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
                if (SafeValues.IsNetworkPath(path) && !SameShare(path, share)) { skipped++; continue; }
                if (!Scanner.Extensions.Contains(Path.GetExtension(path))) { skipped++; continue; }
                // Prefer the physical-file record; M3U cannot identify a CUE virtual boundary.
                if (!found.TryGetValue(path, out var media))
                {
                    media = store.FindPlainRecord(path);
                    if (media == null)
                    {
                        media = File.Exists(path) ? Scanner.Read(path) : new Media { Path = path, Title = Path.GetFileNameWithoutExtension(path), Kind = Scanner.IsVideoPath(path) ? "video" : "music" };
                        pending.Add(media);
                    }
                    found[path] = media;
                }
                if (!media.Online) offline++;
                (media.Kind == "video" ? video : music).Items.Add(media.Id);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or UriFormatException) { skipped++; }
        }
        return new(music, video, pending, offline, skipped);
    }

    static bool SameShare(string path, string? share) =>
        share != null && string.Equals(Path.GetPathRoot(path), share, StringComparison.OrdinalIgnoreCase);

    static ImportResult Commit(Store store, Prepared prepared)
    {
        var (music, video, pending, offline, skipped) = prepared;
        store.Upsert(pending);
        // Upsert may have matched an existing record by path: list its id.
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var media in pending)
            if (store.FindPlainRecord(media.Path) is { } stored && stored.Id != media.Id) ids[media.Id] = stored.Id;
        if (ids.Count > 0)
            foreach (var list in new[] { music, video }) list.Items = list.Items.Select(id => ids.GetValueOrDefault(id, id)).ToList();
        var lists = new[] { music, video }.Where(l => l.Items.Count > 0).ToList();
        if (lists.Count == 2) { music.Name += " · 音乐"; video.Name += " · 视频"; }
        store.State.Lists.AddRange(lists); store.Save();
        return new(lists, offline, skipped);
    }

    public static void Export(Store store, MediaList list, string file)
    {
        var lines = new List<string> { "#EXTM3U", "# HARMOVUE: CUE virtual boundaries are not represented in M3U8; use a database backup for complete data." };
        foreach (string id in list.Items)
            if (store.FindById(id) is { } media)
            {
                string title = media.Title.Replace('\r', ' ').Replace('\n', ' ');
                lines.Add("#EXTINF:" + ((int)media.Duration).ToString(CultureInfo.InvariantCulture) + "," + title);
                lines.Add(media.Path);
            }
        File.WriteAllLines(file, lines, new UTF8Encoding(false));
    }
}
