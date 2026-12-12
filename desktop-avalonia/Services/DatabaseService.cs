using System;
using System.Collections.Generic;
using System.IO;
using KrateDigger.Models;
using Microsoft.Data.Sqlite;

namespace KrateDigger.Services;

public sealed class DatabaseService
{
    private readonly string _connectionString;

    public DatabaseService(string? customDbPath = null)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "KrateDigger");
        Directory.CreateDirectory(dir);
        var dbPath = customDbPath ?? Path.Combine(dir, "kratedigger.db");
        _connectionString = $"Data Source={dbPath};Pooling=True";
        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS tracks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                file_path TEXT NOT NULL UNIQUE,
                file_name TEXT NOT NULL,
                file_mtime_ticks INTEGER NOT NULL,
                file_size INTEGER NOT NULL,
                title TEXT NOT NULL,
                artist TEXT NOT NULL,
                album TEXT NOT NULL,
                track_number INTEGER,
                duration_sec REAL NOT NULL DEFAULT 0,
                format TEXT NOT NULL,
                sample_rate INTEGER,
                bit_depth INTEGER,
                cover_art BLOB,
                is_liked INTEGER NOT NULL DEFAULT 0,
                play_count INTEGER NOT NULL DEFAULT 0,
                last_played_at TEXT,
                indexed_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                missing INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS play_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                played_at TEXT NOT NULL,
                duration_listened_sec REAL NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS scrobble_providers (
                id TEXT PRIMARY KEY,
                display_name TEXT NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 0,
                username TEXT NOT NULL DEFAULT '',
                api_key TEXT NOT NULL DEFAULT '',
                api_secret TEXT NOT NULL DEFAULT '',
                session_key TEXT NOT NULL DEFAULT '',
                user_token TEXT NOT NULL DEFAULT '',
                last_sync_at TEXT
            );

            CREATE TABLE IF NOT EXISTS scrobble_queue (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                provider TEXT NOT NULL,
                track_id INTEGER REFERENCES tracks(id) ON DELETE SET NULL,
                artist TEXT NOT NULL,
                title TEXT NOT NULL,
                album TEXT NOT NULL DEFAULT '',
                duration_sec INTEGER NOT NULL DEFAULT 0,
                listened_at INTEGER NOT NULL,
                status TEXT NOT NULL DEFAULT 'pending',
                error_message TEXT,
                attempts INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );

            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('theme_mode', 'System');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('music_directory', '');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('scan_on_startup', 'true');
            INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES ('LastFm', 'Last.fm');
            INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES ('LibreFm', 'Libre.fm');
            INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES ('ListenBrainz', 'ListenBrainz');
        ";
        cmd.ExecuteNonQuery();
    }

    public string GetSetting(string key, string fallback = "")
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar()?.ToString() ?? fallback;
    }

    public void SetSetting(string key, string value)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO app_settings (key, value) VALUES ($key, $val)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$val", value);
        cmd.ExecuteNonQuery();
    }

    public Dictionary<string, TrackFingerprint> GetFingerprints()
    {
        var map = new Dictionary<string, TrackFingerprint>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path, file_mtime_ticks, file_size, missing FROM tracks";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var path = reader.GetString(0);
            map[path] = new TrackFingerprint(
                path,
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetInt32(3) == 1
            );
        }
        return map;
    }

    public SyncSummary SyncTracks(
        IEnumerable<TrackItem> upserts,
        HashSet<string> presentPaths,
        bool fullScan)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        int added = 0, updated = 0, restored = 0, markedMissing = 0;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        foreach (var item in upserts)
        {
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT id, missing FROM tracks WHERE file_path = $path";
            check.Parameters.AddWithValue("$path", item.FilePath);
            using var r = check.ExecuteReader();

            if (!r.Read())
            {
                r.Close();
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"
                    INSERT INTO tracks (
                        file_path, file_name, file_mtime_ticks, file_size, title, artist, album,
                        track_number, duration_sec, format, sample_rate, bit_depth, cover_art,
                        is_liked, play_count, last_played_at, indexed_at, updated_at, missing
                    ) VALUES (
                        $path, $fname, $mtime, $size, $title, $artist, $album,
                        $num, $dur, $fmt, $sr, $bd, $cover,
                        0, 0, NULL, $now, $now, 0
                    )";
                ins.Parameters.AddWithValue("$path", item.FilePath);
                ins.Parameters.AddWithValue("$fname", item.FileName);
                ins.Parameters.AddWithValue("$mtime", item.FileMtimeUtcTicks);
                ins.Parameters.AddWithValue("$size", item.FileSize);
                ins.Parameters.AddWithValue("$title", item.Title);
                ins.Parameters.AddWithValue("$artist", item.Artist);
                ins.Parameters.AddWithValue("$album", item.Album);
                ins.Parameters.AddWithValue("$num", (object?)item.TrackNumber ?? DBNull.Value);
                ins.Parameters.AddWithValue("$dur", item.DurationSeconds);
                ins.Parameters.AddWithValue("$fmt", item.Format.ToString());
                ins.Parameters.AddWithValue("$sr", (object?)item.SampleRate ?? DBNull.Value);
                ins.Parameters.AddWithValue("$bd", (object?)item.BitDepth ?? DBNull.Value);
                ins.Parameters.AddWithValue("$cover", (object?)item.CoverArtBytes ?? DBNull.Value);
                ins.Parameters.AddWithValue("$now", now);
                ins.ExecuteNonQuery();
                added++;
            }
            else
            {
                var id = r.GetInt64(0);
                var wasMissing = r.GetInt32(1) == 1;
                r.Close();

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = @"
                    UPDATE tracks SET
                        file_name = $fname,
                        file_mtime_ticks = $mtime,
                        file_size = $size,
                        title = $title,
                        artist = $artist,
                        album = $album,
                        track_number = $num,
                        duration_sec = $dur,
                        format = $fmt,
                        sample_rate = $sr,
                        bit_depth = $bd,
                        cover_art = COALESCE($cover, cover_art),
                        updated_at = $now,
                        missing = 0
                    WHERE id = $id";
                upd.Parameters.AddWithValue("$fname", item.FileName);
                upd.Parameters.AddWithValue("$mtime", item.FileMtimeUtcTicks);
                upd.Parameters.AddWithValue("$size", item.FileSize);
                upd.Parameters.AddWithValue("$title", item.Title);
                upd.Parameters.AddWithValue("$artist", item.Artist);
                upd.Parameters.AddWithValue("$album", item.Album);
                upd.Parameters.AddWithValue("$num", (object?)item.TrackNumber ?? DBNull.Value);
                upd.Parameters.AddWithValue("$dur", item.DurationSeconds);
                upd.Parameters.AddWithValue("$fmt", item.Format.ToString());
                upd.Parameters.AddWithValue("$sr", (object?)item.SampleRate ?? DBNull.Value);
                upd.Parameters.AddWithValue("$bd", (object?)item.BitDepth ?? DBNull.Value);
                upd.Parameters.AddWithValue("$cover", (object?)item.CoverArtBytes ?? DBNull.Value);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", id);
                upd.ExecuteNonQuery();

                if (wasMissing) restored++;
                else updated++;
            }
        }

        if (fullScan)
        {
            using var activeCmd = conn.CreateCommand();
            activeCmd.Transaction = tx;
            activeCmd.CommandText = "SELECT id, file_path FROM tracks WHERE missing = 0";
            var toMark = new List<long>();
            using (var r = activeCmd.ExecuteReader())
            {
                while (r.Read())
                {
                    if (!presentPaths.Contains(r.GetString(1)))
                    {
                        toMark.Add(r.GetInt64(0));
                    }
                }
            }

            foreach (var missingId in toMark)
            {
                using var markCmd = conn.CreateCommand();
                markCmd.Transaction = tx;
                markCmd.CommandText = "UPDATE tracks SET missing = 1, updated_at = $now WHERE id = $id";
                markCmd.Parameters.AddWithValue("$now", now);
                markCmd.Parameters.AddWithValue("$id", missingId);
                markCmd.ExecuteNonQuery();
                markedMissing++;
            }
        }

        tx.Commit();
        var unchanged = Math.Max(0, presentPaths.Count - added - updated - restored);
        return new SyncSummary(added, updated, restored, markedMissing, unchanged);
    }

    public List<TrackItem> GetTracks(SmartPlaylistType playlistType, string? searchQuery = null)
    {
        var whereClause = playlistType switch
        {
            SmartPlaylistType.NeverPlayed => "missing = 0 AND play_count = 0",
            SmartPlaylistType.ForgottenTracks => "missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL",
            SmartPlaylistType.RecentlyPlayed => "missing = 0 AND last_played_at IS NOT NULL",
            SmartPlaylistType.LovedTracks => "missing = 0 AND is_liked = 1",
            _ => "missing = 0"
        };

        var orderClause = playlistType switch
        {
            SmartPlaylistType.ForgottenTracks => "last_played_at ASC, play_count ASC",
            SmartPlaylistType.RecentlyPlayed => "last_played_at DESC LIMIT 100",
            SmartPlaylistType.LovedTracks => "COALESCE(last_played_at, indexed_at) DESC, title ASC",
            _ => "artist ASC, album ASC, COALESCE(track_number, 9999) ASC, title ASC"
        };

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        cmd.CommandText = $@"
            SELECT id, file_path, file_name, file_mtime_ticks, file_size, title, artist, album,
                   track_number, duration_sec, format, sample_rate, bit_depth, cover_art,
                   is_liked, play_count, last_played_at, missing
            FROM tracks
            WHERE {whereClause}
            ORDER BY {orderClause}";

        var list = new List<TrackItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new TrackItem
            {
                Id = r.GetInt64(0),
                FilePath = r.GetString(1),
                FileName = r.GetString(2),
                FileMtimeUtcTicks = r.GetInt64(3),
                FileSize = r.GetInt64(4),
                Title = r.GetString(5),
                Artist = r.GetString(6),
                Album = r.GetString(7),
                TrackNumber = r.IsDBNull(8) ? null : r.GetInt32(8),
                DurationSeconds = r.GetDouble(9),
                Format = Enum.TryParse<AudioFormat>(r.GetString(10), true, out var fmt) ? fmt : AudioFormat.MP3,
                SampleRate = r.IsDBNull(11) ? null : r.GetInt32(11),
                BitDepth = r.IsDBNull(12) ? null : r.GetInt32(12),
                CoverArtBytes = r.IsDBNull(13) ? null : (byte[])r[13],
                IsLiked = r.GetInt32(14) == 1,
                PlayCount = r.GetInt32(15),
                LastPlayedAt = r.IsDBNull(16) ? null : DateTimeOffset.Parse(r.GetString(16)),
                Missing = r.GetInt32(17) == 1
            });
        }
        return list;
    }

    public void RecordPlay(long trackId, double listenedSeconds)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = @"
                UPDATE tracks
                SET play_count = play_count + 1, last_played_at = $now, updated_at = $now
                WHERE id = $id";
            upd.Parameters.AddWithValue("$now", now);
            upd.Parameters.AddWithValue("$id", trackId);
            upd.ExecuteNonQuery();
        }

        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = @"
                INSERT INTO play_events (track_id, played_at, duration_listened_sec)
                VALUES ($id, $now, $sec)";
            ins.Parameters.AddWithValue("$id", trackId);
            ins.Parameters.AddWithValue("$now", now);
            ins.Parameters.AddWithValue("$sec", listenedSeconds);
            ins.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void ToggleLike(long trackId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tracks SET is_liked = CASE WHEN is_liked = 1 THEN 0 ELSE 1 END WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", trackId);
        cmd.ExecuteNonQuery();
    }

    public List<ScrobbleProviderConfig> GetProviders()
    {
        var list = new List<ScrobbleProviderConfig>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, display_name, enabled, username, api_key, api_secret, session_key, user_token, last_sync_at
            FROM scrobble_providers";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ScrobbleProviderConfig
            {
                Kind = Enum.Parse<ScrobbleProviderKind>(r.GetString(0)),
                DisplayName = r.GetString(1),
                Enabled = r.GetInt32(2) == 1,
                Username = r.GetString(3),
                ApiKey = r.GetString(4),
                ApiSecret = r.GetString(5),
                SessionKey = r.GetString(6),
                UserToken = r.GetString(7),
                LastSyncAt = r.IsDBNull(8) ? null : DateTimeOffset.Parse(r.GetString(8))
            });
        }
        return list;
    }

    public void SaveProvider(ScrobbleProviderConfig cfg)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE scrobble_providers
            SET enabled = $en, username = $user, api_key = $key, api_secret = $sec, session_key = $sk, user_token = $tok
            WHERE id = $id";
        cmd.Parameters.AddWithValue("$en", cfg.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$user", cfg.Username);
        cmd.Parameters.AddWithValue("$key", cfg.ApiKey);
        cmd.Parameters.AddWithValue("$sec", cfg.ApiSecret);
        cmd.Parameters.AddWithValue("$sk", cfg.SessionKey);
        cmd.Parameters.AddWithValue("$tok", cfg.UserToken);
        cmd.Parameters.AddWithValue("$id", cfg.Kind.ToString());
        cmd.ExecuteNonQuery();
    }

    public long EnqueueScrobble(ScrobbleQueueEntry entry)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO scrobble_queue (
                provider, track_id, artist, title, album, duration_sec, listened_at, status, attempts, created_at
            ) VALUES ($prov, $tid, $artist, $title, $album, $dur, $ts, 'pending', 0, $now);
            SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$prov", entry.Provider.ToString());
        cmd.Parameters.AddWithValue("$tid", (object?)entry.TrackId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$artist", entry.Artist);
        cmd.Parameters.AddWithValue("$title", entry.Title);
        cmd.Parameters.AddWithValue("$album", entry.Album);
        cmd.Parameters.AddWithValue("$dur", entry.DurationSeconds);
        cmd.Parameters.AddWithValue("$ts", entry.ListenedAtUnix);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public void UpdateScrobbleStatus(long id, string status, string? error)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE scrobble_queue
            SET status = $st, error_message = $err, attempts = attempts + 1
            WHERE id = $id";
        cmd.Parameters.AddWithValue("$st", status);
        cmd.Parameters.AddWithValue("$err", (object?)error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
}
