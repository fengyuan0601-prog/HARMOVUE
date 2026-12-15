// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace LocalMedia;

public sealed class Media
{
    // Plain values can change only through these setters. Only rows with
    // mutable children also need a copy of their serialized contents.
    long edits;
    internal long EditStamp => Volatile.Read(ref edits);
    internal bool HasMutableData => Bookmarks is { Count: > 0 } || ExternalSubtitles is { Count: > 0 }
        || HeldSubtitles is { Count: > 0 } || Extra is { Count: > 0 } || DownloadedLyrics?.Extra is { Count: > 0 };
    internal bool DefaultedString;

    void Change<T>(ref T storage, T value)
    {
        storage = value;
        Interlocked.Increment(ref edits);
    }

    public string Id { get; set => Change(ref field, value); } = Guid.NewGuid().ToString("N");
    public string Path { get; set => Change(ref field, value); } = "";
    public string Title { get; set => Change(ref field, value); } = "";
    public string Artist { get; set => Change(ref field, value); } = "";
    public string Album { get; set => Change(ref field, value); } = "";
    // User choices belong to persistent library data, never the evictable cache.
    public string CoverPath { get; set => Change(ref field, value); } = "";
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? HeldCoverPath { get; set => Change(ref field, value); }
    // Null on older rows. Empty means the volume supplied no usable ID.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Guid? SourceKey { get; set => Change(ref field, value); }
    public bool ResumeMusic { get; set => Change(ref field, value); }
    public string AlbumArtist { get; set => Change(ref field, value); } = "";
    public uint Disc { get; set => Change(ref field, value); }
    public uint Track { get; set => Change(ref field, value); }
    public string Kind { get; set => Change(ref field, value); } = "music";
    public string Category { get; set => Change(ref field, value); } = "未分类";
    public double Duration { get; set => Change(ref field, value); }
    public double Start { get; set => Change(ref field, value); }
    public double? End { get; set => Change(ref field, value); }
    public string FormatNote { get; set => Change(ref field, value); } = "";
    // 0 = legacy or tags only. A partial stream read remains eligible for retry.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ProbeVersion { get; set => Change(ref field, value); }
    // An explicit file relocation maps a CUE declaration to a physical source
    // without rewriting the user's CUE. Empty means the declaration is Path.
    public string CueDeclaredPath { get; set => Change(ref field, value); } = "";
    public string Cue { get; set => Change(ref field, value); } = "";
    public bool CueTrackMissing { get; set => Change(ref field, value); }
    public string Codec { get; set => Change(ref field, value); } = "未知";
    public int Rate { get; set => Change(ref field, value); }
    public int Bits { get; set => Change(ref field, value); }
    public int Channels { get; set => Change(ref field, value); }
    public int Width { get; set => Change(ref field, value); }
    public int Height { get; set => Change(ref field, value); }
    public long Size { get; set => Change(ref field, value); }
    public DateTime ModifiedUtc { get; set => Change(ref field, value); }
    public bool Favorite { get; set => Change(ref field, value); }
    public double Position { get; set => Change(ref field, value); }
    public double WatchedSeconds { get; set => Change(ref field, value); }
    public bool WatchManual { get; set => Change(ref field, value); }
    public string Watch { get; set => Change(ref field, value); } = "未看";
    public DateTime? LastPlayed { get; set => Change(ref field, value); }
    public string SubCodepage { get; set => Change(ref field, value); } = "auto";
    public List<string> ExternalSubtitles { get; set => Change(ref field, value); } = [];
    public string Audio { get; set => Change(ref field, value); } = "auto";
    public string Subtitle { get; set => Change(ref field, value); } = "auto";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackHint? AudioHint { get; set => Change(ref field, value); }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackHint? SubtitleHint { get; set => Change(ref field, value); }
    public double SubDelay { get; set => Change(ref field, value); }
    public double AudioDelay { get; set => Change(ref field, value); }
    public List<double> Bookmarks { get; set => Change(ref field, value); } = [];
    public DateTime Added { get; set => Change(ref field, value); } = DateTime.UtcNow;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool VideoFileMissing { get; set => Change(ref field, value); }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal MusicOrigin? MusicOrigin { get; set => Change(ref field, value); }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SavedLyrics? DownloadedLyrics { get; set => Change(ref field, value); }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LyricsDelayMilliseconds { get; set => Change(ref field, value); }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint Year { get; set => Change(ref field, value); }
    // A restored backup named a network (UNC) location for this record. It is
    // kept, but nothing probes or scans it until the user adds or enables a
    // media folder that contains it, or relocates the file.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NetworkHold { get; set => Change(ref field, value); }
    // Manual subtitle files on a network share named by a restored backup.
    // Kept here, not loaded, until the user adds or enables a media folder
    // that contains them (or relocates that folder).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HeldSubtitles { get; set => Change(ref field, value); }
    // Fields written by a newer HARMOVUE survive a save by this version.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set => Change(ref field, value); }
    [JsonIgnore] public bool InLibrary => Kind != "video" || !VideoFileMissing;
    // Derived values are evaluated when needed, never while persisting a record.
    // In particular, saving playback progress must not probe every media drive.
    [JsonIgnore] internal OnlineTrack? StreamTrack { get; init; }
    [JsonIgnore] public bool Online => !NetworkHold && !CueTrackMissing && File.Exists(Path) && (Cue.Length == 0 || File.Exists(Cue));
    [JsonIgnore] public string Key => System.IO.Path.GetFullPath(Path).ToUpperInvariant() + "|" + Cue.ToUpperInvariant() + "|" + Track;
    [JsonIgnore] public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    string? sortedTitle, sortedAlbum, titleKey, albumKey;
    [JsonIgnore] public string NaturalTitle => sortedTitle == Title ? titleKey! : titleKey = Scanner.Natural(sortedTitle = Title);
    [JsonIgnore] public string NaturalAlbum => sortedAlbum == Album ? albumKey! : albumKey = Scanner.Natural(sortedAlbum = Album);
    public override string ToString() => Title;
    internal Media Snapshot() => (Media)MemberwiseClone();

