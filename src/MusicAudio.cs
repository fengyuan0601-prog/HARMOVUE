// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net;

namespace LocalMedia;

// The same validated transport serves the in-memory player and the explicit
// "下载" action. Only the latter opens a destination file.
internal sealed class MusicAudio : IDisposable
{
    readonly OnlineTrack track;
    readonly AudioTarget target;
    readonly bool saving;
    readonly byte[] prefix = new byte[8192];
    HttpResponseMessage? response;
    Stream? input;
    int headLength;
    long cursor;
    internal long Length { get; private set; } = -1;
    internal long Position { get; private set; }
    internal string Extension { get; private set; } = "";
    internal double ExpectedDuration => target.Duration;
    internal string Digest => target.Digest;

    MusicAudio(OnlineTrack track, AudioTarget target, bool saving)
        => (this.track, this.target, this.saving) = (track, target, saving);

    internal static async Task<MusicAudio> OpenAsync(OnlineTrack track, bool download, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(download ? 60 : 24));
        var target = OnlineMusic.Resolve(track, download);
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
        response = await MusicHttp.SendAsync(track.Source, target.Uri, true, cancel, offset).ConfigureAwait(false);
        var h = response.Content.Headers;
        string mime = h.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        if (mime.StartsWith("text/", StringComparison.Ordinal) || mime is "application/json" or "application/xml"
            || h.ContentEncoding.Count != 0) throw new InvalidDataException("来源未返回原始音频。");
        long count = h.ContentLength ?? -1;
        if (offset == 0)
        {
            if (response.StatusCode == HttpStatusCode.PartialContent && (h.ContentRange?.From != 0 || h.ContentRange.Length != count))
                throw new InvalidDataException("来源只提供了音频片段。");
            if (count < 0) count = target.Bytes > 0 ? target.Bytes : -1;
            if (count > MusicHttp.MaxAudio) throw new InvalidDataException("单曲超过 384 MiB，请在来源页获取。");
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
        headLength = await input!.ReadAtLeastAsync(prefix, 4096, throwOnEndOfStream: false, cancel).ConfigureAwait(false);
        cursor = headLength;
        if (MusicDockDownload.LooksLikeError(prefix.AsSpan(0, headLength)))
            throw new InvalidDataException("来源返回了错误页面，请重新搜索。");
        Extension = Detect(prefix.AsSpan(0, headLength));
        if (headLength < 4096 || !FormatMatches(track.Format, Extension)) throw new InvalidDataException("音频格式无效或不受支持。");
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

    internal bool Seek(long position)
    {
        if (position < 0 || position > MusicHttp.MaxAudio || position > Length && Length >= 0
            || Length < 0 && position != Position) return false;
        Position = position;
        return true;
    }

    internal async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel)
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
