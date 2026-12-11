// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LocalMedia;

public sealed partial class MainWindow
{
    readonly Dictionary<PictureBox, (Media Media, Action? Completed)> shownCovers = [];

    // Records restored onto a network share stay untouched until the user re-enables that location,
    // so no sidecar, tag or manual cover lookup may reach the share.
    CoverSource MakeCoverSource(Media media) => media.NetworkHold
        ? new(media.Id, "", "", media.Kind, Path.Combine(store.DirectoryPath, "cache"), "", ArtworkQuery.From(media))
        : new(media.Id, media.Path, media.Folder, media.Kind, Path.Combine(store.DirectoryPath, "cache"), media.CoverPath, ArtworkQuery.From(media));

    static Bitmap? TryLocalCover(CoverSource source)
    {
        var manual = TryCoverFile(source.CoverPath);
        if (manual != null) return manual;
        if (source.Path.Length == 0) return null;
        foreach (string extension in new[] { ".jpg", ".jpeg", ".png" })
        {
            string[] candidates = [Path.ChangeExtension(source.Path, extension), Path.Combine(source.Folder, "cover" + extension),
                Path.Combine(source.Folder, "folder" + extension), Path.Combine(source.Folder, "poster" + extension)];
            foreach (string path in candidates)
                if (TryCoverFile(path) is { } cover) return cover;
        }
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
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { return null; }
    }

    static Bitmap? TryCoverBytes(byte[] bytes)
    {
        try { using var stream = new MemoryStream(bytes, writable: false); using var image = Image.FromStream(stream); return DisplayCover(image); }
        catch (Exception error) when (error is ArgumentException or ExternalException) { return null; }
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

    void RefreshArtwork(string? key = null)
    {
        if (shuttingDown || IsDisposed) return;
        bool Match(Media? media) => media != null && ArtworkQuery.From(media) is { } query && (key == null || key == query.Key);
        foreach (var entry in libraryShelves.Values)
            entry.Shelf.RefreshCovers(item => Match(item.Tag as Media ?? (item.Tag as ShelfAlbum)?.Items.FirstOrDefault()));
        foreach (var (box, entry) in shownCovers.ToArray())
            if (!box.IsDisposed && Match(entry.Media)) LoadCover(entry.Media, box, entry.Completed);
    }

    void ShowArtworkCredit(ArtworkCredit credit)
    {
        string description = string.Join(" · ", new[] { credit.Provider, credit.Author, credit.License }.Where(text => !string.IsNullOrWhiteSpace(text)));
        using var dialog = new SettingsDialog("封面来源", description, new Size(500, 204), dpiFactor, BaseFont, "打开来源");
        if (dialog.ShowDialog(this) == DialogResult.OK)
            Process.Start(new ProcessStartInfo(credit.Source) { UseShellExecute = true });
    }
}
