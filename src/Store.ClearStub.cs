// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// TEMPORARY MERGE STUB (track c2). Track b (rel/1.1.2-b) provides the real
// Store.ResetLibrary and Store.ClearSessions; delete this file at merge.
// The stub only exists so the c2 Settings flows can be built and checked.
public sealed partial class Store
{
    // Writes a verified backup next to the library, then removes every
    // record, playlist, favourite, queue, progress and media directory.
    // Media files are never touched. Returns the backup path.
    public string ResetLibrary()
    {
        string backup = System.IO.Path.Combine(DirectoryPath, "HARMOVUE-清空前-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".db");
        Backup(backup);
        RemoveRecords(Media);
        State.Lists.Clear();
        State.Roots.Clear();
        State.Music = new Session(); State.Video = new Session();
        Save();
        return backup;
    }

    // Clears both play queues (继续听/继续看) and play history. Library,
    // playlists, favourites and per-file progress stay.
    public void ClearSessions()
    {
        foreach (var media in Media) media.LastPlayed = null;
        State.Music = new Session(); State.Video = new Session();
        Save();
    }
}
