// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Security.Cryptography;
using System.Text;

namespace LocalMedia;

public static class Subtitles
{
    public static string NormalizeLanguage(string language) => language.ToLowerInvariant().Split('-')[0] switch { "chi" or "zho" or "chs" or "cht" => "zh", "eng" => "en", "jpn" => "ja", "kor" => "ko", "fra" => "fr", "deu" => "de", var value => value };
    public static string Language(string mediaPath, string subtitlePath)
    {
        string stem = Path.GetFileNameWithoutExtension(mediaPath), name = Path.GetFileNameWithoutExtension(subtitlePath);
        if (!name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)) return "";
        // "Movie.forced.zh.srt" names its language after a tag; use the first
        // segment that is a known language rather than only the first one.
        foreach (string segment in name[(stem.Length + 1)..].Split('.'))
        {
            string suffix = segment.ToLowerInvariant();
            if (NormalizeLanguage(suffix) is "zh" or "en" or "ja" or "ko" or "fr" or "de" or "es" or "ru" or "it") return suffix;
        }
        return "";
    }
    static readonly HashSet<string> text = new([".srt", ".ass", ".ssa", ".vtt"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> supported = new([".srt", ".ass", ".ssa", ".vtt", ".sup", ".idx", ".sub", ".mks"], StringComparer.OrdinalIgnoreCase);
    // Descriptive subtitle tags that may follow the media stem. Anything else
    // (numbers, edition or part names) indicates a different media file.
    static readonly HashSet<string> tags = new(
    [
        "forced", "sdh", "cc", "hi", "default", "full", "signs", "songs", "commentary",
        "chs", "cht", "sc", "tc", "gb", "big5", "简体", "繁体", "简中", "繁中", "中文", "中字", "英文", "双语", "中英", "简英", "繁英", "日文", "韩文"
    ], StringComparer.OrdinalIgnoreCase);
    static bool IsTagSegment(string segment)
    {
        if (segment.Length is 0 or > 24) return false;
        if (tags.Contains(segment)) return true;
        // ISO 639 language codes with an optional script/region: zh, eng, zh-Hans, pt-BR, es-419.
        if (System.Text.RegularExpressions.Regex.IsMatch(segment, "^[A-Za-z]{2,3}(?:[-_][A-Za-z0-9]{2,8})?$")) return true;
        // Combined tracks such as "chs&eng" or "zh+en".
        var parts = segment.Split('&', '+');
        return parts.Length > 1 && parts.All(part => part.Length > 0 && IsTagSegment(part));
    }
    // A sidecar belongs to a media file when it has the exact same stem, or the
    // stem followed only by language/tag segments. "Movie.2.zh.srt" therefore
    // belongs to "Movie.2.mkv", never to "Movie.mkv".
    internal static bool BelongsTo(string mediaPath, string subtitlePath)
    {
        string stem = Path.GetFileNameWithoutExtension(mediaPath), name = Path.GetFileNameWithoutExtension(subtitlePath);
        if (name.Equals(stem, StringComparison.OrdinalIgnoreCase)) return true;
        if (!name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)) return false;
        return name[(stem.Length + 1)..].Split('.').All(IsTagSegment);
    }
    public static IEnumerable<string> Discover(Media media)
    {
        var paths = Directory.Exists(media.Folder) ? Directory.EnumerateFiles(media.Folder).Where(p => supported.Contains(Path.GetExtension(p)) && BelongsTo(media.Path, p)) : [];
        return paths.Concat(media.ExternalSubtitles).Where(File.Exists).Where(p => !Path.GetExtension(p).Equals(".sub", StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.ChangeExtension(p, ".idx"))).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static string Prepare(string source, string codepage, string cache)
    {
        string result = Prepare(source, codepage, cache, out var lease);
        lease.Dispose();
        return result;
    }
    sealed class SourceLease : IDisposable { public void Dispose() { } }
    // The playback owner keeps this lease until the track/subtitles are removed.
    // Cache pressure or an explicit clear cannot delete a loaded converted file.
    public static string Prepare(string source, string codepage, string cache, out IDisposable lease)
    {
        lease = new SourceLease();
        if (!text.Contains(Path.GetExtension(source))) return source;
        if (new FileInfo(source).Length > 20 * 1024 * 1024)
        {
            if (codepage == "auto") return source;
            throw new IOException("字幕文件超过 20 MiB，请检查是否选错文件。");
        }
        byte[] bytes = MediaText.ReadBounded(source, "字幕文件", limitMiB: 20);
        string value;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }) || bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }) || bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff }))
        {
            using var stream = new MemoryStream(bytes);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            value = reader.ReadToEnd();
        }
        else
        {
            try { _ = new UTF8Encoding(false, true).GetString(bytes); return source; }
            catch (DecoderFallbackException) { }
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            if (codepage == "auto")
            {
                var tokens = Path.GetFileNameWithoutExtension(source).Split('.');
                string hint = tokens.LastOrDefault(token => token.ToLowerInvariant() is "cht" or "zh-tw" or "jpn" or "ja" or "chs" or "zh-cn")?.ToLowerInvariant() ?? "";
                int preferred = hint switch { "cht" or "zh-tw" => 950, "jpn" or "ja" => 932, "chs" or "zh-cn" => 54936, _ => 0 };
                try
                {
                    value = preferred == 0 ? MediaText.Decode(bytes)
                        : Encoding.GetEncoding(preferred, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
                }
                catch (DecoderFallbackException) { value = MediaText.Decode(bytes); }
                if (value.Contains('\0')) return source;
            }
            else
            {
                var encoding = Encoding.GetEncoding(codepage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                value = encoding.GetString(bytes);
            }
        }
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(source) + "|" + File.GetLastWriteTimeUtc(source).Ticks + "|" + bytes.Length + "|" + codepage)));
        string dest = Path.Combine(cache, "sub-" + key + Path.GetExtension(source));
        if (!MediaCache.TryWritePinned(cache, dest, new UTF8Encoding(false).GetBytes(value), out lease))
            throw new IOException("播放器缓存空间正被播放中的文件使用。请停止播放或清理缓存后重新加载字幕。");
        return dest;
    }
}