    internal void CopyLocations(Media source)
    {
        Path = source.Path; Cue = source.Cue; CueDeclaredPath = source.CueDeclaredPath;
        CoverPath = source.CoverPath; HeldCoverPath = source.HeldCoverPath;
        ExternalSubtitles = source.ExternalSubtitles; HeldSubtitles = source.HeldSubtitles;
        NetworkHold = source.NetworkHold; SourceKey = source.SourceKey;
    }

    // Scanner-owned fields only: user choices and playback state stay on the
    // existing object, including when a failed batch is rolled back in memory.
    internal void ApplyScanFields(Media source)
    {
        Title = source.Title; Artist = source.Artist; Album = source.Album;
        AlbumArtist = source.AlbumArtist; Disc = source.Disc; Track = source.Track; Year = source.Year;
        Duration = source.Duration; Start = source.Start; End = source.End;
        Codec = source.Codec; FormatNote = source.FormatNote; Kind = source.Kind;
        Rate = source.Rate; Bits = source.Bits; Channels = source.Channels;
        Width = source.Width; Height = source.Height; Size = source.Size; SourceKey = source.SourceKey;
        ModifiedUtc = source.ModifiedUtc; CueTrackMissing = source.CueTrackMissing; ProbeVersion = source.ProbeVersion;
    }
}
public sealed class MediaList
{
    public string Name { get; set; } = ""; public List<string> Items { get; set; } = []; public bool Video
    {
        get; set;
    }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
public sealed class Session
{
    public List<string> Queue { get; set; } = [];
    public int Index { get; set; }
    public double Position { get; set; }
    public List<int> History { get; set; } = [];
    public double Speed { get; set; } = 1;

    // Map occurrences, not media IDs. When the selection is removed, choose
    // the next retained row or the last available row and discard its offset.
    internal (List<T> Items, int Index, List<int> History, bool Selected) Project<T>(
        IReadOnlyList<T?> source, Predicate<T> keep, int selected) where T : class
    {
        var items = new List<T>(source.Count);
        var map = new int[source.Count];
        int before = 0;
        for (int i = 0; i < source.Count; i++)
        {
            if (source[i] is not { } item || !keep(item)) continue;
            if (i < selected) before++;
            items.Add(item);
            map[i] = items.Count; // one-based, zero marks a dropped occurrence
        }
        bool Retained(int i) => (uint)i < (uint)map.Length && map[i] != 0;
        var history = History.Where(Retained).Select(i => map[i] - 1).ToList();
        return (items, Math.Min(before, Math.Max(0, items.Count - 1)), history, Retained(selected));
    }

