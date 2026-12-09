// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMedia;

// 1.1.2 data-layer, scanning and privacy regressions (audit A4-A7, D1, D3-D6,
// S1, S2). Headless; every network-looking path below is rejected before any
// file-system call, and uses the reserved ".invalid" host name regardless.
internal static class DataSafetyTest
{
    const string Share = @"\\harmovue-test.invalid\share";

    public static void Run(string data, Action<bool, string> check)
    {
        string root = Path.Combine(data, "data-safety");
        Directory.CreateDirectory(root);
        DataLocationRules(check);
        SwitchIsolation(check);
        SafeValueRules(check);
        CueAndPlaylistConfinement(root, check);
        RestoreValidation(root, check);
        CacheSafety(root, check);
        MonitorScope(root, check);
        ScanDoesNotSerializeState(root, check);
        CheckpointKeepsStateRow(root, check);
        ForwardCompatibleFields(root, check);
        StartupQuarantine(root, check);
        SongDuplicateMerge(root, check);
        ArtworkMissesAndHeaders(root, check);
        ClearRecords(root, check);
    }

    static void DataLocationRules(Action<bool, string> check)
    {
        const string app = @"C:\Apps\HARMOVUE", local = @"C:\Users\u\AppData\Local";
        string appData = Path.Combine(app, "Data"), user = Path.Combine(local, "HARMOVUE", "Data");
        (string, DataLocation.Reason) Resolve(string? env, bool dataExists, bool portable, bool writable) =>
            DataLocation.Resolve(env, app, local, dir => dataExists && dir == appData, file => portable && file == Path.Combine(app, "portable"), _ => writable);
        check(Resolve(null, false, false, true) == (user, DataLocation.Reason.LocalAppData), "D4: a new install keeps its library in %LOCALAPPDATA%\\HARMOVUE\\Data");
        check(Resolve(null, true, false, true) == (appData, DataLocation.Reason.ExistingAppData), "D4: an existing <app>\\Data keeps being used");
        check(Resolve(null, false, true, true) == (appData, DataLocation.Reason.Portable), "D4: a 'portable' marker forces app-directory Data");
        check(Resolve(null, true, true, false) == (user, DataLocation.Reason.AppDirNotWritable) && Resolve(null, false, true, false).Item1 == user,
            "D4: an unwritable app directory falls back to LocalAppData");
        check(Resolve(@"E:\Isolated", true, true, true) == (@"E:\Isolated", DataLocation.Reason.Override), "D4: LOCALMEDIA_DATA keeps priority");
    }

    static void SwitchIsolation(Action<bool, string> check)
    {
        check(Program.IsolationViolation(["--test-library-data"], null) == "--test-library-data"
            && Program.IsolationViolation(["--check-library"], "") == "--check-library"
            && Program.IsolationViolation(["--self-test"], @"E:\Isolated") == null
            && Program.IsolationViolation([@"C:\Music\a.flac"], null) == null,
            "A7: developer switches refuse to run without an isolated LOCALMEDIA_DATA; ordinary opens are unaffected");
    }

    static void SafeValueRules(Action<bool, string> check)
    {
        check(SafeValues.IsMediaId(Guid.NewGuid().ToString("N")) && SafeValues.IsMediaId(Guid.NewGuid().ToString("D"))
            && !SafeValues.IsMediaId(@"..\..\evil") && !SafeValues.IsMediaId("") && !SafeValues.IsMediaId(new string('z', 32)),
            "S1: media ids must be GUIDs");
        check(SafeValues.IsCodepage("gb18030") && SafeValues.IsCodepage("shift_jis") && SafeValues.IsCodepage("utf-8")
            && !SafeValues.IsCodepage("utf-8,stream-record=C:\\x") && !SafeValues.IsCodepage("enca:zh") && !SafeValues.IsCodepage(""),
            "S1: subtitle codepages cannot carry extra mpv options");
        check(SafeValues.IsTrackChoice("auto") && SafeValues.IsTrackChoice("no") && SafeValues.IsTrackChoice("12")
            && !SafeValues.IsTrackChoice("1,start=5") && !SafeValues.IsTrackChoice(""), "S1: track choices are auto, no or a number");
        check(SafeValues.IsNetworkPath(Share + @"\a.mp3") && SafeValues.IsNetworkPath("//host/share/a.mp3") && SafeValues.IsNetworkPath(@"\\?\UNC\host\share\a")
            && !SafeValues.IsNetworkPath(@"\\?\C:\long\a.mp3") && !SafeValues.IsNetworkPath(@"C:\a.mp3") && !SafeValues.IsNetworkPath("a.mp3"),
            "S1: UNC and device paths are recognized as network locations");
        check(Scanner.Classify(@"C:\a\list.m3u8") == Scanner.OpenKind.Playlist && Scanner.Classify(@"C:\a\list.M3U") == Scanner.OpenKind.Playlist
            && Scanner.Classify(@"C:\a\album.cue") == Scanner.OpenKind.Cue && Scanner.Classify(@"C:\a\song.flac") == Scanner.OpenKind.Media
            && !Scanner.IsOpenablePath(@"C:\a\notes.txt") && !Scanner.IsOpenablePath(@"C:\a\._song.flac") && !Scanner.IsOpenablePath(""),
            "N6: open entry classifies media, CUE and playlist paths; playlists are never media");
    }

