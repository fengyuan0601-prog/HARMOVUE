// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal enum MusicSource { Wikimedia, Audius, CcMixter, Jamendo, FreeMusicArchive, Archive, Incompetech, ScottBuckley, NetEase, Kuwo, FiveSing }

internal sealed record OnlineTrack(MusicSource Source, string Id, string Title, string Artist, string Album,
    double Duration, string Format, bool Download, string Page, string License = "", string Audio = "",
    long Bytes = 0, string Digest = "", bool CanPlay = true, string Artwork = "", string LicenseUrl = "",
    string OriginalFormat = "", string RecordId = "", string Availability = "", string Uploader = "")
{
    internal string Key => $"{Source}:{Id}";
    internal string SaveFormat => OriginalFormat == "" ? Format : OriginalFormat;
    internal string Provider => OnlineMusic.Name(Source);
    internal string Credit => string.IsNullOrWhiteSpace(License) ? Provider : Provider + " · " + License;
    internal string Label => string.IsNullOrEmpty(Artist) ? Title : Artist + " - " + Title;
    internal string ArtistLine
    {
        get
        {
            // Keep the full provider attribution with the record. A named performer
            // can be shown on limited-width now-playing surfaces.
            if (Source != MusicSource.Wikimedia) return Artist;
            int i = Artist.LastIndexOf("performed by", StringComparison.OrdinalIgnoreCase);
            if (i < 0 || Artist.Length < 52) return Artist;
            string performer = Artist[(i + 12)..].TrimStart(' ', ':', '：');
            return performer.Length is > 0 and < 48 ? performer : Artist;
        }
    }
    internal MusicOrigin Origin => new(Provider, Page, License, Key, LicenseUrl, Title, Artist, Album, Uploader);
}

internal sealed record AudioTarget(Uri Uri, long Bytes = 0, string Digest = "", double Duration = 0, string Format = "");
internal sealed record MusicResults(MusicSource Source, List<OnlineTrack> Items, string? Error = null);

internal static partial class OnlineMusic
{
    // The first eight are the upstream MusicDock defaults. Keep the numeric
    // values of existing sources stable and use an explicit presentation order.
    internal static readonly MusicSource[] Sources =
    [
        MusicSource.NetEase, MusicSource.Kuwo, MusicSource.FiveSing, MusicSource.Audius,
        MusicSource.CcMixter, MusicSource.Wikimedia, MusicSource.Jamendo, MusicSource.FreeMusicArchive
    ];
    internal static readonly MusicSource[] AllSources =
        [.. Sources, MusicSource.Archive, MusicSource.Incompetech, MusicSource.ScottBuckley];
    internal static string Name(MusicSource source) => source switch
    {
        MusicSource.NetEase => "网易云音乐", MusicSource.Kuwo => "酷我音乐", MusicSource.FiveSing => "5sing",
        MusicSource.Wikimedia => "维基共享", MusicSource.Archive => "互联网档案馆", MusicSource.Audius => "Audius",
        MusicSource.CcMixter => "ccMixter", MusicSource.Jamendo => "Jamendo", MusicSource.FreeMusicArchive => "自由音乐档案",
        MusicSource.Incompetech => "Incompetech", MusicSource.ScottBuckley => "Scott Buckley",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    internal static string Message(Exception error) => error switch
    {
        OperationCanceledException => "连接超时，请重试",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "请求过于频繁，请稍后重试",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => "音源暂未开放这首歌",
        HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError } => "音源服务器暂时不可用，请稍后重试",
        HttpRequestException => "连接音源失败，请检查网络",
        UnauthorizedAccessException => "没有写入权限，请更换下载目录",
        InvalidDataException => error.Message,
        IOException => "传输中断或存储空间不足",
        _ => "音源返回异常，请稍后重试"
    };

