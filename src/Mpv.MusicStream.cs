// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace LocalMedia;

public sealed partial class Mpv
{
    // mpv/stream_cb.h. libmpv receives a random, process-local capability
    // rather than the network URL. Never call back into mpv from these threads.
    [StructLayout(LayoutKind.Sequential)]
    struct StreamInfo
    {
        public nint Cookie, Read, Seek, Size, Close, Cancel;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OpenFn(nint state, nint uri, out StreamInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate long ReadFn(nint cookie, nint destination, ulong count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate long SeekFn(nint cookie, long position);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate long SizeFn(nint cookie);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void NotifyFn(nint cookie);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int mpv_stream_cb_add_ro(nint ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme, nint state, OpenFn open);

    sealed class MusicProtocol
    {
        readonly ConcurrentDictionary<string, OnlineTrack> entries = new();
        readonly ConcurrentDictionary<string, string> failures = new();
        internal readonly OpenFn Callback;
        static readonly ReadFn read = Read;
        static readonly SeekFn seek = Seek;
        static readonly SizeFn size = Size;
        static readonly NotifyFn close = Close, cancel = Cancel;

        internal MusicProtocol(nint handle)
        {
            Callback = Open;
            if (mpv_stream_cb_add_ro(handle, "hvmusic", 0, Callback) < 0)
                throw new InvalidOperationException("当前播放内核不支持在线音乐。");
        }

        internal string Add(Media item)
        {
            string uri = "hvmusic://" + item.Id;
            entries[uri] = item.StreamTrack ?? throw new InvalidOperationException();
            return uri;
        }
        internal bool Failed(string id) => failures.ContainsKey(id);
        internal void Clear() { entries.Clear(); failures.Clear(); }
        internal string? Failure(string id) => failures.TryRemove(id, out var reason) ? reason : null;

        int Open(nint _, nint ptr, out StreamInfo info)
        {
            info = default;
            try
            {
                string uri = Marshal.PtrToStringUTF8(ptr) ?? "";
                if (!entries.TryGetValue(uri, out var track)) return -13;
                failures.TryRemove(uri["hvmusic://".Length..], out string? stale);
                info = new()
                {
                    Read = Marshal.GetFunctionPointerForDelegate(read),
                    Seek = Marshal.GetFunctionPointerForDelegate(seek),
                    Size = Marshal.GetFunctionPointerForDelegate(size),
                    Close = Marshal.GetFunctionPointerForDelegate(close),
                    Cancel = Marshal.GetFunctionPointerForDelegate(cancel),
                    Cookie = GCHandle.ToIntPtr(GCHandle.Alloc(new Reader(track, reason =>
                    {
                        if (entries.ContainsKey(uri)) failures[uri["hvmusic://".Length..]] = reason;
                    })))
                };
                return 0;
            }
            catch { return -20; }
        }

        // Opening is non-blocking. A slow connection can be interrupted by mpv
        // from the moment it has the cookie, including while reading the header.
        sealed class Reader(OnlineTrack track, Action<string> report) : IDisposable
        {
            readonly CancellationTokenSource lifetime = new();
            readonly byte[] buffer = new byte[64 * 1024];
            readonly ResumingMusicInput audio = new(token => OpenInput(track, token));
            bool failed;

            internal long Invoke(Func<IMusicInput, long> operation)
            {
                if (failed || lifetime.IsCancellationRequested) return -1;
                try { return operation(audio.InputAsync(lifetime.Token).GetAwaiter().GetResult()); }
                catch (Exception error)
                {
                    failed = true;
                    if (!lifetime.IsCancellationRequested) report(
                        audio.Opened && error is IOException or OperationCanceledException or HttpRequestException { StatusCode: null }
                            ? "网络连接中断" : OnlineMusic.Message(error));
                    return -1;
                }
            }
            internal long Copy(nint destination, ulong requested) => Invoke(_ =>
            {
                int capacity = (int)Math.Min((ulong)buffer.Length, requested);
                int count = audio.ReadAsync(buffer.AsMemory(0, capacity), lifetime.Token).GetAwaiter().GetResult();
                if (count > 0) Marshal.Copy(buffer, 0, destination, count);
                return count;
            });
            internal void Stop() => _ = lifetime.CancelAsync();
            public void Dispose() { audio.Dispose(); lifetime.Dispose(); }
        }

        static Reader Get(nint cookie) => (Reader)GCHandle.FromIntPtr(cookie).Target!;
        static long Read(nint cookie, nint destination, ulong count)
        {
            try { return Get(cookie).Copy(destination, count); } catch { return -1; }
        }
        static long Seek(nint cookie, long offset)
        {
            try { return Get(cookie).Invoke(input => input.Length >= 0 && input.Seek(offset) ? offset : -18); } catch { return -1; }
        }
        static long Size(nint cookie)
        {
            try { return Get(cookie).Invoke(input => input.Length < 0 ? -18 : input.Length); } catch { return -1; }
        }
        static void Cancel(nint cookie)
        {
            try { Get(cookie).Stop(); } catch { }
        }
        static void Close(nint cookie)
        {
            try
            {
                var handle = GCHandle.FromIntPtr(cookie);
                try { (handle.Target as Reader)?.Dispose(); }
                finally { handle.Free(); }
            }
            catch { }
        }
    }

    // Replaced only by the offline interruption test.
    internal static Func<OnlineTrack, CancellationToken, Task<IMusicInput>> OpenInput =
        async (track, token) => await MusicAudio.OpenAsync(track, false, token).ConfigureAwait(false);
    MusicProtocol? musicProtocol;
    internal string AddStream(Media media) => (musicProtocol ??= new MusicProtocol(Handle)).Add(media);
    internal void ResetStreams() => musicProtocol?.Clear();
    internal bool StreamFailed(string id) => musicProtocol?.Failed(id) == true;
    internal string? StreamFailure(string id) => musicProtocol?.Failure(id);
}