    static void CueAndPlaylistConfinement(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "cue"), disc = Path.Combine(folder, "disc1");
        Directory.CreateDirectory(disc);
        string sheet = Path.Combine(folder, "album.cue");
        check(Scanner.ResolveCueFile(sheet, @"disc1\a.wav") == Path.Combine(disc, "a.wav") && Scanner.ResolveCueFile(sheet, "a.wav") == Path.Combine(folder, "a.wav")
            && Scanner.ResolveCueFile(sheet, @"..\outside.wav") == null && Scanner.ResolveCueFile(sheet, @"C:\Windows\a.wav") == null
            && Scanner.ResolveCueFile(sheet, @"C:a.wav") == null && Scanner.ResolveCueFile(sheet, Share + @"\a.wav") == null
            && Scanner.ResolveCueFile(sheet, "//harmovue-test.invalid/s/a.wav") == null && Scanner.ResolveCueFile(sheet, @"\root.wav") == null,
            "S2: a CUE FILE resolves only inside the sheet's own folder tree");
        bool Refused(string declared)
        {
            File.WriteAllText(sheet, $"FILE \"{declared}\" WAVE\n TRACK 01 AUDIO\n INDEX 01 00:00:00\n", new UTF8Encoding(false));
            try { Scanner.Cue(sheet); return false; } catch (InvalidDataException) { return true; }
        }
        File.WriteAllText(Path.Combine(disc, "a.wav"), "synthetic");
        File.WriteAllText(sheet, "FILE \"disc1\\a.wav\" WAVE\n TRACK 01 AUDIO\n INDEX 01 00:00:00\n", new UTF8Encoding(false));
        check(Scanner.Cue(sheet).Single().Path == Path.Combine(disc, "a.wav") && Refused(Share + @"\a.wav") && Refused(@"..\..\a.wav") && Refused(Path.Combine(root, "x.wav")),
            "S2: CUE sheets naming a share, an absolute path or a parent escape are refused before reading the source");

