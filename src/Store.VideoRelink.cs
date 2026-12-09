// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

internal sealed record VideoRelink(Media Media, string? RemovedId = null);

public sealed partial class Store
{
    internal List<Media> MissingVideos()
    {
        lock (gate) return items.Where(item => item.Kind == "video" && item.VideoFileMissing).ToList();
    }

    internal List<VideoRelink> ApplyVideoRenames(IReadOnlyList<MediaRename> renames, IReadOnlyList<string> roots, CancellationToken cancel)
    {
        var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rename in renames) destinations[rename.Before] = rename.After;
        var watched = roots.Select(root => Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToArray();
        var applied = new List<VideoRelink>();
        foreach (var rename in renames)
        {
            cancel.ThrowIfCancellationRequested();
            string before = rename.Before, after = rename.After;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { before };
            while (visited.Add(after) && destinations.TryGetValue(after, out var next)) after = next;
            // Plain music files and videos keep their record, so favorites,
            // playlists, lyrics calibration and progress follow the move.
            if (after == before || !Scanner.IsMediaPath(before) || !Scanner.IsMediaPath(after)
                || Scanner.IsVideoPath(before) != Scanner.IsVideoPath(after)
                || !watched.Any(root => before.StartsWith(root, StringComparison.OrdinalIgnoreCase) && after.StartsWith(root, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                bool caseOnly = before.Equals(after, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly)
                {
                    try { File.GetAttributes(before); continue; }
                    catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException) { }
                }
                var file = new FileInfo(after);
                if (!file.Exists) continue;
                long length = file.Length;
                var modified = file.LastWriteTimeUtc;
                lock (gate)
                {
                    cancel.ThrowIfCancellationRequested();
                    EnsureIndexes();
                    if (!byPlainPath.TryGetValue(before, out var originals) || originals.Count != 1) continue;
                    var media = items[originals.Min];
                    if (media.Cue.Length != 0 || media.Size != length || media.ModifiedUtc != modified) continue;
                    if (!caseOnly && byPlainPath.TryGetValue(after, out var existing))
                    {
                        // The new path was already indexed (scanned before the
                        // rename was seen): fold that duplicate into the record
                        // that holds favorites, playlists, lyrics and progress.
                        if (existing.Count != 1) continue;
                        var duplicate = items[existing.Min];
                        if (ReferenceEquals(duplicate, media) || duplicate.Kind != media.Kind || duplicate.Size != length) continue;
                        MergeMoved(media, duplicate);
                        applied.Add(new(media, duplicate.Id));
                        continue;
                    }
                    MoveVideo(media, after);
                    applied.Add(new(media));
                }
            }
            catch (Exception error) when (error is UnauthorizedAccessException or PathTooLongException or FileNotFoundException or DirectoryNotFoundException) { }
        }
        return applied;
    }

    internal List<VideoRelink> ReconcileScannedVideoMoves(string root, IEnumerable<Media> known, IEnumerable<string> paths, CancellationToken cancel)
    {
        string prefix = FolderPrefix(root);
        var old = known.Where(item => item.Cue.Length == 0 && item.Size > 0 && item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        if (old.Count == 0) return [];
        var seen = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Only records whose file was not found can have moved. Each needs a
        // unique size/time stamp among the vanished records.
        var byStamp = old.Values.Where(item => !seen.Contains(item.Path)).GroupBy(item => (item.Size, item.ModifiedUtc))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        if (byStamp.Count == 0) return [];

        // Exactly one file on disk may carry the stamp. If that file is already
        // indexed (scanned before this reconciliation), ApplyVideoRenames merges
        // the duplicate into the vanished record instead of keeping two (D1).
        var destinations = new Dictionary<(long, DateTime), (string Path, bool Ambiguous)>();
        foreach (string path in paths)
        {
            cancel.ThrowIfCancellationRequested();
            if (!Scanner.IsMediaPath(path)) continue;
            try
            {
                var file = new FileInfo(path);
                var key = (file.Length, file.LastWriteTimeUtc);
                if (!byStamp.ContainsKey(key)) continue;
                destinations[key] = (path, destinations.ContainsKey(key));
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException) { }
        }

        var renames = destinations.Where(pair => !pair.Value.Ambiguous)
            .Select(pair => new MediaRename(byStamp[pair.Key].Path, pair.Value.Path)).ToArray();
        return ApplyVideoRenames(renames, [root], cancel);
    }

    // Background (scan/watcher) variant of a duplicate merge. State references
    // are repointed under the store lock, but State is not serialized here:
    // the next UI-side save writes it (A4).
    void MergeMoved(Media keep, Media duplicate)
    {
        var before = keep.Snapshot();
        MergeDuplicate(keep, duplicate);
        var undo = ReplaceReferences(duplicate.Id, keep.Id);
        try { SaveCore([keep], includeState: false, removedIds: [duplicate.Id]); }
        catch
        {
            undo();
            CopyMergedFields(keep, before);
            RebuildIndexes();
            throw;
        }
        stateDirty = true;
        items.Remove(duplicate);
        RebuildIndexes();
    }

    void MoveVideo(Media media, string path)
    {
        var original = media.Snapshot();
        media.Path = path;
        media.VideoFileMissing = false;
        if (original.Title.Equals(Path.GetFileNameWithoutExtension(original.Path), StringComparison.OrdinalIgnoreCase))
            media.Title = Path.GetFileNameWithoutExtension(path);
        try { SaveCore([media], includeState: false); }
        catch
        {
            media.Path = original.Path;
            media.Title = original.Title;
            media.VideoFileMissing = original.VideoFileMissing;
            throw;
        }
    }

    // Called after the user explicitly pairs the missing record with a local file.
    // Move all references in the same transaction as the media change.
    internal VideoRelink RecoverMissingVideo(Media missing, Media scanned, string? playingId, CancellationToken cancel)
    {
        if (!Scanner.IsVideoPath(scanned.Path)) throw new ArgumentException("请选择视频文件。");
        lock (gate)
        {
            cancel.ThrowIfCancellationRequested();
            EnsureIndexes();
            if (!ContainsRecord(missing) || missing.Kind != "video" || !missing.VideoFileMissing)
                throw new InvalidOperationException("这条缺失记录已发生变化，请重新选择。");
            var destination = byPlainPath.TryGetValue(scanned.Path, out var found) && found.Count == 1 ? items[found.Min] : null;
            if (found?.Count > 1 || destination is { Kind: not "video" }) throw new IOException("目标路径关联了其他媒体记录。");
            if (ReferenceEquals(destination, missing)) destination = null;
            Media keep = destination != null && destination.Id == playingId ? destination : missing;
            Media? duplicate = destination == null ? null : ReferenceEquals(keep, missing) ? destination : missing;
            var before = keep.Snapshot();
            var merged = keep.Snapshot();
            merged.ApplyScanFields(scanned);
            merged.Kind = "video";
            merged.Path = scanned.Path;
            merged.VideoFileMissing = false;
            if (duplicate != null)
            {
                merged.Favorite |= duplicate.Favorite;
                bool newer = duplicate.LastPlayed is DateTime date && (merged.LastPlayed == null || date > merged.LastPlayed);
                if (newer || merged.Position == 0 && duplicate.Position > 0)
                {
                    merged.Position = duplicate.Position;
                    merged.Watch = duplicate.Watch;
                    merged.WatchManual = duplicate.WatchManual;
                }
                if (newer) merged.LastPlayed = duplicate.LastPlayed;
                if (duplicate.WatchManual && !merged.WatchManual) { merged.Watch = duplicate.Watch; merged.WatchManual = true; }
                if (duplicate.Watch == "已看" && !merged.WatchManual) merged.Watch = "已看";
                merged.WatchedSeconds = Math.Max(merged.WatchedSeconds, duplicate.WatchedSeconds);
                merged.Bookmarks = merged.Bookmarks.Concat(duplicate.Bookmarks).Distinct().Order().ToList();
                merged.ExternalSubtitles = merged.ExternalSubtitles.Union(duplicate.ExternalSubtitles, StringComparer.OrdinalIgnoreCase).ToList();
                if (merged.CoverPath.Length == 0) merged.CoverPath = duplicate.CoverPath;
                if (merged.Category == "未分类") merged.Category = duplicate.Category;
                if (duplicate.Added < merged.Added) merged.Added = duplicate.Added;
            }

            var replaced = new List<(List<string> Ids, int Index)>();
            double previousPosition = State.Video.Position;
            if (duplicate != null)
            {
                foreach (var ids in State.Lists.Where(list => list.Video).Select(list => list.Items).Prepend(State.Video.Queue))
                    for (int i = 0; i < ids.Count; i++)
                        if (ids[i] == duplicate.Id) { replaced.Add((ids, i)); ids[i] = keep.Id; }
            }
            CopyVideoRelinkFields(keep, merged);
            if (keep.Id != playingId && State.Video.Queue.ElementAtOrDefault(State.Video.Index) == keep.Id) State.Video.Position = keep.Position;
            try { SaveCore([keep], removedIds: duplicate == null ? null : [duplicate.Id]); }
            catch
            {
                CopyVideoRelinkFields(keep, before);
                State.Video.Position = previousPosition;
                foreach (var (ids, index) in replaced) ids[index] = duplicate!.Id;
                throw;
            }
            if (duplicate != null) { items.Remove(duplicate); RebuildIndexes(); }
            return new(keep, duplicate?.Id);
        }
    }

    static void CopyVideoRelinkFields(Media target, Media source)
    {
        target.ApplyScanFields(source);
        target.Path = source.Path; target.VideoFileMissing = source.VideoFileMissing;
        target.Favorite = source.Favorite; target.LastPlayed = source.LastPlayed; target.Added = source.Added;
        target.Position = source.Position; target.Watch = source.Watch; target.WatchManual = source.WatchManual;
        target.WatchedSeconds = source.WatchedSeconds; target.Bookmarks = source.Bookmarks; target.ExternalSubtitles = source.ExternalSubtitles;
        target.CoverPath = source.CoverPath; target.Category = source.Category;
    }
}
