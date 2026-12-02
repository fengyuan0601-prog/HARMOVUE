// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Numerics;
using System.Runtime.InteropServices;
using LocalMedia.ProcessAudio;

namespace LocalMedia;

sealed class ProcessSpectrum : IDisposable
{
    const int Rate = 44100, Size = 2048, BandCount = 25;
    const uint Flags = 0x00020000 | 0x00040000 | 0x80000000;
    readonly CancellationTokenSource stop = new();
    readonly Task worker;
    static readonly float[] silentBands = new float[BandCount];
    float[] bands = silentBands;
    Exception? error;
    int generation;
    internal void Clear()
    {
        Interlocked.Increment(ref generation);
        Volatile.Write(ref bands, silentBands);
    }
    public float[] Bands => Volatile.Read(ref bands);
    public bool Failed => Volatile.Read(ref error) != null;
    internal Task Completion => worker;

    public ProcessSpectrum() => worker = Task.Run(() => CaptureAsync(stop.Token));

    async Task CaptureAsync(CancellationToken token)
    {
        var ready = new TaskCompletionSource<IAudioClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callback = new ActivationCallback(operation =>
        {
            try
            {
                Check(operation.GetActivateResult(out int hr, out object client));
                Check(hr);
                ready.TrySetResult((IAudioClient)client);
            }
            catch (Exception failure) { ready.TrySetException(failure); }
        });
        IntPtr parameters = Marshal.AllocCoTaskMem(12), variant = Marshal.AllocCoTaskMem(24);
        IActivateAudioInterfaceAsyncOperation? pending = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        bool started = false;
        using var available = new EventWaitHandle(false, EventResetMode.AutoReset);
        try
        {
            token.ThrowIfCancellationRequested();
            var iid = typeof(IAudioClient).GUID;
            Marshal.Copy(new[] { 1, Environment.ProcessId, 0 }, 0, parameters, 3);
            Marshal.Copy(new byte[24], 0, variant, 24);
            Marshal.WriteInt16(variant, 0, 65);
            Marshal.WriteInt32(variant, 8, 12);
            Marshal.WriteIntPtr(variant, 16, parameters);
            Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, variant, callback, out pending));
            // The OS owns the pending activation. Keep its arguments alive until the callback completes.
            try { client = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false); }
            catch (Exception failure) when (failure is TimeoutException or OperationCanceledException)
            {
                if (!token.IsCancellationRequested) Volatile.Write(ref error, failure);
                // Cancellation stops use of the result, not the OS activation.
                // Keep the native parameters alive until its callback completes.
                try { client = await ready.Task.ConfigureAwait(false); } catch { }
                return;
            }
            token.ThrowIfCancellationRequested();
            var format = new WaveFormat { FormatTag = 1, Channels = 2, SamplesPerSecond = Rate,
                BitsPerSample = 16, BlockAlign = 4, AverageBytesPerSecond = Rate * 4 };
            Check(client.Initialize(0, Flags, 0, 0, ref format, IntPtr.Zero));
            var captureId = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref captureId, out object service));
            capture = (IAudioCaptureClient)service;
            Check(client.SetEventHandle(available.SafeWaitHandle.DangerousGetHandle()));
            Check(client.Start());
            started = true;
            await Task.Factory.StartNew(() => Read(capture, available, token), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception failure) { Volatile.Write(ref error, failure); }
        finally
        {
            if (started) client!.Stop();
            if (capture != null) Marshal.ReleaseComObject(capture);
            if (client != null) Marshal.ReleaseComObject(client);
            if (pending != null) Marshal.ReleaseComObject(pending);
            Marshal.FreeCoTaskMem(variant);
            Marshal.FreeCoTaskMem(parameters);
            GC.KeepAlive(callback);
        }
    }

    void Read(IAudioCaptureClient capture, WaitHandle available, CancellationToken token)
    {
        var waits = new[] { available, token.WaitHandle };
        var samples = new short[Size * 4];
        var frame = new Complex[Size];
        var window = Enumerable.Range(0, Size).Select(i => .5 - .5 * Math.Cos(2 * Math.PI * i / (Size - 1))).ToArray();
        int cursor = 0, observedGeneration = Volatile.Read(ref generation);
        while (!token.IsCancellationRequested)
        {
            if (WaitHandle.WaitAny(waits, 150) != 0)
            {
                cursor = 0;
                Volatile.Write(ref bands, silentBands);
                continue;
            }
            Check(capture.GetNextPacketSize(out uint remaining));
            while (remaining > 0 && !token.IsCancellationRequested)
            {
                int requestedGeneration = Volatile.Read(ref generation);
                if (requestedGeneration != observedGeneration)
                {
                    observedGeneration = requestedGeneration;
                    cursor = 0;
                }
                Check(capture.GetBuffer(out IntPtr data, out uint count, out uint flags, out _, out _));
                try
                {
                    bool silent = data == IntPtr.Zero || (flags & 2) != 0;
                    if (!silent)
                    {
                        if (samples.Length < (int)count * 2) Array.Resize(ref samples, checked((int)count * 2));
                        Marshal.Copy(data, samples, 0, (int)count * 2);
                    }
                    for (int i = 0; i < count; i++)
                    {
                        frame[cursor] = silent ? Complex.Zero :
                            new Complex(samples[2 * i], samples[2 * i + 1]) * (window[cursor] / 32768);
                        if (++cursor != Size) continue;
                        var next = Analyse(frame);
                        if (Volatile.Read(ref generation) == observedGeneration) Volatile.Write(ref bands, next);
                        cursor = 0;
                    }
                }
                finally { Check(capture.ReleaseBuffer(count)); }
                Check(capture.GetNextPacketSize(out remaining));
            }
        }
    }

    static float[] Analyse(Complex[] frame)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (i < j) (frame[i], frame[j]) = (frame[j], frame[i]);
        }
        for (int length = 2; length <= Size; length *= 2)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / length);
            for (int start = 0; start < Size; start += length)
            {
                Complex phase = Complex.One;
                for (int k = 0; k < length / 2; k++)
                {
                    int first = start + k, second = first + length / 2;
                    Complex odd = phase * frame[second];
                    frame[second] = frame[first] - odd;
                    frame[first] += odd;
                    phase *= step;
                }
            }
        }
        var output = new float[BandCount];
        int low = 2;
        for (int band = 0; band < output.Length; band++)
        {
            int high = Math.Min(Size / 2, Math.Max(low + 1, (int)(45 * Math.Pow(16000d / 45, (band + 1d) / output.Length) * Size / Rate)));
            double peak = 0;
            for (int bin = low; bin < high; bin++)
            {
                // Real and imaginary input hold L/R. Combining conjugate-bin power
                // retains antiphase stereo energy without mixing the channels first.
                double amplitude = Math.Sqrt(frame[bin].Magnitude * frame[bin].Magnitude + frame[Size - bin].Magnitude * frame[Size - bin].Magnitude);
                peak = Math.Max(peak, amplitude * 4 / Size);
            }
            output[band] = (float)Math.Clamp((20 * Math.Log10(Math.Max(1e-6, peak)) + 68) / 68, 0, 1);
            low = high;
        }
        return output;
    }

    public void Dispose()
    {
        stop.Cancel();
        _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
    static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, IntPtr parameters, IActivateAudioInterfaceCompletionHandler callback, out IActivateAudioInterfaceAsyncOperation operation);
}
