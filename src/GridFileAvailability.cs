// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;

namespace LocalMedia;

// Paint/format callbacks must never wait on a disconnected disk or share.
// This is presentation-only: Playback still checks the actual file on open.
sealed class GridFileAvailability : IDisposable
{
    const int Capacity = 512, QueueCapacity = 128;
    static readonly FileProbePool diskReaders = new();
    readonly Control host;
    readonly Action<int> invalidateRow;
    readonly object gate = new();
    readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    readonly int[] pending = new int[2];
    readonly HashSet<int> dirty = [];
    readonly CancellationTokenSource lifetime = new();
    readonly Func<string, bool> probe;
    readonly Func<int, bool> visibleRow;
    bool posted, disposed;
    long sequence;
    sealed class Entry
    {
        public bool? Online;
        public long Checked, Used;
        public bool Pending;
        public readonly HashSet<int> Rows = [];
    }
    public GridFileAvailability(DataGridView grid, Func<string, bool>? probe = null, Func<int, bool>? visibleRow = null)
    {
        host = grid;
        invalidateRow = grid.InvalidateRow;
        this.visibleRow = visibleRow ?? (row => IsGridRowVisible(grid, row));
        this.probe = probe ?? File.Exists;
        host.Disposed += (_, _) => Dispose();
    }
    static bool IsGridRowVisible(DataGridView grid, int row)
    {
        if (grid.IsDisposed || !grid.IsHandleCreated || !grid.Visible || row < 0 || row >= grid.RowCount) return false;
        int first = grid.FirstDisplayedScrollingRowIndex;
        return first >= 0 && row >= first && row < first + grid.DisplayedRowCount(true);
    }
    public bool? Get(Media media, int row)
    {
        // Both formatting and virtual values must obey restore restrictions.
        if (media.NetworkHold || media.CueTrackMissing || !media.InLibrary) return false;
        bool? source = Get(media.Path, row);
        return media.Cue.Length == 0 ? source : source & Get(media.Cue, row);
    }

    bool? Get(string path, int row)
    {
        lock (gate)
        {
            if (disposed) return null;
            // Screen readers can request the whole virtual table. Only visible
            // rows may consume a probe slot or evict something from the cache.
            if (!visibleRow(row)) return entries.GetValueOrDefault(path)?.Online;
            if (!entries.TryGetValue(path, out var entry))
            {
                if (entries.Count >= Capacity)
                {
                    var oldest = entries.Where(p => !p.Value.Pending).MinBy(p => p.Value.Used);
                    if (oldest.Value == null) return null;
                    entries.Remove(oldest.Key);
                }
                entries[path] = entry = new();
            }
            entry.Used = ++sequence;
            if (entry.Pending) { if (entry.Rows.Count < QueueCapacity) entry.Rows.Add(row); }
            else if (entry.Checked == 0 || Stopwatch.GetElapsedTime(entry.Checked).TotalSeconds >= 5)
            {
                int lane = SafeValues.IsNetworkPath(path) ? 1 : 0;
                if (pending[lane] < QueueCapacity)
                {
                    entry.Pending = true;
                    entry.Rows.Add(row);
                    pending[lane]++;
                    _ = Read(path, entry, lane);
                }
            }
            return entry.Online;
        }
    }

    async Task Read(string path, Entry entry, int lane)
    {
        bool online;
        try
        {
            online = await diskReaders.RunAsync(path, () =>
            {
                using var measurement = UiPerformance.Measure("grid_file_probe");
                return probe(path);
            }, lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { online = false; }
        lock (gate)
        {
            if (disposed) return;
            pending[lane]--;
            entry.Pending = false;
            entry.Checked = Stopwatch.GetTimestamp();
            if (online != entry.Online) dirty.UnionWith(entry.Rows);
            entry.Rows.Clear();
            entry.Online = online;
            if (posted || dirty.Count == 0 || !host.IsHandleCreated) return;
            try { posted = true; host.BeginInvoke(RefreshRows); }
            catch (InvalidOperationException) { posted = false; }
        }
    }

    void RefreshRows()
    {
        int[] rows;
        lock (gate) { rows = dirty.ToArray(); dirty.Clear(); posted = false; }
        foreach (int row in rows) if (!disposed && visibleRow(row)) invalidateRow(row);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; entries.Clear(); dirty.Clear();
        }
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
