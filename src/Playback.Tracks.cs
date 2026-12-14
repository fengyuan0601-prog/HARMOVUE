// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalMedia;

// Track numbers are local to one mux. Do not persist libmpv's transient
// external filenames or assume that an old number still carries the same dub.
public sealed record TrackHint(string Signature, long Size, long Modified)
{
    internal bool ValidFor(string id) => id is not ("auto" or "no") && Signature is { Length: 64 } && Signature.All(char.IsAsciiHexDigit);
}

internal sealed record MediaTrack(string Id, string Title, string Language, string Codec, string Channels,
    bool External, bool Default, bool Selected)
{
    public string Label => string.Join(" · ", new[] { Id, Title, Language, Codec, External ? "外挂" : "" }.Where(x => x.Length > 0));
    string Signature => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('\0', Title.Trim(), Language, Codec, Channels, External ? "external" : "embedded").ToUpperInvariant())));
    internal TrackHint Hint(Media item) => new(Signature, item.Size, item.ModifiedUtc.Ticks);

    internal static string Resolve(Media media, string choice, TrackHint? hint, MediaTrack[] tracks)
    {
        if (choice is "auto" or "no") return choice;
        if (hint == null) return tracks.Any(t => t.Id == choice) ? choice : "auto";
        var matches = tracks.Where(t => t.Signature == hint.Signature).ToArray();
        if (matches.Length == 1) return matches[0].Id;
        // Identical tracks have no unique tag. Only trust their old positions
        // while the backing file is unchanged and the old number still matches.
        return hint.Size == media.Size && hint.Modified == media.ModifiedUtc.Ticks && matches.Any(t => t.Id == choice)
            ? choice : "auto";
    }

    internal static MediaTrack[] Parse(string json, string property)
    {
        string type = property switch { "sid" => "sub", "aid" => "audio", _ => throw new ArgumentException(nameof(property)) };
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        var tracks = new List<MediaTrack>();
        foreach (var track in doc.RootElement.EnumerateArray())
        {
            string Field(string key) => track.TryGetProperty(key, out var value) ? value.ToString() : "";
            bool Flag(string key) => track.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
            if (Field("type") != type) continue;
            tracks.Add(new(Field("id"), Field("title"), Field("lang"), Field("codec"), Field("demux-channel-count"),
                Flag("external"), Flag("default"), Flag("selected")));
        }
        return tracks.ToArray();
    }
}

public sealed partial class Playback
{
    internal long? TrackEntry => !Opening && currentEntry is long key && TryNativeEntry(out long live) && key == live ? key : null;
    internal MediaTrack[] Tracks(string property) => Current == null ? [] : MediaTrack.Parse(Engine.Get("track-list"), property);

    void RestoreTrack(string property, Media item, bool subtitlesReady = false)
    {
        var (choice, hint) = property == "sid" ? (item.Subtitle, item.SubtitleHint) : (item.Audio, item.AudioHint);
        if (choice == "no" || choice == "auto" && !subtitlesReady) { Engine.Set(property, choice); return; }
        var tracks = Tracks(property);
        string id = MediaTrack.Resolve(item, choice, hint, tracks);
        if (id == "auto" && subtitlesReady && tracks.Length > 0)
        {
            string[] languages = store.State.SubtitleLanguages.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(Subtitles.NormalizeLanguage).ToArray();
            int Score(MediaTrack track)
            {
                int rank = Array.IndexOf(languages, Subtitles.NormalizeLanguage(track.Language));
                return (rank < 0 ? 1000 : rank * 10) + (track.Default ? 0 : 1);
            }
            id = tracks.MinBy(Score)!.Id;
        }
        Engine.Set(property, id);
        if (hint == null && choice == id && id != "auto" && (property == "aid" || subtitlesReady))
            RememberTrack(item, property, id, tracks);
    }

    void RememberTrack(Media item, string property, string id, MediaTrack[] tracks)
    {
        if (!SafeValues.IsTrackChoice(id)) return;
        var hint = tracks.FirstOrDefault(t => t.Id == id)?.Hint(item);
        if (property == "sid") (item.Subtitle, item.SubtitleHint) = (id, hint);
        else (item.Audio, item.AudioHint) = (id, hint);
        store.SaveMetadata(item);
    }

    void RememberSubtitle(Media item, string path)
    {
        if (!item.ExternalSubtitles.Contains(path, StringComparer.OrdinalIgnoreCase)) item.ExternalSubtitles.Add(path);
        RememberTrack(item, "sid", Engine.Get("sid"), Tracks("sid"));
    }

    public void SelectTrack(string property, string value)
    {
        if (property is not ("sid" or "aid") || !SafeValues.IsTrackChoice(value)) throw new ArgumentException("无效的媒体轨道。");
        if (Current is not { } item || TrackEntry == null) return;
        var tracks = Tracks(property);
        if (value is not ("auto" or "no") && !tracks.Any(t => t.Id == value)) return;
        // A manual load may still be waiting for disk I/O. A later explicit
        // choice wins, including "off". Automatic sidecar discovery may finish.
        if (property == "sid" && pendingSubtitleSelection) CancelSubtitles();
        Engine.Set(property, value);
        TrackChanged();
        RememberTrack(item, property, value, tracks);
    }

    public void ReloadSubtitles()
    {
        if (Current == null || Engine.Get("idle-active") == "yes") return;
        foreach (var track in Tracks("sid").Where(t => t.External)) Engine.Command("sub-remove", track.Id);
        ReleaseSubtitleLeases();
        Engine.Set("sid", "auto");
        RememberTrack(Current, "sid", "auto", []);
        ScheduleSubtitles();
        TrackChanged();
    }
}
