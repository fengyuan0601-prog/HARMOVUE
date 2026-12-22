// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net;

namespace LocalMedia;

// The same validated transport serves the in-memory player and the explicit
// "下载" action. Only the latter opens a destination file.
internal interface IMusicInput : IDisposable
{
    long Length { get; }
    long Position { get; }
    string Extension { get; }
    bool Seek(long position);
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel);
}

// Playback only. A dropped connection is reopened at the byte where it broke;
// the address is resolved again because some sources sign short-lived links.
// Downloads never use this: they restart so their checksum stays meaningful.
internal sealed class ResumingMusicInput(Func<CancellationToken, Task<IMusicInput>> open) : IDisposable
{
    internal static TimeSpan Patience = TimeSpan.FromSeconds(25);
    IMusicInput? input;
    internal bool Opened => input != null;
    internal async Task<IMusicInput> InputAsync(CancellationToken cancel) => input ??= await open(cancel).ConfigureAwait(false);

    internal static bool Transient(Exception error) => error is IOException or OperationCanceledException
        or HttpRequestException { StatusCode: not HttpStatusCode.TooManyRequests };

    internal async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel)
    {
        var current = await InputAsync(cancel).ConfigureAwait(false);
        Exception first;
        try { return await current.ReadAsync(buffer, cancel).ConfigureAwait(false); }
        catch (Exception error) when (Transient(error) && !cancel.IsCancellationRequested && current.Length > 0) { first = error; }

        long position = current.Position;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Patience);
        for (int wait = 500; ; wait = Math.Min(wait * 2, 4000))
        {
            try
            {
                await Task.Delay(wait, limit.Token).ConfigureAwait(false);
                var fresh = await open(limit.Token).ConfigureAwait(false);
                if (fresh.Length != current.Length || fresh.Extension != current.Extension || !fresh.Seek(position))
                {
                    fresh.Dispose();
                    throw new InvalidDataException("音源文件已变化，请重新播放");
                }
                input = fresh;
                current.Dispose();
                current = fresh;
                return await fresh.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (Transient(error))
            {
                cancel.ThrowIfCancellationRequested();
                if (limit.IsCancellationRequested) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
            }
        }
    }
    public void Dispose() => input?.Dispose();
}

internal sealed class MusicAudio : IMusicInput
{
    readonly OnlineTrack track;
    readonly AudioTarget target;
    readonly bool saving;
    byte[] prefix = new byte[8192];
    byte[]? tail;
    const int ProbeTail = 128 * 1024;
    const int StartBuffer = 512 * 1024;
    HttpResponseMessage? response;
    Stream? input;
    int headLength;
    long cursor;
    public long Length { get; private set; } = -1;
    public long Position { get; private set; }
    public string Extension { get; private set; } = "";
    internal double ExpectedDuration => target.Duration;
    internal string Digest => target.Digest;

    MusicAudio(OnlineTrack track, AudioTarget target, bool saving)
        => (this.track, this.target, this.saving) = (track, target, saving);

