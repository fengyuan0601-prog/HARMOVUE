// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// Queue page editing against the real libmpv service: remove, move and clear
// keep the managed session and the native playlist in step and never
// interrupt the playing file. Runs after --test-playback-transitions.
static class QueueEditTest
{
    public static void Run(string data, string sample)
    {
        string root = Path.Combine(data, "queue-edit"), fixture = Path.Combine(root, "fixture");
        Directory.CreateDirectory(fixture);
        var results = new List<string>();
        var media = new List<Media>();
        using var store = new Store(Path.Combine(root, "database"));
        foreach (string name in new[] { "q1", "q2", "q3", "q4", "q5" })
        {
            string path = Path.Combine(fixture, name + ".mp4"); File.Copy(sample, path, true);
            var item = Scanner.Read(path); item.Duration = 2; item.End = 2; media.Add(item);
        }
        store.Upsert(media);
        media = media.Select(m => store.Media.Single(x => x.Path == m.Path)).ToList();
        string Id(int i) => media[i].Id;
        using var player = new Playback(store, 0, true);
        void Check(bool ok, string text)
        {
            results.Add((ok ? "PASS " : "FAIL ") + text);
            if (!ok) results.Add($"queue={string.Join(",", player.Session.Queue.Select(id => media.FindIndex(m => m.Id == id)))} index={player.Session.Index} native={player.NativeQueueDescription()} path={player.Engine.Get("path")} playlist={player.Engine.Get("playlist")}");
            File.WriteAllLines(Path.Combine(data, "queue-edit-test.txt"), results);
            if (!ok) throw new Exception(text);
        }
        bool Until(Func<bool> condition, double timeout = 5)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(timeout);
            while (DateTime.UtcNow < end) { player.Tick(); if (condition()) return true; Thread.Sleep(20); }
            return false;
        }
        bool Queue(params int[] order) => player.Session.Queue.SequenceEqual(order.Select(Id));

        // Not loaded: a saved session is edited as data only.
        store.State.Active = "video";
        store.State.Video.Queue = [Id(0), Id(1), Id(2), Id(3)]; store.State.Video.Index = 2; store.State.Video.History = [0, 1];
        Check(player.MoveQueueItem(2, -1) && Queue(0, 2, 1, 3) && player.Session.Index == 1 && player.Session.History.SequenceEqual([0, 2]),
            "saved queue: moving the current item up keeps it current and relabels history");
        player.RemoveQueueAt(0);
        Check(Queue(2, 1, 3) && player.Session.Index == 0 && player.Session.History.SequenceEqual([1]), "saved queue: removing an earlier item shifts index and history");
        Check(!player.MoveQueueItem(0, -1) && !player.MoveQueueItem(2, 1), "moves past either end are refused");
        player.ClearQueue();
        Check(player.Session.Queue.Count == 0 && player.Session.Index == 0, "saved queue: clear empties a queue that is not playing");

        // Live: edits around the playing file.
        player.Play([media[0], media[1], media[2], media[3], media[4]], media[1]);
        Check(Until(() => player.Current?.Id == Id(1) && player.Engine.Get("path") == media[1].Path && player.Engine.Number("time-pos") > .05), "live queue: second item playing");
        bool refused = false;
        try { player.RemoveQueueAt(1); } catch (InvalidOperationException) { refused = true; }
        Check(refused && Queue(0, 1, 2, 3, 4), "the playing item cannot be removed");
        player.RemoveQueueAt(2);
        Check(Queue(0, 1, 3, 4) && player.Session.Index == 1 && player.Current?.Id == Id(1) && player.Engine.Get("path") == media[1].Path,
            "removing the next item keeps playback on the current file");
        Check(player.MoveQueueItem(3, -1) && Queue(0, 1, 4, 3) && player.Current?.Id == Id(1), "moving a later item up changes what plays next");
        Check(player.MoveQueueItem(1, -1) && Queue(1, 0, 4, 3) && player.Session.Index == 0 && player.Engine.Get("path") == media[1].Path,
            "moving the playing item up keeps it playing without reloading");
        Check(player.MoveQueueItem(0, 1) && Queue(0, 1, 4, 3) && player.Session.Index == 1, "moving the playing item back down");
        player.Next();
        Check(Until(() => player.Current?.Id == Id(4) && player.Engine.Get("path") == media[4].Path && player.Engine.Number("time-pos") > .05),
            "next after edits plays the item now after the current one");
        player.ClearQueue();
        Check(Queue(4) && player.Session.Index == 0 && player.Current?.Id == Id(4) && player.Engine.Get("path") == media[4].Path,
            "clear while playing keeps only the playing item");
        File.WriteAllLines(Path.Combine(data, "queue-edit-test.txt"), results);
    }
}
