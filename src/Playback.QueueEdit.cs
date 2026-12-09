// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;

namespace LocalMedia;

// Editing the active queue from the queue page: remove, move up/down and
// clear. The managed session (ids, index, history) and the staged native
// occurrences stay one mirror: every logical index that changes is relabelled,
// and a staged occurrence whose relative order would change is removed from
// libmpv so the queue pump re-adds it in order. The playing occurrence is
// never removed or reloaded, so editing does not interrupt playback.
public sealed partial class Playback
{
    internal bool CheckpointStorageFull => checkpointStorageFull;

    // The native mirror exists only for the session that is loaded.
    bool QueueIsLive(Session session) => Current != null && engine != null && ReferenceEquals(session, Session)
        && Current.Kind == store.State.Active && nativeQueue.Count == session.Queue.Count;

    void EnsureQueueEditable()
    {
        if (loading) throw new InvalidOperationException("正在打开文件，请稍后再调整播放队列。");
    }

    static int? Relabel(int? value, Func<int, int?> map) => value is int index ? map(index) : null;

    void RelabelLogical(Func<int, int?> map)
    {
        // Callers removed every staged occurrence whose label maps to null.
        for (int i = 0; i < nativeOrder.Count; i++) nativeOrder[i] = map(nativeOrder[i]) ?? nativeOrder[i];
        foreach (long id in nativeOccurrences.Keys.ToArray()) nativeOccurrences[id] = map(nativeOccurrences[id]) ?? nativeOccurrences[id];
        logicalEntries.Clear();
        foreach (var pair in nativeOccurrences) logicalEntries[pair.Value] = pair.Key;
        stagedEndedIndex = Relabel(stagedEndedIndex, map);
        relinkedCurrentIndex = Relabel(relinkedCurrentIndex, map);
        resumeOffsetIndex = Relabel(resumeOffsetIndex, map);
    }

    void RemoveStaged(int logical)
    {
        if (!logicalEntries.ContainsKey(logical)) return;
        int position = nativeOrder.BinarySearch(logical);
        if (position >= 0) RemoveNativeAt(position);
    }

    void RestageAfterEdit(Session session)
    {
        fillCursor = Math.Min(fillCursor, nativeQueue.Count);
        try { EnsureSuccessors(session.Index); PumpNativeQueue(); ApplyRepeatPolicy(); }
        catch (Exception error) when (error is InvalidOperationException or IOException) { Error = "播放队列已更新，后续条目将在播放到时载入。"; }
    }

    // Removes one occurrence. The playing occurrence cannot be removed.
    public void RemoveQueueAt(int logical)
    {
        var session = Session;
        if (logical < 0 || logical >= session.Queue.Count) return;
        bool live = QueueIsLive(session);
        if (live)
        {
            EnsureQueueEditable();
            if (logical == session.Index) throw new InvalidOperationException("正在播放的条目不能移除。");
            RemoveStaged(logical);
            nativeQueue.RemoveAt(logical);
            RelabelLogical(i => i == logical ? null : i > logical ? i - 1 : i);
            if (fillCursor > logical) fillCursor--;
        }
        session.Queue.RemoveAt(logical);
        if (session.Index > logical) session.Index--;
        else if (!live && session.Index == logical) { session.Position = 0; session.Index = Math.Clamp(session.Index, 0, Math.Max(0, session.Queue.Count - 1)); }
        session.History = session.History.Where(i => i != logical).Select(i => i > logical ? i - 1 : i).ToList();
        if (live) RestageAfterEdit(session);
        store.SaveState();
        Changed?.Invoke();
    }

    // Swaps an occurrence with its neighbour (delta -1 up, +1 down).
    public bool MoveQueueItem(int logical, int delta)
    {
        var session = Session;
        int other = logical + Math.Sign(delta);
        if (delta == 0 || logical < 0 || logical >= session.Queue.Count || other < 0 || other >= session.Queue.Count) return false;
        bool live = QueueIsLive(session);
        if (live)
        {
            EnsureQueueEditable();
            // At most the playing occurrence stays staged; its neighbour is
            // re-added by the pump, which keeps native order ascending.
            if (logical != session.Index) RemoveStaged(logical);
            if (other != session.Index) RemoveStaged(other);
            (nativeQueue[logical], nativeQueue[other]) = (nativeQueue[other], nativeQueue[logical]);
            RelabelLogical(i => i == logical ? other : i == other ? logical : i);
            fillCursor = Math.Min(fillCursor, Math.Min(logical, other));
        }
        (session.Queue[logical], session.Queue[other]) = (session.Queue[other], session.Queue[logical]);
        if (session.Index == logical) session.Index = other;
        else if (session.Index == other) session.Index = logical;
        session.History = session.History.Select(i => i == logical ? other : i == other ? logical : i).ToList();
        if (live) RestageAfterEdit(session);
        store.SaveState();
        Changed?.Invoke();
        return true;
    }

    // Clears the queue. While something plays, only that occurrence remains.
    public void ClearQueue()
    {
        var session = Session;
        if (session.Queue.Count == 0) return;
        if (QueueIsLive(session))
        {
            EnsureQueueEditable();
            int keep = session.Index;
            for (int position = nativeOrder.Count - 1; position >= 0; position--)
                if (nativeOrder[position] != keep) RemoveNativeAt(position);
            var source = nativeQueue[keep];
            nativeQueue.Clear(); nativeQueue.Add(source);
            RelabelLogical(i => i == keep ? 0 : null);
            stagedEndedIndex = null;
            fillCursor = 1;
            session.Queue = [session.Queue[keep]];
            session.Index = 0;
            session.History = [];
            try { ApplyRepeatPolicy(); } catch (InvalidOperationException) { }
        }
        else
        {
            session.Queue = [];
            session.Index = 0;
            session.Position = 0;
            session.History = [];
        }
        store.SaveState();
        Changed?.Invoke();
    }

    internal string NativeQueueDescription() => string.Join(",", nativeOrder.Select(i => i.ToString(CultureInfo.InvariantCulture)));
}
