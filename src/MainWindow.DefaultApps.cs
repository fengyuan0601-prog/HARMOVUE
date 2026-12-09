// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors
using System.Diagnostics;

namespace LocalMedia;

public sealed partial class MainWindow
{
    // Windows only lets the user pick default apps. Open the Default apps page
    // filtered to HARMOVUE's registered capabilities (installer: RegisteredApplications
    // "HARMOVUE"); fall back to the general page on older builds or portable copies.
    void OpenDefaultAppsSettings()
    {
        foreach (string uri in new[] { "ms-settings:defaultapps?registeredAppUser=HARMOVUE", "ms-settings:defaultapps" })
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                status.Text = "已打开 Windows 默认应用设置：在 HARMOVUE 下为音乐和视频文件类型选择 HARMOVUE。";
                return;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        status.Text = "无法打开 Windows 设置。可在 设置 → 应用 → 默认应用 中选择 HARMOVUE。";
    }
}
