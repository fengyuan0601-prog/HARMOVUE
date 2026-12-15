// SPDX-License-Identifier: MIT
// Copyright (c) 2026 HRuiCcc
// Copyright (c) 2026 HARMOVUE contributors
// C# adaptation of musicdock/download.py and musicdock/textutils.py from
// https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4
// Permission notice and disclaimer: ../licenses/RuiC-MusicDock-MIT.txt

using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

// These helpers have no network or filesystem access. HARMOVUE decides which
// recordings are eligible and verifies the entire file before a rename.
internal static class MusicDockDownload
{
    const int MaxFilenameBytes = 180;
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    internal static string FileStem(string value)
    {
        string normalized = value.Normalize(NormalizationForm.FormKC);
        var output = new StringBuilder();
        foreach (Rune r in normalized.EnumerateRunes())
        {
            if (r.Value is >= 0x1f000 and <= 0x1faff or >= 0x2600 and <= 0x27bf or 0xfe0f or 0x200d) continue;
            if (r.IsBmp && (Invalid.Contains((char)r.Value) || Rune.IsControl(r) ||
                r.Value is >= 0x202a and <= 0x202e or >= 0x2066 and <= 0x2069)) output.Append(' ');
            else output.Append(r.ToString());
        }
        string stem = Regex.Replace(output.ToString(), @"\s+", " ").Trim(' ', '.');
        if (Regex.IsMatch(stem, @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9]) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) stem = "_" + stem;
        // Truncate at a complete Unicode scalar even on a Windows volume.
        int bytes = 0, chars = 0;
        foreach (Rune r in stem.EnumerateRunes())
        {
            bytes += r.Utf8SequenceLength;
            if (bytes > MaxFilenameBytes) break;
            chars += r.Utf16SequenceLength;
        }
        stem = stem[..chars].TrimEnd(' ', '.');
        return stem.Length == 0 ? "未命名" : stem;
    }

    internal static string TrackStem(string artist, string title)
    {
        string safeTitle = FileStem(title);
        if (string.IsNullOrWhiteSpace(artist)) return safeTitle;
        string joined = FileStem(artist + " - " + title);
        // Long credits must not crowd out the song title. All contributors
        // remain attached to the record in the library.
        return joined.EndsWith(safeTitle, StringComparison.Ordinal) ? joined : safeTitle;
    }

    internal static bool LooksLikeError(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("\uFEFF"u8)) head = head[3..];
        while (head.Length > 0 && head[0] is 9 or 10 or 13 or 32) head = head[1..];
        return head.Length > 0 && head[0] is (byte)'<' or (byte)'{' or (byte)'[';
    }

    internal static bool IsPreview(double expected, double actual, long bytes) =>
        expected >= 30 && actual > 0 && (actual < Math.Min(expected * .6, expected - 15) || bytes < 32 * 1024);

    // Two seconds of monotonic samples. Bound memory even for very fast streams.
    internal sealed class Rate
    {
        readonly Queue<(long Time, long Bytes)> window = new([(0L, 0L)]);

        internal double Update(long milliseconds, long written)
        {
            window.Enqueue((milliseconds, written));
            while (window.Count > 1 && (milliseconds - window.Peek().Time > 2000 || window.Count > 32))
                window.Dequeue();
            var first = window.Peek();
            long elapsed = milliseconds - first.Time;
            return elapsed > 200 ? Math.Max(0, written - first.Bytes) * 1000d / elapsed : 0;
        }
    }
}