    internal int Prune(Predicate<string> keep)
    {
        int count = Queue.Count;
        if (Queue.TrueForAll(keep) && (count == 0 ? Index == 0 && Position == 0 : (uint)Index < (uint)count)
            && History.TrueForAll(i => (uint)i < (uint)count)) return 0;
        var valid = Project(Queue, keep, Index);
        Queue = valid.Items;
        History = valid.History;
        Index = valid.Index;
        if (!valid.Selected) Position = 0;
        return Math.Max(1, count - Queue.Count);
    }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
public sealed class Root
{
    public string Path { get; set; } = ""; public bool Paused
    {
        get; set;
    }
    // Version of the Matroska tag reading this folder was last fully scanned
    // with. Below Scanner.MatroskaTagsVersion, unchanged mkv/webm files are read
    // once more (their tags used to be lost). Older versions keep it in Extra.
    public int MatroskaTags { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
// Values that end up in playback-core options or file paths. Persisted data
// is untrusted input (backups can come from anywhere), so each is whitelisted.
// Publish a finished export in one rename, on the selected volume.
// Never open the chosen destination for writing (it may be a hard link).
internal static class AtomicOutput
{
    internal static void Write(string file, Action<string> write)
    {
        string output = Path.GetFullPath(file);
        if (output.AsSpan(Path.GetPathRoot(output)!.Length).Contains(':'))
            throw new IOException("请选择普通文件作为导出目标。");
        string stage = Path.Combine(Path.GetDirectoryName(output)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            write(stage);
            File.Move(stage, output, overwrite: true);
        }
        finally
        {
            try { File.Delete(stage); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

public static class SafeValues
{
    internal static double Seconds(double value) =>
        value >= 0 && value <= (TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond) ? value : 0;

    internal static string Clock(double value, bool compact = false)
    {
        long seconds = (long)Seconds(value);
        long first = seconds >= 3600 ? seconds / 3600 : seconds / 60;
        string prefix = first.ToString(compact ? "0" : "00", System.Globalization.CultureInfo.InvariantCulture);
        return seconds < 3600 ? $"{prefix}:{seconds % 60:00}" : $"{prefix}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    static readonly Regex codepage = new("^[A-Za-z0-9][A-Za-z0-9_.\\-]{0,31}\\z", RegexOptions.CultureInvariant);
    static readonly Regex languages = new("^[A-Za-z0-9_\\-]{1,16}( *, *[A-Za-z0-9_\\-]{1,16}){0,31}\\z", RegexOptions.CultureInvariant);

    // Every record HARMOVUE creates uses Guid.ToString("N"). Accept the hyphenated
    // form too; both contain only hex digits and '-' and are safe in file names.
    public static bool IsMediaId(string? value) =>
        value is { Length: 32 } && Guid.TryParseExact(value, "N", out _)
        || value is { Length: 36 } && Guid.TryParseExact(value, "D", out _);
    // A subtitle charset name: no ',', '=', ':' or quotes that could append mpv options.
    public static bool IsCodepage(string? value) => value != null && codepage.IsMatch(value);
    // "auto", "no" or a numeric track id, as stored by the track menus.
    public static bool IsTrackChoice(string? value) =>
        value is "auto" or "no" || value is { Length: > 0 and <= 6 } && value.All(char.IsAsciiDigit);
    public static bool IsLanguageList(string? value) => value != null && (value.Length == 0 || languages.IsMatch(value));
    // \\server\share, //server/share, \\?\UNC\..., and device namespaces.
    public static bool IsNetworkPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 2) return false;
        bool slash0 = path[0] is '\\' or '/', slash1 = path[1] is '\\' or '/';
        if (!slash0 || !slash1) return false;
        // \\?\C:\long\path is a local long path; \\?\UNC\server and \\.\ are not.
        if (path.Length >= 7 && path[2] == '?' && path[3] is '\\' or '/' && char.IsAsciiLetter(path[4]) && path[5] == ':') return false;
        return true;
    }
}
public sealed class AppState
{
    internal int PruneReferences(Func<string, bool, bool> keep)
    {
        int changes = Lists.RemoveAll(list => list == null);
        foreach (var list in Lists)
        {
            list.Items ??= [];
            changes += list.Items.RemoveAll(id => id == null || !keep(id, list.Video));
        }
        return changes + Music.Prune(id => id != null && keep(id, false)) + Video.Prune(id => id != null && keep(id, true));
    }

    // Empty only in pre-2.0 settings. A checkpoint must match the committed
    // session, even if a reset reused the same queue index and media id.
    [JsonInclude] internal Guid PositionRevision { get; set; }
    internal string Serialize(Guid revision)
    {
        var copy = (AppState)MemberwiseClone();
        copy.PositionRevision = revision;
        return JsonSerializer.Serialize(copy);
    }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public string MusicDownloadFolder { get; set; } = "";
    public bool CleanMusicBackground { get; set; }
    public bool MusicSpectrum { get; set; }
    public int MusicRain { get; set; }
    public bool DesktopLyrics { get; set; }
    public bool DesktopLyricsLocked { get; set; }
    public Rectangle? DesktopLyricsBounds { get; set; }
    public Rectangle? MusicMiniBounds { get; set; }
    public List<Root> Roots { get; set; } = []; public List<MediaList> Lists { get; set; } = [];
    public Session Music { get; set; } = new(); public Session Video { get; set; } = new();
    public string Active { get; set; } = "music"; public bool RecordHistory { get; set; } = true;
    public bool AutoNext { get; set; } = true; public string Repeat { get; set; } = "off"; public bool Shuffle
    {
        get; set;
    }
    public string Device { get; set; } = "auto"; public int Volume { get; set; } = 70;
    public string Page { get; set; } = "首页";
    public string Theme { get; set; } = "dark";
    public string SubtitleLanguages { get; set; } = "zh,chi,zho,eng";
    public string AudioLanguages { get; set; } = "zh,chi,zho,eng";
    public double SubtitleSize { get; set; } = 55;
    public double SubtitlePosition { get; set; } = 100;
    public bool PeriodicScan {get;set;}=true;
    public bool CloseToTray {get;set;}
    public bool WatchFolders {get;set;}=true;
    public bool OnlineArtwork { get; set; }
    public bool OnlineArtworkConsent { get; set; }
    internal bool ArtworkEnabled => OnlineArtwork && OnlineArtworkConsent;
    public bool OverrideAss
    {
        get; set;
    }
    public Dictionary<string, string> Shortcuts { get; set; } = new() { { "播放暂停", "Space" }, { "下一首", "Control, Right" }, { "上一首", "Control, Left" }, { "前进5秒", "Right" }, { "后退5秒", "Left" }, { "全屏", "F11" } };
    // Optional update check (off by default); see UpdateCheck.cs.
    public bool CheckUpdates { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
}
public sealed partial class Store : IDisposable
{
    static SqliteConnection Connect(string file, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        // The caller also measures this call: work before this method body (for
        // example first-entry preparation) is not included in this inner scope.
        using var measure = UiPerformance.Measure("sqlite_connect_body");
        SqliteConnectionStringBuilder builder;
        using (UiPerformance.Measure("sqlite_connection_string_builder"))
            builder = new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false };
        string connectionString;
        using (UiPerformance.Measure("sqlite_connection_string_serialize")) connectionString = builder.ToString();
        using (UiPerformance.Measure("sqlite_connection_constructor")) return new SqliteConnection(connectionString);
    }
    public readonly string DirectoryPath;
    readonly SqliteConnection db;
    readonly object gate = new();
    sealed record StoredRow(long Stamp, BrowseFields View, byte[]? MutableBody);
    readonly Dictionary<string, StoredRow> persisted = new(StringComparer.Ordinal);
    string? persistedState;
    bool disposed;
    // Playback checkpoints write the full settings/queue JSON at most this
    // often; the 10 s position goes to a small side file instead (A5).
    static readonly TimeSpan StateCheckpointInterval = TimeSpan.FromSeconds(60);
    long lastStateWrite;
    // A background operation changed State references but left serializing
    // State to the UI thread (A4). The next UI-side save writes it.
    volatile bool stateDirty;
    SavedPositions? lastPositions;
    internal const string PositionFileName = "playback-position.json";
    // Rows that could not be read at startup were moved out of the database
    // into this file instead of blocking startup (D5).
    public int QuarantinedRecords { get; private set; }
    public string? QuarantineFile { get; private set; }
    int revision, searchRevision;
    public int Revision => Volatile.Read(ref revision);
    internal int SearchRevision => Volatile.Read(ref searchRevision);
    readonly record struct SearchFields(string Title, string Artist, string AlbumArtist, string Album, string Category, string Path, bool Visible);
    readonly record struct BrowseFields(SearchFields Search, string Kind, string Cue, uint Disc, uint Track, uint Year, double Duration, string Cover, string Watch,
        bool Favorite, bool CueMissing, string Format, DateTime Modified, DateTime Added, DateTime? LastPlayed)
    {
        public static BrowseFields From(Media m) => new(new(m.Title, m.Artist, m.AlbumArtist, m.Album, m.Category, m.Path, m.InLibrary),
            m.Kind, m.Cue, m.Disc, m.Track, m.Year, m.Duration, m.CoverPath, m.Watch, m.Favorite, m.CueTrackMissing, m.FormatNote,
            m.ModifiedUtc, m.Added, m.LastPlayed);
    }
    private List<Media> items = []; public List<Media> Media
    {
        get
        {
            lock (gate)
                return items.ToList();
        }
    }
    public AppState State { get; private set; } = new();
    internal bool MatchesCue(Media item, string path, string cue, double start, double? end)
    {
        lock (gate)
            return !item.CueTrackMissing && item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
                && item.Cue.Equals(cue, StringComparison.OrdinalIgnoreCase) && item.Start == start && item.End == end;
    }
    public Store(string path)
    {
        using var measure = UiPerformance.Measure("store_open");
        DirectoryPath = path;
        using (UiPerformance.Measure("store_data_directory")) Directory.CreateDirectory(path);
        using (UiPerformance.Measure("store_cache_directory")) Directory.CreateDirectory(System.IO.Path.Combine(path, "cache"));
        Diagnostics.TraceUi(path, "SQLite connect begin");
        using (UiPerformance.Measure("store_connect_call")) db = Connect(System.IO.Path.Combine(path, "library.db"));
        Diagnostics.TraceUi(path, "SQLite connect end");
        try
        {
            using (UiPerformance.Measure("store_sqlite_open")) db.Open();
            Diagnostics.TraceUi(path, "SQLite open end");
            int version;
            using (UiPerformance.Measure("store_version_check")) version = SchemaVersion;
            if (version > 2)
                throw new InvalidDataException("媒体库由更新版本创建，请用更新版本打开。");
            using (UiPerformance.Measure("store_schema"))
            {
                Exec("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; CREATE TABLE IF NOT EXISTS media(id TEXT PRIMARY KEY,identity TEXT UNIQUE NOT NULL,body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS state(id INTEGER PRIMARY KEY CHECK(id=1),body TEXT NOT NULL);");
                if (version < 2) Migrate();
            }
            using (UiPerformance.Measure("store_load")) Load();
        }
        catch { db.Dispose(); throw; }
    }
    void Exec(string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }
    object Scalar(string sql)
    {
        lock (gate)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar()!;
        }
    }
    public int SchemaVersion => Convert.ToInt32(Scalar("PRAGMA user_version"));
    public string SQLiteVersion => (string)Scalar("SELECT sqlite_version()");
    void Migrate()
    {
        using var tx = db.BeginTransaction();
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "CREATE TABLE IF NOT EXISTS migration_history(version INTEGER PRIMARY KEY,applied_utc TEXT NOT NULL);CREATE INDEX IF NOT EXISTS media_kind ON media(json_extract(body,'$.Kind'));INSERT OR IGNORE INTO migration_history VALUES(2,strftime('%Y-%m-%dT%H:%M:%fZ','now'));PRAGMA user_version=2;";
        c.ExecuteNonQuery();
        tx.Commit();
    }
    // Legacy library rows may contain null instead of an omitted optional
    // string. Keep the model initializer in that case. Imports stay strict,
    // and unknown fields (including nulls) still round-trip as JsonElement.
    static readonly JsonSerializerOptions libraryRead = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { type =>
            {
                foreach (var field in type.Properties)
                    if (field.PropertyType == typeof(string) && field.Set is { } set)
                        field.Set = (target, value) =>
                        {
                            if (value != null) set(target, value);
                            else if (target is Media media) media.DefaultedString = true;
                        };
            } }
        }
    };

    sealed record QuarantinedRow(string Table, string Id, string Identity, string Body, string Error);

    void Load()
    {
        Scanner.ForgetCueScans(this);
        QuarantineFile = null;
        QuarantinedRecords = 0;
        State = new();
        items = [];
        persisted.Clear();
        bool utf8 = (string)Scalar("PRAGMA encoding") == "UTF-8";
        persistedState = null;
        stateDirty = false;
        var quarantine = new List<QuarantinedRow>();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT id,identity,body FROM media";
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                string rowId = r.IsDBNull(0) ? "" : r.GetString(0);
                byte[] json = r.IsDBNull(2) ? [] : utf8 ? r.GetFieldValue<byte[]>(2) : Encoding.UTF8.GetBytes(r.GetString(2));
                Media m;
                try
                {
                    m = JsonSerializer.Deserialize<Media>(json, libraryRead) ?? throw new InvalidDataException("媒体记录为空。");
                    if (!SafeValues.IsMediaId(m.Id) || m.Id != rowId) throw new InvalidDataException("媒体记录编号无效。");
                    if (m.Kind is not ("video" or "music") || !ValidPath(m.Path) || !ValidPath(m.Cue, true)
                        || !ValidPath(m.CueDeclaredPath, true)) throw new InvalidDataException("媒体记录路径无效。");
                    _ = Path.GetFullPath(m.Path);
                    if (m.CueDeclaredPath.Length != 0) _ = Path.GetFullPath(m.CueDeclaredPath);
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or NotSupportedException or ArgumentException or PathTooLongException)
                {
                    quarantine.Add(new("media", rowId, r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), error.Message));
                    continue;
                }
                bool normalized = NormalizeLoaded(m);
                items.Add(m);
                // A normalized record is rewritten by the next save.
                persisted[m.Id] = new(normalized ? -1 : m.EditStamp, BrowseFields.From(m), m.HasMutableData ? json : null);
            }
        }
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT body FROM state WHERE id=1";
            if (c.ExecuteScalar() is string s)
            {
                try
                {
                    State = JsonSerializer.Deserialize<AppState>(s, libraryRead) ?? throw new InvalidDataException("媒体库设置为空。");
                    if (State.Roots == null || State.Lists == null || State.Music == null || State.Video == null || State.Shortcuts == null
                        || State.Music.Queue == null || State.Video.Queue == null || State.Music.History == null || State.Video.History == null)
                        throw new InvalidDataException("媒体库设置不完整。");
                    State.Roots.RemoveAll(root => root == null || !ValidPath(root.Path));
                    foreach (string key in State.Shortcuts.Where(pair => pair.Value == null).Select(pair => pair.Key).ToList())
                        State.Shortcuts.Remove(key);
                    persistedState = s;
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or NotSupportedException)
                {
                    quarantine.Add(new("state", "1", "", s, error.Message));
                    State = new();
                }
            }
        }
        if (quarantine.Count > 0) Quarantine(quarantine);
        // Checkpoint indexes refer to the stored queue, before pruning invalid entries.
        ApplySavedPositions();
        RebuildIndexes();
        stateDirty = State.PruneReferences((id, video) => byId.TryGetValue(id, out int row) && (items[row].Kind == "video") == video) > 0;
        Interlocked.Increment(ref revision);
        Interlocked.Increment(ref searchRevision);
    }

