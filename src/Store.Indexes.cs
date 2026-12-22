// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class Store
{
    readonly Dictionary<string, int> byId = new(StringComparer.Ordinal);
    readonly Dictionary<string, RowSet> byKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, RowSet> byPlainPath = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RowSet> byCue = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RowSet> byCueDeclaration = new(StringComparer.Ordinal);
    // Ordinary keys point at one row. Allocate an ordered set only for a
    // multi-track sheet or a collision in a legacy library.
    readonly record struct RowSet(int? Single, SortedSet<int>? Multiple = null)
    {
        public int Min => Multiple?.Min ?? Single ?? -1;
        public int Count => Multiple?.Count ?? (Single.HasValue ? 1 : 0);
        public IEnumerable<int> All => Multiple is { } many ? many : Single is int row ? [row] : [];
    }

    readonly List<RowKeys> indexedRows = [];
    readonly record struct RowKeys(string Key, string Cue, string? Declaration)
    {
        internal static RowKeys For(Media m) => m.Cue.Length == 0 ? new(m.Path, "", null)
            : new(m.Key, m.Cue, m.CueDeclaredPath.Length == 0 ? null
                : Path.GetFullPath(m.CueDeclaredPath).ToUpperInvariant() + "|" + m.Cue.ToUpperInvariant() + "|" + m.Track);
    }

    // A physical file is identified by path, even if its track tag changes.
    // Only virtual CUE tracks use the full key and an optional declared path.
    int LookupRow(Media entry, out bool mapped)
    {
        mapped = false;
        if (entry.Cue.Length == 0) return byPlainPath.GetValueOrDefault(entry.Path).Min;
        string key = entry.Key;
        if (byKey.TryGetValue(key, out var rows)) return rows.Min;
        mapped = byCueDeclaration.TryGetValue(key, out var declared);
        return declared.Min;
    }

    internal Media?[] ResolveIds(IReadOnlyList<string> ids)
    {
        var result = new Media?[ids.Count];
        lock (gate)
        {
            EnsureIndexes();
            for (int i = 0; i < ids.Count; i++)
                if (byId.TryGetValue(ids[i], out int row)) result[i] = items[row];
        }
        return result;
    }

    internal List<Media> ResolveMedia(IReadOnlyList<Media> requested)
    {
        var result = new List<Media>(requested.Count);
        lock (gate)
        {
            EnsureIndexes();
            foreach (var entry in requested)
                if (LookupRow(entry, out _) is int row and >= 0) result.Add(items[row]);
        }
        return result;
    }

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
    void Index(RowKeys keys, int row, bool add)
    {
        void Change(Dictionary<string, RowSet> index, string key)
        {
            if (add && index.TryAdd(key, new(row))) return;
            if (!index.TryGetValue(key, out var rows)) return;
            if (rows.Multiple is { } many)
            {
                if (add) many.Add(row);
                else if (many.Remove(row) && many.Count == 1) index[key] = new(many.Min);
            }
            else if (add && rows.Min != row) index[key] = new(null, [rows.Min, row]);
            else if (!add && rows.Min == row) index.Remove(key);
        }
        if (keys.Cue.Length == 0) { Change(byPlainPath, keys.Key); return; }
        Change(byKey, keys.Key);
        Change(byCue, keys.Cue);
        if (keys.Declaration != null) Change(byCueDeclaration, keys.Declaration);
    }
    void AddIndex(int row)
    {
        var media = items[row];
        byId[media.Id] = row;
        var keys = RowKeys.For(media);
        Index(keys, row, true);
        indexedRows.Add(keys);
    }
    void UpdateIndex(int row)
    {
        var keys = RowKeys.For(items[row]);
        if (indexedRows[row] == keys) return;
        Index(indexedRows[row], row, false);
        Index(keys, row, true);
        indexedRows[row] = keys;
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

    internal bool PendingMatroska(string root)
    {
        string prefix = FolderPrefix(root);
        lock (gate) return items.Any(m => m.Cue.Length == 0 && !m.VideoFileMissing && m.ProbeVersion < Scanner.MatroskaTagsVersion
            && IsUnder(m.Path, prefix) && Scanner.IsMatroskaPath(m.Path));
    }

    // An edited source can belong to a sheet in its parent folder. Include
    // offline and explicitly relocated sources even without a cached stamp.
    internal string[] DependentSheets(IReadOnlySet<string> changed)
    {
        lock (gate)
        {
            EnsureIndexes();
            return byCue.Where(sheet => sheet.Value.All.Any(row => IsUnderAny(items[row].Path, changed)
                || items[row].CueDeclaredPath.Length != 0 && IsUnderAny(items[row].CueDeclaredPath, changed)))
                .Select(sheet => sheet.Key).ToArray();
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
            var released = new List<(Media Media, Media Before)>();
            bool Enabled(string path)
            {
                try { return IsUnder(System.IO.Path.GetFullPath(path), prefix); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return false; }
            }
            foreach (var media in items)
            {
                bool hold = media.NetworkHold && Enabled(media.Path) && (media.Cue.Length == 0 || Enabled(media.Cue))
                    && (!SafeValues.IsNetworkPath(media.CueDeclaredPath) || Enabled(media.CueDeclaredPath));
                bool subtitles = media.HeldSubtitles?.Any(Enabled) == true;
                bool cover = media.HeldCoverPath != null && Enabled(media.HeldCoverPath);
                if (!hold && !subtitles && !cover) continue;
                released.Add((media, media.Snapshot()));
                if (hold) media.NetworkHold = false;
                if (cover)
                {
                    if (media.CoverPath.Length == 0) media.CoverPath = media.HeldCoverPath!;
                    media.HeldCoverPath = null;
                }
                if (subtitles)
                {
                    var back = media.HeldSubtitles!.Where(Enabled).ToList();
                    media.ExternalSubtitles = media.ExternalSubtitles.Union(back, StringComparer.OrdinalIgnoreCase).ToList();
                    var rest = media.HeldSubtitles!.Except(back, StringComparer.OrdinalIgnoreCase).ToList();
                    media.HeldSubtitles = rest.Count == 0 ? null : rest;
                }
            }
            if (released.Count == 0) return 0;
            try { SaveCore(released.Select(r => r.Media), includeState: false); }
            catch
            {
                foreach (var (media, before) in released) media.CopyLocations(before);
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
                change.After.SourceKey = null;
            }
            var moved = changes.Select(c => c.Media.Id).ToHashSet(StringComparer.Ordinal);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plan = new List<MediaEdit>();
            foreach (var change in changes)
            {
                var index = change.After.Cue.Length == 0 ? byPlainPath : byKey;
                string key = RowKeys.For(change.After).Key;
                if (!targets.Add(key)) throw new IOException("重新定位会产生重复记录；未更改现有资料。");
                var others = index.TryGetValue(key, out var rows)
                    ? rows.All.Select(row => items[row]).Where(m => !moved.Contains(m.Id)).ToArray() : [];
                if (others.Length > 1 || others.Length == 1 && others[0].Kind != change.Media.Kind)
                    throw new IOException("目标文件已作为其他类型的记录在资料库中，无法合并；未更改现有资料。");
                change.After.NetworkHold = false;
                if (others.Length != 0) MergeDuplicate(change.After, others[0]);
                plan.Add(new(change.Media, change.After, others.FirstOrDefault()));
            }
            return CommitEdits(plan).Where(m => m.RemovedId != null).ToList();
        }
    }

    sealed record MediaEdit(Media Keep, Media Updated, Media? Duplicate);

    // Runs on the session owner, with gate held. A removed ID and all of its
    // playlist and queue occurrences move in the very same SQLite transaction.
    List<VideoRelink> CommitEdits(List<MediaEdit> plan, Media? resume = null)
    {
        var before = plan.Select(p => p.Keep.Snapshot()).ToArray();
        var removed = plan.Where(p => p.Duplicate != null).Select(p => p.Duplicate!.Id).ToHashSet(StringComparer.Ordinal);
        var undo = new Stack<Action>();
        double position = State.Video.Position;
        try
        {
            foreach (var (keep, updated, duplicate) in plan)
            {
                CopyMergedFields(keep, updated);
                if (duplicate != null) undo.Push(ReplaceReferences(duplicate.Id, keep.Id));
            }
            if (resume != null && State.Video.Queue.ElementAtOrDefault(State.Video.Index) == resume.Id)
                State.Video.Position = resume.Position;
            SaveCore(plan.Select(p => p.Keep), removedIds: removed);
        }
        catch
        {
            foreach (var reverse in undo) reverse();
            State.Video.Position = position;
            for (int i = 0; i < plan.Count; i++) CopyMergedFields(plan[i].Keep, before[i]);
            RebuildIndexes();
            throw;
        }
        if (removed.Count != 0) { items.RemoveAll(m => removed.Contains(m.Id)); RebuildIndexes(); }
        return plan.Select(p => new VideoRelink(p.Keep, p.Duplicate?.Id)).ToList();
    }

    // Two records for one file: keep the record that carries the history and
    // fold the other one's user data into it. Scanner fields come from the
    // duplicate, which was read from the file at its current location.
    static void MergeDuplicate(Media keep, Media duplicate)
    {
        // A download credit belongs to the file, not to the record. Keep the old
        // one only when both records describe the very same bytes.
        bool sameFile = keep.Size == duplicate.Size && (keep.ModifiedUtc == duplicate.ModifiedUtc
            || keep.SourceKey is { } id && id != Guid.Empty && id == duplicate.SourceKey);
        keep.MusicOrigin = duplicate.MusicOrigin ?? (sameFile ? keep.MusicOrigin : null);
        keep.ApplyScanFields(duplicate);
        keep.Path = duplicate.Path; keep.CueDeclaredPath = duplicate.CueDeclaredPath;
        keep.VideoFileMissing = false; keep.NetworkHold = false;
        if (duplicate.Extra != null)
        {
            keep.Extra = keep.Extra == null ? [] : new(keep.Extra);
            foreach (var field in duplicate.Extra) keep.Extra.TryAdd(field.Key, field.Value);
        }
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
        if (keep.CoverPath.Length == 0 && keep.HeldCoverPath == null)
            (keep.CoverPath, keep.HeldCoverPath) = (duplicate.CoverPath, duplicate.HeldCoverPath);
        if (keep.Category == "未分类") keep.Category = duplicate.Category;
        if (duplicate.Added < keep.Added) keep.Added = duplicate.Added;
        keep.DownloadedLyrics ??= duplicate.DownloadedLyrics;
        if (keep.LyricsDelayMilliseconds == 0) keep.LyricsDelayMilliseconds = duplicate.LyricsDelayMilliseconds;
        if (keep.SubCodepage == "auto") keep.SubCodepage = duplicate.SubCodepage;
        if (keep.Audio == "auto") (keep.Audio, keep.AudioHint) = (duplicate.Audio, duplicate.AudioHint);
        if (keep.Subtitle == "auto") (keep.Subtitle, keep.SubtitleHint) = (duplicate.Subtitle, duplicate.SubtitleHint);
        if (keep.SubDelay == 0) keep.SubDelay = duplicate.SubDelay;
        if (keep.AudioDelay == 0) keep.AudioDelay = duplicate.AudioDelay;
    }

    // Undo for MergeDuplicate / relocation: every field either can change.
    static void CopyMergedFields(Media target, Media source)
    {
        target.ApplyScanFields(source);
        target.CopyLocations(source);
        target.MusicOrigin = source.MusicOrigin;
        target.VideoFileMissing = source.VideoFileMissing; target.Extra = source.Extra;
        target.Favorite = source.Favorite; target.ResumeMusic = source.ResumeMusic; target.LastPlayed = source.LastPlayed;
        target.Position = source.Position; target.Watch = source.Watch; target.WatchManual = source.WatchManual;
        target.WatchedSeconds = source.WatchedSeconds; target.Bookmarks = source.Bookmarks;
        target.Category = source.Category; target.Added = source.Added;
        target.DownloadedLyrics = source.DownloadedLyrics; target.LyricsDelayMilliseconds = source.LyricsDelayMilliseconds;
        target.SubCodepage = source.SubCodepage; target.Audio = source.Audio; target.Subtitle = source.Subtitle;
        target.AudioHint = source.AudioHint; target.SubtitleHint = source.SubtitleHint;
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
