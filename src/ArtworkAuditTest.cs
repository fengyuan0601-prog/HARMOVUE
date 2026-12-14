// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

internal static class ArtworkAuditTest
{
    public static void Run(string data, Action<bool, string> check)
    {
        string root = Path.Combine(data, "audit-fixes"), mediaRoot = Path.Combine(root, "media");
        Directory.CreateDirectory(mediaRoot);
        string before = Path.Combine(mediaRoot, "original.mp4"), after = Path.Combine(mediaRoot, "renamed.mp4");
        File.WriteAllText(before, "owned rename fixture");
        var song = new Media { Path = Path.Combine(mediaRoot, "one.flac"), Album = "Discovery", Artist = "Daft Punk", Kind = "music" };
        var secondSong = new Media { Path = Path.Combine(mediaRoot, "two.flac"), Album = "Discovery", Artist = "Daft Punk", Kind = "music" };
        var index = new Media { Path = before, Size = new FileInfo(before).Length, ModifiedUtc = File.GetLastWriteTimeUtc(before), Kind = "video", Title = "original",
            Position = 4, Watch = "未看完", Favorite = true, Bookmarks = [2] };
        string database = Path.Combine(root, "store");
        using (var store = new Store(database))
        {
            store.Upsert([song, secondSong, index]);
            int browse = store.Revision, search = store.SearchRevision;
            song.Position = 8;
            store.SavePlayback(song);
            check(store.Revision == browse && store.SearchRevision == search, "progress-only checkpoints keep the browsing and search snapshots valid");
            song.Title = "Updated search record";
            store.SaveMetadata(song);
            check(store.Revision > browse && store.SearchRevision > search, "changing searchable metadata invalidates both snapshots");

            File.Move(before, after);
            var moved = store.ApplyMoves(Store.VerifyMoves([new(before, after)], [mediaRoot], default), default);
            check(moved.Count == 1 && store.BrowsableMedia().Contains(index) && index.Path == after && index.Position == 4 && index.Favorite,
                "watched rename keeps the same video record and its progress");

            string anotherPath = Path.Combine(mediaRoot, "rescanned.mp4");
            File.Move(after, anotherPath);
            var duplicate = new Media { Path = anotherPath, Kind = "video", Title = "rescanned", Bookmarks = [3],
                SubCodepage = "big5", Audio = "2", Subtitle = "no", SubDelay = 0.5, AudioDelay = -0.3 };
            var english = new MediaTrack("2", "English", "eng", "aac", "2", false, true, true);
            var chinese = english with { Id = "1", Title = "普通话", Language = "chi" };
            var hint = duplicate.AudioHint = english.Hint(duplicate);
            check(MediaTrack.Resolve(duplicate, "2", hint, [english with { Id = "1", Default = false }, chinese with { Id = "2" }]) == "1"
                && MediaTrack.Resolve(duplicate, "2", hint, [chinese with { Id = "2" }]) == "auto"
                && MediaTrack.Resolve(duplicate, "no", null, [english]) == "no",
                "track order follows metadata, missing selections fall back and an explicit off stays off");
            var identical = new[] { english, english with { Id = "1" } };
            check(MediaTrack.Resolve(duplicate, "2", hint, identical) == "2"
                && MediaTrack.Resolve(duplicate, "2", hint with { Size = hint.Size + 1 }, identical) == "auto"
                && MediaTrack.Resolve(duplicate, "2", null, [english]) == "2"
                && MediaTrack.Resolve(duplicate, "2", null, [chinese]) == "auto",
                "ambiguous tracks use a number only for an unchanged source, legacy IDs need a live track");
            store.Upsert([duplicate]);
            store.State.Video.Queue = [index.Id, duplicate.Id, index.Id];
            store.State.Lists.Add(new MediaList { Name = "Test", Video = true, Items = [duplicate.Id] });
            store.RefreshVideoFiles(default, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { after });
            var recovered = store.RecoverMissingVideo(index, duplicate, null, default);
            check(index.AudioHint == hint && index is { SubCodepage: "big5", Audio: "2", Subtitle: "no", SubDelay: 0.5, AudioDelay: -0.3 },
                "manual recovery retains saved track choices, encoding and sync from the other copy");
            check(recovered.RemovedId == duplicate.Id && store.FindById(duplicate.Id) == null && store.FindById(index.Id) is { Favorite: true, Position: 4 }
                && index.Path == anotherPath && index.Bookmarks.SequenceEqual([2d, 3d]) && store.State.Video.Queue.All(id => id == index.Id)
                && store.State.Lists[0].Items.Single() == index.Id && File.Exists(anotherPath), "manual recovery merges the duplicate and preserves all queue occurrences and collection references");

            const string text = "[offset:1000]\n[00:02.00]First\n[00:04.00]Second";
            store.SaveLyrics(song, new SavedLyrics(text, true));
            store.AdjustLyrics(song, 200);
            var lyrics = LocalLyrics.ReadTrackAsync(song.Path, song.DownloadedLyrics, default).GetAwaiter().GetResult();
            check(lyrics.Lines[0].Time == 1 && lyrics.Lines[1].Time == 3 && lyrics.Timeline(1.2, 0, song.LyricsDelayMilliseconds) == 1,
                "LRC global advance and per-track delay compose on the track timeline");
        }
        using (var store = new Store(database))
        {
            var saved = store.FindById(song.Id)!;
            check(saved.LyricsDelayMilliseconds == 200 && store.FindById(index.Id)?.Path.EndsWith("rescanned.mp4", StringComparison.Ordinal) == true,
                "renamed path and lyrics adjustment persist on reopen");
            File.WriteAllText(Path.ChangeExtension(saved.Path, ".lrc"), "[00:00.00]Local original");
            store.SaveLyrics(saved, null);
            var local = LocalLyrics.ReadTrackAsync(saved.Path, saved.DownloadedLyrics, default).GetAwaiter().GetResult();
            check(local.Lines.Single().Text == "Local original" && saved.LyricsDelayMilliseconds == 200, "restoring local lyrics keeps the per-song calibration");
        }

        check(!new AppState().ArtworkEnabled && !new AppState { OnlineArtwork = true }.ArtworkEnabled
            && ArtworkQuery.From(new Media { Kind = "video", Title = "张三和李四的婚礼 2021" }) == null
            && ArtworkQuery.From(new Media { Kind = "video", Title = "体检报告录屏" }) == null,
            "new libraries opt out of remote artwork and unlabeled private videos do not produce queries");
        string renamedRoot = Path.Combine(mediaRoot, "folder.moves");
        Directory.CreateDirectory(renamedRoot);
        string original = Path.Combine(renamedRoot, "same.mp4");
        File.WriteAllText(original, "unique scanner move fixture");
        using (var store = new Store(database))
        {
            var moved = Scanner.Read(original);
            moved.Favorite = true; moved.Position = 15;
            store.Upsert([moved]);
            string relocated = Path.Combine(mediaRoot, "folder.renamed");
            Directory.Move(renamedRoot, relocated);
            Scanner.Scan(store, mediaRoot, new Progress<string>(), default).GetAwaiter().GetResult();
            check(store.FindById(moved.Id) is { Favorite: true, Position: 15 } current
                && current.Path == Path.Combine(relocated, "same.mp4"),
                "reopened directory scan reconciles an unwatched rename without losing identity or progress");
        }
        string oldAlbum = Path.Combine(mediaRoot, "Album.Old"), newAlbum = Path.Combine(mediaRoot, "Album.New");
        Directory.CreateDirectory(oldAlbum);
        File.WriteAllText(Path.Combine(oldAlbum, "track.flac"), "unique music move fixture");
        string trackId, goneId;
        using (var store = new Store(database))
        {
            var track = Scanner.Read(Path.Combine(oldAlbum, "track.flac"));
            track.Favorite = true; track.LyricsDelayMilliseconds = 300;
            store.Upsert([track]); trackId = track.Id;
            store.State.Lists.Add(new MediaList { Name = "Songs", Items = [track.Id] }); store.SaveState();
            Directory.Move(oldAlbum, newAlbum);
            Scanner.Scan(store, mediaRoot, new Progress<string>(), default).GetAwaiter().GetResult();
            check(track.Kind == "music" && store.FindById(track.Id) is { Favorite: true, LyricsDelayMilliseconds: 300 } current
                && current.Path == Path.Combine(newAlbum, "track.flac") && store.Media.Count(m => m.Path.EndsWith("track.flac", StringComparison.OrdinalIgnoreCase)) == 1
                && store.State.Lists.Single(l => l.Name == "Songs").Items.Single() == track.Id,
                "renaming an album folder keeps the song record, favorite, playlist entry and lyrics calibration");
            string renamed = Path.Combine(newAlbum, "track-renamed.flac");
            File.Move(track.Path, renamed);
            var applied = store.ApplyMoves(Store.VerifyMoves([new(Path.Combine(newAlbum, "track.flac"), renamed)], [mediaRoot], default), default);
            check(applied.Count == 1 && track.Path == renamed && store.FindById(track.Id) == track, "watched song rename keeps the same record");

            var gone = new Media { Path = Path.Combine(mediaRoot, "deleted-song.flac"), Kind = "music", Title = "deleted" };
            store.Upsert([gone]); goneId = gone.Id;
            store.State.Lists.Single(l => l.Name == "Songs").Items.Add(gone.Id);
            store.State.Music.Queue = [track.Id, gone.Id, track.Id]; store.State.Music.Index = 2; store.State.Music.Position = 5; store.SaveState();
            var stale = store.FindStaleRecords(default);
            check(stale.Contains(gone) && !stale.Contains(track) && File.Exists(renamed), "stale record check finds confirmed-missing files only");
            check(store.RemoveRecords([gone]) == 1 && store.FindById(gone.Id) == null
                && store.State.Lists.Single(l => l.Name == "Songs").Items.SequenceEqual([track.Id])
                && store.State.Music.Queue.SequenceEqual([track.Id, track.Id]) && store.State.Music.Index == 1 && store.State.Music.Position == 5,
                "removing a stale record drops its playlist and queue references and keeps the current occurrence");
        }
        using (var store = new Store(database))
            check(store.FindById(goneId) == null && store.FindById(trackId) != null && store.State.Music.Queue.Count == 2,
                "removed records and repaired references persist on reopen");
        string junkRoot = Path.Combine(mediaRoot, "junk");
        var recycle = Directory.CreateDirectory(Path.Combine(junkRoot, "$RECYCLE.BIN"));
        File.WriteAllText(Path.Combine(recycle.FullName, "$R12345.mp3"), "deleted song fixture");
        recycle.Attributes |= FileAttributes.Hidden | FileAttributes.System;
        File.WriteAllText(Path.Combine(junkRoot, "._song.flac"), "macOS resource fork fixture");
        File.WriteAllText(Path.Combine(junkRoot, "component.ts"), "export const fixture = 1;");
        using (var store = new Store(database))
        {
            Scanner.Scan(store, junkRoot, new Progress<string>(), default).GetAwaiter().GetResult();
            check(!store.Media.Any(m => m.Path.StartsWith(junkRoot, StringComparison.OrdinalIgnoreCase)),
                "scan skips the recycle bin, macOS companion files and files no reader can open");
        }
        var first = ArtworkQuery.From(song);
        var second = ArtworkQuery.From(secondSong);
        var film = ArtworkQuery.From(new Media { Kind = "video", Title = "Night.of.the.Living.Dead.1968.1080p.BluRay" });
        var television = ArtworkQuery.From(new Media { Kind = "video", Title = "Better Call Saul (2015) S01E01" });
        check(first?.Key == second?.Key && first?.Title == "Discovery" && first.Artist == "Daft Punk"
            && film is { Year: 1968, Title: "Night of the Living Dead" } && television is { Series: true, Year: 2015, Title: "Better Call Saul" },
            "artwork queries deduplicate albums and use the cleaned video title and release year");
        check(ArtworkQuery.From(new Media { Kind = "video", Title = "VID_20261128_123" }) == null
            && ArtworkQuery.From(new Media { Kind = "video", Title = "D:\\Private\\sample.mp4" }) == null, "video lookups skip camera filenames and absolute paths");
    }
}
