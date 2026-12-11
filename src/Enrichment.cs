// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Collections.Concurrent;

namespace LocalMedia;

public static class Enrichment
{
    static readonly SemaphoreSlim gate = new(1, 1);
    static readonly SemaphoreSlim probeGate = new(1, 1);
    // A file that produced no frame is not retried until it changes (size or
    // modification time), so a broken file cannot hold the single thumbnail
    // gate for the full timeout on every visit to a page.
    static readonly ConcurrentDictionary<string, byte> failedThumbnails = new(StringComparer.OrdinalIgnoreCase);
    const int FailedThumbnailLimit = 4096;

    static string? FileVersion(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.FullName + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    internal static bool ThumbnailFailed(string path) => FileVersion(path) is { } version && failedThumbnails.ContainsKey(version);

    static void RememberThumbnailFailure(string? version)
    {
        if (version == null) return;
        if (failedThumbnails.Count >= FailedThumbnailLimit) failedThumbnails.Clear();
        failedThumbnails[version] = 0;
    }

    // Cache names are derived from record IDs; only plain IDs may name a file.
    internal static bool SafeCacheId(string id) => id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit);

    public static async Task Thumbnail(Media m, string cache, CancellationToken cancel)
    {
        if (m.Kind != "video" || !SafeCacheId(m.Id)) return;
        string dest = Path.Combine(cache, m.Id + ".jpg");
        if (File.Exists(dest) || ThumbnailFailed(m.Path))
            return;
        await gate.WaitAsync(cancel);
        try
        {
            // Another request may have completed while this one waited.
            if (File.Exists(dest)) return;
            string? version = FileVersion(m.Path);
            if (version == null || failedThumbnails.ContainsKey(version)) return;
            await Task.Run(() =>
            {
                if (!Mpv.IsLocalFile(m.Path)) return;
                using var workspace = MediaCache.CreateWorkspace(cache);
                if (workspace == null) return; // Cache pressure is not the file's fault.
                bool produced = false, ended = false;
                try
                {
                    using var mpv = new Mpv(0, true, thumbnail: workspace.DirectoryPath);
                    mpv.EventReceived += (id, _) => { if (id == 7) ended = true; };
                    mpv.Command("loadfile", m.Path);
                    var end = DateTime.UtcNow.AddSeconds(12);
                    while (DateTime.UtcNow < end && !cancel.IsCancellationRequested)
                    {
                        mpv.Poll();
                        var image = Directory.EnumerateFiles(workspace.DirectoryPath, "*.jpg").FirstOrDefault();
                        if (image != null)
                        {
                            try
                            {
                                if (new FileInfo(image).Length > MediaCache.WorkspaceBytes) break;
                                using (var check = Image.FromFile(image)) if (check.Width < 1) continue;
                                cancel.ThrowIfCancellationRequested();
                                produced = MediaCache.TryCopy(cache, dest, image) || File.Exists(dest);
                                break;
                            }
                            catch (IOException) { } catch (ArgumentException) { }
                        }
                        // END_FILE without an image: the file could not be
                        // decoded. One last look, then stop waiting.
                        else if (ended && Directory.EnumerateFiles(workspace.DirectoryPath, "*.jpg").FirstOrDefault() == null) break;
                        Thread.Sleep(50);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException) { }
                if (!produced && !cancel.IsCancellationRequested) RememberThumbnailFailure(version);
            }, cancel);
        }
        finally { gate.Release(); }
    }
    // Returns false when the core could not open the file. END_FILE before
    // FILE_LOADED ends the wait at once instead of idling for the timeout.
    public static async Task<bool> Probe(Media m, CancellationToken cancel)
    {
        await probeGate.WaitAsync(cancel);
        try
        {
            return await Task.Run(() =>
            {
                if (!Mpv.IsLocalFile(m.Path)) return false;
                using var mpv = new Mpv(0, true);
                mpv.Set("pause", "yes");
                bool ready = false, ended = false;
                mpv.EventReceived += (id, e) => { if (id == 8) ready = true; else if (id == 7) ended = true; };
                mpv.Command("loadfile", m.Path);
                var until = DateTime.UtcNow.AddSeconds(8);
                while (!ready && !ended && DateTime.UtcNow < until && !cancel.IsCancellationRequested) { mpv.Poll(); Thread.Sleep(15); }
                if (!ready) return false;
                double duration = mpv.Number("duration");
                if (m.Cue.Length == 0 && duration > 0) m.Duration = duration;
                m.Width = (int)mpv.Number("video-params/w");
                m.Height = (int)mpv.Number("video-params/h");
                m.Rate = (int)mpv.Number("audio-params/samplerate");
                m.Channels = (int)mpv.Number("audio-params/channel-count");
                m.Codec = "视频：" + mpv.Get("video-codec") + " / 音频：" + mpv.Get("audio-codec-name");
                using var tracks = System.Text.Json.JsonDocument.Parse(mpv.Get("track-list"));
                bool video = tracks.RootElement.EnumerateArray().Any(t => t.GetProperty("type").GetString() == "video" && (!t.TryGetProperty("albumart", out var art) || !art.GetBoolean()));
                m.Kind = video ? "video" : "music";
                if (IsMatroska(mpv.Get("file-format"))) ApplyContainerTags(m, mpv.Get("metadata"));
                return true;
            }, cancel);
        }
        finally { probeGate.Release(); }
    }

    // mpv's own Matroska/WebM demuxer reports "mkv" or "webm" (lavf: "matroska,webm").
    internal static bool IsMatroska(string format) =>
        format.Split(',', StringSplitOptions.TrimEntries).Any(part => part is "mkv" or "webm" or "matroska");

    // Matroska tags as read by the playback core (the scanner leaves Matroska
    // to the probe, see Scanner.Read). Only fields the file actually tags are
    // set; anything missing keeps the scanner's value (file name as title).
    internal static void ApplyContainerTags(Media m, string metadataJson)
    {
        Dictionary<string, string> tags;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return;
            tags = new(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Value.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    tags.TryAdd(property.Name, property.Value.GetString()!.Trim());
        }
        catch (System.Text.Json.JsonException) { return; }
        string? Tag(params string[] names) => names.Select(name => tags.GetValueOrDefault(name)).FirstOrDefault(value => value != null);
        static uint Leading(string? value)
        {
            if (value == null) return 0;
            int digits = 0;
            while (digits < value.Length && digits < 9 && char.IsAsciiDigit(value[digits])) digits++;
            return digits > 0 ? uint.Parse(value.AsSpan(0, digits), System.Globalization.CultureInfo.InvariantCulture) : 0;
        }
        if (Tag("title") is { } title) m.Title = title;
        // Repeated ARTIST tags arrive joined with ';'; use the scanner's " / ".
        static string People(string value) => string.Join(" / ", value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (Tag("artist") is { } artist && People(artist) is { Length: > 0 } artists) m.Artist = artists;
        if (Tag("album_artist", "albumartist") is { } albumArtist && People(albumArtist) is { Length: > 0 } albumArtists) m.AlbumArtist = albumArtists;
        if (Tag("album") is { } album) m.Album = album;
        if (Leading(Tag("track", "part_number")) is > 0 and var track) m.Track = track;
        if (Leading(Tag("disc")) is > 0 and var disc) m.Disc = disc;
        if (Leading(Tag("date", "year", "date_released")) is var year and >= 1000 and <= 9999) m.Year = year;
    }
}
