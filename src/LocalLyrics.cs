// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

public sealed record SavedLyrics(string Text, bool Timed)
{
    internal const int MaximumLength = 64 * 1024;
    internal const int MaximumAdjustmentMilliseconds = 60_000;
    internal bool IsValid() => !string.IsNullOrWhiteSpace(Text) && Text.Length <= MaximumLength && !Text.Contains('\0');
}

internal sealed record LyricsContent(string Text, List<(double Time, string Text)> Lines, bool TrackRelative = false)
{
    public string Preview => Lines.Count == 0 ? Text : string.Join(Environment.NewLine, Lines.Select(line => line.Text));
    public double Timeline(double position, double trackStart, int delayMilliseconds = 0) =>
        (TrackRelative ? position : position + trackStart) - delayMilliseconds / 1000d;
    public int FindLine(double time)
    {
        int low = 0, high = Lines.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Lines[middle].Time <= time) low = middle + 1;
            else high = middle;
        }
        return low - 1;
    }
}

internal static class LocalLyrics
{
    const int MaximumBytes = 2 * 1024 * 1024;
    static readonly SemaphoreSlim slots = new(2, 2);
    static readonly Regex stamp = new(@"\[(\d{1,5}):(\d{1,2}(?:\.\d{1,5})?)\]", RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));
    public static Task<LyricsContent> ReadTrackAsync(string mediaPath, SavedLyrics? downloaded, CancellationToken cancel) =>
        downloaded is { } saved && saved.IsValid()
            ? Task.Run(() => Parse(saved.Text, saved.Timed, trackRelative: true, cancel), cancel)
            : ReadAsync(mediaPath, cancel);

    internal static LyricsContent Parse(string text, bool timed, bool trackRelative, CancellationToken cancel)
    {
        var lines = new List<(double Time, string Text)>();
        int offsetMilliseconds = 0;
        if (timed)
            foreach (string line in text.Split('\n'))
            {
                cancel.ThrowIfCancellationRequested();
                var trimmed = line.AsSpan().Trim();
                if (trimmed.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("]")
                    && int.TryParse(trimmed[8..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset))
                {
                    offsetMilliseconds = offset;
                    continue;
                }
                string caption = stamp.Replace(line, "").Trim();
                foreach (Match match in stamp.Matches(line))
                    if (int.TryParse(match.Groups[1].Value, out int minutes) && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                        lines.Add((minutes * 60 + seconds, caption));
            }
        if (offsetMilliseconds != 0)
            for (int i = 0; i < lines.Count; i++) lines[i] = (lines[i].Time - offsetMilliseconds / 1000d, lines[i].Text);
        return new LyricsContent(text, lines.OrderBy(line => line.Time).ToList(), trackRelative);
    }

    public static async Task<LyricsContent> ReadAsync(string mediaPath, CancellationToken cancel)
    {
        var work = Task.Run(async () =>
        {
            await slots.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                cancel.ThrowIfCancellationRequested();
                string path = Path.ChangeExtension(mediaPath, ".lrc");
                if (!File.Exists(path)) path = Path.ChangeExtension(mediaPath, ".txt");
                if (!File.Exists(path)) return new LyricsContent("没有本地歌词", []);
                using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (source.Length > MaximumBytes) throw new IOException("歌词文件超过 2 MiB，无法显示。");
                using var bytes = new MemoryStream();
                var buffer = new byte[16384];
                int count;
                while ((count = await source.ReadAsync(buffer, cancel).ConfigureAwait(false)) != 0)
                {
                    if (bytes.Length + count > MaximumBytes) throw new IOException("歌词文件超过 2 MiB，无法显示。");
                    bytes.Write(buffer, 0, count);
                }
                byte[] raw = bytes.ToArray(); string text;
                if (raw.Length >= 2 && (raw[0] == 0xff && raw[1] == 0xfe || raw[0] == 0xfe && raw[1] == 0xff))
                    text = (raw[0] == 0xff ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(raw, 2, raw.Length - 2);
                else
                    try { text = new UTF8Encoding(false, true).GetString(raw).TrimStart('\uFEFF'); }
                    catch (DecoderFallbackException) { text = Encoding.GetEncoding(936).GetString(raw); }
                return Parse(text, timed: true, trackRelative: false, cancel);
            }
            finally { slots.Release(); }
        }, cancel);
        return await work.WaitAsync(cancel).ConfigureAwait(false);
    }
}
