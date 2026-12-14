// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LocalMedia;

public sealed partial class Mpv
{
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern nint mpv_create_client(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void mpv_destroy(nint handle);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_hook_add(nint handle, ulong user, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int priority);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_hook_continue(nint handle, ulong id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void mpv_wakeup(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    struct HookEvent { public nint Name; public ulong Id; }

    // An occurrence has a private, unopenable URL until the native on_load
    // hook verifies its CUE. Ordinary entries still go straight to libmpv.
    // A separate client services the hook independently of the UI timer.
    internal sealed class CueLoadGuard : IDisposable
    {
        sealed record CueSource(Media Media, uint Track, string Path, string DeclaredPath, string Sheet, double Start, double? End);
        readonly ConcurrentDictionary<string, CueSource> paths = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<long, int> skipped = new();
        static readonly FileProbePool probes = new();
        readonly string prefix = "harmovue-cue://" + Guid.NewGuid().ToString("N") + "/";
        readonly CancellationTokenSource closing = new();
        readonly Store store;
        readonly nint client;
        readonly Thread pump;
        long serial;

        internal CueLoadGuard(Mpv engine, Store store)
        {
            this.store = store;
            client = mpv_create_client(engine.Handle, "harmovue_cue");
            if (client == 0) throw new InvalidOperationException("无法初始化 CUE 播放检查。");
            try
            {
                if (mpv_hook_add(client, 0, "on_load", 0) < 0)
                    throw new InvalidOperationException("无法注册 CUE 播放检查。");
                pump = new Thread(Run) { IsBackground = true, Name = "HARMOVUE CUE" };
                pump.Start();
            }
            catch { mpv_destroy(client); closing.Dispose(); throw; }
        }

        internal string Add(Media media, string path, string sheet, double start, double? end, string? declaredPath = null)
        {
            string alias = prefix + (++serial).ToString(CultureInfo.InvariantCulture);
            paths[alias] = new CueSource(media, media.Track, path, declaredPath ?? path, sheet, start, end);
            return alias;
        }

        internal void ClearPaths() => paths.Clear();
        internal void Remove(string alias) => paths.TryRemove(alias, out _);

        internal bool ConsumeSkip(long entry)
        {
            while (skipped.TryGetValue(entry, out int count))
            {
                bool consumed = count == 1
                    ? skipped.TryRemove(new KeyValuePair<long, int>(entry, count))
                    : skipped.TryUpdate(entry, count - 1, count);
                if (consumed) return true;
            }
            return false;
        }

        void Run()
        {
            long? entry = null;
            while (!closing.IsCancellationRequested)
            {
                var message = Marshal.PtrToStructure<Event>(mpv_wait_event(client, -1));
                if (message.Id == 1) return; // MPV_EVENT_SHUTDOWN
                if (message.Id == 6) // MPV_EVENT_START_FILE precedes on_load.
                    entry = message.Data == 0 ? null : Marshal.ReadInt64(message.Data);
                if (message.Id != 25) continue; // MPV_EVENT_HOOK
                ulong hook = Marshal.PtrToStructure<HookEvent>(message.Data).Id;
                try { Resolve(entry); }
                catch (Exception e) { Debug.WriteLine(e); }
                finally { mpv_hook_continue(client, hook); }
            }
        }

        bool Aborted() => closing.IsCancellationRequested || ReadProperty(client, "playback-abort") == "yes";

        void Resolve(long? entry)
        {
            string alias = ReadProperty(client, "stream-open-filename");
            if (!paths.TryGetValue(alias, out var cue) || Aborted()) return;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            CancellationToken token = deadline.Token;
            // Recheck after disk I/O, in case a scan or relink changed this occurrence.
            bool Current() => !token.IsCancellationRequested && store.MatchesCue(cue.Media, cue.Path, cue.Sheet, cue.Start, cue.End);
            var probe = probes.RunAsync(cue.Sheet, () => Current() && CueSheetMatches(cue, token) && Current(), token, cue.Path);
            try
            {
                while (!probe.Wait(20, token))
                    if (Aborted()) return;
                if (probe.Result && !Aborted() && paths.ContainsKey(alias))
                {
                    mpv_set_property_string(client, "stream-open-filename", cue.Path);
                    return;
                }
            }
            catch (OperationCanceledException) { }
            catch (AggregateException e) when (e.InnerException is OperationCanceledException) { }
            finally { deadline.Cancel(); }

            // Leaving the private URL in place lets mpv skip this occurrence
            // and keeps native indices, history, and saved queue intact.
            if (!Aborted() && entry.HasValue)
                skipped.AddOrUpdate(entry.Value, 1, (_, count) => count + 1);
        }

        static bool CueSheetMatches(CueSource expected, CancellationToken token)
        {
            try
            {
                return Scanner.ReadCueSheet(expected.Sheet, token).Any(track => track.Number == expected.Track
                    && track.Path.Equals(expected.DeclaredPath, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(track.Start - expected.Start) < .000001 && track.End == expected.End);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
        }

        public void Dispose()
        {
            closing.Cancel();
            mpv_wakeup(client);
            pump.Join();
            mpv_destroy(client);
            closing.Dispose();
        }
    }
}
