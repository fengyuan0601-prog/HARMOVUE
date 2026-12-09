// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// Small adapters over the Store/Media data-safety APIs used by the main window.
public sealed partial class MainWindow
{
    // Restored records on network shares are held offline without probing.
    static bool HeldOffline(Media media) => media.NetworkHold;

    int RestoreHeldNetworkLocations => store.LastRestoreHeldNetworkLocations;

    (int Count, string? File) QuarantinedRecords => (store.QuarantinedRecords, store.QuarantineFile);

    // Shown once after startup when damaged records were set aside.
    void ShowQuarantineNotice()
    {
        var (count, file) = QuarantinedRecords;
        if (count <= 0) return;
        ShowNotice("quarantine", $"有 {count} 条损坏的媒体记录已被隔离，其余资料正常。", NoticeLevel.Warning,
            file == null ? null : "查看隔离文件", file == null ? null : () => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\""));
    }
}