    // Values that reach playback options are made safe in memory, whatever
    // wrote the database (an older build that restored a crafted backup).
    static bool NormalizeLoaded(Media m)
    {
        bool changed = m.DefaultedString || m.ExternalSubtitles == null || m.Bookmarks == null;
        if (m.MusicOrigin is { } credit && !credit.Valid()) { m.MusicOrigin = null; changed = true; }
        if (!SafeValues.IsCodepage(m.SubCodepage)) { m.SubCodepage = "auto"; changed = true; }
        if (!SafeValues.IsTrackChoice(m.Audio)) { m.Audio = "auto"; changed = true; }
        if (!SafeValues.IsTrackChoice(m.Subtitle)) { m.Subtitle = "auto"; changed = true; }
        if (m.AudioHint != null && !m.AudioHint.ValidFor(m.Audio)) { m.AudioHint = null; changed = true; }
        if (m.SubtitleHint != null && !m.SubtitleHint.ValidFor(m.Subtitle)) { m.SubtitleHint = null; changed = true; }
        m.ExternalSubtitles ??= [];
        changed |= m.ExternalSubtitles.RemoveAll(string.IsNullOrEmpty) != 0;
        changed |= m.HeldSubtitles?.RemoveAll(string.IsNullOrEmpty) > 0;
        m.Bookmarks ??= [];
        // A CUE parsed by an older build could point its FILE at a share.
        if (!m.NetworkHold && m.Cue.Length != 0 && m.CueDeclaredPath.Length == 0 && SafeValues.IsNetworkPath(m.Path) && !SafeValues.IsNetworkPath(m.Cue))
        { m.NetworkHold = true; changed = true; }
        return changed;
    }

