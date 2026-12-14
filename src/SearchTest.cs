// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Text.Json;

namespace LocalMedia;

internal static class SearchTest
{
    public static void Run(string data)
    {
        Directory.CreateDirectory(data);
        var log = new List<string>();
        void Check(bool ok, string label)
        {
            log.Add((ok ? "PASS " : "FAIL ") + label);
            File.WriteAllLines(Path.Combine(data, "search-test.txt"), log);
            if (!ok) throw new Exception(label);
        }
        var index = new MediaSearch();
        Media music = new() { Id = "music", Title = "夜曲", Artist = "周杰伦", Album = "十一月的萧邦", Path = @"E:\样本\夜曲.flac" };
        Media video = new() { Id = "video", Title = "夜曲现场", Kind = "video", Category = "音乐视频", Path = @"E:\影片\夜曲现场.mkv" };
        Media other = new() { Id = "other", Title = "重庆森林", AlbumArtist = "王菲", Artist = "Beyoncé", Path = @"E:\Samples\chungking.mkv" };
        var records = new[] { music, video, other };
        HashSet<string> Find(string term) => index.FindAsync(records.Select(SearchDocument.From).ToArray(), term, default).GetAwaiter().GetResult();
        var initial = Stopwatch.StartNew();
        Check(Find("夜曲").SetEquals(["music", "video"]), "literal Chinese finds music and video without changing kind");
        long initialMilliseconds = initial.ElapsedMilliseconds;
        Check(Find("YE QU").SetEquals(["music", "video"]), "case-insensitive spaced full pinyin finds both libraries");
        Check(Find("zjl").SetEquals(["music"]), "artist initials find actual Chinese metadata");
        Check(Find("shiyiyuedexiaobang").SetEquals(["music"]), "album full pinyin finds music");
        Check(Find("yinyeshipin").Count == 0 && Find("yinyueshipin").SetEquals(["video"]), "custom video category searchable without accepting misspelling");
        Check(Find("chongqing").SetEquals(["other"]) && Find("wangfei").SetEquals(["other"]), "phrase polyphone and album artist indexed");
        Check(Find("ＢＥＹＯＮＣＥ").SetEquals(["other"]) && Find("chungking.mkv").SetEquals(["other"]), "Latin accents/full-width query and literal filename search");
        Check(Find("周杰伦 夜曲").SetEquals(["music"]) && Find("夜曲 周杰伦").SetEquals(["music"])
            && Find("zjl yq").SetEquals(["music"]) && Find("影片").Count == 0 && Find("flac").Count == 0,
            "all query terms can match different fields without indexing a parent folder or extension");
        var symbolDocuments = new[] { new SearchDocument("exact", "C++ 入门"), new SearchDocument("other", "歌曲\nE:\\Codex\\歌曲.flac") };
        Check(index.FindAsync(symbolDocuments, "C++", default).GetAwaiter().GetResult().SetEquals(["exact"]), "meaningful punctuation does not broaden literal search to a single letter");
        music.Title = "晴天"; music.Path = @"E:\迁移\晴天.flac";
        Check(Find("qingtian").SetEquals(["music"]) && !Find("yequ").Contains("music"), "metadata/path edits replace cached aliases without stale title hits");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel(); bool cancelled = false;
            try { index.FindAsync(records.Select(SearchDocument.From).ToArray(), "yequ", cancel.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && Find("qingtian").SetEquals(["music"]), "cancelled query does not poison following query");
        }
        var split = new[] { new SearchDocument("split", "夜\n曲") };
        Check(index.FindAsync(split, "yequ", default).GetAwaiter().GetResult().Count == 0, "pinyin never crosses unrelated metadata fields");
        var large = Enumerable.Range(0, 10000).Select(i => new SearchDocument(i.ToString(), $"测试歌曲{i}\n歌手{i % 100}\n专辑{i % 200}\nE:\\离线样本\\测试歌曲{i}.flac")).ToArray();
        var watch = Stopwatch.StartNew();
        var first = index.FindAsync(large, "ceshigequ9876", default).GetAwaiter().GetResult();
        long cold = watch.ElapsedMilliseconds; watch.Restart();
        var second = index.FindAsync(large, "csgq9876", default).GetAwaiter().GetResult();
        long warm = watch.ElapsedMilliseconds;
        Check(first.SetEquals(["9876"]) && second.SetEquals(["9876"]), "10000 synthetic metadata records return exact full-pinyin/initial matches");
        HashSet<string> Query(SearchDocument[] snapshot, string term) => index.FindAsync(snapshot, term, default).GetAwaiter().GetResult();
        var mixed = large.Append(new SearchDocument("studio", "重庆森林\nBeyoncé\nＡ＆Ｂ", "场记-甲.webm")).ToArray();
        Check(Query(mixed, "重庆 .webm").SetEquals(["studio"]) && Query(mixed, "chongqing BEYONCE").SetEquals(["studio"])
            && Query(mixed, "cQsl Ａ＆Ｂ").SetEquals(["studio"]) && Query(mixed, "ＣＨＯＮＧＱＩＮＧ").SetEquals(["studio"]),
            "indexed mixed-script, category and filename terms remain exact across literal and pinyin passes");
        Check(Query(mixed, "测试歌曲").Count == large.Length && Query(mixed, "kq-no-such-entry").Count == 0
            && Query(mixed, "nglinbe").Count == 0, "common terms and rejected candidates still check field boundaries");
        var changed = mixed.ToArray();
        changed[^1] = mixed[^1] with { FileName = "花絮-乙.mkv" };
        Check(Query(changed, "花絮-乙.mkv").SetEquals(["studio"]) && Query(changed, "场记-甲.webm").Count == 0,
            "a new snapshot with a renamed file invalidates even when its text is unchanged");
        using (var stopped = new CancellationTokenSource())
        {
            stopped.Cancel();
            try { index.FindAsync(changed, "测试", stopped.Token).GetAwaiter().GetResult(); Check(false, "pre-cancelled warm query"); }
            catch (OperationCanceledException) { Check(Query(changed, "cqsl").SetEquals(["studio"]), "cancellation cannot poison the next warm result"); }
        }
        var blocks = Enumerable.Range(0, 17099).Select(i => new SearchDocument(i.ToString(), $"叶子{i:00000}", $"镜头{i:00000}.mp4")).ToArray();
        Check(Query(blocks, "叶子17098").SetEquals(["17098"]) && Query(blocks, "镜头17098.mp4").SetEquals(["17098"]),
            "partial final block includes literal and filename matches");
        var stress = Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            var snapshot = i % 2 == 0 ? mixed : blocks;
            return i % 2 == 0 ? (await index.FindAsync(snapshot, "重庆 BEYONCE", default)).SetEquals(["studio"])
                : (await index.FindAsync(snapshot, "yz17098", default)).SetEquals(["17098"]);
        })).ToArray();
        Check(Task.WhenAll(stress).GetAwaiter().GetResult().All(ok => ok), "overlapping queries cannot publish an index from a superseded snapshot");
        var malformed = new[] { new SearchDocument("bad", "损坏\ud800元数据"), new SearchDocument("ok", "夜曲") };
        Check(Query(malformed, "夜曲").SetEquals(["ok"]) && Query(malformed, "yequ").SetEquals(["ok"]),
            "invalid UTF-16 in an unrelated tag does not suppress the other records");
        using (var store = new Store(Path.Combine(data, "search-catalog")))
        {
            var items = Enumerable.Range(0, 72).Select(i => new Media { Path = Path.Combine(data, i + ".mkv"),
                Title = "同名", Kind = "video", VideoFileMissing = i == 23 }).ToArray();
            store.Upsert(items);
            foreach (int count in new[] { 0, 4, items.Length })
            {
                var ids = items.Reverse().Take(count).Select(m => m.Id).Append("does-not-exist").ToHashSet();
                Check(store.BrowsableMedia(ids).SequenceEqual(items.Where(m => m.InLibrary && ids.Contains(m.Id))),
                    $"resolving {count} matching IDs preserves stable equal-key order and hides missing records");
            }
        }
        File.WriteAllText(Path.Combine(data, "search-performance.json"), JsonSerializer.Serialize(new { Records = large.Length, InitialThreeRecordQueryMilliseconds = initialMilliseconds, ColdIndexMilliseconds = cold, WarmIndexMilliseconds = warm, DictionaryAlreadyLoadedForLargeCase = true, Meaning = "Actual backend metadata search; not GUI responsiveness or disk scanning evidence." }));
        log.Add("Not a GUI or playback test; aliases stay in memory and never rewrite media tags or database records.");
        File.WriteAllLines(Path.Combine(data, "search-test.txt"), log);
    }
}
