// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;

namespace LocalMedia;

// The session cache stores only bounded thumbnails. It is never written to
// the library or to the downloaded media. No requests are made when idle.
internal sealed class OnlineCovers : IDisposable
{
    readonly Dictionary<string, Bitmap?> items = [];
    readonly SemaphoreSlim slots = new(3);
    readonly CancellationTokenSource lifetime = new();
    bool disposed;

    internal Bitmap? Get(OnlineTrack track) => Get(track.Key);
    internal Bitmap? Get(string key) => items.GetValueOrDefault(key);

    internal async Task LoadAsync(OnlineTrack track, CancellationToken token)
    {
        if (disposed || token.IsCancellationRequested || track.Artwork.Length == 0 || items.ContainsKey(track.Key)
            || !Uri.TryCreate(track.Artwork, UriKind.Absolute, out var uri)
            || !MusicHttp.Allowed(uri, track.Source, true, artwork: true)) return;
        while (items.Count >= 48)
        {
            string oldest = items.Keys.First();
            items.Remove(oldest, out var old);
            old?.Dispose();
        }
        items.Add(track.Key, null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(16));
        try
        {
            await slots.WaitAsync(timeout.Token);
            try
            {
                Bitmap? cover = await Task.Run(() => ReadAsync(track.Source, uri, timeout.Token), timeout.Token);
                if (!disposed && !timeout.IsCancellationRequested && items.ContainsKey(track.Key) && Get(track) == null)
                    items[track.Key] = cover;
                else cover?.Dispose();
            }
            finally { slots.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or InvalidDataException or HttpRequestException or
            IOException or ArgumentException or ExternalException or OutOfMemoryException) { }
        finally
        {
            if (timeout.IsCancellationRequested && !disposed && Get(track) == null) items.Remove(track.Key);
        }
    }

    static async Task<Bitmap?> ReadAsync(MusicSource source, Uri uri, CancellationToken token)
    {
        using var response = await MusicHttp.SendAsync(source, uri, true, token, artwork: true).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > 1024 * 1024
            || response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/jpg" or "image/png")) return null;
        await response.Content.LoadIntoBufferAsync(1024 * 1024, token).ConfigureAwait(false);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        if (ImageHeader.TryReadSize(bytes) is not { Width: > 0 and <= 1600, Height: > 0 and <= 1600 }) return null;
        using var stream = new MemoryStream(bytes, false);
        using var image = Image.FromStream(stream, false, true);
        int side = Math.Min(image.Width, image.Height);
        int size = Math.Min(side, 360);
        var result = new Bitmap(size, size);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(image, new Rectangle(0, 0, size, size), new Rectangle((image.Width - side) / 2, (image.Height - side) / 2, side, side), GraphicsUnit.Pixel);
        return result;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        foreach (var bitmap in items.Values) bitmap?.Dispose();
        items.Clear();
    }
}
