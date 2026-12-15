// SPDX-License-Identifier: MIT
// Copyright (c) 2026 HRuiCcc
// Copyright (c) 2026 HARMOVUE contributors
// C# adaptation of musicdock/sources/fivesing.py from
// https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4
// Permission notice and disclaimer: ../licenses/RuiC-MusicDock-MIT.txt

using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal static partial class OnlineMusic
{
    static async Task<IEnumerable<OnlineTrack>> FiveSingSearchAsync(string q, CancellationToken token)
    {
        string reply = await MusicHttp.TextAsync(MusicSource.FiveSing,
            "https://5ssearch.kugou.com/home/json?keyword=" + q + "&sort=1&page=1&filter=0&type=0", token).ConfigureAwait(false);
        var songs = FiveSingTracks(reply).DistinctBy(t => t.Key).Take(10).ToArray();
        // The search list includes download links even for songs marked
        // "不允许下载". Read the actual setting on each public entry. A timeout
        // must not discard the search or mark an unverified song downloadable.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        using var slots = new SemaphoreSlim(3);
        await Task.WhenAll(songs.Select(async (track, index) =>
        {
            try
            {
                await slots.WaitAsync(deadline.Token).ConfigureAwait(false);
                try
                {
                    string page = await MusicHttp.TextAsync(track.Source, track.Page, deadline.Token).ConfigureAwait(false);
                    songs[index] = FiveSingPolicy(track, page);
                }
                finally { slots.Release(); }
            }
            catch (Exception e) when (!token.IsCancellationRequested &&
                e is HttpRequestException or InvalidDataException or IOException or OperationCanceledException) { }
        })).ConfigureAwait(false);
        return songs;
    }

    internal static IEnumerable<OnlineTrack> FiveSingTracks(string raw)
    {
        const MusicSource source = MusicSource.FiveSing;
        var response = Json(raw);
        if (response.Field("list").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("5sing 暂时无法搜索。");
        foreach (var item in response.Field("list").ArrayItems())
        {
            string type = item.Value("typeEname"), id = item.Value("songId") + ":" + type;
            string page = SongPage(source, id), title = item.Text("songName"), owner = item.Value("singerId");
            string artist = item.Text("singer");
            if (artist is "" or "NULL") artist = item.Text("nickName");
            if (item.Int("status") != 1 || page == "" || title == "" || artist is "" or "NULL" || !SongNumber(owner)
                || Https(item.Value("songurl")) != page) continue;
            string kind = type switch { "yc" => "原创", "fc" => "翻唱", _ => "伴奏" };
            string format = Format(item.Value("ext"));
            yield return new(source, id, title, artist, kind, 0, format == "" ? "按来源" : format, false,
                page, PlatformCredit, RecordId: owner, Availability: "暂未确认作者的下载设置，请重新搜索。");
        }
    }

    internal static OnlineTrack FiveSingPolicy(OnlineTrack track, string page)
    {
        const RegexOptions safe = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
        string Find(string pattern) => Regex.Match(page, pattern, safe).Groups[1].Value;
        if (track.Source != MusicSource.FiveSing || !SongNumber(track.RecordId)
            || Find(@"\bvar\s+SongID\s*=\s*([0-9]+)\s*;") + ":" + Find("""\bvar\s+SongType\s*=\s*"(yc|fc|bz)"\s*;""") != track.Id
            || Find(@"\bvar\s+OwnerUserID\s*=\s*([0-9]+)\s*;") != track.RecordId)
            return track with { Download = false, Availability = "作品信息已变化，请重新搜索。" };
        string setting = Find(@"<li>\s*<em>\s*下载设置[：:]\s*</em>\s*([^<]*)</li>").Trim();
        bool allowed = setting is "允许下载" or "免费下载";
        string uploader = Clean(Find("""\bvar\s+NickName\s*=\s*"([^"\\]*)"\s*;"""));
        string portrait = Https(Find("""\bvar\s+UserPic\s*=\s*"([^"\\]*)"\s*;"""));
        if (!Uri.TryCreate(portrait, UriKind.Absolute, out var uri) || !MusicHttp.Allowed(uri, track.Source, true, true)) portrait = "";
        return track with { Download = allowed, Uploader = uploader, Artwork = portrait,
            Availability = allowed ? "" : setting == "不允许下载"
            ? "作者未开放下载" : "作者未开放免费下载" };
    }

    static async Task<AudioTarget> FiveSingAudioAsync(OnlineTrack track, bool download, CancellationToken token)
    {
        if (download)
        {
            string page = await MusicHttp.TextAsync(track.Source, track.Page, token).ConfigureAwait(false);
            SameRecording(track, FiveSingPolicy(track, page));
        }
        string raw = await MusicHttp.TextAsync(track.Source, "https://5sapi.kugou.com/song/getSongUrl?songid="
            + track.Id[..^3] + "&songtype=" + track.Id[^2..], token).ConfigureAwait(false);
        return FiveSingTarget(track, Json(raw));
    }

    internal static AudioTarget FiveSingTarget(OnlineTrack track, JsonElement response)
    {
        var data = response.Field("data");
        if (response.Int("code") != 1000 || response.Field("success").ValueKind != JsonValueKind.True
            || data.Value("songid") + ":" + data.Value("songtype") != track.Id)
            throw new InvalidDataException("5sing 未提供此版本的音频。");
        foreach (string quality in new[] { "sq", "hq", "lq" })
        {
            string format = Format(data.Value(quality + "ext")), hash = data.Value(quality + "urlmd5");
            long size = data.Int(quality + "size");
            if (format == "" || size is < 4096 or > MusicHttp.MaxAudio || hash.Length != 32 || !hash.All(char.IsAsciiHexDigit)) continue;
            foreach (string suffix in new[] { "url", "url_backup" })
            {
                string url = Https(data.Value(quality + suffix));
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && MusicHttp.Allowed(uri, track.Source, true)
                    && Path.GetFileNameWithoutExtension(uri.AbsolutePath).Equals(hash, StringComparison.OrdinalIgnoreCase))
                    return Target(track, url, format, size, hash);
            }
        }
        throw new InvalidDataException("5sing 没有提供可校验的音频文件。");
    }
}
