// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class Store
{
    // Records whose file (or CUE sheet) Windows confirms is gone from a
    // readable folder, plus CUE tracks no longer present in their sheet.
    // An offline drive or share is never "confirmed", so its records stay.
    internal List<Media> FindStaleRecords(CancellationToken cancel)
    {
        (Media Media, string Path, string Cue, bool TrackMissing)[] all;
        // Records held after a restore (network locations) are not probed.
        lock (gate) all = items.Where(m => !m.NetworkHold).Select(m => (m, m.Path, m.Cue, m.CueTrackMissing)).ToArray();
        var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var stale = new List<Media>();
        foreach (var entry in all)
        {
            cancel.ThrowIfCancellationRequested();
            if (entry.TrackMissing || CheckVideoFile(entry.Path, folders) == true
                || entry.Cue.Length != 0 && CheckVideoFile(entry.Cue, folders) == true)
                stale.Add(entry.Media);
        }
        return stale;
    }

    // Removes the records and every reference to them in one transaction.
    // Only player records are removed; media files are never touched.
    internal int RemoveRecords(IEnumerable<Media> targets)
    {
        lock (gate)
        {
            EnsureIndexes();
            var ids = targets.Where(ContainsRecord).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            if (ids.Count == 0) return 0;
            var lists = State.Lists.Select(list => (list, Items: list.Items.ToList())).ToArray();
            var sessions = new[] { State.Music, State.Video }.Select(s => (s, s.Queue, s.Index, s.Position, s.History)).ToArray();
            State.PruneReferences((id, _) => !ids.Contains(id));
            try { SaveCore([], removedIds: ids); }
            catch
            {
                foreach (var (list, saved) in lists) list.Items = saved;
                foreach (var (session, queue, index, position, history) in sessions)
                { session.Queue = queue; session.Index = index; session.Position = position; session.History = history; }
                throw;
            }
            items.RemoveAll(m => ids.Contains(m.Id));
            RebuildIndexes();
            return ids.Count;
        }
    }
}
