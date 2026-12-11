// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using Windows.Media;
using Windows.Media.Devices;
using Windows.Devices.Enumeration;
using Microsoft.Win32;
using Windows.Storage;
using Windows.Storage.Streams;
using System.Runtime.InteropServices;
using System.Diagnostics;
namespace LocalMedia;

public sealed class SystemIntegration : IDisposable
{
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint state);
    readonly SystemMediaTransportControls controls; readonly MainWindow window; readonly Playback player; readonly DeviceWatcher watcher; readonly string data; string current = ""; bool displayRequired;
    MediaPlaybackStatus? lastStatus;
    long lastTimelineAt;
    double lastPosition, lastDuration, lastSpeed = 1;
    bool hasTimeline;
    readonly object coverGate = new();
    CoverRequest? pendingCover;
    bool coverWorkerActive;
    long coverGeneration;
    IDisposable? displayedCoverLease;
    sealed record CoverRequest(string Id, string Path, string Folder, string Kind, long Generation, string? ExplicitPath);
    public string DefaultOutputName { get; private set; } = "系统默认设备";
    volatile string defaultOutputId = "";
    volatile bool disposed;
    public SystemIntegration(MainWindow window, Playback player, string data)
    {
        this.window = window;
        this.player = player;
        this.data = data;
        controls = SystemMediaTransportControlsInterop.GetForWindow(window.Handle);
        controls.IsEnabled = true;
        controls.IsPlayEnabled = true;
        controls.IsPauseEnabled = true;
        controls.IsNextEnabled = true;
        controls.IsPreviousEnabled = true;
        controls.IsStopEnabled = true;
        controls.ButtonPressed += Pressed;
        MediaDevice.DefaultAudioRenderDeviceChanged += DeviceChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        watcher = DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector());
        watcher.Removed += Removed;
        watcher.Updated += Updated;
        watcher.Start();
        RefreshDefaultOutput();
    }
    async void RefreshDefaultOutput()
    {
        try
        {
            string id = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            defaultOutputId = id;
            if (string.IsNullOrEmpty(id)) { DefaultOutputName = "未找到默认输出设备"; return; }
            var device = await DeviceInformation.CreateFromIdAsync(id);
            if (!disposed) DefaultOutputName = string.IsNullOrWhiteSpace(device.Name) ? "系统默认设备" : device.Name;
        }
        catch { if (!disposed) DefaultOutputName = "系统默认设备（名称不可用）"; }
    }
    internal static bool IsRemovedOutput(string selection, string defaultId, string removedId) =>
        IsRemovedOutput(selection, defaultId, "", removedId);
    // With "auto", the endpoint in use is the current default, or the default
    // that Windows has just replaced: the default-changed notification often
    // arrives before the removal of the unplugged endpoint.
    internal static bool IsRemovedOutput(string selection, string defaultId, string retiredDefaultId, string removedId)
    {
        if (string.IsNullOrEmpty(removedId)) return false;
        if (selection is "" or "auto")
            return !string.IsNullOrEmpty(defaultId) && removedId.Equals(defaultId, StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(retiredDefaultId) && removedId.Equals(retiredDefaultId, StringComparison.OrdinalIgnoreCase);
        // mpv uses wasapi/<endpoint>; WinRT prefixes the same endpoint with
        // a device-interface path. Compare the endpoint itself, not names.
        string endpoint = selection.StartsWith("wasapi/", StringComparison.OrdinalIgnoreCase) ? selection[7..] : selection;
        return endpoint.Length > 0 && (removedId.Equals(endpoint, StringComparison.OrdinalIgnoreCase) || removedId.Contains(endpoint, StringComparison.OrdinalIgnoreCase));
    }
    // Raised on the UI thread with a short notice for the status bar after a
    // device or power change paused playback. The last notice is kept too.
    public event Action<string>? StatusMessage;
    public string? LastStatusMessage { get; private set; }
    volatile string retiredDefaultId = "";
    long retiredDefaultAt;
    string RecentRetiredDefault() =>
        Stopwatch.GetElapsedTime(Interlocked.Read(ref retiredDefaultAt)) < TimeSpan.FromSeconds(10) ? retiredDefaultId : "";
    void Removed(DeviceWatcher sender, DeviceInformationUpdate update) => OutputGone(update.Id);
    void Updated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        // Some drivers disable an unplugged endpoint instead of removing it.
        if (update.Properties.TryGetValue("System.Devices.InterfaceEnabled", out object? enabled) && enabled is false)
            OutputGone(update.Id);
    }
    void OutputGone(string removed)
    {
        string previousDefault = defaultOutputId, retired = RecentRetiredDefault();
        PauseForDevice("输出设备已断开，已暂停播放。", () => IsRemovedOutput(player.OutputDevice, previousDefault, retired, removed));
    }
    void DeviceChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role != AudioDeviceRole.Default) return;
        // "Auto" output simply follows the new default (e.g. headphones that
        // were plugged in); only the disappearance of the endpoint in use pauses.
        string old = defaultOutputId;
        if (!string.IsNullOrEmpty(old) && !old.Equals(args.Id, StringComparison.OrdinalIgnoreCase))
        {
            retiredDefaultId = old;
            Interlocked.Exchange(ref retiredDefaultAt, Stopwatch.GetTimestamp());
        }
        RefreshDefaultOutput();
    }
    void PowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Suspend)
            PauseForDevice("系统进入睡眠，已暂停播放。");
        else if (args.Mode == PowerModes.Resume)
            PauseForDevice("系统已唤醒，已暂停播放。");
    }
    // Pauses only when something is actually playing and the condition holds;
    // nothing is announced for a change that did not affect playback.
    void PauseForDevice(string message, Func<bool>? condition = null)
    {
        if (window.IsDisposed) return;
        try
        {
            window.BeginInvoke(() =>
            {
                try
                {
                    if (disposed || player.Current == null || player.Paused) return;
                    if (condition != null && !condition()) return;
                    window.RequestMediaCommand("pause");
                    Announce(message);
                }
                catch { }
            });
        }
        catch (InvalidOperationException) { }
    }
    System.Windows.Forms.Timer? noticeTimer;
    string? titleBeforeNotice;
    void Announce(string message)
    {
        LastStatusMessage = message;
        if (StatusMessage is { } handler) { handler(message); return; }
        // No status-bar subscriber yet: show the notice in the title briefly
        // and restore the real title, never leaving it rewritten.
        string notice = "HARMOVUE · " + message;
        if (window.Text != notice) titleBeforeNotice = window.Text;
        window.Text = notice;
        noticeTimer ??= new System.Windows.Forms.Timer { Interval = 8000 };
        noticeTimer.Tick -= RestoreTitle; noticeTimer.Tick += RestoreTitle;
        noticeTimer.Stop(); noticeTimer.Start();
    }
    void RestoreTitle(object? sender, EventArgs e)
    {
        noticeTimer?.Stop();
        if (titleBeforeNotice != null && !window.IsDisposed && window.Text.StartsWith("HARMOVUE · ", StringComparison.Ordinal)
            && window.Text == "HARMOVUE · " + LastStatusMessage)
            window.Text = titleBeforeNotice;
        titleBeforeNotice = null;
    }
    void Pressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        if (window.IsDisposed)
            return;
        try { window.BeginInvoke(() => window.RequestMediaCommand(args.Button switch { SystemMediaTransportControlsButton.Play => "play", SystemMediaTransportControlsButton.Pause or SystemMediaTransportControlsButton.Stop => "pause", SystemMediaTransportControlsButton.Next => "next", SystemMediaTransportControlsButton.Previous => "previous", _ => "" })); } catch (InvalidOperationException) { }
    }
    public void Update()
    {
        if (disposed) return;
        using var measurement = UiPerformance.Measure("system_integration_update");
        var m = player.Current;
        bool paused = m == null || player.Paused;
        var status = m == null ? MediaPlaybackStatus.Closed : paused ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing;
        bool statusChanged = lastStatus != status;
        var previousStatus = lastStatus;
        if (statusChanged)
        {
            using var statusMeasurement = UiPerformance.Measure("smtc_status_write");
            controls.PlaybackStatus = status;
            lastStatus = status;
        }
        bool trackChanged = current != (m?.Id ?? "");
        if (trackChanged)
        {
            current = m?.Id ?? "";
            lock (coverGate) { coverGeneration++; pendingCover = null; }
            var d = controls.DisplayUpdater;
            d.ClearAll();
            displayedCoverLease?.Dispose(); displayedCoverLease = null;
            if (m != null)
            {
                d.Type = m.Kind == "music" ? MediaPlaybackType.Music : MediaPlaybackType.Video;
                if (m.Kind == "music")
                {
                    d.MusicProperties.Title = m.Title;
                    d.MusicProperties.Artist = m.Artist;
                    d.MusicProperties.AlbumTitle = m.Album;
                }
                else
                    d.VideoProperties.Title = m.Title;
            }
            d.Update();
            if (m != null) QueueCover(m);
        }
        if (m != null)
        {
            long now = Stopwatch.GetTimestamp();
            double elapsed = hasTimeline ? Stopwatch.GetElapsedTime(lastTimelineAt, now).TotalSeconds : 0;
            double position = double.IsFinite(m.Position) ? Math.Max(0, m.Position) : 0;
            double duration = Math.Max(position, double.IsFinite(m.Duration) ? Math.Max(0, m.Duration) : 0);
            double speed = player.Session.Speed;
            if (!double.IsFinite(speed) || speed <= 0) speed = 1;
            double expected = lastPosition + (previousStatus == MediaPlaybackStatus.Playing ? elapsed * lastSpeed : 0);
            bool seeked = hasTimeline && (paused ? Math.Abs(position - lastPosition) > .01 : Math.Abs(position - expected) > 1.25);
            bool changed = trackChanged || statusChanged || !hasTimeline || Math.Abs(duration - lastDuration) > .1 || speed != lastSpeed || seeked;
            // Stable playback is published at most once a second; a paused
            // timeline stays still. Transitions and significant seeks bypass
            // the interval so the system view reflects the user's action.
            if (changed || !paused && elapsed >= 1)
            {
                using var timelineMeasurement = UiPerformance.Measure("smtc_timeline_write", changed ? "transition" : "interval");
                var end = TimeSpan.FromSeconds(duration);
                controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties { StartTime = TimeSpan.Zero, EndTime = end, MinSeekTime = TimeSpan.Zero, MaxSeekTime = end, Position = TimeSpan.FromSeconds(position) });
                lastTimelineAt = now; lastPosition = position; lastDuration = duration; lastSpeed = speed; hasTimeline = true;
            }
        }
        else hasTimeline = false;
        bool required = m?.Kind == "video" && !paused;
        if (required != displayRequired)
        {
            SetThreadExecutionState(required ? 0x80000003 : 0x80000000);
            displayRequired = required;
        }
    }
    public void Cover(Media m, string path)
    {
        if (!disposed && current == m.Id) QueueCover(m, path);
    }
    void QueueCover(Media media, string? explicitPath = null)
    {
        lock (coverGate)
        {
            if (disposed) return;
            // One active reader and one replaceable latest request: rapid Next
            // commands cannot create an unbounded set of file/TagLib workers.
            pendingCover = new CoverRequest(media.Id, media.Path, media.Folder, media.Kind, ++coverGeneration,
                explicitPath ?? (string.IsNullOrEmpty(media.CoverPath) ? null : media.CoverPath));
            if (coverWorkerActive) return;
            coverWorkerActive = true;
            _ = Task.Run(ReadCoverRequests);
        }
    }
    bool CoverIsCurrent(CoverRequest request)
    {
        lock (coverGate) return !disposed && request.Generation == coverGeneration;
    }
    async Task ReadCoverRequests()
    {
        while (true)
        {
            CoverRequest request;
            lock (coverGate)
            {
                if (disposed || pendingCover == null) { coverWorkerActive = false; return; }
                request = pendingCover; pendingCover = null;
            }
            IDisposable? lease = null;
            try
            {
                using var measurement = UiPerformance.Measure("smtc_cover_background", request.Kind);
                string? cover = FindCover(request);
                if (cover == null || !CoverIsCurrent(request)) continue;
                lease = MediaCache.Acquire(Path.Combine(data, "cache"), cover);
                var file = await StorageFile.GetFileFromPathAsync(cover);
                if (!CoverIsCurrent(request) || window.IsDisposed || !window.IsHandleCreated) continue;
                var thumbnail = RandomAccessStreamReference.CreateFromFile(file);
                var completionLease = lease;
                window.BeginInvoke((Action)(() =>
                {
                    // Recheck on the UI thread; queued completion may outlive
                    // this track, a clear operation, or the integration itself.
                    bool accepted = false;
                    try
                    {
                        if (!CoverIsCurrent(request) || window.IsDisposed || current != request.Id) return;
                        using var publish = UiPerformance.Measure("smtc_cover_publish");
                        controls.DisplayUpdater.Thumbnail = thumbnail;
                        controls.DisplayUpdater.Update();
                        displayedCoverLease?.Dispose();
                        displayedCoverLease = completionLease;
                        accepted = true;
                    }
                    catch { }
                    finally { if (!accepted) completionLease.Dispose(); }
                }));
                lease = null; // The UI completion now owns this cache lease.
            }
            catch { /* Optional cover failure must not interrupt playback. */ }
            finally { lease?.Dispose(); }
        }
    }
    string? FindCover(CoverRequest request)
    {
        if (!CoverIsCurrent(request)) return null;
        if (request.ExplicitPath != null) return File.Exists(request.ExplicitPath) ? request.ExplicitPath : null;
        string cacheDirectory = Path.Combine(data, "cache");
        var candidates = new List<string>();
        // Video frames are cached by record ID (see Enrichment.Thumbnail).
        if (request.Kind == "video" && Enrichment.SafeCacheId(request.Id)) candidates.Add(Path.Combine(cacheDirectory, request.Id + ".jpg"));
        candidates.AddRange([Path.ChangeExtension(request.Path, ".jpg"), Path.Combine(request.Folder, "cover.jpg"), Path.Combine(request.Folder, "folder.jpg")]);
        foreach (string path in candidates)
        {
            if (!CoverIsCurrent(request)) return null;
            if (File.Exists(path)) return path;
        }
        if (request.Kind != "music" || !CoverIsCurrent(request)) return null;
        // Embedded art is cached per file version, so edited tags are picked
        // up, and as a small thumbnail rather than the raw tag image.
        var info = new FileInfo(request.Path);
        if (!info.Exists) return null;
        string version = Path.GetFullPath(request.Path).ToUpperInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(version)))[..32];
        string cache = Path.Combine(cacheDirectory, "smtc-" + key + ".jpg");
        if (File.Exists(cache)) return cache;
        using var tags = TagLib.File.Create(request.Path);
        if (tags.Tag.Pictures is not { Length: > 0 } pictures || !CoverIsCurrent(request)) return null;
        byte[] bytes = pictures[0].Data.Data;
        if (bytes.Length == 0 || bytes.Length > 16 * 1024 * 1024 || !CoverIsCurrent(request)) return null;
        byte[]? thumbnail = SystemThumbnail(bytes, 512);
        if (thumbnail == null || !CoverIsCurrent(request) || !MediaCache.TryWrite(cacheDirectory, cache, thumbnail)) return null;
        return CoverIsCurrent(request) ? cache : null;
    }
    internal static byte[]? SystemThumbnail(byte[] bytes, int maximum)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var source = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
            if (source.Width < 1 || source.Height < 1 || (long)source.Width * source.Height > 80_000_000) return null;
            double scale = Math.Min(1, maximum / (double)Math.Max(source.Width, source.Height));
            int width = Math.Max(1, (int)Math.Round(source.Width * scale)), height = Math.Max(1, (int)Math.Round(source.Height * scale));
            using var target = new Bitmap(width, height);
            using (var graphics = Graphics.FromImage(target))
            {
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                graphics.DrawImage(source, 0, 0, width, height);
            }
            var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
            using var parameters = new System.Drawing.Imaging.EncoderParameters(1);
            parameters.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
            using var output = new MemoryStream();
            target.Save(output, codec, parameters);
            return output.ToArray();
        }
        catch (Exception e) when (e is ArgumentException or ExternalException or OutOfMemoryException or InvalidOperationException) { return null; }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lock (coverGate) { coverGeneration++; pendingCover = null; }
        watcher.Removed -= Removed;
        watcher.Updated -= Updated;
        noticeTimer?.Dispose(); noticeTimer = null;
        watcher.Stop();
        MediaDevice.DefaultAudioRenderDeviceChanged -= DeviceChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        controls.ButtonPressed -= Pressed;
        controls.IsEnabled = false;
        displayedCoverLease?.Dispose(); displayedCoverLease = null;
        SetThreadExecutionState(0x80000000);
    }
}


