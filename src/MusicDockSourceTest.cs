// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text.Json;

namespace LocalMedia;

internal static class MusicDockSourceTest
{
    static JsonElement Parse(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    static bool Rejected(Action resolve)
    {
        try { resolve(); return false; }
        catch (InvalidDataException) { return true; }
    }

    internal static void Run(Action<bool, string> check)
    {
        check(OnlineMusic.Sources.SequenceEqual([MusicSource.NetEase, MusicSource.Kuwo, MusicSource.FiveSing, MusicSource.Audius,
            MusicSource.CcMixter, MusicSource.Wikimedia, MusicSource.Jamendo, MusicSource.FreeMusicArchive]), "MusicDock default order");
        check(OnlineMusic.AllSources.Length == 11 && OnlineMusic.AllSources.Distinct().Count() == 11
            && OnlineMusic.AllSources.Order().SequenceEqual(Enum.GetValues<MusicSource>()), "All catalogues retain distinct identities");
        check(Program.IsolationViolation(["--test-online-cn"], null) != null, "No unisolated regional network checks");
        check(new[] { "http://5ssearch.kugou.com/home/json", "https://5ssearch.kugou.com/home/other",
            "https://5sapi.kugou.com:444/song/getSongUrl", "https://5sing.kugou.com/yc/1.html#extra",
            "https://5sapi.kugou.com.example.org/song/getSongUrl" }.All(u => !MusicHttp.Allowed(new(u), MusicSource.FiveSing, false)),
            "Only HTTPS catalogue paths on 5sing");
        check(!MusicHttp.Allowed(new("https://music.163.com/api/cloudsearch/pc"), MusicSource.NetEase, true)
            && !MusicHttp.Allowed(new("https://m10.music.126.net/audio.mp3"), MusicSource.NetEase, false)
            && !MusicHttp.Allowed(new("https://antiserver.kuwo.cn/anti.s"), MusicSource.Kuwo, true)
            && !MusicHttp.Allowed(new("https://kw-er.kuwo.cn/other/1.mp3"), MusicSource.Kuwo, true)
            && !MusicHttp.Allowed(new("https://wsaudiobssdlbig.kugou.com/bss/audio.mp3"), MusicSource.Kuwo, true),
            "Media and query scopes stay separated");
        const string net = """
            {"result":{"songs":[{"id":17,"name":"Song","ar":[{"name":"One"},{"name":"Two"}],
              "al":{"name":"Record","picUrl":"http://p2.music.126.net/album.jpg"},"dt":152320,
              "privilege":{"id":17,"st":0,"pl":320000,"dl":128000}}]}}
            """;
        static OnlineTrack N(string json) => OnlineMusic.NetEaseTracks(Parse(json)).Single();
        var song = N(net);
        check(song.Key == "NetEase:17" && song.Artist == "One / Two" && song.Duration == 152.32 && song.Download && song.CanPlay
            && song.Artwork == "https://p2.music.126.net/album.jpg?param=240y240" && song.Origin.Valid(), "NetEase metadata and thumbnail");
        check(N(net.Replace("320000", "0")) is { CanPlay: false, Download: false }
            && N(net.Replace("128000", "0")) is { CanPlay: true, Download: false }
            && !N(net.Replace("\"st\":0", "\"st\":-100")).CanPlay && !N(net.Replace("\"id\":17,\"st\"", "\"id\":18,\"st\"")).CanPlay,
            "Respect separate NetEase stream, save and region status");
        check(N(net.Replace("p2.music.126.net", "example.org")).Artwork == "" &&
            !MusicHttp.Allowed(new("https://p2.music.126.net/album.jpg?param=240y240"), MusicSource.NetEase, true),
            "Covers cannot become songs or load from arbitrary hosts");
        const string reply = """
            {"data":[{"id":17,"url":"http://m10.music.126.net/sample.mp3","code":200,"md5":"00001111222233334444555566667777",
              "size":50000,"type":"mp3","time":152320,"freeTrialInfo":null}]}
            """;
        AudioTarget NetFile(string json, bool download = true) => OnlineMusic.NetEaseTarget(song, Parse(json), download);
        check(NetFile(reply) is { Uri.Scheme: "https", Format: "MP3", Bytes: 50000, Digest.Length: 32 }, "NetEase HTTPS and file checks");
        string trial = reply.Replace("null", """{"start":0,"end":30}""").Replace("152320", "30000");
        check(NetFile(trial, false).Duration == 30 && Rejected(() => NetFile(trial))
            && Rejected(() => NetFile(reply.Replace("152320", "30000"))), "Preview or truncated reply cannot be saved as full track");
        check(Rejected(() => NetFile(reply.Replace("\"id\":17", "\"id\":19"))) &&
            Rejected(() => NetFile(reply.Replace("m10.music.126.net", "example.org"))) &&
            Rejected(() => NetFile(reply.Replace("00001111", "1234567x"))) &&
            Rejected(() => NetFile(reply.Replace("50000", "999999999"))), "Reject mismatched NetEase media");
        const string kuwo = """
            {'TOTAL':'1','abslist':[{'DC_TARGETID':'55','MUSICRID':'MUSIC_55','FORMATS':'MP3128|MP3H',
             'SONGNAME':'O\'Brien&nbsp;"Live"','ARTIST':'One\\u0026Two','ALBUM':'Album','DURATION':'260',
             'payInfo':{'nplay':'000111','ndown':'000111','listen_fragment':'0','local_encrypt':'0','cannotDownload':'0'}}]}
            """;
        static OnlineTrack K(string json) => OnlineMusic.KuwoTracks(json, "Search").Single();
        var tape = K(kuwo);
        check(tape.Origin.Valid() && tape.Title == "O'Brien \"Live\"" && tape.Artist == "One&Two"
            && tape.Duration == 260 && tape.Download, "Kuwo single quotes, HTML, apostrophe and Unicode separator");
        check(!K(kuwo.Replace("'nplay':'000111'", "'nplay':'111111'")).CanPlay
            && !K(kuwo.Replace("'ndown':'000111'", "'ndown':'111111'")).Download
            && !K(kuwo.Replace("'local_encrypt':'0'", "'local_encrypt':'1'")).Download
            && !K(kuwo.Replace("'listen_fragment':'0'", "'listen_fragment':'1'")).Download
            && !K(kuwo.Replace("'cannotDownload':'0'", "'cannotDownload':'unknown'")).Download,
            "Kuwo encrypted, paid, restricted and preview options not offered as downloads");
        check(!OnlineMusic.KuwoTracks(kuwo.Replace("MUSIC_55", "MUSIC_65"), "Search").Any()
            && !OnlineMusic.KuwoTracks("""{"TOTAL":0}""", "Search").Any(), "Reject inconsistent Kuwo IDs and handle no results");
        check(OnlineMusic.KuwoTarget(tape, "https://kw-er.kuwo.cn/x/resource/a.mp3\r\n").Duration == tape.Duration
            && Rejected(() => OnlineMusic.KuwoTarget(tape, "Not available in your region"))
            && Rejected(() => OnlineMusic.KuwoTarget(tape, "https://kw-er.kuwo.cn.evil.invalid/resource/a.mp3"))
            && Rejected(() => OnlineMusic.KuwoTarget(tape, "https://kw-er.kuwo.cn/x/resource/a.mgg")), "Kuwo web media validation");

        const string five = """
            {"list":[{"songId":42,"typeEname":"yc","singerId":5,"status":1,"ext":"mp3",
              "songName":"<em>My</em> Song","singer":"Actor","songurl":"http://5sing.kugou.com/yc/42.html",
              "downloadurl":"http://5sing.kugou.com/yc/down/42"}]}
            """;
        var upload = OnlineMusic.FiveSingTracks(five).Single();
        const string page = """
            var OwnerUserID = 5; var SongID = 42; var SongType = "yc";
            <li><em>下载设置：</em>免费下载</li>
            """;
        var original = OnlineMusic.FiveSingPolicy(upload, page);
        var identified = OnlineMusic.FiveSingPolicy(upload, page + """
            var NickName = "River"; var UserPic = "https://wsingbssdl.kugou.com/00001111222233334444555566667777.png_188x188.png";
            """);
        check(identified.Origin.Valid() && identified.Uploader == "River" && identified.Origin.Attribution().Contains("上传者 River")
            && identified.Artwork != "" && !(song.Origin with { Uploader = "River" }).Valid(), "Keep uploader separate from performer");
        string previous = JsonSerializer.Serialize(song.Origin).Replace(",\"Uploader\":\"\"", "");
        check(!previous.Contains("Uploader") && JsonSerializer.Deserialize<MusicOrigin>(previous) == song.Origin,
            "Older origin records with no publisher remain valid");
        check(MusicHttp.Allowed(new("https://img1.kuwo.cn/star/albumcover/120/ab/CD/12.jpg"), MusicSource.Kuwo, true, true)
            && !MusicHttp.Allowed(new("https://img1.kuwo.cn/star/albumcover/120/ab/CD/12.jpg"), MusicSource.Kuwo, true)
            && !MusicHttp.Allowed(new(identified.Artwork), MusicSource.FiveSing, true), "Kuwo and 5sing scoped artwork");
        check(upload.Id == "42:yc" && upload.Title == "My Song" && !upload.Download && original.Download && original.Origin.Valid()
            && OnlineMusic.FiveSingPolicy(upload, page.Replace("免费下载", "允许下载")).Download, "5sing needs the actual author setting");
        check(new[] { "付费下载", "不允许下载", "仅限试听", "不免费下载", "" }.All(v =>
            !OnlineMusic.FiveSingPolicy(original, page.Replace("免费下载", v)).Download), "5sing explicit and unknown restrictions");
        check(!OnlineMusic.FiveSingPolicy(original, page.Replace("= 5;", "= 6;")).Download
            && !OnlineMusic.FiveSingPolicy(original, page.Replace("42", "43")).Download
            && !OnlineMusic.FiveSingPolicy(original, page.Replace("yc", "fc")).Download, "5sing owner, song and kind must match");
        check(OnlineMusic.FiveSingTracks(five.Replace("yc", "bz")).Single().Album == "伴奏" &&
            OnlineMusic.FiveSingTracks(five.Replace("yc", "fc")).Single().Album == "翻唱" &&
            !OnlineMusic.FiveSingTracks(five.Replace("yc", "invalid")).Any() &&
            !OnlineMusic.FiveSingTracks(five.Replace("42.html", "43.html")).Any(), "5sing versions and distinct song links");
        const string links = """
            {"success":true,"code":1000,"data":{"songid":42,"songtype":"yc",
              "hqurl":"https://wsaudiobssdlbig.kugou.com/demo/bss/00001111222233334444555566667777.mp3",
              "hqsize":"100000","hqext":"mp3","hqurlmd5":"00001111222233334444555566667777",
              "lqurl_backup":"https://wsaudiobssdlbig.cloud.kugou.com/demo/bss/00001111222233334444555566667777.mp3",
              "lqsize":"80000","lqext":"mp3","lqurlmd5":"00001111222233334444555566667777"}}
            """;
        AudioTarget FiveFile(string json) => OnlineMusic.FiveSingTarget(original, Parse(json));
        check(FiveFile(links) is { Bytes: 100000, Format: "MP3" } && FiveFile(links.Replace("hqext", "missing")).Bytes == 80000,
            "5sing prefer higher quality and allow checked backup");
        check(Rejected(() => FiveFile(links.Replace("42,", "43,"))) && Rejected(() => FiveFile(links.Replace("\"yc\"", "\"fc\"")))
            && Rejected(() => FiveFile(links.Replace("kugou.com", "kugou.com.invalid")))
            && Rejected(() => FiveFile(links.Replace("7777.mp3", "9999.mp3"))), "5sing refuses wrong recordings and unrelated media");
        foreach (var track in new[] { song, tape, original })
        {
            var origin = track.Origin;
            check(JsonSerializer.Deserialize<MusicOrigin>(JsonSerializer.Serialize(origin)) == origin && origin.Valid()
                && !(origin with { Page = origin.Page + "&extra=1" }).Valid() && !(origin with { Source = "other" }).Valid()
                && !(origin with { Key = "NetEase:0" }).Valid() && !(origin with { Author = "" }).Valid()
                && !(origin with { LicenseUrl = "https://creativecommons.org/licenses/by/4.0/" }).Valid()
                && !(origin with { License = "CC BY 4.0" }).Valid(), track.Source + " durable attribution with no invented licence");
            bool Blocked(OnlineTrack t) => Rejected(() => OnlineMusic.RecheckAsync(t, default).GetAwaiter().GetResult());
            check(Blocked(track with { Audio = "https://example.org/" }) && Blocked(track with { CanPlay = false })
                && Blocked(track with { Download = false }) && Blocked(track with { Duration = double.NaN })
                && Blocked(track with { Id = "../" }), track.Source + " reject untrusted input before fetching");
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            check(OnlineMusic.SearchAsync(track.Source, "Song", cancel.Token).IsCanceled
                && OnlineMusic.ResolveAsync(track, true, cancel.Token).IsCanceled, track.Source + " honors cancellation before network");
        }

        int probes = 0;
        Media? stale = null;
        var fresh = MusicDownload.InspectAsync("sample.part", default, (media, _) =>
        {
            probes++;
            if (probes == 1) { stale = media; media.Channels = 8; }
            else { media.Channels = 2; media.Rate = 44100; media.Duration = 180; }
            return Task.FromResult(true);
        }).GetAwaiter().GetResult();
        check(probes == 2 && fresh.Channels == 2 && !ReferenceEquals(stale, fresh), "Fresh local decoder for delayed parameters");
        probes = 0;
        check(Rejected(() => MusicDownload.InspectAsync("sample.part", default, (m, _) =>
        {
            probes++;
            if (probes == 1) m.Channels = 2;
            else { m.Rate = 44100; m.Duration = 90; }
            return Task.FromResult(true);
        }).GetAwaiter().GetResult()) && probes == 2, "Never mix partial probe results or loop on corrupt audio");
        probes = 0;
        check(Rejected(() => MusicDownload.InspectAsync("sample.part", default, (m, _) =>
        {
            probes++;
            m.Kind = "video";
            return Task.FromResult(true);
        }).GetAwaiter().GetResult()) && probes == 1, "Never retry a non-audio file");
        using var stopped = new CancellationTokenSource();
        probes = 0;
        check(MusicDownload.InspectAsync("sample.part", stopped.Token, (_, _) =>
        {
            probes++;
            stopped.Cancel();
            return Task.FromResult(false);
        }).IsCanceled && probes == 1, "Cancel before any additional probe");

        var ranked = MainWindow.RankOnline([
            new(song.Source, [song with { Title = "Song (piano)" }]),
            new(tape.Source, [tape with { Title = "Song (flute)" }]),
            new(original.Source, [original with { Title = "Song" }, original with { Title = "Song", Id = "45:yc" }])
        ], "Song", false);
        check(ranked[0].Title == "Song" && ranked.Take(3).Select(t => t.Source).Distinct().Count() == 3,
            "Interleave exact titles with relevant versions from other providers");
    }
}
