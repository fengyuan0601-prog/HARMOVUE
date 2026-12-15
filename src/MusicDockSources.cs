// SPDX-License-Identifier: MIT
// Copyright (c) 2026 HRuiCcc
// Copyright (c) 2026 HARMOVUE contributors
// C# adaptation of musicdock/sources/{netease,kuwo,fivesing}.py from
// https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4
// Permission notice and disclaimer: ../licenses/RuiC-MusicDock-MIT.txt

using System.Text.Json;

namespace LocalMedia;

internal static partial class OnlineMusic
{
    internal const string PlatformCredit = "音乐版权归原权利人";
    internal static bool DynamicSource(MusicSource source) =>
        source is MusicSource.NetEase or MusicSource.Kuwo or MusicSource.FiveSing;

    static bool SongNumber(string id) => Digits(id) && id[0] != '0';
    static string SongPage(MusicSource source, string id)
    {
        if (source == MusicSource.FiveSing && id.Length > 3 && id[^3] == ':'
            && id[^2..] is "yc" or "fc" or "bz" && SongNumber(id[..^3]))
            return $"https://5sing.kugou.com/{id[^2..]}/{id[..^3]}.html";
        if (!SongNumber(id)) return "";
        return source switch
        {
            MusicSource.NetEase => $"https://music.163.com/song?id={id}",
            MusicSource.Kuwo => $"https://www.kuwo.cn/play_detail/{id}",
            _ => ""
        };
    }

    // Durable local attribution never contains an expiring URL or an invented
    // open licence. Bind each key to exactly one provider and canonical page.
    internal static bool DynamicOrigin(MusicOrigin origin)
    {
        if (origin.License != PlatformCredit || origin.LicenseUrl != "" || string.IsNullOrWhiteSpace(origin.Author)) return false;
        int cut = origin.Key.IndexOf(':');
        return cut > 0 && Enum.TryParse<MusicSource>(origin.Key[..cut], out var source)
            && DynamicSource(source) && source.ToString() == origin.Key[..cut] && origin.Source == Name(source)
            && origin.Page.Length != 0 && origin.Page == SongPage(source, origin.Key[(cut + 1)..]);
    }

    static void ValidateDynamic(OnlineTrack track, bool download)
    {
        if (!track.CanPlay || download && !track.Download)
            throw new InvalidDataException(track.Availability == "" ? "音源未开放这项操作。" : track.Availability);
        if (!track.Origin.Valid() || !DynamicOrigin(track.Origin) || track.Audio != "" || track.Digest != "" || track.Bytes != 0
            || !double.IsFinite(track.Duration) || track.Duration is < 0 or > 21600
            || track.Source != MusicSource.FiveSing && track.Duration == 0)
            throw new InvalidDataException("曲目信息不完整，请重新搜索。");
    }

