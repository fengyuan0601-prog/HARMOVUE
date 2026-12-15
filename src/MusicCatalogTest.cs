// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text.Json;

namespace LocalMedia;

// Small synthetic responses for the same parsers used by the real providers.
// Deliberately omit, alter and revoke permissions without contacting a service.
internal static class MusicCatalogTest
{
    static JsonElement Parse(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    static bool CannotDownload(OnlineTrack track)
    {
        try { OnlineMusic.Resolve(track, true); return false; }
        catch (InvalidDataException) { return true; }
    }

    internal static void Run(Action<bool, string> check)
    {
        check(OnlineMusic.Sources.Select(OnlineMusic.Name).Distinct().Count() == 8, "Eight distinct in-app catalogues");
        check(OnlineMusic.AllSources.All(s => OnlineMusic.SearchAsync(s, " ", default).GetAwaiter().GetResult().Error != null
            && OnlineMusic.SearchAsync(s, new string('x', 101), default).GetAwaiter().GetResult().Error != null),
            "Reject empty and overlong queries for every source");
        check(OnlineMusic.ReadLicense("https://creativecommons.org/licenses/by-nc-sa/3.0/us/") == "CC BY-NC-SA 3.0 US"
            && OnlineMusic.ReadLicense("https://creativecommons.org/licenses/by-nc-sa/4.0/us/") == ""
            && OnlineMusic.ReadLicense("https://creativecommons.org/publicdomain/mark/1.0/us/") == "", "Recognize only supported license variants");
        check(OnlineMusic.AllSources.All(s => !MusicHttp.Allowed(new("https://ccmixter.org.example.org/content/a.mp3"), s, true)
            && !MusicHttp.Allowed(new("https://incompetech.com:9043/music/royalty-free/mp3-royaltyfree/a.mp3"), s, true)
            && !MusicHttp.Allowed(new("https://api.openverse.org/v1/audio/#item"), s, false)), "Reject lookalike hosts, alternate ports and fragments");
        check(!MusicHttp.Allowed(new("https://ccmixter.org/api/query"), MusicSource.CcMixter, true)
            && !MusicHttp.Allowed(new("https://api.openverse.org/v1/audio/"), MusicSource.Jamendo, true)
            && !MusicHttp.Allowed(new("https://www.scottbuckley.com.au/library/a.mp3"), MusicSource.ScottBuckley, true)
            && !MusicHttp.Allowed(new("https://incompetech.com/music/royalty-free/pieces.json"), MusicSource.Incompetech, true),
            "Keep catalogue and media destinations separate");

        const string audius = """
            {"data":[{"id":"ABc1","title":"Song","user":{"name":"Artist"},"permalink":"/artist/song",
              "duration":93,"is_streamable":true,"is_stream_gated":false,"is_downloadable":true,
              "access":{"stream":true,"download":true},"is_download_gated":false,"download_conditions":null,
              "orig_filename":"Song.wav","orig_file_cid":"fileA",
              "download":{"url":"https://val001.open-audio-validator.com/tracks/cidstream/fileA"}}]}
            """;
        var audio = OnlineMusic.Audius(audius).Single();
        check(audio.Download && audio.Origin.Valid() && audio.SaveFormat == "WAV" && audio.Format == "MP3"
            && audio.Audio == "" && audio.RecordId == "fileA", "Keep Audius original format and identity without its transient address");
        check(OnlineMusic.Resolve(audio, true).Uri.AbsolutePath == "/v1/tracks/ABc1/download"
            && OnlineMusic.Resolve(audio, false).Uri.AbsolutePath == "/v1/tracks/ABc1/stream" && CannotDownload(audio with { RecordId = "" }),
            "Audius uses distinct stream and download resources");
        foreach (var (field, value) in new (string Field, string Value)[]
        {
            ("\"is_downloadable\":true", "\"is_downloadable\":false"), ("\"is_download_gated\":false", "\"is_download_gated\":true"),
            ("\"download_conditions\":null", "\"download_conditions\":{}"), ("\"download\":true", "\"download\":false"),
            ("orig_filename", "absent"), ("orig_file_cid", "absent"), ("/cidstream/fileA", "/cidstream/fileB"),
            ("val001.open-audio-validator.com", "example.org")
        })
        {
            var stream = OnlineMusic.Audius(audius.Replace(field, value)).Single();
            check(stream.CanPlay && !stream.Download && CannotDownload(stream), "Audius stream only when changing " + field);
        }
        check(!OnlineMusic.Audius(audius.Replace("\"stream\":true", "\"stream\":false")).Any(), "Respect revoked stream access");

        const string remix = """
            [{"upload_id":"27","upload_name":"Mix","file_page_url":"https://ccmixter.org/files/artist/27",
              "user_name":"Artist","license_url":"https://creativecommons.org/licenses/by/4.0/",
              "files":[{"file_id":"90","file_upload":"27","file_order":0,"file_is_remote":0,"file_rawsize":65000,
                "file_format_info":{"media-type":"audio","default-ext":"mp3","ps":"1:20"},
                "download_url":"https://ccmixter.org/content/artist/song.mp3","file_extra":{"sha1":"AAAQEAYEAUDAOCAJBIFQYDIOB4IBCEQT"}},
                {"file_id":"91","file_upload":"27","file_order":1,"file_rawsize":130000,
                "file_format_info":{"media-type":"audio","default-ext":"flac","ps":"1:20"},
                "download_url":"https://ccmixter.org/content/artist/stem.flac","file_extra":{"sha1":"AAAQEAYEAUDAOCAJBIFQYDIOB4IBCEQT"}}]}]
            """;
        var mix = OnlineMusic.CcMixterTracks(remix).Single();
        check(mix.Id == "27/90" && mix.Format == "MP3" && mix.Duration == 80 && mix.Origin.Valid()
            && OnlineMusic.Resolve(mix, true).Digest == "000102030405060708090A0B0C0D0E0F10111213", "ccMixter primary mix and base32 SHA-1");
        check(!OnlineMusic.CcMixterTracks(remix.Replace("song.mp3", "song.exe")).Any()
            && !OnlineMusic.CcMixterTracks(remix.Replace("remote\":0", "remote\":1")).Any()
            && !OnlineMusic.CcMixterTracks(remix.Replace("artist/27", "artist/28")).Any()
            && OnlineMusic.Base32Sha1(new string('1', 32)) == "", "No remote file, unrelated upload or silent substitution of a stem");

        const string jamendo = """
            {"source":"jamendo","provider":"jamendo","id":"01234567-1234-4321-8234-012345678901",
             "title":"Title","creator":"Artist","foreign_landing_url":"https://www.jamendo.com/track/42",
             "url":"https://prod-1.storage.jamendo.com/?trackid=42&format=mp32","duration":152000,
             "license_url":"https://creativecommons.org/licenses/by/4.0/","license":"by","license_version":"4.0","mature":false}
            """;
        var jam = OnlineMusic.JamendoTracks([Parse(jamendo)]).Single();
        MusicResults[] batches =
        [
            new(audio.Source, [audio, audio with { Id = "A2", Title = "Song Two" },
                audio with { Id = "A3", Title = "Song Three", Download = false }]),
            new(mix.Source, [mix with { Title = "Other Song" }]),
            new(jam.Source, [jam with { Title = "Song Suite" }])
        ];
        var ranked = MainWindow.RankOnline(batches, "Song", false);
        check(ranked.Count == 5 && ranked[0] == audio && ranked.Take(3).Select(t => t.Source).Distinct().Count() == 3
            && ranked.SequenceEqual(MainWindow.RankOnline(batches.Reverse(), "Song", false))
            && MainWindow.RankOnline(batches, "Song", true).Select(t => t.Key).SequenceEqual(ranked.Where(t => t.Download).Select(t => t.Key)),
            "Rank exact titles and varied sources consistently regardless of response order");
        check(jam.Download && jam.Origin.Valid() && jam.Duration == 152
            && OnlineMusic.Resolve(jam, false).Uri.AbsoluteUri == jam.Audio
            && OnlineMusic.Resolve(jam, true).Uri.AbsolutePath == "/download/track/42/mp32/", "Jamendo independent attachment resource");
        var disabled = OnlineMusic.JamendoTracks([Parse(jamendo.Replace("\"mature\"", "\"audiodownload_allowed\":false,\"mature\""))]).Single();
        check(!disabled.Download && CannotDownload(disabled) && CannotDownload(jam with { RecordId = "" })
            && !OnlineMusic.JamendoTracks([Parse(jamendo.Replace("trackid=42", "trackid=43")),
                Parse(jamendo.Replace("/by/4.0/", "/by-sa/4.0/")), Parse(jamendo.Replace("\"jamendo\"", "\"other\""))]).Any(),
            "Jamendo blocked download, mismatched ID, license or source");

        const string fma = """
            {"metadata":{"identifier":"abc","mediatype":"audio","creator":"Artist","collection":["audio","freemusicarchive"],
              "licenseurl":"https://creativecommons.org/licenses/by-nc-sa/3.0/us/"},
             "files":[{"name":"Song.mp3","source":"original","length":"78","size":123456,"md5":"0123456789abcdef0123456789abcdef"}]}
            """;
        static List<OnlineTrack> Fma(string value) => OnlineMusic.ArchiveTracks(MusicSource.FreeMusicArchive, "abc", Parse(value));
        var archive = Fma(fma).Single();
        check(archive.Origin.Valid() && OnlineMusic.Resolve(archive, true).Uri.AbsoluteUri == "https://archive.org/download/abc/Song.mp3"
            && OnlineMusic.ArchiveTracks(MusicSource.Archive, "abc", Parse(fma)).Count == 0, "FMA collection originals stay separate from Archive FLAC");
        check(Fma(fma.Replace("freemusicarchive", "other")).Count == 0 && Fma(fma.Replace("original", "derivative")).Count == 0
            && Fma(fma.Replace("Song.mp3", "../Song.mp3")).Count == 0 && Fma(fma.Replace("\"files\"", "\"is_dark\":true,\"files\"")).Count == 0,
            "Reject non-FMA, derivative, invalid path or hidden archive");

        const string pieces = """
            [{"isrc":"USABC1234567","filename":"Original song.mp3","title":"Original","length":"03:08"}]
            """;
        var piece = OnlineMusic.IncompetechTracks(pieces).Single();
        check(piece.Duration == 188 && piece.Origin.Valid() && OnlineMusic.Resolve(piece, true).Uri.AbsolutePath.EndsWith("/Original%20song.mp3", StringComparison.Ordinal)
            && !OnlineMusic.IncompetechTracks(pieces.Replace("Original song", "../song")).Any()
            && !OnlineMusic.IncompetechTracks(pieces.Replace("USABC", "1")).Any(), "Incompetech ISRC, duration and file name");
        const string post = """
            {"id":15,"link":"https://www.scottbuckley.com.au/library/song/","title":{"rendered":"Song"},"content":{"rendered":
            "<a href=\"https://creativecommons.org/licenses/by/4.0/\" rel=\"license\">CC</a><a href=\"https://www.scottbuckley.com.au/library/wp-content/uploads/2024/09/song.mp3\" download>MP3</a>"}}
            """;
        var attachment = Parse("""
            [{"source_url":"https://www.scottbuckley.com.au/library/wp-content/uploads/2024/09/song.mp3",
              "media_details":{"dataformat":"mp3","length":133,"filesize":1234567}}]
            """);
        var buckley = OnlineMusic.BuckleyTracks([Parse(post)], attachment).Single();
        check(buckley.Origin.Valid() && OnlineMusic.Resolve(buckley, true).Bytes == 1234567
            && !OnlineMusic.BuckleyTracks([Parse(post.Replace("download", "listen")), Parse(post.Replace("/by/", "/by-nc/")),
                Parse(post.Replace("song.mp3", "other.mp3"))], attachment).Any(), "Scott Buckley requires license, download and matching attachment");
        foreach (var track in new[] { audio, mix, jam, archive, piece, buckley })
        {
            var origin = track.Origin;
            check(!(origin with { Source = "Other" }).Valid() && !(origin with { Author = "" }).Valid()
                && !(origin with { Page = "https://example.org/" }).Valid() && !(origin with { License = "unverified" }).Valid(),
                "Reject mismatched saved credit for " + track.Source);
        }
    }
}
