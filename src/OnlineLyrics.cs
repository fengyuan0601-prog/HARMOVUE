// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace LocalMedia;

internal sealed record LyricsMatch(string Title, string Artist, string Album, double Duration, SavedLyrics Lyrics)
{
    public override string ToString()
    {
        string duration = Duration > 0 ? " · " + TimeSpan.FromSeconds(Duration).ToString(Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
        string album = Album.Length > 0 ? " · " + Album : "";
        return $"{Title} · {Artist}{album}{duration} · {(Lyrics.Timed ? "同步" : "纯文本")}";
    }
}

internal sealed class LyricsServiceException(string message) : Exception(message);

internal sealed class OnlineLyrics(HttpClient http)
{
    internal const int QueryLength = 160;
    const int MaxResponseBytes = 4 * 1024 * 1024;
    static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    static readonly Uri endpoint = new("https://lrclib.net/api/search");
    readonly SemaphoreSlim slot = new(1, 1);
    DateTimeOffset retryAfter;
    DateTimeOffset lastRequest;

    public static OnlineLyrics Shared { get; } = new(CreateClient());

    static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        });
        string version = typeof(OnlineLyrics).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"HARMOVUE/{version} (+https://github.com/fengyuan0601-prog/HARMOVUE)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    sealed record Result(string? TrackName, string? Name, string? ArtistName, string? AlbumName, double Duration,
        bool Instrumental, string? PlainLyrics, string? SyncedLyrics);

    public async Task<IReadOnlyList<LyricsMatch>> SearchAsync(string title, string artist, string album, double duration, CancellationToken cancel)
    {
        title = title.Trim();
        artist = artist.Trim();
        if (title.Length is 0 or > QueryLength || artist.Length > QueryLength)
            throw new LyricsServiceException("请输入有效的歌名和歌手。");

        // Only the two editable search fields leave the computer. Album and
        // length refine the result order locally.
        var query = new UriBuilder(endpoint) { Query = "track_name=" + Uri.EscapeDataString(title)
            + (artist.Length == 0 ? "" : "&artist_name=" + Uri.EscapeDataString(artist)) }.Uri;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        await slot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now < retryAfter) throw new LyricsServiceException("歌词服务请求较多，请稍后重试。");
            var delay = lastRequest.AddMilliseconds(350) - now;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false);
            lastRequest = DateTimeOffset.UtcNow;
            using var reply = await http.GetAsync(query, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (reply.StatusCode == HttpStatusCode.TooManyRequests || reply.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                var header = reply.Headers.RetryAfter;
                retryAfter = (header?.Date ?? DateTimeOffset.UtcNow + (header?.Delta ?? TimeSpan.FromSeconds(10))) + TimeSpan.FromMilliseconds(Random.Shared.Next(150, 450));
                throw new LyricsServiceException("歌词服务繁忙，请稍后重试。");
            }
            if (!reply.IsSuccessStatusCode || !string.Equals(reply.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw new LyricsServiceException("暂时无法读取歌词，请稍后重试。");

            using var input = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int count;
            while ((count = await input.ReadAsync(chunk, token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > MaxResponseBytes) throw new LyricsServiceException("返回的歌词过多，请缩小搜索范围。");
                buffer.Write(chunk, 0, count);
            }
            var results = JsonSerializer.Deserialize<Result[]>(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), json) ?? [];
            return results.Take(20).Select(ToMatch).OfType<LyricsMatch>()
                .OrderByDescending(m => Same(m.Title, title))
                .ThenByDescending(m => artist.Length > 0 && Same(m.Artist, artist))
                .ThenByDescending(m => !string.IsNullOrWhiteSpace(album) && Same(m.Album, album))
                .ThenBy(m => duration > 0 && m.Duration > 0 ? Math.Abs(m.Duration - duration) : double.MaxValue)
                .ThenByDescending(m => m.Lyrics.Timed).ToArray();
        }
        finally { slot.Release(); }
    }

    static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
    static string OneLine(string? text) => text == null ? "" : string.Concat(text.Take(160).Select(c => char.IsControl(c) ? ' ' : c)).Trim();

    static LyricsMatch? ToMatch(Result? result)
    {
        if (result == null || result.Instrumental) return null;
        var synced = new SavedLyrics(result.SyncedLyrics?.Trim() ?? "", true);
        var plain = new SavedLyrics(result.PlainLyrics?.Trim() ?? "", false);
        var lyrics = synced.IsValid() ? synced : plain;
        if (!lyrics.IsValid()) return null;
        string title = OneLine(result.TrackName ?? result.Name);
        if (title.Length == 0) return null;
        string artist = OneLine(result.ArtistName);
        double duration = double.IsFinite(result.Duration) ? Math.Clamp(result.Duration, 0, 86_400) : 0;
        return new LyricsMatch(title, artist.Length > 0 ? artist : "未知歌手", OneLine(result.AlbumName), duration, lyrics);
    }
}
