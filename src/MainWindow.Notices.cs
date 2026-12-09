// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// Warnings that need attention (storage full, playback paused by a device or
// power change, scan or playback failures) are shown in one banner under the
// page header. A warning stays until its cause is resolved or the user closes
// it; information notices close by themselves. The 8 pt status line remains
// for transient progress only.
enum NoticeLevel { Info, Warning }

public sealed partial class MainWindow
{
    sealed record Notice(string Key, string Text, NoticeLevel Level, string? ActionText, Action? Action, DateTime Expires);
    readonly List<Notice> notices = [];
    GlassCanvas? noticeHost;
    SurfacePanel? noticePlate;
    Label? noticeText;
    UiButton? noticeAction, noticeClose;
    Notice? shownNotice;
    DateTime nextNoticeCheck;

    internal const string StorageNotice = "storage", DeviceNotice = "device", ScanNotice = "scan", PlaybackNotice = "playback", QueueNotice = "queue", UpdateNotice = "update", OpenNotice = "open";

    void BuildNoticeBanner()
    {
        noticeHost = new GlassCanvas { Dock = DockStyle.Top, Height = 56, Visible = false, Padding = new Padding(32, 0, 32, 8) };
        noticePlate = new SurfacePanel { Dock = DockStyle.Fill, Radius = 14, ShowBorder = true };
        noticeText = new GlassLabel { AutoEllipsis = true, ForeColor = UiTheme.Ink, Font = OwnedFont(9.5f), TextAlign = ContentAlignment.MiddleLeft };
        noticeAction = new UiButton { Style = UiButtonStyle.Secondary, Font = OwnedFont(9), Visible = false };
        noticeAction.Click += (_, _) => { if (shownNotice?.Action is { } action) { var notice = shownNotice; Try(action); DismissNotice(notice.Key); } };
        noticeClose = new UiButton { Text = "关闭提示", AccessibleName = "关闭提示", IconOnly = true, Glyph = "", Style = UiButtonStyle.Quiet };
        noticeClose.Click += (_, _) => { if (shownNotice != null) DismissNotice(shownNotice.Key); };
        tips.SetToolTip(noticeClose, "关闭提示");
        noticePlate.Paint += (_, e) =>
        {
            if (shownNotice == null) return;
            float s = noticePlate.DeviceDpi / 96f;
            UiTheme.Glyph(e.Graphics, shownNotice.Level == NoticeLevel.Warning ? "" : "",
                new Rectangle((int)(12 * s), 0, (int)(28 * s), noticePlate.Height), shownNotice.Level == NoticeLevel.Warning ? UiTheme.Warning : UiTheme.Muted, 12);
        };
        noticePlate.Resize += (_, _) => LayoutNotice();
        noticePlate.Controls.AddRange([noticeText, noticeAction, noticeClose]);
        noticeHost.Controls.Add(noticePlate);
        main.Controls.Add(noticeHost);
        // Dock order: status (bottom), toolbar (top), this banner, then content.
        main.Controls.SetChildIndex(noticeHost, main.Controls.GetChildIndex(content) + 1);
    }

    void LayoutNotice()
    {
        if (noticePlate == null || noticeText == null || noticeAction == null || noticeClose == null) return;
        float s = noticePlate.DeviceDpi / 96f; int P(float v) => (int)(v * s);
        int w = noticePlate.ClientSize.Width, h = noticePlate.ClientSize.Height;
        noticeClose.SetBounds(w - P(40), (h - P(32)) / 2, P(32), P(32));
        int right = noticeClose.Left - P(8);
        if (noticeAction.Visible)
        {
            int actionWidth = Math.Max(P(72), TextRenderer.MeasureText(noticeAction.Text, noticeAction.Font).Width + P(32));
            noticeAction.SetBounds(right - actionWidth, (h - P(32)) / 2, actionWidth, P(32));
            right = noticeAction.Left - P(12);
        }
        noticeText.SetBounds(P(44), 0, Math.Max(P(40), right - P(44)), h);
    }

    // Show or replace the notice with this key. Warnings persist; information
    // notices expire after a few seconds.
    internal void ShowNotice(string key, string text, NoticeLevel level = NoticeLevel.Warning, string? actionText = null, Action? action = null, int seconds = 6)
    {
        if (IsDisposed || shuttingDown) return;
        notices.RemoveAll(n => n.Key == key);
        notices.Add(new Notice(key, text, level, actionText, action, level == NoticeLevel.Warning ? DateTime.MaxValue : DateTime.Now.AddSeconds(seconds)));
        UiAccessibilityNotify(text);
        UpdateNoticeBanner();
    }
    internal void DismissNotice(string key)
    {
        if (notices.RemoveAll(n => n.Key == key) > 0) UpdateNoticeBanner();
    }
    bool HasNotice(string key) => notices.Any(n => n.Key == key);

    void UpdateNoticeBanner()
    {
        if (noticeHost == null || noticeText == null || noticeAction == null || noticePlate == null) return;
        notices.RemoveAll(n => n.Expires < DateTime.Now);
        // The newest warning wins over information; otherwise the newest notice.
        var next = notices.LastOrDefault(n => n.Level == NoticeLevel.Warning) ?? notices.LastOrDefault();
        if (next == shownNotice && noticeHost.Visible == (next != null)) return;
        shownNotice = next;
        if (next == null) { noticeHost.Visible = false; return; }
        noticeText.Text = next.Text;
        tips.SetToolTip(noticeText, next.Text);
        noticeAction.Visible = next.ActionText != null;
        noticeAction.Text = next.ActionText ?? ""; noticeAction.AccessibleName = next.ActionText ?? "";
        noticeHost.Height = (int)(56 * (dpiReady ? dpiFactor : 1));
        noticeHost.Padding = ScaledPadding(32, 0, 32, 8);
        noticeHost.Visible = true;
        LayoutNotice();
        noticePlate.Invalidate(true);
    }
    Padding ScaledPadding(int l, int t, int r, int b) { float s = dpiReady ? dpiFactor : 1; return new Padding((int)(l * s), (int)(t * s), (int)(r * s), (int)(b * s)); }

