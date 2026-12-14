// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LocalMedia;

// Immutable snapshot shared by the native media controls and the library.
// No file-system query or image decode runs while taking the snapshot.
internal sealed record CoverSource(string Id, string Path, string Kind, string CacheDirectory, string CoverPath,
    ArtworkQuery? Artwork, long Size, DateTime Modified)
{
    static readonly string[] extensions = [".jpg", ".jpeg", ".png"];
    internal static CoverSource From(Media media, string data) => new(media.Id, media.NetworkHold ? "" : media.Path,
        media.Kind, System.IO.Path.Combine(data, "cache"), media.NetworkHold ? "" : media.CoverPath,
        media.NetworkHold ? null : ArtworkQuery.From(media), media.Size, media.ModifiedUtc);

    internal IEnumerable<string> Candidates()
    {
        if (Path.Length == 0) yield break;
        if (CoverPath.Length > 0) yield return CoverPath;
        string folder = System.IO.Path.GetDirectoryName(Path) ?? "";
        foreach (var extension in extensions)
        {
            yield return System.IO.Path.ChangeExtension(Path, extension);
            yield return System.IO.Path.Combine(folder, "cover" + extension);
            yield return System.IO.Path.Combine(folder, "folder" + extension);
            yield return System.IO.Path.Combine(folder, "poster" + extension);
        }
    }

    internal static bool IsImage(string extension) => extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    internal bool AffectedBy(IReadOnlySet<string> changed) => Path.Length != 0 &&
        (changed.Contains(Path) || Candidates().Any(changed.Contains));
}

public sealed partial class MainWindow
{
    readonly Dictionary<PictureBox, (Media Media, Action? Completed)> shownCovers = [];

    static Bitmap? TryLocalCover(CoverSource source)
    {
        foreach (string path in source.Candidates())
            if (TryCoverFile(path) is { } cover) return cover;
        if (source.Kind == "music" && File.Exists(source.Path))
        {
            try
            {
                using var file = TagLib.File.Create(source.Path);
                var picture = file.Tag.Pictures?.FirstOrDefault();
                if (picture != null) return TryCoverBytes(picture.Data.Data);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException) { }
        }
        return null;
    }

    static Bitmap? TryCoverFile(string path)
    {
        if (!File.Exists(path)) return null;
        try { using var image = Image.FromFile(path); return DisplayCover(image); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or ExternalException) { return null; }
    }

    static Bitmap? TryCoverBytes(byte[] bytes)
    {
        try { using var stream = new MemoryStream(bytes, writable: false); using var image = Image.FromStream(stream); return DisplayCover(image); }
        catch (Exception error) when (error is ArgumentException or OutOfMemoryException or ExternalException) { return null; }
    }

    void OnArtworkAvailable(string key)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() => RefreshArtwork(key)); }
        catch (InvalidOperationException) { }
    }

    void ArtworkNetworkChanged(object? sender, NetworkAvailabilityEventArgs args)
    {
        if (!args.IsAvailable || !IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() => { if (!shuttingDown && store.State.ArtworkEnabled) { artwork.NetworkRestored(); RefreshArtwork(); } }); }
        catch (InvalidOperationException) { }
    }

    void RefreshArtwork(string? key = null, IReadOnlySet<string>? changed = null)
    {
        if (shuttingDown || IsDisposed) return;
        bool Match(Media? media) => media != null && !media.NetworkHold &&
            (changed != null ? CoverSource.From(media, store.DirectoryPath).AffectedBy(changed)
                : key == null || ArtworkQuery.From(media)?.Key == key);
        foreach (var entry in libraryShelves.Values)
            entry.Shelf.RefreshCovers(item => item.Tag is CollectionTile tile ? tile.Art.Any(Match)
                : Match(item.Tag as Media ?? (item.Tag as ShelfAlbum)?.Items.FirstOrDefault()));
        foreach (var (box, entry) in shownCovers.ToArray())
            if (!box.IsDisposed && Match(entry.Media)) LoadCover(entry.Media, box, entry.Completed);
        if (Match(player.Current)) integration?.RefreshCover();
    }

    void ChangeCover(Media media, string path)
    {
        store.EditMedia(media, m => { m.CoverPath = path; m.HeldCoverPath = null; });
        Render();
        RefreshArtwork(changed: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { media.Path });
    }

    void ShowArtworkCredit(ArtworkCredit credit)
    {
        string description = string.Join(" · ", new[] { credit.Provider, credit.Author, credit.License }.Where(text => !string.IsNullOrWhiteSpace(text)));
        using var dialog = new SettingsDialog("封面来源", description, new Size(500, 204), dpiFactor, BaseFont, "打开来源");
        if (dialog.ShowDialog(this) == DialogResult.OK)
            Process.Start(new ProcessStartInfo(credit.Source) { UseShellExecute = true });
    }
}
