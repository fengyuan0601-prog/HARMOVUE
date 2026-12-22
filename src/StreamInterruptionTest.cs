// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

// Plays generated audio through the real stream callback and breaks the source
// on purpose. Nothing here uses the network.
internal static class StreamInterruptionTest
{
    const int Rate = 44100, Seconds = 36;

    static volatile bool Offline;
    // Fails every read at or beyond Break until Failures runs out.
    sealed class Broken(byte[] data) : IMusicInput
    {
        internal static long Break;
        internal static int Failures, Opens;
        public long Length => data.Length;
        public long Position { get; private set; }
        public string Extension => ".wav";
        public bool Seek(long position) { if (position < 0 || position > data.Length) return false; Position = position; return true; }
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            long end = data.Length;
            if (Volatile.Read(ref Failures) > 0)
            {
                if (Position >= Break) { Interlocked.Decrement(ref Failures); throw new IOException("generated break"); }
                end = Break;
            }
            int count = (int)Math.Min(buffer.Length, end - Position);
            data.AsMemory((int)Position, count).CopyTo(buffer);
            Position += count;
            return ValueTask.FromResult(count);
        }
        public void Dispose() { }
    }

    static byte[] Tone()
    {
        int bytes = Rate * 4 * Seconds;
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)2);
        writer.Write(Rate); writer.Write(Rate * 4); writer.Write((short)4); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
        for (int i = 0; i < Rate * Seconds; i++)
        {
            short sample = (short)(Math.Sin(i * 2 * Math.PI * 330 / Rate) * 6000);
            writer.Write(sample); writer.Write(sample);
        }
        return memory.ToArray();
    }

    internal static void Run(string data, Action<bool, string> check)
    {
        byte[] tone = Tone();
        var original = Mpv.OpenInput; var patience = ResumingMusicInput.Patience;
        ResumingMusicInput.Patience = TimeSpan.FromSeconds(1.2);
        Mpv.OpenInput = (_, _) => { Interlocked.Increment(ref Broken.Opens); return Offline ? Task.FromException<IMusicInput>(new HttpRequestException("generated offline")) : Task.FromResult<IMusicInput>(new Broken(tone)); };
        try
        {
            using var store = new Store(Path.Combine(data, "interruption"));
            using var player = new Playback(store, 0, true);
            int failed = 0; player.Failed += _ => failed++;
            OnlineTrack Track(string id) => new(MusicSource.Wikimedia, id, "Generated " + id, "Test", "", Seconds, "WAV", false, "https://commons.wikimedia.org/");
            bool Until(Func<bool> ready, double seconds = 12)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < seconds) { player.Tick(); if (ready()) return true; Thread.Sleep(20); }
                return false;
            }
            string State() => $"(at {player.Position:0.00}, index {player.Session.Index}, error '{player.Error}', idle {player.Engine.Get("idle-active")})";
            long Middle() => 44 + Rate * 4 * 18;

            Broken.Break = Middle(); Broken.Failures = 1; Broken.Opens = 0;
            player.PlayStreams([Track("a"), Track("b")], 0);
            player.Engine.Set("speed", 6);
            bool past = Until(() => player.Session.Index == 0 && player.Position > 20);
            check(past && failed == 0 && Broken.Opens == 2, "A dropped connection is reopened at the same byte " + State());
            check(Until(() => player.Session.Index == 1 && player.Position > .1) && failed == 0, "A recovered stream finishes and advances normally " + State());

            foreach (string repeat in new[] { "off", "one", "all" })
            {
                store.State.Repeat = repeat; failed = 0;
                Broken.Break = Middle(); Broken.Failures = int.MaxValue;
                player.PlayStreams([Track("c" + repeat), Track("d" + repeat)], 0);
                player.Engine.Set("speed", 6);
                bool stopped = Until(() => player.Error != "");
                double at = player.Position;
                Until(() => false, .4);
                check(stopped && failed == 1 && player.Session.Index == 0 && at is > 14 and < 18.3 && player.Error.Contains("网络连接中断") && player.Paused,
                    $"A broken stream stops where it broke, repeat {repeat} " + State());
                // Still offline: the same song and the same point must remain.
                Offline = true;
                player.Toggle();
                bool again = Until(() => player.Error != "");
                Until(() => false, .3);
                check(again && failed == 2 && player.Session.Index == 0 && Math.Abs(player.Position - at) < .1 && player.Paused,
                    $"Retrying while offline keeps the song and the position, repeat {repeat} " + State());
                Offline = false;
                Broken.Failures = 0;
                player.Toggle();
                bool resumed = Until(() => !player.Opening && player.Position > at + .5);
                check(resumed && player.Session.Index == 0 && player.Error == "" && player.Position < at + 6, $"Play continues from the break, repeat {repeat} " + State());
                check(player.Engine.Get("keep-open") == "no" && player.Engine.Get("loop-file") == (repeat == "one" ? "inf" : "no"), "End and repeat policy restored, repeat " + repeat);
            }
            store.State.Repeat = "off";
            Broken.Break = Middle(); Broken.Failures = int.MaxValue;
            player.PlayStreams([Track("e"), Track("f")], 0);
            Until(() => player.Engine.StreamFailed(player.Current!.Id) && player.Position > .2);
            player.Tick();
            Broken.Failures = 0;
            player.Next();
            check(Until(() => player.Session.Index == 1 && player.Position > .2) && player.Error == "" && player.Engine.Get("keep-open") == "no",
                "Skipping a failing stream plays the next one normally " + State());
            player.Clear();
        }
        finally { Offline = false; Mpv.OpenInput = original; ResumingMusicInput.Patience = patience; }
    }
}
