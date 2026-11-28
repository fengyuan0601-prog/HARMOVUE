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
            foreach (string key in misses.Where(pair => pair.Value <= shortly).Select(pair => pair.Key).ToArray()) misses.Remove(key);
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
        using (var stream = new MemoryStream(image.Bytes, writable: false))
        using (var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true))
        {
            if (decoded.Width is < 24 or > 4096 || decoded.Height is < 24 or > 4096) return false;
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
