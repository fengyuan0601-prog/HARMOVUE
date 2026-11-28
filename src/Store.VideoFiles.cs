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

    public List<Media> BrowsableMedia()
    {
        lock (gate) return items.Where(media => media.InLibrary).ToList();
    }

    internal bool RefreshVideoFiles(CancellationToken cancel)
    {
        (Media Media, string Path, bool WasMissing)[] videos;
        lock (gate)
        {
            cancel.ThrowIfCancellationRequested();
            videos = items.Where(media => media.Kind == "video")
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
        if (changes.Count == 0) return false;

        lock (gate)
        {
            cancel.ThrowIfCancellationRequested();
            var current = changes.Where(v => ContainsRecord(v.Media) && v.Media.Kind == "video"
                && v.Media.Path == v.Path && v.Media.VideoFileMissing == v.WasMissing).ToArray();
            foreach (var change in current) change.Media.VideoFileMissing = !change.WasMissing;
            try
            {
                if (current.Length != 0) SaveCore(current.Select(v => v.Media), includeState: false);
            }
            catch
            {
                foreach (var change in current) change.Media.VideoFileMissing = change.WasMissing;
                throw;
            }
            return current.Length != 0;
        }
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
