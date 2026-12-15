// SPDX-License-Identifier: MIT
// Copyright (c) 2026 HRuiCcc
// Copyright (c) 2026 HARMOVUE contributors
// C# adaptation of musicdock/sources/kuwo.py from
// https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4
// Permission notice and disclaimer: ../licenses/RuiC-MusicDock-MIT.txt

using System.Text;
using System.Text.Json;

namespace LocalMedia;

internal static partial class OnlineMusic
{
    static string KuwoQuery(string q) => "https://search.kuwo.cn/r.s?all=" + q
        + "&ft=music&itemset=web_2013&client=kt&pn=0&rn=25&rformat=json&encoding=utf8";

    static async Task<IEnumerable<OnlineTrack>> KuwoSearchAsync(string query, CancellationToken token)
    {
        string address = KuwoQuery(Uri.EscapeDataString(query));
        string raw;
        // This endpoint can stall during connection setup. Allow one retry
        // for a transport timeout only, bounded by the parent operation.
        using var first = CancellationTokenSource.CreateLinkedTokenSource(token);
        first.CancelAfter(TimeSpan.FromSeconds(9));
        try { raw = await MusicHttp.TextAsync(MusicSource.Kuwo, address, first.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { raw = await MusicHttp.TextAsync(MusicSource.Kuwo, address, token).ConfigureAwait(false); }
        return KuwoTracks(raw, query);
    }

    // The search endpoint also sends single-quoted JSON. Convert strings, not
    // markup or expressions, then let the bounded JSON reader validate it.
    static JsonElement KuwoJson(string raw)
    {
        if (!raw.Contains('\'')) return Json(raw);
        var buffer = new StringBuilder(raw.Length);
        char quote = '\0';
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (quote == '\0')
            {
                if (c is '\'' or '"') { quote = c; buffer.Append('"'); }
                else buffer.Append(c);
            }
            else if (c == quote) { buffer.Append('"'); quote = '\0'; }
            else if (c == '\\' && i + 1 < raw.Length)
            {
                char next = raw[++i];
                if (next is not ('\'' or '&')) buffer.Append('\\');
                buffer.Append(next);
            }
            else if (c == '"') buffer.Append("\\\"");
            else buffer.Append(char.IsControl(c) ? ' ' : c);
        }
        return Json(buffer.ToString());
    }

    internal static IEnumerable<OnlineTrack> KuwoTracks(string raw, string query)
    {
        const MusicSource source = MusicSource.Kuwo;
        var json = KuwoJson(raw);
        if (json.Field("abslist").ValueKind != JsonValueKind.Array && json.Int("TOTAL", -1) != 0)
            throw new InvalidDataException("酷我音乐暂时无法搜索。");
        static string Label(JsonElement item, string key) =>
            Clean(item.Value(key).Replace(@"\u0026", "&", StringComparison.OrdinalIgnoreCase));
        static bool StandardOpen(string mask) => mask.Length is > 0 and <= 32 && mask[0] == '0' && mask.All(c => c is '0' or '1');
        foreach (var item in json.Field("abslist").ArrayItems())
        {
            string rid = item.Value("MUSICRID"), id = item.Value("DC_TARGETID");
            if (id == "" && rid.StartsWith("MUSIC_", StringComparison.Ordinal)) id = rid[6..];
            string title = Label(item, "SONGNAME"), artist = Label(item, "ARTIST");
            long seconds = item.Int("DURATION");
            if (!SongNumber(id) || rid != "" && rid != "MUSIC_" + id || artist == "" || title == "" || seconds <= 0) continue;
            var info = item.Field("payInfo");
            bool mp3 = item.Value("FORMATS").Split('|').Contains("MP3128");
            bool play = mp3 && !info.Restricted("cannotOnlinePlay") && StandardOpen(info.Value("nplay"));
            bool save = play && !info.Restricted("cannotDownload") && !info.Restricted("local_encrypt")
                && !info.Restricted("listen_fragment") && StandardOpen(info.Value("ndown"));
            string reason = !mp3 ? "此版本暂无可用的 MP3" : !play ? "此版本暂未开放试听" : !save ? "音源仅开放播放" : "";
            string cover = "https://img1.kuwo.cn/star/albumcover/" + item.Value("web_albumpic_short").TrimStart('/');
            if (!Uri.TryCreate(cover, UriKind.Absolute, out var art) || !MusicHttp.Allowed(art, source, true, true)) cover = "";
            // The search phrase is needed only to re-read this exact entry on
            // explicit save. It is never copied into MusicOrigin or the log.
            yield return new(source, id, title, artist, Label(item, "ALBUM"), seconds, "MP3", save, SongPage(source, id),
                PlatformCredit, CanPlay: play, RecordId: query, Availability: reason, Artwork: cover);
        }
    }

    static async Task<AudioTarget> KuwoAudioAsync(OnlineTrack track, bool download, CancellationToken token)
    {
        const MusicSource source = MusicSource.Kuwo;
        if (download)
        {
            if (track.RecordId.Length is 0 or > 100) throw new InvalidDataException("请重新搜索后下载。");
            var latest = await KuwoSearchAsync(track.RecordId, token).ConfigureAwait(false);
            SameRecording(track, latest.FirstOrDefault(t => t.Id == track.Id));
        }
        // Use the public HTTPS web rendition at standard quality. It returns
        // plain text; do not give any part of that response directly to mpv.
        string address = await MusicHttp.TextAsync(source,
            "https://antiserver.kuwo.cn/anti.s?type=convert_url&rid=MUSIC_" + track.Id + "&format=mp3&response=url", token)
            .ConfigureAwait(false);
        return KuwoTarget(track, address);
    }

    internal static AudioTarget KuwoTarget(OnlineTrack track, string address)
    {
        string url = address.Trim();
        if (url.Contains("region", StringComparison.OrdinalIgnoreCase) || url.Contains("地区", StringComparison.Ordinal))
            throw new InvalidDataException("酷我音乐暂未在当前地区提供这首歌。");
        if (!Uri.TryCreate(Https(url), UriKind.Absolute, out var uri) || !uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("酷我音乐暂未提供这首歌的完整音频。");
        return Target(track, url, "MP3");
    }
}
