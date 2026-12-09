// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    int librarySnapshotRevision = -1;
    List<Media> librarySnapshot = [], sortedMusic = [], sortedVideo = [];
    string[]? musicFilterOptions, videoFilterOptions;
    bool sortedMusicReady, sortedVideoReady;
    List<Media> LibrarySnapshot()
    {
        int revision = store.Revision;
        if (revision == librarySnapshotRevision) return librarySnapshot;
        librarySnapshot = store.BrowsableMedia(); librarySnapshotRevision = revision;
        sortedMusic = []; sortedVideo = []; sortedMusicReady = sortedVideoReady = false;
        musicFilterOptions = videoFilterOptions = null;
        return librarySnapshot;
    }
    List<Media> DefaultLibraryView(string kind)
    {
        var snapshot = LibrarySnapshot();
        if (kind == "music" ? sortedMusicReady : sortedVideoReady) return kind == "music" ? sortedMusic : sortedVideo;
        var items = snapshot.Where(m => m.Kind == kind);
        var result = kind == "video" ? items.OrderBy(m => m.NaturalTitle).ToList()
            : items.OrderBy(m => m.NaturalAlbum).ThenBy(m => m.Disc).ThenBy(m => m.Track).ThenBy(m => m.NaturalTitle).ToList();
        if (kind == "music") { sortedMusic = result; sortedMusicReady = true; }
        else { sortedVideo = result; sortedVideoReady = true; }
        return result;
    }
    string[] LibraryFilterOptions(string kind)
    {
        var snapshot = LibrarySnapshot();
        var cached = kind == "music" ? musicFilterOptions : videoFilterOptions;
        if (cached != null) return cached;
        var library = snapshot.Where(m => m.Kind == kind).ToArray();
        // Folder filters use the same recursive "目录：" meaning as the folder tree.
        var folders = library.Select(m => m.Folder).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).Select(f => "目录：" + f);
        IEnumerable<string> options = new[] { "全部" };
        if (kind == "video") options = options.Concat(new[] { "未看", "未看完", "已看" }).Concat(library.Select(m => m.Category).Where(c => c.Length > 0).Distinct().OrderBy(c => c, StringComparer.CurrentCulture).Select(c => "分类：" + c));
        options = options.Concat(folders);
        cached = options.ToArray();
        if (kind == "music") musicFilterOptions = cached; else videoFilterOptions = cached;
        return cached;
    }
}
