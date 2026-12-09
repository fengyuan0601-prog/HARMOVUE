// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Net.Http;
using System.Text.Json;

namespace LocalMedia;

// Optional, off by default. When enabled, at most once a day HARMOVUE sends one
// HTTPS GET to the GitHub releases API and reads only the latest tag name and
// release page address. The request carries no identifiers, cookies or library
// data, only the generic User-Agent "HARMOVUE/<version>". Redirects are not
// followed, the timeout is 8 seconds and the response is capped at 256 KiB.
static class UpdateCheck
{
    internal const string Endpoint = "https://api.github.com/repos/fengyuan0601-prog/HARMOVUE/releases/latest";
    internal const string ReleasePagePrefix = "https://github.com/fengyuan0601-prog/HARMOVUE/releases/";
    internal const string ReleasesPage = "https://github.com/fengyuan0601-prog/HARMOVUE/releases";
    const int MaxBytes = 256 * 1024;
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    internal sealed record Release(Version Version, string Tag, string Page);

    internal static bool Due(bool enabled, DateTime? lastUtc, DateTime nowUtc) =>
        enabled && (lastUtc is not { } last || nowUtc - last >= Interval || last > nowUtc + TimeSpan.FromHours(1));

    internal static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 40) return null;
        string text = tag.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) return null; // Pre-releases are not offered.
        return Version.TryParse(text, out var version) && version.Major >= 0 ? Normalize(version) : null;
    }
    static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    // Reads tag_name / html_url from a release document. The page must be on
    // the project's own GitHub releases path, otherwise the generic list is used.
    internal static Release? Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        string? tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        var version = ParseTag(tag);
        if (version == null) return null;
        string? page = root.TryGetProperty("html_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        if (page == null || !page.StartsWith(ReleasePagePrefix, StringComparison.Ordinal) || page.Length > 200 || page.Any(char.IsWhiteSpace)) page = ReleasesPage;
        return new Release(version, tag!.Trim(), page);
    }

    internal static bool IsNewer(Version latest, Version current) => latest > Normalize(current);

    internal static async Task<Release?> FetchAsync(string productVersion, CancellationToken cancel)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = MaxBytes };
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.UserAgent.ParseAdd("HARMOVUE/" + productVersion);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentLength is > MaxBytes) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var buffer = new byte[MaxBytes + 1]; int total = 0, read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancel).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxBytes) return null;
        }
        return Parse(System.Text.Encoding.UTF8.GetString(buffer, 0, total));
    }
}

public sealed partial class MainWindow
{
    bool updateChecking;

    // Called after startup and when the setting is turned on.
    async void CheckForUpdate(bool force = false)
    {
        if (updateChecking || shuttingDown || IsDisposed) return;
        if (!force && !UpdateCheck.Due(store.State.CheckUpdates, store.State.LastUpdateCheck, DateTime.UtcNow)) return;
        if (!store.State.CheckUpdates) return;
        updateChecking = true;
        try
        {
            store.State.LastUpdateCheck = DateTime.UtcNow;
            Try(store.SaveState);
            var current = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(coverLifetime.Token);
            cancel.CancelAfter(TimeSpan.FromSeconds(10));
            var release = await Task.Run(() => UpdateCheck.FetchAsync(ProductVersionLabel, cancel.Token), cancel.Token);
            if (shuttingDown || IsDisposed) return;
            if (release != null && UpdateCheck.IsNewer(release.Version, current))
                ShowNotice(UpdateNotice, $"HARMOVUE {release.Version.ToString(3)} 已发布，当前为 {ProductVersionLabel}。", NoticeLevel.Info, "查看新版本",
                    () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(release.Page) { UseShellExecute = true }), 30);
            else if (force) status.Text = release == null ? "暂时无法获取最新版本信息。" : "已是最新版本。";
        }
        catch (Exception error)
        {
            // Offline or blocked: stay quiet unless the user asked just now.
            if (error is not (OperationCanceledException or HttpRequestException)) Try(() => Diagnostics.Log(store.DirectoryPath, error));
            if (force && !shuttingDown && !IsDisposed) status.Text = "暂时无法检查新版本，请检查网络连接。";
        }
        finally { updateChecking = false; }
    }
}
