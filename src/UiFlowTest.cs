// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// Headless checks for the main-window flow helpers: open requests, error
// text, list names, path shortening, column names, update tag parsing and
// window placement. Runs after --test-library-data.
static class UiFlowTest
{
    public static void Run(string data)
    {
        var results = new List<string>();
        void Check(bool ok, string label)
        {
            results.Add((ok ? "PASS " : "FAIL ") + label);
            File.WriteAllLines(Path.Combine(data, "ui-flow-test.txt"), results);
            if (!ok) throw new Exception(label);
        }

        // N5/N6: open requests.
        string dir = @"C:\媒体";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dir + @"\a.flac", dir + @"\b.mp4", dir + @"\list.m3u8", dir + @"\disc.cue", dir + @"\notes.txt" };
        var request = OpenRequest.Classify([dir + @"\a.flac", dir + @"\A.FLAC", dir + @"\b.mp4", dir + @"\list.m3u8", dir + @"\disc.cue", dir + @"\notes.txt", dir + @"\gone.mp3", dir + @"\专辑"],
            path => path.EndsWith("专辑", StringComparison.Ordinal), existing.Contains);
        Check(request.Media.Length == 2 && request.Cues.Length == 1 && request.Playlists.Length == 1 && request.Folders.Length == 1 && request.Unsupported == 1 && request.Missing == 1,
            "open request: media, CUE, playlist and folder are separated; duplicates, other types and missing files are not opened");
        Check(!OpenRequest.IsOpenable(@"C:\x\setup.exe") && !OpenRequest.IsOpenable(@"C:\x\photo.jpg") && OpenRequest.IsOpenable(@"C:\x\song.FLAC") && OpenRequest.IsOpenable(@"C:\x\a.M3U"),
            "only media, playlist and CUE extensions are openable");
        using (var list = new TrackList())
        {
            int reads = 0, observed = -1;
            var repeated = new Media { Title = "潮汐" };
            list.Read = row => { reads++; return new(repeated, row + 1); };
            list.CurrentCellChanged += (_, _) => observed = list.SelectedIndex;
            list.RowCount = 100_000;
            list.CreateControl();
            list.SelectRow(99_999);
            Check(observed == 99_999 && list.SelectedItem.Ordinal == 100_000 && list.SelectedItem.Media == repeated && reads < 500,
                "large playlists resolve only visible rows and select the last occurrence");
            list.RowCount = 0;
            Check(list.SelectedIndex == -1 && list.SelectedItem.Media == null, "empty playlist has no actionable selection");
        }
        using (var table = new DataGridView())
        {
            int checks = 0;
            using var availability = new GridFileAvailability(table, _ => true, _ => { checks++; return true; });
            var held = new Media { Path = @"\\harmovue-test.invalid\share\held.mkv", NetworkHold = true };
            Check(availability.Get(held, 0) == false && checks == 0,
                "displaying a held item returns offline before scheduling any file check");
        }
        using (var table = new DataGridView())
        using (var remote = new ManualResetEventSlim())
        using (var resume = new ManualResetEventSlim())
        using (var local = new ManualResetEventSlim())
        using (var finished = new ManualResetEventSlim())
        {
            bool Probe(string file)
            {
                if (SafeValues.IsNetworkPath(file)) { remote.Set(); resume.Wait(); finished.Set(); }
                else local.Set();
                return true;
            }
            using var availability = new GridFileAvailability(table, Probe, _ => true);
            try
            {
                availability.Get(new Media { Path = @"\\harmovue-test.invalid\share\slow.mp4" }, 0);
                Check(remote.Wait(5000), "a delayed network probe is in progress on a worker");
                availability.Get(new Media { Path = Path.Combine(data, "local.flac") }, 1);
                Check(local.Wait(3000), "a local grid row is checked before a stalled network probe returns");
            }
            finally { resume.Set(); if (remote.IsSet) finished.Wait(5000); }
        }
        var merged = OpenRequest.MergeBatch([[dir + @"\第10集.mp4"], [dir + @"\第2集.mp4"], [dir + @"\第1集.mp4", dir + @"\第2集.mp4"]]);
        Check(merged.SequenceEqual([dir + @"\第1集.mp4", dir + @"\第2集.mp4", dir + @"\第10集.mp4"]), "Explorer multi-select batch merges into one natural-order queue");
        Check(OpenRequest.MergeBatch([["b", "a"]]).SequenceEqual(["b", "a"]), "a single request keeps its own order");

