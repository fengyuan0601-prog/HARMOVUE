// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    CancellationTokenSource? videoFileCheck;
    bool recheckVideoFiles;
    long nextVideoFileCheck;

    async void RequestVideoFileCheck(bool force = false)
    {
        if (shuttingDown || restoringLibrary || IsDisposed) return;
        if (!force && Environment.TickCount64 < nextVideoFileCheck) return;
        if (videoFileCheck != null)
        {
            recheckVideoFiles |= force;
            return;
        }

        using var request = new CancellationTokenSource();
        videoFileCheck = request;
        try
        {
            bool changed = await Task.Run(() => store.RefreshVideoFiles(request.Token), request.Token);
            if (changed && !request.IsCancellationRequested && !shuttingDown && !restoringLibrary && !IsDisposed
                && page is "首页" or "视频库" or "收藏")
                Render();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!shuttingDown && !IsDisposed) Diagnostics.Log(store.DirectoryPath, error);
        }
        finally
        {
            videoFileCheck = null;
            nextVideoFileCheck = Environment.TickCount64 + 15_000;
            if (recheckVideoFiles)
            {
                recheckVideoFiles = false;
                RequestVideoFileCheck(force: true);
            }
        }
    }

    void CancelVideoFileCheck()
    {
        recheckVideoFiles = false;
        videoFileCheck?.Cancel();
    }
}
