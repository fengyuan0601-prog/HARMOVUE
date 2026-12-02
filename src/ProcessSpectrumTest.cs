// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.Text.Json;

namespace LocalMedia;

static class ProcessSpectrumTest
{
    public static void Run(string output, string lowFile, string highFile)
    {
        Directory.CreateDirectory(output);
        using var engine = new Mpv(0);
        engine.Set("volume", 45);
        var monitor = new ProcessSpectrum();
        var observations = new List<object>();
        try
        {
            Check(lowFile, 220, 5, 9);
            Check(highFile, 4400, 18, 21);
        }
        finally
        {
            monitor.Dispose();
            if (!monitor.Completion.Wait(TimeSpan.FromSeconds(4))) throw new InvalidOperationException("Spectrum capture did not release promptly.");
            File.WriteAllText(Path.Combine(output, "process-spectrum.json"), JsonSerializer.Serialize(observations));
        }
        void Check(string file, int frequency, int first, int last)
        {
            engine.Command("loadfile", Path.GetFullPath(file));
            var clock = Stopwatch.StartNew();
            int peak = -1;
            while (clock.Elapsed < TimeSpan.FromSeconds(6))
            {
                engine.Poll();
                if (monitor.Failed) throw new InvalidOperationException("Process-only WASAPI capture failed.");
                var value = monitor.Bands;
                peak = Array.IndexOf(value, value.Max());
                if (engine.Number("time-pos") > .15 && value[peak] > .18f && peak >= first && peak <= last)
                {
                    observations.Add(new { frequency, peak, bandLevel = value[peak], secondsToMatch = clock.Elapsed.TotalSeconds });
                    return;
                }
                Thread.Sleep(20);
            }
            throw new InvalidOperationException($"No actual {frequency} Hz peak, last band {peak}.");
        }
    }
}