    internal static async Task<MusicAudio> OpenAsync(OnlineTrack track, bool download, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(download ? 60 : 24));
        var target = await OnlineMusic.ResolveAsync(track, download, timeout.Token).ConfigureAwait(false);
        var audio = new MusicAudio(track, target, download);
        try
        {
            await audio.ConnectAsync(0, timeout.Token).ConfigureAwait(false);
            await audio.ReadHeadAsync(timeout.Token).ConfigureAwait(false);
            return audio;
        }
        catch { audio.Dispose(); throw; }
    }

    async Task ConnectAsync(long offset, CancellationToken cancel)
    {
        response?.Dispose();
        response = await MusicHttp.SendAsync(track.Source, target.Uri, true, cancel, offset, upload: track.Id).ConfigureAwait(false);
        var h = response.Content.Headers;
        string mime = h.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        bool attachment = string.Equals(h.ContentDisposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase);
        // The Jamendo attachment endpoint labels MP3s as text/html. Only the
        // explicit attachment response can use this exception. Its bytes must
        // still pass type, size, duration and native decoder checks.
        bool jamendoFile = saving && track.Source == MusicSource.Jamendo && attachment;
        if (mime.StartsWith("text/", StringComparison.Ordinal) && !(jamendoFile && mime == "text/html")
            || mime is "application/json" or "application/xml" || h.ContentEncoding.Count != 0)
            throw new InvalidDataException("来源未返回原始音频。");
        long count = h.ContentLength ?? -1;
        if (saving && (track.Source == MusicSource.Jamendo && !attachment || Digest.Length == 0 && (count <= 0 || ExpectedDuration <= 0)))
            throw new InvalidDataException("音源没有提供可核对的完整下载文件。");
        if (offset == 0)
        {
            if (response.StatusCode == HttpStatusCode.PartialContent && (h.ContentRange?.From != 0 || h.ContentRange.Length != count))
                throw new InvalidDataException("来源只提供了音频片段。");
            if (count < 0) count = target.Bytes > 0 ? target.Bytes : -1;
            if (count > MusicHttp.MaxAudio) throw new InvalidDataException("单曲超过 384 MiB。");
            if (count is >= 0 and < 4096 || target.Bytes > 0 && target.Bytes != count)
                throw new InvalidDataException("文件大小与来源信息不符。");
            Length = count;
        }
        else if (response.StatusCode != HttpStatusCode.PartialContent || h.ContentRange?.From != offset
            || h.ContentRange.Length != Length || count != -1 && count != Length - offset)
            throw new InvalidDataException("音源不支持跳转到该位置。");
        input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        cursor = offset;
    }

    async Task ReadHeadAsync(CancellationToken cancel)
    {
        // For duration probes mpv reads the last packets and returns to the
        // start. Keep two small windows for the lifetime of this reader.
        if (!saving && Length > prefix.Length) prefix = new byte[(int)Math.Min(Length, StartBuffer)];
        headLength = await input!.ReadAtLeastAsync(prefix.AsMemory(0, 8192), 4096, throwOnEndOfStream: false, cancel).ConfigureAwait(false);
        cursor = headLength;
        if (MusicDockDownload.LooksLikeError(prefix.AsSpan(0, headLength)))
            throw new InvalidDataException("来源返回了错误页面，请重新搜索。");
        Extension = Detect(prefix.AsSpan(0, headLength));
        string expected = target.Format != "" ? target.Format : saving ? track.SaveFormat : track.Format;
        if (headLength < 4096 || !FormatMatches(expected, Extension)) throw new InvalidDataException("音频格式无效或不受支持。");
    }

    internal static bool FormatMatches(string expected, string extension) => expected switch
    {
        "OGG" => extension is ".ogg" or ".opus",
        "Opus" => extension == ".opus",
        "MP3" => extension == ".mp3",
        "M4A" => extension == ".m4a",
        "FLAC" => extension == ".flac",
        "WAV" => extension == ".wav",
        _ => false
    };

    internal static string Detect(ReadOnlySpan<byte> head)
    {
        if (head.Length < 12) return "";
        if (head.StartsWith("fLaC"u8)) return ".flac";
        if (head.StartsWith("RIFF"u8) && head[8..].StartsWith("WAVE"u8)) return ".wav";
        if (head.StartsWith("OggS"u8) && (head.IndexOf("vorbis"u8) >= 0 || head.IndexOf("OpusHead"u8) >= 0 || head.IndexOf("FLAC"u8) >= 0))
            return head.IndexOf("OpusHead"u8) >= 0 ? ".opus" : ".ogg";
        if (head.StartsWith("ID3"u8) && head[3] is >= 2 and <= 4 || head[0] == 0xff && (head[1] & 0xe6) == 0xe2
            && (head[2] & 0xf0) != 0xf0 && (head[2] & 0x0c) != 0x0c) return ".mp3";
        if (head[4..].StartsWith("ftypM4A "u8)) return ".m4a";
        return "";
    }

    public bool Seek(long position)
    {
        if (position < 0 || position > MusicHttp.MaxAudio || position > Length && Length >= 0
            || Length < 0 && position != Position) return false;
        Position = position;
        return true;
    }

    async Task ReadTailAsync(CancellationToken token)
    {
        long start = Length - ProbeTail;
        using var end = await MusicHttp.SendAsync(track.Source, target.Uri, true, token, start, upload: track.Id).ConfigureAwait(false);
        var h = end.Content.Headers;
        if (end.StatusCode != HttpStatusCode.PartialContent || h.ContentRange?.From != start || h.ContentRange.Length != Length
            || h.ContentLength.HasValue && h.ContentLength != ProbeTail || h.ContentEncoding.Count != 0)
            throw new InvalidDataException("音源不支持跳转到该位置。");
        byte[] data = new byte[ProbeTail];
        var stream = await end.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        tail = data;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (Position == Length || buffer.Length == 0) return 0;
        if (Position < headLength)
        {
            int length = Math.Min(headLength - (int)Position, buffer.Length);
            prefix.AsMemory((int)Position, length).CopyTo(buffer);
            Position += length;
            return length;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(saving ? 45 : 18));
        if (!saving && Length > StartBuffer + ProbeTail && Position >= Length - ProbeTail && (cursor != Position || tail != null))
        {
            if (tail == null) await ReadTailAsync(timeout.Token).ConfigureAwait(false);
            int copied = (int)Math.Min(buffer.Length, Length - Position);
            tail!.AsMemory((int)(Position - (Length - ProbeTail)), copied).CopyTo(buffer);
            Position += copied;
            return copied;
        }
        // Consume short forward seeks near the beginning from the open body.
        if (!saving && cursor == headLength && Position < prefix.Length && Position >= headLength)
        {
            do
            {
                int requested = Math.Min(65536, prefix.Length - headLength);
                int read = await input!.ReadAsync(prefix.AsMemory(headLength, requested), timeout.Token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                headLength += read;
                cursor = headLength;
            }
            while (Position >= headLength);
            int copied = Math.Min(headLength - (int)Position, buffer.Length);
            prefix.AsMemory((int)Position, copied).CopyTo(buffer);
            Position += copied;
            return copied;
        }
        if (cursor != Position) await ConnectAsync(Position, timeout.Token).ConfigureAwait(false);
        if (Length > 0 && Length - Position < buffer.Length) buffer = buffer[..(int)(Length - Position)];
        int count = await input!.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
        if (count == 0 && Length > Position) throw new EndOfStreamException();
        cursor = Position += count;
        if (Position > MusicHttp.MaxAudio) throw new InvalidDataException("单曲超过 384 MiB。");
        return count;
    }

    public void Dispose() => response?.Dispose();
}
