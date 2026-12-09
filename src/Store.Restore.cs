// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMedia;

public sealed partial class Store
{
    const string OfficialSchema = "CREATE TABLE media(id TEXT PRIMARY KEY,identity TEXT UNIQUE NOT NULL,body TEXT NOT NULL);"
        + "CREATE TABLE state(id INTEGER PRIMARY KEY CHECK(id=1),body TEXT NOT NULL);"
        + "CREATE TABLE migration_history(version INTEGER PRIMARY KEY,applied_utc TEXT NOT NULL);"
        + "CREATE INDEX media_kind ON media(json_extract(body,'$.Kind'));"
        + "INSERT INTO migration_history VALUES(2,strftime('%Y-%m-%dT%H:%M:%fZ','now'));PRAGMA user_version=2;";
    // Undo snapshots ("before-restore-*.db") kept in the data folder.
    internal const int RestoreSnapshotsKept = 5;

    sealed record RestoredData(List<Media> Media, AppState State, int SkippedReferences, int HeldNetworkLocations);
    public void ValidateBackup(string file) => ReadBackup(file);

    RestoredData ReadBackup(string file)
    {
        if (System.IO.Path.GetFullPath(file).Equals(System.IO.Path.Combine(DirectoryPath, "library.db"), StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择导出的备份文件");
        // Read a private copy: the source may sit in a read-only folder, or be
        // an older export whose header still says WAL (which needs a writable
        // -shm next to it). The source file itself is only read once, shared.
        string copy = System.IO.Path.Combine(DirectoryPath, "restore-read-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            File.Copy(file, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            return ReadBackupCopy(copy);
        }
        finally
        {
            // These exact generated paths never include user media.
            foreach (string temporary in new[] { copy, copy + "-wal", copy + "-shm", copy + "-journal" })
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    RestoredData ReadBackupCopy(string file)
    {
        try
        {
            using var source = Connect(file, SqliteOpenMode.ReadWrite);
            source.Open();
            using var check = source.CreateCommand();
            check.CommandText = "PRAGMA integrity_check";
            if ((string?)check.ExecuteScalar() != "ok") throw new InvalidDataException("备份损坏，当前数据未替换。");
            check.CommandText = "PRAGMA user_version";
            int version = Convert.ToInt32(check.ExecuteScalar());
            if (version is not (1 or 2)) throw new InvalidDataException("不支持此备份版本。");
            ValidateBackupSchema(source, version);
            var media = new List<Media>(); var ids = new HashSet<string>(StringComparer.Ordinal); var keys = new HashSet<string>(StringComparer.Ordinal);
            check.CommandText = "SELECT id,identity,body FROM media";
            using (var rows = check.ExecuteReader())
                while (rows.Read())
                {
                    var item = JsonSerializer.Deserialize<Media>(rows.GetString(2));
                    if (item == null) throw new InvalidDataException("备份的媒体记录为空。");
                    ValidateMedia(item);
                    NormalizeLoaded(item);
                    if (item.Id != rows.GetString(0) || item.Key != rows.GetString(1) || !ids.Add(item.Id) || !keys.Add(item.Key))
                        throw new InvalidDataException("备份的媒体身份重复或不匹配。");
                    media.Add(item);
                }
            check.CommandText = "SELECT id,body FROM state";
            AppState state;
            using (var rows = check.ExecuteReader())
            {
                if (!rows.Read() || rows.GetInt64(0) != 1) throw new InvalidDataException("备份缺少有效设置。");
                state = JsonSerializer.Deserialize<AppState>(rows.GetString(1)) ?? throw new InvalidDataException("备份的设置为空。");
                if (rows.Read()) throw new InvalidDataException("备份的设置重复。");
            }
            int skipped = ValidateState(state, media.ToDictionary(m => m.Id, StringComparer.Ordinal));
            int held = HoldNetworkLocations(media, state);
            return new(media, state, skipped, held);
        }
        catch (Exception error) when (error is JsonException or SqliteException or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            throw new InvalidDataException("备份结构或数据无效，当前数据未替换。", error);
        }
    }

    // S1: a backup can name network shares. Restoring keeps those entries but
    // nothing contacts the host until the user confirms it:
    //  - a media folder on a share is restored paused (Settings → 媒体目录 →
    //    启用, or adding the folder again, resumes it);
    //  - a record whose file or CUE sheet is on a share gets NetworkHold: it
    //    shows as offline and is not probed or scanned;
    //  - manual subtitles on a share move to HeldSubtitles and are not loaded.
    // Both are released by a scan of a media folder that contains them (the
    // user added or enabled it) or by relocating that folder/file.
    // Mapped drive letters are the user's own configuration and stay as is.
    static int HoldNetworkLocations(List<Media> media, AppState state)
    {
        int held = 0;
        foreach (var root in state.Roots.Where(root => SafeValues.IsNetworkPath(root.Path) && !root.Paused)) { root.Paused = true; held++; }
        foreach (var item in media)
        {
            bool network = SafeValues.IsNetworkPath(item.Path) || SafeValues.IsNetworkPath(item.Cue) || SafeValues.IsNetworkPath(item.CueDeclaredPath);
            if (network && !item.NetworkHold) { item.NetworkHold = true; held++; }
            var remote = item.ExternalSubtitles.Where(SafeValues.IsNetworkPath).ToList();
            if (remote.Count == 0) continue;
            item.ExternalSubtitles = item.ExternalSubtitles.Where(path => !SafeValues.IsNetworkPath(path)).ToList();
            item.HeldSubtitles = (item.HeldSubtitles ?? []).Concat(remote).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            held++;
        }
        return held;
    }

    static void ValidateBackupSchema(SqliteConnection source, int version)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        using (var command = source.CreateCommand())
        {
            command.CommandText = "SELECT type,name,tbl_name FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                string type = rows.GetString(0), name = rows.GetString(1), owner = rows.GetString(2);
                bool official = type == "table" && name == owner && (name is "media" or "state" || version == 2 && name == "migration_history")
                    || type == "index" && version == 2 && name == "media_kind" && owner == "media";
                if (!official) throw new InvalidDataException("备份包含不支持的数据库结构，当前数据未替换。");
                if (type == "table") tables.Add(name);
            }
        }
        if (!tables.Contains("media") || !tables.Contains("state") || version == 2 && !tables.Contains("migration_history"))
            throw new InvalidDataException("备份的数据库结构不完整。");
        CheckColumns("media", [("id", "TEXT", 0, 1), ("identity", "TEXT", 1, 0), ("body", "TEXT", 1, 0)]);
        CheckColumns("state", [("id", "INTEGER", 0, 1), ("body", "TEXT", 1, 0)]);
        if (version == 2) CheckColumns("migration_history", [("version", "INTEGER", 0, 1), ("applied_utc", "TEXT", 1, 0)]);
        void CheckColumns(string table, (string Name, string Type, int NotNull, int Primary)[] expected)
        {
            using var command = source.CreateCommand();
            command.CommandText = "PRAGMA table_info(" + table + ")";
            using var rows = command.ExecuteReader(); int index = 0;
            while (rows.Read())
            {
                if (index >= expected.Length) throw new InvalidDataException("备份包含未知字段。");
                var column = expected[index++];
                if (rows.GetString(1) != column.Name || !rows.GetString(2).Equals(column.Type, StringComparison.OrdinalIgnoreCase) || rows.GetInt32(3) != column.NotNull || rows.GetInt32(5) != column.Primary)
                    throw new InvalidDataException("备份字段定义无效。");
            }
            if (index != expected.Length) throw new InvalidDataException("备份缺少必要字段。");
        }
    }
    static bool ValidPath(string? path, bool optional = false)
    {
        if (path == null) return false;
        if (path.Length == 0) return optional;
        return path.Length <= 32767 && System.IO.Path.IsPathFullyQualified(path) && path.IndexOf('\0') < 0;
    }
    static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;
    static void CheckStrings<T>(T value)
    {
        foreach (var property in typeof(T).GetProperties().Where(p => p.PropertyType == typeof(string)))
            if (property.GetValue(value) is not string text || text.Length > 1_000_000)
                throw new InvalidDataException("备份包含空值或过长文字字段。");
    }
    static void ValidateMedia(Media item)
    {
        CheckStrings(item);
        // The id names cache files, so it must be a GUID (S1). Codepage and track
        // choices are reset to "auto" by NormalizeLoaded when not well formed.
        if (!SafeValues.IsMediaId(item.Id)
            || !ValidPath(item.Path) || !ValidPath(item.Cue, true) || !ValidPath(item.CoverPath, true)
            || !ValidPath(item.CueDeclaredPath, true) || item.Cue.Length == 0 && item.CueDeclaredPath.Length != 0
            || item.Kind is not ("music" or "video") || item.Watch is not ("未看" or "未看完" or "已看")
            || !Nonnegative(item.Duration) || !Nonnegative(item.Start) || item.End is double end && (!Nonnegative(end) || end <= item.Start)
            || !Nonnegative(item.Position) || !Nonnegative(item.WatchedSeconds) || !double.IsFinite(item.SubDelay) || !double.IsFinite(item.AudioDelay)
            || item.Rate < 0 || item.Bits < 0 || item.Channels < 0 || item.Width < 0 || item.Height < 0 || item.Size < 0
            || item.DownloadedLyrics is { } lyrics && !lyrics.IsValid()
            || item.LyricsDelayMilliseconds is < -SavedLyrics.MaximumAdjustmentMilliseconds or > SavedLyrics.MaximumAdjustmentMilliseconds
            || item.ExternalSubtitles == null || item.ExternalSubtitles.Count > 256 || item.ExternalSubtitles.Any(path => !ValidPath(path))
            || item.HeldSubtitles is { } heldSubtitles && (heldSubtitles.Count > 256 || heldSubtitles.Any(path => !ValidPath(path)))
            || item.Bookmarks == null || item.Bookmarks.Count > 10_000 || item.Bookmarks.Any(value => !Nonnegative(value)))
            throw new InvalidDataException("备份的媒体记录不完整或数值无效。");
    }
    static int ValidateState(AppState state, Dictionary<string, Media> media)
    {
        CheckStrings(state);
        if (state.Roots == null || state.Roots.Any(root => root == null || !ValidPath(root.Path))
            || state.Lists == null || state.Lists.Any(list => list == null || list.Name == null || list.Items == null
                || list.Items.Any(id => id == null || !media.ContainsKey(id)))
            || state.Music == null || state.Video == null || state.Shortcuts == null || state.Shortcuts.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null || pair.Value.Length > 100)
            || state.Active is not ("music" or "video") || state.Repeat is not ("off" or "one" or "all") || state.Theme is not ("dark" or "light")
            || state.Device.Length > 512 || state.Device.Any(char.IsControl) || state.MusicRain is < 0 or > 100
            || state.Volume is < 0 or > 100 || !double.IsFinite(state.SubtitleSize) || state.SubtitleSize is <= 0 or > 1000
            || !double.IsFinite(state.SubtitlePosition) || state.SubtitlePosition is < 0 or > 100)
            throw new InvalidDataException("备份的设置、歌单或目录记录无效。");
        CheckSession(state.Music); CheckSession(state.Video);
        // Language lists become mpv slang/alang values: keep only well-formed ones.
        if (!SafeValues.IsLanguageList(state.SubtitleLanguages)) state.SubtitleLanguages = new AppState().SubtitleLanguages;
        if (!SafeValues.IsLanguageList(state.AudioLanguages)) state.AudioLanguages = new AppState().AudioLanguages;
        int skipped = 0;
        foreach (var list in state.Lists)
            skipped += list.Items.RemoveAll(id => (media[id].Kind == "video") != list.Video);
        return skipped + CleanSession(state.Music, "music") + CleanSession(state.Video, "video");

        int CleanSession(Session session, string kind)
        {
            if (session.Queue.All(id => media[id].Kind == kind)) return 0;
            var indexes = new Dictionary<int, int>();
            var retained = new List<string>();
            for (int i = 0; i < session.Queue.Count; i++)
            {
                string id = session.Queue[i];
                if (media[id].Kind != kind) continue;
                indexes.Add(i, retained.Count);
                retained.Add(id);
            }
            int removed = session.Queue.Count - retained.Count;
            if (indexes.TryGetValue(session.Index, out int index)) session.Index = index;
            else
            {
                session.Index = indexes.Where(pair => pair.Key > session.Index).Select(pair => pair.Value)
                    .DefaultIfEmpty(Math.Max(0, retained.Count - 1)).First();
                session.Position = 0;
            }
            session.History = session.History.Where(indexes.ContainsKey).Select(i => indexes[i]).ToList();
            session.Queue = retained;
            return removed;
        }

        void CheckSession(Session session)
        {
            if (session.Queue == null || session.History == null || !Nonnegative(session.Position) || !double.IsFinite(session.Speed) || session.Speed is < .1 or > 16
                || session.Index < 0 || (session.Queue.Count == 0 ? session.Index != 0 : session.Index >= session.Queue.Count)
                || session.History.Any(index => index < 0 || index >= session.Queue.Count)
                || session.Queue.Any(id => id == null || !media.ContainsKey(id)))
                throw new InvalidDataException("备份的播放队列或历史记录无效。");
        }
    }

    // The library as it was before the most recent restore; restoring this
    // file undoes that restore.
    public string? LastRestoreSnapshot { get; private set; }

    public int Restore(string file)
    {
        // Never copy source SQLite objects into the live library. Only typed,
        // validated records enter a freshly created official schema.
        var restored = ReadBackup(file);
        string stage = System.IO.Path.Combine(DirectoryPath, "restore-stage-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var staged = Connect(stage); staged.Open();
            using (var create = staged.CreateCommand()) { create.CommandText = OfficialSchema; create.ExecuteNonQuery(); }
            using (var transaction = staged.BeginTransaction())
            {
                using var insert = staged.CreateCommand(); insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO media VALUES($id,$key,$body)";
                var id = insert.Parameters.Add("$id", SqliteType.Text); var key = insert.Parameters.Add("$key", SqliteType.Text); var body = insert.Parameters.Add("$body", SqliteType.Text);
                foreach (var item in restored.Media)
                { id.Value = item.Id; key.Value = item.Key; body.Value = JsonSerializer.Serialize(item); insert.ExecuteNonQuery(); }
                insert.Parameters.Clear(); insert.CommandText = "INSERT INTO state VALUES(1,$body)";
                insert.Parameters.AddWithValue("$body", JsonSerializer.Serialize(restored.State)); insert.ExecuteNonQuery(); transaction.Commit();
            }
            lock (gate)
            {
                string rollback = System.IO.Path.Combine(DirectoryPath, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.db");
                WriteBackup(rollback);
                LastRestoreSnapshot = rollback;
                // The position side file belongs to the library being replaced.
                try { DeleteSavedPositions(); staged.BackupDatabase(db); Load(); }
                catch { using var original = Connect(rollback, SqliteOpenMode.ReadOnly); original.Open(); original.BackupDatabase(db); Load(); throw; }
            }
        }
        finally
        {
            // These exact generated staging paths never include user media.
            foreach (string temporary in new[] { stage, stage + "-wal", stage + "-shm" })
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
        }
        LastRestoreHeldNetworkLocations = restored.HeldNetworkLocations;
        PruneRestoreSnapshots();
        return restored.SkippedReferences;
    }

    // Restored entries on network shares that now wait for the user (see
    // HoldNetworkLocations). The UI can mention it after a restore.
    public int LastRestoreHeldNetworkLocations { get; private set; }

    // Each restore leaves an undo snapshot; keep only the newest few (D6).
    // Only files matching the exact generated name pattern are removed.
    internal void PruneRestoreSnapshots()
    {
        try
        {
            var snapshots = Directory.EnumerateFiles(DirectoryPath, "before-restore-*.db", SearchOption.TopDirectoryOnly)
                .Where(path => System.Text.RegularExpressions.Regex.IsMatch(System.IO.Path.GetFileName(path), @"^before-restore-\d{8}-\d{9}-[0-9a-f]{32}\.db$"))
                .OrderByDescending(path => System.IO.Path.GetFileName(path), StringComparer.Ordinal).ToArray();
            foreach (string old in snapshots.Skip(RestoreSnapshotsKept))
            {
                if (string.Equals(old, LastRestoreSnapshot, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string part in new[] { old, old + "-wal", old + "-shm" })
                    try { if (File.Exists(part)) File.Delete(part); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
