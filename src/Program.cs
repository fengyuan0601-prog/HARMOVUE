// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
namespace LocalMedia;

// Where the library lives. Pure decision so it can be tested headlessly; the
// caller supplies the file-system observations.
internal static class DataLocation
{
    internal const string PortableMarker = "portable";

    internal enum Reason { Override, Portable, ExistingAppData, LocalAppData, AppDirNotWritable }

    internal static (string Path, Reason Reason) Resolve(string? overridePath, string appDirectory, string localAppData,
        Func<string, bool> directoryExists, Func<string, bool> fileExists, Func<string, bool> writable)
    {
        // 1. An explicit LOCALMEDIA_DATA always wins (tests, power users).
        if (!string.IsNullOrWhiteSpace(overridePath)) return (overridePath, Reason.Override);
        string appData = Path.Combine(appDirectory, "Data");
        string userData = Path.Combine(localAppData, "HARMOVUE", "Data");
        // 2. A "portable" marker next to the exe, or 3. an existing <app>\Data
        // (installs before 1.1.2, portable copies) keep the app-directory Data,
        // as long as Windows lets us write there.
        bool portable = fileExists(Path.Combine(appDirectory, PortableMarker));
        bool existing = directoryExists(appData);
        if (portable || existing)
            return writable(existing ? appData : appDirectory)
                ? (appData, portable ? Reason.Portable : Reason.ExistingAppData)
                : (userData, Reason.AppDirNotWritable);
        // 4. New installs keep user data out of the program directory.
        return (userData, Reason.LocalAppData);
    }

    internal static string Resolve()
    {
        string? profile = Environment.GetEnvironmentVariable("LOCALMEDIA_DATA");
        if (!string.IsNullOrWhiteSpace(profile)) return profile;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        string app = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        // Without a profile folder (very unusual service accounts) the only
        // sensible location left is next to the program.
        if (string.IsNullOrEmpty(local)) return Path.Combine(app, "Data");
        return Resolve(null, app, local, Directory.Exists, File.Exists, CanWrite).Path;
    }

    static bool CanWrite(string directory)
    {
        string probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}

static class Program
{
    // Developer switches create fixtures, open the library or play sound.
    // They never run against a real profile.
    static readonly string[] isolatedSwitches = ["--render-pcm", "--endurance-test", "--self-test", "--check-smtc", "--verify-media", "--service-test", "--check-library"];

    internal static string? IsolationViolation(string[] args, string? isolatedData)
    {
        if (!string.IsNullOrWhiteSpace(isolatedData)) return null;
        return args.FirstOrDefault(arg => arg.StartsWith("--test-", StringComparison.OrdinalIgnoreCase)
            || isolatedSwitches.Contains(arg, StringComparer.OrdinalIgnoreCase));
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (IsolationViolation(args, Environment.GetEnvironmentVariable("LOCALMEDIA_DATA")) is { } refused)
        {
            string message = refused + " is a developer test/diagnostic switch. Set LOCALMEDIA_DATA to an empty, isolated folder before running it; the real library was not opened.";
            try { Console.Error.WriteLine(message); } catch (IOException) { }
            Environment.ExitCode = 2;
            return;
        }
        string data = DataLocation.Resolve();
        Diagnostics.BeginStartupTrace();
        Diagnostics.TraceUi(data, "managed entry");
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Diagnostics.TraceUi(data, "encodings ready");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, eventArgs) =>
            {
                Diagnostics.Log(data, eventArgs.Exception);
                MessageBox.Show("操作遇到错误。可重试或重新启动 HARMOVUE。", "HARMOVUE");
            };
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            {
                if (eventArgs.ExceptionObject is Exception failure) Diagnostics.Log(data, failure);
            };
            TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
            {
                Diagnostics.Log(data, eventArgs.Exception);
                eventArgs.SetObserved();
            };
            ApplicationConfiguration.Initialize();
            Diagnostics.TraceUi(data, "WinForms ready");
            if (args.Length == 1 && args[0] is "--test-online-music" or "--test-online-live" or "--test-online-cn")
            { OnlineMusicTest.Run(data, args[0] == "--test-online-live", args[0] == "--test-online-cn"); return; }
            if (args.Contains("--test-search")) { SearchTest.Run(data); return; }
            if (args.Contains("--test-ui-theme")) { UiThemeTest.Run(data); return; }
            if (args.Length == 3 && args[0] == "--test-process-spectrum") { ProcessSpectrumTest.Run(data, args[1], args[2]); return; }
            if (args.Contains("--test-library-data")) { LibraryDataTest.Run(data); UiFlowTest.Run(data); return; }
            if (args.Contains("--test-playback-transitions")) { PlaybackTransitionTest.Run(data, args.Last()); QueueEditTest.Run(data, args.Last()); return; }
            if (args.Contains("--render-pcm")) { MediaVerification.RenderPcm(data, args.Last()); return; }
            if (args.Contains("--test-subtitle-service")) { SubtitleServiceTest.Run(data, args.Last()); return; }
            if (args.Contains("--endurance-test")) { EnduranceTest.Run(data, args.Last()); return; }
            if (args.Contains("--self-test"))
            {
                SelfTest.Run(data);
                return;
            }
            if(args.Contains("--check-smtc")){SystemCheck.Run(data);return;}
            if (args.Contains("--verify-media"))
            {
                MediaVerification.Run(data, args.Last());
                return;
            }
            if (args.Contains("--service-test"))
            {
                ServiceTest.Run(data, args.Last());
                return;
            }
            if (args.Contains("--check-library"))
            {
                using (var db = new Store(data))
                {
                    var record = new
                    {
                        Count = db.Media.Count,
                        SchemaVersion=db.SchemaVersion,
                        SQLiteVersion=db.SQLiteVersion,
                        Favorites = db.Media.Count(m => m.Favorite),
                        Lists = db.State.Lists.Count,
                        Ids = db.Media.Select(m => m.Id).Order().ToArray(),
                        MusicQueue = db.State.Music.Queue.ToArray(),
                        VideoQueue = db.State.Video.Queue.ToArray()
                    };
                    File.WriteAllText(Path.Combine(data, "library-check.json"), JsonSerializer.Serialize(record));
                }
                return;
            }
            string name = "LocalMedia-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(data).ToUpperInvariant())))[..16];
            using var mutex = new Mutex(true, name, out bool first);
            if (!first)
            {
                SingleInstanceInbox.Send(name, args);
                return;
            }
            using var inbox = new SingleInstanceInbox(name, args);
            Diagnostics.TraceUi(data, "instance inbox ready");
            StartupWindow.Run(data, args, inbox);
            inbox.Dispose();
            mutex.ReleaseMutex();
        }
        catch (Exception e) { Diagnostics.Log(data, e); Environment.ExitCode = 1; if (!args.Any(a => a.StartsWith("--"))) MessageBox.Show("HARMOVUE 无法继续：" + e.Message, "HARMOVUE"); }
        finally { Diagnostics.FlushStartupTrace(data); Diagnostics.FlushPlaybackTrace(data); }
    }
}
