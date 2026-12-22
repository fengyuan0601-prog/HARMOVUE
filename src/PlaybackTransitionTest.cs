// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

static class PlaybackTransitionTest
{
    public static void Run(string data, string sample)
    {
        string fixture = Path.Combine(data, "fixture"); Directory.CreateDirectory(fixture);
        string a = Path.Combine(fixture, "first.mp4"), b = Path.Combine(fixture, "second.mp4"); File.Copy(sample, a, true); File.Copy(sample, b, true);
        var results = new List<string>();
        using var store = new Store(Path.Combine(data, "database"));
        var first = Scanner.Read(a); first.Duration = 2; first.End = 2;
        var second = Scanner.Read(b); second.Duration = 2; second.End = 2;
        store.Upsert([first, second]);
        using var player = new Playback(store, 0, true);
        void Check(bool ok, string text)
        {
            results.Add((ok ? "PASS " : "FAIL ") + text);
            if (!ok) results.Add($"native path={player.Engine.Get("path")} time={player.Engine.Get("time-pos")} pause={player.Engine.Get("pause")} idle={player.Engine.Get("idle-active")} eof={player.Engine.Get("eof-reached")} playlist={player.Engine.Get("playlist")} error={player.Error}");
            File.WriteAllLines(Path.Combine(data, "playback-transitions.txt"), results);
            if (!ok) throw new Exception(text);
        }
        bool Until(Func<bool> condition, double timeout = 5)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(timeout);
            while (DateTime.UtcNow < end) { player.Tick(); if (condition()) return true; Thread.Sleep(20); }
            return false;
        }
        Check(player.Paused && player.Current == null, "new playback service stays silent with no active item");
        string scanned = Path.Combine(fixture, "scan-real"); Directory.CreateDirectory(scanned);
        File.Copy(sample, Path.Combine(scanned, "real.mp4"), true);
        File.WriteAllText(Path.Combine(scanned, "fake.mp4"), "generated invalid media");
        Scanner.Scan(store, scanned, new Progress<string>(), default).GetAwaiter().GetResult();
        Check(store.Media.Count(m => m.Path.StartsWith(scanned, StringComparison.OrdinalIgnoreCase)) == 1
            && store.Media.Any(m => m.Path == Path.Combine(scanned, "real.mp4") && m.Duration > 1), "scan adds a real file with probed duration and skips an unopenable one");
        player.Play([first, second, first], first);
        Check(Until(() => player.Engine.Number("time-pos") > .08), "seek transition fixture is playing");
        if (!player.Paused) player.Toggle();
        player.SelectQueueIndex(1);
        player.Seek(.35);
        player.Seek(1.2);
        Check(Until(() => player.Paused && player.Session.Index == 1 && Math.Abs(player.Position - 1.2) < .15),
            "an immediate seek during queue selection lands on the new paused occurrence, last seek wins");
        player.SelectQueueIndex(1);
        player.Seek(.55);
        Check(Until(() => !player.Opening && player.Paused && Math.Abs(player.Position - .55) < .15),
            "selecting the active queue row cannot leave the player waiting for a redundant load event");
        // FILE_LOADED has been handled but the output is not ready yet.
        bool reselected = false;
        void Reselect() { if (!reselected && player.Session.Index == 0 && player.Opening && player.AwaitingOutput) { reselected = true; player.SelectQueueIndex(0); } }
        player.Changed += Reselect;
        player.SelectQueueIndex(0);
        Check(Until(() => reselected && !player.Opening), "selecting a row again between file load and first output cannot leave it opening forever");
        player.Changed -= Reselect;
        player.SelectQueueIndex(1);
        Check(Until(() => player.Session.Index == 1 && !player.Opening), "the next row opens after a repeated selection");
        player.SelectQueueIndex(0);
        player.Seek(1.4);
        player.SelectQueueIndex(2);
        Check(Until(() => player.Session.Index == 2 && player.Paused && player.Engine.Get("path") == first.Path && player.Position < .4),
            "a superseded seek cannot follow a duplicate media id to another occurrence");
        player.Clear();
        VerifyFrames(first);
        void VerifyFrames(Media item)
        {
            string cache = Path.Combine(data, "frames", "cache");
            Task Request() => Enrichment.Thumbnail(item, cache, CancellationToken.None);
            string[] Images() => Directory.GetFiles(cache, "*.jpg");
            Task.WhenAll(Request(), Request()).GetAwaiter().GetResult();
            string original = Images().Single();
            Check(new FileInfo(original).Length > 100, "concurrent requests publish exactly one decoded frame");
            File.SetLastWriteTimeUtc(item.Path, File.GetLastWriteTimeUtc(item.Path).AddMinutes(-2));
            Request().GetAwaiter().GetResult();
            string? updated = Images().FirstOrDefault(image => image != original);
            Check(updated != null, "a replaced file at the same path does not reuse the old frame");
            File.WriteAllText(updated!, "broken");
            Request().GetAwaiter().GetResult();
            using var frame = Image.FromFile(updated!);
            Check(frame.Width is > 0 and <= 640 && frame.Height is > 0 and <= 640,
                "a corrupt frame cache is rebuilt within the size bound");
        }
        int cleared = 0; player.Changed += () => { if (player.Current == null) cleared++; };
        store.State.Volume = 12; store.State.SubtitleLanguages = "eng"; store.State.AudioLanguages = "eng"; store.State.SubtitleSize = 44; store.State.SubtitlePosition = 85;
        string settingsBackup = Path.Combine(data, "settings-backup.db"); store.Backup(settingsBackup);
        store.State.Volume = 55; player.ApplySettings();
        Check(player.Engine.Number("volume") == 55, "changed settings actually applied to native service");
        player.Clear(); store.Restore(settingsBackup); player.ApplySettings();
        Check(cleared == 1 && player.Current == null && player.StopAt == null && !player.StopAtEnd, "clearing playback notifies UI and clears transient timer state");
        first = store.Media.Single(m => m.Path == a); second = store.Media.Single(m => m.Path == b);
        Check(player.Engine.Number("volume") == 12 && player.Engine.Get("slang") == "eng" && player.Engine.Get("alang") == "eng" && player.Engine.Number("sub-font-size") == 44 && player.Engine.Number("sub-pos") == 85 && player.Paused, "restored volume/languages/subtitle appearance applied to existing service without starting output");
        player.PlayAtPrepared([first, null, second, first], 3, false, "");
        Check(player.Current?.Id == first.Id && player.Session.Index == 2 && player.Session.Queue.SequenceEqual(new[] { first.Id, second.Id, first.Id }), "background-prepared queue preserves order and selected duplicate occurrence");
        second.Position = 12; player.Play([second], second, true);
        Check(Until(() => player.Engine.Get("path") == second.Path && player.Engine.Number("time-pos") > .1) && player.Error == "", "out-of-range saved position restarts instead of opening past EOF");
        second.Position = 0;
        player.Play([first], first); Check(Until(() => player.Engine.Get("path") == first.Path && player.Engine.Number("time-pos") > .1), "different video actually loaded before near-EOF resume");
        second.Position = 1.8; player.Play([second], second, true);
        Check(Until(() => player.Engine.Get("path") == second.Path && player.Engine.Number("time-pos") > .1 && player.Engine.Number("time-pos") < 1.4) && player.Error == "", "near-EOF checkpoint replays from the beginning");
        second.Position = 0;
        player.Play([first, second], first); Check(Until(() => player.Engine.Number("time-pos") > .15), "first video actually decoded");
        store.State.AutoNext = false; player.ApplyEndPolicy();
        Check(Until(() => player.Engine.Get("eof-reached") == "yes" && player.Current?.Id == first.Id && player.Paused), "disabling auto-next during playback holds current video at real EOF");
        player.StopAtEnd = false; player.StopAt = DateTime.Now.AddMinutes(30);
        Check(player.Engine.Get("keep-open") == "always", "minute timer does not override video auto-next-off policy");
        store.State.AutoNext = true; player.StopAt = null; player.ApplyEndPolicy();
        player.Play([first, second], first);
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1), "auto-next enabled advances to actual second file");
        first.Position = 1; player.Play([first, second], first, true);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") >= .9), "resume starts the selected file at its saved position");
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1), "resumed file still advances to the next file");
        player.Next(true);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Get("path") == first.Path && player.Engine.Number("time-pos") > .05)
            && player.Engine.Number("time-pos") < .8, "previous after a resumed file replays it from its own start, not the old resume point");
        first.Position = 0;
        player.Play([first, second], first); player.StopAtEnd = true;
        Check(Until(() => player.Engine.Get("eof-reached") == "yes" && player.Current?.Id == first.Id && player.Paused), "enabling end-of-item timer during playback stops before next file");
        player.StopAtEnd = false;
        for (int i = 0; i < 12; i++) player.Play([first, second], i % 2 == 0 ? first : second);
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Get("path") == second.Path && player.Engine.Number("time-pos") > .1) && player.Error == "", "rapid repeated opens settle on requested final file without stale error");
        string broken = Path.Combine(fixture, "broken.mp4"); File.WriteAllText(broken, "generated invalid media");
        var bad = new Media { Path = broken, Title = "Generated broken sample", Kind = "video" }; store.Upsert([bad]);
        player.Play([bad], bad); Check(Until(() => player.Error.Length > 0), "invalid file produces explicit native playback failure");
        player.Play([first], first);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1) && player.Error == "", "valid playback recovers after decoder failure");
        player.Seek(.5); Check(Until(() => player.Engine.Number("time-pos") >= .5), "exact seek still works after rapid opens and decoder recovery");
        int lateFailures = 0; player.Failed += _ => lateFailures++;
        player.Play([bad], bad); Thread.Sleep(100); // Let native failure queue without delivering events yet.
        player.Play([first], first);
        File.WriteAllText(Path.Combine(data, "native-playlist.json"), player.Engine.Get("playlist"));
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1) && player.Error == "" && lateFailures == 0, "queued error from superseded bad file cannot overwrite newer valid playback or notify failure");
        int queueFailures = 0; player.Failed += _ => queueFailures++;
        player.Play([bad, first], bad);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1) && player.Error == "" && queueFailures == 1, "actual bad item in current queue reports once, then next valid item recovers without stale error state");
        player.Clear();
        var missingCue = new Media { Path = first.Path, Cue = Path.Combine(fixture, "missing.cue"), Track = 2, CueTrackMissing = true, Kind = "video", Title = "Invalid virtual track", Start = 0, End = 2, Duration = 2 };
        store.Upsert([missingCue]);
        store.State.Active = "video"; store.State.AutoNext = true; store.State.Video.Queue = [first.Id, missingCue.Id, second.Id]; store.State.Video.Index = 0;
        bool playedMissingCue = false; int staleCueFailures = queueFailures;
        player.Resume("video");
        Check(Until(() => { if (player.Current?.Id == missingCue.Id) playedMissingCue = true; return player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1; })
            && !playedMissingCue && queueFailures == staleCueFailures && store.State.Video.Queue.SequenceEqual(new[] { first.Id, missingCue.Id, second.Id }),
            "restored queue silently skips a removed CUE occurrence while retaining its saved position");

        // These generated files are in the isolated fixture directory. The
        // audio path still exists in both cases, reproducing the old misplay.
        string sidecar = Path.Combine(fixture, "vanishing.cue");
        File.WriteAllText(sidecar, "FILE \"first.mp4\" BINARY\n TRACK 01 AUDIO\n INDEX 01 00:00:00\n TRACK 02 AUDIO\n INDEX 01 00:02:00\n");
        var unmarked = new Media { Path = first.Path, Cue = sidecar, Track = 1, Kind = "video", Title = "Disappearing CUE", Start = 0, End = 2, Duration = 2 };
        store.Upsert([unmarked]);
        int nativeLoads = 0;
        player.Engine.EventReceived += (id, _) => { if (id == 8) nativeLoads++; };
        player.PlayAt([first, unmarked, second], 0);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1), "local file starts while its later CUE is still present");
        File.Move(sidecar, sidecar + ".moved");
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1)
            && nativeLoads == 2 && !unmarked.CueTrackMissing && queueFailures == staleCueFailures && player.Session.Index == 2,
            "CUE disappearing after queueing never loads its old audio and auto-next keeps order");
        player.Clear();
        store.State.Video.Index = 0;
        first.Position = 0;
        nativeLoads = 0;
        player.Resume("video");
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1)
            && nativeLoads == 2 && player.Session.Queue.SequenceEqual(new[] { first.Id, unmarked.Id, second.Id }),
            "saved queue skips a physically missing CUE with no database flag");
        File.Move(sidecar + ".moved", sidecar);
        player.Next(true);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1), "previous still returns to the actual last played occurrence");
        player.Next();
        Check(Until(() => player.Current?.Id == unmarked.Id && player.Engine.Number("time-pos") > .1)
            && player.Engine.Get("stream-open-filename") == unmarked.Path && player.Session.Index == 1,
            "restored CUE is available in the same native playlist without changing queue indices");

        player.PlayAt([first, second], 0);
        Check(SpinWait.SpinUntil(() => player.Engine.Get("path") == first.Path && player.Engine.Number("time-pos") > .1, 5000),
            "first file is playing before delaying delivery of events");
        Check(SpinWait.SpinUntil(() => player.Engine.Get("idle-active") == "yes", 6000),
            "native playback finishes both files before delivering their events");
        player.Tick();
        Check(player.Current?.Id == second.Id && player.Session.Index == 1 && player.Session.History.SequenceEqual(new[] { 0 }),
            "delayed FILE_LOADED events retain the last actual occurrence and history at idle");
        var otherBad = new Media { Path = Path.Combine(fixture, "broken-second.mp4"), Kind = "video" };
        File.WriteAllText(otherBad.Path, "generated invalid media");
        store.Upsert([otherBad]);
        store.State.Repeat = "all";
        int beforeOffline = queueFailures;
        player.Play([bad, otherBad], bad);
        Check(Until(() => player.Error.StartsWith("队列中的文件", StringComparison.Ordinal) && player.Engine.Get("idle-active") == "yes")
            && player.Paused && queueFailures == beforeOffline + 1, "repeat-all stops and reports exactly once when every native open fails");
        var offline = System.Diagnostics.Stopwatch.StartNew();
        while (offline.ElapsedMilliseconds < 400) { player.Tick(); Thread.Sleep(20); }
        Check(queueFailures == beforeOffline + 1 && player.Engine.Get("idle-active") == "yes", "offline repeat-all stays idle without issuing another failure");
        File.Copy(a, broken, overwrite: true);
        player.Toggle();
        Check(Until(() => player.Engine.Get("path") == broken && player.Engine.Number("time-pos") > .1) && player.Error.Length == 0,
            "explicit play after restoring the media retries and really decodes it");
        int storageWarnings = 0;
        player.Failed += message => { if (message.StartsWith("存储空间不足", StringComparison.Ordinal)) storageWarnings++; };
        // Constrain the actual writer connection. SQLite raises SQLITE_FULL
        // without filling the user's drive or altering their database.
        var field = typeof(Store).GetField("db", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var connection = (Microsoft.Data.Sqlite.SqliteConnection)field.GetValue(store)!;
        using var quota = connection.CreateCommand();
        quota.CommandText = "PRAGMA page_count";
        var currentPages = Convert.ToInt32(quota.ExecuteScalar());
        quota.CommandText = $"PRAGMA max_page_count={currentPages}";
        quota.ExecuteScalar();
        string previousTitle = bad.Title;
        bad.Title = new string('x', 1024 * 1024);
        player.SavePosition();
        player.SavePosition();
        Check(storageWarnings == 1 && player.Current?.Id == bad.Id && !player.Paused,
            "SQLite full leaves playback running and reports unsaved progress once");
        quota.CommandText = "PRAGMA max_page_count=1073741823";
        quota.ExecuteScalar();
        player.SavePosition();
        quota.CommandText = "SELECT length(json_extract(body, '$.Title')) FROM media WHERE id=$id";
        quota.Parameters.AddWithValue("$id", bad.Id);
        Check(Convert.ToInt32(quota.ExecuteScalar()) == bad.Title.Length,
            "playback checkpoint automatically retries after SQLite can allocate pages");
        bad.Title = previousTitle;
        player.SavePosition();
        RunQueueAndSafetyChecks(data, fixture, store, player, first, second, missingCue, Check, Until);
        string blockedLogDirectory = Path.Combine(fixture, "no-log-directory");
        File.WriteAllText(blockedLogDirectory, "isolated fixture");
        Diagnostics.Log(blockedLogDirectory, new IOException("test diagnostics unavailable"));
        Check(File.ReadAllText(blockedLogDirectory) == "isolated fixture", "failed diagnostic writes do not interfere with the original operation");
        results.Add("Actual production service/libmpv file decode and EOF events with null output. Not GUI, physical sound, subtitle sync or device recovery proof.");
        File.WriteAllLines(Path.Combine(data, "playback-transitions.txt"), results);
    }

    static void WriteWav(string path, double seconds)
    {
        int frames = (int)(44100 * seconds);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8); writer.Write(36 + frames * 4); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)2); writer.Write(44100); writer.Write(44100 * 4);
        writer.Write((short)4); writer.Write((short)16); writer.Write("data"u8); writer.Write(frames * 4);
        for (int i = 0; i < frames; i++)
        {
            short s = (short)(Math.Sin(2 * Math.PI * 440 * i / 44100) * 3000);
            writer.Write(s); writer.Write(s);
        }
    }

    // Regression checks for the 1.1.2 audit fixes (N2, N3, N4, S1, S3).
    // Everything is generated inside the isolated fixture directory.
    static void RunQueueAndSafetyChecks(string data, string fixture, Store store, Playback player, Media first, Media second, Media missingCue,
        Action<bool, string> Check, Func<Func<bool>, double, bool> UntilCore)
    {
        bool Until(Func<bool> condition, double timeout = 5) => UntilCore(condition, timeout);
        int failures = 0; player.Failed += _ => failures++;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

        // N3: queue actions while a saved queue exists but nothing is loaded.
        player.Clear();
        store.State.Repeat = "off"; store.State.AutoNext = true; store.State.Active = "video";
        store.State.Video.Queue = [first.Id, second.Id]; store.State.Video.Index = 0; store.State.Video.History = [];
        player.SelectQueueIndex(1);
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1) && player.Session.Index == 1,
            "selecting a saved queue row before playback starts the session at that row");
        player.Clear();
        store.State.Video.Queue = [first.Id, second.Id]; store.State.Video.Index = 1; store.State.Video.History = [0];
        player.Next(true);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1) && player.Session.History.Count == 0,
            "previous before playback starts the saved history entry and consumes it once");
        player.Clear();
        store.State.Video.Queue = [first.Id, second.Id]; store.State.Video.Index = 0; store.State.Video.History = [];
        player.Next();
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1) && player.Session.History.SequenceEqual(new[] { 0 }),
            "next before playback starts the following saved entry and remembers the saved one");
        player.Clear();
        store.State.Video.Queue = [missingCue.Id, first.Id]; store.State.Video.Index = 1; store.State.Video.History = [0];
        bool previousFailed = false;
        try { player.Next(true); } catch (FileNotFoundException) { previousFailed = true; }
        Check(previousFailed && player.Current == null && store.State.Video.History.SequenceEqual(new[] { 0 }),
            "a failed previous keeps its history entry for a later retry");
        player.Play([first, second], second);
        Check(Until(() => player.Current?.Id == second.Id && player.Engine.Number("time-pos") > .1), "last queue item is playing before next");
        int beforeEnd = failures; Exception? endError = null;
        try { player.Next(); } catch (Exception e) { endError = e; }
        Check(endError == null && player.Error == "" && failures == beforeEnd && player.Current?.Id == second.Id,
            "next on the last item with repeat off is a quiet no-op");

        // N4: the consecutive-failure breaker applies in every repeat mode.
        var broken = Enumerable.Range(0, 2).Select(i =>
        {
            var media = new Media { Path = Path.Combine(fixture, $"breaker-{i}.mp4"), Kind = "video", Title = "Generated broken " + i };
            File.WriteAllText(media.Path, "generated invalid media");
            return media;
        }).ToList();
        store.Upsert(broken);
        foreach (string mode in new[] { "off", "one" })
        {
            store.State.Repeat = mode;
            int before = failures;
            player.Play([broken[0], broken[1], broken[0]], broken[0]);
            Check(Until(() => player.Error.StartsWith("队列中的文件", StringComparison.Ordinal) && player.Engine.Get("idle-active") == "yes")
                && player.Paused && failures == before + 2, $"repeat {mode}: a fully failing queue reports the first failure, then stops once");
            var settle = System.Diagnostics.Stopwatch.StartNew();
            while (settle.ElapsedMilliseconds < 300) { player.Tick(); Thread.Sleep(20); }
            Check(failures == before + 2 && player.Engine.Get("idle-active") == "yes", $"repeat {mode}: stopped queue stays idle without more reports");
        }
        store.State.Repeat = "off";
        player.Play([first], first);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .1), "valid file plays before a simulated event overflow");
        var loading = typeof(Playback).GetField("loading", flags)!;
        loading.SetValue(player, true);
        typeof(Playback).GetMethod("OnEvent", flags)!.Invoke(player, [24, 0]);
        Check(!(bool)loading.GetValue(player)! && player.Current?.Id == first.Id && !player.Paused,
            "MPV_EVENT_QUEUE_OVERFLOW reconciles a stuck loading state against the live core");

        // N2: a CUE track's single loop repeats only its own segment.
        string cueDirectory = Path.Combine(fixture, "cue-loop"); Directory.CreateDirectory(cueDirectory);
        WriteWav(Path.Combine(cueDirectory, "loop.wav"), 4.5);
        string loopCue = Path.Combine(cueDirectory, "loop.cue");
        File.WriteAllText(loopCue, "FILE \"loop.wav\" WAVE\n TRACK 01 AUDIO\n INDEX 01 00:00:00\n TRACK 02 AUDIO\n INDEX 01 00:01:45\n TRACK 03 AUDIO\n INDEX 01 00:03:00\n");
        store.UpsertCue(loopCue, Scanner.Cue(loopCue));
        var loopTracks = store.Media.Where(m => m.Cue.Equals(Path.GetFullPath(loopCue), StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Track).ToList();
        Check(loopTracks.Count == 3 && loopTracks[1].End == 3, "generated three-track CUE indexed");
        store.State.Repeat = "one";
        foreach (int k in new[] { 1, 2 })
        {
            var track = loopTracks[k];
            double start = track.Start, end = track.End ?? 4.5;
            player.PlayAt(loopTracks, k);
            Check(Until(() => player.Current?.Id == track.Id && player.Engine.Number("time-pos") > start + .1), $"CUE track {k + 1} starts for single loop");
            double low = double.MaxValue, high = 0, last = -1; int wraps = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < (end - start) * 2 + 1)
            {
                player.Tick();
                if (double.TryParse(player.Engine.Get("time-pos"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double t))
                {
                    low = Math.Min(low, t); high = Math.Max(high, t);
                    if (last > end - .5 && t < start + .5) wraps++;
                    last = t;
                }
                Thread.Sleep(15);
            }
            // time-pos is the heard position (decoded pts minus the null AO buffer),
            // so it dips up to that buffer below A just after the seamless wrap.
            // The old bug restarted the lap at 0 s, far outside this margin.
            Check(wraps >= 1 && low >= start - .6 && high <= end + .1 && player.Current?.Id == track.Id && player.Session.Index == k && player.Error == "",
                $"CUE track {k + 1} single loop repeats only {start:0.###}-{end:0.###}s (observed {low:0.###}-{high:0.###}, wraps {wraps})");
        }
        store.State.Repeat = "off"; player.ApplyRepeatPolicy();
        Check(player.Engine.Get("ab-loop-a") == "no" && player.Engine.Get("ab-loop-b") == "no" && player.Engine.Get("loop-file") == "no",
            "turning repeat off removes the CUE segment loop");

        // N10: a CUE whose first track is a data track is not misreported as changed.
        string mixedCue = Path.Combine(cueDirectory, "mixed.cue");
        File.WriteAllText(mixedCue, "FILE \"loop.wav\" BINARY\n TRACK 01 MODE1/2352\n INDEX 01 00:00:00\nFILE \"loop.wav\" WAVE\n TRACK 02 AUDIO\n INDEX 01 00:00:00\n");
        store.UpsertCue(mixedCue, Scanner.Cue(mixedCue));
        var mixed = store.Media.Single(m => m.Cue.Equals(Path.GetFullPath(mixedCue), StringComparison.OrdinalIgnoreCase));
        int beforeMixed = failures;
        player.Play([mixed], mixed);
        Check(Until(() => player.Current?.Id == mixed.Id && player.Engine.Number("time-pos") > .2) && player.Error == "" && failures == beforeMixed
            && player.Engine.Get("stream-open-filename").Equals(mixed.Path, StringComparison.OrdinalIgnoreCase),
            "CUE with a leading non-AUDIO track passes the load guard and plays");

        // S1: per-file option strings never accept spliced options.
        string recordTarget = Path.Combine(fixture, "injected-record.mkv");
        first.SubCodepage = "utf8,stream-record=" + recordTarget;
        player.Play([first], first);
        Check(Until(() => player.Current?.Id == first.Id && player.Engine.Number("time-pos") > .3)
            && player.Engine.Get("stream-record") == "" && !File.Exists(recordTarget), "a crafted subtitle codepage cannot append loadfile options");
        first.SubCodepage = "auto";
        Check(Playback.FileOptionValue("a,b=c") == "%5%a,b=c" && Playback.FileOptionValue("中") == "%3%中"
            && Playback.SafeCodepage("utf8,x=y") == "auto" && Playback.SafeCodepage("enca:zh:utf8") == "enca:zh:utf8"
            && Playback.SafeCodepage("+cp1250") == "+cp1250" && Playback.SafeCodepage("") == "auto",
            "loadfile option values are length-quoted and codepages are charset-validated");

        // S3: a local file that sniffs as a playlist must not open network references.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start();
        try
        {
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            string trap = Path.Combine(fixture, "disguised.mp3");
            File.WriteAllText(trap, $"#EXTM3U\n#EXTINF:1,trap\nhttp://127.0.0.1:{port}/trap.mp3\n");
            var trapMedia = new Media { Path = trap, Kind = "music", Title = "Generated disguised playlist" };
            bool probed = Enrichment.Probe(trapMedia, CancellationToken.None).GetAwaiter().GetResult();
            var thumbClock = System.Diagnostics.Stopwatch.StartNew();
            Enrichment.Thumbnail(new Media { Id = "0123456789abcdef0123456789abcdef", Path = trap, Kind = "video" }, Path.Combine(store.DirectoryPath, "cache"), CancellationToken.None).GetAwaiter().GetResult();
            double firstThumbnail = thumbClock.Elapsed.TotalSeconds; thumbClock.Restart();
            Enrichment.Thumbnail(new Media { Id = "0123456789abcdef0123456789abcdef", Path = trap, Kind = "video" }, Path.Combine(store.DirectoryPath, "cache"), CancellationToken.None).GetAwaiter().GetResult();
            Check(Enrichment.ThumbnailFailed(trap) && firstThumbnail < 8 && thumbClock.Elapsed.TotalSeconds < .5,
                $"an undecodable video fails its thumbnail fast ({firstThumbnail:0.00}s) and is not retried until it changes");
            Check(!Enrichment.SafeCacheId(@"..\escape") && Enrichment.SafeCacheId("0123456789abcdef0123456789abcdef"), "only plain record IDs may name cache files");
            store.Upsert([trapMedia]);
            player.Play([trapMedia], trapMedia);
            Until(() => player.Error.Length > 0, 4);
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 500) { player.Tick(); Thread.Sleep(20); }
            Check(!probed && !listener.Pending() && !player.Engine.Get("playlist").Contains("127.0.0.1", StringComparison.Ordinal),
                "probe, thumbnail and player never follow network references sniffed from a local file");
        }
        finally { listener.Stop(); }
        player.Clear();
    }
}
