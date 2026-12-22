// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace LocalMedia;

// Deterministic tests never leave the machine. The live switch is intentionally
// separate: it uses public search terms and writes only into a new test folder.
internal static class OnlineMusicTest
{
    internal static void Run(string data, bool live, bool china = false)
    {
        Directory.CreateDirectory(data);
        string log = Path.Combine(data, china ? "online-cn.txt" : live ? "online-live.txt" : "online-music-test.txt");
        string isolated = Path.Combine(data, "online-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(isolated);
        void Write(string line) => File.AppendAllText(log, line + Environment.NewLine);
        void Check(bool ok, string label)
        {
            Write((ok ? "PASS " : "FAIL ") + label);
            if (!ok) Environment.ExitCode = 1;
        }
        try
        {
            Check(Program.IsolationViolation(["--test-online-live"], null) != null, "Developer switch requires isolation");
            foreach (string ip in new[] { "127.0.0.1", "::1", "10.0.0.8", "192.168.1.1", "169.254.1.1", "172.31.0.5", "fc00::17", "::ffff:127.0.0.1" })
                Check(!MusicHttp.PublicAddress(IPAddress.Parse(ip)), "Reject non-public " + ip);
            foreach (string url in new[] { "http://upload.wikimedia.org/a", "https://upload.wikimedia.org.invalid/a", "https://evil@upload.wikimedia.org/a",
                "https://127.0.0.1/a", "file:///track", "https://upload.wikimedia.org:88/a", "https://music.163.com/api/" })
                Check(!MusicHttp.Allowed(new Uri(url), MusicSource.Wikimedia, true), "Reject unrelated destination " + url);
            Check(MusicHttp.Allowed(new("https://upload.wikimedia.org/a"), MusicSource.Wikimedia, true), "Expected host accepted");
            Check(!Mpv.IsLocalFile("hvmusic://1") && !Mpv.IsLocalFile("https://example.org/"), "Queue cannot import URI as a file");
            Check(MusicAudio.Detect("<html>invalid mp3</html>"u8) == "", "HTML rejected");
            Check(MusicAudio.Detect("#EXTM3U\nhttps://invalid/"u8) == "", "Playlist rejected");
            Check(MusicAudio.Detect("fLaC00000000"u8) == ".flac", "FLAC detected");
            Check(MusicAudio.Detect("RIFF0000WAVE"u8) == ".wav", "WAVE detected");
            Check(!MusicDownload.Complete(200, 10) && !MusicDownload.Complete(0, 11), "Short substitute rejected");
            Check(MusicDownload.Complete(122, 122.48) && !MusicDownload.Complete(122, 134), "Duration tolerance");
            Check(MusicDockDownload.FileStem(@"..\..\..\CON:/song*?. ").IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "No path traversal");
            Check(MusicDockDownload.FileStem("Aux").StartsWith('_') && MusicDockDownload.FileStem("..") != "", "Reserved and empty stems");
            Check(MusicDockDownload.FileStem("ＣＯＮ.mp3") == "_CON.mp3"
                && MusicDockDownload.FileStem(" 二胡🎵 / 曲　名. ") == "二胡 曲 名"
                && MusicDockDownload.FileStem(new string('曲', 80)).Length == 60
                && MusicDockDownload.TrackStem(new string('名', 80), "曲") == "曲", "MusicDock portable file names and byte limit");
            Check(MusicDockDownload.LooksLikeError("  <html>"u8) && MusicDockDownload.LooksLikeError("\uFEFF\n {\"error\":1}"u8)
                && !MusicDockDownload.LooksLikeError("fLaC"u8), "MusicDock error payload check");
            Check(MusicDockDownload.IsPreview(220, 30, 65536) && !MusicDockDownload.IsPreview(220, 220, 1000000), "MusicDock preview check");
            var speed = new MusicDockDownload.Rate();
            Check(speed.Update(100, 100) == 0 && speed.Update(600, 600) == 1000 && speed.Update(3300, 3300) == 0
                && speed.Update(3800, 4300) == 2000, "MusicDock speed excludes stalled intervals");
            string a = Path.Combine(isolated, "song.mp3"), b = Path.Combine(isolated, "new.part");
            File.WriteAllText(a, "original");
            File.WriteAllText(b, "new");
            string moved = MusicDownload.Publish(b, isolated, "song", ".mp3");
            Check(File.ReadAllText(a) == "original" && File.ReadAllText(moved) == "new" && !File.Exists(b), "No overwrite on collision");
            var parsed = OnlineMusic.Audius("""
                {"data":[
                  {"id":"A","title":"a","permalink":"/test/a","is_streamable":true,"is_stream_gated":false,"is_downloadable":true},
                  {"id":"B","title":"b","permalink":"/test/b","is_streamable":true,"is_stream_gated":true},
                  {"id":"C","title":"c","permalink":"/test/c","is_streamable":true},
                  {"id":"D","title":"d","permalink":"/test/d","is_streamable":true,"is_stream_gated":false,"is_delete":true}
                ]}
                """).ToList();
            Check(parsed.Count == 1 && parsed[0].Id == "A" && !parsed[0].Download, "Streaming flags alone never grant a download");
            try { OnlineMusic.Resolve(parsed[0] with { Download = true }, true); Check(false, "Audius download rejected"); }
            catch (InvalidDataException) { Check(true, "Audius download rejected"); }
            const string cc = "https://creativecommons.org/licenses/by-sa/4.0/";
            Check(OnlineMusic.ReadLicense(cc) == "CC BY-SA 4.0" &&
                OnlineMusic.ReadLicense("https://creativecommons.org/publicdomain/zero/1.0/") == "CC0", "Recognized license");
            Check(new[] { "", "CC", cc + "fake", cc.Replace(".org/", ".org.invalid/"), cc + "?x=y", cc.Replace("4.0", "9.0"),
                cc.Replace("by-sa", "unconfirmed") }.All(u => OnlineMusic.ReadLicense(u) == ""), "Unknown and misleading license URLs rejected");
            const string file = """
                {"query":{"pages":[{"pageid":1,"title":"File:song.ogg","imageinfo":[{
                    "url":"https://upload.wikimedia.org/wikipedia/commons/a/a1/song.ogg",
                    "size":32768,"sha1":"00112233445566778899aabbccddeeff00112233",
                    "extmetadata":{"LicenseUrl":{"value":"https://creativecommons.org/licenses/by-sa/4.0/"},
                     "Artist":{"value":"Author"},"Restrictions":{"value":""}}}]}]}}
                """;
            static List<OnlineTrack> Tracks(string value)
            {
                using var doc = JsonDocument.Parse(value);
                return OnlineMusic.CommonsTracks(doc.RootElement);
            }
            Check(Tracks(file).Single().LicenseUrl == cc && Tracks(file.Replace("Author", "")).Count == 0
                && Tracks(file.Replace("sha1", "absent")).Count == 0 && Tracks(file.Replace(cc, "")).Count == 0
                && Tracks(file.Replace("\"value\":\"\"", "\"value\":\"restricted\"")).Count == 0, "Credit, license, restrictions and checksum");
            var credit = Tracks(file).Single().Origin;
            Check(credit.Valid() && !(credit with { Page = "https://example.org/" }).Valid()
                && !(credit with { Key = "Audius:1" }).Valid() && !(credit with { License = "CC0" }).Valid()
                && credit.Attribution().Contains("Author") && credit.Attribution().Contains(cc), "Validate original credit and links");
            using (var localStore = new Store(Path.Combine(isolated, "original")))
            using (var restored = new Store(Path.Combine(isolated, "restored")))
            {
                string backup = Path.Combine(isolated, "before.db");
                localStore.Backup(backup);
                restored.Restore(backup);
                Check(restored.State.MusicDownloadFolder == "", "Default backup and restore before selecting a destination");
                var entry = new Media { Title = "song", Path = moved, MusicOrigin = credit };
                localStore.State.MusicDownloadFolder = isolated;
                localStore.Upsert([entry]);
                var scan = entry.Snapshot();
                scan.MusicOrigin = null;
                localStore.Upsert([scan]);
                Check(localStore.FindById(entry.Id)?.MusicOrigin == credit, "Unchanged rescan preserves source");
                scan.Size += 10;
                localStore.Upsert([scan]);
                Check(localStore.FindById(entry.Id)?.MusicOrigin == null, "Replacement cannot inherit license");
                var saved = scan.Snapshot();
                saved.MusicOrigin = credit;
                localStore.Upsert([saved]);
                Check(localStore.FindById(entry.Id)?.MusicOrigin == credit, "Download registration can follow a directory watcher");
                string after = Path.Combine(isolated, "after.db");
                localStore.Backup(after);
                restored.Restore(after);
                Check(restored.FindById(entry.Id)?.MusicOrigin == credit && restored.State.MusicDownloadFolder == "",
                    "Preserve license on restore and require a fresh destination");
            }
            Check(!MusicAudio.FormatMatches("FLAC", ".mp3") && MusicAudio.FormatMatches("OGG", ".opus"), "Reject false lossless label");
            Check(!MusicDownload.LocalFolder(@"\\server\share") && !MusicDownload.LocalFolder(".."), "No network or relative target");
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            try { MusicDownload.SaveAsync(parsed[0], isolated, null, stopped.Token).GetAwaiter().GetResult(); Check(false, "Cancellation before IO"); }
            catch (OperationCanceledException) { Check(!Directory.EnumerateFiles(isolated, "*.part").Any(), "Cancellation has no partial files"); }
            Check(OnlineMusic.Message(new HttpRequestException("", null, HttpStatusCode.BadGateway)).Contains("服务器")
                && OnlineMusic.Message(new HttpRequestException("")).Contains("网络"), "A failing provider is not reported as a local network problem");
            // A source-only build has no playback core. With one, this must run.
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"))) StreamInterruptionTest.Run(isolated, Check);
            else Write("SKIP Interrupted streams need libmpv-2.dll beside the application");
            MusicCatalogTest.Run(Check);
            MusicDockSourceTest.Run(Check);
            if (live || china) Live(isolated, Write, Check, china);
        }
        catch (Exception error)
        {
            Write("FAIL " + error.GetType().Name + " " + OnlineMusic.Message(error) + " " + error.StackTrace);
            Environment.ExitCode = 1;
        }
    }

    sealed class CancelTransfer(CancellationTokenSource stop) : IProgress<Transfer>
    {
        public void Report(Transfer value) { if (value.Bytes > 0) stop.Cancel(); }
    }

    static void Live(string root, Action<string> log, Action<bool, string> check, bool china)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var token = limit.Token;
        var watch = Stopwatch.StartNew();
        var cases = new (MusicSource Source, string Query)[]
        {
            (MusicSource.Wikimedia, "二胡"), (MusicSource.Audius, "Piano"), (MusicSource.CcMixter, "piano"),
            (MusicSource.Jamendo, "piano"), (MusicSource.FreeMusicArchive, "Blue Piano"), (MusicSource.Archive, "Bach"),
            (MusicSource.Incompetech, "piano"), (MusicSource.ScottBuckley, "piano")
        };
        (MusicSource Source, string Query)[] added =
        [
            (MusicSource.NetEase, "古琴"), (MusicSource.Kuwo, "高山流水"), (MusicSource.FiveSing, "古琴")
        ];
        cases = china ? added : [.. cases, .. added];
        var results = Task.WhenAll(cases.Select(s => OnlineMusic.SearchAsync(s.Source, s.Query, token))).GetAwaiter().GetResult();
        foreach (var result in results)
            check(result.Items.Any(t => t.Download && t.CanPlay), $"{result.Source} search {result.Items.Count} results, {result.Items.Count(t => t.Download)} downloads {result.Error}");
        var tracks = results[0].Items.Where(i => i.Download && i.Duration > 20).OrderByDescending(i => i.Title == "二泉映月")
            .ThenBy(i => i.Bytes).Take(2).ToList();
        if (!china && tracks.Count < 2) { check(false, "Need two Wikimedia tracks for queue transitions"); return; }
        using var store = new Store(Path.Combine(root, "profile"));
        using var player = new Playback(store, 0, true);
        player.Failed += text => log("Playback error " + text);
        void Until(Func<bool> ready, string label, int seconds = 28)
        {
            watch.Restart();
            while (watch.Elapsed.TotalSeconds < seconds && !token.IsCancellationRequested)
            {
                player.Tick();
                if (ready()) { check(true, $"{label} ({watch.ElapsedMilliseconds} ms)"); return; }
                Thread.Sleep(40);
            }
            check(false, $"{label} {player.Error} {player.Position} {player.Engine.Get("idle-active")}");
        }

        string folder = Path.Combine(root, "songs");
        Directory.CreateDirectory(folder);
        var savedTracks = new List<Media>();
        if (!china)
        {
            var first = tracks[0];
            var next = tracks[1];
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            try { MusicDownload.SaveAsync(first, folder, new CancelTransfer(stop), stop.Token).GetAwaiter().GetResult(); check(false, "Active transfer cancel"); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            { check(!Directory.EnumerateFiles(folder).Any(), "Active transfer cancel cleans partial"); }
            try
            {
                var damaged = first with { Digest = new string('0', first.Digest.Length) };
                MusicDownload.SaveAsync(damaged, folder, null, token).GetAwaiter().GetResult();
                check(false, "Checksum mismatch");
            }
            catch (InvalidDataException e)
            { check(e.Message.Contains("完整性") && !Directory.EnumerateFiles(folder).Any(), "Checksum mismatch cannot leave a file"); }
            var local = MusicDownload.SaveAsync(first, folder, null, token).GetAwaiter().GetResult();
            store.Upsert([local]);
            check(local.Duration > 0 && File.Exists(local.Path) && local.MusicOrigin?.Key == first.Key,
                $"Full download {local.Title} {local.Size} bytes {local.Duration:F2} seconds");
            store.Save();
            check(JsonSerializer.Deserialize<Media>(JsonSerializer.Serialize(local))?.MusicOrigin == first.Origin && first.Origin.Valid(), "Local license round trip");
            player.Play([local], local);
            Until(() => player.Position > .2, "Local download playable");
            player.PlayStreams([first, next], 0);
            Until(() => player.IsStreaming && player.Position > .2 && !player.Opening, first.Format + " streaming");
            check(store.State.Music.Queue.SequenceEqual([local.Id]) && player.Session.Queue.Count == 2, "Local queue preserved");
            player.Toggle();
            Until(() => player.Paused, "Pause");
            player.Toggle();
            player.Seek(15);
            Until(() => player.Engine.Number("time-pos") >= 15.15 && !player.Paused, "Seek and resume");
            player.Next();
            Until(() => player.Current?.StreamTrack == next && player.Position > .2, "Next track");
            player.Next(true);
            Until(() => player.Current?.StreamTrack == first && player.Position > .2, "Previous track");
            player.Resume("music");
            Until(() => !player.IsStreaming && player.Current?.Id == local.Id && player.Position > .2, "Return to local queue");
            player.Clear();
            savedTracks.Add(local);
        }
        foreach (var result in results.Skip(china ? 0 : 1))
        {
            string preferred = result.Source switch
            {
                MusicSource.NetEase => "509094824", MusicSource.Kuwo => "424964309", MusicSource.FiveSing => "1128067:yc", _ => ""
            };
            var t = result.Items.Where(i => i.Download && i.CanPlay && (i.Duration is > 20 and < 1800 || i.Source == MusicSource.FiveSing))
                .OrderByDescending(i => i.Id == preferred).ThenBy(i => i.Bytes).ThenBy(i => i.Duration).FirstOrDefault();
            if (t == null) { check(false, result.Source + " missing"); continue; }
            log($"Sample {t.Source} {t.Title} {t.License} {t.Duration:F2} s");
            player.PlayStreams([t], 0);
            Until(() => player.Position > .3 && !player.Opening, t.Provider + " " + t.Format + " stream");
            if (OnlineMusic.DynamicSource(t.Source) && player.IsStreaming && player.Position > .3)
            {
                player.Seek(10);
                Until(() => player.Engine.Number("time-pos") >= 10.15, t.Provider + " seek");
            }
            player.Clear();
            try
            {
                var file = MusicDownload.SaveAsync(t, folder, null, token).GetAwaiter().GetResult();
                store.Upsert([file]);
                savedTracks.Add(file);
                check(file.MusicOrigin == t.Origin && t.Origin.Valid() && MusicAudio.FormatMatches(t.SaveFormat, Path.GetExtension(file.Path)),
                    $"{t.Source} original format and credit");
                player.Play([file], file);
                Until(() => !player.IsStreaming && player.Position > .2, t.Provider + " " + t.SaveFormat + " offline playback");
                player.Clear();
                check(file.Duration > 0 && File.Exists(file.Path), $"{t.Provider} {file.Size} bytes {file.Duration:F2} seconds");
            }
            catch (Exception ex) { check(false, $"{t.Provider} {ex.GetType().Name} {OnlineMusic.Message(ex)}"); }
        }
        var backup = Path.Combine(root, "downloaded.db");
        store.Backup(backup);
        using var restored = new Store(Path.Combine(root, "restored"));
        restored.Restore(backup);
        if (savedTracks.Count != cases.Length) log($"Incomplete download set {savedTracks.Count}/{cases.Length}");
        check(savedTracks.Count > 0 && savedTracks.All(item => restored.FindById(item.Id)?.MusicOrigin == item.MusicOrigin),
            $"All downloaded credits survive database backup and restore ({savedTracks.Count}/{cases.Length})");
        check(!Directory.EnumerateFiles(folder, "*.part").Any(), "No partial files");
    }
}