    internal static async Task<MusicResults> SearchAsync(MusicSource source, string query, CancellationToken cancel)
    {
        query = query.Trim();
        if (query.Length is 0 or > 100) return new(source, [], "请输入 1 至 100 个字符");
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(TimeSpan.FromSeconds(source is MusicSource.CcMixter or MusicSource.Kuwo or MusicSource.FiveSing ? 22 : 16));
        var token = timer.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            string q = Uri.EscapeDataString(query);
            IEnumerable<OnlineTrack> hits = source switch
            {
                MusicSource.NetEase => await NetEaseSearchAsync(query, token).ConfigureAwait(false),
                MusicSource.Kuwo => await KuwoSearchAsync(query, token).ConfigureAwait(false),
                MusicSource.FiveSing => await FiveSingSearchAsync(q, token).ConfigureAwait(false),
                MusicSource.Wikimedia => await CommonsAsync(q, token).ConfigureAwait(false),
                MusicSource.Audius => await AudiusSearchAsync(q, token).ConfigureAwait(false),
                MusicSource.Archive or MusicSource.FreeMusicArchive => await ArchiveAsync(source, query, token).ConfigureAwait(false),
                MusicSource.CcMixter => CcMixterTracks(await MusicHttp.TextAsync(source, $"https://ccmixter.org/api/query?f=json&search={q}&limit=9", token).ConfigureAwait(false)),
                MusicSource.Jamendo => await JamendoSearchAsync(q, token).ConfigureAwait(false),
                MusicSource.Incompetech => await IncompetechAsync(query, token).ConfigureAwait(false),
                MusicSource.ScottBuckley => await BuckleyAsync(query, token).ConfigureAwait(false),
                _ => []
            };
            var list = hits.Where(t => t.Title.Length != 0 && t.Id.Length is > 0 and <= 220
                && t.Duration is >= 0 and <= 21600 && t.Bytes is >= 0 and <= MusicHttp.MaxAudio
                && (t.Audio == "" || Uri.TryCreate(t.Audio, UriKind.Absolute, out var uri) && MusicHttp.Allowed(uri, source, true)))
                .DistinctBy(t => t.Key).OrderByDescending(t => t.CanPlay).Take(25).ToList();
            token.ThrowIfCancellationRequested();
            return new(source, list);
        }
        catch (Exception error) when (!cancel.IsCancellationRequested && error is not OutOfMemoryException)
        {
            return new(source, [], Message(error));
        }
    }

    static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text, new() { MaxDepth = 32 });
        return document.RootElement.Clone();
    }
    static JsonElement Field(this JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var field) ? field : default;
    static IEnumerable<JsonElement> ArrayItems(this JsonElement item) =>
        item.ValueKind == JsonValueKind.Array ? item.EnumerateArray() : [];
    static string Value(this JsonElement item, string name)
    {
        var value = item.Field(name);
        try { return value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString().Trim() : ""; }
        // Half of a surrogate pair in one title must not lose the other results.
        catch (InvalidOperationException) { return ""; }
    }
    static long Int(this JsonElement item, string name, long missing = 0) =>
        long.TryParse(item.Value(name), CultureInfo.InvariantCulture, out var result) ? result : missing;
    static double Seconds(string value)
    {
        double total = 0;
        foreach (string part in value.Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number)) return 0;
            total = total * 60 + number;
        }
        return double.IsFinite(total) ? total : 0;
    }
    static string Clean(string value, bool attribution = false)
    {
        string plain = WebUtility.HtmlDecode(Regex.Replace(value[..Math.Min(value.Length, 2048)], "<[^>]*>", "", RegexOptions.NonBacktracking));
        plain = Regex.Replace(plain, @"[\p{Cc}\p{Cf}\s]+", " ", RegexOptions.NonBacktracking).Trim();
        if (attribution) return value.Length > 2048 || plain.Length > 2048 ? "" : plain;
        return plain.Length <= 200 ? plain : plain[..(char.IsHighSurrogate(plain[199]) ? 199 : 200)];
    }
    static string Text(this JsonElement item, string name) => Clean(item.Value(name));
    static string Https(string value) => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + value[7..] : value;
    static bool Digits(string value) => value.Length is > 0 and <= 20 && value.All(char.IsAsciiDigit);
    // Treat unexpected restriction flags as restricted.
    static bool Restricted(this JsonElement item, string field)
    {
        var flag = item.Field(field);
        return flag.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
            JsonValueKind.String or JsonValueKind.Number => flag.ToString().Trim().ToLowerInvariant() is not ("0" or "false" or ""),
            _ => true
        };
    }
    static string Format(string ext) => ext.ToLowerInvariant() switch
    {
        "flac" => "FLAC", "wav" => "WAV", "oga" or "ogg" => "OGG", "opus" => "Opus",
        "mp3" or "mp32" => "MP3", "m4a" => "M4A", _ => ""
    };
    static string Page(string url, string domain)
        => Uri.TryCreate(Https(url), UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort
            && u.IdnHost == domain && u.UserInfo == "" && u.OriginalString.Length <= 1500 ? u.AbsoluteUri : "";

    const string CommonsApi = "https://commons.wikimedia.org/w/api.php?action=query&format=json&formatversion=2"
        + "&prop=imageinfo&iiprop=url%7Csize%7Cmime%7Csha1%7Cextmetadata"
        + "&iiextmetadatafilter=LicenseShortName%7CArtist%7CLicense%7CLicenseUrl%7CRestrictions%7CObjectName";

    static async Task<IEnumerable<OnlineTrack>> CommonsAsync(string q, CancellationToken token)
    {
        const MusicSource source = MusicSource.Wikimedia;
        const string api = CommonsApi;
        var response = Json(await MusicHttp.TextAsync(source, api + "&generator=search&gsrnamespace=6&gsrlimit=24&gsrsearch="
            + q + "%20filetype%3Aaudio", token).ConfigureAwait(false));
        if (response.Field("error").ValueKind == JsonValueKind.Object)
        {
            // The fallback index may be stale. Only accept page IDs and fetch
            // current license and file data from Commons before use.
            string site = $"https://api.openverse.org/v1/audio/?q={q}&source=wikimedia_audio&page_size=20";
            var index = Json(await MusicHttp.TextAsync(source, site, token).ConfigureAwait(false));
            var ids = index.Field("results").ArrayItems().Select(t => t.Value("foreign_landing_url").Split("curid=").Last())
                .Where(Digits).Distinct().Take(20).ToList();
            if (ids.Count == 0) throw new InvalidDataException("维基共享暂时繁忙，请重试");
            response = Json(await MusicHttp.TextAsync(source, api + "&pageids=" + string.Join("%7C", ids), token).ConfigureAwait(false));
        }
        return CommonsTracks(response);
    }

    internal static List<OnlineTrack> CommonsTracks(JsonElement response)
    {
        var results = new List<OnlineTrack>();
        foreach (var item in response.Field("query").Field("pages").ArrayItems().OrderBy(p => p.Int("index")))
        {
            var info = item.Field("imageinfo").ArrayItems().FirstOrDefault();
            var metadata = info.Field("extmetadata");
            string shortName = metadata.Field("LicenseShortName").Text("value");
            string licenseUrl = Https(metadata.Field("LicenseUrl").Value("value"));
            string artist = Clean(metadata.Field("Artist").Value("value"), true);
            bool pd = shortName == "Public domain" && metadata.Field("License").Value("value") == "pd";
            if (pd) licenseUrl = "https://creativecommons.org/publicdomain/mark/1.0/";
            string license = ReadLicense(licenseUrl);
            if (metadata.Field("Restrictions").Text("value") != "" || !PermittedCredit(license, artist)) continue;
            string format = Format(Path.GetExtension(item.Value("title")).TrimStart('.'));
            if (format.Length == 0 || info.Int("width") != 0 || info.Value("url") == "") continue;
            string title = metadata.Field("ObjectName").Text("value");
            if (title == "") title = Path.GetFileNameWithoutExtension(item.Text("title").Replace("File:", ""));
            string id = item.Value("pageid");
            string url = info.Value("url").Split('?')[0], digest = info.Value("sha1");
            if (!Digits(id) || info.Int("size") is < 4096 or > MusicHttp.MaxAudio || digest.Length != 40 || !digest.All(char.IsAsciiHexDigit)
                || !url.StartsWith("https://upload.wikimedia.org/wikipedia/commons/", StringComparison.OrdinalIgnoreCase)) continue;
            results.Add(new(MusicSource.Wikimedia, id, title, artist, "", Seconds(info.Value("duration")), format, true,
                $"https://commons.wikimedia.org/?curid={id}", license, url, info.Int("size"), digest, LicenseUrl: licenseUrl));
        }
        return results;
    }

    internal static bool PermittedCredit(string license, string artist) => license is "CC0" or "公有领域"
        || license.StartsWith("CC BY", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(artist)
            && artist.Trim().ToLowerInvariant() is not ("unknown" or "unknown artist" or "n/a" or "未知" or "佚名");

    static bool IsOpenLicense(string name) => name is "CC0" or "ZERO" or "PDM" or "MARK" or "BY" or "BY-SA" or "BY-NC" or "BY-ND"
        or "BY-NC-SA" or "BY-NC-ND";
    static string LicenseLabel(string name, string version) =>
        name switch { "ZERO" or "CC0" => "CC0", "MARK" or "PDM" => "公有领域", _ => ("CC " + name + " " + version).Trim() };

    static async Task<IEnumerable<OnlineTrack>> ArchiveAsync(MusicSource source, string query, CancellationToken token)
    {
        // Query terms are literals. Do not pass search-engine expressions through.
        string phrase = Regex.Replace(query, @"[^\p{L}\p{M}\p{N}\s]", " ", RegexOptions.NonBacktracking).Trim();
        if (phrase.Length == 0) return [];
        bool fma = source == MusicSource.FreeMusicArchive;
        string expression = $"mediatype:audio AND (title:(\"{phrase}\") OR creator:(\"{phrase}\")"
            + (fma ? $" OR subject:(\"{phrase}\")" : "") + ") AND licenseurl:(*creativecommons.org*) AND "
            + (fma ? "collection:freemusicarchive AND format:(*MP3*)" : "format:(Flac)");
        string url = "https://archive.org/advancedsearch.php?q=" + Uri.EscapeDataString(expression)
            + "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator&fl%5B%5D=licenseurl&rows=8&output=json";
        var json = Json(await MusicHttp.TextAsync(source, url, token).ConfigureAwait(false));
        var ids = json.Field("response").Field("docs").ArrayItems().Select(item => item.Value("identifier"))
            .Where(id => Regex.IsMatch(id, @"^[a-zA-Z0-9_][a-zA-Z0-9._-]{0,149}$", RegexOptions.NonBacktracking))
            .Distinct().Take(4);
        var albums = await Task.WhenAll(ids.Select(id => ArchiveFilesAsync(source, id, token))).ConfigureAwait(false);
        if (albums.Length != 0 && albums.All(a => a == null)) throw new InvalidDataException("暂时无法读取档案曲目");
        return albums.SelectMany(a => a ?? []).DistinctBy(t => t.Digest).Take(20);
    }

    internal static string ReadLicense(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IdnHost is not ("creativecommons.org" or "www.creativecommons.org")
            || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "") return "";
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool us = parts.Length == 4 && parts[3] == "us" && parts[0] == "licenses" && parts[2] == "3.0";
        if (parts.Length != 3 && !us || parts[0] is not ("licenses" or "publicdomain")) return "";
        string name = parts[1].ToUpperInvariant();
        if (!IsOpenLicense(name) || !Regex.IsMatch(parts[2], @"^(?:1\.0|2\.0|2\.5|3\.0|4\.0)$")
            || (parts[0] == "publicdomain") != (name is "ZERO" or "MARK")
            || parts[0] == "publicdomain" && parts[2] != "1.0" || name is "PDM" or "CC0") return "";
        return LicenseLabel(name, parts[2]) + (us ? " US" : "");
    }

    static async Task<List<OnlineTrack>?> ArchiveFilesAsync(MusicSource source, string id, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        JsonElement json;
        try { json = Json(await MusicHttp.TextAsync(source, "https://archive.org/metadata/" + id, timeout.Token).ConfigureAwait(false)); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidDataException or JsonException)
        { return null; }
        return ArchiveTracks(source, id, json);
    }

    internal static List<OnlineTrack> ArchiveTracks(MusicSource source, string id, JsonElement json)
    {
        var tracks = new List<OnlineTrack>();
        bool fma = source == MusicSource.FreeMusicArchive;
        var meta = json.Field("metadata");
        if (fma && meta.Value("collection") != "freemusicarchive" &&
            !meta.Field("collection").ArrayItems().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "freemusicarchive"))
            return tracks;
        string licenseUrl = Https(meta.Value("licenseurl"));
        string license = ReadLicense(licenseUrl);
        if (meta.Value("identifier") != id || license == "" || meta.Value("mediatype") != "audio"
            || json.Restricted("is_dark") || meta.Restricted("access-restricted-item") || meta.Restricted("noindex")
            || meta.Restricted("private")) return tracks;
        foreach (var f in json.Field("files").ArrayItems())
        {
            var name = f.Value("name");
            string format = Format(Path.GetExtension(name).TrimStart('.'));
            if ((fma ? f.Value("source") != "original" || format is not ("MP3" or "FLAC" or "OGG" or "WAV") : format != "FLAC") || name.Contains('/') || name.Contains('\\')
                || f.Restricted("private") || f.Restricted("access-restricted-item")
                || f.Int("size") is < 4096 or > MusicHttp.MaxAudio || f.Value("md5").Length != 32) continue;
            var url = $"https://archive.org/download/{id}/{Uri.EscapeDataString(name)}";
            string title = f.Text("title"), artist = Clean(f.Value("artist"), true);
            if (artist == "") artist = Clean(meta.Value("creator"), true);
            if (artist == "") artist = Clean(string.Join(", ", meta.Field("creator").ArrayItems()
                .Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).Distinct()), true);
            if (!PermittedCredit(license, artist) || !f.Value("md5").All(char.IsAsciiHexDigit)) continue;
            tracks.Add(new(source, id + "/" + f.Value("md5"),
                title == "" ? Clean(Path.GetFileNameWithoutExtension(name)) : title,
                artist, meta.Text("title"), Seconds(f.Value("length")),
                format, true, $"https://archive.org/details/{id}", license, url, f.Int("size"), f.Value("md5"), LicenseUrl: licenseUrl));
            if (tracks.Count == (fma ? 8 : 5)) break;
        }
        return tracks;
    }

    // Downloads can be requested hours after a search. Re-read the provider's
    // current record, and never silently substitute a new file or new credit.
    internal static async Task RecheckAsync(OnlineTrack track, CancellationToken cancel)
    {
        if (DynamicSource(track.Source))
        {
            ValidateDynamic(track, true);
            // These providers issue expiring addresses. Recheck their current
            // entry and obtain the media in the same operation in OpenAsync.
            return;
        }
        _ = Resolve(track, true);
        var source = track.Source;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(TimeSpan.FromSeconds(source is MusicSource.CcMixter or MusicSource.Kuwo or MusicSource.FiveSing ? 22 : 16));
        List<OnlineTrack>? current = null;
        if (track.Source == MusicSource.Wikimedia && Digits(track.Id))
        {
            string json = await MusicHttp.TextAsync(track.Source, CommonsApi + "&pageids=" + track.Id, timer.Token).ConfigureAwait(false);
            current = CommonsTracks(Json(json));
        }
        else if (track.Source is MusicSource.Archive or MusicSource.FreeMusicArchive)
        {
            string id = track.Id.Split('/')[0];
            if (Regex.IsMatch(id, @"^[a-zA-Z0-9_][a-zA-Z0-9._-]{0,149}$", RegexOptions.NonBacktracking))
                current = await ArchiveFilesAsync(source, id, timer.Token).ConfigureAwait(false);
        }
        else if (source == MusicSource.CcMixter)
            current = CcMixterTracks(await MusicHttp.TextAsync(source, CcRecord(track.Id), timer.Token).ConfigureAwait(false)).ToList();
        else if (source == MusicSource.Jamendo && Guid.TryParseExact(track.RecordId, "D", out _))
            current = JamendoTracks([Json(await MusicHttp.TextAsync(source, $"https://api.openverse.org/v1/audio/{track.RecordId}/", timer.Token).ConfigureAwait(false))]).ToList();
        else if (source == MusicSource.Incompetech)
            current = await IncompetechAsync("", timer.Token, track.Id).ConfigureAwait(false);
        else if (source == MusicSource.ScottBuckley && Digits(track.Id))
            current = await BuckleyAsync("", timer.Token, track.Id).ConfigureAwait(false);
        else if (source == MusicSource.Audius)
        {
            var detail = Json(await MusicHttp.TextAsync(source, $"https://api.audius.co/v1/tracks/{track.Id}?app_name=HARMOVUE", timer.Token).ConfigureAwait(false));
            current = AudiusTracks([detail.Field("data")]).ToList();
        }
        var record = current?.FirstOrDefault(t => t.Key == track.Key);
        if (record == null || record.Origin != track.Origin || !record.Download)
            throw new InvalidDataException("来源或下载权限已变化，请重新搜索。");
        if (record.Audio != track.Audio || record.Bytes != track.Bytes || record.Digest != track.Digest || record.Format != track.Format
            || record.SaveFormat != track.SaveFormat || record.RecordId != track.RecordId || Math.Abs(record.Duration - track.Duration) > 1)
            throw new InvalidDataException("来源文件已变更，完整性校验失败，请重新搜索。");
    }

    internal static AudioTarget Resolve(OnlineTrack track, bool download)
    {
        if (!track.CanPlay || download && !track.Download) throw new InvalidDataException("来源未开放这项操作。");
        if (track.Source == MusicSource.Audius)
        {
            if (!AudiusId(track.Id) || download && (track.OriginalFormat == "" || !track.Origin.Valid() || track.Duration <= 0
                || track.RecordId.Length is 0 or > 128 || !track.RecordId.All(char.IsAsciiLetterOrDigit)))
                throw new InvalidDataException("作者未开放原文件下载。");
            string action = download ? "download" : "stream";
            return new(new Uri($"https://api.audius.co/v1/tracks/{track.Id}/{action}?app_name=HARMOVUE"), Duration: track.Duration);
        }
        if (!track.Origin.Valid() || !Uri.TryCreate(track.Audio, UriKind.Absolute, out var uri)
            || !MusicHttp.Allowed(uri, track.Source, true))
            throw new InvalidDataException("来源或许可信息不完整，无法读取录音。");
        if (track.Source == MusicSource.Jamendo)
        {
            if (!Guid.TryParseExact(track.RecordId, "D", out _) || track.Duration <= 0 ||
                uri.AbsoluteUri != JamendoAudio(track.Id))
                throw new InvalidDataException("曲目与文件信息不符。");
            return new(download ? new Uri(JamendoFile(track.Id)) : uri, Duration: track.Duration);
        }
        if (track.Source is MusicSource.Incompetech or MusicSource.ScottBuckley && track.Duration > 0 && track.Format == "MP3")
            return new(uri, track.Bytes, Duration: track.Duration);
        int digestLength = track.Source is MusicSource.Archive or MusicSource.FreeMusicArchive ? 32 : 40;
        if (track.Source is not (MusicSource.Wikimedia or MusicSource.Archive or MusicSource.FreeMusicArchive or MusicSource.CcMixter)
            || track.Bytes is < 4096 or > MusicHttp.MaxAudio || track.Digest.Length != digestLength || !track.Digest.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("缺少文件校验信息。");
        return new(uri, track.Bytes, track.Digest, track.Duration);
    }
}
