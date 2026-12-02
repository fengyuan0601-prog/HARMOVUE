// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal sealed record ArtworkQuery(string Title, string Artist, int Year, bool Video, bool Series)
{
    static readonly Regex episode = new(@"[ ._\-(\[]S\d{1,2}(?:E\d{1,3})?\b|[ ._\-]*(?:第\s*\d{1,3}\s*[季集]|EP\s*\d{1,3}\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));
    static readonly Regex release = new(@"[ ._\-(\[](?:(?:2160|1080|720|480)[pi]|4K|BluRay|WEB[ ._-]?(?:DL|Rip)|HDTV|DVDRip|UHD|[xh]26[45])\b", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));
    static readonly Regex yearSuffix = new(@"[ ._\-(\[]((?:18[89]|19\d|20\d)\d)\s*[)\]]?$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));
    static readonly Regex recordingName = new(@"^(?:IMG|VID|DSC|MVI|PXL|WA|Screen[ _-]?Recording)[ _-]*\d", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    public string Key { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Video}|{Series}|{Year}|{Normalize(Title)}|{Normalize(Artist)}")));

    public static ArtworkQuery? From(Media media)
    {
        int year = media.Year is >= 1880 and <= 2099 ? (int)media.Year : 0;
        if (media.Kind == "music")
        {
            string title = Clean(media.Album), artist = Clean(media.AlbumArtist.Length > 0 ? media.AlbumArtist : media.Artist);
            return title.Length > 0 && artist.Length > 0 ? new(title, artist, year, false, false) : null;
        }
        string name = Clean(media.Title);
        if (name.Length == 0 || recordingName.IsMatch(name) || media.Category == "家庭视频") return null;
        Match episodeMatch = episode.Match(name), releaseMatch = release.Match(name);
        bool series = media.Category == "剧集" || episodeMatch.Success;
        if (media.Category is not ("电影" or "剧集" or "纪录片") && !episodeMatch.Success && !releaseMatch.Success) return null;
        if (episodeMatch.Success) name = name[..episodeMatch.Index];
        if (releaseMatch.Success && releaseMatch.Index < name.Length) name = name[..releaseMatch.Index];
        name = name.Trim(' ', '.', '-', '_');
        Match date = yearSuffix.Match(name);
        if (date.Success && date.Index > 0 && int.TryParse(date.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
        {
            year = parsed;
            name = name[..date.Index].TrimEnd(' ', '.', '-', '_');
        }
        if (name.Contains('_') || name.Contains('.')) name = name.Replace('_', ' ').Replace('.', ' ');
        return name.Length > 0 && (name.Any(char.IsLetter) || name.Length <= 4 && name.All(char.IsAsciiDigit)) ? new(name, "", year, true, series) : null;
    }

    static string Clean(string value)
    {
        if (value.Contains('\\') || value.Contains("://", StringComparison.Ordinal) || Path.IsPathFullyQualified(value)) return "";
        return string.Concat(value.Take(150).Select(c => char.IsControl(c) ? ' ' : c)).Trim();
    }

    internal static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToLowerInvariant();
    internal static bool Same(string a, string b) => a.Length > 0 && b.Length > 0 && Normalize(a) == Normalize(b);
}

internal sealed record ArtworkCredit(string Provider, string Source, string License, string Author);
internal sealed record ArtworkImage(byte[] Bytes, ArtworkCredit Credit);
