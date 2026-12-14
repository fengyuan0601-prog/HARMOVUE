// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace LocalMedia;

public static class Enrichment
{
    static readonly FileProbePool thumbnailWorkers = new();
    // Coalesce duplicate requests without retaining one lock per file.
    static readonly SemaphoreSlim[] frameLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    static readonly ConcurrentDictionary<ScanFile, long> failedThumbnails = new();

    static ScanFile? FileVersion(string path)
    {
        if (!Mpv.IsLocalFile(path)) return null;
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new(file.FullName, file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    static bool Failed(ScanFile file) => failedThumbnails.TryGetValue(file, out long until) && Environment.TickCount64 < until;
    internal static bool ThumbnailFailed(string path) => FileVersion(path) is { } file && Failed(file);
    internal static bool SafeCacheId(string id) => SafeValues.IsMediaId(id);

    internal static string FramePath(string cache, string id, long size, DateTime modified) =>
        MediaCache.EntryPath(cache, FormattableString.Invariant($"frame|{id}|{size}|{modified.Ticks}"), ".jpg");

    internal static string? CachedFrame(string cache, string id, string path, long size, DateTime modified)
    {
        if (!SafeCacheId(id)) return null;
        var file = FileVersion(path);
        string name = FramePath(cache, id, file?.Bytes ?? size, file?.ModifiedUtc ?? modified);
        if (MediaCache.ValidFrame(cache, name)) return name;
        // Legacy frames have no source stamp. They are useful only offline.
        string old = MediaCache.EntryPath(cache, id, ".jpg");
        return file == null && MediaCache.ValidFrame(cache, old) ? old : null;
    }

    public static Task<string?> Thumbnail(Media m, string cache, CancellationToken cancel) =>
        m.Kind != "video" ? Task.FromResult<string?>(null) :
        Frame(m.NetworkHold ? "" : m.Path, m.Id, m.Size, m.ModifiedUtc, cache, cancel);

    internal static Task<string?> Thumbnail(CoverSource source, CancellationToken cancel) =>
        Frame(source.Path, source.Id, source.Size, source.Modified, source.CacheDirectory, cancel);

    static Task<string?> Frame(string path, string id, long size, DateTime modified, string cache, CancellationToken cancel)
    {
        if (!SafeCacheId(id)) return Task.FromResult<string?>(null);
        return thumbnailWorkers.RunAsync(path, () =>
        {
            var mutex = frameLocks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(id) % frameLocks.Length];
            mutex.Wait(cancel);
            try
            {
                if (CachedFrame(cache, id, path, size, modified) is { } cached) return cached;
                if (FileVersion(path) is not { } file || Failed(file)) return null;
                string dest = FramePath(cache, id, file.Bytes, file.ModifiedUtc);
                if (File.Exists(dest)) return null; // A corrupt but still pinned frame.
                bool rejected = false;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        using var workspace = MediaCache.CreateWorkspace(cache);
                        if (workspace == null) return null;
                        // A stalled hardware decode loses its engine. Allow one
                        // bounded retry in software, never reuse a partial JPEG.
                        if (!Extract(path, workspace.DirectoryPath, attempt > 0, cancel, out rejected))
                        {
                            if (rejected) break;
                            continue;
                        }
                        cancel.ThrowIfCancellationRequested();
                        if (FileVersion(path) != file) return null;
                        foreach (string image in Directory.EnumerateFiles(workspace.DirectoryPath, "*.jpg"))
                            if (MediaCache.ValidFrame(cache, image))
                                return MediaCache.TryCopy(cache, dest, image) ? dest : null;
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        UiPerformance.Record("thumbnail_failure", 0, error.GetType().Name);
                    }
                }
                cancel.ThrowIfCancellationRequested();
                if (failedThumbnails.Count >= 4096) failedThumbnails.Clear();
                failedThumbnails[file] = Environment.TickCount64 + (rejected ? 300_000 : 30_000);
                return null;
            }
            finally { mutex.Release(); }
        }, cancel);
    }

    // Keep at most the active worker count between requests, never the source
    // or destination directory. Every output goes to a fresh workspace.
    static readonly ConcurrentStack<Mpv> decoders = new();
    static readonly System.Threading.Timer retire = new(_ => ReleaseDecoders());
    internal static void ReleaseDecoders()
    {
        while (decoders.TryPop(out var core)) core.Dispose();
    }

    // A worker may have been descheduled after sending the command. Drain
    // events once at the deadline before discarding a finished frame or probe.
    static void WaitFor(Mpv core, Func<bool> completed, long start, double seconds, CancellationToken cancel)
    {
        while (!completed())
        {
            cancel.ThrowIfCancellationRequested();
            double left = seconds - Stopwatch.GetElapsedTime(start).TotalSeconds;
            core.Poll(Math.Clamp(left, 0, 0.05));
            if (left <= 0) break;
        }
    }

    static bool Extract(string path, string directory, bool software, CancellationToken cancel, out bool failed)
    {
        if (!decoders.TryPop(out var core)) core = new Mpv(0, true, thumbnail: directory);
        long? entry = null;
        bool ended = false, reusable = false;
        void Observe(int id, int error)
        {
            if (id == 6) entry = core.StartedEntryId;
            if (id == 7 && entry != null && core.EndedEntryId == entry) ended = true;
        }
        core.EventReceived += Observe;
        try
        {
            core.Set("vo-image-outdir", directory);
            core.Set("hwdec", software ? "no" : "auto-safe");
            core.Set("vd-lavc-threads", software ? "2" : "0");
            core.Command("loadfile", path);
            long start = Stopwatch.GetTimestamp();
            WaitFor(core, () => ended, start, 12, cancel);
            failed = ended && core.EndReason == 4;
            if (!ended) UiPerformance.Record("thumbnail_timeout", Stopwatch.GetElapsedTime(start).TotalMilliseconds, software ? "software" : "auto");
            reusable = ended && core.PollDrained && core.EndReason == 0;
            return ended && !failed;
        }
        finally
        {
            core.EventReceived -= Observe;
            if (reusable) { decoders.Push(core); retire.Change(3000, Timeout.Infinite); }
            else core.Dispose();
        }
    }

    public static Task<bool> Probe(Media m, CancellationToken cancel) => Task.Run(() =>
    {
        using var reader = new ProbeSession();
        return reader.Read(m, cancel);
    }, cancel);

    // A session belongs to one worker. Reuse requires a matching END_FILE,
    // so a failed, timed-out or cancelled load cannot supply the next tags.
    internal sealed class ProbeSession : IDisposable
    {
        Mpv? engine;
        public void Dispose() { engine?.Dispose(); engine = null; }

        internal bool Read(Media m, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!Mpv.IsLocalFile(m.Path)) return false;
            var core = engine ??= new Mpv(0, true);
            bool loaded = false, ended = false, reusable = false;
            long? entry = null;
            void Observe(int id, int error)
            {
                if (id == 6) entry = core.StartedEntryId;
                if (!entry.HasValue) return;
                if (id == 8 && core.StartedEntryId == entry) loaded = true;
                if (id == 7 && core.EndedEntryId == entry) ended = true;
            }
            core.EventReceived += Observe;
            try
            {
                core.Set("pause", "yes");
                // Off-screen metadata only. Four hardware decoders can reserve
                // several GiB for 4K frames before the first tag is returned.
                core.Set("hwdec", "no");
                core.Set("vd-lavc-threads", "1");
                core.Command("loadfile", m.Path);
                WaitFor(core, () => loaded || ended, Stopwatch.GetTimestamp(), 8, cancel);
                if (!loaded || ended || !ReadStreams(core, m, cancel)) return false;
                core.Command("stop");
                WaitFor(core, () => ended, Stopwatch.GetTimestamp(), 1, cancel);
                reusable = ended && core.EndReason != 4 && m.ProbeVersion > 0;
                return true;
            }
            finally
            {
                core.EventReceived -= Observe;
                if (!reusable) Dispose();
            }
        }

        static bool ReadStreams(Mpv core, Media m, CancellationToken cancel)
        {
            using var tracks = JsonDocument.Parse(core.Get("track-list"));
            bool video = false, audio = false, needAudio = false, needVideo = false;
            foreach (var track in tracks.RootElement.EnumerateArray())
            {
                bool selected = track.TryGetProperty("selected", out var pick) && pick.GetBoolean();
                switch (track.GetProperty("type").GetString())
                {
                    case "audio": audio = true; needAudio |= selected; break;
                    case "video":
                        video |= !track.TryGetProperty("albumart", out var art) || !art.GetBoolean();
                        needVideo |= selected;
                        break;
                }
            }
            if (!video && !audio) return false;

            // FILE_LOADED may precede decoder parameters. Only wait on streams
            // actually selected, never on a missing audio or video stream.
            long started = Stopwatch.GetTimestamp();
            bool complete;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                m.Width = (int)core.Number("video-params/w");
                m.Height = (int)core.Number("video-params/h");
                m.Rate = (int)core.Number("audio-params/samplerate");
                m.Channels = (int)core.Number("audio-params/channel-count");
                complete = (!needAudio || m.Rate > 0 && m.Channels > 0) && (!needVideo || m.Width > 0 && m.Height > 0);
                if (complete || Stopwatch.GetElapsedTime(started).TotalSeconds >= 2) break;
                core.Poll(0.02);
            }
            double duration = core.Number("duration");
            if (m.Cue.Length == 0 && duration > 0) m.Duration = duration;
            m.Codec = "视频：" + core.Get("video-codec") + " / 音频：" + core.Get("audio-codec-name");
            m.Kind = video ? "video" : "music";
            if (IsMatroska(core.Get("file-format"))) complete &= ApplyContainerTags(m, core.Get("metadata"));
            m.ProbeVersion = complete ? Scanner.MatroskaTagsVersion : -1;
            return true;
        }
    }

    // mpv's own Matroska/WebM demuxer reports "mkv" or "webm" (lavf: "matroska,webm").
    internal static bool IsMatroska(string format) =>
        format.Split(',', StringSplitOptions.TrimEntries).Any(part => part is "mkv" or "webm" or "matroska");

    // Matroska tags as read by the playback core (the scanner leaves Matroska
    // to the probe, see Scanner.Read). Only fields the file actually tags are
    // set; anything missing keeps the scanner's value (file name as title).
    internal static bool ApplyContainerTags(Media m, string metadataJson)
    {
        Dictionary<string, string> tags;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            tags = new(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Value.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    tags.TryAdd(property.Name, property.Value.GetString()!.Trim());
        }
        catch (System.Text.Json.JsonException) { return false; }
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
        return true;
    }
}
