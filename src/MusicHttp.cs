// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

// A closed set of catalogue and media hosts. An API result never grants access
// to an arbitrary URL. Resolve once per new connection, then dial that address.
internal static class MusicHttp
{
    internal const long MaxAudio = 384L * 1024 * 1024;
    internal const int MaxText = 2 * 1024 * 1024;
    // Only opt in for metadata. Keep original on-the-wire audio lengths,
    // range offsets, hashes and the image reader's limits unchanged.
    static readonly HttpClient client = CreateClient(DecompressionMethods.None);
    static readonly HttpClient queries = CreateClient(DecompressionMethods.GZip);
    static HttpClient CreateClient(DecompressionMethods compression) => new(new SocketsHttpHandler
    {
        AutomaticDecompression = compression,
        UseCookies = false, AllowAutoRedirect = false, UseProxy = false,
        MaxResponseHeadersLength = 192, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        MaxConnectionsPerServer = 6, ConnectCallback = Connect
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        var b = address.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 2)
                && !(b[0] == 0x20 && b[1] == 1 && (b[2] < 2 || b[2] == 13 && b[3] == 184));
        return b[0] is not (0 or 10 or 127 or >= 224)
            && !(b[0] == 100 && b[1] is >= 64 and < 128)
            && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && (b[1] == 168 || b[1] == 0 || b[1] == 88 && b[2] == 99))
            && !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100))
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var end = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(end.Host, token).ConfigureAwait(false);
        foreach (var address in addresses.Where(PublicAddress).OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork))
        {
            token.ThrowIfCancellationRequested();
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, end.Port, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("音乐源暂时无法连接。");
    }

    internal static bool Allowed(Uri uri, MusicSource source, bool media, bool artwork = false)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.HostNameType != UriHostNameType.Dns || uri.Fragment.Length != 0 || uri.OriginalString.Length > 8192) return false;
        string host = uri.IdnHost.ToLowerInvariant();
        bool Match(string pattern) => Regex.IsMatch(host, pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        bool audioNode = source == MusicSource.Audius && (Match(@"^audius-\d+\.staked\.cloud$")
            || Match(@"^audius-creator-\d+\.theblueprint\.xyz$") || Match(@"^audius-content-\d+\.figment\.io$")
            || Match(@"^val\d+\.open-audio-validator\.com$") || host == "v.monophonic.digital"
            || host == "validator.stuffisup.com" || Match(@"^audius-discovery-\d+\.altego\.net$"));
        string path = uri.AbsolutePath;
        if (artwork) return source switch
        {
            MusicSource.NetEase => Match(@"^p[0-9]+\.music\.126\.net$") && path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                && uri.Query == "?param=240y240",
            MusicSource.Kuwo => host == "img1.kuwo.cn" && uri.Query == ""
                && Regex.IsMatch(path, @"\A/star/albumcover/120/[a-zA-Z0-9_/-]{1,96}\.(jpg|png)\z", RegexOptions.NonBacktracking),
            MusicSource.FiveSing => host == "wsingbssdl.kugou.com" && uri.Query == ""
                && Regex.IsMatch(path, @"\A/[a-fA-F0-9]{32}\.(jpg|png)_188x188\.(jpg|png)\z", RegexOptions.NonBacktracking),
            _ => audioNode
        };
        return source switch
        {
            MusicSource.NetEase => media
                ? Match(@"^m[0-9]+[a-z]?\.music\.126\.net$")
                : host == "music.163.com" && path is "/api/cloudsearch/pc" or "/api/v3/song/detail" or "/api/song/enhance/player/url/v1",
            MusicSource.Kuwo => media
                ? Match(@"^(?:kw-[a-z0-9-]+|[a-z0-9-]+\.sycdn)\.kuwo\.cn$") && path.Contains("/resource/", StringComparison.Ordinal)
                : host == "search.kuwo.cn" && path == "/r.s" || host == "antiserver.kuwo.cn" && path == "/anti.s",
            MusicSource.FiveSing => media
                ? Match(@"^wsaudiobssdl(?:big)?(?:\.cloud)?\.kugou\.com$") && path.Contains("/bss/", StringComparison.Ordinal)
                : host == "5ssearch.kugou.com" && path == "/home/json"
                    || host == "5sapi.kugou.com" && path == "/song/getSongUrl"
                    || host == "5sing.kugou.com" && Regex.IsMatch(path, @"\A/(yc|fc|bz)/[0-9]{1,20}\.html\z", RegexOptions.NonBacktracking),
            MusicSource.Wikimedia => media ? host == "upload.wikimedia.org" : host is "commons.wikimedia.org" or "api.openverse.org",
            MusicSource.Audius => host == "api.audius.co" || media && (Match(@"^validator\.[0-9a-f]{32}\.r2\.cloudflarestorage\.com$")
                || Match(@"^[a-z0-9-]+\.audius\.(co|org)$") || audioNode),
            MusicSource.Incompetech => host == "incompetech.com" && (media
                ? uri.AbsolutePath.StartsWith("/music/royalty-free/mp3-royaltyfree/", StringComparison.Ordinal)
                  && uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && uri.Query == ""
                : uri.AbsolutePath is "/music/royalty-free/pieces.json" or "/agent-section/"),
            MusicSource.ScottBuckley => host == "www.scottbuckley.com.au" && (media
                ? uri.AbsolutePath.StartsWith("/library/wp-content/uploads/", StringComparison.Ordinal)
                  && uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && uri.Query == ""
                : uri.AbsolutePath.StartsWith("/library/wp-json/wp/v2/", StringComparison.Ordinal)),
            MusicSource.CcMixter => host == "ccmixter.org" && (media
                ? uri.AbsolutePath.StartsWith("/content/", StringComparison.Ordinal) && uri.Query == ""
                : uri.AbsolutePath == "/api/query"),
            MusicSource.Jamendo => media
                ? host == "prod-1.storage.jamendo.com" && (uri.AbsolutePath == "/" || uri.AbsolutePath.StartsWith("/download/track/", StringComparison.Ordinal))
                : host == "api.openverse.org" && uri.AbsolutePath.StartsWith("/v1/audio/", StringComparison.Ordinal),
            MusicSource.Archive or MusicSource.FreeMusicArchive => host == "archive.org" || media && Match(@"^(ia|dn)\d+\.[a-z0-9]+\.archive\.org$"),

            _ => false
        };
    }

    static readonly string userAgent = $"HARMOVUE/{typeof(MusicHttp).Assembly.GetName().Version?.ToString(3) ?? "2.1"} (+https://github.com/fengyuan0601-prog/HARMOVUE)";
    internal static async Task<HttpResponseMessage> SendAsync(MusicSource source, Uri uri, bool media, CancellationToken token, long offset = 0, bool artwork = false, string? upload = null,
        Dictionary<string, string>? form = null)
    {
        for (int redirect = 0; redirect <= 5; ++redirect)
        {
            if (!Allowed(uri, source, media, artwork)) throw new InvalidDataException("音乐源返回了未受信任的地址。");
            if (form != null && (source != MusicSource.NetEase || media || artwork))
                throw new InvalidDataException("此音源不支持表单查询。");
            using var request = new HttpRequestMessage(form == null ? HttpMethod.Get : HttpMethod.Post, uri);
            if (form != null) request.Content = new FormUrlEncodedContent(form);
            request.Headers.UserAgent.ParseAdd(userAgent);
            if (source == MusicSource.CcMixter && media && upload != null)
                request.Headers.Referrer = new Uri(OnlineMusic.CcRecord(upload));
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            var transport = !media && !artwork && OnlineMusic.DynamicSource(source) ? queries : client;
            var response = await transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent) return response;
            using (response)
            {
                if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect && response.Headers.Location is { } next)
                {
                    if (form != null) throw new InvalidDataException("音源查询发生重定向，已停止请求。");
                    uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
                    continue;
                }
                throw new HttpRequestException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "音乐源请求过多，请稍后重试。" : $"音乐源暂时不可用（{(int)response.StatusCode}）。", null, response.StatusCode);
            }
        }
        throw new InvalidDataException("音乐源重定向次数过多。");
    }

    internal static async Task<string> TextAsync(MusicSource source, string url, CancellationToken token,
        Dictionary<string, string>? form = null)
    {
        using var response = await SendAsync(source, new Uri(url), false, token, form: form).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > MaxText || response.StatusCode != HttpStatusCode.OK
            || response.Content.Headers.ContentEncoding.Count != 0)
            throw new InvalidDataException("搜索结果大小异常。");
        await response.Content.LoadIntoBufferAsync(MaxText, token).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }
}
