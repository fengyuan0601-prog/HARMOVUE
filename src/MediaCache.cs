// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace LocalMedia;

// One budget for generated covers, thumbnail images and normalized subtitles.
// The directory must be the application's dedicated cache directory. Media and
// persistent user-selected artwork are never candidates for eviction.
public static class MediaCache
{
    public const long MaximumBytes = 256L * 1024 * 1024;
    public const long WorkspaceBytes = 8L * 1024 * 1024;
    static readonly ConcurrentDictionary<string, CacheState> states = new(StringComparer.OrdinalIgnoreCase);
    sealed class CacheState
    {
        public readonly object Gate = new();
        public readonly Dictionary<string, int> Pins = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, DateTime> Uses = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Workspaces = new(StringComparer.OrdinalIgnoreCase);
    }
    sealed class Lease(CacheState state, string path) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lock (state.Gate)
            {
                if (state.Pins.TryGetValue(path, out int count))
                { if (count <= 1) state.Pins.Remove(path); else state.Pins[path] = count - 1; }
            }
        }
    }
    sealed class EmptyLease : IDisposable { public void Dispose() { } }
    static readonly IDisposable empty = new EmptyLease();

    static string Root(string directory, bool create = false)
    {
        string full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Path.GetFileName(full).Equals("cache", StringComparison.OrdinalIgnoreCase))
            throw new IOException("缓存操作仅允许播放器的 cache 目录。");
        CheckChain(full, full);
        if (create) { Directory.CreateDirectory(full); CheckChain(full, full); }
        return full;
    }
    // Eviction deletes files, so no link may redirect it out of the cache tree:
    // the cache folder itself and everything below it must be real folders and
    // files. Links above the cache folder (Data moved behind a junction, a
    // profile folder redirected to another drive) do not change which files
    // are inside the tree and are allowed (D6).
    internal static void CheckChain(string path, string root)
    {
        string top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!full.Equals(top, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("缓存操作超出了播放器的 cache 目录。");
        for (string? current = full; current != null && current.Length >= top.Length; current = Path.GetDirectoryName(current))
        {
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("缓存位置包含链接目录，已停止操作以保护原文件。");
            if (current.Length == top.Length) break;
        }
    }

    // A cache file name derived from an id or key. Ids are GUIDs in every
    // library this version loads, but a name never comes straight from data:
    // anything but [A-Za-z0-9_-] (max 64) is replaced by its SHA-256, so no
    // "..", separator, drive or device name can leave the cache folder (S1).
    public static string EntryPath(string cacheDirectory, string key, string extension)
    {
        bool plain = key.Length is > 0 and <= 64 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
        if (plain && key.Length is 3 or 4)
        {
            string prefix = key[..3].ToUpperInvariant();
            plain = key.Length == 3 ? prefix is not ("CON" or "PRN" or "AUX" or "NUL")
                : !char.IsAsciiDigit(key[3]) || prefix is not ("COM" or "LPT");
        }
        string name = plain ? key : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        if (extension.Length > 0 && (extension[0] != '.' || extension.Length > 16 || !extension[1..].All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("缓存扩展名无效。", nameof(extension));
        return Path.Combine(Path.GetFullPath(cacheDirectory), name + extension);
    }
    static string Destination(string root, string path)
    {
        string full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(full), root, StringComparison.OrdinalIgnoreCase))
            throw new IOException("生成缓存必须直接位于播放器缓存目录。");
        CheckChain(full, root);
        return full;
    }
    internal static string NativeShaderDirectory(string directory)
    {
        string root = Root(directory, create: true);
        string destination = Destination(root, Path.Combine(root, "mpv-shaders"));
        Directory.CreateDirectory(destination);
        CheckChain(destination, root);
        return destination;
    }
    static readonly EnumerationOptions scan = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
    static IEnumerable<FileInfo> Files(string root) =>
        Directory.Exists(root) ? new DirectoryInfo(root).GetFiles("*", scan) : [];
    static bool Working(CacheState state, string path)
    {
        foreach (string work in state.Workspaces)
            if (path.Length > work.Length && path[work.Length] == Path.DirectorySeparatorChar && path.StartsWith(work, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    static bool MakeRoom(CacheState state, string root, long additional)
    {
        if (additional < 0 || additional > MaximumBytes) return false;
        // Use byte counts already returned by directory enumeration. Allocate
        // names and sort by recency only when eviction is actually needed.
        var sizes = new FileSystemEnumerable<long>(root, (ref FileSystemEntry entry) => entry.IsDirectory ? 0 : entry.Length, scan)
        {
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !state.Workspaces.Contains(entry.ToFullPath())
        };
        long used = sizes.Sum() + state.Workspaces.Count * WorkspaceBytes;
        if (used + additional <= MaximumBytes) return true;
        var files = Files(root).Where(file => !Working(state, file.FullName)).ToArray();
        used = files.Sum(file => file.Length) + state.Workspaces.Count * WorkspaceBytes;
        foreach (var file in files.OrderBy(file => state.Uses.GetValueOrDefault(file.FullName, file.LastWriteTimeUtc)))
        {
            if (used + additional <= MaximumBytes) return true;
            if (state.Pins.ContainsKey(file.FullName)) continue;
            try
            {
                CheckChain(file.FullName, root);
                long size = file.Length; file.Delete(); used -= size; state.Uses.Remove(file.FullName);
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return used + additional <= MaximumBytes;
    }
    static IDisposable Pin(CacheState state, string path)
    {
        state.Pins[path] = state.Pins.GetValueOrDefault(path) + 1;
        state.Uses[path] = DateTime.UtcNow;
        return new Lease(state, path);
    }
    public static IDisposable Acquire(string directory, string path)
    {
        string root = Root(directory), full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(full), root, StringComparison.OrdinalIgnoreCase)) return empty;
        var state = states.GetOrAdd(root, _ => new());
        lock (state.Gate)
        {
            Destination(root, full);
            if (!File.Exists(full)) throw new FileNotFoundException("缓存已失效，请重新加载。", full);
            return Pin(state, full);
        }
    }
    // Only the decoder's cache may be repaired. Sidecar files and user
    // artwork never enter this path. A pinned frame remains owned by SMTC.
    internal static bool ValidFrame(string directory, string path)
    {
        if (!File.Exists(path)) return false;
        string root = Root(directory);
        var state = states.GetOrAdd(root, _ => new());
        lock (state.Gate)
        {
            CheckChain(path, root);
            if (!File.Exists(path)) return false;
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length is >= 4 and <= WorkspaceBytes)
                {
                    file.Position = file.Length - 2;
                    if (file.ReadByte() == 255 && file.ReadByte() == 217)
                    {
                        file.Position = 0;
                        using var image = Image.FromStream(file, false, true);
                        if (image.Width <= 640 && image.Height <= 640 && image.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Jpeg.Guid)
                        {
                            if (!Working(state, path)) state.Uses[path] = DateTime.UtcNow;
                            return true;
                        }
                    }
                }
            }
            catch (Exception error) when (error is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { }
            if (!state.Pins.ContainsKey(path)) { File.Delete(path); state.Uses.Remove(path); }
            return false;
        }
    }

    public static bool TryWrite(string directory, string destination, byte[] bytes) => Publish(directory, destination, bytes.LongLength, stream => stream.Write(bytes), false, out _);
    public static bool TryWritePinned(string directory, string destination, byte[] bytes, out IDisposable lease) => Publish(directory, destination, bytes.LongLength, stream => stream.Write(bytes), true, out lease);
    public static bool TryCopy(string directory, string destination, string source)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Publish(directory, destination, input.Length, stream => input.CopyTo(stream), false, out _);
    }
    static bool Publish(string directory, string destination, long length, Action<Stream> write, bool pin, out IDisposable lease)
    {
        lease = empty;
        string root = Root(directory, create: true), path = Destination(root, destination);
        var state = states.GetOrAdd(root, _ => new());
        lock (state.Gate)
        {
            if (File.Exists(path))
            {
                // Existing entries may come from an older unbounded cache.
                // Protect this entry while bringing the rest under the limit.
                using var guard = Pin(state, path);
                if (!MakeRoom(state, root, 0)) return false;
                if (pin) lease = Pin(state, path);
                return true;
            }
            if (!MakeRoom(state, root, length)) return false;
            string temporary = Path.Combine(root, ".publish-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { write(stream); if (stream.Length != length) throw new IOException("生成缓存大小发生变化，未发布不完整文件。"); stream.Flush(); }
                CheckChain(path, root); File.Move(temporary, path, overwrite: false);
                state.Uses[path] = DateTime.UtcNow;
                if (pin) lease = Pin(state, path);
                return true;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    public sealed class Workspace : IDisposable
    {
        readonly CacheState state;
        readonly string root;
        int disposed;
        public string DirectoryPath { get; }
        internal Workspace(object owner, string root, string path) { state = (CacheState)owner; this.root = root; DirectoryPath = path; }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lock (state.Gate)
            {
                // Only this generated workspace. No recursive delete through a
                // reparse point, and never a path supplied by a media record.
                try
                {
                    CheckChain(DirectoryPath, root);
                    foreach (var file in Files(DirectoryPath)) { CheckChain(file.FullName, root); file.Delete(); }
                    if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath);
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
                finally { state.Workspaces.Remove(DirectoryPath); }
                // If cleanup was blocked by a file handle, its real bytes are
                // counted by the next budget pass instead of being forgotten.
            }
        }
    }
    public static Workspace? CreateWorkspace(string directory)
    {
        string root = Root(directory, create: true);
        var state = states.GetOrAdd(root, _ => new());
        lock (state.Gate)
        {
            if (!MakeRoom(state, root, WorkspaceBytes)) return null;
            string path = Path.Combine(root, ".work-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path); state.Workspaces.Add(path);
            return new Workspace(state, root, path);
        }
    }
    public static Task<long> GetSizeAsync(string directory) => Task.Run(() =>
    {
        string root = Root(directory); var state = states.GetOrAdd(root, _ => new());
        lock (state.Gate) return Files(root).Sum(file => file.Length);
    });
    public static Task ClearAsync(string directory) => Task.Run(() =>
    {
        string root = Root(directory); var state = states.GetOrAdd(root, _ => new());
        lock (state.Gate)
            foreach (var file in Files(root))
            {
                if (state.Pins.ContainsKey(file.FullName) || Working(state, file.FullName)) continue;
                try { CheckChain(file.FullName, root); file.Delete(); state.Uses.Remove(file.FullName); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
    });
}
