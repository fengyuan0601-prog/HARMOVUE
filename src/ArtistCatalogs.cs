// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal static partial class OnlineMusic
{
    const string ByFour = "https://creativecommons.org/licenses/by/4.0/";
    const string IncompetechRoot = "https://incompetech.com/music/royalty-free/";
    const string BuckleyRoot = "https://www.scottbuckley.com.au/library/";
    const string BuckleyPosts = BuckleyRoot + "wp-json/wp/v2/posts";
    const string BuckleyFields = "_fields=id,title,link,content,slug";
    static readonly SemaphoreSlim catalogLock = new(1);
    static List<OnlineTrack>? incompetechRows;
    static long catalogExpires;

    // The artist publishes a single JSON catalogue. Search it in memory and
    // do not send keywords to the artist's server. Re-read before saving.
    static async Task<List<OnlineTrack>> IncompetechAsync(string query, CancellationToken token, string? id = null)
    {
        List<OnlineTrack> all;
        await catalogLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (id != null || incompetechRows == null || Environment.TickCount64 >= catalogExpires)
            {
                string json = await MusicHttp.TextAsync(MusicSource.Incompetech, IncompetechRoot + "pieces.json", token).ConfigureAwait(false);
                if (id != null)
                {
                    string release = await MusicHttp.TextAsync(MusicSource.Incompetech,
                        "https://incompetech.com/agent-section/", token).ConfigureAwait(false);
                    if (!release.Contains(ByFour, StringComparison.Ordinal)) return [];
                }
                incompetechRows = IncompetechTracks(json).ToList();
                catalogExpires = Environment.TickCount64 + 30 * 60000;
            }
            all = incompetechRows;
        }
        finally { catalogLock.Release(); }
        if (id != null) return all.Where(t => t.Id == id).ToList();
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return all.Where(t => terms.All(word => (t.Label + " " + t.Album).Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => t.Title.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(t => t.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
    }

    internal static IEnumerable<OnlineTrack> IncompetechTracks(string json)
    {
        foreach (var item in Json(json).ArrayItems())
        {
            string id = item.Value("isrc"), file = item.Value("filename"), title = item.Text("title");
            if (!Regex.IsMatch(id, @"\A[A-Z]{2}[A-Z0-9]{3}[0-9]{7}\z", RegexOptions.NonBacktracking)
                || title == "" || file.Length > 220 || !file.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                || file.IndexOfAny(['/', '\\', '%', '?', '#']) >= 0 || file.Any(char.IsControl)) continue;
            double length = Seconds(item.Value("length"));
            if (length < 1) continue;
            string album = item.Text("collection");
            if (album == "") album = item.Text("instruments");
            yield return new(MusicSource.Incompetech, id, title, "Kevin MacLeod", album, length, "MP3", true,
                IncompetechRoot + "music.html?isrc=" + id, ReadLicense(ByFour),
                IncompetechRoot + "mp3-royaltyfree/" + Uri.EscapeDataString(file), LicenseUrl: ByFour);
        }
    }

    // A post can link a full mix plus stems, a preview or a third-party
    // platform. Match its own MP3 download to WordPress attachment metadata.
    static async Task<List<OnlineTrack>> BuckleyAsync(string query, CancellationToken token, string? id = null)
    {
        string url = id != null ? $"{BuckleyPosts}/{id}?{BuckleyFields}"
            : $"{BuckleyPosts}?search={Uri.EscapeDataString(query)}&per_page=12&{BuckleyFields}";
        var json = Json(await MusicHttp.TextAsync(MusicSource.ScottBuckley, url, token).ConfigureAwait(false));
        var posts = (id != null ? new[] { json }.AsEnumerable() : json.ArrayItems())
            .Where(p => Digits(p.Value("id"))).Take(12).ToArray();
        if (posts.Length == 0) return [];
        string ids = string.Join(",", posts.Select(p => p.Value("id")));
        string media = BuckleyRoot + "wp-json/wp/v2/media?media_type=audio&_fields=source_url,media_details&per_page=50&parent=" + ids;
        var attachments = Json(await MusicHttp.TextAsync(MusicSource.ScottBuckley, media, token).ConfigureAwait(false));
        return BuckleyTracks(posts, attachments).ToList();
    }

    internal static IEnumerable<OnlineTrack> BuckleyTracks(IEnumerable<JsonElement> posts, JsonElement attachments)
    {
        foreach (var post in posts)
        {
            string page = post.Value("link"), id = post.Value("id"), title = post.Field("title").Text("rendered");
            string body = post.Field("content").Value("rendered");
            if (!Digits(id) || title == "" || !Regex.IsMatch(page, @"\Ahttps://www\.scottbuckley\.com\.au/library/[a-z0-9-]+/\z", RegexOptions.NonBacktracking)
                || !Regex.IsMatch(body, @"href=""https?://creativecommons\.org/licenses/by/4\.0/""\s+rel=""license""", RegexOptions.NonBacktracking)) continue;
            var link = Regex.Match(body, @"<a\s+href=""(https://www\.scottbuckley\.com\.au/library/wp-content/uploads/[0-9]{4}/[0-9]{2}/[a-zA-Z0-9_.%-]+\.mp3)""\s+download[^>]*>[^<]*MP3", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
            if (!link.Success) continue;
            string file = link.Groups[1].Value;
            var info = attachments.ArrayItems().FirstOrDefault(m => m.Value("source_url") == file).Field("media_details");
            if (info.Value("dataformat") != "mp3" || info.Int("length") <= 0 || info.Int("filesize") is < 4096 or > MusicHttp.MaxAudio) continue;
            yield return new(MusicSource.ScottBuckley, id, title, "Scott Buckley", "", info.Int("length"), "MP3", true,
                page, ReadLicense(ByFour), file, info.Int("filesize"), LicenseUrl: ByFour);
        }
    }
}