    // Unreadable rows leave the database (so they cannot collide with a new
    // scan) only after their exact text was saved next to the library.
    void Quarantine(List<QuarantinedRow> rows)
    {
        string folder = System.IO.Path.Combine(DirectoryPath, "quarantine");
        string file = System.IO.Path.Combine(folder, $"library-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
        try
        {
            Directory.CreateDirectory(folder);
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, rows, new JsonSerializerOptions { WriteIndented = true });
            stream.Flush(flushToDisk: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A fallback state would overwrite the original on the next save.
            throw new InvalidDataException("无法留存异常记录，已停止打开媒体库。", error);
        }
        using (var tx = db.BeginTransaction())
        {
            using var remove = db.CreateCommand();
            remove.Transaction = tx;
            remove.CommandText = "DELETE FROM media WHERE id=$id";
            var id = remove.Parameters.Add("$id", SqliteType.Text);
            foreach (var row in rows.Where(row => row.Table == "media")) { id.Value = row.Id; remove.ExecuteNonQuery(); }
            tx.Commit();
        }
        QuarantinedRecords = rows.Count;
        QuarantineFile = file;
        Diagnostics.Log(DirectoryPath, new InvalidDataException($"{rows.Count} unreadable library row(s) were moved to {file}."));
    }

    // Use with the startup failure screen: how to get back to a working library.
    public static string RecoveryHint(string dataDirectory)
    {
        string? snapshot = null;
        try
        {
            // Automatic copies written before a restore or a library reset are the newest known-good libraries.
            snapshot = Directory.EnumerateFiles(dataDirectory, "before-*.db")
                .Where(path => Path.GetFileName(path).StartsWith("before-restore-", StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(path).StartsWith("before-reset-", StringComparison.OrdinalIgnoreCase))
                .Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc).Select(file => file.Name).FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        return "1. 点“打开数据文件夹”，把其中的 library.db（以及同名的 -wal、-shm 文件）移到别处保存。\n"
            + "2. 重新打开 HARMOVUE，会新建一个空的媒体库。\n"
            + "3. 在“设置 → 数据 → 备份与恢复”里点“恢复备份”，选择你导出过的 .db 备份"
            + (snapshot == null ? "。" : "，或数据文件夹里自动保留的 " + snapshot + "。") + "\n\n"
            + "数据文件夹：" + dataDirectory;
    }

    public void Save()
    {
        using var measure = UiPerformance.Measure("store_save", count: items.Count);
        lock (gate)
            SaveCore(items);
    }
    // Playback only mutates the active record and the two session states. Broad
    // user edits, backup and shutdown retain the full-library Save boundary;
    // scanner batches persist their affected records in Upsert below.
    public void SavePlayback(Media? current) => SavePlaybackBatch(current == null ? [] : [current]);
    // A known single-record edit need not serialize the entire library. State
    // (lists/settings/sessions) is committed in the same transaction as before.
    public void SaveMetadata(Media media) => SaveWithState([media]);
    // User-initiated edits have an all-or-nothing contract. A rejected edit
    // must not be persisted by the next playback checkpoint or on shutdown.
    internal void EditMedia(Media media, Action<Media> apply, bool syncPosition = false)
    {
        lock (gate)
        {
            EnsureIndexes();
            if (!ContainsRecord(media)) throw new InvalidOperationException("这条媒体记录已不在当前资料库中。");
            var edited = media.Snapshot();
            edited.Bookmarks = [.. media.Bookmarks];
            edited.ExternalSubtitles = [.. media.ExternalSubtitles];
            if (media.HeldSubtitles != null) edited.HeldSubtitles = [.. media.HeldSubtitles];
            if (media.Extra != null) edited.Extra = new(media.Extra);
            if (media.DownloadedLyrics is { Extra: { } extra } lyrics) edited.DownloadedLyrics = lyrics with { Extra = new(extra) };
            apply(edited);
            CommitEdits([new(media, edited, null)], syncPosition ? media : null);
        }
    }

    public void SetWatchState(Media media, string state)
    {
        if (media.Kind != "video" || state is not ("未看" or "未看完" or "已看")) throw new ArgumentException("无效的观看状态");
        EditMedia(media, m => { m.Watch = state; m.WatchManual = true; });
    }

    public void ResumeAutomaticWatchState(Media media) => EditMedia(media, m =>
    {
        m.WatchManual = false;
        m.Watch = m.Duration > 0 && m.WatchedSeconds >= m.Duration * .9 ? "已看" : m.Position > 1 ? "未看完" : "未看";
    });

    public void ResetVideoProgress(Media media) => EditMedia(media, m =>
    {
        m.Position = m.WatchedSeconds = 0;
        m.Watch = "未看"; m.WatchManual = false;
    }, syncPosition: true);

    // List commands run on the UI owner of State. Keep the same object for
    // dialogs and the same occurrence order after a rejected transaction.
    internal void AddList(MediaList list) => ChangeState(() => State.Lists.Add(list), () => State.Lists.Remove(list));

    internal void RemoveList(MediaList list)
    {
        int index = State.Lists.IndexOf(list);
        if (index >= 0) ChangeState(() => State.Lists.RemoveAt(index), () => State.Lists.Insert(index, list));
    }

    internal void EditList(MediaList list, Action<MediaList> edit)
    {
        if (!State.Lists.Contains(list)) throw new InvalidOperationException("这份列表已不在当前资料库中。");
        var snapshot = (list.Name, list.Items, list.Video, list.Extra);
        ChangeState(() =>
        {
            list.Items = [.. list.Items];
            if (list.Extra != null) list.Extra = new(list.Extra);
            edit(list);
        }, () => (list.Name, list.Items, list.Video, list.Extra) = snapshot);
    }

    void ChangeState(Action change, Action undo)
    {
        lock (gate)
        {
            try { change(); SaveCore([]); }
            catch { undo(); throw; }
        }
    }

    public void SaveState() => SaveWithState([]);
    void SaveWithState(IEnumerable<Media> records)
    {
        var changed = records.Distinct().ToArray();
        lock (gate)
        {
            EnsureIndexes();
            SaveCore(changed.Where(ContainsRecord));
        }
    }
    // The periodic playback checkpoint (every 10 s from the UI timer). It
    // writes the touched media rows and the session positions; the complete
    // settings/queue/playlist JSON only when a background change asked for it
    // or once a minute, so a 20 000-item queue is not rewritten every 10 s.
    internal void SavePlaybackBatch(IEnumerable<Media> records)
    {
        var changed = records.Distinct().ToArray();
        using var measure = UiPerformance.Measure("store_checkpoint", count: changed.Length);
        lock (gate)
        {
            EnsureIndexes();
            bool withState = stateDirty || Environment.TickCount64 - Volatile.Read(ref lastStateWrite) >= StateCheckpointInterval.TotalMilliseconds;
            SaveCore(changed.Where(ContainsRecord), includeState: withState);
            if (!withState) SavePositions();
        }
    }

    sealed record SavedPosition(string Id, int Index, double Position);
    sealed record SavedPositions(SavedPosition? Music, SavedPosition? Video, Guid Revision = default);
    SavedPositions Positions() => new(PositionOf(State.Music), PositionOf(State.Video), State.PositionRevision);

    static SavedPosition? PositionOf(Session session) =>
        session.Index >= 0 && session.Index < session.Queue.Count ? new(session.Queue[session.Index], session.Index, session.Position) : null;

    // Small, atomic side file. Called on the thread that owns State (UI).
    void SavePositions()
    {
        var current = Positions();
        if (lastPositions == current) return;
        string file = System.IO.Path.Combine(DirectoryPath, PositionFileName), temporary = file + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(current));
            File.Move(temporary, file, overwrite: true);
            lastPositions = current;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best effort: the full state still carries a recent position.
            lastPositions = null;
            // Never leave an older position that would override a newer state row.
            foreach (string stale in new[] { temporary, file })
                try { File.Delete(stale); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    // A process may die between SQLite COMMIT and the side-file rename.
    // Legacy rows and side files share Guid.Empty until the first full save.
    void ApplySavedPositions()
    {
        lastPositions = null;
        string file = System.IO.Path.Combine(DirectoryPath, PositionFileName);
        try
        {
            if (!File.Exists(file)) return;
            var saved = JsonSerializer.Deserialize<SavedPositions>(File.ReadAllBytes(file));
            if (saved == null || saved.Revision != State.PositionRevision) return;
            Apply(State.Music, saved.Music); Apply(State.Video, saved.Video);
            lastPositions = saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        static void Apply(Session session, SavedPosition? saved)
        {
            if (saved == null || !double.IsFinite(saved.Position) || saved.Position < 0) return;
            if (PositionOf(session) is { } current && current.Index == saved.Index && current.Id == saved.Id) session.Position = saved.Position;
        }
    }

    void DeleteSavedPositions()
    {
        lastPositions = null;
        try { File.Delete(System.IO.Path.Combine(DirectoryPath, PositionFileName)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    void SaveCore(IEnumerable<Media> records, bool includeState = true, IReadOnlyCollection<string>? removedIds = null)
    {
        bool removing = removedIds is { Count: > 0 };
        EnsureIndexes();
        var changed = new Dictionary<string, (string Key, byte[] Body, StoredRow Row)>(StringComparer.Ordinal);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        foreach (var m in records)
        {
            long edit = m.EditStamp;
            bool mutable = m.HasMutableData;
            if (persisted.TryGetValue(m.Id, out var old) && edit == old.Stamp && !mutable && old.MutableBody == null) continue;
            buffer.ResetWrittenCount();
            writer.Reset(buffer);
            JsonSerializer.Serialize(writer, m);
            if (old?.MutableBody is { } saved && buffer.WrittenSpan.SequenceEqual(saved)) continue;
            var bytes = buffer.WrittenSpan.ToArray();
            changed[m.Id] = (m.Key, bytes, new(edit, BrowseFields.From(m), mutable ? bytes : null));
        }

        var stamp = includeState ? State.PositionRevision : Guid.Empty;
        if (includeState && (stamp == Guid.Empty || lastPositions != Positions())) stamp = Guid.NewGuid();
        string? state = includeState ? State.Serialize(stamp) : null;
        if (state == persistedState) state = null;
        if (changed.Count != 0 || state != null || removing)
            CommitRows(db, changed.Select(pair => (pair.Key, pair.Value.Key, Encoding.UTF8.GetString(pair.Value.Body))), state, removedIds);

        // Advance all snapshots only after a successful commit.
        bool browseChanged = removing, searchChanged = removing;
        if (removing) foreach (string id in removedIds!) persisted.Remove(id);
        foreach (var (id, update) in changed)
        {
            persisted.TryGetValue(id, out var old);
            browseChanged |= old == null || old.View != update.Row.View;
            searchChanged |= old == null || old.View.Search != update.Row.View.Search;
            persisted[id] = update.Row;
            if (byId.TryGetValue(id, out int row)) UpdateIndex(row);
        }
        if (state != null) { persistedState = state; State.PositionRevision = stamp; }
        if (includeState) { Volatile.Write(ref lastStateWrite, Environment.TickCount64); stateDirty = false; SavePositions(); }
        if (browseChanged) Interlocked.Increment(ref revision);
        if (searchChanged) Interlocked.Increment(ref searchRevision);
    }

    static void CommitRows(SqliteConnection db, IEnumerable<(string Id, string Key, string Body)> rows, string? state, IReadOnlyCollection<string>? removed = null)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        if (removed is { Count: > 0 })
        {
            cmd.CommandText = "DELETE FROM media WHERE id=$id";
            foreach (string item in removed) { id.Value = item; cmd.ExecuteNonQuery(); }
        }
        cmd.CommandText = "INSERT INTO media VALUES($id,$key,$body) ON CONFLICT(id) DO UPDATE SET identity=$key,body=$body";
        var key = cmd.Parameters.Add("$key", SqliteType.Text);
        var body = cmd.Parameters.Add("$body", SqliteType.Text);
        foreach (var row in rows)
        {
            id.Value = row.Id; key.Value = row.Key; body.Value = row.Body;
            cmd.ExecuteNonQuery();
        }
        if (state != null)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT INTO state VALUES(1,$body) ON CONFLICT(id) DO UPDATE SET body=$body";
            cmd.Parameters.AddWithValue("$body", state);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public void Upsert(IEnumerable<Media> entries) => UpsertCore(entries, null);

    // A successfully parsed, non-empty CUE is one reconciliation boundary.
    // Missing tracks retain IDs and user data, but cannot be played as online.
    public void UpsertCue(string cue, IEnumerable<Media> entries)
    {
        string full = System.IO.Path.GetFullPath(cue);
        var batch = entries.ToArray();
        if (batch.Length == 0 || batch.Any(m => !m.Cue.Equals(full, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("CUE 解析结果不完整，未更改已有曲目。");
        UpsertCore(batch, full);
    }

    // Resolve IDs after matching the incoming paths. A scanner may have
    // inserted a row while the playlist was still being read on a worker.
    internal List<MediaList> ImportPlaylist(string name, List<Media> entries)
    {
        var result = new List<MediaList>();
        UpsertCore(entries.DistinctBy(m => m.Path, StringComparer.OrdinalIgnoreCase), null, () =>
        {
            var music = new MediaList { Name = name };
            var video = new MediaList { Name = name, Video = true };
            foreach (var media in ResolveMedia(entries))
                (media.Kind == "video" ? video : music).Items.Add(media.Id);
            if (music.Items.Count > 0) result.Add(music);
            if (video.Items.Count > 0) result.Add(video);
            if (result.Count == 2) { music.Name += " · 音乐"; video.Name += " · 视频"; }
            State.Lists.AddRange(result);
        });
        return result;
    }

    void UpsertCore(IEnumerable<Media> entries, string? cue, Action? appendLists = null)
    {
        lock (gate)
        {
            var batch = entries.ToArray();
            if (batch.Length == 0) return;
            int originalCount = items.Count;
            int listCount = appendLists == null ? 0 : State.Lists.Count;
            Session? reset = null;
            double previousPosition = 0;
            var snapshots = new Dictionary<int, Media>();
            void Remember(int index)
            {
                if (index < originalCount && !snapshots.ContainsKey(index)) snapshots.Add(index, items[index].Snapshot());
            }
            try
            {
            // Indexes are maintained as records change. A thirty-row scan
            // batch must not rebuild dictionaries for the entire library.
            EnsureIndexes();
            var affected = new HashSet<int>();
            for (int input = 0; input < batch.Length; input++)
            {
                var m = batch[input];
                int index = LookupRow(m, out bool useDeclaration);
                if (useDeclaration)
                {
                    // Scanner metadata follows the original FILE declaration,
                    // while the explicit user mapping remains authoritative.
                    var mapped = items[index];
                    m = m.Snapshot(); m.CueDeclaredPath = mapped.CueDeclaredPath;
                    m.Path = mapped.Path; m.SourceKey = mapped.SourceKey;
                    // The parser probed the declared source, not the mapped
                    // physical file. Its audio properties must not overwrite
                    // the known properties of the authorized physical source.
                    double total = byPlainPath.TryGetValue(mapped.Path, out var physical) ? items[physical.Min].Duration : 0;
                    if (total <= 0 && mapped.End == null) total = mapped.Duration + mapped.Start;
                    m.Duration = m.End is double end ? end - m.Start : Math.Max(0, total - m.Start);
                    m.Codec = mapped.Codec; m.FormatNote = mapped.FormatNote; m.Rate = mapped.Rate; m.Bits = mapped.Bits; m.Channels = mapped.Channels;
                    m.Width = mapped.Width; m.Height = mapped.Height; m.Size = mapped.Size; m.ModifiedUtc = mapped.ModifiedUtc;
                    batch[input] = m;
                }
                if (index < 0)
                {
                    if (!SafeValues.IsMediaId(m.Id) || byId.ContainsKey(m.Id))
                        throw new InvalidDataException("媒体记录编号无效或重复，未写入本批记录。");
                    index = items.Count;
                    items.Add(m);
                    AddIndex(index);
                }
                else
                {
                    var old = items[index];
                    if (ReferenceEquals(old, m)) continue;
                    Remember(index);
                    bool segmentChanged = old.Cue.Length != 0 && (old.Start != m.Start || old.End != m.End);
                    // A watcher can observe a completed file just before the
                    // download finishes registering its credit. A replacement
                    // file at the same path must not inherit that credit.
                    if (m.MusicOrigin != null || old.MusicOrigin != null &&
                        (m.Size != old.Size || m.ModifiedUtc != old.ModifiedUtc ||
                         m.SourceKey != null && old.SourceKey != null && m.SourceKey != old.SourceKey))
                        old.MusicOrigin = m.MusicOrigin;
                    old.ApplyScanFields(m);
                    old.CueDeclaredPath = m.CueDeclaredPath;
                    if (segmentChanged)
                    {
                        // Progress is relative to the indexed CUE segment.
                        // A changed boundary is a new timeline, while explicit
                        // user watch decisions and bookmarks remain user data.
                        old.Position = 0; old.WatchedSeconds = 0;
                        if (!old.WatchManual) old.Watch = "未看";
                        var session = old.Kind == "video" ? State.Video : State.Music;
                        if (session.Queue.ElementAtOrDefault(session.Index) == old.Id)
                        {
                            reset = session; previousPosition = session.Position; session.Position = 0;
                        }
                    }
                    UpdateIndex(index);
                }
                affected.Add(index);
            }
            if (cue != null)
            {
                var live = batch.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
                foreach (int index in byCue.GetValueOrDefault(cue).All)
                {
                    var existing = items[index];
                    bool missing = !live.Contains(existing.Key);
                    if (existing.CueTrackMissing == missing) continue;
                    Remember(index); existing.CueTrackMissing = missing; affected.Add(index);
                }
            }
            // A background scan never serializes the UI-owned session. A playlist
            // import commits on the UI thread and includes the lists atomically.
            appendLists?.Invoke();
            SaveCore(affected.Order().Select(index => items[index]), includeState: appendLists != null || reset != null);
            }
            catch
            {
                if (appendLists != null && State.Lists.Count > listCount)
                    State.Lists.RemoveRange(listCount, State.Lists.Count - listCount);
                foreach (var snapshot in snapshots)
                {
                    var item = items[snapshot.Key]; item.ApplyScanFields(snapshot.Value);
                    item.MusicOrigin = snapshot.Value.MusicOrigin;
                    item.CueDeclaredPath = snapshot.Value.CueDeclaredPath;
                    item.Position = snapshot.Value.Position; item.WatchedSeconds = snapshot.Value.WatchedSeconds; item.Watch = snapshot.Value.Watch;
                }
                if (reset != null) reset.Position = previousPosition;
                if (items.Count > originalCount) items.RemoveRange(originalCount, items.Count - originalCount);
                RebuildIndexes();
                throw;
            }
        }
    }
    public void Backup(string file)
    {
        string output = System.IO.Path.GetFullPath(file), active = System.IO.Path.Combine(DirectoryPath, "library.db");
        if (!System.IO.Path.GetExtension(output).Equals(".db", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择以 .db 结尾的备份文件。");
        if (output.Equals(active, StringComparison.OrdinalIgnoreCase)
            || File.Exists(output) && Scanner.SourceKey(output) is var key && key != Guid.Empty && key == Scanner.SourceKey(active))
            throw new IOException("请勿覆盖当前资料库，请选择其他文件。");
        AtomicOutput.Write(output, stage => { WriteBackup(stage); ValidateBackup(stage); });
    }
    void WriteBackup(string file)
    {
        lock (gate)
        {
            Save();
            using var dest = Connect(file);
            dest.Open();
            db.BackupDatabase(dest);
            // The live library uses WAL; a copied header would keep that flag,
            // and a WAL database cannot be opened from a read-only folder.
            using var journal = dest.CreateCommand();
            journal.CommandText = "PRAGMA journal_mode=DELETE";
            journal.ExecuteScalar();
        }
    }
    public void Relink(string from, string to)
    {
        lock (gate)
        {
            string destinationRoot = System.IO.Path.GetFullPath(to);
            from = System.IO.Path.GetFullPath(from).TrimEnd('\\');
            to = destinationRoot.TrimEnd('\\');
            string MovePath(string path) => path.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase) ? to + path[from.Length..] : path;
            var changes = items.Select(m => (Media: m, Before: m.Snapshot(), After: m.Snapshot())).ToArray();
            foreach (var change in changes)
            {
                change.After.Path = MovePath(change.Before.Path);
                change.After.Cue = MovePath(change.Before.Cue);
                change.After.CueDeclaredPath = MovePath(change.Before.CueDeclaredPath);
                change.After.CoverPath = MovePath(change.Before.CoverPath);
                if (change.Before.HeldCoverPath is { } cover && MovePath(cover) != cover)
                {
                    if (change.After.CoverPath.Length == 0) change.After.CoverPath = MovePath(cover);
                    change.After.HeldCoverPath = null;
                }
                // Held network subtitles inside the relocated folder are trusted again.
                var held = change.Before.HeldSubtitles ?? [];
                change.After.ExternalSubtitles = change.Before.ExternalSubtitles.Select(MovePath)
                    .Concat(held.Where(path => MovePath(path) != path).Select(MovePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var stillHeld = held.Where(path => MovePath(path) == path).ToList();
                change.After.HeldSubtitles = stillHeld.Count == 0 ? null : stillHeld;
                // The user chose the new location of this folder explicitly.
                if (change.After.Path != change.Before.Path)
                {
                    change.After.NetworkHold = false;
                    change.After.SourceKey = null;
                }
            }
            if (changes.Select(c => c.After.Key).Distinct(StringComparer.Ordinal).Count() != changes.Length)
                throw new IOException("目录迁移会产生重复的媒体记录，未更改资料库。");
            var roots = State.Roots.Where(r => System.IO.Path.GetFullPath(r.Path).TrimEnd('\\').Equals(from, StringComparison.OrdinalIgnoreCase)).Select(r => (Root: r, Original: r.Path)).ToArray();
            try
            {
                foreach (var change in changes) change.Media.CopyLocations(change.After);
                foreach (var root in roots) root.Root.Path = destinationRoot;
                SaveCore(items);
            }
            catch
            {
                foreach (var change in changes) change.Media.CopyLocations(change.Before);
                foreach (var root in roots) root.Root.Path = root.Original;
                RebuildIndexes();
                throw;
            }
        }
    }
    // Shutdown must always release the database and let the process exit,
    // even when the final save fails (disk full, Data drive removed).
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            try { SaveCore(items); }
            catch (Exception error)
            {
                SaveFailedOnClose = true;
                try { Diagnostics.Log(DirectoryPath, error); } catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { }
            }
            finally { db.Dispose(); }
        }
    }
    public bool SaveFailedOnClose { get; private set; }
}
