// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Globalization;

namespace LocalMedia;

public sealed partial class Playback
{
    // Scanner-owned Media fields can change in place. A native occurrence must
    // keep the exact source and segment bounds that were sent to loadfile.
    sealed record QueueSource(Media Media, string Path, string Cue, string DeclaredPath, double Start, double? End, string Codepage, double Duration)
    {
        public static QueueSource From(Media media) => new(media, media.Path, media.Cue, media.CueDeclaredPath.Length == 0 ? media.Path : media.CueDeclaredPath, media.Start, media.End, media.SubCodepage, media.Duration);
    }
    readonly List<QueueSource> nativeQueue = [];
    readonly List<int> nativeOrder = [];
    readonly Dictionary<int, long> logicalEntries = [];
    readonly Dictionary<long, string> nativeAliases = [];
    QueueSource? currentSource;
    long? currentEntry;
    double currentPosition;
    int fillCursor;
    bool endTimerHeld;
    int? stagedEndedIndex;
    int consecutiveOpenFailures;
    bool queueAccessStopped;
    // A stream whose source failed for good still plays out its buffer. The
    // position is kept so that play continues there instead of from the start.
    bool streamFailing;
    double? interruptedAt;
    int? relinkedCurrentIndex;
    // A resume/seek offset is a per-file "start" option that mpv reapplies
    // every time the entry is loaded again (loop, previous, re-selection).
    // Remember the one occurrence that carries it and replace it once the
    // core has moved on, so later plays start at the track's own start.
    int? resumeOffsetIndex;
    long? awaitingOutputEntry, readyOutputEntry;

    void ResetNativeQueue(IEnumerable<Media> queue)
    {
        engine?.ResetStreams();
        nativeQueue.Clear(); nativeQueue.AddRange(queue.Select(QueueSource.From));
        nativeOrder.Clear(); logicalEntries.Clear(); nativeOccurrences.Clear();
        nativeAliases.Clear(); stagedEndedIndex = null; relinkedCurrentIndex = null; resumeOffsetIndex = null;
        currentSource = null; currentEntry = null; currentPosition = 0; fillCursor = 0;
        consecutiveOpenFailures = 0; queueAccessStopped = false;
        streamFailing = false; interruptedAt = null; Buffering = false;
        requestedEntry = awaitingOutputEntry = readyOutputEntry = null;
        segmentLoopEntry = manualAbLoopEntry = null;
    }