    void UiAccessibilityNotify(string text)
    {
        try { if (noticeText is { IsHandleCreated: true }) noticeText.AccessibilityObject.RaiseAutomationNotification(System.Windows.Forms.Automation.AutomationNotificationKind.Other, System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent, text); }
        catch (Exception) { }
    }

    // Called from Tick: expire information notices and resolve warnings
    // whose cause has gone away.
    void CheckNotices()
    {
        if (notices.Count == 0 || DateTime.Now < nextNoticeCheck) return;
        nextNoticeCheck = DateTime.Now.AddSeconds(2);
        if (HasNotice(StorageNotice) && !player.CheckpointStorageFull && DataDriveHasRoom()) DismissNotice(StorageNotice);
        if (HasNotice(DeviceNotice) && player.Current != null && !player.Paused) DismissNotice(DeviceNotice);
        UpdateNoticeBanner();
    }
    bool DataDriveHasRoom()
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(store.DirectoryPath));
            return root == null || new DriveInfo(root).AvailableFreeSpace > 64L * 1024 * 1024;
        }
        catch (Exception) { return true; }
    }

    // A playback service failure: storage gets its own persistent warning;
    // other failures stay until the next item starts or the user closes it.
    DateTime playbackNoticeAt;
    void ReportPlaybackFailure(string message)
    {
        playbackNoticeAt = DateTime.Now;
        if (message.Contains("存储空间不足")) ShowNotice(StorageNotice, message);
        else ShowNotice(PlaybackNotice, message);
    }

    void ReportPlaybackError(Exception error)
    {
        if (error is not (FileNotFoundException or IOException) || !ContainsChinese(error.Message)) try { Diagnostics.Log(store.DirectoryPath, error); } catch { }
        ReportPlaybackFailure(UserMessage(error));
    }

    // SystemIntegration pauses playback after an output-device or power change
    // and used to write that into the window title permanently. Show it as a
    // warning instead, and keep the title as the product name.
    internal void NotifyPausedBySystem(string reason = "设备或电源状态改变，播放已暂停")
    {
        if (player.Current == null) return;
        ShowNotice(DeviceNotice, reason + "。点击播放可继续。", NoticeLevel.Warning, "继续播放", TogglePlayback);
    }
    // MERGE NOTE (track a, rel/1.1.2-a): SystemIntegration gains
    // `event Action<string> StatusMessage` and `LastStatusMessage`. After merge,
    // uncomment the two lines below; subscribing also disables the old
    // window-title fallback that OnTextChanged intercepts.
    void HookIntegration(SystemIntegration hooked)
    {
        // hooked.StatusMessage += message => { if (!IsDisposed) BeginInvoke(() => NotifyPausedBySystem(message.Replace("HARMOVUE · ", ""))); };
        // if (hooked.LastStatusMessage is { } last) NotifyPausedBySystem(last);
        _ = hooked;
    }
    protected override void OnTextChanged(EventArgs e)
    {
        const string marker = "HARMOVUE · 设备或电源状态改变";
        if (Text.StartsWith(marker, StringComparison.Ordinal))
        {
            Text = "HARMOVUE";
            if (IsHandleCreated) BeginInvoke(() => NotifyPausedBySystem());
            return;
        }
        base.OnTextChanged(e);
    }

    // Error text for people. Our own exceptions carry Chinese messages; system
    // exceptions are mapped by type and their details go only to the log.
    internal static string UserMessage(Exception error)
    {
        if (error is AggregateException { InnerExceptions.Count: 1 } aggregate) error = aggregate.InnerExceptions[0];
        if (error is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 } || IsDiskFull(error))
            return "存储空间不足，操作未保存。释放空间后请重试。";
        if (ContainsChinese(error.Message)) return error.Message;
        return error switch
        {
            UnauthorizedAccessException => "没有访问权限。请检查文件或文件夹的权限后重试。",
            DirectoryNotFoundException => "文件夹不存在或暂时离线。",
            FileNotFoundException => "文件不存在或暂时离线。",
            PathTooLongException => "路径过长，无法打开。",
            TimeoutException or OperationCanceledException => "操作超时，请稍后重试。",
            InvalidDataException or System.Text.Json.JsonException or FormatException => "文件内容无效或已损坏。",
            Microsoft.Data.Sqlite.SqliteException => "媒体库数据库暂时无法读写，请稍后重试。",
            System.Net.Http.HttpRequestException => "网络连接失败，请稍后重试。",
            IOException => "文件读写失败，请检查磁盘或网络连接后重试。",
            _ => "操作未完成。详细信息已记录到日志。",
        };
    }
    static bool IsDiskFull(Exception error) => error is IOException io && (io.HResult & 0xFFFF) is 0x70 or 0x27;
    static bool ContainsChinese(string text) => text.Any(c => c >= '一' && c <= '鿿');
    void ReportError(Exception error, string? prefix = null)
    {
        if (shuttingDown || IsDisposed) return;
        try { if (lastError != error.ToString()) { lastError = error.ToString(); Diagnostics.Log(store.DirectoryPath, error); } } catch { }
        string message = (prefix ?? "") + UserMessage(error);
        if (message.Contains("存储空间不足")) ShowNotice(StorageNotice, message);
        else { status.Text = message; messageUntil = DateTime.Now.AddSeconds(8); }
    }
}
