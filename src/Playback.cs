// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Runtime.InteropServices;
using System.Globalization;
using System.Text.Json;
using System.Diagnostics;

namespace LocalMedia;

public sealed partial class Mpv : IDisposable
{
    const string Dll = "libmpv-2.dll";
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern nint mpv_create();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_initialize(nint h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_set_option_string(nint h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_set_property_string(nint h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern nint mpv_get_property_string(nint h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_command(nint h, nint args);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern nint mpv_wait_event(nint h, double timeout);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void mpv_free(nint p);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void mpv_terminate_destroy(nint h);
    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public int Id; public int Error; public ulong User; public nint Data;
    }
    public nint Handle
    {
        get; private set;
    }
    public event Action<int, int>? EventReceived;
    public int EndReason { get; private set; } = -1;
    public long? StartedEntryId { get; private set; }
    public long? EndedEntryId { get; private set; }
    public bool PollDrained { get; private set; }
    public Mpv(nint window, bool silent = false, string? pcm = null, string? thumbnail = null)
        : this(window, silent, pcm, thumbnail, false) { }

    internal Mpv(nint window, bool silent, string? pcm, string? thumbnail, bool tracePreparation, string? shaderCachePath = null)
    {
        // Body time excludes any preparation before entering this constructor.
        // Native-call scopes can include first binding/loading, not just mpv work.
        using var measure = UiPerformance.Measure("mpv_constructor_body");
        if (tracePreparation) Diagnostics.TracePlayback("native create begin");
        using (UiPerformance.Measure("mpv_create_call")) Handle = mpv_create();
        if (tracePreparation) Diagnostics.TracePlayback("native create end");
        if (Handle == 0)
            throw new Exception("无法创建 libmpv");
        try { Initialize(window, silent, pcm, thumbnail, tracePreparation, shaderCachePath); }
        catch { Dispose(); throw; }
    }
    void Initialize(nint window, bool silent, string? pcm, string? thumbnail, bool tracePreparation, string? shaderCachePath)
    {
        using (UiPerformance.Measure("mpv_options"))
        {
            Option("config", "no");
            // Library playback, probes and thumbnails only ever open local
            // files. Content sniffing must not turn such a file into a
            // playlist/HLS manifest that fetches network or other references
            // (ordered chapters, archives and lavf nested opens included).
            Option("access-references", "no");
            Option("load-unsafe-playlists", "no");
            TryOption("ytdl", "no");
            string? nativeLog = Environment.GetEnvironmentVariable("LOCALMEDIA_MPV_LOG");
            // Developer diagnostics: any absolute local path that does not yet
            // exist (never overwrite a file, never a network share).
            if (tracePreparation && Diagnostics.PlaybackTraceEnabled && nativeLog != null && Path.IsPathFullyQualified(nativeLog)
                && !nativeLog.StartsWith(@"\\", StringComparison.Ordinal) && !File.Exists(nativeLog))
            {
                Option("log-file", nativeLog);
                Option("msg-level", "all=v,ao/wasapi=trace,vo/gpu-next=v");
            }
            // libmpv's config=no leaves its default platform cache unresolved.
            // Keep native shader files in the application's dedicated cache.
            // They are included in the next managed cache budget pass; mpv
            // also applies its own renderer-specific shader cache policy.
            if (shaderCachePath != null) Option("gpu-shader-cache-dir", shaderCachePath);
            Option("terminal", "no");
            Option("idle", "yes");
            Option("keep-open", "no");
            Option("input-default-bindings", "no");
            Option("input-vo-keyboard", "no");
            Option("osc", "no");
            Option("gapless-audio", "yes");
            Option("prefetch-playlist", "no");
            Option("hwdec", "auto-safe");
            Option("sub-auto", "exact");
            Option("sub-codepage", "auto");
            Option("slang", "zh,chi,zho,eng");
            Option("subs-fallback","yes");
            Option("alang", "zh,chi,zho,eng");
            Option("audio-client-name", "HARMOVUE");
            if (window != 0)
                Option("wid", window.ToInt64().ToString());
            else
                Option("vo", "null");
            if (silent)
                Option("ao", "null");
            if (pcm != null)
            {
                Option("ao", "pcm");
                Option("ao-pcm-file", pcm);
                Option("audio-format", "s16");
                Option("audio-samplerate", "44100");
                Option("audio-channels", "stereo");
            }
            if (thumbnail != null)
            {
                Option("vo", "image");
                Option("vo-image-format", "jpg");
                Option("vo-image-outdir", thumbnail);
                Option("audio", "no");
                Option("frames", "1");
                Option("start", "10%");
                // Bound both dimensions: a very tall source must not turn a
                // small thumbnail task into a large temporary cache write.
                Option("vf", "lavfi=[scale=640:640:force_original_aspect_ratio=decrease:reset_sar=1]");
            }
        }
        int result;
        if (tracePreparation) Diagnostics.TracePlayback("native initialize begin");
        using (UiPerformance.Measure("mpv_initialize_call")) result = mpv_initialize(Handle);
        if (tracePreparation) Diagnostics.TracePlayback("native initialize end");
        if (result < 0)
            throw new Exception("播放内核初始化失败：" + result);
    }
    void Option(string n, string v)
    {
        int e = mpv_set_option_string(Handle, n, v);
        if (e < 0)
            throw new Exception($"内核选项 {n}: {e}");
    }
    // For options that only exist in some libmpv builds (e.g. without Lua).
    void TryOption(string n, string v) => _ = mpv_set_option_string(Handle, n, v);
    // Filesystem inputs are always absolute. The only other input is a
    // capability created internally by the music stream callback.
    internal static bool IsLocalFile(string path) =>
        !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && !path.Contains("://", StringComparison.Ordinal);
    internal static void RequireLocalFile(string path)
    {
        if (!IsLocalFile(path))
            throw new FileNotFoundException("只能播放本机或已连接媒体盘上的文件。", path);
    }
    public string Get(string n) => ReadProperty(Handle, n);
    static string ReadProperty(nint handle, string n)
    {
        var p = mpv_get_property_string(handle, n);
        if (p == 0)
            return "";
        try
        {
            return Marshal.PtrToStringUTF8(p) ?? "";
        }
        finally { mpv_free(p); }
    }
    public double Number(string n) => double.TryParse(Get(n), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
    public void Set(string n, string v)
    {
        int e = mpv_set_property_string(Handle, n, v);
        if (e < 0)
            throw new Exception($"设置 {n} 失败（{e}）");
    }
    public void Set(string n, double v) => Set(n, v.ToString("R", CultureInfo.InvariantCulture));
    public void Command(params string[] args)
    {
        var strings = args.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
        var array = Marshal.AllocHGlobal((strings.Length + 1) * IntPtr.Size);
        try
        {
            for (int i = 0; i < strings.Length; i++)
                Marshal.WriteIntPtr(array, i * IntPtr.Size, strings[i]);
            Marshal.WriteIntPtr(array, strings.Length * IntPtr.Size, 0);
            int e = mpv_command(Handle, array);
            if (e < 0)
                throw new Exception($"播放命令 {args[0]} 失败（{e}）");
        }
        finally { foreach (var p in strings) Marshal.FreeCoTaskMem(p); Marshal.FreeHGlobal(array); }
    }
    public void Poll() => Poll(0);

    // Only off-screen workers wait. Once an event arrives, drain the rest
    // without waiting again. Playback on the UI thread stays non-blocking.
    internal void Poll(double firstWaitSeconds)
    {
        PollDrained = false;
        // Drain generously but within a small time budget: a burst of failing
        // entries must not overflow libmpv's event queue between UI ticks.
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < 1000 && (i < 100 || Stopwatch.GetElapsedTime(started).TotalMilliseconds < 8); i++)
        {
            var e = Marshal.PtrToStructure<Event>(mpv_wait_event(Handle, i == 0 ? firstWaitSeconds : 0));
            if (e.Id == 0)
            {
                PollDrained = true;
                break;
            }
            int error = e.Error;
            if (e.Id == 6) StartedEntryId = e.Data == 0 ? null : Marshal.ReadInt64(e.Data);
            if (e.Id == 7)
            {
                EndReason = e.Data == 0 ? -1 : Marshal.ReadInt32(e.Data);
                EndedEntryId = e.Data == 0 ? null : Marshal.ReadInt64(e.Data, 8);
                if (EndReason == 4) error = Marshal.ReadInt32(e.Data, 4);
            }
            EventReceived?.Invoke(e.Id, error);
        }
    }
    public void Dispose()
    {
        if (Handle != 0)
        {
            mpv_terminate_destroy(Handle);
            GC.KeepAlive(musicProtocol);
            Handle = 0;
        }
    }
}
public sealed partial class Playback : IDisposable
{
    readonly Store store;
    readonly nint engineWindow;
    readonly bool silentOutput;
    readonly string? pcmOutput;
    Mpv? engine;
    Task<Mpv>? engineLoad;
    Task? enginePreparation;
    bool disposed;
    public Mpv Engine => engine ?? throw new InvalidOperationException("播放内核尚未就绪，请稍候或重试。");
    internal bool EngineReady => engine != null;
    readonly Dictionary<string, string> enginePropertyCache = new(StringComparer.Ordinal);
    bool desiredPaused = true;
    internal string ReadEngineProperty(string name)
    {
        if (engine == null) return "";
        if (loading) return enginePropertyCache.TryGetValue(name, out string? cached) ? cached : "";
        string value = engine.Get(name);
        enginePropertyCache[name] = value;
        return value;
    }
    // Preferences remain in the store and are applied when the engine is attached.
    internal void SetEngineOption(string name, string value)
    {
        if (engine == null) return;
        engine.Set(name, value);
        enginePropertyCache[name] = value;
        if (name == "pause") desiredPaused = value == "yes";
    }
    internal void SetEngineOption(string name, double value) => engine?.Set(name, value);
    public Media? Current { get; private set; }
    readonly Session streaming = new();
    internal bool IsStreaming => Current?.StreamTrack != null;
    public Session Session => IsStreaming ? streaming : store.State.Active == "video" ? store.State.Video : store.State.Music;
    internal Media? QueueItem(int index) => IsStreaming
        ? (uint)index < (uint)nativeQueue.Count ? nativeQueue[index].Media : null
        : (uint)index < (uint)Session.Queue.Count ? store.FindById(Session.Queue[index]) : null;

    internal void PlayStreams(IReadOnlyList<OnlineTrack> tracks, int index)
    {
        if (tracks.Count == 0 || tracks.Any(t => !t.CanPlay)) throw new InvalidOperationException("没有可播放的歌曲。");
        var entries = tracks.Select(t => new Media
        {
            StreamTrack = t, Title = t.Title, Artist = t.ArtistLine, Album = t.Album == "" ? t.Provider : t.Album,
            Duration = t.Duration, Path = Path.Combine(store.DirectoryPath, "stream", Guid.NewGuid().ToString("N")),
            FormatNote = t.Credit
        }).ToArray();
        PlayAtPrepared(entries, index, false, entries[index].FormatNote);
    }

    // A stopped stream still owns its in-memory queue. Recovery must never
    // interpret that queue's index as a position in the saved local library.
    void StartQueueRow(int index, bool resume = false)
    {
        if (!IsStreaming) { StartSession(store.State.Active, resume, logicalIndex: index); return; }
        if ((uint)index >= (uint)nativeQueue.Count) return;
        var entries = nativeQueue.Select(entry => entry.Media).ToList();
        StartQueue(entries, index, false, streaming.History.ToList(), null, false, entries[index].FormatNote);
    }

    void ReopenCurrent(double position = 0, bool paused = false)
    {
        if (IsStreaming)
        {
            var entries = nativeQueue.Select(entry => entry.Media).ToList();
            var media = Current!;
            StartQueue(entries, streaming.Index, false, streaming.History.ToList(), position, paused, media.FormatNote);
            // Until sound is back, a further failure must return to this point.
            if (position > 0 && ReferenceEquals(Current, media)) interruptedAt = position;
        }
        else StartSession(Current!.Kind, false, position, paused);
    }
    public bool Paused
    {
        get
        {
            if (engine == null || Current == null) return true;
            if (loading) return desiredPaused;
            return desiredPaused = ReadEngineProperty("pause") == "yes" || ReadEngineProperty("idle-active") == "yes";
        }
    }
    public event Action? Changed;
    public event Action<string>? Failed;
    double previous = -1; DateTime lastTick = DateTime.UtcNow; bool loading; bool navigatingBack; int ticks;
    readonly Dictionary<long, int> nativeOccurrences = [];
    Mpv.CueLoadGuard? cueGuard;
    readonly HashSet<Media> checkpointRecords = [];
    bool checkpointStorageFull;
    readonly List<IDisposable> subtitleLeases = [];
    void ReleaseSubtitleLeases() { foreach (var lease in subtitleLeases) lease.Dispose(); subtitleLeases.Clear(); }
    // A native subtitle/audio-track refresh can enqueue its own demux seek.
    // Keep the latest explicit user seek until that refresh has settled, rather
    // than blocking the UI or allowing the older refresh to overwrite it.
    // A native playlist id distinguishes two occurrences of the same file.
    // The selection can change before START_FILE reaches the next UI tick.
    sealed record SeekIntent(long Entry, double Seconds, long RequestedAt);
    long? requestedEntry;
    internal bool AwaitingOutput => awaitingOutputEntry.HasValue;
    internal bool Buffering { get; private set; }
    internal bool Opening => loading || requestedEntry.HasValue;
    SeekIntent? pendingSeek;
    long playbackGeneration, trackQuietUntil;
    const int TrackSettleMilliseconds = 250, MaximumSeekDeferralMilliseconds = 1000;
    static long TimestampAfter(long now, int milliseconds) => now + (long)(Stopwatch.Frequency * milliseconds / 1000d);
    void CancelPendingSeek() { requestedEntry = null; pendingSeek = null; trackQuietUntil = 0; playbackGeneration++; }
    void TrackChanged() => trackQuietUntil = TimestampAfter(Stopwatch.GetTimestamp(), TrackSettleMilliseconds);
    bool stopAtEnd;
    public bool StopAtEnd
    {
        get => stopAtEnd;
        set
        {
            stopAtEnd = value;
            if (value && engine is { } active)
            {
                // A one-shot end timer must be able to reach EOF even when
                // the user previously enabled a file or A/B loop.
                Safe(() => active.Set("ab-loop-a", "no"));
                Safe(() => active.Set("ab-loop-b", "no"));
            }
            ApplyEndPolicy();
        }
    }
    public void ApplyEndPolicy() => ApplyEndPolicy(Current?.Kind);
    void ApplyEndPolicy(string? kind, QueueSource? source = null)
    {
        if (engine == null) return;
        engine.Set("keep-open", StopAtEnd || streamFailing || kind == "video" && !store.State.AutoNext ? "always" : "no");
        ApplyRepeatPolicy(source ?? currentSource);
    }
    public void ApplyRepeatPolicy() => ApplyRepeatPolicy(currentSource);
    // The native entry whose file-local A/B points form a CUE single-track loop.
    long? segmentLoopEntry;
    void ApplyRepeatPolicy(QueueSource? source)
    {
        if (engine == null) return;
        if (streamFailing)
        {
            engine.Set("loop-file", "no"); engine.Set("loop-playlist", "no");
            return;
        }
        bool repeatOne = !StopAtEnd && store.State.Repeat == "one";
        engine.Set("loop-file", repeatOne ? "inf" : "no");
        engine.Set("loop-playlist", !StopAtEnd && store.State.Repeat == "all" && nativeQueue.Count > 0 && nativeOrder.Count == nativeQueue.Count ? "inf" : "no");
        // mpv's loop-file seeks back to the demuxer start, not to the per-file
        // start= bound, so the second lap of a CUE track would replay the image
        // from 0 s. A/B points take precedence over loop-file, so loop such a
        // segment between its own bounds. They are
        // file-local: mpv drops them as soon as this occurrence stops, so they
        // can never leak onto the next entry. Only the live, presented entry
        // gets them; ApplyReadyOutput calls back here for each new entry.
        bool live = !loading && ReferenceEquals(source, currentSource) && currentEntry.HasValue;
        var segment = repeatOne && live && source is { } s && (s.Start > 0 || s.End.HasValue) ? s : null;
        if (segment != null && manualAbLoopEntry != currentEntry)
        {
            if (segmentLoopEntry == currentEntry) return;
            // mpv ignores an A/B loop unless both points are set; the last
            // track of an image ends at the file's own duration.
            double end = segment.End ?? engine.Number("duration");
            if (!double.IsFinite(end) || end <= segment.Start) return;
            Safe(() =>
            {
                engine.Set("file-local-options/ab-loop-a", segment.Start);
                engine.Set("file-local-options/ab-loop-b", end);
                segmentLoopEntry = currentEntry;
            });
        }
        else if (segment == null) ClearSegmentLoop();
    }
    void ClearSegmentLoop()
    {
        if (segmentLoopEntry is not long entry || engine is not { } active) return;
        segmentLoopEntry = null;
        // Once its occurrence ended mpv has already restored the old values.
        if (entry != currentEntry || !TryNativeEntry(out long live) || live != entry) return;
        Safe(() => active.Set("file-local-options/ab-loop-a", "no"));
        Safe(() => active.Set("file-local-options/ab-loop-b", "no"));
    }
    public void CycleAbLoop()
    {
        if (StopAtEnd) return;
        // A hand-set A/B loop replaces the automatic CUE segment loop; start
        // the user's cycle from a clean state rather than clearing ours.
        ClearSegmentLoop();
        manualAbLoopEntry = currentEntry;
        Engine.Command("ab-loop");
    }
    long? manualAbLoopEntry;
    public DateTime? StopAt; public string Error { get; private set; } = "";
    public Playback(Store s, nint window, bool silent = false) : this(s, window, silent, null) { }
    internal Playback(Store s, nint window, bool silent, string? pcm) : this(s, window, silent, pcm, false) { }

    readonly NativeWarmup? nativeWarmup;
    internal Playback(Store s, nint window, bool silent, string? pcm, bool deferEngine, NativeWarmup? nativeWarmup = null)
    {
        using var measure = UiPerformance.Measure("playback_constructor_body");
        store = s;
        engineWindow = window;
        silentOutput = silent;
        pcmOutput = pcm;
        this.nativeWarmup = nativeWarmup;
        if (!deferEngine) AttachEngine(CreateEngine());
    }
    Mpv CreateEngine()
    {
        using var measure = UiPerformance.Measure("playback_engine_construct_call");
        string? shaderCache = null;
        try { shaderCache = MediaCache.NativeShaderDirectory(Path.Combine(store.DirectoryPath, "cache")); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        // Hold the pinned absolute-path mapping through the first native bind.
        // The runtime retains its own reference once the P/Invoke is resolved.
        nativeWarmup?.WaitBeforeNativeLoad();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed), this);
        Diagnostics.TracePlayback("native load begin");
        nint module = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"));
        Diagnostics.TracePlayback("native load end");
        try
        {
            // Loading an image cannot be safely interrupted. If the window closed
            // during that call, release the image without initializing a stale wid.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed), this);
            return new Mpv(engineWindow, silentOutput, pcmOutput, null, tracePreparation: true, shaderCachePath: shaderCache);
        }
        finally { NativeLibrary.Free(module); }
    }
    // Preparation and publication are owned by the UI thread. Only native
    // construction is delegated, so no worker uses the library or controls.
    internal Task PrepareEngineAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (EngineReady) return Task.CompletedTask;
        if (enginePreparation is { IsCompleted: false }) return enginePreparation;
        Diagnostics.TracePlayback("engine preparation requested");
        return enginePreparation = PrepareEngineCoreAsync();
    }
    async Task PrepareEngineCoreAsync()
    {
        var load = engineLoad = Task.Run(CreateEngine);
        try
        {
            var created = await load;
            ObjectDisposedException.ThrowIf(disposed, this);
            AttachEngine(created);
        }
        finally { engineLoad = null; }
    }
    void AttachEngine(Mpv created)
    {
        engine = created;
        try
        {
            using (UiPerformance.Measure("playback_sub_auto")) created.Set("sub-auto", "no");
            created.EventReceived += OnEvent;
            using (UiPerformance.Measure("playback_apply_settings")) ApplySettings();
            Diagnostics.TracePlayback("engine ready");
        }
        catch
        {
            engine = null;
            created.Dispose();
            throw;
        }
    }
    // The output device this service last applied ("auto" follows Windows).
    // Cached so per-tick UI and device-change handlers need no native read.
    public string OutputDevice { get; private set; } = "auto";
    static string DeviceName(string? name) => string.IsNullOrEmpty(name) ? "auto" : name;
    // Switching output pauses first, through the same path as every other
    // pause, so the preparing-state pause flag stays in sync with the core.
    public void SelectOutputDevice(string name)
    {
        name = DeviceName(name);
        SetEngineOption("pause", "yes");
        Engine.Set("audio-device", name);
        OutputDevice = name;
    }
    public void ApplySettings()
    {
        if (engine == null) return;
        engine.Set("volume", store.State.Volume);
        engine.Set("audio-device", store.State.Device);
        OutputDevice = DeviceName(store.State.Device);
        engine.Set("slang", store.State.SubtitleLanguages);
        engine.Set("alang", store.State.AudioLanguages);
        engine.Set("sub-font-size", store.State.SubtitleSize);
        engine.Set("sub-pos", store.State.SubtitlePosition);
        engine.Set("sub-ass-override", store.State.OverrideAss ? "force" : "no");
        ApplyEndPolicy();
    }
    public void Play(IEnumerable<Media> entries, Media selected, bool resume = false)
    {
        var source = entries.Cast<Media?>().ToList();
        int index = source.IndexOf(selected);
        if (index < 0) { source.Insert(0, selected); index = 0; }
        PlayAt(source, index, resume);
    }
    // A playlist row is an occurrence, not just a media ID. Resolve the selected
    // row before filtering missing records, retaining later duplicate rows.
    public void PlayAt(IReadOnlyList<Media?> entries, int selectedIndex, bool resume = false)
        => PlayAtCore(entries, selectedIndex, resume, null);
    internal void PlayAtPrepared(IReadOnlyList<Media?> entries, int selectedIndex, bool resume, string format)
        => PlayAtCore(entries, selectedIndex, resume, format);
    void PlayAtCore(IReadOnlyList<Media?> entries, int selectedIndex, bool resume, string? format)
    {
        if (selectedIndex < 0 || selectedIndex >= entries.Count) throw new ArgumentOutOfRangeException(nameof(selectedIndex));
        var selected = entries[selectedIndex] ?? throw new FileNotFoundException("此项记录已失联，请重新添加对应文件。");
        var queue = new List<Media>();
        int index = -1;
        for (int i = 0; i < entries.Count; i++)
        {
            // Future entries stay in the queue, including files that may
            // reconnect before their turn. Never probe their drives here.
            var media = i == selectedIndex ? selected : entries[i];
            if (media == null || media.Kind != selected.Kind) continue;
            if (i == selectedIndex) index = queue.Count;
            queue.Add(media);
        }
        if (store.State.Shuffle)
        {
            queue.RemoveAt(index);
            var shuffled = queue.ToArray();
            Random.Shared.Shuffle(shuffled);
            queue = [selected, .. shuffled];
            index = 0;
        }
        StartQueue(queue, index, resume, preparedFormat: format);
    }
    void StartQueue(List<Media> queue, int index, bool resume, List<int>? history = null, double? positionOverride = null, bool paused = false, string? preparedFormat = null)
    {
        var selected = queue[index];
        if (selected.CueTrackMissing)
            throw new FileNotFoundException("CUE 文件中已无此曲目，请检查 CUE 并重新扫描。", selected.Cue);
        if (preparedFormat == null && !selected.Online)
            throw new FileNotFoundException("文件暂时离线。请连接媒体盘或重新定位。", selected.Path);
        selected.FormatNote = preparedFormat ?? WavPackInfo.Describe(selected.Path);
        if (cueGuard == null && queue.Any(m => m.Cue.Length != 0))
            cueGuard = new Mpv.CueLoadGuard(Engine, store);
        CancelPendingSeek();
        CancelSubtitles();
        SavePosition();
        endTimerHeld = false;
        var target = selected.StreamTrack != null ? streaming : selected.Kind == "video" ? store.State.Video : store.State.Music;
        if (selected.StreamTrack != null) streaming.Speed = store.State.Music.Speed;
        var savedSession = (Active: store.State.Active, Queue: target.Queue, Index: target.Index, History: target.History);
        string savedError = Error;
        long activationGeneration = playbackGeneration;
        bool published = false;
        var ids = queue.Select(m => m.Id).ToList();
        Diagnostics.TracePlayback("first play queue prepare begin", selected.Id, activationGeneration);
        Engine.Set("pause", "yes");
        Engine.Command("stop");
        cueGuard?.ClearPaths();
        ResetNativeQueue(queue);
        try
        {
            ApplyEndPolicy(selected.Kind, nativeQueue[index]);
            Engine.Set("vid", selected.Kind == "music" ? "no" : "auto");
            Engine.Set("speed", target.Speed);
            double position = positionOverride ?? (resume ? selected.Position : 0);
            // Invalid or near-EOF resume checkpoints otherwise make the
            // chosen file finish immediately or fail to open.
            bool nearEndResume = resume && !positionOverride.HasValue && selected.Duration > 1 && position >= selected.Duration - .5;
            if (!double.IsFinite(position) || position < 0 || selected.Duration > 0 && position >= selected.Duration || nearEndResume) position = 0;
            // Populate the idle playlist first. Starting the selected file here
            // would make later native queue/property calls wait behind AO/VO init.
            AddNative(index, position, startIfEmpty: false);
            if (queue.Count <= 128)
                for (int i = 0; i < queue.Count; i++) AddNative(i);
            else
                EnsureSuccessors(index);
            ApplyRepeatPolicy(nativeQueue[index]);
            Engine.Set("pause", paused ? "yes" : "no");
            int activationIndex = nativeOrder.BinarySearch(index);
            if (activationIndex < 0) throw new InvalidOperationException("所选队列条目未准备完成。");

            // Publish the real requested occurrence before callbacks, without
            // consulting a core that is about to open its output devices.
            published = true;
            store.State.Active = selected.Kind;
            target.Queue = ids;
            target.Index = index;
            target.History = history ?? [];
            navigatingBack = false;
            Current = selected;
            SetCurrentOccurrence(index);
            requestedEntry = currentEntry;
            loading = true;
            desiredPaused = paused;
            enginePropertyCache.Clear();
            Error = "";
            previous = -1;
            lastTick = DateTime.UtcNow;
            Changed?.Invoke();
            // A callback may clear playback or issue a newer play request.
            // Never activate this now-stale native index over that newer intent.
            if (playbackGeneration != activationGeneration || !ReferenceEquals(Current, selected) || !ReferenceEquals(target.Queue, ids)) return;
            Diagnostics.TracePlayback("first play queue prepared", selected.Id, activationGeneration);
            // This is the final native operation. The initial state callbacks
            // and successor/policy setup have already run while the core is idle.
            Engine.Command("playlist-play-index", activationIndex.ToString(CultureInfo.InvariantCulture));
            Diagnostics.TracePlayback("playlist activation submitted", selected.Id, activationGeneration);
        }
        catch
        {
            // A superseding callback owns its own queue and cleanup now.
            if (playbackGeneration != activationGeneration) throw;
            Safe(() => Engine.Command("stop"));
            cueGuard?.ClearPaths();
            nativeOccurrences.Clear();
            ResetNativeQueue([]);
            if (published)
            {
                store.State.Active = savedSession.Active;
                target.Queue = savedSession.Queue;
                target.Index = savedSession.Index;
                target.History = savedSession.History;
            }
            Current = null;
            loading = false;
            desiredPaused = true;
            enginePropertyCache.Clear();
            Error = savedError;
            Changed?.Invoke();
            throw;
        }
    }
    void RememberNativePlaylist()
    {
        nativeOccurrences.Clear();
        using var playlist = JsonDocument.Parse(Engine.Get("playlist"));
        int index = 0;
        foreach (var entry in playlist.RootElement.EnumerateArray())
        {
            if (entry.TryGetProperty("id", out var id) && id.TryGetInt64(out long value))
                nativeOccurrences[value] = nativeOrder.Count > index ? nativeOrder[index] : index;
            index++;
        }
    }
    // mpv splits loadfile per-file options on commas and '='. Quote every value
    // with the length-prefixed "%n%value" form (n counts UTF-8 bytes), so a
    // value can never terminate itself and append another option.
    internal static string FileOptionValue(string value) =>
        "%" + System.Text.Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture) + "%" + value;
    // Codepages come from user settings and restored backups. Accept only the
    // character set mpv's own codepage names use (cp936, enca:zh:utf8, +big5…).
    internal static string SafeCodepage(string? codepage)
    {
        if (string.IsNullOrEmpty(codepage) || codepage.Length > 64) return "auto";
        foreach (char c in codepage)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '+' or '.')) return "auto";
        return codepage;
    }
    string LoadNative(QueueSource source, double offset = 0, string action = "append", int index = -1)
    {
        string path = source.Path, cue = source.Cue;
        double start = source.Start;
        double? end = source.End;
        if (source.Media.StreamTrack != null) path = Engine.AddStream(source.Media);
        else Mpv.RequireLocalFile(path);
        string options = "sub-codepage=" + FileOptionValue(SafeCodepage(source.Codepage))
            + ",start=" + FileOptionValue((start + offset).ToString("R", CultureInfo.InvariantCulture));
        // Read ahead about a minute, bounded in memory, so a short network
        // drop is not heard. Local files keep the default behaviour.
        if (source.Media.StreamTrack != null) options += ",cache=yes,cache-secs=60,demuxer-max-bytes=48MiB,demuxer-max-back-bytes=16MiB";
        if (end.HasValue) options += ",end=" + FileOptionValue(end.Value.ToString("R", CultureInfo.InvariantCulture));
        if (cue.Length != 0)
        {
            cueGuard ??= new Mpv.CueLoadGuard(Engine, store);
            path = cueGuard.Add(source.Media, path, cue, start, end, source.DeclaredPath);
        }
        try
        {
            Engine.Command("loadfile", path, action, index.ToString(CultureInfo.InvariantCulture), options);
            if (action == "replace") Diagnostics.TracePlayback("loadfile submitted", source.Media.Id, playbackGeneration);
        }
        catch { if (cue.Length != 0) cueGuard!.Remove(path); throw; }
        return path;
    }
    void OnEvent(int id, int error)
    {
        if (id == 24) { ReconcileAfterOverflow(); return; }
        long? eventEntry = id == 7 ? Engine.EndedEntryId : id is 6 or 8 or 21 ? Engine.StartedEntryId : null;
        bool skippedCue = id == 7 && eventEntry.HasValue && cueGuard?.ConsumeSkip(eventEntry.Value) == true;
        if (id is 6 or 7 or 8 or 21 && Current == null) return;
        int index = -1;
        if (queueAccessStopped && id is 6 or 7 or 8 or 21) return;
        if (eventEntry.HasValue && !nativeOccurrences.TryGetValue(eventEntry.Value, out index)) return;
        if (id == 6 && index >= 0)
        {
            // An automatic advance consumed the preceding end event. Its
            // successor may already be idle by the time we see FILE_LOADED.
            stagedEndedIndex = null;
            loading = true;
            requestedEntry ??= eventEntry;
            readyOutputEntry = null;
        }
        if (id == 8 && index >= 0)
        {
            Diagnostics.TracePlayback("file loaded event received", Current?.Id ?? "", playbackGeneration);
            consecutiveOpenFailures = 0;
            FileLoaded(index);
        }
        if (id == 21 && eventEntry == currentEntry && eventEntry.HasValue)
        {
            Diagnostics.TracePlayback("playback restart event received", Current?.Id ?? "", playbackGeneration);
            if (awaitingOutputEntry == eventEntry) readyOutputEntry = eventEntry;
            if (Current != null) Diagnostics.TracePlayback("playback restart", Current.Id, playbackGeneration);
        }
        if (id == 7)
        {
            // libmpv reports a source that broke mid-song as an ordinary end.
            if (IsStreaming && index >= 0 && eventEntry == currentEntry && (Engine.EndReason == 0 || Engine.EndReason == 4 && (!loading || interruptedAt.HasValue))
                && Engine.StreamFailed(nativeQueue[index].Media.Id))
            {
                InterruptStream();
                return;
            }
            // A failed first open can end without FILE_LOADED. Leave preparing
            // mode so the play button and a later retry reflect the idle core.
            if (eventEntry.HasValue && (currentEntry == eventEntry || Engine.StartedEntryId == eventEntry))
            {
                if (awaitingOutputEntry == eventEntry)
                    awaitingOutputEntry = readyOutputEntry = null;
                loading = false;
                if (error < 0 || skippedCue)
                {
                    desiredPaused = true;
                    enginePropertyCache.Clear();
                }
            }
            if (eventEntry == requestedEntry && (error < 0 || skippedCue)) CancelPendingSeek();
            if (Engine.EndReason is 0 or 4 && index >= 0) stagedEndedIndex = index;
            if ((error < 0 || skippedCue) && index >= 0)
            {
                // Consecutive open failures are bounded in every repeat mode:
                // an unplugged drive must not race through a large queue.
                bool repeatAll = store.State.Repeat == "all";
                int failures = ++consecutiveOpenFailures;
                if (failures >= Math.Min(32, nativeQueue.Count) && (repeatAll || nativeQueue.Count > 1))
                {
                    StopFailingQueue();
                    return;
                }
                // Repeat-all reports only the stop; otherwise the first failure
                // of a run is reported and the rest of that run stays quiet.
                if (repeatAll || failures > 1) return;
            }
            if (skippedCue && index == Session.Index && currentEntry == eventEntry)
            {
                Error = "CUE 文件已变更或离线，请重新扫描后播放。";
                Failed?.Invoke(Error);
            }
            if (error < 0 && !skippedCue)
            {
                Error = IsStreaming && (uint)index < (uint)nativeQueue.Count ? Engine.StreamFailure(nativeQueue[index].Media.Id) ?? "在线播放中断，请重试或更换音源。"
                    : "文件播放失败，请检查格式、文件完整性或输出设备。内核代码 " + error;
                Failed?.Invoke(Error);
            }
            if (Engine.EndReason == 0 && !loading && Engine.Get("eof-reached") == "yes" && (StopAtEnd || (!store.State.AutoNext && store.State.Active == "video")))
            {
                Safe(() => Engine.Set("pause", "yes"));
                // Preserve the held EOF until explicit play/seek. Restore the
                // user's repeat preference when that next intent is issued.
                if (StopAtEnd) { stopAtEnd = false; endTimerHeld = true; }
            }
        }
        if (error < 0 && id != 7)
        {
            Error = "播放内核错误：" + error;
            Failed?.Invoke(Error);
        }
    }
    void WatchStream()
    {
        if (!IsStreaming || queueAccessStopped || currentEntry is not long entry || !TryNativeEntry(out long live) || live != entry)
        { Buffering = false; return; }
        Buffering = Engine.Get("paused-for-cache") == "yes";
        if (!streamFailing)
        {
            if (!Engine.StreamFailed(Current!.Id)) return;
            // Hold the end of the buffered audio instead of advancing or looping.
            streamFailing = true;
            ApplyEndPolicy();
        }
        if (Engine.Get("eof-reached") == "yes") InterruptStream();
    }
    void InterruptStream()
    {
        double at = interruptedAt ?? (TryCurrentPosition(out double live) ? live : currentPosition);
        string reason = Engine.StreamFailure(Current!.Id) ?? "在线播放中断";
        StopQueue(reason + "，已停在当前位置。点播放可继续。");
        currentPosition = at;
        interruptedAt = at;
    }
    void StopFailingQueue() => StopQueue(IsStreaming ? "在线队列暂时无法播放，请检查网络后重试。" : "队列中的文件暂时无法播放。请检查媒体位置后重试。");
    void StopQueue(string message)
    {
        queueAccessStopped = true;
        stagedEndedIndex = null;
        loading = false;
        awaitingOutputEntry = readyOutputEntry = null;
        desiredPaused = true;
        enginePropertyCache.Clear();
        CancelPendingSeek();
        Safe(() => Engine.Command("stop"));
        Safe(() => Engine.Set("pause", "yes"));
        Error = message;
        streamFailing = Buffering = false;
        Failed?.Invoke(Error);
        Changed?.Invoke();
    }
    // MPV_EVENT_QUEUE_OVERFLOW: libmpv dropped events, possibly including the
    // END_FILE/PLAYBACK_RESTART that would clear the preparing state. Rebuild
    // the managed view from the live core instead of waiting for them.
    void ReconcileAfterOverflow()
    {
        Diagnostics.TracePlayback("native event queue overflow", Current?.Id ?? "", playbackGeneration);
        if (Current == null || queueAccessStopped) { loading = false; requestedEntry = awaitingOutputEntry = readyOutputEntry = null; return; }
        enginePropertyCache.Clear();
        if (Engine.Get("idle-active") == "yes")
        {
            requestedEntry = awaitingOutputEntry = readyOutputEntry = null;
            loading = false;
            // A lost END_FILE must still let the staged window continue.
            if (Session.Index >= 0 && Session.Index < nativeQueue.Count) stagedEndedIndex = Session.Index;
            return;
        }
        if (!TryNativeEntry(out long live) || !nativeOccurrences.TryGetValue(live, out int logical))
        {
            requestedEntry = awaitingOutputEntry = readyOutputEntry = null;
            loading = false;
            return;
        }
        if (live != currentEntry || live == requestedEntry) FileLoaded(logical);
        // If the core is already presenting this entry, its restart event may
        // have been among the dropped ones. Otherwise it is still to come.
        bool presenting = double.TryParse(Engine.Get("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out double position) && double.IsFinite(position);
        if (!presenting) return;
        if (awaitingOutputEntry == live) { readyOutputEntry = live; ApplyReadyOutput(); }
        else loading = false;
    }
    void FileLoaded(int index)
    {
        if (index >= Session.Queue.Count) return;
        var candidate = QueueItem(index);
        if (candidate == null) return;

        // FILE_LOADED identifies the occurrence even when the event is polled
        // late. WASAPI or the video output can still be initializing here.
        // Update managed history now and defer native reads until restart.
        trackQuietUntil = 0;
        playbackGeneration++;
        if (Session.Index != index && !navigatingBack) Session.History.Add(Session.Index);
        navigatingBack = false;
        if (Current != null) checkpointRecords.Add(Current);
        Session.Index = index;
        Current = candidate;
        SetCurrentOccurrence(index);
        if (streamFailing) { streamFailing = false; ApplyEndPolicy(candidate.Kind, currentSource); }
        if (requestedEntry == currentEntry) requestedEntry = null;
        if (pendingSeek?.Entry != (requestedEntry ?? currentEntry)) pendingSeek = null;
        ReleaseSubtitleLeases();
        Error = "";
        previous = -1;
        lastTick = DateTime.UtcNow;
        if (store.State.RecordHistory) candidate.LastPlayed = lastTick;
        awaitingOutputEntry = currentEntry;
        loading = awaitingOutputEntry.HasValue;
        Diagnostics.TracePlayback("file loaded", candidate.Id, playbackGeneration);
        Changed?.Invoke();
    }

    void ApplyReadyOutput()
    {
        if (readyOutputEntry is not long entry || awaitingOutputEntry != entry || currentEntry != entry || Current is not { } candidate) return;
        awaitingOutputEntry = readyOutputEntry = null;
        interruptedAt = null;
        loading = false;
        enginePropertyCache.Clear();
        if (!TryNativeEntry(out long live) || live != entry) return;
        RetireRelinkedOccurrence(Session.Index);
        RetireResumeOffsetOccurrence(Session.Index);
        Safe(() => RestoreTrack("sid", candidate));
        ScheduleSubtitles();
        Safe(() => RestoreTrack("aid", candidate));
        Safe(() => Engine.Set("sub-delay", candidate.SubDelay));
        Safe(() => Engine.Set("audio-delay", candidate.AudioDelay));
        TrackChanged();
        if (pendingSeek is { } seek && seek.Entry == entry) pendingSeek = seek with { RequestedAt = Stopwatch.GetTimestamp() };
        EnsureSuccessors(Session.Index);
        ApplyRepeatPolicy();
        Changed?.Invoke();
    }
    static void Safe(Action a)
    {
        try
        {
            a();
        }
        catch { }
    }
    long? tracedOutputEntry;
    bool tracedAudioPts, tracedVideoConfigured;
    void TraceFirstOutput()
    {
        if (!Diagnostics.PlaybackTraceEnabled || Current == null || loading ||
            !TryNativeEntry(out long entry) || entry != currentEntry) return;
        if (tracedOutputEntry != entry)
        {
            tracedOutputEntry = entry;
            tracedAudioPts = tracedVideoConfigured = false;
        }
        if (!tracedAudioPts && double.TryParse(Engine.Get("audio-pts"), NumberStyles.Float, CultureInfo.InvariantCulture, out double audioPts) && double.IsFinite(audioPts))
        {
            tracedAudioPts = true;
            Diagnostics.TracePlayback("first audio pts", Current.Id, playbackGeneration);
            Diagnostics.TracePlayback("audio output details", Current.Id, playbackGeneration,
                Engine.Get("current-ao") + "; " + Engine.Get("audio-out-params"));
        }
        // This is a backend readiness marker, not proof of a visible frame.
        // Video surface capture is checked independently during acceptance.
        if (!tracedVideoConfigured && Current.Kind == "video" && Engine.Get("vo-configured") == "yes"
            && double.TryParse(Engine.Get("video-out-params/w"), NumberStyles.Float, CultureInfo.InvariantCulture, out double width) && width > 0
            && double.TryParse(Engine.Get("time-pos/full"), NumberStyles.Float, CultureInfo.InvariantCulture, out double position) && double.IsFinite(position))
        {
            tracedVideoConfigured = true;
            Diagnostics.TracePlayback("video output configured", Current.Id, playbackGeneration);
            Diagnostics.TracePlayback("video output details", Current.Id, playbackGeneration,
                Engine.Get("current-vo") + "; " + Engine.Get("current-gpu-context") + "; " + Engine.Get("hwdec-current")
                + "; shader-cache=" + Engine.Get("gpu-shader-cache-dir"));
        }
    }

    public void Tick()
    {
        if (engine == null) return;
        engine.Poll();
        ApplyReadyOutput();
        if (loading) return;
        TraceFirstOutput();
        WatchStream();
        ContinueStagedQueue();
        CompleteSubtitles();
        PumpNativeQueue();
        DispatchPendingSeek();
        var now = DateTime.UtcNow;
        double elapsed = (now - lastTick).TotalSeconds;
        lastTick = now;
        if (Current != null && TryCurrentPosition(out double pos))
        {
            currentPosition = pos;
            bool sameSource = MatchesCurrentRecord();
            if (sameSource && !Paused && previous >= 0 && pos > previous && Math.Abs(pos - previous - elapsed * Session.Speed) < .3 && elapsed < 2 && Engine.Get("seeking") != "yes")
            {
                Current.WatchedSeconds += pos - previous;
                if (Current.Kind == "video" && !Current.WatchManual && Current.WatchedSeconds >= CurrentDuration * .9 && CurrentDuration > 0)
                    Current.Watch = "已看";
            }
            if (sameSource && pos > 1 && Current.Watch == "未看" && Current.Kind == "video" && !Current.WatchManual)
                Current.Watch = "未看完";
            if (sameSource) { Current.Position = pos; Session.Position = pos; }
            previous = pos;
            if (sameSource && (!double.IsFinite(Current.Duration) || Current.Duration <= 0)
                && TryNativeEntry(out long durationEntry) && durationEntry == currentEntry)
            {
                double duration = (currentSource?.End ?? Engine.Number("duration")) - (currentSource?.Start ?? 0);
                // A native automatic transition can occur between property reads.
                // Only publish metadata learned from this exact occurrence.
                if (double.IsFinite(duration) && duration > 0 && MatchesCurrentRecord()
                    && TryNativeEntry(out long afterDuration) && afterDuration == durationEntry)
                {
                    Current.Duration = duration;
                    try { store.SaveMetadata(Current); }
                    finally { Changed?.Invoke(); }
                }
            }
        }
        if (StopAt.HasValue && DateTime.Now >= StopAt.Value)
        {
            Engine.Set("pause", "yes");
            StopAt = null;
        }
        // keep-open can hold a decoded final frame before mpv emits END_FILE.
        // Clear the one-shot timer against the actual held occurrence too.
        if (StopAtEnd && !loading && TryNativeEntry(out long endEntry) && endEntry == currentEntry && Engine.Get("eof-reached") == "yes")
        {
            Engine.Set("pause", "yes"); stopAtEnd = false; endTimerHeld = true;
        }
        if (++ticks % 50 == 0)
            SaveCheckpoint();
    }
    public void SavePosition()
    {
        if (Current != null && TryCurrentPosition(out double pos))
        {
            currentPosition = pos;
            if (MatchesCurrentRecord()) { Current.Position = pos; Session.Position = pos; }
        }
        SaveCheckpoint();
    }
    void SaveCheckpoint()
    {
        if (Current != null) checkpointRecords.Add(Current);
        try
        {
            store.SavePlaybackBatch(checkpointRecords);
            checkpointRecords.Clear();
            checkpointStorageFull = false;
        }
        catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteErrorCode == 13)
        {
            // Keep the latest checkpoints in memory, including positions
            // from earlier tracks, until a later save finds room again.
            if (checkpointStorageFull) return;
            checkpointStorageFull = true;
            Failed?.Invoke("存储空间不足，播放进度暂未保存。释放空间后将重试。");
        }
    }
    public void Clear()
    {
        CancelPendingSeek();
        engine?.Command("stop");
        Current = null;
        loading = false;
        desiredPaused = true;
        enginePropertyCache.Clear();
        previous = -1;
        Error = ""; StopAt = null; stopAtEnd = false;
        nativeOccurrences.Clear(); cueGuard?.ClearPaths();
        ResetNativeQueue([]); CancelSubtitles(); endTimerHeld = false;
        Changed?.Invoke();
    }
    public void Toggle()
    {
        RestoreAfterEndTimer();
        if (Current == null)
        {
            Resume(store.State.Active);
            return;
        }
        if (queueAccessStopped || !loading && Engine.Get("idle-active") == "yes")
        {
            ReopenCurrent(interruptedAt ?? 0);
            return;
        }
        bool nextPaused = loading ? !desiredPaused : Engine.Get("pause") != "yes";
        SetEngineOption("pause", nextPaused ? "yes" : "no");
    }
    public void Resume(string kind) => StartSession(kind, true);
    public void ResumePrepared(string kind, bool resume, string format, double? positionOverride = null, bool paused = false)
        => StartSession(kind, resume, positionOverride, paused, format);
    public double CurrentStart => currentSource?.Start ?? Current?.Start ?? 0;
    public double Position => currentPosition;
    public double CurrentDuration => currentSource is { } source
        ? source.End.HasValue ? Math.Max(0, source.End.Value - source.Start) : source.Duration > 0 ? source.Duration : Current?.Duration ?? 0
        : Current?.Duration ?? 0;
    void StartSession(string kind, bool resume, double? positionOverride = null, bool paused = false, string? preparedFormat = null, int? logicalIndex = null)
    {
        var session = kind == "video" ? store.State.Video : store.State.Music;
        if (session.Queue.Count == 0)
            return;
        int selectedIndex = Math.Clamp(logicalIndex ?? session.Index, 0, session.Queue.Count - 1);
        var valid = session.Project(store.ResolveIds(session.Queue), item => !item.NetworkHold && item.Kind == kind, selectedIndex);
        if (valid.Items.Count == 0) throw new FileNotFoundException("保存的队列中已没有匹配的媒体，请从资料库重新选择。");
        StartQueue(valid.Items, valid.Index, valid.Selected && resume, valid.History, valid.Selected ? positionOverride : null, paused, preparedFormat);
    }
    // True while a saved queue exists but no native session has been built
    // from it yet (startup before resume, after Clear, or after the breaker).
    bool SessionDormant => Current == null || nativeQueue.Count == 0 || queueAccessStopped;

    public void Next(bool back = false)
    {
        CancelPendingSeek();
        var session = Session;
        bool dormant = SessionDormant;
        int count = dormant ? session.Queue.Count : nativeQueue.Count;
        if (count == 0) return;
        // Drop history entries that no longer address this queue rather than
        // failing on them forever.
        while (session.History.Count > 0 && (session.History[^1] < 0 || session.History[^1] >= count))
            session.History.RemoveAt(session.History.Count - 1);
        if (back && session.History.Count > 0)
        {
            var savedHistory = session.History.ToList();
            int i = session.History[^1];
            session.History.RemoveAt(session.History.Count - 1);
            try
            {
                if (dormant) StartQueueRow(i);
                else
                {
                    navigatingBack = true;
                    SelectQueueIndex(i);
                }
            }
            catch
            {
                // A failed open must not consume the user's history.
                navigatingBack = false;
                session.History = savedHistory;
                throw;
            }
            return;
        }
        int next = session.Index + (back ? -1 : 1);
        if (next < 0 || next >= count)
        {
            if (store.State.Repeat == "all") next = back ? count - 1 : 0;
            // Previous at the first item restarts it; Next at the end of a
            // non-repeating queue is intentionally a quiet no-op.
            else
            {
                if (back && !dormant) Seek(0);
                return;
            }
        }
        if (!dormant)
        {
            SelectQueueIndex(next);
            return;
        }
        var previousHistory = session.History.ToList();
        if (!back && session.Index >= 0 && session.Index < count) session.History.Add(session.Index);
        try { StartQueueRow(next); }
        catch { session.History = previousHistory; throw; }
    }
    public void AddSubtitle(string path, bool select = true, bool remember = true)
    {
        if (Current == null) return;
        string prepared = Subtitles.Prepare(path, Current.SubCodepage, Path.Combine(store.DirectoryPath, "cache"), out var lease);
        try { Engine.Command("sub-add", prepared, select ? "select" : "auto", Path.GetFileName(path), Subtitles.Language(Current.Path, path)); subtitleLeases.Add(lease); if (select) TrackChanged(); }
        catch { lease.Dispose(); throw; }
        if (select && remember) RememberSubtitle(Current, path);
    }
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (Current == null) return;
        RestoreAfterEndTimer();
        seconds = Math.Max(0, seconds);
        long now = Stopwatch.GetTimestamp();
        if ((requestedEntry ?? (loading ? currentEntry : null)) is long next)
        {
            pendingSeek = new(next, seconds, now);
            return;
        }
        // At natural EOF mpv may already have unloaded the file. Recreate the
        // saved occurrence at the requested position before attempting a seek;
        // retain the established queue, its history and the user's pause flag.
        if (streamFailing || Engine.Get("idle-active") == "yes")
        {
            ReopenCurrent(seconds, Engine.Get("pause") == "yes");
            return;
        }
        if (currentEntry is not long active) return;
        if (pendingSeek != null || now < trackQuietUntil || !TryNativeEntry(out long live) || live != active)
        {
            pendingSeek = new(active, seconds, now);
            return;
        }
        SendSeek(Current, seconds);
    }
    void DispatchPendingSeek()
    {
        if (pendingSeek is not { } intent || Opening) return;
        if (Current == null || intent.Entry != currentEntry || !TryNativeEntry(out long live) || live != intent.Entry)
        { pendingSeek = null; return; }
        long now = Stopwatch.GetTimestamp();
        bool expired = now >= TimestampAfter(intent.RequestedAt, MaximumSeekDeferralMilliseconds);
        if (!expired && (now < trackQuietUntil || Engine.Get("seeking") == "yes")) return;
        // Clear before issuing the command: failure is reported once, not retried
        // forever by the timer. A later user seek can always make a fresh request.
        pendingSeek = null;
        trackQuietUntil = 0;
        SendSeek(Current, intent.Seconds);
    }
    void SendSeek(Media media, double seconds)
    {
        double start = ReferenceEquals(Current, media) ? currentSource?.Start ?? media.Start : media.Start;
        Engine.Command("seek", (start + seconds).ToString("R", CultureInfo.InvariantCulture), "absolute+exact");
    }
    public void Append(Media m, bool next)
    {
        var session = m.Kind == "video" ? store.State.Video : store.State.Music;
        int insertion = next ? Math.Clamp(session.Index + 1, 0, session.Queue.Count) : session.Queue.Count;
        if (!IsStreaming && Current != null && Current.Kind == m.Kind)
        {
            ShiftNativeIndices(insertion, 1);
            nativeQueue.Insert(insertion, QueueSource.From(m));
            try
            {
                if (nativeOrder.Count == nativeQueue.Count - 1 || insertion <= session.Index + 8) AddNative(insertion);
            }
            catch
            {
                nativeQueue.RemoveAt(insertion); ShiftNativeIndices(insertion + 1, -1);
                throw;
            }
            if (fillCursor >= insertion) fillCursor++;
        }
        session.Queue.Insert(insertion, m.Id);
        // History stores occurrences, so inserting before an old occurrence
        // shifts its index even when the inserted media is a duplicate.
        for (int i = 0; i < session.History.Count; i++)
            if (session.History[i] >= insertion) session.History[i]++;
        store.SaveState();
        Changed?.Invoke();
    }
    public void Dispose()
    {
        nativeWarmup?.Dispose();
        if (disposed) return;
        Volatile.Write(ref disposed, true);
        // The UI continuation may never run once the message loop exits.
        // Transfer cleanup of any unpublished handle to the worker scheduler.
        if (engineLoad is { } pending)
            _ = pending.ContinueWith(static load =>
            {
                if (load.IsCompletedSuccessfully) Safe(load.Result.Dispose);
                else _ = load.Exception;
            }, TaskScheduler.Default);
        try
        {
            CancelPendingSeek();
            CancelSubtitles();
            SavePosition();
            cueGuard?.Dispose();
        }
        finally
        {
            engine?.Dispose();
            engine = null;
            ReleaseSubtitleLeases();
        }
    }
}



