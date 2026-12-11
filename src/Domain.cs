// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace LocalMedia;

public sealed class Media
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Path { get; set; } = ""; public string Title { get; set; } = "";
    public string Artist { get; set; } = ""; public string Album { get; set; } = "";
    // User choices belong to persistent library data, never the evictable cache.
    public string CoverPath { get; set; } = "";
    public bool ResumeMusic { get; set; }
    public string AlbumArtist { get; set; } = ""; public uint Disc
    {
        get; set;
    }
    public uint Track
    {
        get; set;
    }
    public string Kind { get; set; } = "music"; public string Category { get; set; } = "未分类";
    public double Duration
    {
        get; set;
    }
    public double Start
    {
        get; set;
    }
    public double? End
    {
        get; set;
    }
    public string FormatNote {get;set;} = "";
    // An explicit file relocation maps a CUE declaration to a physical source
    // without rewriting the user's CUE. Empty means the declaration is Path.
    public string CueDeclaredPath { get; set; } = "";
    public string Cue { get; set; } = ""; public bool CueTrackMissing { get; set; } public string Codec { get; set; } = "未知"; public int Rate
    {
        get; set;
    }
    public int Bits
    {
        get; set;
    }
    public int Channels
    {
        get; set;
    }
    public int Width
    {
        get; set;
    }
    public int Height
    {
        get; set;
    }
    public long Size
    {
        get; set;
    }
    public DateTime ModifiedUtc
    {
        get; set;
    }
    public bool Favorite
    {
        get; set;
    }
    public double Position
    {
        get; set;
    }
    public double WatchedSeconds
    {
        get; set;
    }
    public bool WatchManual { get; set; }
    public string Watch { get; set; } = "未看"; public DateTime? LastPlayed
    {
        get; set;
    }
    public string SubCodepage {get;set;} = "auto";
    public List<string> ExternalSubtitles {get;set;} = [];
    public string Audio { get; set; } = "auto"; public string Subtitle { get; set; } = "auto";
    public double SubDelay
    {
        get; set;
    }
    public double AudioDelay
    {
        get; set;
    }
    public List<double> Bookmarks { get; set; } = [];
    public DateTime Added { get; set; } = DateTime.UtcNow;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool VideoFileMissing { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SavedLyrics? DownloadedLyrics { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LyricsDelayMilliseconds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint Year { get; set; }
    // A restored backup named a network (UNC) location for this record. It is
    // kept, but nothing probes or scans it until the user adds or enables a
    // media folder that contains it, or relocates the file.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NetworkHold { get; set; }
    // Manual subtitle files on a network share named by a restored backup.
    // Kept here, not loaded, until the user adds or enables a media folder
    // that contains them (or relocates that folder).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HeldSubtitles { get; set; }
    // Fields written by a newer HARMOVUE survive a save by this version.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    [JsonIgnore] public bool InLibrary => Kind != "video" || !VideoFileMissing;
    // Derived values are evaluated when needed, never while persisting a record.
    // In particular, saving playback progress must not probe every media drive.
    [JsonIgnore] public bool Online => !NetworkHold && !CueTrackMissing && File.Exists(Path) && (Cue.Length == 0 || File.Exists(Cue));
    [JsonIgnore] public string Key => System.IO.Path.GetFullPath(Path).ToUpperInvariant() + "|" + Cue.ToUpperInvariant() + "|" + Track;
    [JsonIgnore] public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    string? sortedTitle, sortedAlbum, titleKey, albumKey;
    [JsonIgnore] public string NaturalTitle => sortedTitle == Title ? titleKey! : titleKey = Scanner.Natural(sortedTitle = Title);
    [JsonIgnore] public string NaturalAlbum => sortedAlbum == Album ? albumKey! : albumKey = Scanner.Natural(sortedAlbum = Album);
    public override string ToString() => Title;
    internal Media Snapshot() => (Media)MemberwiseClone();

    // Scanner-owned fields only: user choices and playback state stay on the
    // existing object, including when a failed batch is rolled back in memory.
    internal void ApplyScanFields(Media source)
    {
        Title = source.Title; Artist = source.Artist; Album = source.Album;
        AlbumArtist = source.AlbumArtist; Disc = source.Disc; Track = source.Track; Year = source.Year;
        Duration = source.Duration; Start = source.Start; End = source.End;
        Codec = source.Codec; FormatNote = source.FormatNote; Kind = source.Kind;
        Rate = source.Rate; Bits = source.Bits; Channels = source.Channels;
        Width = source.Width; Height = source.Height; Size = source.Size;
        ModifiedUtc = source.ModifiedUtc; CueTrackMissing = source.CueTrackMissing;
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
    public List<string> Queue { get; set; } = []; public int Index
    {
        get; set;
    }
    public double Position
    {
        get; set;
    }
    public List<int> History { get; set; } = []; public double Speed { get; set; } = 1;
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
public static class SafeValues
{
    static readonly Regex codepage = new("^[A-Za-z0-9][A-Za-z0-9_.\\-]{0,31}$", RegexOptions.CultureInvariant);
    static readonly Regex languages = new("^[A-Za-z0-9_\\-]{1,16}( *, *[A-Za-z0-9_\\-]{1,16}){0,31}$", RegexOptions.CultureInvariant);

    // Every record HARMOVUE creates uses Guid.ToString("N"). Accept the hyphenated
    // form too; both contain only hex digits and '-' and are safe in file names.
    public static bool IsMediaId(string? value) =>
        value != null && (Guid.TryParseExact(value, "N", out _) || Guid.TryParseExact(value, "D", out _));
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
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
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
    public readonly string DirectoryPath; readonly SqliteConnection db; readonly object gate = new(); readonly Dictionary<string, string> persisted = [];
    string? persistedState;
    bool disposed;
    // Playback checkpoints write the full settings/queue JSON at most this
    // often; the 10 s position goes to a small side file instead (A5).
    static readonly TimeSpan StateCheckpointInterval = TimeSpan.FromSeconds(60);
    long lastStateWrite;
    // A background operation changed State references but left serializing
    // State to the UI thread (A4). The next UI-side save writes it.
    volatile bool stateDirty;
    (string? MusicId, int MusicIndex, double Music, string? VideoId, int VideoIndex, double Video)? lastPositions;
    internal const string PositionFileName = "playback-position.json";
    // Rows that could not be read at startup were moved out of the database
    // into this file instead of blocking startup (D5).
    public int QuarantinedRecords { get; private set; }
    public string? QuarantineFile { get; private set; }
    int revision, searchRevision;
    public int Revision => Volatile.Read(ref revision);
    internal int SearchRevision => Volatile.Read(ref searchRevision);
    readonly Dictionary<string, BrowseFields> persistedBrowseFields = new(StringComparer.Ordinal);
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
        using (UiPerformance.Measure("store_sqlite_open")) db.Open();
        Diagnostics.TraceUi(path, "SQLite open end");
        using (UiPerformance.Measure("store_version_check"))
        using (var version = db.CreateCommand())
        {
            version.CommandText = "PRAGMA user_version";
            if (Convert.ToInt32(version.ExecuteScalar()) > 2)
                throw new InvalidDataException("数据库由更新版本创建，请用更新版本打开；未修改原数据库。");
        }
        using (UiPerformance.Measure("store_schema"))
        {
            Exec("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; CREATE TABLE IF NOT EXISTS media(id TEXT PRIMARY KEY,identity TEXT UNIQUE NOT NULL,body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS state(id INTEGER PRIMARY KEY CHECK(id=1),body TEXT NOT NULL);");
            Migrate();
        }
        using (UiPerformance.Measure("store_load")) Load();
    }
    void Exec(string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }
    public int SchemaVersion {get{lock(gate){using var c=db.CreateCommand();c.CommandText="PRAGMA user_version";return Convert.ToInt32(c.ExecuteScalar());}}}
    public string SQLiteVersion {get{lock(gate){using var c=db.CreateCommand();c.CommandText="SELECT sqlite_version()";return (string)c.ExecuteScalar()!;}}}
    void Migrate()
    {
        using var check = db.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        int version = Convert.ToInt32(check.ExecuteScalar());
        if (version >= 2)
            return;
        using var tx = db.BeginTransaction();
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "CREATE TABLE IF NOT EXISTS migration_history(version INTEGER PRIMARY KEY,applied_utc TEXT NOT NULL);CREATE INDEX IF NOT EXISTS media_kind ON media(json_extract(body,'$.Kind'));INSERT OR IGNORE INTO migration_history VALUES(2,strftime('%Y-%m-%dT%H:%M:%fZ','now'));PRAGMA user_version=2;";
        c.ExecuteNonQuery();
        tx.Commit();
    }
    sealed record QuarantinedRow(string Table, string Id, string Identity, string Body, string Error);

    void Load()
    {
        Scanner.ForgetCueScans(this);
        State = new();
        items = [];
        persisted.Clear();
        persistedBrowseFields.Clear();
        persistedState = null;
        stateDirty = false;
        var quarantine = new List<QuarantinedRow>();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT id,identity,body FROM media";
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                string rowId = r.IsDBNull(0) ? "" : r.GetString(0), identity = r.IsDBNull(1) ? "" : r.GetString(1), json = r.IsDBNull(2) ? "" : r.GetString(2);
                Media m;
                try
                {
                    m = JsonSerializer.Deserialize<Media>(json) ?? throw new InvalidDataException("媒体记录为空。");
                    if (!SafeValues.IsMediaId(m.Id) || m.Id != rowId) throw new InvalidDataException("媒体记录编号无效。");
                    // Key resolves the path; an unusable path cannot be indexed.
                    if (string.IsNullOrEmpty(m.Path) || m.Key.Length == 0) throw new InvalidDataException("媒体记录路径无效。");
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or NotSupportedException or ArgumentException or PathTooLongException)
                {
                    quarantine.Add(new("media", rowId, identity, json, error.Message));
                    continue;
                }
                bool normalized = NormalizeLoaded(m);
                items.Add(m);
                // A normalized record is rewritten by the next save.
                persisted[m.Id] = normalized ? "" : json;
                persistedBrowseFields[m.Id] = BrowseFields.From(m);
            }
        }
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT body FROM state WHERE id=1";
            if (c.ExecuteScalar() is string s)
            {
                try
                {
                    State = JsonSerializer.Deserialize<AppState>(s) ?? throw new InvalidDataException("媒体库设置为空。");
                    if (State.Roots == null || State.Lists == null || State.Music == null || State.Video == null || State.Shortcuts == null
                        || State.Music.Queue == null || State.Video.Queue == null || State.Music.History == null || State.Video.History == null)
                        throw new InvalidDataException("媒体库设置不完整。");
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
        if (RepairReferences()) stateDirty = true;
        ApplySavedPositions();
        RebuildIndexes();
        Interlocked.Increment(ref revision);
        Interlocked.Increment(ref searchRevision);
    }

    // Values that reach playback options are made safe in memory, whatever
    // wrote the database (an older build that restored a crafted backup).
    static bool NormalizeLoaded(Media m)
    {
        bool changed = false;
        if (!SafeValues.IsCodepage(m.SubCodepage)) { m.SubCodepage = "auto"; changed = true; }
        if (!SafeValues.IsTrackChoice(m.Audio)) { m.Audio = "auto"; changed = true; }
        if (!SafeValues.IsTrackChoice(m.Subtitle)) { m.Subtitle = "auto"; changed = true; }
        m.ExternalSubtitles ??= [];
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
            File.WriteAllText(file, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Could not keep a copy: leave the rows untouched in the database.
            Diagnostics.Log(DirectoryPath, error);
            QuarantinedRecords = rows.Count;
            return;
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

    // Lists and queues may only name records that exist. Missing ids can
    // remain after a quarantine or an interrupted background merge.
    bool RepairReferences()
    {
        var known = items.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        bool changed = false;
        foreach (var list in State.Lists.Where(list => list != null))
        {
            list.Items ??= [];
            changed |= list.Items.RemoveAll(id => id == null || !known.Contains(id)) > 0;
        }
        changed |= State.Lists.RemoveAll(list => list == null) > 0;
        foreach (var session in new[] { State.Music, State.Video })
        {
            if (session.Queue.All(id => id != null && known.Contains(id))
                && session.History.All(index => index >= 0 && index < session.Queue.Count)
                && (session.Queue.Count == 0 ? session.Index == 0 : session.Index >= 0 && session.Index < session.Queue.Count)) continue;
            string? current = session.Index >= 0 && session.Index < session.Queue.Count ? session.Queue[session.Index] : null;
            int before = session.Queue.Take(Math.Clamp(session.Index, 0, session.Queue.Count)).Count(id => id != null && known.Contains(id));
            session.Queue.RemoveAll(id => id == null || !known.Contains(id));
            if (current == null || !known.Contains(current)) session.Position = 0;
            session.Index = session.Queue.Count == 0 ? 0 : Math.Min(before, session.Queue.Count - 1);
            session.History.Clear();
            changed = true;
        }
        return changed;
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
    public void SetWatchState(Media media, string state)
    {
        if (media.Kind != "video" || state is not ("未看" or "未看完" or "已看")) throw new ArgumentException("无效的观看状态");
        media.Watch = state;
        media.WatchManual = true;
        SaveMetadata(media);
    }
    public void ResumeAutomaticWatchState(Media media)
    {
        media.WatchManual = false;
        media.Watch = media.Duration > 0 && media.WatchedSeconds >= media.Duration * .9 ? "已看" : media.Position > 1 ? "未看完" : "未看";
        SaveMetadata(media);
    }
    public void ResetVideoProgress(Media media)
    {
        media.Position = 0;
        media.WatchedSeconds = 0;
        media.Watch = "未看";
        media.WatchManual = false;
        if (State.Video.Queue.ElementAtOrDefault(State.Video.Index) == media.Id) State.Video.Position = 0;
        SaveMetadata(media);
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
    sealed record SavedPositions(SavedPosition? Music, SavedPosition? Video);

    static SavedPosition? PositionOf(Session session) =>
        session.Index >= 0 && session.Index < session.Queue.Count ? new(session.Queue[session.Index], session.Index, session.Position) : null;

    // Small, atomic side file. Called on the thread that owns State (UI).
    void SavePositions()
    {
        var music = PositionOf(State.Music); var video = PositionOf(State.Video);
        var current = (music?.Id, music?.Index ?? -1, music?.Position ?? 0, video?.Id, video?.Index ?? -1, video?.Position ?? 0);
        if (lastPositions == current) return;
        string file = System.IO.Path.Combine(DirectoryPath, PositionFileName), temporary = file + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new SavedPositions(music, video)));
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

    // The side file is written at least as recently as the state row, so a
    // position for the same queue occurrence is the newest one.
    void ApplySavedPositions()
    {
        lastPositions = null;
        string file = System.IO.Path.Combine(DirectoryPath, PositionFileName);
        try
        {
            if (!File.Exists(file)) return;
            var saved = JsonSerializer.Deserialize<SavedPositions>(File.ReadAllBytes(file));
            Apply(State.Music, saved?.Music); Apply(State.Video, saved?.Video);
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
        var changed = new Dictionary<string, (string Key, string Json, BrowseFields View)>();
        foreach (var m in records)
        {
            string json = JsonSerializer.Serialize(m);
            if (!persisted.TryGetValue(m.Id, out var old) || old != json)
                changed[m.Id] = (m.Key, json, BrowseFields.From(m));
        }
        string? state = includeState ? JsonSerializer.Serialize(State) : null;
        bool stateChanged = includeState && state != persistedState;
        if (changed.Count == 0 && !stateChanged && !removing)
        {
            if (includeState) { Volatile.Write(ref lastStateWrite, Environment.TickCount64); stateDirty = false; SavePositions(); }
            return;
        }
        using var tx = db.BeginTransaction();
        if (removing)
        {
            using var remove = db.CreateCommand();
            remove.Transaction = tx;
            remove.CommandText = "DELETE FROM media WHERE id=$id";
            var removed = remove.Parameters.Add("$id", SqliteType.Text);
            foreach (string removedId in removedIds!) { removed.Value = removedId; remove.ExecuteNonQuery(); }
        }
        using (var c = db.CreateCommand())
        {
            c.Transaction = tx;
            c.CommandText = "INSERT INTO media VALUES($i,$k,$b) ON CONFLICT(id) DO UPDATE SET identity=$k,body=$b";
            var id = c.Parameters.Add("$i", SqliteType.Text);
            var key = c.Parameters.Add("$k", SqliteType.Text);
            var body = c.Parameters.Add("$b", SqliteType.Text);
            foreach (var entry in changed)
            {
                id.Value = entry.Key; key.Value = entry.Value.Key; body.Value = entry.Value.Json;
                c.ExecuteNonQuery();
            }
        }
        if (stateChanged)
        {
            using var c = db.CreateCommand(); c.Transaction = tx;
            c.CommandText = "INSERT INTO state VALUES(1,$b) ON CONFLICT(id) DO UPDATE SET body=$b";
            c.Parameters.AddWithValue("$b", state!); c.ExecuteNonQuery();
        }
        tx.Commit();
        // Advance snapshots only after the complete transaction is durable.
        bool browseChanged = removing, searchChanged = removing;
        if (removing) foreach (string removedId in removedIds!) { persisted.Remove(removedId); persistedBrowseFields.Remove(removedId); }
        foreach (var entry in changed)
        {
            persisted[entry.Key] = entry.Value.Json;
            bool known = persistedBrowseFields.TryGetValue(entry.Key, out var oldView);
            browseChanged |= !known || oldView != entry.Value.View;
            searchChanged |= !known || oldView.Search != entry.Value.View.Search;
            persistedBrowseFields[entry.Key] = entry.Value.View;
        }
        if (stateChanged) persistedState = state;
        if (includeState) { Volatile.Write(ref lastStateWrite, Environment.TickCount64); stateDirty = false; SavePositions(); }
        foreach (string id in changed.Keys)
            if (byId.TryGetValue(id, out int row)) UpdateIndex(row);
        if (browseChanged) Interlocked.Increment(ref revision);
        if (searchChanged) Interlocked.Increment(ref searchRevision);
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

    void UpsertCore(IEnumerable<Media> entries, string? cue)
    {
        lock (gate)
        {
            var batch = entries.ToArray();
            if (batch.Length == 0) return;
            int originalCount = items.Count;
            double musicPosition = State.Music.Position, videoPosition = State.Video.Position;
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
                string key = m.Key;
                int index = byKey.TryGetValue(key, out var matches) ? matches.Min : int.MaxValue;
                if (m.Cue == "" && byPlainPath.TryGetValue(m.Path, out var paths)) index = Math.Min(index, paths.Min);
                if (index == int.MaxValue && m.Cue.Length != 0 && byCueDeclaration.TryGetValue(key, out var declarations))
                {
                    index = declarations.Min;
                    // Scanner metadata follows the original FILE declaration,
                    // while the explicit user mapping remains authoritative.
                    var mapped = items[index];
                    m = m.Snapshot(); m.CueDeclaredPath = mapped.CueDeclaredPath;
                    m.Path = mapped.Path;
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
                if (index == int.MaxValue)
                {
                    index = items.Count;
                    items.Add(m);
                    AddIndex(index);
                }
                else
                {
                    Remember(index);
                    var old = items[index];
                    bool segmentChanged = old.Cue.Length != 0 && (old.Start != m.Start || old.End != m.End);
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
                        if (session.Queue.ElementAtOrDefault(session.Index) == old.Id) { session.Position = 0; stateDirty = true; }
                    }
                    UpdateIndex(index);
                }
                affected.Add(index);
            }
            if (cue != null)
            {
                var live = batch.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
                foreach (int index in byCue.TryGetValue(cue, out var cueRows) ? cueRows : [])
                {
                    var existing = items[index];
                    bool missing = !live.Contains(existing.Key);
                    if (existing.CueTrackMissing == missing) continue;
                    Remember(index); existing.CueTrackMissing = missing; affected.Add(index);
                }
            }
            // Preserve the existing row write order and transaction semantics.
            // Upsert runs on the scan thread: it never serializes State, which
            // the UI thread mutates without this lock (A4). State is saved by
            // the UI-side SaveState/Save/checkpoint paths.
            SaveCore(affected.Order().Select(index => items[index]), includeState: false);
            }
            catch
            {
                foreach (var snapshot in snapshots)
                {
                    var item = items[snapshot.Key]; item.ApplyScanFields(snapshot.Value);
                    item.CueDeclaredPath = snapshot.Value.CueDeclaredPath;
                    item.Position = snapshot.Value.Position; item.WatchedSeconds = snapshot.Value.WatchedSeconds; item.Watch = snapshot.Value.Watch;
                }
                State.Music.Position = musicPosition; State.Video.Position = videoPosition;
                if (items.Count > originalCount) items.RemoveRange(originalCount, items.Count - originalCount);
                RebuildIndexes();
                throw;
            }
        }
    }
    public void Backup(string file)
    {
        if (System.IO.Path.GetFullPath(file).Equals(System.IO.Path.Combine(DirectoryPath, "library.db"), StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择其他备份文件名");
        string output = System.IO.Path.GetFullPath(file);
        string stage = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteBackup(stage);
            ValidateBackup(stage);
            File.Move(stage, output, overwrite: true);
        }
        finally
        {
            try { File.Delete(stage); } catch (IOException) { }
        }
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
                // Held network subtitles inside the relocated folder are trusted again.
                var held = change.Before.HeldSubtitles ?? [];
                change.After.ExternalSubtitles = change.Before.ExternalSubtitles.Select(MovePath)
                    .Concat(held.Where(path => MovePath(path) != path).Select(MovePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var stillHeld = held.Where(path => MovePath(path) == path).ToList();
                change.After.HeldSubtitles = stillHeld.Count == 0 ? null : stillHeld;
                // The user chose the new location of this folder explicitly.
                if (change.After.Path != change.Before.Path) change.After.NetworkHold = false;
            }
            if (changes.Select(c => c.After.Key).Distinct(StringComparer.Ordinal).Count() != changes.Length)
                throw new IOException("目录迁移会产生重复的媒体记录，未更改资料库。");
            var roots = State.Roots.Where(r => System.IO.Path.GetFullPath(r.Path).TrimEnd('\\').Equals(from, StringComparison.OrdinalIgnoreCase)).Select(r => (Root: r, Original: r.Path)).ToArray();
            try
            {
                foreach (var change in changes)
                {
                    change.Media.Path = change.After.Path; change.Media.Cue = change.After.Cue;
                    change.Media.CueDeclaredPath = change.After.CueDeclaredPath;
                    change.Media.CoverPath = change.After.CoverPath; change.Media.ExternalSubtitles = change.After.ExternalSubtitles;
                    change.Media.NetworkHold = change.After.NetworkHold; change.Media.HeldSubtitles = change.After.HeldSubtitles;
                }
                foreach (var root in roots) root.Root.Path = destinationRoot;
                SaveCore(items);
            }
            catch
            {
                foreach (var change in changes)
                {
                    change.Media.Path = change.Before.Path; change.Media.Cue = change.Before.Cue;
                    change.Media.CueDeclaredPath = change.Before.CueDeclaredPath;
                    change.Media.CoverPath = change.Before.CoverPath; change.Media.ExternalSubtitles = change.Before.ExternalSubtitles;
                    change.Media.NetworkHold = change.Before.NetworkHold; change.Media.HeldSubtitles = change.Before.HeldSubtitles;
                }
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
public static class Scanner
{
    static readonly HashSet<string> videoExtensions = new(".mp4 .mkv .mov .avi .webm .flv .wmv .asf .mpg .mpeg .ts .m2ts .rm .rmvb .m4v".Split(' '), StringComparer.OrdinalIgnoreCase);
    public static readonly HashSet<string> Extensions = new(".mp3 .aac .m4a .flac .alac .ape .tta .wv .wav .aiff .aif .ogg .opus .wma".Split(' ').Concat(videoExtensions), StringComparer.OrdinalIgnoreCase);
    internal static bool IsVideoPath(string path) => videoExtensions.Contains(System.IO.Path.GetExtension(path));
    internal static bool IsMediaPath(string path) => Extensions.Contains(System.IO.Path.GetExtension(path));
    // Media or CUE files, excluding macOS "._name" resource-fork companions.
    internal static bool IsScannable(string path) =>
        !System.IO.Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal)
        && (IsMediaPath(path) || System.IO.Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase));

    public enum OpenKind { None, Media, Cue, Playlist }
    public static readonly IReadOnlySet<string> PlaylistExtensions = new HashSet<string>([".m3u", ".m3u8"], StringComparer.OrdinalIgnoreCase);
    // What an explicit open (dialog, drag-drop, "open with", second instance)
    // may do with a file path. Playlists are imported through PlaylistFiles and
    // must never be handed to mpv directly (mpv would follow URLs in them).
    public static OpenKind Classify(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return OpenKind.None;
        string name;
        try { name = System.IO.Path.GetFileName(path); }
        catch (ArgumentException) { return OpenKind.None; }
        if (name.Length == 0 || name.StartsWith("._", StringComparison.Ordinal)) return OpenKind.None;
        string extension = System.IO.Path.GetExtension(name);
        if (Extensions.Contains(extension)) return OpenKind.Media;
        if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase)) return OpenKind.Cue;
        if (PlaylistExtensions.Contains(extension)) return OpenKind.Playlist;
        return OpenKind.None;
    }
    public static bool IsOpenablePath(string? path) => Classify(path) != OpenKind.None;
    public static bool IsPlaylistPath(string? path) => Classify(path) == OpenKind.Playlist;

    // A CUE FILE line may only name a file inside the CUE's own folder tree.
    // Absolute, drive-relative, UNC and ".." escapes are refused: a downloaded
    // sheet must not make a scan reach another disk or a network host.
    public static string? ResolveCueFile(string cuePath, string declared)
    {
        if (string.IsNullOrWhiteSpace(declared) || declared.IndexOf('\0') >= 0 || declared.Contains(':')
            || System.IO.Path.IsPathRooted(declared) || SafeValues.IsNetworkPath(declared)) return null;
        try
        {
            string folder = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(cuePath))!);
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, declared));
            return full.StartsWith(folder + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
    public static Media Read(string path)
    {
        var m = new Media { Path = System.IO.Path.GetFullPath(path), Title = System.IO.Path.GetFileNameWithoutExtension(path), Size = new FileInfo(path).Length, ModifiedUtc = File.GetLastWriteTimeUtc(path) };
        try
        {
            using var f = TagLib.File.Create(path);
            // TagLib's Matroska support is unreliable for this use: Performers is
            // always null, ARTIST lands in AlbumArtists, ALBUM/DISC/DATE are not
            // read and the codec reads as "und". Leave Matroska (mkv, webm) to the
            // playback core probe, which reads both the stream properties and the
            // tags (Enrichment.Probe), exactly as before for the stream fields.
            if (f is TagLib.Matroska.File) { m.Kind = IsVideoPath(path) ? "video" : "music"; m.FormatNote = WavPackInfo.Describe(path); return m; }
            var t = f.Tag;
            var p = f.Properties;
            m.Title = string.IsNullOrWhiteSpace(t.Title) ? m.Title : t.Title;
            m.Artist = string.Join(" / ", t.Performers ?? []);
            m.Album = t.Album ?? "";
            m.AlbumArtist = string.Join(" / ", t.AlbumArtists ?? []);
            m.Disc = t.Disc;
            m.Track = t.Track;
            m.Year = t.Year;
            m.Duration = p.Duration.TotalSeconds;
            m.Rate = p.AudioSampleRate;
            m.Channels = p.AudioChannels;
            m.Bits = p.BitsPerSample;
            m.Width = p.VideoWidth;
            m.Height = p.VideoHeight;
            m.Codec = p.Description;
            m.Kind = p.VideoWidth > 0 ? "video" : "music";
        }
        catch { m.Kind = IsVideoPath(path) ? "video" : "music"; }
        m.FormatNote = WavPackInfo.Describe(path);
        return m;
    }
    public static string Text(string path)
    {
        return MediaText.Decode(File.ReadAllBytes(path), System.IO.Path.GetFullPath(path));
    }
    public static List<Media> Cue(string path)
    {
        var result = new List<Media>();
        var indexed = new HashSet<Media>();
        string audio = "", album = "", artist = "";
        Media? current = null;
        var sources = new Dictionary<string, Media>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in Text(path).Split('\n'))
        {
            string line = raw.Trim();
            var match = Regex.Match(line, "^FILE\\s+(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                audio = ResolveCueFile(path, match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value)
                    ?? throw new InvalidDataException("CUE 的 FILE 指向 CUE 所在文件夹以外的位置，未读取。");
                continue;
            }
            match = Regex.Match(line, @"^TRACK\s+(\d+)\s+AUDIO", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                if (string.IsNullOrWhiteSpace(audio)) throw new InvalidDataException("CUE 曲目缺少 FILE，未更新已有曲目。");
                if (!sources.TryGetValue(audio, out var source))
                {
                    source = File.Exists(audio) ? Read(audio) : new Media { Path = audio };
                    sources.Add(audio, source);
                }
                current = source.Snapshot();
                current.Id = Guid.NewGuid().ToString("N");
                current.Cue = System.IO.Path.GetFullPath(path);
                current.Track = uint.Parse(match.Groups[1].Value);
                current.Album = album;
                if (!string.IsNullOrWhiteSpace(artist)) current.AlbumArtist = artist;
                current.Artist = artist;
                current.Title = $"曲目 {current.Track:00}";
                current.Kind = "music";
                result.Add(current);
                continue;
            }
            match = Regex.Match(line, "^(TITLE|PERFORMER)\\s+\"?(.*?)\"?$", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                string v = match.Groups[2].Value;
                if (match.Groups[1].Value.Equals("TITLE", StringComparison.OrdinalIgnoreCase))
                {
                    if (current == null)
                        album = v;
                    else
                        current.Title = v;
                }
                else
                {
                    if (current == null)
                        artist = v;
                    else
                        current.Artist = v;
                }
                continue;
            }
            match = Regex.Match(line, @"^INDEX\s+01\s+(\d+):(\d+):(\d+)", RegexOptions.IgnoreCase);
            if (match.Success && current != null)
            {
                int seconds = int.Parse(match.Groups[2].Value), frames = int.Parse(match.Groups[3].Value);
                if (seconds >= 60 || frames >= 75 || !indexed.Add(current)) throw new InvalidDataException("CUE 曲目时间无效，未更新已有曲目。");
                current.Start = int.Parse(match.Groups[1].Value) * 60 + seconds + frames / 75.0;
            }
        }
        if (result.Count == 0 || indexed.Count != result.Count || result.Select(m => m.Key).Distinct(StringComparer.Ordinal).Count() != result.Count)
            throw new InvalidDataException("CUE 轨道不完整或重复，未更新已有曲目。");
        for (int i = 0; i < result.Count; i++)
        {
            var m = result[i];
            double sourceDuration = m.Duration;
            m.End = i + 1 < result.Count && result[i + 1].Path == m.Path ? result[i + 1].Start : null;
            if (m.End is double end && end <= m.Start) throw new InvalidDataException("CUE 轨道时间顺序无效，未更新已有曲目。");
            m.Duration = Math.Max(0, (m.End ?? sourceDuration) - m.Start);
        }
        return result;
    }
    sealed record CueScanStamp(FileStamp Sheet, IReadOnlyDictionary<string, FileStamp> Sources);
    readonly record struct FileStamp(long Bytes, DateTime ModifiedUtc)
    {
        public static FileStamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc);
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Store, System.Collections.Concurrent.ConcurrentDictionary<string, CueScanStamp>> cueStamps = new();

    internal static void ForgetCueScans(Store store) => cueStamps.Remove(store);
    internal static void InvalidateCueScans(Store store, IEnumerable<string> paths)
    {
        if (!cueStamps.TryGetValue(store, out var cached)) return;
        var changed = paths as IReadOnlySet<string> ?? paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in changed)
            if (string.Equals(System.IO.Path.GetExtension(path), ".cue", StringComparison.OrdinalIgnoreCase))
                cached.TryRemove(path, out _);
        // A created, removed or renamed folder invalidates every sheet below it.
        foreach (string sheet in cached.Keys)
            if (Store.IsUnderAny(sheet, changed)) cached.TryRemove(sheet, out _);
    }

    static bool SameCueFiles(CueScanStamp previous, FileStamp sheet) =>
        previous.Sheet == sheet && previous.Sources.All(source => FileStamp.Read(source.Key) == source.Value);

    public static Task Scan(Store store, string root, IProgress<string> progress, CancellationToken cancel) =>
        Scan(store, root, progress, cancel, null);

    internal static async Task Scan(Store store, string root, IProgress<string> progress, CancellationToken cancel, IProgress<List<VideoRelink>>? relinks)
    {
        // Runs on the caller's (UI) thread before any background work: persist
        // State now (a newly added media folder) because scan batches never
        // serialize State themselves.
        store.SaveState();
        // Matroska tags were lost before (TagLib); re-read this folder's mkv/webm
        // once, through the normal changed-file path (scan fields only).
        var rootEntry = store.State.Roots.FirstOrDefault(entry => SameFolder(entry.Path, root));
        bool refreshMatroska = rootEntry != null && rootEntry.MatroskaTags < MatroskaTagsVersion;
        await Task.Run(() =>
        {
            // The user added or enabled this folder: restored records inside it
            // may be probed again.
            store.ReleaseNetworkHold(root);
            var known = store.PlainRecordsUnder(root);
            var batch = new List<Media>();
            var cueCache = cueStamps.GetValue(store, _ => new(StringComparer.OrdinalIgnoreCase));
            // Hidden and system entries (the recycle bin, System Volume
            // Information, sync metadata) are skipped, as Explorer does.
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
            var paths = new List<string>();
            foreach (string path in Directory.EnumerateFiles(root, "*", opts))
            {
                cancel.ThrowIfCancellationRequested();
                if (IsScannable(path)) paths.Add(path);
            }
            var moved = store.ReconcileScannedVideoMoves(root, known.Values, paths, cancel);
            if (moved.Count > 0) relinks?.Report(moved);
            if (moved.Count > 0) known = store.PlainRecordsUnder(root);
            bool commitFailed = false;
            void Flush() { if (batch.Count == 0) return; try { store.Upsert(batch); batch.Clear(); } catch { commitFailed = true; throw; } }
            try
            {
                foreach (var path in paths)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        string extension = System.IO.Path.GetExtension(path);
                        if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase))
                        {
                            var stamp = FileStamp.Read(path);
                            if (cueCache.TryGetValue(path, out var previous))
                            {
                                bool unchanged;
                                try { unchanged = SameCueFiles(previous, stamp); }
                                catch (IOException) { unchanged = false; }
                                if (unchanged) continue;
                                cueCache.TryRemove(path, out _);
                            }
                            var tracks = Cue(path); // Parse completely before changing any existing tracks.
                            cancel.ThrowIfCancellationRequested();
                            Flush();
                            try { store.UpsertCue(path, tracks); } catch { commitFailed = true; throw; }
                            // Offline sources are deliberately never cached. Save only a stable
                            // snapshot after the database transaction successfully committed.
                            if (tracks.All(track => track.Size > 0) && FileStamp.Read(path) == stamp)
                            {
                                var sources = tracks.DistinctBy(track => track.Path, StringComparer.OrdinalIgnoreCase)
                                    .ToDictionary(track => track.Path, track => new FileStamp(track.Size, track.ModifiedUtc), StringComparer.OrdinalIgnoreCase);
                                var next = new CueScanStamp(stamp, sources);
                                if (SameCueFiles(next, stamp))
                                {
                                    if (cueCache.Count >= 16384) cueCache.Clear();
                                    cueCache[path] = next;
                                }
                            }
                        }
                        else if (Extensions.Contains(extension))
                        {
                            if (known.TryGetValue(path, out var unchanged) && !(refreshMatroska && IsMatroskaPath(path)) && unchanged.ModifiedUtc == File.GetLastWriteTimeUtc(path) && unchanged.Size == new FileInfo(path).Length)
                            { progress.Report(path); continue; }
                            var m = Read(path);
                            bool tagsRead = m.Codec != "未知", opened = tagsRead && m.Kind != "video";
                            if (!opened)
                                try { opened = Enrichment.Probe(m, cancel).GetAwaiter().GetResult() || tagsRead; }
                                catch (OperationCanceledException) { throw; } catch { opened = tagsRead; }
                            // Neither the tag reader nor the playback core can open it:
                            // a damaged download, a foreign ".ts" source file and the like.
                            if (!opened) { progress.Report("跳过：" + System.IO.Path.GetFileName(path) + " — 无法识别为音视频文件"); continue; }
                            batch.Add(m);
                        }
                        if (batch.Count >= 30) Flush();
                        progress.Report(path);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) when (commitFailed) { throw; }
                    catch (Exception e) { progress.Report("跳过：" + System.IO.Path.GetFileName(path) + " — " + e.Message); }
                }
            }
            finally { if (!commitFailed) { if (batch.Count > 0) Flush(); else store.Upsert([]); } }
        }, cancel);
        // Back on the caller's (UI) thread, only after the whole folder was scanned
        // and committed; a canceled or failed scan retries the refresh next time.
        if (refreshMatroska && rootEntry != null && store.State.Roots.Contains(rootEntry))
        {
            rootEntry.MatroskaTags = MatroskaTagsVersion;
            store.SaveState();
        }
    }
    internal const int MatroskaTagsVersion = 1;
    internal static bool IsMatroskaPath(string path) =>
        System.IO.Path.GetExtension(path) is { } extension
        && (extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase) || extension.Equals(".webm", StringComparison.OrdinalIgnoreCase));
    static bool SameFolder(string a, string b)
    {
        try
        {
            return string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(a)),
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
    public static string Natural(string s)
    {
        string upper = s.ToUpperInvariant();
        int first = 0;
        while (first < upper.Length && !char.IsDigit(upper[first])) first++;
        if (first == upper.Length) return upper;
        var result = new StringBuilder(upper.Length + 12);
        result.Append(upper.AsSpan(0, first));
        for (int i = first; i < upper.Length;)
        {
            int start = i;
            if (char.IsDigit(upper[i]))
            {
                while (i < upper.Length && char.IsDigit(upper[i])) i++;
                result.Append('0', Math.Max(0, 12 - (i - start)));
            }
            else i++;
            result.Append(upper.AsSpan(start, i - start));
        }
        return result.ToString();
    }
}





