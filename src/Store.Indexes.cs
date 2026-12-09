// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class Store
{
    readonly Dictionary<string, int> byId = new(StringComparer.Ordinal);
    readonly Dictionary<string, SortedSet<int>> byKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, SortedSet<int>> byPlainPath = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, SortedSet<int>> byCue = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, SortedSet<int>> byCueDeclaration = new(StringComparer.Ordinal);
    readonly List<(string Key, string Path, string Cue, string Declaration)> indexedRows = [];
    static string DeclarationKey(Media media) => System.IO.Path.GetFullPath(media.CueDeclaredPath.Length == 0 ? media.Path : media.CueDeclaredPath).ToUpperInvariant() + "|" + media.Cue.ToUpperInvariant() + "|" + media.Track;

    public Media? FindById(string id)
    {
        lock (gate)
        {
            EnsureIndexes();
            return byId.TryGetValue(id, out int row) ? items[row] : null;
        }
    }
    bool ContainsRecord(Media media) => byId.TryGetValue(media.Id, out int row) && ReferenceEquals(items[row], media);
    void EnsureIndexes() { if (indexedRows.Count != items.Count) RebuildIndexes(); }
    void RebuildIndexes()
    {
        byId.Clear(); byKey.Clear(); byPlainPath.Clear(); byCue.Clear(); byCueDeclaration.Clear(); indexedRows.Clear();
        for (int row = 0; row < items.Count; row++) AddIndex(row);
    }
    static void AddRow(Dictionary<string, SortedSet<int>> index, string key, int row)
    {
        if (!index.TryGetValue(key, out var rows)) index.Add(key, rows = []);
        rows.Add(row);
    }
    static void RemoveRow(Dictionary<string, SortedSet<int>> index, string key, int row)
    {
        if (!index.TryGetValue(key, out var rows)) return;
        rows.Remove(row);
        if (rows.Count == 0) index.Remove(key);
    }
    void AddIndex(int row)
    {
        var media = items[row]; string key = media.Key;
        byId[media.Id] = row;
        AddRow(byKey, key, row);
        AddRow(media.Cue.Length == 0 ? byPlainPath : byCue, media.Cue.Length == 0 ? media.Path : media.Cue, row);
        string declaration = media.Cue.Length == 0 ? "" : DeclarationKey(media);
        if (declaration.Length != 0) AddRow(byCueDeclaration, declaration, row);
        indexedRows.Add((key, media.Path, media.Cue, declaration));
    }
    void UpdateIndex(int row)
    {
        var before = indexedRows[row]; var media = items[row]; string key = media.Key;
        string declaration = media.Cue.Length == 0 ? "" : DeclarationKey(media);
        if (before.Key == key && before.Path == media.Path && before.Cue == media.Cue && before.Declaration == declaration) return;
        RemoveRow(byKey, before.Key, row);
        RemoveRow(before.Cue.Length == 0 ? byPlainPath : byCue, before.Cue.Length == 0 ? before.Path : before.Cue, row);
        if (before.Declaration.Length != 0) RemoveRow(byCueDeclaration, before.Declaration, row);
        AddRow(byKey, key, row);
        AddRow(media.Cue.Length == 0 ? byPlainPath : byCue, media.Cue.Length == 0 ? media.Path : media.Cue, row);
        if (declaration.Length != 0) AddRow(byCueDeclaration, declaration, row);
        indexedRows[row] = (key, media.Path, media.Cue, declaration);
    }


    // Plain (non-CUE) records whose file lies under a media folder, keyed by
    // path, from the index rather than a copy of the whole library.
    internal Dictionary<string, Media> PlainRecordsUnder(string root)
    {
        string prefix = FolderPrefix(root);
        lock (gate)
        {
            EnsureIndexes();
            var result = new Dictionary<string, Media>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, rows) in byPlainPath)
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) result[path] = items[rows.Min];
            return result;
        }
    }

    internal Media? FindPlainRecord(string path)
    {
        lock (gate)
        {
            EnsureIndexes();
            return byPlainPath.TryGetValue(path, out var rows) ? items[rows.Min] : null;
        }
    }

    internal static string FolderPrefix(string folder)
    {
        string prefix = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
        return System.IO.Path.EndsInDirectorySeparator(prefix) ? prefix : prefix + System.IO.Path.DirectorySeparatorChar;
    }

    // True when the path or one of its parent folders is in the set.
    internal static bool IsUnderAny(string path, IReadOnlySet<string> folders)
    {
        if (folders.Count == 0) return false;
        if (folders.Contains(path)) return true;
        for (string? folder = System.IO.Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = System.IO.Path.GetDirectoryName(folder))
            if (folders.Contains(folder)) return true;
        return false;
    }

    static bool IsUnder(string path, string prefix) => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    // The user added, enabled or rescanned this media folder: restored records
    // inside it are trusted again (S1).
    internal int ReleaseNetworkHold(string root)
    {
        string prefix = FolderPrefix(root);
        lock (gate)
        {
            var released = new List<(Media Media, bool Hold, List<string> Subtitles, List<string>? Held)>();
            foreach (var media in items)
            {
                bool hold = media.NetworkHold && IsUnder(media.Path, prefix) && (media.Cue.Length == 0 || IsUnder(media.Cue, prefix));
                bool subtitles = media.HeldSubtitles?.Any(path => IsUnder(path, prefix)) == true;
                if (!hold && !subtitles) continue;
                released.Add((media, media.NetworkHold, media.ExternalSubtitles, media.HeldSubtitles));
                if (hold) media.NetworkHold = false;
                if (subtitles)
                {
                    var back = media.HeldSubtitles!.Where(path => IsUnder(path, prefix)).ToList();
                    media.ExternalSubtitles = media.ExternalSubtitles.Union(back, StringComparer.OrdinalIgnoreCase).ToList();
                    var rest = media.HeldSubtitles!.Except(back, StringComparer.OrdinalIgnoreCase).ToList();
                    media.HeldSubtitles = rest.Count == 0 ? null : rest;
                }
            }
            if (released.Count == 0) return 0;
            try { SaveCore(released.Select(r => r.Media), includeState: false); }
            catch
            {
                foreach (var (media, hold, subtitles, held) in released) { media.NetworkHold = hold; media.ExternalSubtitles = subtitles; media.HeldSubtitles = held; }
                throw;
            }
            return released.Count;
        }
    }

    // One physical source can own the whole-file record and several CUE
    // tracks. Reconnecting it keeps every ID, queue occurrence and user edit.
    // If the destination was already scanned as a separate record (the file
    // was moved and indexed before this relocation), that duplicate is merged
    // into the selected record and its references follow (D1). The returned
    // relinks let playback swap a removed duplicate that is queued natively.
    internal List<VideoRelink> RelinkFile(Media selected, string destination)
    {
        destination = System.IO.Path.GetFullPath(destination);
        lock (gate)
        {
            EnsureIndexes();
            if (!ContainsRecord(selected)) throw new InvalidOperationException("这条媒体记录已不在当前资料库中。");
            var changes = items.Where(m => m.Path.Equals(selected.Path, StringComparison.OrdinalIgnoreCase))
                .Select(m => (Media: m, Before: m.Snapshot(), After: m.Snapshot())).ToArray();
            foreach (var change in changes)
            {
                if (change.Before.Cue.Length != 0)
                {
                    string declaration = change.Before.CueDeclaredPath.Length == 0 ? change.Before.Path : change.Before.CueDeclaredPath;
                    change.After.CueDeclaredPath = declaration.Equals(destination, StringComparison.OrdinalIgnoreCase) ? "" : declaration;
                }
                change.After.Path = destination;
            }
            var moved = changes.Select(c => c.Media.Id).ToHashSet(StringComparer.Ordinal);
            var targets = new HashSet<string>(StringComparer.Ordinal);
            var merges = new List<(Media Keep, Media Duplicate, Media Before)>();
            foreach (var change in changes)
            {
                string key = change.After.Key;
                if (!targets.Add(key)) throw new IOException("重新定位会产生重复记录；未更改现有资料。");
                if (!byKey.TryGetValue(key, out var rows)) continue;
                var others = rows.Select(row => items[row]).Where(m => !moved.Contains(m.Id)).ToArray();
                if (others.Length == 0) continue;
                if (others.Length > 1 || others[0].Kind != change.Media.Kind)
                    throw new IOException("目标文件已作为其他类型的记录在资料库中，无法合并；未更改现有资料。");
                merges.Add((change.Media, others[0], change.Before));
            }
            var undo = new List<Action>();
            try
            {
                foreach (var change in changes) { change.Media.Path = destination; change.Media.CueDeclaredPath = change.After.CueDeclaredPath; change.Media.NetworkHold = false; }
                foreach (var (keep, duplicate, _) in merges)
                {
                    MergeDuplicate(keep, duplicate);
                    undo.Add(ReplaceReferences(duplicate.Id, keep.Id));
                }
                var removed = merges.Select(m => m.Duplicate.Id).ToArray();
                SaveCore(changes.Select(c => c.Media), removedIds: removed);
                if (removed.Length > 0)
                {
                    var gone = removed.ToHashSet(StringComparer.Ordinal);
                    items.RemoveAll(m => gone.Contains(m.Id));
                    RebuildIndexes();
                }
                return merges.Select(m => new VideoRelink(m.Keep, m.Duplicate.Id)).ToList();
            }
            catch
            {
                for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
                foreach (var change in changes) CopyMergedFields(change.Media, change.Before);
                RebuildIndexes();
                throw;
            }
        }
    }

    // Two records for one file: keep the record that carries the history and
    // fold the other one's user data into it. Scanner fields come from the
    // duplicate, which was read from the file at its current location.
    static void MergeDuplicate(Media keep, Media duplicate)
    {
        keep.ApplyScanFields(duplicate);
        keep.Path = duplicate.Path; keep.CueDeclaredPath = duplicate.CueDeclaredPath;
        keep.VideoFileMissing = false; keep.NetworkHold = false;
        keep.Favorite |= duplicate.Favorite;
        keep.ResumeMusic |= duplicate.ResumeMusic;
        bool newer = duplicate.LastPlayed is DateTime date && (keep.LastPlayed == null || date > keep.LastPlayed);
        if (newer || keep.Position == 0 && duplicate.Position > 0)
        {
            keep.Position = duplicate.Position;
            if (!keep.WatchManual) { keep.Watch = duplicate.Watch; keep.WatchManual = duplicate.WatchManual; }
        }
        if (newer) keep.LastPlayed = duplicate.LastPlayed;
        if (duplicate.WatchManual && !keep.WatchManual) { keep.Watch = duplicate.Watch; keep.WatchManual = true; }
        if (duplicate.Watch == "已看" && !keep.WatchManual) keep.Watch = "已看";
        keep.WatchedSeconds = Math.Max(keep.WatchedSeconds, duplicate.WatchedSeconds);
        keep.Bookmarks = keep.Bookmarks.Concat(duplicate.Bookmarks).Distinct().Order().ToList();
        keep.ExternalSubtitles = keep.ExternalSubtitles.Union(duplicate.ExternalSubtitles, StringComparer.OrdinalIgnoreCase).ToList();
        if (duplicate.HeldSubtitles != null) keep.HeldSubtitles = (keep.HeldSubtitles ?? []).Union(duplicate.HeldSubtitles, StringComparer.OrdinalIgnoreCase).ToList();
        if (keep.CoverPath.Length == 0) keep.CoverPath = duplicate.CoverPath;
        if (keep.Category == "未分类") keep.Category = duplicate.Category;
        if (duplicate.Added < keep.Added) keep.Added = duplicate.Added;
        keep.DownloadedLyrics ??= duplicate.DownloadedLyrics;
        if (keep.LyricsDelayMilliseconds == 0) keep.LyricsDelayMilliseconds = duplicate.LyricsDelayMilliseconds;
        if (keep.SubCodepage == "auto") keep.SubCodepage = duplicate.SubCodepage;
        if (keep.Audio == "auto") keep.Audio = duplicate.Audio;
        if (keep.Subtitle == "auto") keep.Subtitle = duplicate.Subtitle;
        if (keep.SubDelay == 0) keep.SubDelay = duplicate.SubDelay;
        if (keep.AudioDelay == 0) keep.AudioDelay = duplicate.AudioDelay;
    }

    // Undo for MergeDuplicate / relocation: every field either can change.
    static void CopyMergedFields(Media target, Media source)
    {
        target.ApplyScanFields(source);
        target.Path = source.Path; target.CueDeclaredPath = source.CueDeclaredPath;
        target.VideoFileMissing = source.VideoFileMissing; target.NetworkHold = source.NetworkHold;
        target.Favorite = source.Favorite; target.ResumeMusic = source.ResumeMusic; target.LastPlayed = source.LastPlayed;
        target.Position = source.Position; target.Watch = source.Watch; target.WatchManual = source.WatchManual;
        target.WatchedSeconds = source.WatchedSeconds; target.Bookmarks = source.Bookmarks; target.ExternalSubtitles = source.ExternalSubtitles;
        target.HeldSubtitles = source.HeldSubtitles;
        target.CoverPath = source.CoverPath; target.Category = source.Category; target.Added = source.Added;
        target.DownloadedLyrics = source.DownloadedLyrics; target.LyricsDelayMilliseconds = source.LyricsDelayMilliseconds;
        target.SubCodepage = source.SubCodepage; target.Audio = source.Audio; target.Subtitle = source.Subtitle;
        target.SubDelay = source.SubDelay; target.AudioDelay = source.AudioDelay;
    }

    // Points every playlist and queue occurrence of one id at another. Lists
    // get new item lists (an enumeration on another thread keeps its old copy);
    // queues are edited in place because playback holds those list objects and
    // the count does not change, so history and the current index stay valid.
    Action ReplaceReferences(string from, string to)
    {
        var undo = new List<Action>();
        foreach (var list in State.Lists)
        {
            if (!list.Items.Contains(from)) continue;
            var old = list.Items;
            list.Items = old.Select(id => id == from ? to : id).ToList();
            undo.Add(() => list.Items = old);
        }
        foreach (var queue in new[] { State.Music.Queue, State.Video.Queue })
            for (int i = 0; i < queue.Count; i++)
                if (queue[i] == from) { int at = i; queue[at] = to; undo.Add(() => queue[at] = from); }
        return () => { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); };
    }
}
