// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal static class MediaText
{
    static readonly UTF8Encoding utf8 = new(false, true);
    static readonly Encoding[] legacy;
    static readonly Regex cueFiles = new("^\\s*FILE\\s+(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan.FromMilliseconds(250));

    static MediaText()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        legacy = new[] { 54936, 950, 932 }.Select(code => Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)).ToArray();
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
        string folder = Path.GetDirectoryName(cuePath)!;
        return cueFiles.Matches(value).Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count(name => File.Exists(Path.Combine(folder, name)));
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
