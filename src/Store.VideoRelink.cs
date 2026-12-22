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

    internal readonly record struct VerifiedMove(string Before, string After, long Size, DateTime Modified, Guid SourceKey);

    // File access, including slow shares, stays on the worker. Only immutable
    // facts cross back to the owner of playlists and playback sessions.
    internal static List<VerifiedMove> VerifyMoves(IReadOnlyList<MediaRename> renames, IReadOnlyList<string> roots, CancellationToken cancel)
    {
        var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rename in renames) destinations[rename.Before] = rename.After;
        var watched = roots.Select(root => Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToArray();
        var moves = new List<VerifiedMove>();
        foreach (var rename in renames)
        {
            cancel.ThrowIfCancellationRequested();
            string before = rename.Before, after = rename.After;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { before };
            while (visited.Add(after) && destinations.TryGetValue(after, out var next)) after = next;
            // Plain music files and videos keep their record, so favorites,
            // playlists, lyrics calibration and progress follow the move.
            if (after == before || !Scanner.IsMediaPath(before) || !Scanner.IsMediaPath(after)
                || Scanner.IsVideoPath(before) != Scanner.IsVideoPath(after)) continue;
            try
            {
                if (!watched.Any(root => Scanner.DirectPath(root, before) && Scanner.DirectPath(root, after))) continue;
                bool caseOnly = before.Equals(after, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly)
                {
                    try { File.GetAttributes(before); continue; }
                    catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException) { }
                }
                var file = new FileInfo(after);
                if (!file.Exists) continue;
                moves.Add(new(before, after, file.Length, file.LastWriteTimeUtc, Scanner.SourceKey(after)));
            }
            catch (Exception error) when (error is UnauthorizedAccessException or PathTooLongException or FileNotFoundException or DirectoryNotFoundException) { }
        }
        return moves;
    }

    // The caller owns the UI thread. Plain moves share one transaction, because
    // a commit per file froze the window after renaming a large folder. Larger
    // sets arrive in MoveBatch pieces with the message loop running in between.
    internal const int MoveBatch = 256;
    internal List<VideoRelink> ApplyMoves(IReadOnlyList<VerifiedMove> moves, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var applied = new List<VideoRelink>();
        var pending = new List<(Media Media, Media Original)>();
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            foreach (var (before, after, size, modified, sourceKey) in moves)
            {
                // Finished moves are still returned, so playback can follow them.
                if (cancel.IsCancellationRequested) break;
                EnsureIndexes();
                // The path index only follows a commit. A chain or swap that
                // meets a path from this batch must see the committed state.
                if (touched.Contains(before) || touched.Contains(after)) Flush();
                if (!byPlainPath.TryGetValue(before, out var originals) || originals.Count != 1) continue;
                var media = items[originals.Min];
                bool DifferentSource(Media item) => item.SourceKey is { } recorded && recorded != Guid.Empty && recorded != sourceKey;
                if (media.Cue.Length != 0 || media.Size != size || media.ModifiedUtc != modified || DifferentSource(media)) continue;
                if (!before.Equals(after, StringComparison.OrdinalIgnoreCase) && byPlainPath.TryGetValue(after, out var existing))
                {
                    if (existing.Count != 1) continue;
                    var duplicate = items[existing.Min];
                    if (ReferenceEquals(duplicate, media) || duplicate.Kind != media.Kind || duplicate.Size != size || duplicate.ModifiedUtc != modified || DifferentSource(duplicate)) continue;
                    var merged = media.Snapshot();
                    MergeDuplicate(merged, duplicate);
                    merged.SourceKey = sourceKey;
                    Flush();
                    applied.AddRange(CommitEdits([new(media, merged, duplicate)]));
                }
                else
                {
                    pending.Add((media, media.Snapshot()));
                    touched.Add(before); touched.Add(after);
                    MoveRecord(media, after, sourceKey);
                }
            }
            Flush();
        }
        return applied;

        void Flush()
        {
            if (pending.Count == 0) return;
            try { SaveCore(pending.Select(p => p.Media), includeState: false); }
            catch
            {
                foreach (var (media, original) in pending)
                {
                    media.Path = original.Path;
                    media.SourceKey = original.SourceKey;
                    media.Title = original.Title;
                    media.VideoFileMissing = original.VideoFileMissing;
                }
                throw;
            }
            applied.AddRange(pending.Select(p => new VideoRelink(p.Media)));
            pending.Clear(); touched.Clear();
        }
    }

    internal static List<VerifiedMove> FindScannedMoves(string root, Dictionary<string, Media> known, List<ScanFile> files, CancellationToken cancel)
    {
        if (known.Count == 0) return [];
        // A timestamp narrows the search but is not proof of a move. Preserve
        // both rows if the ID is unavailable or a hard link makes it ambiguous.
        foreach (var file in files) known.Remove(file.Path);
        if (known.Count == 0) return [];
        var missing = known.Where(pair => !pair.Value.NetworkHold && pair.Value.Size > 0 &&
                pair.Value.SourceKey is { } id && id != Guid.Empty)
            .GroupBy(pair => (pair.Value.Size, pair.Value.ModifiedUtc, Id: pair.Value.SourceKey!.Value))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Key);
        if (missing.Count == 0) return [];
        var stamps = missing.Keys.Select(key => (key.Size, key.ModifiedUtc)).ToHashSet();
        var matches = new Dictionary<Guid, MediaRename?>();
        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (!stamps.Contains((file.Bytes, file.ModifiedUtc)) || !Scanner.IsMediaPath(file.Path)) continue;
            var id = Scanner.SourceKey(file.Path);
            if (missing.TryGetValue((file.Bytes, file.ModifiedUtc, id), out var before) &&
                !matches.TryAdd(id, new MediaRename(before, file.Path))) matches[id] = null;
        }
        return VerifyMoves(matches.Values.OfType<MediaRename>().ToArray(), [root], cancel);
    }

    static void MoveRecord(Media media, string path, Guid sourceKey)
    {
        bool named = media.Title.Equals(Path.GetFileNameWithoutExtension(media.Path), StringComparison.OrdinalIgnoreCase);
        media.Path = path;
        media.SourceKey = sourceKey;
        media.VideoFileMissing = false;
        if (named) media.Title = Path.GetFileNameWithoutExtension(path);
    }

    // Called after the user explicitly pairs the missing record with a local file.
    // Move all references in the same transaction as the media change.
    internal VideoRelink RecoverMissingVideo(Media missing, Media scanned, string? playingId, CancellationToken cancel)
    {
        if (scanned.Kind != "video" || !Scanner.IsVideoPath(scanned.Path)) throw new ArgumentException("请选择视频文件。");
        lock (gate)
        {
            cancel.ThrowIfCancellationRequested();
            EnsureIndexes();
            if (!ContainsRecord(missing) || missing.Kind != "video" || !missing.VideoFileMissing)
                throw new InvalidOperationException("这条缺失记录已发生变化，请重新选择。");
            var destination = byPlainPath.TryGetValue(scanned.Path, out var found) && found.Count == 1 ? items[found.Min] : null;
            if (found.Count > 1 || destination is { Kind: not "video" }) throw new IOException("目标路径关联了其他媒体记录。");
            if (ReferenceEquals(destination, missing)) destination = null;
            Media keep = destination != null && destination.Id == playingId ? destination : missing;
            Media? duplicate = destination == null ? null : ReferenceEquals(keep, missing) ? destination : missing;
            var merged = keep.Snapshot();
            if (duplicate != null) MergeDuplicate(merged, duplicate);
            merged.ApplyScanFields(scanned);
            merged.Path = scanned.Path;
            merged.VideoFileMissing = merged.NetworkHold = false;
            return CommitEdits([new(keep, merged, duplicate)], keep.Id == playingId ? null : keep).Single();
        }
    }
}
