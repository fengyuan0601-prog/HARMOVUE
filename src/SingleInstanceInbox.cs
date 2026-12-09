// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace LocalMedia;

// Open the first listener before constructing the database/player/window.
// Explorer requests arriving during a slow startup wait here until Shown.
public sealed class SingleInstanceInbox : IDisposable
{
    // One request is a JSON string array on a single line. Bound what a
    // connected client can make the first instance buffer or wait for.
    const int MaximumRequestBytes = 1024 * 1024, MaximumPaths = 4096, MaximumPathLength = 32767;
    static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);
    readonly CancellationTokenSource cancel = new();
    readonly Queue<string[]> pending = new();
    readonly object gate = new();
    readonly string pipeName;
    readonly Task receiver;
    Action? notify;
    bool disposed;

    // The instance mutex has no "Global\" prefix, so it is per logon session.
    // Pipe names are machine-wide: include the session so a second session of
    // the same user gets its own first instance instead of a startup error.
    internal static string PipeName(string name)
    {
        using var process = Process.GetCurrentProcess();
        return name + "-s" + process.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public SingleInstanceInbox(string name) : this(name, []) { }
    public SingleInstanceInbox(string name, string[] initial)
    {
        if (initial.Length > 0) pending.Enqueue(initial);
        pipeName = PipeName(name);
        // Synchronous first attempt: accepting a client is safe from now on.
        // A failure is retried by the receiver instead of aborting startup.
        NamedPipeServerStream? first = null;
        try { first = Create(pipeName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        receiver = Task.Run(() => Receive(first));
    }

    static NamedPipeServerStream Create(string name) => new(name, PipeDirection.In, 4,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    async Task Receive(NamedPipeServerStream? listener)
    {
        int failures = 0;
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    listener ??= Create(pipeName);
                    await listener.WaitForConnectionAsync(cancel.Token).ConfigureAwait(false);
                    var connected = listener;
                    listener = null;
                    failures = 0;
                    // Read each client on its own task with a timeout, so a slow or
                    // silent client cannot delay the next one.
                    lock (handlers) { handlers.RemoveAll(task => task.IsCompleted); handlers.Add(Handle(connected)); }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    listener?.Dispose(); listener = null;
                    // Pipe creation can fail transiently (or while another
                    // process briefly holds the name). Back off and retry.
                    try { await Task.Delay(Math.Min(5000, 100 << Math.Min(failures++, 6)), cancel.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
        finally
        {
            listener?.Dispose();
            Task[] running;
            lock (handlers) running = handlers.ToArray();
            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    readonly List<Task> handlers = [];
    async Task Handle(NamedPipeServerStream connected)
    {
        try { await using (connected) await ReadRequest(connected).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    async Task ReadRequest(NamedPipeServerStream server)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        timeout.CancelAfter(ReadTimeout);
        var buffer = new byte[8192];
        using var line = new MemoryStream();
        try
        {
            while (true)
            {
                int read = await server.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                int newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
                int take = newline < 0 ? read : newline;
                if (line.Length + take > MaximumRequestBytes) return;
                line.Write(buffer, 0, take);
                if (newline >= 0) break;
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return; } // Silent client.
        catch (IOException) { return; }
        if (line.Length == 0) return;
        string[]? paths;
        try { paths = JsonSerializer.Deserialize<string[]>(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r')); }
        catch (JsonException) { return; }
        catch (DecoderFallbackException) { return; }
        if (paths == null || paths.Length > MaximumPaths) return;
        var accepted = paths.Where(p => !string.IsNullOrWhiteSpace(p) && p.Length <= MaximumPathLength).ToArray();
        if (accepted.Length > 0) Enqueue(accepted);
    }

    // Second instance: hand the arguments to the first instance. Relative
    // paths are resolved here, against this process's working directory.
    public static void Send(string name, string[] args, int timeoutMilliseconds = 5000)
    {
        var resolved = args.Select(arg =>
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith("--", StringComparison.Ordinal)) return arg;
            try { return Path.GetFullPath(arg); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return arg; }
        }).ToArray();
        using var client = new NamedPipeClientStream(".", PipeName(name), PipeDirection.Out, PipeOptions.CurrentUserOnly);
        client.Connect(timeoutMilliseconds);
        using var writer = new StreamWriter(client, new UTF8Encoding(false));
        writer.Write(JsonSerializer.Serialize(resolved));
        writer.Write('\n');
        writer.Flush();
    }

    static void Notify(Action? callback)
    {
        try { callback?.Invoke(); }
        catch (InvalidOperationException) { /* The UI may be closing. */ }
    }
    public void Enqueue(string[] paths)
    {
        Action? callback;
        lock (gate) { if (disposed) return; pending.Enqueue(paths); callback = notify; }
        Notify(callback);
    }
    public void Attach(Action callback)
    {
        lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); notify = callback; }
        Notify(callback);
    }
    public bool TryRead(out string[] paths)
    {
        lock (gate) return pending.TryDequeue(out paths!);
    }
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; notify = null; }
        cancel.Cancel();
        // The receiver handles its own I/O failures; never turn a late fault
        // into an exit-time error for the user.
        try { receiver.GetAwaiter().GetResult(); } catch (Exception e) when (e is not OutOfMemoryException) { }
        cancel.Dispose();
    }
}