        // V6: people see Chinese, never raw exception text.
        Check(MainWindow.UserMessage(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))).Contains("存储空间不足"), "disk full maps to the storage message");
        Check(MainWindow.UserMessage(new UnauthorizedAccessException("Access to the path 'X' is denied.")) == "没有访问权限。请检查文件或文件夹的权限后重试。", "access denied maps to Chinese");
        Check(MainWindow.UserMessage(new InvalidOperationException("Sequence contains no elements")) == "操作未完成。详细信息已记录到日志。", "unknown exception text is not shown");
        Check(MainWindow.UserMessage(new FileNotFoundException("文件暂时离线或位置已变更。")) == "文件暂时离线或位置已变更。", "our own Chinese messages are kept");
        Check(!MainWindow.UserMessage(new DirectoryNotFoundException(@"Could not find a part of the path 'E:\x'.")).Contains("path"), "directory errors do not leak the English message");

        // U19: list names.
        var lists = new List<MediaList> { new() { Name = "夜跑", Video = false }, new() { Name = "课程", Video = true } };
        Check(MainWindow.ValidateListName("   ", false, null, lists) == "歌单名称不能为空。", "an empty playlist name is rejected");
        Check(MainWindow.ValidateListName("夜跑", false, null, lists) == "已有同名歌单。" && MainWindow.ValidateListName("夜跑", true, null, lists) == null,
            "duplicate names are rejected per kind");
        Check(MainWindow.ValidateListName("夜跑", false, lists[0], lists) == null, "renaming to the same name is allowed");

        // V7: middle ellipsis keeps the file name.
        Func<string, int> measure = text => text.Length * 7;
        string path = @"E:\媒体\视频\课程\第一季\第01课 开场.mp4";
        string shortened = MainWindow.MiddleEllipsis(path, 22 * 7, measure);
        Check(shortened.EndsWith("第01课 开场.mp4", StringComparison.Ordinal) && shortened.Contains('…') && measure(shortened) <= 22 * 7 && shortened.StartsWith(@"E:\", StringComparison.Ordinal),
            "middle ellipsis keeps the drive and file name: " + shortened);
        Check(MainWindow.MiddleEllipsis(path, 400 * 7, measure) == path, "a path that fits is unchanged");
        string tiny = MainWindow.MiddleEllipsis(path, 6 * 7, measure);
        Check(measure(tiny) <= 6 * 7 && tiny.StartsWith('…') && tiny.EndsWith(".mp4", StringComparison.Ordinal), "a very narrow label keeps the extension");
        var video = new Media { Kind = "video", Duration = 3725, Watch = "未看完", Position = 61, Width = 1920, Height = 1080, Codec = "H.264", Category = "课程", Size = 734003200 };
        var lines = MainWindow.VideoDetailLines(video);
        Check(lines[0] == "时长  01:02:05   观看  未看完（01:01）   画面  1920 × 1080" && lines[1] == "格式  H.264   分类  课程   大小  700.0 MB",
            "video detail values all carry field labels: " + string.Join(" | ", lines));

        video.Codec = "视频：Google VP9 / 音频：";
        Check(!MainWindow.VideoDetailLines(video)[1].Contains("音频："), "silent video details do not show an empty audio label");
        Check(Enrichment.SafeCacheId(Guid.NewGuid().ToString("D")), "both supported media ID forms allow cached frames");

        // V1: video columns use video terms; an unwatched video shows no 00:00.
        Check(MainWindow.GridHeadings("视频库").SequenceEqual(["标题", "分类", "文件夹", "时长", "观看"]) && MainWindow.GridHeadings("音乐库")[1] == "歌手",
            "video list headings use video terms");
        Check(MainWindow.VideoStatusText(new Media { Watch = "未看" }, false) == "未看" && MainWindow.VideoStatusText(new Media { Watch = "未看完", Position = 75 }, false) == "未看完 · 01:15"
            && MainWindow.VideoStatusText(new Media { Watch = "已看", Position = 0 }, true) == "播放中", "video status shows progress only when there is some");
        Check(MainWindow.FilterLabel(@"目录：E:\媒体\电影") == "电影" && MainWindow.FilterLabel("分类：课程") == "课程" && MainWindow.FilterLabel("未看") == "未看", "filter pill labels are short names");

        var cover = CoverSource.From(new Media { Path = dir + @"\video.mp4", CoverPath = dir + @"\manual.png" }, data);
        var updates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dir + @"\POSTER.PNG" };
        Check(cover.Candidates().First() == cover.CoverPath && cover.AffectedBy(updates),
            "manual art stays first and a watched poster update refreshes the relevant cover");
        updates.Clear(); updates.Add(dir + @"\other\poster.jpg");
        Check(!cover.AffectedBy(updates) && !CoverSource.From(HeldItem(), data).Candidates().Any(),
            "unrelated images do not refresh the shelf and a held path never yields file candidates");
        static Media HeldItem() => new() { Path = @"\\harmovue-test.invalid\share\held.mp4", NetworkHold = true };

        // U17: the album wall signature ignores play history.
        var shelfA = new[] { new VirtualShelfItem("k1", "晨光", "乐队"), new VirtualShelfItem("k2", "夜航", "乐队") };
        var shelfB = new[] { new VirtualShelfItem("k1", "晨光", "乐队"), new VirtualShelfItem("k2", "夜航", "乐队") };
        Check(MainWindow.ShelfSignature(shelfA) == MainWindow.ShelfSignature(shelfB) && MainWindow.ShelfSignature(shelfA) != MainWindow.ShelfSignature(shelfA.Take(1)),
            "unchanged shelf content keeps the album wall (and its scroll)");

        var album = new MainWindow.ShelfAlbum("k1", [new Media { Path = dir + @"\song.flac" }]);
        var albums = new[] { shelfA[0] with { Tag = album } };
        string albumVersion = MainWindow.ShelfSignature(albums);
        var restored = new MainWindow.ShelfAlbum("k1", [new Media { Path = album.Items[0].Path, Id = album.Items[0].Id }]);
        Check(MainWindow.ShelfSignature([shelfA[0] with { Tag = restored }]) != albumVersion,
            "restoring a different instance of the same album replaces stale playback targets");
        album.Items[0].LastPlayed = DateTime.UtcNow;
        Check(MainWindow.ShelfSignature(albums) == albumVersion, "playback alone keeps a shelf's position and cached artwork");
        album.Items[0].CoverPath = dir + @"\poster.jpg";
        Check(MainWindow.ShelfSignature(albums) != albumVersion, "changing local album artwork invalidates the displayed cover");
        albumVersion = MainWindow.ShelfSignature(albums);
        album.Items.Add(new Media { Path = dir + @"\new.flac" });
        Check(MainWindow.ShelfSignature(albums) != albumVersion, "the album play action sees added tracks even when title and artist are unchanged");

        // P4: update check parsing and schedule.
        Check(UpdateCheck.ParseTag("v1.2.0") == new Version(1, 2, 0) && UpdateCheck.ParseTag("1.1") == new Version(1, 1, 0) && UpdateCheck.ParseTag("v1.2.0-beta") == null && UpdateCheck.ParseTag("latest") == null,
            "release tags parse; pre-release and odd tags are ignored");
        var release = UpdateCheck.Parse("{\"tag_name\":\"v1.2.0\",\"html_url\":\"https://github.com/fengyuan0601-prog/HARMOVUE/releases/tag/v1.2.0\",\"draft\":false,\"prerelease\":false}");
        Check(release != null && release.Page.StartsWith(UpdateCheck.ReleasePagePrefix, StringComparison.Ordinal) && UpdateCheck.IsNewer(release.Version, new Version(1, 1, 2, 0)) && !UpdateCheck.IsNewer(new Version(1, 1, 2), new Version(1, 1, 2, 0)),
            "a newer release is detected; the same version is not");
        var foreign = UpdateCheck.Parse("{\"tag_name\":\"v9.0.0\",\"html_url\":\"https://example.invalid/download\"}");
        Check(foreign?.Page == UpdateCheck.ReleasesPage, "a release link outside the project's GitHub page is replaced by the releases page");
        Check(UpdateCheck.Parse("{\"tag_name\":\"v9.0.0\",\"prerelease\":true}") == null, "pre-releases are not offered");
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        Check(!UpdateCheck.Due(false, null, now) && UpdateCheck.Due(true, null, now) && !UpdateCheck.Due(true, now.AddHours(-3), now) && UpdateCheck.Due(true, now.AddHours(-25), now),
            "update check is off by default and runs at most once a day");
        Check(!new AppState().CheckUpdates, "the update check setting defaults to off");

        // U19: window placement.
        var area = new Rectangle(0, 0, 1366, 728);
        var minimum = WindowPlacement.Minimum(1.5f, area);
        Check(minimum.Width <= area.Width && minimum.Height <= area.Height, "minimum window size fits a small work area at 150 %");
        var clamped = WindowPlacement.Clamp(new Rectangle(3000, 200, 1600, 1000), [area], minimum);
        Check(area.Contains(clamped), "a window saved on a missing screen comes back inside the work area");
        var second = new Rectangle(1366, 0, 1920, 1040);
        var kept = WindowPlacement.Clamp(new Rectangle(1500, 100, 1400, 800), [area, second], minimum);
        Check(kept == new Rectangle(1500, 100, 1400, 800), "a window on a connected second screen keeps its place");
        File.WriteAllLines(Path.Combine(data, "ui-flow-test.txt"), results);
    }
}
