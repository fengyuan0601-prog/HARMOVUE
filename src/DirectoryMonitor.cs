// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

internal sealed record MediaRename(string Before, string After);
// Paths holds changed files and, for folders that were created, removed or
// renamed, the folder paths themselves. Consumers treat a folder path as
// covering everything below it (Store.IsUnderAny), so such a change rescans
// only the media folder (root) that contains it. NeedsFullCheck is reserved
// for lost events: a watcher error/overflow, a newly started watch, or more
// than 4096 pending paths.
internal sealed record DirectoryChanges(HashSet<string> Paths, MediaRename[] Renames, bool NeedsFullCheck, bool HasFolders);

// Native directory handles belong to one worker. Configure/Dispose only publish
// intent; a sleeping share can never hold a lock needed by the UI thread.
public sealed class DirectoryMonitor : IDisposable
{
    const int MaximumPaths = 4096;
    readonly object gate = new();
    readonly Func<string, FileSystemWatcher> create;
    // Two watchers per root: one reports only files, one only folders. A
    // folder event is therefore a confirmed folder, without probing a path
    // that no longer exists.
    readonly Dictionary<string, (FileSystemWatcher Files, FileSystemWatcher Folders)> watches = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentQueue<string> errors = new();
    readonly HashSet<string> changedPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly List<MediaRename> renames = [];
    bool fullCheck, hasFolders;
    string[] wanted = [], active = [];
    int revision;
    bool running;
    volatile bool disposed;
    long changed, firstChange, retryAt;
    public DirectoryMonitor() : this(path => new FileSystemWatcher(path)) { }
    internal DirectoryMonitor(Func<string, FileSystemWatcher> create) => this.create = create;
    public bool Due
    {
        get
        {
            long last = Interlocked.Read(ref changed), now = Environment.TickCount64;
            return !disposed && last != 0 && (now - last >= 450 || now - Interlocked.Read(ref firstChange) >= 3000);
        }
    }
    void Signal()
    {
        long now = Environment.TickCount64;
        if (changed == 0) Interlocked.Exchange(ref firstChange, now);
        Interlocked.Exchange(ref changed, now);
    }
    public bool RetryDue => Interlocked.Read(ref retryAt) is long value && value != 0 && DateTime.UtcNow.Ticks >= value;
    internal bool IsWatching(string path) => !disposed && Volatile.Read(ref active).Contains(path, StringComparer.OrdinalIgnoreCase);
    public void Acknowledge() => Interlocked.Exchange(ref changed, 0);
    internal DirectoryChanges TakeChanges()
    {
        lock (gate)
        {
            var result = new DirectoryChanges(new(changedPaths, StringComparer.OrdinalIgnoreCase), renames.ToArray(), fullCheck, hasFolders);
            changedPaths.Clear(); renames.Clear(); fullCheck = hasFolders = false; Acknowledge();
            return result;
        }
    }
    // Puts back what an interrupted scan had taken. Without a signal the
    // changes wait for the next event or periodic check.
    internal void Requeue(DirectoryChanges changes, bool signal)
    {
        lock (gate)
        {
            if (disposed || wanted.Length == 0) return;
            foreach (string path in changes.Paths) Add(path);
            renames.InsertRange(0, changes.Renames);
            fullCheck |= changes.NeedsFullCheck; hasFolders |= changes.HasFolders;
            if (signal && (fullCheck || changedPaths.Count != 0 || renames.Count != 0)) Signal();
        }
    }
    public void Configure(IEnumerable<string> roots)
    {
        var paths = roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (gate)
        {
            if (disposed) return;
            wanted = paths; revision++;
            if (paths.Length == 0) { changedPaths.Clear(); renames.Clear(); fullCheck = hasFolders = false; Acknowledge(); }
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
    static void Release((FileSystemWatcher Files, FileSystemWatcher Folders) pair) { pair.Files.Dispose(); pair.Folders.Dispose(); }
    void Drain()
    {
        while (true)
        {
            string[] paths; int version;
            lock (gate) { paths = wanted; version = revision; }
            while (errors.TryDequeue(out string? failed))
                if (watches.Remove(failed, out var broken)) Release(broken);
            foreach (string old in watches.Keys.Except(paths, StringComparer.OrdinalIgnoreCase).ToArray())
                if (watches.Remove(old, out var watch)) Release(watch);
            bool failedAny = false, added = false;
            foreach (string path in paths)
            {
                if (Stale(version)) break;
                if (watches.ContainsKey(path)) continue;
                FileSystemWatcher? files = null, folders = null;
                try
                {
                    files = Watch(path, NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, folder: false);
                    folders = Watch(path, NotifyFilters.DirectoryName, folder: true);
                    if (Stale(version)) { files.Dispose(); folders.Dispose(); continue; }
                    watches.Add(path, (files, folders)); added = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                { files?.Dispose(); folders?.Dispose(); failedAny = true; }
            }
            Volatile.Write(ref active, watches.Keys.ToArray());
            if (added && paths.Length > 0)
                lock (gate) { if (!disposed && revision == version) { fullCheck = true; Signal(); } }
            Interlocked.Exchange(ref retryAt, failedAny || !errors.IsEmpty ? DateTime.UtcNow.AddSeconds(15).Ticks : 0);
            lock (gate)
            {
                if (version != revision) continue;
                running = false;
                return;
            }
        }
    }
    FileSystemWatcher Watch(string root, NotifyFilters filter, bool folder)
    {
        var watch = create(root);
        try
        {
            watch.IncludeSubdirectories = true;
            watch.NotifyFilter = filter;
            FileSystemEventHandler handler = (_, e) => Record(root, e.ChangeType, e.FullPath, (e as RenamedEventArgs)?.OldFullPath, folder);
            watch.Created += handler; watch.Deleted += handler; watch.Changed += handler;
            watch.Renamed += (_, e) => Record(root, e.ChangeType, e.FullPath, e.OldFullPath, folder);
            watch.Error += (_, _) => { lock (gate) { if (disposed) return; fullCheck = true; errors.Enqueue(root); Signal(); Interlocked.Exchange(ref retryAt, DateTime.UtcNow.AddSeconds(15).Ticks); } };
            watch.EnableRaisingEvents = true;
            return watch;
        }
        catch { watch.Dispose(); throw; }
    }

    static bool Relevant(string path)
    {
        string extension = Path.GetExtension(path);
        return Scanner.Extensions.Contains(extension)
            || extension.Equals(".cue", StringComparison.OrdinalIgnoreCase)
            || CoverSource.IsImage(extension);
    }

    // One watcher event. Folder events come from the folder-only watcher.
    //  - Files: only media, CUE and cover-image paths matter; a deleted .tmp,
    //    .part or .nfo is ignored instead of forcing a rescan (D3).
    //  - Folders: Created/Deleted/Renamed record the folder path (and the old
    //    path of a rename). Files moved in or out with a folder raise no events
    //    of their own, so the containing media folder is rescanned. A folder's
    //    Changed event only repeats what the file events already reported.
    internal void Record(string root, WatcherChangeTypes type, string path, string? oldPath, bool folder)
    {
        bool newRelevant, oldRelevant;
        if (folder)
        {
            if (type == WatcherChangeTypes.Changed) return;
            newRelevant = true; oldRelevant = oldPath != null;
        }
        else
        {
            newRelevant = Relevant(path); oldRelevant = oldPath != null && Relevant(oldPath);
            if (!newRelevant && !oldRelevant) return;
        }
        lock (gate)
        {
            if (disposed || !wanted.Contains(root, StringComparer.OrdinalIgnoreCase)) return;
            hasFolders |= folder;
            if (newRelevant) Add(path);
            if (oldRelevant) Add(oldPath!);
            if (!folder && type == WatcherChangeTypes.Renamed && oldPath != null && Scanner.IsMediaPath(oldPath) && Scanner.IsMediaPath(path) && renames.Count < 2048)
                renames.Add(new(oldPath, path));
            Signal();
        }
    }
    void Add(string path)
    {
        if (changedPaths.Count >= MaximumPaths) fullCheck = true;
        else changedPaths.Add(path);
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
