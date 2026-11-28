// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class Store
{
    internal void SaveLyrics(Media media, SavedLyrics lyrics)
    {
        if (!lyrics.IsValid()) throw new ArgumentException("歌词为空或太长。", nameof(lyrics));
        lock (gate)
        {
            if (!ContainsRecord(media) || media.Kind != "music") throw new InvalidOperationException("歌曲已不在当前音乐库中。");
            var previous = media.DownloadedLyrics;
            media.DownloadedLyrics = lyrics;
            try { SaveCore([media], includeState: false); }
            catch
            {
                media.DownloadedLyrics = previous;
                throw;
            }
        }
    }
}
