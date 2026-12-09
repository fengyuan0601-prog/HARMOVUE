// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Channels;

namespace LocalMedia;

// Network work must never occupy either of the local artwork/thumbnail slots.
// Only requests made by currently used cover controls enter this bounded queue.
internal sealed class ArtworkCache(string directory, bool enabled) : IDisposable
{
    const int Capacity = 64;
    const int MaximumCreditBytes = 8192;
    readonly object gate = new();
    readonly Channel<(ArtworkQuery Query, int Attempt)> jobs = Channel.CreateBounded<(ArtworkQuery, int)>(
        new BoundedChannelOptions(Capacity) { SingleReader = true });
    readonly CancellationTokenSource lifetime = new();
    readonly HashSet<string> pending = new(StringComparer.Ordinal);
    readonly Dictionary<string, DateTimeOffset> misses = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, ArtworkCredit> credits = new(StringComparer.Ordinal);
    readonly ArtworkProviders providers = new();
    Task? worker;
    CancellationTokenSource? active;
    bool online = enabled, disposed;

    public event Action<string>? Available;

    // "Not found" answers survive a restart (D6): the file holds only query
    // hashes and expiry times, next to the cache folder in the data folder.
    string MissesPath => Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))) ?? directory, "artwork-misses.json");
    bool missesLoaded;

    void LoadMisses()
    {
        if (missesLoaded) return;
        missesLoaded = true;
        try
        {
            if (!File.Exists(MissesPath) || new FileInfo(MissesPath).Length > 256 * 1024) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllBytes(MissesPath));
            var now = DateTimeOffset.UtcNow;
            foreach (var (key, until) in saved ?? [])
                if (key.Length == 64 && key.All(char.IsAsciiHexDigit) && until > now && until < now.AddDays(2) && misses.Count < 512) misses[key] = until;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
    }

    void SaveMisses()
    {
        string file = MissesPath, temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var now = DateTimeOffset.UtcNow;
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(misses.Where(pair => pair.Value > now).ToDictionary()));
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    string CachePath(ArtworkQuery query) => Path.Combine(directory, "art-" + query.Key + ".cover");

    public ArtworkImage? Read(ArtworkQuery query)
    {
        string path = CachePath(query);
        if (!File.Exists(path)) return null;
        try
        {
            using var lease = MediaCache.Acquire(directory, path);
            using var input = File.OpenRead(path);
            using var reader = new BinaryReader(input);
            int size = reader.ReadInt32();
            if (size is <= 0 or > MaximumCreditBytes || input.Length - size - 4 is <= 0 or > ArtworkProviders.MaximumImageBytes) return null;
            var credit = JsonSerializer.Deserialize<ArtworkCredit>(reader.ReadBytes(size));
            if (credit == null || !Uri.TryCreate(credit.Source, UriKind.Absolute, out var source) || source.Scheme != "https"
                || source.Host is not ("musicbrainz.org" or "commons.wikimedia.org" or "www.tvmaze.com")) return null;
            var bytes = reader.ReadBytes((int)(input.Length - input.Position));
            Remember(query.Key, credit);
            return new ArtworkImage(bytes, credit);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public ArtworkCredit? Credit(ArtworkQuery query) => credits.TryGetValue(query.Key, out var credit) ? credit : null;

    void Remember(string key, ArtworkCredit credit)
    {
        if (credits.Count >= 2048) credits.Clear();
        credits[key] = credit;
    }

    public void Queue(ArtworkQuery query)
    {
        lock (gate)
        {
            LoadMisses();
            if (!online || disposed || pending.Count >= Capacity || pending.Contains(query.Key)
                || misses.TryGetValue(query.Key, out var again) && again > DateTimeOffset.UtcNow) return;
            if (!jobs.Writer.TryWrite((query, 0))) return;
            pending.Add(query.Key);
            worker ??= Task.Run(Run);
        }
    }

    public void SetEnabled(bool value)
    {
        lock (gate)
        {
            if (disposed || online == value) return;
            online = value;
            if (!value) active?.Cancel();
        }
    }

    public void NetworkRestored()
    {
        lock (gate)
        {
            var shortly = DateTimeOffset.UtcNow.AddMinutes(5);
            LoadMisses();
            int before = misses.Count;
            foreach (string key in misses.Where(pair => pair.Value <= shortly).Select(pair => pair.Key).ToArray()) misses.Remove(key);
            if (misses.Count != before) SaveMisses();
        }
    }

    async Task Run()
    {
        var token = lifetime.Token;
        try
        {
            await foreach (var job in jobs.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                lock (gate)
                {
                    if (!online || disposed) { pending.Remove(job.Query.Key); continue; }
                    active = request;
                }
                request.CancelAfter(TimeSpan.FromSeconds(20));
                bool retry = false;
                TimeSpan pause = TimeSpan.Zero;
                try
                {
                    if (Read(job.Query) != null) continue;
                    ArtworkImage? image = await providers.FindAsync(job.Query, request.Token).ConfigureAwait(false);
                    if (image != null && Publish(job.Query, image, request.Token)) Available?.Invoke(job.Query.Key);
                    else pause = TimeSpan.FromHours(8);
                }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException
                    or InvalidOperationException or ArgumentException or TimeoutException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
                {
                    lock (gate) retry = online && !disposed && !token.IsCancellationRequested && job.Attempt < 2;
                    if (!retry) pause = TimeSpan.FromMinutes(5);
                    UiPerformance.Record("artwork_retry", 0, error.GetType().Name);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // An unexpected failure (a decoder or event-handler bug) ends this
                    // request, never the worker: later covers must still load.
                    pause = TimeSpan.FromHours(1);
                    UiPerformance.Record("artwork_failure", 0, error.GetType().Name);
                }
                finally
                {
                    lock (gate)
                    {
                        active = null;
                        if (!retry) Finish(job.Query.Key, pause);
                    }
                }
                if (retry) _ = RetryLater(job.Query, job.Attempt + 1, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    void Finish(string key, TimeSpan pause)
    {
        pending.Remove(key);
        if (pause == TimeSpan.Zero || !online || disposed) return;
        if (misses.Count >= 512)
        {
            var oldest = misses.MinBy(entry => entry.Value);
            misses.Remove(oldest.Key);
        }
        misses[key] = DateTimeOffset.UtcNow + pause;
        SaveMisses();
    }

    async Task RetryLater(ArtworkQuery query, int attempt, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt == 1 ? 20 : 60), token).ConfigureAwait(false);
            lock (gate)
                if (!online || disposed || !jobs.Writer.TryWrite((query, attempt))) Finish(query.Key, TimeSpan.Zero);
        }
        catch (OperationCanceledException) { }
    }

    bool Publish(ArtworkQuery query, ArtworkImage image, CancellationToken cancel)
    {
        // Reject an oversized image from its header before decoding all of it.
        if (ImageHeader.TryReadSize(image.Bytes) is var (width, height) && !AcceptableSize(width, height)) return false;
        using (var stream = new MemoryStream(image.Bytes, writable: false))
        using (var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true))
        {
            if (!AcceptableSize(decoded.Width, decoded.Height)) return false;
        }
        byte[] info = JsonSerializer.SerializeToUtf8Bytes(image.Credit);
        if (info.Length > MaximumCreditBytes) return false;
        using var package = new MemoryStream();
        using var writer = new BinaryWriter(package);
        writer.Write(info.Length); writer.Write(info); writer.Write(image.Bytes); writer.Flush();
        cancel.ThrowIfCancellationRequested();
        if (!MediaCache.TryWrite(directory, CachePath(query), package.ToArray())) return false;
        Remember(query.Key, image.Credit);
        return true;
    }

    // Test hooks for the persisted miss list.
    internal void NoteMiss(string key, TimeSpan pause) { lock (gate) { LoadMisses(); Finish(key, pause); } }
    internal bool IsSuppressed(string key) { lock (gate) { LoadMisses(); return misses.TryGetValue(key, out var until) && until > DateTimeOffset.UtcNow; } }

    internal static bool AcceptableSize(int width, int height) => width is >= 24 and <= 4096 && height is >= 24 and <= 4096;

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            jobs.Writer.TryComplete();
            lifetime.Cancel();
            if (worker == null) lifetime.Dispose();
            else _ = worker.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        }
    }
}

