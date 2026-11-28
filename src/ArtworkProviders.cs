// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal sealed class ArtworkProviders
{
    sealed record Link(Uri Image, ArtworkCredit Credit);
    static readonly Uri wikidata = new("https://www.wikidata.org/w/api.php");
    static readonly Uri commons = new("https://commons.wikimedia.org/w/api.php");
    static readonly HttpClient client = CreateClient();
    static readonly SemaphoreSlim requests = new(1, 1);
    static readonly Dictionary<string, DateTimeOffset> retryAt = new(StringComparer.OrdinalIgnoreCase);
    static DateTimeOffset nextMusicBrainz;
    internal const int MaximumImageBytes = 4 * 1024 * 1024;

    static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false, AllowAutoRedirect = false, MaxConnectionsPerServer = 1,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        });
        string version = typeof(ArtworkProviders).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"HARMOVUE/{version} (+https://github.com/fengyuan0601-prog/HARMOVUE)");
        return http;
    }

    public async Task<ArtworkImage?> FindAsync(ArtworkQuery query, CancellationToken cancel)
    {
        Link? link = query.Video ? await Video(query, cancel) : await Album(query, cancel);
        if (link == null) return null;
        byte[]? bytes = await Fetch(link.Image, image: true, cancel);
        return bytes == null ? null : new ArtworkImage(bytes, link.Credit);
    }

    static Uri Query(Uri endpoint, params (string Key, string Value)[] parameters) => new UriBuilder(endpoint)
    {
        Query = string.Join('&', parameters.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)))
    }.Uri;

    static JsonNode? Field(JsonNode? node, string key) => node is JsonObject obj ? obj[key] : null;
    static string Value(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var data) ? data : "";
    static string Text(JsonNode? node, string key) => Value(Field(node, key));
    static IEnumerable<JsonNode?> Rows(JsonNode? node) => node is JsonArray rows ? rows : [];
    static IEnumerable<JsonNode?> Claims(JsonNode? node, string key) => Rows(Field(Field(node, "claims"), key))
        .Select(claim => Field(Field(Field(claim, "mainsnak"), "datavalue"), "value"));
    static bool EntityId(string id) => id.Length is > 1 and < 18 && id[0] == 'Q' && id[1..].All(char.IsAsciiDigit);
    static bool Same(string a, string b) => ArtworkQuery.Same(a, b);
    static int Year(string date)
    {
        var text = date.AsSpan().TrimStart('+');
        return text.Length >= 4 && int.TryParse(text[..4], NumberStyles.None, CultureInfo.InvariantCulture, out int year) ? year : 0;
    }

    static async Task<JsonNode?> Json(Uri uri, CancellationToken cancel)
    {
        var bytes = await Fetch(uri, image: false, cancel);
        return bytes == null ? null : JsonNode.Parse(bytes);
    }

    static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static async Task<Link?> Album(ArtworkQuery query, CancellationToken cancel)
    {
        HttpRequestException? unavailable = null;
        try
        {
            var result = await Json(Query(new("https://musicbrainz.org/ws/2/release-group"),
                ("query", $"releasegroup:{Quote(query.Title)} AND artist:{Quote(query.Artist)}"), ("fmt", "json"), ("limit", "12")), cancel);
            var choices = Rows(Field(result, "release-groups"))
                .Where(row => Same(Text(row, "title"), query.Title))
                .Where(row => Same(string.Join(" / ", Rows(Field(row, "artist-credit")).Select(credit => Text(credit, "name"))), query.Artist))
                .Where(row => query.Year == 0 || Year(Text(row, "first-release-date")) == query.Year)
                .Select(row => Text(row, "id")).Where(id => Guid.TryParseExact(id, "D", out _)).Distinct().Take(2).ToArray();
            if (choices.Length == 1) return ArchiveCover(choices[0]);
        }
        catch (HttpRequestException error) { unavailable = error; }

        // Wikidata's album-to-release-group mapping also works when the
        // MusicBrainz search endpoint is rate limited or unavailable.
        var entities = await WikiMatches(query, cancel);
        var albums = entities.Select(entity => (Entity: entity, Groups: Claims(entity, "P436").Select(Value)
            .Where(id => Guid.TryParseExact(id, "D", out _)).Distinct().ToArray())).Where(item => item.Groups.Length == 1).ToArray();
        var artists = albums.SelectMany(album => Claims(album.Entity, "P175")).Select(row => Text(row, "id"))
            .Where(EntityId).Distinct().Take(30).ToArray();
        if (artists.Length > 0)
        {
            var labels = Field(await Json(Query(wikidata, ("action", "wbgetentities"), ("format", "json"),
                ("ids", string.Join('|', artists)), ("props", "labels|aliases"), ("languages", "en|zh|ja|ko")), cancel), "entities");
            var matches = albums.Where(album => (query.Year == 0 || Claims(album.Entity, "P577").Any(date => Year(Text(date, "time")) == query.Year))
                && Claims(album.Entity, "P175").Any(artist => HasName(Field(labels, Text(artist, "id")), query.Artist)))
                .Select(album => album.Groups[0]).Distinct().Take(2).ToArray();
            if (matches.Length == 1) return ArchiveCover(matches[0]);
        }
        if (unavailable != null) throw unavailable;
        return null;
    }

    static Link ArchiveCover(string id) => new(new Uri($"https://coverartarchive.org/release-group/{id}/front-500"),
        new("MusicBrainz / Cover Art Archive", $"https://musicbrainz.org/release-group/{id}", "", ""));

    static bool HasName(JsonNode? entity, string name) =>
        Field(entity, "labels") is JsonObject labels && labels.Any(item => Same(Text(item.Value, "value"), name))
        || Field(entity, "aliases") is JsonObject aliases && aliases.Any(item => Rows(item.Value).Any(alias => Same(Text(alias, "value"), name)));

    static async Task<JsonNode?[]> WikiMatches(ArtworkQuery query, CancellationToken cancel)
    {
        string language = query.Title.Any(c => c is >= '\u3040' and <= '\u30ff') ? "ja"
            : query.Title.Any(c => c is >= '\uac00' and <= '\ud7af') ? "ko"
            : query.Title.Any(c => c is >= '\u3400' and <= '\u9fff') ? "zh" : "en";
        var search = await Json(Query(wikidata, ("action", "wbsearchentities"), ("search", query.Title),
            ("language", language), ("format", "json"), ("limit", "18")), cancel);
        var ids = Rows(Field(search, "search")).Where(row => Same(Text(row, "label"), query.Title) || Same(Text(Field(row, "match"), "text"), query.Title))
            .Select(row => Text(row, "id")).Where(EntityId).Distinct().ToArray();
        if (ids.Length == 0) return [];
        var entities = Field(await Json(Query(wikidata, ("action", "wbgetentities"), ("format", "json"),
            ("ids", string.Join('|', ids)), ("props", "claims")), cancel), "entities");
        return ids.Select(id => Field(entities, id)).ToArray();
    }

    static async Task<Link?> Video(ArtworkQuery query, CancellationToken cancel)
    {
        if (!query.Series)
        {
            var entities = await WikiMatches(query, cancel);
            var films = entities.Where(entity => Claims(entity, "P31").Any(kind => Text(kind, "id") is "Q11424" or "Q24869" or "Q202866" or "Q24862" or "Q506240"))
                .Where(entity => query.Year == 0 || Claims(entity, "P577").Any(date => Year(Text(date, "time")) == query.Year)).Take(2).ToArray();
            if (films.Length > 1) return null;
            if (films.Length == 1)
            {
                string file = Claims(films[0], "P18").Select(Value).FirstOrDefault(name => name.Length > 0) ?? "";
                return file.Length == 0 ? null : await CommonsCover(file, cancel);
            }
        }
        var response = await Json(Query(new("https://api.tvmaze.com/search/shows"), ("q", query.Title)), cancel);
        var shows = Rows(response).Select(row => Field(row, "show"))
            .Where(show => Same(Text(show, "name"), query.Title) && (query.Year == 0 || Year(Text(show, "premiered")) == query.Year)).Take(2).ToArray();
        if (shows.Length != 1 || !Uri.TryCreate(Text(Field(shows[0], "image"), "medium"), UriKind.Absolute, out var image)
            || !Uri.TryCreate(Text(shows[0], "url"), UriKind.Absolute, out var source) || source.Scheme != "https" || source.Host != "www.tvmaze.com") return null;
        return new Link(image, new("TVmaze", source.AbsoluteUri, "CC BY-SA", ""));
    }

    static async Task<Link?> CommonsCover(string file, CancellationToken cancel)
    {
        var response = await Json(Query(commons, ("action", "query"), ("format", "json"), ("titles", "File:" + file),
            ("prop", "imageinfo"), ("iiprop", "url|extmetadata"), ("iiurlwidth", "500")), cancel);
        var pages = Field(Field(response, "query"), "pages") as JsonObject;
        var info = pages?.SelectMany(page => Rows(Field(page.Value, "imageinfo"))).FirstOrDefault();
        var metadata = Field(info, "extmetadata");
        string license = Text(Field(metadata, "LicenseShortName"), "value");
        if (!license.StartsWith("CC BY", StringComparison.OrdinalIgnoreCase) && license is not ("Public domain" or "CC0")) return null;
        if (!Uri.TryCreate(Text(info, "thumburl"), UriKind.Absolute, out var image)
            || !Uri.TryCreate(Text(info, "descriptionurl"), UriKind.Absolute, out var source)
            || source.Scheme != "https" || source.Host != "commons.wikimedia.org") return null;
        string author = WebUtility.HtmlDecode(Regex.Replace(Text(Field(metadata, "Artist"), "value"), "<[^>]*>", "", RegexOptions.None, TimeSpan.FromMilliseconds(100)));
        return new Link(new UriBuilder(image) { Query = "" }.Uri, new("Wikimedia Commons", source.AbsoluteUri, license, new string(author.Take(300).ToArray())));
    }

    static bool Permitted(Uri uri, bool image)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        string host = uri.IdnHost;
        return image ? host is "coverartarchive.org" or "archive.org" or "static.tvmaze.com" or "upload.wikimedia.org" or "thumb.wikimedia.org"
            || host.EndsWith(".archive.org", StringComparison.Ordinal) : host is "musicbrainz.org" or "www.wikidata.org" or "commons.wikimedia.org" or "api.tvmaze.com";
    }

    static async Task<byte[]?> Fetch(Uri uri, bool image, CancellationToken cancel)
    {
        int limit = image ? MaximumImageBytes : 1024 * 1024;
        await requests.WaitAsync(cancel);
        try
        {
            for (int redirects = 0; redirects <= 4; redirects++)
            {
                if (!Permitted(uri, image)) throw new HttpRequestException("封面来源地址超出允许范围。");
                var now = DateTimeOffset.UtcNow;
                if (retryAt.TryGetValue(uri.Host, out var retry) && retry > now) throw new HttpRequestException("封面服务正在限流。");
                if (uri.Host == "musicbrainz.org")
                {
                    if (nextMusicBrainz > now) await Task.Delay(nextMusicBrainz - now, cancel);
                    nextMusicBrainz = DateTimeOffset.UtcNow.AddMilliseconds(1100);
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.ParseAdd(image ? "image/jpeg,image/png" : "application/json");
                using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
                if ((int)reply.StatusCode is >= 300 and < 400 && reply.Headers.Location is { } location)
                {
                    uri = new Uri(uri, location);
                    continue;
                }
                if (reply.StatusCode == HttpStatusCode.NotFound) return null;
                if (reply.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var header = reply.Headers.RetryAfter;
                    retryAt[uri.Host] = header?.Date ?? DateTimeOffset.UtcNow + (header?.Delta ?? TimeSpan.FromSeconds(30));
                }
                reply.EnsureSuccessStatusCode();
                string? mediaType = reply.Content.Headers.ContentType?.MediaType;
                if (image ? mediaType is not ("image/jpeg" or "image/png") : mediaType != "application/json") return null;
                if (reply.Content.Headers.ContentLength > limit) return null;
                using var output = new MemoryStream();
                using var input = await reply.Content.ReadAsStreamAsync(cancel);
                byte[] buffer = new byte[16 * 1024];
                int count;
                while ((count = await input.ReadAsync(buffer, cancel)) != 0)
                {
                    if (output.Length + count > limit) return null;
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
            return null;
        }
        finally { requests.Release(); }
    }
}
