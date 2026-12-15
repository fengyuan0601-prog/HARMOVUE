// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text.Json;

namespace LocalMedia;

internal static partial class OnlineMusic
{
    internal const string ArtistDownload = "作者开放下载";

    internal static bool AudiusId(string id) => id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit);
    static async Task<IEnumerable<OnlineTrack>> AudiusSearchAsync(string q, CancellationToken token)
    {
        // The general search ranks popular streams first. The second view also
        // finds releases with an explicit artist-provided file. Stems alone,
        // followers-only files and streams are not a grant to save the song.
        async Task<List<OnlineTrack>> Find(bool downloads)
        {
            string url = $"https://api.audius.co/v1/tracks/search?query={q}&limit=20&app_name=HARMOVUE";
            if (downloads) url += "&has_downloads=true";
            var text = await MusicHttp.TextAsync(MusicSource.Audius, url, token).ConfigureAwait(false);
            return Audius(text).Where(t => !downloads || t.Download).ToList();
        }
        var popular = Find(false);
        var files = Find(true);
        try { await Task.WhenAll(popular, files).ConfigureAwait(false); }
        catch (Exception ex) when (!token.IsCancellationRequested && (popular.IsCompletedSuccessfully || files.IsCompletedSuccessfully)
            && ex is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException) { }
        token.ThrowIfCancellationRequested();
        List<OnlineTrack> a = popular.IsCompletedSuccessfully ? popular.Result : [];
        List<OnlineTrack> b = files.IsCompletedSuccessfully ? files.Result : [];
        return a.Take(6).Concat(b.Take(10)).Concat(a.Skip(6)).Concat(b.Skip(10));
    }

    internal static IEnumerable<OnlineTrack> Audius(string text) => AudiusTracks(Json(text).Field("data").ArrayItems());

    static IEnumerable<OnlineTrack> AudiusTracks(IEnumerable<JsonElement> items)
    {
        foreach (var t in items)
        {
            string id = t.Value("id");
            if (!AudiusId(id) || !t.Value("permalink").StartsWith('/') || t.Field("is_streamable").ValueKind != JsonValueKind.True
                || t.Field("is_stream_gated").ValueKind != JsonValueKind.False || t.Field("access").Field("stream").ValueKind == JsonValueKind.False
                || t.Field("is_available").ValueKind == JsonValueKind.False) continue;
            string page = Page("https://audius.co/" + t.Value("permalink").TrimStart('/'), "audius.co");
            if (page == "" || t.Restricted("is_delete") || t.Restricted("is_unlisted") || t.Restricted("is_removed")
                || t.Restricted("is_private") || t.Restricted("is_blocked")) continue;
            string original = Format(Path.GetExtension(t.Value("orig_filename")).TrimStart('.'));
            string artist = Clean(t.Field("user").Value("name"), true);
            string identity = t.Value("orig_file_cid");
            bool download = original != "" && artist != "" && t.Int("duration") > 0
                && identity.Length is > 0 and <= 128 && identity.All(char.IsAsciiLetterOrDigit)
                && t.Field("is_downloadable").ValueKind == JsonValueKind.True
                && t.Field("is_download_gated").ValueKind == JsonValueKind.False
                && t.Field("download_conditions").ValueKind == JsonValueKind.Null
                && t.Field("access").Field("download").ValueKind == JsonValueKind.True
                && Uri.TryCreate(t.Field("download").Value("url"), UriKind.Absolute, out var url)
                && MusicHttp.Allowed(url, MusicSource.Audius, true) && url.AbsolutePath == "/tracks/cidstream/" + identity;
            // Signed addresses are intentionally not retained. Only the public
            // track id is sent to the official /download endpoint on demand.
            var track = new OnlineTrack(MusicSource.Audius, id, t.Text("title"), artist, "", t.Int("duration"),
                "MP3", download, page, download ? ArtistDownload : "仅限在线播放", Artwork: t.Field("artwork").Value("480x480"),
                OriginalFormat: download ? original : "", RecordId: download ? identity : "");
            if (download && !track.Origin.Valid())
                track = track with { Download = false, License = "仅限在线播放", OriginalFormat = "", RecordId = "" };
            yield return track;
        }
    }

    static string JamendoAudio(string id) => $"https://prod-1.storage.jamendo.com/?trackid={id}&format=mp32";
    static string JamendoFile(string id) => $"https://prod-1.storage.jamendo.com/download/track/{id}/mp32/";

    static async Task<IEnumerable<OnlineTrack>> JamendoSearchAsync(string query, CancellationToken token)
    {
        string url = $"https://api.openverse.org/v1/audio/?source=jamendo&q={query}&page_size=18";
        var json = Json(await MusicHttp.TextAsync(MusicSource.Jamendo, url, token).ConfigureAwait(false));
        return JamendoTracks(json.Field("results").ArrayItems());
    }

    internal static IEnumerable<OnlineTrack> JamendoTracks(IEnumerable<JsonElement> rows)
    {
        foreach (var t in rows)
        {
            string page = Page(t.Value("foreign_landing_url"), "www.jamendo.com");
            string id = page.Split('/').Last();
            string url = t.Value("url"), record = t.Value("id");
            if (t.Value("source") != "jamendo" || t.Value("provider") != "jamendo" || !Guid.TryParseExact(record, "D", out _)
                || !Digits(id) || page != $"https://www.jamendo.com/track/{id}" || url != JamendoAudio(id)
                || t.Int("duration") <= 0 || t.Restricted("mature")) continue;
            string credit = Clean(t.Value("creator"), true);
            string licenseUrl = Https(t.Value("license_url"));
            string license = ReadLicense(licenseUrl);
            if (!PermittedCredit(license, credit)
                || license != LicenseLabel(t.Value("license").ToUpperInvariant(), t.Value("license_version"))) continue;
            // The Openverse Jamendo importer removes download-disabled rows
            // after ingestion. The public API does not normally expose that
            // flag. Require an explicit attachment again at transfer time.
            bool available = t.Field("audiodownload_allowed").ValueKind is JsonValueKind.Undefined or JsonValueKind.True;
            yield return new(MusicSource.Jamendo, id, t.Text("title"), credit, "", t.Int("duration") / 1000d,
                "MP3", available, page, license, url, LicenseUrl: licenseUrl, RecordId: record);
        }
    }

    internal static string CcRecord(string id) => "https://ccmixter.org/api/query?f=json&ids=" + id.Split('/')[0] + "&limit=1";

    internal static IEnumerable<OnlineTrack> CcMixterTracks(string text)
    {
        foreach (var item in Json(text).ArrayItems())
        {
            string id = item.Value("upload_id");
            string page = Page(item.Value("file_page_url"), "ccmixter.org");
            string artist = Clean(item.Value("user_name"), true);
            string licenseUrl = Https(item.Value("license_url"));
            string license = ReadLicense(licenseUrl);
            if (!Digits(id) || !PermittedCredit(license, artist) || !page.EndsWith("/" + id, StringComparison.Ordinal)) continue;
            // Additional FLAC files on an upload are often individual stems.
            // Keep the primary mix instead of silently replacing it with a stem.
            foreach (var file in item.Field("files").ArrayItems().OrderBy(f => f.Int("file_order")).Take(1))
            {
                var info = file.Field("file_format_info");
                string url = Https(file.Value("download_url"));
                string part = file.Value("file_id");
                string format = Format(info.Value("default-ext"));
                string sha1 = Base32Sha1(file.Field("file_extra").Value("sha1"));
                if (!Digits(part) || file.Value("file_upload") != id || file.Restricted("file_is_remote") ||
                    info.Value("media-type") != "audio" || format.Length == 0 || sha1 == "" ||
                    file.Int("file_rawsize") is < 4096 or > MusicHttp.MaxAudio ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !MusicHttp.Allowed(uri, MusicSource.CcMixter, true)
                    || Format(Path.GetExtension(uri.AbsolutePath).TrimStart('.')) != format) continue;
                var track = new OnlineTrack(MusicSource.CcMixter, id + "/" + part, item.Text("upload_name"), artist, "",
                    Seconds(info.Value("ps")), format, true, page, license, url, file.Int("file_rawsize"), sha1, LicenseUrl: licenseUrl);
                if (track.Origin.Valid()) { yield return track; break; }
            }
        }
    }

    // ccHost reports its SHA-1 as 32 unpadded RFC 4648 base32 characters.
    internal static string Base32Sha1(string encoded)
    {
        if (encoded.Length != 32) return "";
        Span<byte> bytes = stackalloc byte[20];
        int bits = 0, value = 0, index = 0;
        foreach (char c in encoded)
        {
            int digit = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c);
            if (digit < 0) return "";
            value = (value << 5) | digit;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes[index++] = (byte)(value >> bits);
                value &= (1 << bits) - 1;
            }
        }
        return Convert.ToHexString(bytes);
    }
}