    void AddNative(int logical, double offset = 0, bool startIfEmpty = true)
    {
        if (logicalEntries.ContainsKey(logical)) return;
        int insertion = nativeOrder.BinarySearch(logical);
        if (insertion < 0) insertion = ~insertion;
        string action = nativeOrder.Count == 0 ? (startIfEmpty ? "replace" : "append")
            : insertion == nativeOrder.Count ? "append" : "insert-at";
        string alias = LoadNative(nativeQueue[logical], offset, action, action == "insert-at" ? insertion : -1);
        if (!long.TryParse(Engine.Get($"playlist/{insertion}/id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
            throw new InvalidOperationException("播放内核未返回队列条目标识。");
        nativeOrder.Insert(insertion, logical);
        nativeOccurrences[id] = logical;
        logicalEntries[logical] = id;
        if (nativeQueue[logical].Cue.Length != 0) nativeAliases[id] = alias;
        if (offset != 0) resumeOffsetIndex = logical;
    }

    // Called once the core reports a different occurrence ready. The offset
    // occurrence is no longer playing, so it can be removed safely; the queue
    // pump (or a later explicit selection) re-adds it without an offset.
    void RetireResumeOffsetOccurrence(int playingLogical)
    {
        if (resumeOffsetIndex is not int offsetLogical || offsetLogical == playingLogical) return;
        resumeOffsetIndex = null;
        if (!logicalEntries.TryGetValue(offsetLogical, out long offsetId)) return;
        if (TryNativeEntry(out long liveId) && liveId == offsetId) return;
        int position = nativeOrder.BinarySearch(offsetLogical);
        if (position < 0) return;
        RemoveNativeAt(position);
        if (nativeOrder.Count < nativeQueue.Count) PumpNativeQueue();
    }

    void RetireRelinkedOccurrence(int logical)
    {
        if (relinkedCurrentIndex is int stale && stale != logical && logicalEntries.TryGetValue(stale, out long staleId)
            && (!TryNativeEntry(out long liveId) || staleId != liveId))
        {
            int oldIndex = nativeOrder.BinarySearch(stale);
            if (oldIndex >= 0) RemoveNativeAt(oldIndex);
            relinkedCurrentIndex = null;
        }
    }

    void SetCurrentOccurrence(int logical)
    {
        var nextSource = logical >= 0 && logical < nativeQueue.Count ? nativeQueue[logical] : null;
        if (!ReferenceEquals(currentSource, nextSource)) currentPosition = 0;
        currentSource = nextSource;
        currentEntry = logicalEntries.TryGetValue(logical, out long id) ? id : null;
    }

    void EnsureSuccessors(int logical)
    {
        // Keep multiple real successors ready, including when a user jumps to
        // an entry whose surrounding queue has not yet been staged.
        for (int i = logical + 1; i < Math.Min(nativeQueue.Count, logical + 9); i++) AddNative(i);
        if (store.State.Repeat == "all" && logical + 9 >= nativeQueue.Count)
            for (int i = 0; i < Math.Min(nativeQueue.Count, 8); i++) AddNative(i);
    }

    void PumpNativeQueue()
    {
        if (queueAccessStopped || loading || nativeQueue.Count == 0 || fillCursor >= nativeQueue.Count) return;
        long started = Stopwatch.GetTimestamp();
        do { AddNative(fillCursor++); }
        while (fillCursor < nativeQueue.Count && Stopwatch.GetElapsedTime(started).TotalMilliseconds < 3);
        if (nativeOrder.Count == nativeQueue.Count) ApplyRepeatPolicy();
    }

    public void SelectQueueIndex(int logical) => SelectQueueIndex(logical, userInitiated: true);

    void SelectQueueIndex(int logical, bool userInitiated)
    {
        if (userInitiated && SessionDormant)
        {
            // The queue page shows the saved queue before any native session
            // exists. A row selection starts that session at the chosen row.
            if (logical < 0 || logical >= Session.Queue.Count) return;
            StartQueueRow(logical, logical == Session.Index && Current == null);
            return;
        }
        if (logical < 0 || logical >= nativeQueue.Count)
        {
            if (userInitiated) return; // A stale row from a queue that just changed.
            throw new ArgumentOutOfRangeException(nameof(logical));
        }
        if (userInitiated) consecutiveOpenFailures = 0;
        CancelPendingSeek();
        RestoreAfterEndTimer();
        bool paused = Engine.Get("pause") == "yes";
        Engine.Set("pause", "yes");
        try
        {
            AddNative(logical); EnsureSuccessors(logical);
            PruneAfterForwardBlock(logical);
            ApplyRepeatPolicy(nativeQueue[logical]);
            long target = logicalEntries[logical];
            // After FILE_LOADED only the output is pending, so no second load
            // event will arrive to clear a new request for the same row.
            bool playing = (!loading || awaitingOutputEntry == target) && currentEntry == target && TryNativeEntry(out long live) && live == target;
            Engine.Set("playlist-pos", nativeOrder.BinarySearch(logical));
            // Reassigning the active playlist position is a native no-op.
            requestedEntry = playing ? null : target;
        }
        finally { Engine.Set("pause", paused ? "yes" : "no"); }
    }

    void PruneAfterForwardBlock(int logical)
    {
        int end = nativeOrder.BinarySearch(logical);
        while (end + 1 < nativeOrder.Count && nativeOrder[end + 1] == nativeOrder[end] + 1) end++;
        // Only the contiguous forward block may follow this selection. A far
        // block retained from an old jump would otherwise skip an unstaged gap
        // before the UI timer gets a chance to observe END_FILE.
        for (int i = nativeOrder.Count - 1; i > end; i--) RemoveNativeAt(i);
    }

    void RemoveNativeAt(int index)
    {
        int removed = nativeOrder[index]; long id = logicalEntries[removed];
        Engine.Command("playlist-remove", index.ToString(CultureInfo.InvariantCulture));
        nativeOrder.RemoveAt(index); logicalEntries.Remove(removed); nativeOccurrences.Remove(id);
        if (nativeAliases.Remove(id, out string? alias)) cueGuard?.Remove(alias);
        fillCursor = Math.Min(fillCursor, removed);
    }

    internal void ApplyVideoRelinks(IReadOnlyList<VideoRelink> changes)
    {
        if (engine == null || nativeQueue.Count == 0 || changes.Count == 0) return;
        var replacements = new Dictionary<string, QueueSource>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            var replacement = QueueSource.From(change.Media);
            replacements[change.Media.Id] = replacement;
            if (change.RemovedId != null) replacements[change.RemovedId] = replacement;
        }
        TryNativeEntry(out long playing);
        for (int logical = nativeQueue.Count - 1; logical >= 0; logical--)
        {
            var existing = nativeQueue[logical];
            if (!replacements.TryGetValue(existing.Media.Id, out var replacement)) continue;
            nativeQueue[logical] = replacement;
            if (!logicalEntries.TryGetValue(logical, out long id)) continue;
            if (id == playing || id == currentEntry)
            {
                if (id == currentEntry)
                {
                    currentSource = replacement;
                    Current = replacement.Media;
                }
                if (existing.Path != replacement.Path) relinkedCurrentIndex = logical;
                continue;
            }
            if (existing.Path != replacement.Path) RemoveNativeAt(nativeOrder.BinarySearch(logical));
        }
        Changed?.Invoke();
    }

    void ContinueStagedQueue()
    {
        if (queueAccessStopped || !Engine.PollDrained || !stagedEndedIndex.HasValue) return;
        if (Engine.Get("idle-active") != "yes") { stagedEndedIndex = null; return; }
        // A short successor can start and finish between Poll and the idle
        // query. Drain those events before inferring a gap in the playlist.
        int ended = stagedEndedIndex.Value;
        Engine.Poll();
        if (!Engine.PollDrained || loading || stagedEndedIndex != ended) return;
        stagedEndedIndex = null;
        if (Current == null || StopAtEnd || endTimerHeld || Current.Kind == "video" && !store.State.AutoNext) return;
        int next = ended + 1;
        if (next >= nativeQueue.Count)
        {
            if (store.State.Repeat != "all" || nativeQueue.Count == 0) return;
            next = 0;
        }
        // This is a native window exhaustion, not user activation. The saved
        // managed queue and its last actually-played history stay authoritative.
        SelectQueueIndex(next, userInitiated: false);
    }

    bool TryNativeEntry(out long id)
    {
        id = 0;
        string position = Engine.Get("playlist-playing-pos");
        return int.TryParse(position, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0
            && long.TryParse(Engine.Get($"playlist/{index}/id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
    }

    bool TryCurrentPosition(out double position)
    {
        position = 0;
        if (Current == null || loading || currentSource == null || !currentEntry.HasValue
            || !TryNativeEntry(out long before) || before != currentEntry.Value) return false;
        string value = Engine.Get("time-pos");
        if (!TryNativeEntry(out long after) || before != after
            || !double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out double absolute) || !double.IsFinite(absolute)) return false;
        position = Math.Max(0, absolute - currentSource.Start);
        return true;
    }

    bool MatchesCurrentRecord() => Current is { } media && currentSource is { } source
        && media.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase)
        && media.Cue.Equals(source.Cue, StringComparison.OrdinalIgnoreCase)
        && media.Start == source.Start && media.End == source.End;

    void RestoreAfterEndTimer()
    {
        if (!endTimerHeld) return;
        endTimerHeld = false;
        ApplyEndPolicy();
    }

    void ShiftNativeIndices(int from, int delta)
    {
        for (int i = 0; i < nativeOrder.Count; i++) if (nativeOrder[i] >= from) nativeOrder[i] += delta;
        foreach (long id in nativeOccurrences.Keys.ToArray()) if (nativeOccurrences[id] >= from) nativeOccurrences[id] += delta;
        logicalEntries.Clear();
        foreach (var pair in nativeOccurrences) logicalEntries[pair.Value] = pair.Key;
    }
}
