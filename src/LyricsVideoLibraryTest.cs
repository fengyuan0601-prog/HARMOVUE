// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace LocalMedia;

internal static class LyricsVideoLibraryTest
{
    public static void Run(string data, Action<bool, string> check)
    {
        string root = Path.Combine(data, "lyrics-video");
        string folder = Path.Combine(root, "media");
        string child = Path.Combine(folder, "season");
        Directory.CreateDirectory(child);
        string removed = Path.Combine(folder, "remove.mp4");
        string present = Path.Combine(folder, "present.mp4");
        string episode = Path.Combine(child, "episode.mkv");
        foreach (string path in new[] { removed, present, episode }) File.WriteAllText(path, "directory-state fixture");
        string reference = Path.Combine(folder, "remove.moved");
        string database = Path.Combine(root, "db");
        string backup = Path.Combine(root, "backup.db");
        string audio = Path.Combine(folder, "album.flac");
        string cue = Path.Combine(folder, "album.cue");
        var vanished = new Media { Path = removed, Kind = "video", Position = 17, Watch = "未看完", Favorite = true };
        var retained = new Media { Path = present, Kind = "video" };
        var nested = new Media { Path = episode, Kind = "video" };
        var first = new Media { Path = audio, Cue = cue, Track = 1, End = 12 };
        var second = new Media { Path = audio, Cue = cue, Track = 2, Start = 12 };
        var drives = Directory.GetLogicalDrives();
        char offlineLetter = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c)
            .FirstOrDefault(c => !drives.Contains($@"{c}:\", StringComparer.OrdinalIgnoreCase));
        var offline = offlineLetter != '\0' ? new Media { Path = $@"{offlineLetter}:\HarmovueUnavailable\video.mkv", Kind = "video" } : null;
        var sidecar = Path.ChangeExtension(audio, ".lrc");
        const string original = "[00:14.00] 原来的歌词";
        File.WriteAllText(sidecar, original);
        using (var store = new Store(database))
        {
            store.Upsert([vanished, retained, nested, first, second]);
            if (offline != null) store.Upsert([offline]);
            store.State.Video = new Session { Queue = [vanished.Id, retained.Id] };
            store.State.Lists.Add(new MediaList { Name = "测试集合", Video = true, Items = [vanished.Id] });
            store.SaveState();
            check(!store.RefreshVideoFiles(default) && store.BrowsableMedia().Contains(vanished), "present video remains available in the library");
            File.Move(removed, reference);
            Directory.Move(child, Path.Combine(folder, "moved-season"));
            check(store.RefreshVideoFiles(default) && !store.BrowsableMedia().Contains(vanished) && !store.BrowsableMedia().Contains(nested)
                && store.BrowsableMedia().Contains(retained), "library hides a removed video and a removed subfolder while keeping present items");
            if (offline != null)
                check(!offline.VideoFileMissing && store.BrowsableMedia().Contains(offline), "video on unavailable drive stays recoverable as offline");
            check(store.BrowsableMedia().Contains(first) && store.State.Video.Queue[0] == vanished.Id
                && store.State.Lists[0].Items[0] == vanished.Id, "visibility does not discard music, queue or collection references");

            store.SaveLyrics(second, new SavedLyrics("[00:02.00] 第二首自己的歌词", true));
            var trackLyrics = LocalLyrics.ReadTrackAsync(second.Path, second.DownloadedLyrics, default).GetAwaiter().GetResult();
            var localLyrics = LocalLyrics.ReadTrackAsync(first.Path, first.DownloadedLyrics, default).GetAwaiter().GetResult();
            check(trackLyrics.Lines.Single().Time == 2 && trackLyrics.Timeline(2, second.Start) == 2
                && localLyrics.Timeline(2, second.Start) == 14 && File.ReadAllText(sidecar) == original,
                "downloaded CUE lyrics follow the track timeline and leave the album sidecar unchanged");
            store.Backup(backup);
            store.SaveLyrics(second, new SavedLyrics("另一份歌词", false));
            store.Restore(backup);
            check(store.FindById(second.Id)?.DownloadedLyrics?.Text.Contains("第二首自己的歌词") == true
                && store.FindById(first.Id)?.DownloadedLyrics == null, "backup preserves selected lyrics for only the saved CUE track");
        }

        using (var store = new Store(database))
        {
            check(store.FindById(vanished.Id) is { VideoFileMissing: true, Favorite: true, Position: 17 }
                && store.BrowsableMedia().All(m => m.Id != vanished.Id), "restart retains missing-video state and viewing data");
            File.Move(reference, removed);
            check(store.RefreshVideoFiles(default) && store.BrowsableMedia().Any(m => m.Id == vanished.Id && m.Position == 17)
                && store.State.Video.Queue[0] == vanished.Id, "restored file reappears with its original queue and playback position");
        }

        var handler = new TestLyricsHandler();
        using var http = new HttpClient(handler);
        var service = new OnlineLyrics(http);
        var matches = service.SearchAsync("同名 & test", "乐队", "本地专辑", 104, default).GetAwaiter().GetResult();
        check(matches.Count == 2 && matches[0].Artist == "乐队" && matches[0].Lyrics.Timed && !matches[1].Lyrics.Timed,
            "lyrics search sorts matching artist first and covers timed and plain text");
        check(handler.Request?.Host == "lrclib.net" && handler.Request.Query == "?track_name=%E5%90%8C%E5%90%8D%20%26%20test&artist_name=%E4%B9%90%E9%98%9F",
            "online lyrics request encodes and transmits only the selected title and artist fields");
        handler.Throttle = true;
        bool rejected = false, deferred = false;
        try { service.SearchAsync("同名 & test", "", "", 0, default).GetAwaiter().GetResult(); } catch (LyricsServiceException) { rejected = true; }
        try { service.SearchAsync("同名 & test", "", "", 0, default).GetAwaiter().GetResult(); } catch (LyricsServiceException) { deferred = true; }
        check(rejected && deferred && handler.Calls == 2, "provider Retry-After prevents an immediate second request");
    }

    sealed class TestLyricsHandler : HttpMessageHandler
    {
        public Uri? Request { get; private set; }
        public int Calls { get; private set; }
        public bool Throttle { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throttle)
            {
                var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
                return Task.FromResult(busy);
            }
            Request = request.RequestUri;
            const string payload = """
                [{"trackName":"同名 & test","artistName":"另一位","duration":104,"plainLyrics":"纯文本样本"},
                 {"trackName":"同名 & test","artistName":"乐队","albumName":"本地专辑","duration":105,"syncedLyrics":"[00:02.10] 同步样本"},
                 {"trackName":"同名 & test","artistName":"乐队","instrumental":true}]
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