// Image dimensions from the file header (PNG, JPEG, GIF, BMP, WebP), so an
// oversized download is refused before GDI+ decodes every pixel. Returns null
// for an unknown or truncated header; the caller then decodes as before.
internal static class ImageHeader
{
    public static (int Width, int Height)? TryReadSize(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length >= 24 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
                return (BigEndian(data[16..]), BigEndian(data[20..]));
            if (data.Length >= 10 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
                return (data[6] | data[7] << 8, data[8] | data[9] << 8);
            if (data.Length >= 26 && data[0] == 'B' && data[1] == 'M')
                return (Math.Abs(LittleEndian(data[18..])), Math.Abs(LittleEndian(data[22..])));
            if (data.Length >= 30 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
            {
                var chunk = data[12..16];
                if (chunk.SequenceEqual("VP8X"u8)) return (1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16));
                if (chunk.SequenceEqual("VP8 "u8) && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
                    return ((data[26] | data[27] << 8) & 0x3FFF, (data[28] | data[29] << 8) & 0x3FFF);
                if (chunk.SequenceEqual("VP8L"u8) && data[20] == 0x2F)
                {
                    uint bits = (uint)(data[21] | data[22] << 8 | data[23] << 16 | data[24] << 24);
                    return ((int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1);
                }
                return null;
            }
            if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
            {
                int at = 2;
                while (at + 9 < data.Length)
                {
                    if (data[at] != 0xFF) return null;
                    byte marker = data[at + 1];
                    if (marker == 0xFF) { at++; continue; }
                    if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { at += 2; continue; }
                    int length = data[at + 2] << 8 | data[at + 3];
                    if (length < 2) return null;
                    // SOF0..SOF15 except DHT (C4), JPG (C8) and DAC (CC).
                    if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
                        return (data[at + 7] << 8 | data[at + 8], data[at + 5] << 8 | data[at + 6]);
                    at += 2 + length;
                }
            }
        }
        catch (ArgumentOutOfRangeException) { }
        return null;
    }
    static int BigEndian(ReadOnlySpan<byte> b) => b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3];
    static int LittleEndian(ReadOnlySpan<byte> b) => b[0] | b[1] << 8 | b[2] << 16 | b[3] << 24;
}
