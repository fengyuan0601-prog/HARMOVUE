// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal readonly record struct ScanFile(string Path, long Bytes, DateTime ModifiedUtc);

public static class Scanner
{
    static readonly HashSet<string> videoExtensions = new(".mp4 .mkv .mov .avi .webm .flv .wmv .asf .mpg .mpeg .ts .m2ts .rm .rmvb .m4v".Split(' '), StringComparer.OrdinalIgnoreCase);
    public static readonly HashSet<string> Extensions = new(".mp3 .aac .m4a .flac .alac .ape .tta .wv .wav .aiff .aif .ogg .opus .wma".Split(' ').Concat(videoExtensions), StringComparer.OrdinalIgnoreCase);
    internal static bool IsVideoPath(string path) => videoExtensions.Contains(System.IO.Path.GetExtension(path));
    internal static bool IsMediaPath(string path) => Extensions.Contains(System.IO.Path.GetExtension(path));
    // Media or CUE files, excluding macOS "._name" resource-fork companions.
    internal static bool IsScannable(string path) =>
        !System.IO.Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal)
        && (IsMediaPath(path) || System.IO.Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase));

    public enum OpenKind { None, Media, Cue, Playlist }
    public static readonly IReadOnlySet<string> PlaylistExtensions = new HashSet<string>([".m3u", ".m3u8"], StringComparer.OrdinalIgnoreCase);
    // What an explicit open (dialog, drag-drop, "open with", second instance)
    // may do with a file path. Playlists are imported through PlaylistFiles and
    // must never be handed to mpv directly (mpv would follow URLs in them).
    public static OpenKind Classify(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return OpenKind.None;
        string name;
        try { name = System.IO.Path.GetFileName(path); }
        catch (ArgumentException) { return OpenKind.None; }
        if (name.Length == 0 || name.StartsWith("._", StringComparison.Ordinal)) return OpenKind.None;
        string extension = System.IO.Path.GetExtension(name);
        if (Extensions.Contains(extension)) return OpenKind.Media;
        if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase)) return OpenKind.Cue;
        if (PlaylistExtensions.Contains(extension)) return OpenKind.Playlist;
        return OpenKind.None;
    }
    public static bool IsOpenablePath(string? path) => Classify(path) != OpenKind.None;
    public static bool IsPlaylistPath(string? path) => Classify(path) == OpenKind.Playlist;

    // A CUE FILE line may only name a file inside the CUE's own folder tree.
    // Absolute, drive-relative, UNC and ".." escapes are refused: a downloaded
    // sheet must not make a scan reach another disk or a network host.
    public static string? ResolveCueFile(string cuePath, string declared)
    {
        if (string.IsNullOrWhiteSpace(declared) || declared.IndexOf('\0') >= 0 || declared.Contains(':')
            || System.IO.Path.IsPathRooted(declared) || SafeValues.IsNetworkPath(declared)) return null;
        try
        {
            string folder = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(cuePath))!);
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, declared));
            string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
            return DirectPath(prefix, full) ? full : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return null; }
    }

    // Check each component from the trusted folder outwards. Looking up the
    // leaf first could already follow a junction. Missing files can be offline.
    internal static bool DirectPath(string prefix, string full, FileAttributes skip = FileAttributes.ReparsePoint)
    {
        if (full.Length <= prefix.Length || !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        for (int start = prefix.Length; ; )
        {
            int end = full.IndexOf(Path.DirectorySeparatorChar, start);
            var attributes = new FileInfo(end < 0 ? full : full[..end]).Attributes;
            if ((int)attributes == -1) return true;
            if ((attributes & skip) != 0) return false;
            if (end < 0) return true;
            start = end + 1;
        }
    }
    // Reconcile unattended moves only with evidence from the same volume.
    // Request metadata access only. Do not store a serial number or read media bytes.
    [StructLayout(LayoutKind.Sequential)]
    struct FileIdInfo { public ulong Volume; public Guid File; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int query, out FileIdInfo info, uint size);

    internal static Guid SourceKey(string path)
    {
        if (SafeValues.IsNetworkPath(path)) return Guid.Empty;
        const int fileIdInfo = 18;
        const uint openReparsePoint = 0x00200000;
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, openReparsePoint, 0);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, fileIdInfo, out var info, 24) || info.File == Guid.Empty)
            return Guid.Empty;
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref info, 1)), digest);
        return new Guid(digest[..16]);
    }

    public static Media Read(string path)
    {
        var file = new FileInfo(path);
        var m = new Media { Path = file.FullName, Title = Path.GetFileNameWithoutExtension(path), Size = file.Length,
            ModifiedUtc = file.LastWriteTimeUtc, SourceKey = SourceKey(file.FullName), Kind = IsVideoPath(path) ? "video" : "music" };
        // TagLib loses Matroska album/artist tags. The playback core identifies
        // both the actual container and whether a video track is just artwork.
        if (IsMatroskaPath(path)) return m;
        try
        {
            using var f = TagLib.File.Create(path);
            if (f is TagLib.Matroska.File) return m;
            var t = f.Tag;
            var p = f.Properties;
            m.Title = string.IsNullOrWhiteSpace(t.Title) ? m.Title : t.Title;
            m.Artist = string.Join(" / ", t.Performers ?? []);
            m.Album = t.Album ?? "";
            m.AlbumArtist = string.Join(" / ", t.AlbumArtists ?? []);
            m.Disc = t.Disc;
            m.Track = t.Track;
            m.Year = t.Year;
            m.Duration = p.Duration.TotalSeconds;
            m.Rate = p.AudioSampleRate;
            m.Channels = p.AudioChannels;
            m.Bits = p.BitsPerSample;
            m.Width = p.VideoWidth;
            m.Height = p.VideoHeight;
            m.Codec = p.Description;
            m.Kind = p.VideoWidth > 0 ? "video" : "music";
        }
        catch { /* A failed tag read falls back to the playback core. */ }
        m.FormatNote = WavPackInfo.Describe(path);
        return m;
    }
    internal static bool NeedsProbe(Media m) => m.ProbeVersion < 0
        || IsMatroskaPath(m.Path) && m.ProbeVersion < MatroskaTagsVersion;

    // Called only on a worker. Explicit opens retain an unrecognized file so
    // playback can give the user a useful error. Scans skip bad downloads.
    internal static Media ReadForOpen(Store store, string path, Enrichment.ProbeSession reader, CancellationToken cancel) =>
        Inspect(path, store.FindPlainRecord(path), reader, cancel, opening: true)!;

    static Media? Inspect(string path, Media? known, Enrichment.ProbeSession reader, CancellationToken cancel, bool opening)
    {
        cancel.ThrowIfCancellationRequested();
        if (known?.NetworkHold == true) return known;
        if (known != null && !NeedsProbe(known) && FileStamp.Read(path) == new FileStamp(known.Size, known.ModifiedUtc))
        {
            if (known.SourceKey.HasValue) return known;
            var copy = known.Snapshot();
            copy.SourceKey = SourceKey(path);
            return copy;
        }
        var entry = Read(path);
        bool tagged = entry.Codec != "未知";
        bool loaded;
        try { loaded = tagged && entry.Kind == "music" && !IsVideoPath(path) || reader.Read(entry, cancel); }
        catch (Exception error) when (error is not OperationCanceledException) { loaded = false; }
        cancel.ThrowIfCancellationRequested();
        if (known != null && (!loaded || entry.ProbeVersion < 0)) return opening ? known : null;
        if (!loaded)
        {
            if (!tagged && !opening) return null;
            entry.ProbeVersion = -1;
        }
        if (FileStamp.Read(path) != new FileStamp(entry.Size, entry.ModifiedUtc))
            throw new IOException("读取期间文件发生变化，请稍后重试。");
        return entry;
    }

    internal sealed class CueTrack(string path, uint number, string album, string artist)
    {
        internal readonly string Path = path, Album = album, AlbumArtist = artist;
        internal readonly uint Number = number;
        internal string Title = $"曲目 {number:00}", Artist = artist;
        internal double Start = -1;
        internal double? End;
    }

    // Parse the sheet itself once per read. Playback must validate its exact
    // contents without opening every audio file or trusting a stale timestamp.
    internal static List<CueTrack> ReadCueSheet(string path, CancellationToken cancel)
    {
        var result = new List<CueTrack>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CueTrack? current = null;
        string file = "", album = "", performer = "";
        using var reader = new StringReader(MediaText.Decode(MediaText.ReadBounded(path, "CUE 文件", cancel), path));
        while (reader.ReadLine() is string raw)
        {
            cancel.ThrowIfCancellationRequested();
            string line = raw.Trim();
            if (line.Length == 0) continue;
            var command = Regex.Match(line, @"^(FILE|TITLE|PERFORMER|TRACK|INDEX)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!command.Success) continue;
            string value = command.Groups[2].Value;
            switch (command.Groups[1].Value.ToUpperInvariant())
            {
                case "FILE":
                    if (current is { Start: < 0 }) throw new InvalidDataException("CUE 曲目缺少时间索引。");
                    var name = Regex.Match(value, "^\"([^\"]+)\"|^([^\"\\s]+)");
                    file = ResolveCueFile(path, name.Groups[1].Success ? name.Groups[1].Value : name.Groups[2].Value)
                        ?? throw new InvalidDataException("CUE 的 FILE 路径无效或位于所在文件夹以外。");
                    current = null;
                    break;
                case "TITLE":
                    if (current != null) current.Title = value.Trim('"');
                    else if (result.Count == 0) album = value.Trim('"');
                    break;
                case "PERFORMER":
                    if (current != null) current.Artist = value.Trim('"');
                    else if (result.Count == 0) performer = value.Trim('"');
                    break;
                case "TRACK":
                    if (current is { Start: < 0 }) throw new InvalidDataException("CUE 曲目缺少时间索引。");
                    var track = Regex.Match(value, @"^(\d+)\s+(\S+)");
                    current = null;
                    if (!track.Success) throw new InvalidDataException("CUE 轨道声明不完整。");
                    if (!track.Groups[2].Value.Equals("AUDIO", StringComparison.OrdinalIgnoreCase)) break;
                    if (file.Length == 0 || !uint.TryParse(track.Groups[1].Value, out uint number) || !keys.Add(file + "|" + number))
                        throw new InvalidDataException("CUE 轨道不完整或重复，未更新已有曲目。");
                    result.Add(current = new CueTrack(file, number, album, performer));
                    break;
                case "INDEX" when current != null && value.StartsWith("01", StringComparison.Ordinal):
                    var time = Regex.Match(value, @"^01\s+(\d+):(\d+):(\d+)(?:\s|$)");
                    if (!time.Success || current.Start >= 0 || !int.TryParse(time.Groups[1].Value, out int minutes)
                        || !int.TryParse(time.Groups[2].Value, out int seconds) || seconds >= 60
                        || !int.TryParse(time.Groups[3].Value, out int frames) || frames >= 75
                        || minutes * 60L + seconds > int.MaxValue)
                        throw new InvalidDataException("CUE 曲目时间无效，未更新已有曲目。");
                    current.Start = minutes * 60d + seconds + frames / 75d;
                    if (result.Count > 1 && current.Path.Equals(result[^2].Path, StringComparison.OrdinalIgnoreCase))
                    {
                        if (current.Start <= result[^2].Start) throw new InvalidDataException("CUE 轨道时间顺序无效。");
                        result[^2].End = current.Start;
                    }
                    break;
            }
        }
        if (result.Count == 0 || result[^1].Start < 0) throw new InvalidDataException("CUE 曲目不完整，未更新已有曲目。");
        return result;
    }

    public static List<Media> Cue(string path, CancellationToken cancel = default)
    {
        string sheet = Path.GetFullPath(path);
        var sources = new Dictionary<string, Media>(StringComparer.OrdinalIgnoreCase);
        var result = new List<Media>();
        using var reader = new Enrichment.ProbeSession();
        foreach (var track in ReadCueSheet(sheet, cancel))
        {
            cancel.ThrowIfCancellationRequested();
            if (!sources.TryGetValue(track.Path, out var source))
            {
                source = !File.Exists(track.Path) ? new Media { Path = track.Path } : IsMatroskaPath(track.Path)
                    ? Inspect(track.Path, null, reader, cancel, opening: true)! : Read(track.Path);
                sources.Add(track.Path, source);
            }
            var item = source.Snapshot();
            item.Id = Guid.NewGuid().ToString("N");
            item.Cue = sheet; item.Kind = "music"; item.Track = track.Number;
            item.Album = track.Album; item.Title = track.Title; item.Artist = track.Artist;
            if (!string.IsNullOrWhiteSpace(track.AlbumArtist)) item.AlbumArtist = track.AlbumArtist;
            item.Start = track.Start; item.End = track.End;
            item.Duration = Math.Max(0, (track.End ?? source.Duration) - track.Start);
            result.Add(item);
        }
        return result;
    }

    sealed record CueScanStamp(FileStamp Sheet, IReadOnlyDictionary<string, FileStamp> Sources);
    readonly record struct FileStamp(long Bytes, DateTime ModifiedUtc)
    {
        public static FileStamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc);
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Store, System.Collections.Concurrent.ConcurrentDictionary<string, CueScanStamp>> cueStamps = new();

    internal static void ForgetCueScans(Store store) => cueStamps.Remove(store);
    internal static void InvalidateCueScans(Store store, IEnumerable<string> paths)
    {
        if (!cueStamps.TryGetValue(store, out var cached)) return;
        var changed = paths as IReadOnlySet<string> ?? paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in changed)
            if (string.Equals(System.IO.Path.GetExtension(path), ".cue", StringComparison.OrdinalIgnoreCase))
                cached.TryRemove(path, out _);
        // A created, removed or renamed folder invalidates every sheet below it.
        foreach (string sheet in cached.Keys)
            if (Store.IsUnderAny(sheet, changed)) cached.TryRemove(sheet, out _);
    }

    static bool SameCueFiles(string path, CueScanStamp previous, FileStamp sheet)
    {
        if (previous.Sheet != sheet) return false;
        string prefix = Store.FolderPrefix(Path.GetDirectoryName(path)!);
        return previous.Sources.All(source => DirectPath(prefix, source.Key) && FileStamp.Read(source.Key) == source.Value);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Root, object> refreshed = [];
    public static Task Scan(Store store, string root, IProgress<string> progress, CancellationToken cancel) =>
        Scan(store, root, progress, cancel, null);

    internal static async Task Scan(Store store, string root, IProgress<string> progress, CancellationToken cancel,
        IProgress<List<VideoRelink>>? relinks, IReadOnlySet<string>? changedPaths = null)
    {
        cancel.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        var entry = store.State.Roots.FirstOrDefault(r => SameFolder(r.Path, root));
        if (entry?.Paused == true) return;
        bool stale = entry != null && entry.MatroskaTags < MatroskaTagsVersion;
        // One damaged file keeps the refresh pending forever. Ask for the whole
        // folder once per run, then let ordinary changes stay scoped again.
        if (entry == null || stale && !refreshed.TryGetValue(entry, out _)) changedPaths = null;
        if (changedPaths == null) store.SaveState();

        void CheckRoot()
        {
            cancel.ThrowIfCancellationRequested();
            if (entry != null && (!store.State.Roots.Contains(entry) || entry.Paused || !SameFolder(entry.Path, root)))
                throw new OperationCanceledException();
        }

        var files = new List<ScanFile>();
        var moves = await Task.Run(() =>
        {
            if (changedPaths != null && TryScope(store, root, changedPaths, files, cancel))
                return new List<Store.VerifiedMove>();
            files.Clear();
            Enumerate(root, files, cancel);
            cancel.ThrowIfCancellationRequested();
            store.ReleaseNetworkHold(root);
            return Store.FindScannedMoves(root, store.PlainRecordsUnder(root), files, cancel);
        }, cancel);

        CheckRoot();
        foreach (var part in moves.Chunk(Store.MoveBatch))
        {
            var moved = store.ApplyMoves(part, cancel);
            if (moved.Count > 0) relinks?.Report(moved);
            await Task.Yield();
            CheckRoot();
        }
        var cache = cueStamps.GetValue(store, _ => new(StringComparer.OrdinalIgnoreCase));
        int count = Math.Min(files.Count, SafeValues.IsNetworkPath(root) ? 1 : Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
        var readers = Enumerable.Range(0, count).Select(_ => new Enrichment.ProbeSession()).ToArray();
        int next = 0;
        try
        {
            while (next < files.Count)
            {
                // Ordinary batches only write media. A changed CUE can reset an
                // active session, so return it to the owner before committing.
                var sheet = await Task.Run(ReadUntilSheet, cancel);
                CheckRoot();
                if (sheet == null) break;
                store.UpsertCue(sheet.Path, sheet.Tracks);
                if (sheet.Stamp != null)
                {
                    if (cache.Count >= 16384) cache.Clear();
                    cache[sheet.Path] = sheet.Stamp;
                }
                progress.Report(sheet.Path);
            }
        }
        finally
        {
            if (readers.Length != 0) await Task.Run(() => { foreach (var reader in readers) reader.Dispose(); });
        }

        CheckRoot();
        if (stale && entry != null && changedPaths == null) refreshed.AddOrUpdate(entry, entry);
        if (stale && entry != null && !store.PendingMatroska(root))
        {
            int old = entry.MatroskaTags;
            entry.MatroskaTags = MatroskaTagsVersion;
            try { store.SaveState(); }
            catch { entry.MatroskaTags = old; throw; }
        }

        PendingSheet? ReadUntilSheet()
        {
            var batch = new List<ScanFile>(32);
            while (next < files.Count)
            {
                cancel.ThrowIfCancellationRequested();
                var file = files[next++];
                if (IsMediaPath(file.Path))
                {
                    var prior = store.FindPlainRecord(file.Path);
                    if (prior?.SourceKey != null && !NeedsProbe(prior) && prior.ModifiedUtc == file.ModifiedUtc && prior.Size == file.Bytes)
                        progress.Report(file.Path);
                    else batch.Add(file);
                    if (batch.Count == 32) Flush();
                    continue;
                }
                Flush();
                try
                {
                    var stamp = new FileStamp(file.Bytes, file.ModifiedUtc);
                    if (cache.TryGetValue(file.Path, out var previous))
                    {
                        try { if (SameCueFiles(file.Path, previous, stamp)) continue; }
                        catch (IOException) { }
                        cache.TryRemove(file.Path, out _);
                    }
                    var tracks = Cue(file.Path, cancel);
                    CueScanStamp? valid = null;
                    if (tracks.All(track => track.Size > 0) && FileStamp.Read(file.Path) == stamp)
                    {
                        var sources = tracks.DistinctBy(track => track.Path, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(track => track.Path, track => new FileStamp(track.Size, track.ModifiedUtc), StringComparer.OrdinalIgnoreCase);
                        var candidate = new CueScanStamp(stamp, sources);
                        if (SameCueFiles(file.Path, candidate, stamp)) valid = candidate;
                    }
                    return new(file.Path, tracks, valid);
                }
                catch (Exception e) when (e is not OperationCanceledException) { progress.Report(Skipped(file.Path, e.Message)); }
            }
            Flush();
            return null;

            void Flush()
            {
                if (batch.Count == 0) return;
                var rows = new Media?[batch.Count];
                var errors = new string?[batch.Count];
                int cursor = -1;
                void Work(int worker)
                {
                    for (int i; (i = Interlocked.Increment(ref cursor)) < batch.Count;)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string path = batch[i].Path;
                        try
                        {
                            var prior = store.FindPlainRecord(path);
                            var item = Inspect(path, prior, readers[worker], cancel, opening: false);
                            if (item == null) errors[i] = Skipped(path, "无法识别为音视频文件");
                            else if (!ReferenceEquals(prior, item)) rows[i] = item;
                        }
                        catch (Exception e) when (e is not OperationCanceledException) { errors[i] = Skipped(path, e.Message); }
                    }
                }

                int workers = Math.Min(readers.Length, batch.Count);
                if (workers == 1) Work(0);
                else Parallel.For(0, workers, new ParallelOptions { CancellationToken = cancel }, Work);
                cancel.ThrowIfCancellationRequested();
                store.Upsert(rows.OfType<Media>());
                for (int i = 0; i < batch.Count; i++) progress.Report(errors[i] ?? batch[i].Path);
                batch.Clear();
            }
        }
    }

    sealed record PendingSheet(string Path, List<Media> Tracks, CueScanStamp? Stamp);
    static string Skipped(string path, string reason) => "跳过：" + Path.GetFileName(path) + " — " + reason;
    const FileAttributes Omitted = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System;

    static void Enumerate(string root, List<ScanFile> files, CancellationToken cancel)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = Omitted };
        var entries = new FileSystemEnumerable<ScanFile>(root,
            (ref FileSystemEntry f) => new(f.ToFullPath(), f.Length, f.LastWriteTimeUtc.UtcDateTime), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry f) => !f.IsDirectory && IsScannable(f.FileName.ToString())
        };
        foreach (var entry in entries) { cancel.ThrowIfCancellationRequested(); files.Add(entry); }
    }

    // Deleted paths and ambiguous moves require full stamp reconciliation.
    // Scoped walks have the same hidden/system/reparse policy as a root walk.
    static bool TryScope(Store store, string root, IReadOnlySet<string> changed, List<ScanFile> files, CancellationToken cancel)
    {
        string prefix = Store.FolderPrefix(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var supplied in changed.Concat(store.DependentSheets(changed)))
            {
                cancel.ThrowIfCancellationRequested();
                string path = Path.GetFullPath(supplied);
                if (!seen.Add(path) || !DirectPath(prefix, path, Omitted)) continue;
                var info = new FileInfo(path);
                var attributes = info.Attributes;
                if ((int)attributes == -1) return false;
                if ((attributes & Omitted) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0) Enumerate(path, files, cancel);
                else if (IsScannable(path)) files.Add(new(path, info.Length, info.LastWriteTimeUtc));
            }
            seen.Clear();
            files.RemoveAll(file => !seen.Add(file.Path));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal const int MatroskaTagsVersion = 2;
    internal static bool IsMatroskaPath(string path) =>
        System.IO.Path.GetExtension(path) is { } extension
        && (extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase) || extension.Equals(".webm", StringComparison.OrdinalIgnoreCase));
    internal static bool SameFolder(string a, string b)
    {
        try
        {
            return string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(a)),
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
    public static string Natural(string s)
    {
        string upper = s.ToUpperInvariant();
        int first = 0;
        while (first < upper.Length && !char.IsDigit(upper[first])) first++;
        if (first == upper.Length) return upper;
        var result = new StringBuilder(upper.Length + 12);
        result.Append(upper.AsSpan(0, first));
        for (int i = first; i < upper.Length;)
        {
            int start = i;
            if (char.IsDigit(upper[i]))
            {
                while (i < upper.Length && char.IsDigit(upper[i])) i++;
                result.Append('0', Math.Max(0, 12 - (i - start)));
            }
            else i++;
            result.Append(upper.AsSpan(start, i - start));
        }
        return result.ToString();
    }
}
