// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class Store
{
    internal void SaveLyrics(Media media, SavedLyrics? lyrics) => UpdateLyrics(media, lyrics, media.LyricsDelayMilliseconds);

    internal void AdjustLyrics(Media media, int delayMilliseconds) => UpdateLyrics(media, media.DownloadedLyrics, delayMilliseconds);

    void UpdateLyrics(Media media, SavedLyrics? lyrics, int delayMilliseconds)
    {
        if (lyrics is { } saved && !saved.IsValid()) throw new ArgumentException("歌词为空或太长。", nameof(lyrics));
        if (delayMilliseconds is < -SavedLyrics.MaximumAdjustmentMilliseconds or > SavedLyrics.MaximumAdjustmentMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(delayMilliseconds));
        lock (gate)
        {
            if (!ContainsRecord(media) || media.Kind != "music") throw new InvalidOperationException("歌曲已不在当前音乐库中。");
            var previous = media.DownloadedLyrics;
            int previousDelay = media.LyricsDelayMilliseconds;
            media.DownloadedLyrics = lyrics;
            media.LyricsDelayMilliseconds = delayMilliseconds;
            try { SaveCore([media], includeState: false); }
            catch
            {
                media.DownloadedLyrics = previous;
                media.LyricsDelayMilliseconds = previousDelay;
                throw;
            }
        }
    }
}
