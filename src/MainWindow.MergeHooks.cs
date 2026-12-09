// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// MERGE HOOKS (track c2 ↔ track b, rel/1.1.2-b). Each member below is the
// pre-merge fallback so this branch builds on its own; the line after
// "MERGE:" is the body to use once track b's Store/Media APIs are merged.
public sealed partial class MainWindow
{
    // Restored records on network shares are held offline without probing.
    static bool HeldOffline(Media media) => false; // MERGE: => media.NetworkHold;

    int RestoreHeldNetworkLocations => 0; // MERGE: => store.LastRestoreHeldNetworkLocations;

    (int Count, string? File) QuarantinedRecords => (0, null); // MERGE: => (store.QuarantinedRecords, store.QuarantineFile);

    // Shown once after startup when damaged records were set aside.
    void ShowQuarantineNotice()
    {
        var (count, file) = QuarantinedRecords;
        if (count <= 0) return;
        ShowNotice("quarantine", $"有 {count} 条损坏的媒体记录已被隔离，其余资料正常。", NoticeLevel.Warning,
            file == null ? null : "查看隔离文件", file == null ? null : () => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\""));
    }
}
