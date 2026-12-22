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
        UpgradeAndRestorePositions(root, check);
        RepairQueueHistory(root, check);
        check(!SafeValues.IsCodepage("utf-8\n") && !SafeValues.IsLanguageList("eng\n")
            && !SafeValues.IsMediaId(" " + Guid.NewGuid().ToString("N")), "S1: exact inputs reject trailing controls and padded identifiers");
        ForwardCompatibleFields(root, check);
        TextSnapshots(root, check);
        MediaEdits(root, check);
        RejectedEdits(root, check);
        RowCollisions(root, check);
        StartupQuarantine(root, check);
        NullableLegacyFields(root, check);
        FailedStartup(root, check);
        SongDuplicateMerge(root, check);
        FileIdentity(root, check);
        ResolveEntries(root, check);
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
        foreach (string flag in new[] { "--test-ui-theme", "--test-audit-window", "--test-window-size=920x650" })
            check(Program.IsolationViolation([flag], " ") == flag && Program.IsolationViolation([flag], "isolated") == null,
                $"A7: {flag} requires an explicit test profile");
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
        // The fake probes never perform network I/O. A timed-out open can
        // remain blocked in native code and must not stall the next local CUE.
        var lanes = new FileProbePool();
        using var release = new ManualResetEventSlim(false);
        using var occupied = new CountdownEvent(2);
        using var finished = new CountdownEvent(2);
        using var stopped = new CancellationTokenSource();
        bool Blocked()
        {
            occupied.Signal();
            try { return release.Wait(15000); }
            finally { finished.Signal(); }
        }
        var slow = new[] { lanes.RunAsync(Share + @"\a.cue", Blocked, stopped.Token),
            lanes.RunAsync(folder, Blocked, stopped.Token, Share + @"\b.wav") };
        try
        {
            check(occupied.Wait(7000), "two simulated remote opens reached their bounded workers");
            stopped.Cancel();
            try { Task.WhenAll(slow).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            var local = lanes.RunAsync(folder, () => true, default);
            check(local.Wait(3000) && local.Result && slow.All(task => task.IsCanceled),
                "a local CUE remains available after two cancelled but still blocked network reads");
            using var timeout = new CancellationTokenSource(150);
            var third = lanes.RunAsync(Share + @"\c.cue", () => true, timeout.Token);
            try { third.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            check(third.IsCanceled, "a cancelled caller does not release a native read slot prematurely");
        }
        finally { release.Set(); finished.Wait(5000); }

        Directory.CreateDirectory(disc);
        string sheet = Path.Combine(folder, "album.cue");
        string drive = Path.GetPathRoot(folder)!;
        check(Scanner.ResolveCueFile(Path.Combine(drive, "album.cue"), "a.wav") == Path.Combine(drive, "a.wav"),
            "CUE at a volume root resolves a relative file without dropping or doubling the separator");

        bool Invalid(string lines)
        {
            File.WriteAllText(sheet, "FILE \"audio.wav\" WAVE\n" + lines);
            try { Scanner.Cue(sheet); return false; }
            catch (InvalidDataException) { return true; }
        }
        check(Invalid("TRACK 01 AUDIO\nINDEX 01 2147483647:00:00\n") && Invalid("TRACK 4294967296 AUDIO\nINDEX 01 00:00:00\n"),
            "CUE track and minute overflow are reported as invalid metadata, never negative time");
        check(Invalid("TRACK 01 AUDIO\nFILE \"other.wav\" WAVE\nINDEX 01 00:00:00\n"),
            "FILE between TRACK and INDEX does not make the scanner and player disagree");
        check(Invalid("TRACK 01 AUDIO\nINDEX 01 00:00:00\nREM " + new string('a', 2 * 1024 * 1024)),
            "CUE ingestion applies the same size ceiling as the native on-load check");
        File.WriteAllText(sheet, "TRACK 01 MODE1/2352\nINDEX 01 00:00:00\nFILE \"audio.wav\" WAVE\nTRACK 02 AUDIO\nINDEX 01 00:00:00\nTRACK 03 AUDIO\nINDEX 01 00:12:37\n");
        var mixed = Scanner.Cue(sheet);
        check(mixed.Count == 2 && mixed[0].End == mixed[1].Start && Math.Abs(mixed[1].Start - 12 - 37d / 75) < .000001,
            "mixed-mode sheets preserve frame precision and skip leading non-audio indices");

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

        string escaped = Path.Combine(root, "elsewhere"), redirect = Path.Combine(folder, "redirect");
        Directory.CreateDirectory(escaped);
        File.WriteAllText(Path.Combine(escaped, "hidden.wav"), "owned redirected fixture");
        if (Junction(redirect, escaped))
        {
            try
            {
                check(Refused(@"redirect\hidden.wav") && Refused(@"redirect\missing.wav"),
                    "a CUE cannot escape through an intermediate directory junction, including a missing source");
                using var outside = new Store(Path.Combine(root, "redirected-store"));
                string linkedList = Path.Combine(folder, "linked.m3u8");
                File.WriteAllLines(linkedList, [@"redirect\hidden.wav", @"disc1\a.wav"]);
                var links = PlaylistFiles.Import(outside, linkedList);
                check(links.Skipped == 1 && outside.Media.Single().Path == Path.Combine(disc, "a.wav"),
                    "a playlist skips redirected entries before probing them and keeps ordinary subfolders");
            }
            finally { Directory.Delete(redirect); }
        }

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

        int lists = store.State.Lists.Count;
        string broken = Path.Combine(folder, "interrupt.m3u8");
        File.WriteAllLines(broken, ["pending.mp3", "pending.mp3"]);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(store.DirectoryPath, "library.db"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TRIGGER refuse_state BEFORE UPDATE ON state BEGIN SELECT RAISE(ABORT,'test only'); END;";
        command.ExecuteNonQuery();
        bool aborted = false;
        try { PlaylistFiles.Import(store, broken); }
        catch (SqliteException) { aborted = true; }
        finally { command.CommandText = "DROP TRIGGER refuse_state"; command.ExecuteNonQuery(); }
        using var reopened = new Store(store.DirectoryPath);
        check(aborted && store.State.Lists.Count == lists && store.Media.Count == 2 && reopened.Media.Count == 2
            && reopened.State.Lists.Count == lists, "an interrupted playlist import leaves neither a partial list nor orphaned media");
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
            Sql(c, "UPDATE media SET body=json_set(body,'$.CoverPath',$cover) WHERE id=$id", ("$cover", Share + @"\pictures\cover.jpg"), ("$id", held.Id));
            Sql(c, "UPDATE media SET body=json_set(body,'$.ExternalSubtitles',json_array($sub)) WHERE id=$id", ("$sub", Share + @"\subs\a.srt"), ("$id", held.Id));
            Sql(c, "UPDATE state SET body=json_set(body,'$.Roots',json_array(json_object('Path',$share,'Paused',json('false')),json_object('Path',$local,'Paused',json('false'))),'$.SubtitleLanguages','zh,--sub-file=x')",
                ("$share", Share + @"\music"), ("$local", media));
        });
        File.SetAttributes(crafted, FileAttributes.ReadOnly);
        store.Restore(crafted);
        var restoredSong = store.FindById(song.Id)!; var restoredVideo = store.FindById(held.Id)!; var restoredRemote = store.FindById(remote.Id)!;
        check(restoredVideo.CoverPath == "" && !restoredVideo.NetworkHold,
            "restoring a remote cover cannot start a share lookup for an otherwise local video");
        check(restoredSong.SubCodepage == "auto" && restoredSong.Audio == "auto" && restoredSong.Subtitle == "auto" && store.State.SubtitleLanguages == new AppState().SubtitleLanguages,
            "S1: restored codepage, track and language fields are whitelisted");
        check(store.State.Roots.Single(r => r.Path.StartsWith(@"\\")).Paused && !store.State.Roots.Single(r => r.Path == media).Paused
            && restoredSong.NetworkHold && restoredRemote.NetworkHold && !restoredSong.Online && !restoredVideo.NetworkHold
            && restoredVideo.ExternalSubtitles.Count == 0 && restoredVideo.HeldSubtitles?.Single() == Share + @"\subs\a.srt" && store.LastRestoreHeldNetworkLocations == 5,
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
        check(restoredVideo.CoverPath == "", "enabling a different folder does not release a restored remote cover");
        store.ReleaseNetworkHold(Share + @"\pictures");
        check(restoredVideo.CoverPath == Share + @"\pictures\cover.jpg", "enabling the artwork folder restores the original cover choice");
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
        string reserved = MediaCache.EntryPath(cache, "CON", ".jpg");
        check(Path.GetFileNameWithoutExtension(reserved).Length == 64, "generated cache names never address a reserved device");

        Directory.CreateDirectory(cache);
        // Reserve a large logical entry without allocating a matching byte array.
        using (var output = File.Create(plain)) output.SetLength(MediaCache.MaximumBytes - MediaCache.WorkspaceBytes - 4);
        using (MediaCache.Acquire(cache, plain))
        using (var workspace = MediaCache.CreateWorkspace(cache))
        {
            string scratch = Path.Combine(workspace!.DirectoryPath, "test.tmp");
            File.WriteAllBytes(scratch, [1, 2, 3, 4, 5]);
            check(MediaCache.TryWrite(cache, escaped, [1, 2, 3, 4]) && File.Exists(plain),
                "an active workspace reserves its maximum once, even while its image is being written");
            string extra = Path.Combine(cache, "extra.bin");
            check(MediaCache.TryWrite(cache, extra, [1]) && !File.Exists(escaped) && File.Exists(plain) && File.Exists(scratch),
                "cache pressure evicts an unpinned entry, preserving pinned artwork and unfinished frames");
            MediaCache.ClearAsync(cache).GetAwaiter().GetResult();
            check(!File.Exists(extra) && File.Exists(plain) && File.Exists(scratch), "clear leaves only pinned files and active workspaces");
        }
        MediaCache.ClearAsync(cache).GetAwaiter().GetResult();
        check(MediaCache.GetSizeAsync(cache).GetAwaiter().GetResult() == 0, "released image and workspace can be completely cleared");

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
        monitor.Requeue(scoped, signal: false);
        check(!monitor.Due, "a scan cancelled by the user keeps its changes without restarting itself");
        monitor.Requeue(scoped, signal: true);
        Thread.Sleep(500);
        var again = monitor.Due ? monitor.TakeChanges() : null;
        check(again != null && again.Paths.SetEquals(scoped.Paths) && again.HasFolders && !again.NeedsFullCheck && again.Renames.Contains(scoped.Renames.Single()),
            "changes taken by an interrupted scan are read again");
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
        string checkpoint = Path.Combine(folder, Store.PositionFileName);
        byte[] stale = File.ReadAllBytes(checkpoint);
        store.State.Music.Position = 0; store.SaveState();
        // Interrupt between the state transaction and atomic side-file replacement.
        File.WriteAllBytes(checkpoint, stale);
        using (var reset = new Store(folder))
            check(reset.State.Music.Position == 0, "A5: a committed reset wins even if interrupted before the side file was replaced");
    }

    static void UpgradeAndRestorePositions(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "legacy-progress");
        string side = Path.Combine(folder, Store.PositionFileName), backup = Path.Combine(folder, "before.db");
        var song = new Media { Path = Path.Combine(folder, "song.flac") };
        using (var db = new Store(folder))
        {
            db.Upsert([song]);
            db.State.Music.Queue = [song.Id, song.Id];
            db.State.Music.Index = 1;
            db.State.Music.Position = 5;
        }
        // Recreate 1.1.3's unversioned row and newer side file for the second occurrence.
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Pooling = false }.ToString()))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE state SET body=json_remove(body,'$.PositionRevision')";
            cmd.ExecuteNonQuery();
        }
        File.WriteAllText(side, JsonSerializer.Serialize(new { Music = new { song.Id, Index = 1, Position = 42 }, Video = (object?)null }));
        using var store = new Store(folder);
        check(store.State.Music is { Index: 1, Position: 42 }, "A5: 1.1.3's last checkpoint wins on upgrade");
        store.Backup(backup);
        store.State.Music.Position = 86;
        store.SavePlaybackBatch([]);
        // Simulate another reader preventing deletion while restoring a snapshot of the same session.
        using (File.Open(side, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store.Restore(backup);
            check(store.State.Music is { Index: 1, Position: 42 } && store.State.Music.Queue.SequenceEqual([song.Id, song.Id]),
                "A5: an occupied newer side file cannot override the restored snapshot");
        }
    }

    static void RepairQueueHistory(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "repair-history");
        var song = new Media { Path = Path.Combine(folder, "a.flac") };
        var gone = new Media { Path = Path.Combine(folder, "b.flac") };
        var video = new Media { Path = Path.Combine(folder, "c.mp4"), Kind = "video" };
        using (var db = new Store(folder))
        {
            db.Upsert([song, gone, video]);
            var q = db.State.Music;
            q.Queue = [song.Id, gone.Id, song.Id, gone.Id, song.Id];
            q.Index = 2; q.Position = 71; q.History = [0, 1, 2, 3, 4, 0];
            int count = db.RemoveRecords([gone, gone]);
            check(count == 1 && q.Queue.SequenceEqual([song.Id, song.Id, song.Id]) && q.Index == 1
                && q.Position == 71 && q.History.SequenceEqual([0, 1, 2, 0]),
                "removing a record once preserves the positions and history of all surviving occurrences");
            q.Queue = [gone.Id, song.Id, video.Id, song.Id, song.Id];
            q.Index = 3; q.History = [1, 0, 1, 4, -1, 2, 3, 8];
            db.State.Lists.Add(new MediaList { Name = "songs", Items = [video.Id, song.Id, gone.Id, song.Id] });
        }
        // Simulate the final uncommitted progress change for the surviving occurrence.
        string side = Path.Combine(folder, Store.PositionFileName);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(side))!;
        saved["Music"]!["Position"] = 83;
        File.WriteAllText(side, saved.ToJsonString());
        using var reopened = new Store(folder);
        var repaired = reopened.State.Music;
        check(repaired.Queue.SequenceEqual([song.Id, song.Id, song.Id]) && repaired.Index == 1 && repaired.Position == 83
            && repaired.History.SequenceEqual([0, 0, 2, 1]) && reopened.State.Lists.Single().Items.SequenceEqual([song.Id, song.Id]),
            "startup drops only invalid or cross-kind references and maps history by occurrence");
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

    static void TextSnapshots(string root, Action<bool, string> check)
    {
        foreach (string encoding in new[] { "UTF-8", "UTF-16le" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, encoding)).FullName;
            string file = Path.Combine(dir, "library.db"), backup = Path.Combine(dir, "copy.db");
            var db = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
            using (var c = new SqliteConnection(db))
            {
                c.Open(); using var setup = c.CreateCommand();
                setup.CommandText = $"PRAGMA encoding='{encoding}'; PRAGMA page_size=8192; CREATE TABLE media(id TEXT PRIMARY KEY,identity TEXT UNIQUE NOT NULL,body TEXT NOT NULL)";
                setup.ExecuteNonQuery();
            }
            var song = new Media { Path = Path.Combine(dir, "花开 🎼.flac"), Title = "Été", Category = "A&B" };
            using (var store = new Store(dir))
            {
                store.Upsert([song]);
                song.Title += " · 花开 🎼";
                song.Bookmarks.Add(17.5);
                song.ExternalSubtitles.Add(Path.Combine(dir, "français.srt"));
                store.Save();
                store.Save();
                store.Backup(backup);
            }
            using (var c = new SqliteConnection(db))
            {
                c.Open(); using var read = c.CreateCommand();
                read.CommandText = "SELECT typeof(body),json_extract(body,'$.Title'),body FROM media";
                using var r = read.ExecuteReader();
                check(r.Read() && r.GetString(0) == "text" && r.GetString(1) == song.Title
                    && r.GetString(2) == JsonSerializer.Serialize(song), $"{encoding}: saved media stays canonical SQLite text");
            }
            using var loaded = new Store(dir);
            check(loaded.FindById(song.Id) is { } row && row.Title == song.Title && row.Bookmarks.Single() == 17.5
                && row.ExternalSubtitles.SequenceEqual(song.ExternalSubtitles), $"{encoding}: a changed list and title survive duplicate saves");
            loaded.Restore(backup);
            check(loaded.FindById(song.Id)?.Title == song.Title, $"{encoding}: export and restore preserve non-ASCII fields");
        }
    }

    static void MediaEdits(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "edit-snapshots");
        using var store = new Store(dir);
        var item = new Media { Path = Path.Combine(dir, "first.mp4"), Kind = "video" };
        store.Upsert([item]);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(dir, "library.db"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        void Verify(string field)
        {
            store.Save();
            command.CommandText = "SELECT body FROM media";
            if ((string?)command.ExecuteScalar() != JsonSerializer.Serialize(item))
                throw new Exception("An in-place edit was not saved: " + field);
        }

        // Exercise every serialized setter, including fields added in the future.
        foreach (var p in typeof(Media).GetProperties(System.Reflection.BindingFlags.Instance |
                     System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
        {
            if (!p.CanWrite || p.Name == nameof(Media.Id) || !p.GetMethod!.IsPublic &&
                !p.IsDefined(typeof(System.Text.Json.Serialization.JsonIncludeAttribute), false)) continue;
            var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            object sample = p.Name switch
            {
                nameof(Media.Kind) => "music",
                nameof(Media.Path) => Path.Combine(dir, "other.flac"),
                nameof(Media.Cue) => Path.Combine(dir, "other.cue"),
                nameof(Media.CueDeclaredPath) => Path.Combine(dir, "other-source.flac"),
                _ when type == typeof(string) => "changed",
                _ when type == typeof(Guid) => Guid.NewGuid(),
                _ when type == typeof(DateTime) => DateTime.UnixEpoch,
                _ when type == typeof(bool) => !(bool)p.GetValue(item)!,
                _ when type == typeof(TrackHint) => new TrackHint(new string('B', 64), 9, 7),
                _ when type == typeof(MusicOrigin) => new MusicOrigin("维基共享", "https://commons.wikimedia.org/?curid=1",
                    "CC BY 4.0", "Wikimedia:1", "https://creativecommons.org/licenses/by/4.0/", "test", "artist"),
                _ when type == typeof(SavedLyrics) => new SavedLyrics("test", false),
                _ when type.IsGenericType => Activator.CreateInstance(type)!,
                _ => Convert.ChangeType(19, type)
            };
            p.SetValue(item, sample);
            Verify(p.Name);
        }
        item.Bookmarks.Add(4); Verify("bookmark add");
        item.Bookmarks[0] = 9; Verify("bookmark replacement");
        item.Bookmarks.Clear(); Verify("bookmark clear");
        item.HeldSubtitles!.Add("held.srt"); Verify("held addition");
        item.HeldSubtitles.Clear(); Verify("held clear");
        item.ExternalSubtitles.Add("external.srt"); Verify("external addition");
        item.ExternalSubtitles.Clear(); Verify("external clear");
        item.Extra!["Rating"] = JsonSerializer.SerializeToElement(4); Verify("extra");
        item.Extra.Clear(); Verify("extra clear");
        item.DownloadedLyrics = new("歌", false) { Extra = [] }; Verify("lyrics");
        item.DownloadedLyrics.Extra!["Source"] = JsonSerializer.SerializeToElement(1); Verify("lyrics source");
        item.DownloadedLyrics.Extra.Clear(); Verify("lyrics source clear");
        check(true, "every stored media property and mutable collection survives independent saves");

        command.CommandText = "CREATE TRIGGER fail BEFORE UPDATE ON media BEGIN SELECT RAISE(ABORT,'simulated'); END";
        command.ExecuteNonQuery();
        item.Title = "after failure";
        bool failed = false;
        try { store.Save(); } catch (SqliteException) { failed = true; }
        command.CommandText = "DROP TRIGGER fail"; command.ExecuteNonQuery();
        Verify("retry after rollback");
        check(failed, "a failed media save does not mark pending changes as persisted");
    }

    static void RejectedEdits(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "edit-rollback");
        using var store = new Store(dir);
        var item = new Media { Path = Path.Combine(dir, "movie.mp4"), Kind = "video", Watch = "未看完",
            Duration = 120, Position = 45, WatchedSeconds = 31, Bookmarks = [12] };
        store.Upsert([item]);
        store.State.Video.Queue = [item.Id, item.Id]; store.State.Video.Index = 1; store.State.Video.Position = 45;
        store.SaveState();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(dir, "library.db"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail BEFORE UPDATE ON media BEGIN SELECT RAISE(ABORT,'simulated'); END";
        command.ExecuteNonQuery();
        bool Refused(Action action)
        {
            try { action(); return false; }
            catch (SqliteException) { return true; }
        }
        check(Refused(() => store.ResetVideoProgress(item)) && item is { Watch: "未看完", Position: 45, WatchedSeconds: 31 }
            && store.State.Video is { Index: 1, Position: 45 }, "rejected progress reset preserves the video and current queue position in memory");
        check(Refused(() => store.SetWatchState(item, "已看")) && !item.WatchManual && item.Watch == "未看完",
            "rejected watch edits cannot reappear during a later autosave");
        check(Refused(() => store.EditMedia(item, m => { m.Bookmarks.Add(33); m.Favorite = true; m.Category = "Film"; }))
            && item.Bookmarks.SequenceEqual([12d]) && !item.Favorite && item.Category == "未分类",
            "a rejected favorite, category and bookmark edit leaves the shared media object untouched");
        command.CommandText = "DROP TRIGGER fail"; command.ExecuteNonQuery();
        store.Save();
        using var reader = new Store(dir);
        check(reader.State.Video is { Index: 1, Position: 45 } && reader.FindById(item.Id) is
            { Watch: "未看完", Position: 45, WatchedSeconds: 31, WatchManual: false }, "failed reset does not leak into the next checkpoint");

        var list = new MediaList { Name = "Night", Video = true, Items = [item.Id, item.Id] };
        store.State.Lists.Add(list); store.SaveState();
        command.CommandText = "CREATE TRIGGER fail BEFORE UPDATE ON state BEGIN SELECT RAISE(ABORT,'simulated'); END";
        command.ExecuteNonQuery();
        check(Refused(() => store.EditList(list, l => { l.Name = "Lost"; l.Items.RemoveAt(0); }))
            && list.Name == "Night" && list.Items.SequenceEqual([item.Id, item.Id]),
            "a failed list rename or removal keeps the order and all duplicate occurrences");
        check(Refused(() => store.RemoveList(list))
            && store.State.Lists.Single() == list, "an unsuccessful list deletion is undone");
        check(Refused(() => store.AddList(new MediaList { Name = "New" }))
            && store.State.Lists.Single() == list, "an unsuccessful list creation is undone");
        command.CommandText = "DROP TRIGGER fail"; command.ExecuteNonQuery();
        store.Save();
        using var reopen = new Store(dir);
        check(reopen.State.Lists.Single() is { Name: "Night", Items.Count: 2 }, "a later save never replays failed list changes");
    }

    static void RowCollisions(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "row-collisions");
        using var store = new Store(dir);
        string shared = Path.Combine(dir, "shared.flac");
        var songs = Enumerable.Range(1, 4).Select(i => new Media { Path = Path.Combine(dir, i + ".flac"), Track = (uint)i }).ToArray();
        store.Upsert(songs);
        foreach (var song in songs.Reverse()) { song.Path = shared; store.SaveMetadata(song); }
        bool stable = true;
        for (int i = 0; i < songs.Length; i++)
        {
            stable &= store.FindPlainRecord(shared) == songs[i];
            songs[i].Path = Path.Combine(dir, "new" + i + ".flac");
            store.SaveMetadata(songs[i]);
        }
        check(stable && store.FindPlainRecord(shared) == null && songs.All(m => store.FindPlainRecord(m.Path) == m),
            "legacy path collisions promote and shrink in stable row order without losing aliases");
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

    static void NullableLegacyFields(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "null-fields");
        var song = new Media { Path = Path.Combine(folder, "song.flac"), Favorite = true };
        using (var store = new Store(folder))
        {
            store.Upsert([song]);
            store.State.Volume = 17;
            store.State.Music.Queue = [song.Id];
            store.State.Lists.Add(new MediaList { Name = "Mix", Items = [song.Id] });
        }
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Pooling = false }.ToString()))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE media SET body=json_set(body,'$.Cue',null,'$.Artist',null,'$.ExternalSubtitles',json_array(null),'$.FutureField',null);"
                + "UPDATE state SET body=json_set(body,'$.Device',null,'$.Roots',json_array(null),'$.Shortcuts.invalid',null,'$.FutureSetting',null)";
            cmd.ExecuteNonQuery();
        }
        using var db = new Store(folder);
        check(db.FindById(song.Id) is { Favorite: true, Cue: "", Artist: "", ExternalSubtitles.Count: 0 } m
            && m.Extra?["FutureField"].ValueKind == JsonValueKind.Null && db.State.Extra?["FutureSetting"].ValueKind == JsonValueKind.Null
            && db.State.Volume == 17 && db.State.Device == "auto" && db.State.Roots.Count == 0 && !db.State.Shortcuts.ContainsKey("invalid")
            && db.State.Music.Queue.Single() == song.Id && db.State.Lists.Single().Items.Single() == song.Id,
            "null optional fields use their defaults without losing the surviving library, settings or extension data");
        db.Backup(Path.Combine(folder, "after-repair.db"));
    }

    static void FailedStartup(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "failed-startup"), path = Path.Combine(dir, "library.db");
        using (var fresh = new Store(dir)) fresh.State.Volume = 22;
        object? Sql(string query)
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = query;
            return cmd.ExecuteScalar();
        }
        bool Rejected()
        {
            try { using var unexpected = new Store(dir); return false; }
            catch (InvalidDataException) { return true; }
        }
        Sql("PRAGMA user_version=999");
        bool rejected = Rejected(), released;
        try { using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); released = true; }
        catch (IOException) { released = false; }
        Sql("PRAGMA user_version=2; UPDATE state SET body='null'");
        File.WriteAllText(Path.Combine(dir, "quarantine"), "blocked");
        bool blocked = Rejected();
        bool protectedState = blocked && (string?)Sql("SELECT body FROM state") == "null";
        foreach (var problem in new Exception[] { new UnauthorizedAccessException(), new InvalidDataException("更新版本"),
            new InvalidDataException("隔离记录", new IOException()), new SqliteException("busy", 5), new SqliteException("full", 13) })
        {
            var help = StartupFailureWindow.Explain(dir, problem).Steps;
            check(help.Contains(dir) && !help.Contains("移到别处"), "temporary, permission and version failures do not advise moving the database");
        }
        check(protectedState, "a failed quarantine cannot let shutdown overwrite the only original state");
        check(rejected && released, "rejecting a newer database releases the file immediately");
    }

    static void ResolveEntries(string root, Action<bool, string> check)
    {
        using var store = new Store(Path.Combine(root, "resolve"));
        string path = Path.Combine(root, "album.flac"), sheet = Path.Combine(root, "album.cue");
        var file = new Media { Path = path, Track = 9 };
        var first = new Media { Path = path, Cue = sheet, Track = 1 };
        var second = new Media { Path = path, Cue = sheet, Track = 2 };
        store.Upsert([file, first, second]);
        var request = second.Snapshot();
        store.RelinkFile(first, Path.Combine(root, "disc.flac"));
        var plain = new Media { Path = file.Path.ToUpperInvariant() };
        check(store.ResolveIds([second.Id, "absent", first.Id, second.Id]).SequenceEqual([second, null, first, second]),
            "batch lookup preserves absent positions and repeated queue IDs");
        check(store.ResolveMedia([plain, request, first, plain]).SequenceEqual([file, second, first, file]),
            "a CUE declaration opens the relocated track, independently of the whole-file track tag");
    }

    static void FileIdentity(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "identity"), media = Path.Combine(folder, "files");
        Directory.CreateDirectory(media);
        string before = Path.Combine(media, "first.flac"), after = Path.Combine(media, "second.flac");
        File.WriteAllText(before, "owned original AAAA");
        var original = Scanner.Read(before);
        original.Favorite = true; original.Position = 19;
        using (var store = new Store(folder))
        {
            store.Upsert([original]);
            store.State.Music.Queue = [original.Id]; store.SaveState();
        }
        File.Move(before, Path.Combine(folder, "outside.flac"));
        File.WriteAllText(after, "owned separate BBBB");
        File.SetLastWriteTimeUtc(after, original.ModifiedUtc);
        var other = Scanner.Read(after);
        using (var store = new Store(folder))
        {
            store.Upsert([other]);
            Scanner.Scan(store, media, new Progress<string>(), default).GetAwaiter().GetResult();
            check(original.Size == other.Size && original.ModifiedUtc == other.ModifiedUtc &&
                store.FindById(original.Id) is { Favorite: true, Position: 19 } kept && kept.Path == before &&
                store.FindPlainRecord(after) is { Favorite: false, Position: 0 } next && next.Id == other.Id &&
                store.State.Music.Queue.SequenceEqual([original.Id]),
                "unrelated files with identical size and time cannot inherit favorites, playback position or queue references");
            bool refused = false;
            try { store.Upsert([new Media { Id = original.Id, Path = Path.Combine(media, "third.flac") }]); }
            catch (InvalidDataException) { refused = true; }
            check(refused && store.Media.Count == 2, "inserting another path with the same media ID rolls back the batch");
        }
        using var reader = new Store(folder);
        check(reader.FindById(original.Id)?.Path == before && reader.FindById(other.Id)?.Path == after &&
            reader.State.Music.Queue.SequenceEqual([original.Id]), "distinct records and their queue ownership survive reopening");

        string back = Path.Combine(media, "renamed.flac");
        File.Move(Path.Combine(folder, "outside.flac"), back);
        Scanner.Scan(reader, media, new Progress<string>(), default).GetAwaiter().GetResult();
        check(reader.FindById(original.Id)?.Path == back && reader.FindById(other.Id)?.Path == after,
            "the actual rename is recognized even with another file at the same timestamp and size");

        string legacyPath = Path.Combine(media, "legacy.flac");
        File.WriteAllText(legacyPath, "older media with retained metadata");
        var legacy = Scanner.Read(legacyPath);
        legacy.SourceKey = null; legacy.Favorite = true; legacy.Title = "Previously indexed";
        reader.Upsert([legacy]);
        Scanner.Scan(reader, media, new Progress<string>(), default).GetAwaiter().GetResult();
        using var reopened = new Store(folder);
        check(reopened.FindById(legacy.Id) is { SourceKey: { } key, Title: "Previously indexed", Favorite: true } &&
            key != Guid.Empty && key == Scanner.SourceKey(legacyPath),
            "a 1.1.3 row gains a durable file identity without discarding cached media tags or user choices");
    }

    // Thousands of renames arrive on the UI thread after a folder is reorganised.
    internal static void MoveBatches(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "move-batch");
        Directory.CreateDirectory(folder);
        using var store = new Store(Path.Combine(folder, "store"));
        var when = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        string At(string name) => Path.Combine(folder, name);
        var songs = Enumerable.Range(0, 2000).Select(i => new Media { Path = At($"old {i}.mp3"), Title = $"old {i}", Size = i + 1, ModifiedUtc = when, Favorite = true }).ToArray();
        store.Upsert(songs);
        Store.VerifiedMove Move(string before, string after, long size) => new(At(before), At(after), size, when, Guid.Empty);
        var moves = songs.Select((s, i) => Move($"old {i}.mp3", $"new {i}.mp3", i + 1)).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew(); double longest = 0; int count = 0;
        foreach (var part in moves.Chunk(Store.MoveBatch))
        {
            double begin = watch.Elapsed.TotalMilliseconds;
            count += store.ApplyMoves(part, default).Count;
            longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds - begin);
        }
        check(count == 2000 && songs.Select((s, i) => (s, i)).All(p => p.s.Path == At($"new {p.i}.mp3") && p.s.Title == $"new {p.i}" && p.s.Favorite && store.FindPlainRecord(p.s.Path) == p.s),
            $"2000 renamed songs keep their records ({watch.ElapsedMilliseconds} ms in total, longest step {longest:0} ms)");
        // b makes room for a, inside one batch.
        var a = songs[0]; var b = songs[1];
        store.ApplyMoves([Move("new 1.mp3", "c.mp3", 2), Move("new 0.mp3", "new 1.mp3", 1)], default);
        check(a.Path == At("new 1.mp3") && b.Path == At("c.mp3") && store.Media.Count == 2000, "a chain of renames in one batch keeps both records");
        store.Dispose();
        using var reopened = new Store(Path.Combine(folder, "store"));
        check(reopened.FindById(a.Id)?.Path == At("new 1.mp3") && reopened.FindById(b.Id)?.Path == At("c.mp3") && reopened.FindById(songs[1999].Id)?.Path == At("new 1999.mp3"),
            "batched renames survive a restart");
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

        var credit = new MusicOrigin("Wikimedia Commons", "https://commons.wikimedia.org/wiki/File:a.ogg", "CC0", "Wikimedia:1", "", "Song", "Author", "", "");
        Media Song(string name, long size, MusicOrigin? origin) => new() { Path = Path.Combine(folder, name), Size = size, ModifiedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), MusicOrigin = origin };
        Media[] pairs = [Song("c1.flac", 10, null), Song("c2.flac", 10, credit), Song("c3.flac", 10, credit), Song("c4.flac", 99, null), Song("c5.flac", 10, credit), Song("c6.flac", 10, null)];
        store.Upsert(pairs);
        for (int i = 0; i < pairs.Length; i += 2) store.RelinkFile(pairs[i], pairs[i + 1].Path);
        check(pairs[0].MusicOrigin == credit && pairs[2].MusicOrigin == null && pairs[4].MusicOrigin == credit,
            "merging records keeps a download credit with its own file and never puts it on another one");

        // The track number on an ordinary file is a mutable tag, not a CUE boundary.
        var prior = new Media { Path = Path.Combine(folder, "prior.flac"), Track = 1, Favorite = true };
        var now = new Media { Path = Path.Combine(folder, "retagged.flac"), Track = 9 };
        store.Upsert([prior, now]);
        store.RelinkFile(prior, now.Path);
        check(store.FindById(now.Id) == null && prior.Track == 9 && prior.Favorite && store.FindPlainRecord(now.Path) == prior,
            "relocation matches an ordinary file by path when its track tag changed");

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
        store.State.Music.Queue = [early.Id, song.Id, early.Id]; store.State.Music.Index = 2;
        store.State.Music.History = [1, 0]; store.State.Music.Position = 7;
        store.State.Lists.Add(new MediaList { Name = "Also", Items = [early.Id, early.Id] });
        store.SaveState();
        Scanner.Scan(store, media, new Progress<string>(), default).GetAwaiter().GetResult();
        check(store.FindById(early.Id) == null && store.FindById(song.Id) is { Favorite: true } kept && kept.Path == after
            && store.State.Music.Queue.SequenceEqual([song.Id, song.Id, song.Id]) && store.State.Lists.Single(l => l.Name == "Moved").Items.Single() == song.Id
            && store.Media.Count(m => m.Path.Equals(after, StringComparison.OrdinalIgnoreCase)) == 1,
            "D1: a scan merges a moved song's duplicate record into the record holding its favorite and playlist entry");
        // A second reader sees exactly what would survive a power loss before the next UI save.
        using (var reader = new Store(store.DirectoryPath))
            check(reader.FindById(early.Id) == null && reader.State.Music.Queue.SequenceEqual([song.Id, song.Id, song.Id])
                && reader.State.Music is { Index: 2, Position: 7 } && reader.State.Music.History.SequenceEqual([1, 0])
                && reader.State.Lists.Single(l => l.Name == "Also").Items.SequenceEqual([song.Id, song.Id]),
                "D1: removing a duplicate commits every playlist and queue occurrence in the same transaction");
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

        store.State.CheckUpdates = true; store.State.MusicDownloadFolder = root;
        string backup = store.ResetLibrary();
        check(store.State.CheckUpdates && store.State.MusicDownloadFolder == root, "clearing the library keeps the update choice and the download folder");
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
