// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

internal sealed record MediaRename(string Before, string After);
internal sealed record DirectoryChanges(HashSet<string> Paths, MediaRename[] Renames, bool NeedsFullCheck);

// Native directory handles belong to one worker. Configure/Dispose only publish
// intent; a sleeping share can never hold a lock needed by the UI thread.
public sealed class DirectoryMonitor : IDisposable
{
    readonly object gate = new();
    readonly Func<string, FileSystemWatcher> create;
    readonly Dictionary<string, FileSystemWatcher> watches = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentQueue<string> errors = new();
    readonly HashSet<string> changedPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly List<MediaRename> renames = [];
    bool fullCheck;
    string[] wanted = [], active = [];
    int revision;
    bool running;
    volatile bool disposed;
    long changed, retryAt;
    public DirectoryMonitor() : this(path => new FileSystemWatcher(path)) { }
    internal DirectoryMonitor(Func<string, FileSystemWatcher> create) => this.create = create;
    public bool Due => !disposed && Interlocked.Read(ref changed) is long value && value != 0 && DateTime.UtcNow.Ticks - value > TimeSpan.FromSeconds(3).Ticks;
    public bool RetryDue => Interlocked.Read(ref retryAt) is long value && value != 0 && DateTime.UtcNow.Ticks >= value;
    internal bool IsWatching(string path) => !disposed && Volatile.Read(ref active).Contains(path, StringComparer.OrdinalIgnoreCase);
    public void Acknowledge() => Interlocked.Exchange(ref changed, 0);
    internal DirectoryChanges TakeChanges()
    {
        lock (gate)
        {
            var result = new DirectoryChanges(new(changedPaths, StringComparer.OrdinalIgnoreCase), renames.ToArray(), fullCheck);
            changedPaths.Clear(); renames.Clear(); fullCheck = false; Acknowledge();
            return result;
        }
    }
    public void Configure(IEnumerable<string> roots)
    {
        var paths = roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (gate)
        {
            if (disposed) return;
            wanted = paths; revision++;
            if (paths.Length == 0) { changedPaths.Clear(); renames.Clear(); fullCheck = false; Acknowledge(); }
            Start();
        }
    }
    void Start() { if (!running) { running = true; _ = Task.Run(Drain); } }
    public void Retry() { lock (gate) { if (!disposed && RetryDue) { revision++; Start(); } } }
    public bool RequestRetry()
    {
        lock (gate)
        {
            if (disposed || running || !RetryDue) return false;
            revision++; Start(); return true;
        }
    }
    bool Stale(int version) { lock (gate) return revision != version || disposed; }
    void Drain()
    {
        while (true)
        {
            string[] paths; int version;
            lock (gate) { paths = wanted; version = revision; }
            while (errors.TryDequeue(out string? failed))
                if (watches.Remove(failed, out var broken)) broken.Dispose();
            foreach (string old in watches.Keys.Except(paths, StringComparer.OrdinalIgnoreCase).ToArray())
                if (watches.Remove(old, out var watch)) watch.Dispose();
            bool failedAny = false, added = false;
            foreach (string path in paths)
            {
                if (Stale(version)) break;
                if (watches.ContainsKey(path)) continue;
                FileSystemWatcher? watch = null;
                try
                {
                    watch = create(path);
                    watch.IncludeSubdirectories = true;
                    watch.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size;
                    watch.Created += Change; watch.Deleted += Change; watch.Changed += Change; watch.Renamed += Change;
                    watch.Error += (_, _) => { lock (gate) { if (disposed) return; fullCheck = true; errors.Enqueue(path); Interlocked.Exchange(ref changed, DateTime.UtcNow.Ticks); Interlocked.Exchange(ref retryAt, DateTime.UtcNow.AddSeconds(15).Ticks); } };
                    watch.EnableRaisingEvents = true;
                    if (Stale(version)) { watch.Dispose(); continue; }
                    watches.Add(path, watch); added = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                { watch?.Dispose(); failedAny = true; }
            }
            Volatile.Write(ref active, watches.Keys.ToArray());
            if (added && paths.Length > 0)
                lock (gate) { if (!disposed && revision == version) { fullCheck = true; Interlocked.Exchange(ref changed, DateTime.UtcNow.Ticks); } }
            Interlocked.Exchange(ref retryAt, failedAny || !errors.IsEmpty ? DateTime.UtcNow.AddSeconds(15).Ticks : 0);
            lock (gate)
            {
                if (version != revision) continue;
                running = false;
                return;
            }
        }
    }
    void Change(object sender, FileSystemEventArgs e)
    {
        string extension = Path.GetExtension(e.FullPath).ToLowerInvariant();
        string old = e is RenamedEventArgs renamed ? Path.GetExtension(renamed.OldFullPath).ToLowerInvariant() : "";
        bool media = Scanner.Extensions.Contains(extension), oldMedia = Scanner.Extensions.Contains(old);
        bool directory = e.ChangeType != WatcherChangeTypes.Changed && Directory.Exists(e.FullPath);
        bool unknownRemoval = e.ChangeType == WatcherChangeTypes.Deleted && !media && extension is not (".cue" or ".jpg" or ".jpeg" or ".png");
        if (!directory && !unknownRemoval && extension.Length != 0 && !media && !oldMedia && extension is not (".cue" or ".jpg" or ".jpeg" or ".png") && old != ".cue") return;
        lock (gate)
        {
            if (disposed || sender is FileSystemWatcher watch && !wanted.Contains(watch.Path, StringComparer.OrdinalIgnoreCase)) return;
            if (changedPaths.Count >= 4096 || extension.Length == 0 || directory || unknownRemoval) fullCheck = true;
            else if (media) changedPaths.Add(e.FullPath);
            if (!directory && e is RenamedEventArgs moved && oldMedia)
            {
                if (changedPaths.Count < 4096) changedPaths.Add(moved.OldFullPath);
                if (media && renames.Count < 2048) renames.Add(new(moved.OldFullPath, moved.FullPath));
            }
            Interlocked.Exchange(ref changed, DateTime.UtcNow.Ticks);
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; wanted = []; revision++; Acknowledge(); Interlocked.Exchange(ref retryAt, 0); Start();
        }
    }
}
