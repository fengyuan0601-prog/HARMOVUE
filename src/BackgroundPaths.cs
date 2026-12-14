// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

internal static class BackgroundPaths
{
    static readonly FileProbePool directories = new();
    public static Task<bool> DirectoryExistsAsync(string path, CancellationToken cancel) =>
        directories.RunAsync(path, () => Directory.Exists(path), cancel);
}

// The caller can stop waiting for a blocked native open. The worker keeps
// its slot until the actual read has returned, even after cancellation.
internal sealed class FileProbePool
{
    readonly SemaphoreSlim local = new(2, 2), remote = new(2, 2);

    // Classify the sheet and its backing file independently. A mapped drive
    // may look like an ordinary volume, so check its type off the UI thread.
    internal static bool Remote(string? path)
    {
        if (SafeValues.IsNetworkPath(path)) return true;
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        try { return Path.GetPathRoot(path) is { Length: >= 2 } root && new DriveInfo(root).DriveType == DriveType.Network; }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException) { return true; }
    }

    internal SemaphoreSlim ForWorker(string path, string? companion = null) =>
        Remote(path) || Remote(companion) ? remote : local;

    internal Task<T> RunAsync<T>(string path, Func<T> probe, CancellationToken cancel, string? companion = null)
    {
        var work = Task.Run(async () =>
        {
            var slots = ForWorker(path, companion);
            await slots.WaitAsync(cancel).ConfigureAwait(false);
            try { cancel.ThrowIfCancellationRequested(); return probe(); }
            finally { slots.Release(); }
        }, cancel);
        return work.WaitAsync(cancel);
    }
}