        string playlist = Path.Combine(folder, "remote.m3u8");
        File.WriteAllLines(playlist, ["#EXTM3U", Share + @"\a.mp3", "file://harmovue-test.invalid/share/b.mp3", "//harmovue-test.invalid/share/c.mp3", @"\\?\UNC\harmovue-test.invalid\share\d.mp3", "local.mp3"], new UTF8Encoding(false));
        using var store = new Store(Path.Combine(root, "playlist-store"));
        var result = PlaylistFiles.Import(store, playlist);
        check(result.Skipped == 4 && store.Media.Count == 1 && store.Media.Single().Path == Path.Combine(folder, "local.mp3"),
            "S2: M3U import skips UNC and file://host/ entries and creates no records for them");
        string legacy = Path.Combine(folder, "big5.m3u");
        string big5Name = "葉惠美.mp3";
        File.WriteAllText(Path.Combine(folder, big5Name), "synthetic");
        File.WriteAllBytes(legacy, Encoding.GetEncoding(950).GetBytes("#EXTM3U\r\n" + big5Name + "\r\n"));
        var imported = PlaylistFiles.Import(store, legacy);
        check(store.FindById(imported.Lists.Single().Items.Single())?.Path == Path.Combine(folder, big5Name),
            "D6: a Big5 M3U is decoded with the encoding under which its entries exist");
    }

    static void RestoreValidation(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "restore"), media = Path.Combine(folder, "media");
        Directory.CreateDirectory(media);
        string localVideo = Path.Combine(media, "held.mp4");
        File.WriteAllText(localVideo, "synthetic");
        using var store = new Store(Path.Combine(folder, "store"));
        var song = new Media { Path = Path.Combine(media, "song.flac"), Title = "Song" };
        var held = new Media { Path = localVideo, Kind = "video", Title = "Held" };
        var remote = new Media { Path = Share + @"\video\remote.mp4", Kind = "video", Title = "Remote" };
        store.Upsert([song, held, remote]);
        store.State.Roots.Add(new Root { Path = media });
        store.State.Music.Queue = [song.Id];
        store.SaveState();
        string clean = Path.Combine(folder, "clean.db");
        store.Backup(clean);
        using (var header = new FileStream(clean, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var bytes = new byte[20]; header.ReadExactly(bytes);
            check(bytes[18] == 1 && bytes[19] == 1, "D6: exported backups are not left in WAL mode");
        }

        string Variant(string name, Action<SqliteConnection> edit)
        {
            string file = Path.Combine(folder, name + ".db"); File.Copy(clean, file, true);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
            connection.Open(); edit(connection);
            return file;
        }
        void Sql(SqliteConnection c, string sql, params (string, object)[] values)
        {
            using var command = c.CreateCommand(); command.CommandText = sql;
            foreach (var (key, value) in values) command.Parameters.AddWithValue(key, value);
            command.ExecuteNonQuery();
        }
        string badId = @"..\..\evil";
        string traversal = Variant("traversal", c =>
        {
            Sql(c, "UPDATE media SET id=$bad, body=json_set(body,'$.Id',$bad) WHERE id=$id", ("$bad", badId), ("$id", held.Id));
            Sql(c, "UPDATE state SET body=json_set(body,'$.Music.Queue',json('[]'))");
        });
        bool refused = false;
        try { store.Restore(traversal); } catch (InvalidDataException) { refused = true; }
        check(refused && store.FindById(held.Id) != null, "S1: a backup whose media id is not a GUID is refused before replacing data");

        string networkSong = Share + @"\music\remote.flac";
        string crafted = Variant("crafted", c =>
        {
            Sql(c, "UPDATE media SET body=json_set(body,'$.SubCodepage','utf-8,stream-record=C:\\x','$.Audio','1,start=9','$.Subtitle','x') WHERE id=$id", ("$id", song.Id));
            Sql(c, "UPDATE media SET identity=$key, body=json_set(body,'$.Path',$path) WHERE id=$id", ("$key", new Media { Path = networkSong }.Key), ("$path", networkSong), ("$id", song.Id));
            Sql(c, "UPDATE media SET body=json_set(body,'$.ExternalSubtitles',json_array($sub)) WHERE id=$id", ("$sub", Share + @"\subs\a.srt"), ("$id", held.Id));
            Sql(c, "UPDATE state SET body=json_set(body,'$.Roots',json_array(json_object('Path',$share,'Paused',json('false')),json_object('Path',$local,'Paused',json('false'))),'$.SubtitleLanguages','zh,--sub-file=x')",
                ("$share", Share + @"\music"), ("$local", media));
        });
        File.SetAttributes(crafted, FileAttributes.ReadOnly);
        store.Restore(crafted);
        var restoredSong = store.FindById(song.Id)!; var restoredVideo = store.FindById(held.Id)!; var restoredRemote = store.FindById(remote.Id)!;
        check(restoredSong.SubCodepage == "auto" && restoredSong.Audio == "auto" && restoredSong.Subtitle == "auto" && store.State.SubtitleLanguages == new AppState().SubtitleLanguages,
            "S1: restored codepage, track and language fields are whitelisted");
        check(store.State.Roots.Single(r => r.Path.StartsWith(@"\\")).Paused && !store.State.Roots.Single(r => r.Path == media).Paused
            && restoredSong.NetworkHold && restoredRemote.NetworkHold && !restoredSong.Online && !restoredVideo.NetworkHold
            && restoredVideo.ExternalSubtitles.Count == 0 && restoredVideo.HeldSubtitles?.Single() == Share + @"\subs\a.srt" && store.LastRestoreHeldNetworkLocations == 4,
            "S1: restored network roots are paused, records on a share are held offline and share subtitles are held back");
        // A held record is never probed: simulate one on a local path so a probe would be visible.
        restoredVideo.NetworkHold = true; store.SaveMetadata(restoredVideo);
        File.Delete(localVideo);
        store.RefreshVideoFiles(default);
        check(!restoredVideo.VideoFileMissing && !store.FindStaleRecords(default).Contains(restoredVideo),
            "S1: held records are skipped by availability checks and stale-record cleanup");
        File.WriteAllText(localVideo, "synthetic");
        Scanner.Scan(store, media, new Progress<string>(), default).GetAwaiter().GetResult();
        check(!restoredVideo.NetworkHold && restoredSong.NetworkHold && restoredRemote.NetworkHold, "S1: scanning an enabled media folder releases only the records inside it");
        store.ReleaseNetworkHold(Share + @"\subs");
        check(restoredVideo.ExternalSubtitles.SequenceEqual([Share + @"\subs\a.srt"]) && restoredVideo.HeldSubtitles == null,
            "S1: held subtitles return when their folder is added as a media folder");
        check(new FileInfo(crafted).IsReadOnly, "D6: a read-only backup restores through a private copy; the source stays untouched");
        File.SetAttributes(crafted, FileAttributes.Normal);

        // An export made by 1.1.1 kept the WAL flag; restoring it from a folder
        // where no -shm file can be created must still work.
        string locked = Path.Combine(folder, "read-only-folder");
        Directory.CreateDirectory(locked);
        string walBackup = Path.Combine(locked, "old-wal-export.db");
        File.Copy(clean, walBackup);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = walBackup, Pooling = false }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA journal_mode=WAL"; command.ExecuteScalar();
        }
        foreach (string leftover in new[] { walBackup + "-wal", walBackup + "-shm" }) if (File.Exists(leftover)) File.Delete(leftover);
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        bool denied = Icacls($"\"{locked}\" /deny \"{user}:(WD,AD)\"");
        try
        {
            bool cannotCreate = false;
            try { File.WriteAllText(Path.Combine(locked, "probe.txt"), "x"); } catch (UnauthorizedAccessException) { cannotCreate = true; }
            store.Restore(walBackup);
            bool directFails = false;
            try
            {
                using var direct = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = walBackup, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                direct.Open(); using var probe = direct.CreateCommand(); probe.CommandText = "SELECT count(*) FROM media"; probe.ExecuteScalar();
            }
            catch (SqliteException) { directFails = true; }
            check(denied && cannotCreate && directFails, "D6: precondition: this folder blocks file creation and a direct read-only open of the WAL backup fails");
            check(store.FindById(song.Id) != null, "D6: a WAL-flagged backup restores from a folder that cannot hold -wal/-shm files");
        }
        finally { if (denied) Icacls($"\"{locked}\" /remove:d \"{user}\""); }

        foreach (int minute in Enumerable.Range(10, 7))
            File.WriteAllText(Path.Combine(store.DirectoryPath, $"before-restore-20200101-0{minute}000000-{Guid.NewGuid():N}.db"), "old snapshot");
        store.Restore(clean);
        var snapshots = Directory.GetFiles(store.DirectoryPath, "before-restore-*.db");
        check(snapshots.Length == Store.RestoreSnapshotsKept && snapshots.Contains(store.LastRestoreSnapshot, StringComparer.OrdinalIgnoreCase),
            "D6: restore keeps only the newest undo snapshots, including the one just made");
        string hint = Store.RecoveryHint(store.DirectoryPath);
        check(hint.Contains(store.DirectoryPath) && hint.Contains(Path.GetFileName(store.LastRestoreSnapshot!)) && hint.Contains("恢复备份"),
            "D5: the startup failure hint names the data folder, the restore entry and the newest snapshot");
    }

    static void CacheSafety(string root, Action<bool, string> check)
    {
        string cache = Path.Combine(root, "cache-safety", "cache");
        string guid = Guid.NewGuid().ToString("N");
        string plain = MediaCache.EntryPath(cache, guid, ".jpg"), escaped = MediaCache.EntryPath(cache, @"..\..\evil", ".jpg");
        check(plain == Path.Combine(cache, guid + ".jpg") && Path.GetDirectoryName(escaped) == cache && Path.GetFileName(escaped).Length == 64 + 4,
            "S1: cache entry names derived from ids cannot leave the cache folder");
        string target = Path.Combine(root, "junction-target"), link = Path.Combine(root, "junction-link");
        Directory.CreateDirectory(Path.Combine(target, "Data", "cache"));
        if (!Junction(link, target)) { check(true, "D6: junction checks skipped (mklink unavailable)"); return; }
        try
        {
            string behindLink = Path.Combine(link, "Data", "cache");
            check(MediaCache.TryWrite(behindLink, Path.Combine(behindLink, guid + ".bin"), [1, 2, 3]) && File.Exists(Path.Combine(target, "Data", "cache", guid + ".bin")),
                "D6: a Data folder below a junction ancestor can use its cache");
            string linkedCache = Path.Combine(root, "linked-cache", "cache");
            Directory.CreateDirectory(Path.GetDirectoryName(linkedCache)!);
            Junction(linkedCache, target);
            bool refused = false;
            try { MediaCache.TryWrite(linkedCache, Path.Combine(linkedCache, guid + ".bin"), [1]); } catch (IOException) { refused = true; }
            check(refused, "D6: a cache folder that is itself a link is still refused");
            Directory.Delete(linkedCache);
        }
        finally { if (Directory.Exists(link)) Directory.Delete(link); }
    }

    static bool Icacls(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("icacls.exe", arguments) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            process.WaitForExit(10000);
            return process.ExitCode == 0;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    static bool Junction(string link, string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            process.WaitForExit(10000);
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    static void MonitorScope(string root, Action<bool, string> check)
    {
        string watched = Path.Combine(root, "watched");
        Directory.CreateDirectory(watched);
        using var monitor = new DirectoryMonitor();
        monitor.Configure([watched]);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!monitor.IsWatching(watched) && DateTime.UtcNow < until) Thread.Sleep(20);
        Thread.Sleep(100);
        monitor.TakeChanges(); // The first watch start always asks for one full check.
        monitor.Record(watched, WatcherChangeTypes.Deleted, Path.Combine(watched, "download.tmp"), null, folder: false);
        monitor.Record(watched, WatcherChangeTypes.Deleted, Path.Combine(watched, "album.nfo"), null, folder: false);
        monitor.Record(watched, WatcherChangeTypes.Changed, Path.Combine(watched, "Album"), null, folder: true);
        var quiet = monitor.TakeChanges();
        check(monitor.IsWatching(watched) && quiet.Paths.Count == 0 && !quiet.NeedsFullCheck && !monitor.Due,
            "D3: deleting non-media files and folder Changed events do not trigger any rescan");
        string removed = Path.Combine(watched, "Old Album"), renamed = Path.Combine(watched, "New Album");
        monitor.Record(watched, WatcherChangeTypes.Deleted, removed, null, folder: true);
        monitor.Record(watched, WatcherChangeTypes.Renamed, renamed, Path.Combine(watched, "Renamed From"), folder: true);
        monitor.Record(watched, WatcherChangeTypes.Renamed, Path.Combine(watched, "b.flac"), Path.Combine(watched, "a.flac"), folder: false);
        var scoped = monitor.TakeChanges();
        check(!scoped.NeedsFullCheck && scoped.Paths.SetEquals([removed, renamed, Path.Combine(watched, "Renamed From"), Path.Combine(watched, "a.flac"), Path.Combine(watched, "b.flac")])
            && scoped.Renames.Single() == new MediaRename(Path.Combine(watched, "a.flac"), Path.Combine(watched, "b.flac")),
            "D3: a confirmed folder removal or rename records only that folder, scoped to its media folder");
        monitor.Record(Path.Combine(root, "elsewhere"), WatcherChangeTypes.Created, Path.Combine(root, "elsewhere", "x.mp3"), null, folder: false);
        check(monitor.TakeChanges().Paths.Count == 0, "D3: events from an unconfigured root are ignored");

        string videos = Path.Combine(root, "monitor-videos"), sub = Path.Combine(videos, "Season 1");
        Directory.CreateDirectory(sub);
        string inside = Path.Combine(sub, "e1.mp4"), outside = Path.Combine(videos, "film.mp4");
        File.WriteAllText(inside, "synthetic"); File.WriteAllText(outside, "synthetic");
        using var store = new Store(Path.Combine(root, "monitor-store"));
        var first = new Media { Path = inside, Kind = "video" }; var second = new Media { Path = outside, Kind = "video" };
        store.Upsert([first, second]);
        File.Delete(inside); Directory.Delete(sub); File.Delete(outside);
        store.RefreshVideoFiles(default, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sub });
        check(first.VideoFileMissing && !second.VideoFileMissing, "D3: a removed folder path checks exactly the videos below it");
    }

    static void ScanDoesNotSerializeState(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "scan-state");
        using var store = new Store(folder);
        var seed = new Media { Path = Path.Combine(folder, "seed.flac") };
        store.Upsert([seed]);
        store.State.Music.Queue = [seed.Id];
        store.State.Volume = 40;
        store.SaveState();
        store.State.Volume = 33; // An unsaved UI edit must not be written by the scan thread.
        Exception? failure = null;
        var scanner = new Thread(() =>
        {
            try
            {
                for (int batch = 0; batch < 120; batch++)
                    store.Upsert(Enumerable.Range(0, 30).Select(i => new Media { Path = Path.Combine(folder, $"b{batch}-{i}.flac") }).ToArray());
            }
            catch (Exception error) { failure = error; }
        });
        scanner.Start();
        while (scanner.IsAlive)
        {
            store.State.Music.History.Add(0);
            if (store.State.Music.History.Count > 50) store.State.Music.History.RemoveAt(0);
            store.State.Lists.Add(new MediaList { Name = "temp", Items = [seed.Id] });
            store.State.Lists.RemoveAt(store.State.Lists.Count - 1);
        }
        scanner.Join();
        check(failure == null && store.Media.Count == 1 + 120 * 30 && StateValue(folder, "$.Volume") == "40",
            "A4: scan batches commit while the UI thread mutates State, and never serialize it");
    }

    static string? StateValue(string folder, string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json_extract(body,$p) FROM state WHERE id=1";
        command.Parameters.AddWithValue("$p", path);
        return command.ExecuteScalar()?.ToString();
    }

    static void CheckpointKeepsStateRow(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "checkpoint");
        using var store = new Store(folder);
        var song = new Media { Path = Path.Combine(folder, "song.flac") };
        store.Upsert([song]);
        store.State.Music.Queue = [song.Id];
        store.State.Music.Position = 5;
        store.SaveState();
        song.Position = 42; store.State.Music.Position = 42;
        store.SavePlaybackBatch([song]);
        check(StateValue(folder, "$.Music.Position") == "5" && File.Exists(Path.Combine(folder, Store.PositionFileName)),
            "A5: a progress-only checkpoint does not rewrite the settings and queue JSON");
        using (var reopened = new Store(folder))
            check(reopened.State.Music.Position == 42 && reopened.FindById(song.Id)?.Position == 42,
                "A5: the separately stored position is restored for the same queue occurrence");
        store.State.Music.Position = 0; store.SaveState();
        using (var reset = new Store(folder))
            check(reset.State.Music.Position == 0, "A5: a later full save (for example a reset) wins over the older side file");
    }

    static void ForwardCompatibleFields(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "forward");
        string id;
        using (var store = new Store(folder))
        {
            var song = new Media { Path = Path.Combine(folder, "a.flac"), Title = "Old" };
            store.Upsert([song]); store.State.Lists.Add(new MediaList { Name = "L", Items = [song.Id] }); store.SaveState(); id = song.Id;
        }
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Pooling = false }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "UPDATE media SET body=json_set(body,'$.FutureRating',5,'$.DownloadedLyrics',json_object('Text','[00:01.00]x','Timed',json('true'),'Source','lrclib'));"
                + "UPDATE state SET body=json_set(body,'$.FutureSetting','keep','$.Music.FutureQueueMode','smart','$.Lists[0].FutureColor','blue')";
            command.ExecuteNonQuery();
        }
        using (var store = new Store(folder))
        {
            var song = store.FindById(id)!; song.Title = "New"; store.SaveMetadata(song); store.State.Volume = 12; store.SaveState();
        }
        string body;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Pooling = false }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT body FROM media"; body = (string)command.ExecuteScalar()!;
        }
        check(body.Contains("\"FutureRating\":5") && body.Contains("\"Source\":\"lrclib\"") && body.Contains("\"Title\":\"New\"")
            && StateValue(folder, "$.FutureSetting") == "keep" && StateValue(folder, "$.Music.FutureQueueMode") == "smart" && StateValue(folder, "$.Lists[0].FutureColor") == "blue"
            && StateValue(folder, "$.Volume") == "12", "A6: fields written by a newer version survive a save by this version");
    }

    static void StartupQuarantine(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "quarantine-store");
        string goodId;
        using (var store = new Store(folder))
        {
            var good = new Media { Path = Path.Combine(folder, "good.flac") };
            store.Upsert([good]); goodId = good.Id;
            store.State.Lists.Add(new MediaList { Name = "L", Items = [good.Id, "0123456789abcdef0123456789abcdef"] });
            store.State.Music.Queue = [good.Id]; store.SaveState();
        }
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Pooling = false }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO media VALUES('0123456789abcdef0123456789abcdef','X|BROKEN','{\"Id\":\"0123456789abcdef0123456789abcdef\",\"Path\":12345}');"
                + "INSERT INTO media VALUES('..\\evil','Y|EVIL',json_object('Id','..\\evil','Path','C:\\evil.flac'));"
                + "UPDATE media SET body=json_set(body,'$.SubCodepage','utf-8,stream-record=C:\\x') WHERE id='" + goodId + "'";
            command.ExecuteNonQuery();
        }
        using (var store = new Store(folder))
        {
            check(store.QuarantinedRecords == 2 && store.Media.Count == 1 && File.Exists(store.QuarantineFile) && File.ReadAllText(store.QuarantineFile!).Contains("12345")
                && store.State.Lists[0].Items.SequenceEqual([goodId]) && store.FindById(goodId)?.SubCodepage == "auto",
                "D5: unreadable or unsafe rows are quarantined to a file instead of blocking startup; references are repaired");
        }
        using (var store = new Store(folder))
            check(store.QuarantinedRecords == 0 && store.Media.Count == 1, "D5: quarantined rows left the database");
        var failing = new Store(folder);
        failing.State.Extra = new() { ["broken"] = default };
        failing.Dispose();
        bool released;
        try { using var exclusive = new FileStream(Path.Combine(folder, "library.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.None); released = true; }
        catch (IOException) { released = false; }
        check(failing.SaveFailedOnClose && released, "D5: a failed final save still closes the database and does not throw");
    }

    static void SongDuplicateMerge(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "song-merge"), media = Path.Combine(folder, "media");
        Directory.CreateDirectory(media);
        using var store = new Store(Path.Combine(folder, "store"));
        // Explicit relocation onto an already indexed copy merges it.
        string oldPath = Path.Combine(media, "old.flac"), newPath = Path.Combine(media, "new.flac");
        File.WriteAllText(newPath, "relocated song");
        var original = new Media { Path = oldPath, Title = "Song", Favorite = true, LyricsDelayMilliseconds = 250 };
        var duplicate = new Media { Path = newPath, Title = "Song (scanned)", Size = new FileInfo(newPath).Length, ModifiedUtc = File.GetLastWriteTimeUtc(newPath) };
        store.Upsert([original, duplicate]);
        store.State.Lists.Add(new MediaList { Name = "Mine", Items = [original.Id] });
        store.State.Music.Queue = [duplicate.Id, original.Id]; store.State.Music.Index = 0;
        store.SaveState();
        var relinks = store.RelinkFile(original, newPath);
        check(relinks.Single().RemovedId == duplicate.Id && store.FindById(duplicate.Id) == null && original.Path == newPath && original.Favorite
            && original.LyricsDelayMilliseconds == 250 && store.State.Music.Queue.SequenceEqual([original.Id, original.Id])
            && store.State.Lists.Single(l => l.Name == "Mine").Items.Single() == original.Id && store.Media.Count == 1,
            "D1: relocating a song onto an already scanned copy merges the duplicate instead of refusing");

        // A move found by a scan, where the new path was indexed first.
        string before = Path.Combine(media, "moved-before.flac"), after = Path.Combine(media, "Album", "moved-after.flac");
        File.WriteAllText(before, "unique moved song bytes");
        var song = Scanner.Read(before);
        song.Favorite = true;
        store.Upsert([song]);
        store.State.Lists.Add(new MediaList { Name = "Moved", Items = [song.Id] }); store.SaveState();
        Directory.CreateDirectory(Path.GetDirectoryName(after)!);
        File.Move(before, after);
        var early = Scanner.Read(after);
        store.Upsert([early]);
        store.State.Music.Queue = [early.Id]; store.State.Music.Index = 0; store.SaveState();
        Scanner.Scan(store, media, new Progress<string>(), default).GetAwaiter().GetResult();
        check(store.FindById(early.Id) == null && store.FindById(song.Id) is { Favorite: true } kept && kept.Path == after
            && store.State.Music.Queue.Single() == song.Id && store.State.Lists.Single(l => l.Name == "Moved").Items.Single() == song.Id
            && store.Media.Count(m => m.Path.Equals(after, StringComparison.OrdinalIgnoreCase)) == 1,
            "D1: a scan merges a moved song's duplicate record into the record holding its favorite and playlist entry");
        store.SaveState();
        check(StateValue(store.DirectoryPath, "$.Music.Queue[0]") == song.Id, "D1: the merged queue reference is persisted by the next UI-side save");
    }

    static void ArtworkMissesAndHeaders(string root, Action<bool, string> check)
    {
        string cache = Path.Combine(root, "artwork", "cache");
        Directory.CreateDirectory(cache);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("miss"u8));
        using (var artwork = new ArtworkCache(cache, enabled: true)) artwork.NoteMiss(key, TimeSpan.FromHours(8));
        using (var restarted = new ArtworkCache(cache, enabled: true))
            check(restarted.IsSuppressed(key) && !restarted.IsSuppressed(new string('0', 64)), "D6: online artwork misses persist across restarts with their expiry");

        var png = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        png[16] = 0; png[17] = 0; png[18] = 0x13; png[19] = 0x88; // 5000
        png[23] = 10;
        bool headerOnly = ImageHeader.TryReadSize(png) == (5000, 10) && !ArtworkCache.AcceptableSize(5000, 10);
        bool real = true;
        foreach (var format in new[] { System.Drawing.Imaging.ImageFormat.Jpeg, System.Drawing.Imaging.ImageFormat.Png, System.Drawing.Imaging.ImageFormat.Gif, System.Drawing.Imaging.ImageFormat.Bmp })
        {
            using var bitmap = new Bitmap(321, 123);
            using var stream = new MemoryStream();
            bitmap.Save(stream, format);
            real &= ImageHeader.TryReadSize(stream.ToArray()) == (321, 123);
        }
        check(headerOnly && real && ImageHeader.TryReadSize([1, 2, 3]) == null, "D6: image dimensions are read from the header before a full decode");
    }

    static void ClearRecords(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "clear-records"), media = Path.Combine(folder, "media");
        Directory.CreateDirectory(media);
        string song = Path.Combine(media, "song.flac"), film = Path.Combine(media, "film.mp4");
        File.WriteAllText(song, "synthetic song"); File.WriteAllText(film, "synthetic film");
        using var store = new Store(Path.Combine(folder, "store"));
        var music = new Media { Path = song, Favorite = true, Position = 30, LastPlayed = DateTime.UtcNow, LyricsDelayMilliseconds = 120 };
        var video = new Media { Path = film, Kind = "video", Position = 50, Watch = "未看完", LastPlayed = DateTime.UtcNow };
        store.Upsert([music, video]);
        store.State.Roots.Add(new Root { Path = media });
        store.State.Lists.Add(new MediaList { Name = "歌单", Items = [music.Id] });
        store.State.Music.Queue = [music.Id, music.Id]; store.State.Music.Index = 1; store.State.Music.Position = 30; store.State.Music.History = [0];
        store.State.Video.Queue = [video.Id]; store.State.Video.Position = 50;
        store.State.Theme = "light"; store.State.Volume = 21; store.State.OnlineArtwork = store.State.OnlineArtworkConsent = true;
        store.State.Shortcuts["全屏"] = "F";
        store.SaveState();
        store.SavePlaybackBatch([music]); // leaves playback-position.json behind
        string sideFile = Path.Combine(store.DirectoryPath, Store.PositionFileName);

        store.ClearSessions();
        check(store.State.Music.Queue.Count == 0 && store.State.Video.Queue.Count == 0 && store.State.Music.Position == 0 && store.State.Video.Position == 0
            && store.State.Music.History.Count == 0 && music.LastPlayed == null && video.LastPlayed == null && !File.Exists(sideFile),
            "Clear sessions empties both queues, current positions, play history and the position file");
        check(store.Media.Count == 2 && store.State.Lists.Single().Items.Single() == music.Id && music.Favorite && music.Position == 30 && video.Position == 50
            && video.Watch == "未看完" && store.State.Roots.Count == 1, "Clear sessions keeps the library, playlists, favorites and per-file progress");
        store.State.Music.Queue = [music.Id]; store.SaveState();
        store.SavePlaybackBatch([music]);

        string backup = store.ResetLibrary();
        check(File.Exists(backup) && Path.GetDirectoryName(backup) == store.DirectoryPath && Path.GetFileName(backup).StartsWith("before-reset-", StringComparison.Ordinal),
            "Reset writes a timestamped backup into the data folder first");
        check(store.Media.Count == 0 && store.State.Lists.Count == 0 && store.State.Roots.Count == 0 && store.State.Music.Queue.Count == 0
            && store.State.Video.Queue.Count == 0 && !File.Exists(sideFile) && File.Exists(song) && File.Exists(film),
            "Reset leaves zero records, playlists, folders and queues, and never touches media files");
        check(store.State.Theme == "light" && store.State.Volume == 21 && store.State.OnlineArtworkConsent && store.State.Shortcuts["全屏"] == "F",
            "Reset keeps UI preferences and the online artwork setting");
        using (var reopened = new Store(store.DirectoryPath))
            check(reopened.Media.Count == 0 && reopened.State.Lists.Count == 0 && reopened.State.Roots.Count == 0, "Reset is persisted");
        store.Restore(backup);
        check(store.Media.Count == 2 && store.State.Lists.Single().Items.Single() == music.Id && store.State.Roots.Single().Path == media
            && store.FindById(music.Id) is { Favorite: true, Position: 30, LyricsDelayMilliseconds: 120 } && store.State.Music.Queue.Single() == music.Id,
            "The reset backup restores the original library, playlists, folders and queue");
    }
}