    internal static async Task<AudioTarget> ResolveAsync(OnlineTrack track, bool download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!DynamicSource(track.Source)) return Resolve(track, download);
        ValidateDynamic(track, download);
        return track.Source switch
        {
            MusicSource.NetEase => await NetEaseAudioAsync(track, download, token).ConfigureAwait(false),
            MusicSource.Kuwo => await KuwoAudioAsync(track, download, token).ConfigureAwait(false),
            _ => await FiveSingAudioAsync(track, download, token).ConfigureAwait(false)
        };
    }

    static void SameRecording(OnlineTrack track, OnlineTrack? current)
    {
        if (current == null || !current.Download || current.Origin != track.Origin || Math.Abs(track.Duration - current.Duration) > 1)
            throw new InvalidDataException("歌曲信息或下载设置已变化，请重新搜索。");
    }

    static AudioTarget Target(OnlineTrack track, string url, string format, long size = 0, string hash = "", double duration = 0)
    {
        if (format == "" || !Uri.TryCreate(Https(url), UriKind.Absolute, out var uri) || !MusicHttp.Allowed(uri, track.Source, true))
            throw new InvalidDataException("音源没有返回可用的音频地址。");
        if (size is < 0 or > MusicHttp.MaxAudio || size is > 0 and < 4096 ||
            hash != "" && (hash.Length != 32 || !hash.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("音源返回的文件信息异常。");
        return new(uri, size, hash, duration > 0 ? duration : track.Duration, format);
    }

    const string Cloud = "https://music.163.com/api/";
    static async Task<JsonElement> CloudAsync(string path, Dictionary<string, string> fields, CancellationToken token)
    {
        string raw = await MusicHttp.TextAsync(MusicSource.NetEase, Cloud + path, token, fields).ConfigureAwait(false);
        var json = Json(raw);
        if (json.Int("code") != 200) throw new InvalidDataException("网易云音乐暂未开放这项操作。");
        return json;
    }

    static async Task<IEnumerable<OnlineTrack>> NetEaseSearchAsync(string query, CancellationToken token)
    {
        var result = await CloudAsync("cloudsearch/pc", new() { ["s"] = query, ["type"] = "1", ["limit"] = "25", ["offset"] = "0" }, token)
            .ConfigureAwait(false);
        return NetEaseTracks(result);
    }

    internal static IEnumerable<OnlineTrack> NetEaseTracks(JsonElement root)
    {
        var result = root.Field("result");
        if (result.ValueKind != JsonValueKind.Object) throw new InvalidDataException("网易云音乐暂时无法搜索。");
        foreach (var song in result.Field("songs").ArrayItems())
            if (NetEaseSong(song, song.Field("privilege")) is { } track) yield return track;
    }

    static OnlineTrack? NetEaseSong(JsonElement song, JsonElement access)
    {
        const MusicSource source = MusicSource.NetEase;
        string id = song.Value("id"), title = song.Text("name");
        var album = song.Field("al");
        string artist = Clean(string.Join(" / ", song.Field("ar").ArrayItems().Select(a => a.Text("name")).Where(n => n != "")));
        if (!SongNumber(id) || title == "" || artist == "" || song.Int("dt") <= 0) return null;
        bool offered = access.Value("id") == id && access.Int("st", -1) == 0;
        bool play = offered && access.Int("pl") > 0;
        bool save = play && access.Int("dl") > 0;
        string reason = !offered ? "当前地区或版本暂不可用" : !play ? "音源未开放播放" : !save ? "音源仅提供试听" : "";
        string cover = Https(album.Value("picUrl")).Split('?')[0] + "?param=240y240";
        if (!Uri.TryCreate(cover, UriKind.Absolute, out var art) || !MusicHttp.Allowed(art, source, false, true)) cover = "";
        return new(source, id, title, artist, album.Text("name"), song.Int("dt") / 1000d, "MP3", save, SongPage(source, id),
            PlatformCredit, CanPlay: play, Artwork: cover, Availability: reason);
    }

    static async Task<AudioTarget> NetEaseAudioAsync(OnlineTrack track, bool download, CancellationToken token)
    {
        string ids = "[" + track.Id + "]";
        if (download)
        {
            var detail = await CloudAsync("v3/song/detail", new() { ["c"] = "[{\"id\":" + track.Id + "}]", ["ids"] = ids }, token)
                .ConfigureAwait(false);
            var song = detail.Field("songs").ArrayItems().FirstOrDefault(s => s.Value("id") == track.Id);
            var access = detail.Field("privileges").ArrayItems().FirstOrDefault(s => s.Value("id") == track.Id);
            SameRecording(track, NetEaseSong(song, access));
        }
        var result = await CloudAsync("song/enhance/player/url/v1",
            new() { ["ids"] = ids, ["level"] = "exhigh", ["encodeType"] = "mp3" }, token).ConfigureAwait(false);
        return NetEaseTarget(track, result, download);
    }

    internal static AudioTarget NetEaseTarget(OnlineTrack track, JsonElement response, bool download)
    {
        var song = response.Field("data").ArrayItems().FirstOrDefault(s => s.Value("id") == track.Id);
        if (song.Int("code") != 200 || song.Value("url") == "")
            throw new InvalidDataException("网易云音乐未提供此曲的音频，可能受地区或会员限制。");
        bool preview = song.Field("freeTrialInfo").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        double duration = song.Int("time") / 1000d;
        if (download && (preview || duration > 0 && !MusicDownload.Complete(track.Duration, duration)))
            throw new InvalidDataException("此曲仅提供试听片段，未保存。");
        if (song.Int("size") < 4096 || song.Value("md5").Length != 32) throw new InvalidDataException("网易云音乐文件信息不完整。");
        return Target(track, song.Value("url"), Format(song.Value("type")), song.Int("size"), song.Value("md5"),
            preview && !download ? duration : track.Duration);
    }
}
