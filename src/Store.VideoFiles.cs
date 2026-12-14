// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class Store
{
    static readonly EnumerationOptions readableDirectory = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0
    };

    public List<Media> BrowsableMedia(IReadOnlySet<string>? matches = null)
    {
        lock (gate)
        {
            if (matches == null) return items.Where(media => media.InLibrary).ToList();
            if (matches.Count == 0) return [];
            if (matches.Count > items.Count / 8) return items.Where(m => m.InLibrary && matches.Contains(m.Id)).ToList();
            EnsureIndexes();
            // Preserve the library order of equal sort keys, independent of HashSet enumeration.
            return matches.Select(id => byId.GetValueOrDefault(id, -1)).Where(i => i >= 0).Order()
                .Select(i => items[i]).Where(m => m.InLibrary).ToList();
        }
    }

    internal bool RefreshVideoFiles(CancellationToken cancel, IReadOnlySet<string>? changedPaths = null, bool filesOnly = false)
    {
        (Media Media, string Path, bool WasMissing)[] videos;
        lock (gate)
        {
            cancel.ThrowIfCancellationRequested();
            // A changed path can be a file or a created, removed or renamed folder
            // (DirectoryMonitor records folders instead of forcing a full check).
            // Records held after a restore are never probed.
            EnsureIndexes();
            var candidates = filesOnly && changedPaths != null
                ? changedPaths.SelectMany(path => byPlainPath.GetValueOrDefault(path).All).Select(row => items[row])
                : items.Where(m => changedPaths == null || IsUnderAny(m.Path, changedPaths));
            videos = candidates.Where(media => media.Kind == "video" && !media.NetworkHold)
                .Select(media => (media, media.Path, media.VideoFileMissing)).ToArray();
        }

        var folderChecked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<(Media Media, string Path, bool WasMissing)>();
        foreach (var video in videos)
        {
            cancel.ThrowIfCancellationRequested();
            if (CheckVideoFile(video.Path, folderChecked) is bool missing && missing != video.WasMissing)
                changes.Add(video);
        }
        bool updated = false;
        foreach (var batch in changes.Chunk(96))
        {
            lock (gate)
            {
                cancel.ThrowIfCancellationRequested();
                var current = batch.Where(v => ContainsRecord(v.Media) && v.Media.Kind == "video"
                    && v.Media.Path == v.Path && v.Media.VideoFileMissing == v.WasMissing).ToArray();
                if (current.Length == 0) continue;
                foreach (var change in current) change.Media.VideoFileMissing = !change.WasMissing;
                try { SaveCore(current.Select(v => v.Media), includeState: false); }
                catch
                {
                    foreach (var change in current) change.Media.VideoFileMissing = change.WasMissing;
                    throw;
                }
                updated = true;
            }
            // Allow a view refresh or playback checkpoint to acquire the store
            // between small transactions when a whole folder disappears.
            Thread.Yield();
        }
        return updated;
    }

    // File.Exists conflates deletion, a disconnected drive and denied access.
    // Accept absence only when Windows reports a missing path and a containing
    // directory on that same volume/share can still be read.
    static bool? CheckVideoFile(string path, Dictionary<string, bool> folderChecked)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) != 0; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            string? folder = Path.GetDirectoryName(path);
            return folder != null && CanConfirmAbsence(folder, folderChecked) ? true : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static bool CanConfirmAbsence(string folder, Dictionary<string, bool> checkedFolders)
    {
        if (checkedFolders.TryGetValue(folder, out bool canConfirm)) return canConfirm;
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(folder, "*", readableDirectory).GetEnumerator();
            entries.MoveNext(); // An accessible, empty folder is valid evidence.
            canConfirm = true;
        }
        catch (DirectoryNotFoundException)
        {
            string? parent = Path.GetDirectoryName(folder);
            canConfirm = parent != null && DirectoryEntryIsMissing(folder) && CanConfirmAbsence(parent, checkedFolders);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            canConfirm = false;
        }
        checkedFolders.Add(folder, canConfirm);
        return canConfirm;
    }

    static bool DirectoryEntryIsMissing(string folder)
    {
        // A junction can still be present while its destination is offline.
        try { _ = File.GetAttributes(folder); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}
