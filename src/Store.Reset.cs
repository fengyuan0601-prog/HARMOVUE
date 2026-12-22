// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// "Clear records" operations. Only player records change; media files, cover
// images and subtitle files on disk are never touched.
//
// Threading contract (both methods): call on the UI thread, the thread that
// owns State, after any scan, video-file check or directory-rename work has
// been cancelled and awaited, and with playback stopped/cleared first (for
// ResetLibrary) so the playback service does not keep removed records. The
// store lock serializes the database work against any other store call, but
// State itself is only safe from its owner thread.
public sealed partial class Store
{
    // Empties the library back to first-run state: every media record (with
    // its favorite, progress, watch state, bookmarks, lyrics and lyrics
    // calibration), all playlists, both queues and their history, and the
    // media folders. UI preferences stay: theme, shortcuts, toggles, volume,
    // output device, subtitle appearance/languages, window positions and the
    // online-artwork setting/consent.
    //
    // First writes and verifies a complete backup "before-reset-<time>-<id>.db"
    // in the data folder (the same Backup + ValidateBackup used by 导出备份)
    // and returns its path; 恢复备份 can restore it. The clear itself is one
    // transaction; on any failure nothing in memory or on disk changes.
    //
    // Derived caches are left alone: generated covers/thumbnails are named by
    // media id (GUIDs never reused, so no new record can pick up an old file)
    // and stay under the 256 MiB LRU budget, which evicts them; deleting them
    // here could race the cover workers that hold cache leases. Online-artwork
    // results are keyed by album/title queries, not by records, and stay valid.
    public string ResetLibrary()
    {
        lock (gate)
        {
            string backup = System.IO.Path.Combine(DirectoryPath, $"before-reset-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.db");
            Backup(backup); // Writes, validates, then publishes; throws without clearing anything.
            EnsureIndexes();
            var previous = State;
            var removed = items.Select(m => m.Id).ToArray();
            State = KeepPreferences(previous);
            try { SaveCore([], includeState: true, removedIds: removed); }
            catch { State = previous; throw; }
            items.Clear();
            RebuildIndexes();
            Scanner.ForgetCueScans(this);
            stateDirty = false;
            DeleteSavedPositions();
            Interlocked.Increment(ref revision);
            Interlocked.Increment(ref searchRevision);
            return backup;
        }
    }

    static AppState KeepPreferences(AppState old) => new()
    {
        CleanMusicBackground = old.CleanMusicBackground, MusicSpectrum = old.MusicSpectrum, MusicRain = old.MusicRain,
        DesktopLyrics = old.DesktopLyrics, DesktopLyricsLocked = old.DesktopLyricsLocked, DesktopLyricsBounds = old.DesktopLyricsBounds,
        MusicMiniBounds = old.MusicMiniBounds, RecordHistory = old.RecordHistory, AutoNext = old.AutoNext, Repeat = old.Repeat,
        Shuffle = old.Shuffle, Device = old.Device, Volume = old.Volume, Theme = old.Theme,
        SubtitleLanguages = old.SubtitleLanguages, AudioLanguages = old.AudioLanguages,
        SubtitleSize = old.SubtitleSize, SubtitlePosition = old.SubtitlePosition,
        PeriodicScan = old.PeriodicScan, CloseToTray = old.CloseToTray, WatchFolders = old.WatchFolders,
        OnlineArtwork = old.OnlineArtwork, OnlineArtworkConsent = old.OnlineArtworkConsent, OverrideAss = old.OverrideAss,
        CheckUpdates = old.CheckUpdates, LastUpdateCheck = old.LastUpdateCheck, MusicDownloadFolder = old.MusicDownloadFolder,
        Shortcuts = new(old.Shortcuts),
        Music = new() { Speed = old.Music.Speed }, Video = new() { Speed = old.Video.Speed },
        // Roots, Lists, queues, Page and Active return to their defaults.
    };

    // Clears both play queues (music and video), the current "继续听/继续看"
    // item and its session position, the queue history and every record's
    // last-played time (play history), plus the position side file. The
    // library, playlists, favorites and each file's own resume progress and
    // watch state stay (清除进度 is the separate operation for those).
    // Playback speed is kept. Stop/clear playback first so the playback
    // service does not save the old queue again.
    public void ClearSessions()
    {
        lock (gate)
        {
            EnsureIndexes();
            var saved = new[] { State.Music, State.Video }.Select(s => (Session: s, Queue: s.Queue, s.Index, s.Position, History: s.History)).ToArray();
            var played = items.Where(m => m.LastPlayed != null).Select(m => (Media: m, m.LastPlayed)).ToArray();
            foreach (var session in new[] { State.Music, State.Video })
            {
                session.Queue = []; session.Index = 0; session.Position = 0; session.History = [];
            }
            foreach (var (media, _) in played) media.LastPlayed = null;
            try { SaveCore(played.Select(p => p.Media), includeState: true); }
            catch
            {
                foreach (var (session, queue, index, position, history) in saved)
                { session.Queue = queue; session.Index = index; session.Position = position; session.History = history; }
                foreach (var (media, lastPlayed) in played) media.LastPlayed = lastPlayed;
                throw;
            }
            DeleteSavedPositions();
        }
    }
}
