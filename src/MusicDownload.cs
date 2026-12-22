// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace LocalMedia;

internal readonly record struct Transfer(long Bytes, long Length, double BytesPerSecond, bool Verifying = false);

internal static class MusicDownload
{
    internal static bool LocalFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || folder[1] != ':') return false;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable
                && Directory.Exists(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    internal static async Task<Media> SaveAsync(OnlineTrack track, string folder, IProgress<Transfer>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!track.CanPlay || !track.Download) throw new InvalidDataException("来源未开放下载。");
        if (!LocalFolder(folder)) throw new InvalidDataException("请选择可用的本机下载目录。");
        await OnlineMusic.RecheckAsync(track, cancel).ConfigureAwait(false);
        using var audio = await MusicAudio.OpenAsync(track, true, cancel).ConfigureAwait(false);
        string part = Path.Combine(folder, ".harmovue-" + Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                await CopyAsync(audio, output, progress, cancel).ConfigureAwait(false);
                await output.FlushAsync(cancel).ConfigureAwait(false);
            }

            progress?.Report(new(audio.Position, audio.Length, 0, true));
            cancel.ThrowIfCancellationRequested();
            var media = await InspectAsync(part, cancel, Enrichment.Probe).ConfigureAwait(false);
            if (MusicDockDownload.IsPreview(audio.ExpectedDuration, media.Duration, audio.Position))
                throw new InvalidDataException("来源只返回了片段或文件过小，未保存。");
            if (!Complete(audio.ExpectedDuration, media.Duration))
                throw new InvalidDataException("音源返回的时长不符，已丢弃不完整音频。");
            string stem = MusicDockDownload.TrackStem(track.ArtistLine, track.Title);
            var info = new FileInfo(part);
            if (info.Length != audio.Position || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("写入校验失败，未保存文件。");
            media.Title = track.Title;
            media.Artist = track.ArtistLine;
            if (track.Album != "") media.Album = track.Album;
            media.Size = info.Length;
            media.ModifiedUtc = info.LastWriteTimeUtc;
            media.SourceKey = Scanner.SourceKey(part);
            media.MusicOrigin = track.Origin;
            cancel.ThrowIfCancellationRequested();
            media.Path = Publish(part, folder, stem, audio.Extension);
            created = false;
            return media;
        }
        finally
        {
            // A virus scanner can still hold the file. That must not replace
            // the reason the download failed.
            if (created)
                try { File.Delete(part); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // Under load FILE_LOADED can precede audio parameters. Give just the
    // complete local file one fresh decoder session, never a second download.
    internal static async Task<Media> InspectAsync(string path, CancellationToken cancel,
        Func<Media, CancellationToken, Task<bool>> probe)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            var candidate = new Media { Path = path };
            bool loaded = await probe(candidate, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (candidate.Kind != "music") throw new InvalidDataException("来源返回了非音频文件，未保存。");
            if (loaded && candidate.Channels > 0 && candidate.Rate > 0 && double.IsFinite(candidate.Duration) && candidate.Duration > 0)
                return candidate;
        }
        throw new InvalidDataException("未能确认音轨和时长，未保存文件。");
    }

    internal static bool Complete(double expected, double actual)
        => double.IsFinite(actual) && actual >= 1 && (expected > 0
            ? Math.Abs(actual - expected) <= Math.Max(2, Math.Min(12, expected * .025)) : actual >= 15);

    internal static string Publish(string temporary, string folder, string stem, string extension)
    {
        for (int i = 0; i < 1000; i++)
        {
            string path = Path.Combine(folder, stem + (i == 0 ? "" : $" ({i})") + extension);
            try { File.Move(temporary, path, overwrite: false); return path; }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
        throw new IOException("下载文件重名过多。");
    }

    static async Task CopyAsync(MusicAudio audio, Stream output, IProgress<Transfer>? progress, CancellationToken token)
    {
        var buffer = new byte[65536];
        // Source-provided checksums detect damaged transfers, not authorship.
        using var checksum = audio.Digest.Length == 0 ? null :
            IncrementalHash.CreateHash(audio.Digest.Length == 40 ? HashAlgorithmName.SHA1 : HashAlgorithmName.MD5);
        var elapsed = Stopwatch.StartNew();
        var speed = new MusicDockDownload.Rate();
        long last = -1000;
        while (true)
        {
            int count = await audio.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            checksum?.AppendData(buffer, 0, count);
            if (elapsed.ElapsedMilliseconds - last >= 140)
            {
                last = elapsed.ElapsedMilliseconds;
                progress?.Report(new(audio.Position, audio.Length, speed.Update(last, audio.Position)));
            }
        }
        if (audio.Length <= 0 || audio.Length != audio.Position ||
            checksum != null && !Convert.ToHexString(checksum.GetHashAndReset()).Equals(audio.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("音频完整性校验失败，请重试。");
    }
}

internal sealed record MusicOrigin(string Source, string Page, string License, string Key, string LicenseUrl = "",
    string Title = "", string Author = "", string Collection = "", string Uploader = "")
{
    internal bool Valid()
    {
        if (Key is not { Length: > 0 and <= 256 } || Page is not { Length: > 0 and <= 1500 } ||
            Author is not { Length: <= 2048 } || Title is not { Length: > 0 and <= 200 } ||
            Collection is not { Length: <= 200 } || string.IsNullOrEmpty(License) || LicenseUrl is not { Length: <= 256 }) return false;
        if (Uploader is not { Length: <= 200 } || Uploader != "" && !Key.StartsWith("FiveSing:", StringComparison.Ordinal)) return false;
        if (OnlineMusic.DynamicOrigin(this)) return true;
        if (Key.StartsWith("Audius:", StringComparison.Ordinal))
            return Source == OnlineMusic.Name(MusicSource.Audius) && License == OnlineMusic.ArtistDownload && LicenseUrl == ""
                && !string.IsNullOrWhiteSpace(Author) && OnlineMusic.AudiusId(Key[7..])
                && Regex.IsMatch(Page, @"\Ahttps://audius\.co/[a-zA-Z0-9_.-]+/[a-zA-Z0-9_%-][a-zA-Z0-9_.%~-]*\z", RegexOptions.NonBacktracking);
        if (License != OnlineMusic.ReadLicense(LicenseUrl) || !OnlineMusic.PermittedCredit(License, Author)) return false;
        if (Key.StartsWith("Incompetech:", StringComparison.Ordinal))
            return Source == OnlineMusic.Name(MusicSource.Incompetech) && Author == "Kevin MacLeod" && License == "CC BY 4.0"
                && Regex.IsMatch(Key, @"\AIncompetech:[A-Z]{2}[A-Z0-9]{3}[0-9]{7}\z", RegexOptions.NonBacktracking)
                && Page == "https://incompetech.com/music/royalty-free/music.html?isrc=" + Key["Incompetech:".Length..];
        if (Key.StartsWith("ScottBuckley:", StringComparison.Ordinal))
            return Source == OnlineMusic.Name(MusicSource.ScottBuckley) && Author == "Scott Buckley" && License == "CC BY 4.0"
                && Regex.IsMatch(Key, @"\AScottBuckley:[0-9]{1,20}\z", RegexOptions.NonBacktracking)
                && Regex.IsMatch(Page, @"\Ahttps://www\.scottbuckley\.com\.au/library/[a-z0-9-]+/\z", RegexOptions.NonBacktracking);
        if (Key.StartsWith("Jamendo:", StringComparison.Ordinal))
            return Source == OnlineMusic.Name(MusicSource.Jamendo) && Key.Length is > 8 and <= 28 && Key[8..].All(char.IsAsciiDigit)
                && Page == "https://www.jamendo.com/track/" + Key[8..];
        if (Key.StartsWith("CcMixter:", StringComparison.Ordinal))
        {
            var parts = Key[9..].Split('/');
            return Source == OnlineMusic.Name(MusicSource.CcMixter) && parts.Length == 2
                && parts.All(s => s.Length is > 0 and <= 20 && s.All(char.IsAsciiDigit))
                && Regex.IsMatch(Page, @"\Ahttps://ccmixter\.org/files/[a-zA-Z0-9_.-]+/[0-9]+\z", RegexOptions.NonBacktracking)
                && Page.EndsWith("/" + parts[0], StringComparison.Ordinal);
        }
        if (Key.StartsWith("Wikimedia:", StringComparison.Ordinal))
            return Source == OnlineMusic.Name(MusicSource.Wikimedia) && Key.Length > 10 && Key[10..].All(char.IsAsciiDigit)
                && Page == "https://commons.wikimedia.org/?curid=" + Key[10..];
        bool fma = Key.StartsWith("FreeMusicArchive:", StringComparison.Ordinal);
        if (!fma && !Key.StartsWith("Archive:", StringComparison.Ordinal)
            || Source != OnlineMusic.Name(fma ? MusicSource.FreeMusicArchive : MusicSource.Archive)) return false;
        var id = Key[(Key.IndexOf(':') + 1)..].Split('/');
        return id.Length == 2 && id[1].Length == 32 && id[1].All(char.IsAsciiHexDigit) &&
            Regex.IsMatch(id[0], @"^[a-zA-Z0-9_][a-zA-Z0-9._-]{0,149}$", RegexOptions.NonBacktracking)
            && Page == "https://archive.org/details/" + id[0];
    }

    internal string Attribution() => string.Join(Environment.NewLine, new[]
    {
        Title, Author, Collection, Uploader == "" ? "" : "上传者 " + Uploader, Source, Page, License, LicenseUrl
    }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
}
