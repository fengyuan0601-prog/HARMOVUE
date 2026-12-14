// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal static class MediaText
{
    static readonly UTF8Encoding utf8 = new(false, true);
    static readonly Encoding[] legacy, playlistExtra;
    static readonly Regex cueFiles = new("^\\s*FILE\\s+(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan.FromMilliseconds(250));

    static MediaText()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        legacy = new[] { 54936, 950, 932 }.Select(code => Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)).ToArray();
        playlistExtra = new[] { 949, 1252 }.Select(code => Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)).ToArray();
    }

    internal static byte[] ReadBounded(string path, string label, CancellationToken cancel = default, int limitMiB = 2)
    {
        cancel.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        if (length > limitMiB * 1024L * 1024) throw new InvalidDataException($"{label}超过 {limitMiB} MiB，无法读取。");
        byte[] bytes = new byte[(int)length];
        for (int i = 0; i < bytes.Length;)
        {
            cancel.ThrowIfCancellationRequested();
            int read = stream.Read(bytes, i, Math.Min(32768, bytes.Length - i));
            if (read == 0) throw new EndOfStreamException();
            i += read;
        }
        if (stream.ReadByte() != -1) throw new IOException($"读取期间{label}发生变化，请重试。");
        return bytes;
    }

    internal static string Decode(byte[] bytes, string? cuePath = null)
    {
        using (var stream = new MemoryStream(bytes, writable: false))
        using (var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: true))
        {
            try { return reader.ReadToEnd(); }
            catch (DecoderFallbackException) { }
        }

        string? best = null;
        int bestFiles = -1, bestJapanese = -1;
        foreach (Encoding encoding in legacy)
        {
            string decoded;
            try { decoded = encoding.GetString(bytes); }
            catch (DecoderFallbackException) { continue; }
            int matches = cuePath == null ? 0 : ResolvableCueFiles(decoded, cuePath);
            int japanese = encoding.CodePage == 932 ? KanaRun(decoded) : 0;
            if (matches > bestFiles || matches == bestFiles && japanese > bestJapanese)
            {
                best = decoded; bestFiles = matches; bestJapanese = japanese;
            }
        }
        return best ?? Encoding.GetEncoding(1252).GetString(bytes);
    }

    static int ResolvableCueFiles(string value, string cuePath)
    {
        // Only names inside the sheet's own folder are tested, never a share.
        return cueFiles.Matches(value).Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count(name => Scanner.ResolveCueFile(cuePath, name) is { } file && File.Exists(file));
    }

    // M3U without a BOM: UTF-8 when valid, otherwise the legacy encoding under
    // which the most listed local entries exist (GB18030, Big5, Shift-JIS,
    // Korean, Western), so a Big5 or Korean playlist is not read as GB18030.
    internal static string DecodePlaylist(byte[] bytes, string folder)
    {
        using (var stream = new MemoryStream(bytes, writable: false))
        using (var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: true))
        {
            try { return reader.ReadToEnd(); }
            catch (DecoderFallbackException) { }
        }
        string? best = null;
        int bestFiles = -1;
        foreach (Encoding encoding in legacy.Concat(playlistExtra))
        {
            string decoded;
            try { decoded = encoding.GetString(bytes); }
            catch (DecoderFallbackException) { continue; }
            int matches = decoded.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).Take(200)
                .Count(line => LocalEntryExists(line, folder));
            if (matches > bestFiles) { best = decoded; bestFiles = matches; }
        }
        return best ?? Encoding.GetEncoding(1252).GetString(bytes);
    }

    static bool LocalEntryExists(string entry, string folder)
    {
        try
        {
            if (SafeValues.IsNetworkPath(entry) || entry.Contains("://", StringComparison.Ordinal)) return false;
            string path = Path.GetFullPath(entry, folder);
            return !SafeValues.IsNetworkPath(path) && PlaylistFiles.AllowedEntry(path, folder) && File.Exists(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return false; }
    }

    static int KanaRun(string value)
    {
        int current = 0, longest = 0;
        foreach (char c in value)
        {
            current = c is >= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fc' ? current + 1 : 0;
            longest = Math.Max(current, longest);
        }
        return longest >= 3 ? longest : 0;
    }
}
