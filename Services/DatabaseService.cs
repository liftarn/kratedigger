using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KrateDigger.Models;
using Microsoft.Data.Sqlite;

namespace KrateDigger.Services;

public sealed class DatabaseService
{
    private readonly string _connectionString;
    public string DatabasePath { get; }

    public DatabaseService(string? customDbPath = null)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "KrateDigger");
        Directory.CreateDirectory(dir);
        DatabasePath = customDbPath ?? Path.Combine(dir, "kratedigger.db");
        if (customDbPath is null)
        {
            TryMigrateLegacyDatabase(DatabasePath, appData);
        }
        _connectionString = $"Data Source={DatabasePath};Pooling=True;Default Timeout=10";
        InitializeSchema();
    }

    private static void TryMigrateLegacyDatabase(string targetDbPath, string localAppData)
    {
        if (File.Exists(targetDbPath)) return;

        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var candidates = new[]
        {
            Path.Combine(roamingAppData, "KrateDigger", "kratedigger.db"),
            Path.Combine(localAppData, "Kratedigger", "kratedigger.db"),
            Path.Combine(localAppData, "AetherAudio", "aether.db"),
            Path.Combine(AppContext.BaseDirectory, "kratedigger.db"),
            Path.Combine(AppContext.BaseDirectory, "data", "kratedigger.db"),
            Path.Combine(AppContext.BaseDirectory, "data", "aether.db"),
        };

        foreach (var src in candidates)
        {
            if (string.Equals(src, targetDbPath, StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(src)) continue;
            try
            {
                File.Copy(src, targetDbPath, overwrite: false);
                if (File.Exists(src + "-wal")) File.Copy(src + "-wal", targetDbPath + "-wal", overwrite: false);
                if (File.Exists(src + "-shm")) File.Copy(src + "-shm", targetDbPath + "-shm", overwrite: false);
                return;
            }
            catch
            {
                // Keep looking if copy fails
            }
        }
    }

    public void FlushAndClose()
    {
        try
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Best effort WAL checkpoint on shutdown
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            PRAGMA busy_timeout = 5000;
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

            CREATE TABLE IF NOT EXISTS playlists (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                color_dot TEXT NOT NULL DEFAULT '#6366f1',
                position INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS playlist_tracks (
                playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
                track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                added_at TEXT NOT NULL,
                PRIMARY KEY (playlist_id, track_id)
            );

            CREATE TABLE IF NOT EXISTS never_played_selection (
                track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS forgotten_selection (
                track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS random_mix_selection (
                track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                pending_removal INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS smart_temp_exclusions (
                playlist_key TEXT NOT NULL,
                track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                excluded_at TEXT NOT NULL,
                PRIMARY KEY (playlist_key, track_id)
            );

            CREATE TABLE IF NOT EXISTS smart_playlist_order (
                playlist_key TEXT NOT NULL,
                track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (playlist_key, track_id)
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

            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('theme_mode', 'Dark');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('music_directory', '');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('scan_on_startup', 'true');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('last_indexed_at', '');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('volume', '0.85');
            INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES ('LastFm', 'Last.fm');
            INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES ('LibreFm', 'Libre.fm');
            INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES ('ListenBrainz', 'ListenBrainz');

            CREATE INDEX IF NOT EXISTS idx_tracks_missing_play ON tracks(missing, play_count);
            CREATE INDEX IF NOT EXISTS idx_tracks_last_played ON tracks(last_played_at);
            CREATE INDEX IF NOT EXISTS idx_tracks_liked ON tracks(is_liked);
            CREATE INDEX IF NOT EXISTS idx_tracks_artist_album ON tracks(artist, album);
            CREATE INDEX IF NOT EXISTS idx_play_events_played_at ON play_events(played_at);
            CREATE INDEX IF NOT EXISTS idx_play_events_track_id ON play_events(track_id);
        ";
        cmd.ExecuteNonQuery();

        EnsureColumn(conn, "tracks", "album_artist", "TEXT");
        EnsureColumn(conn, "tracks", "mbid_recording", "TEXT");
        EnsureColumn(conn, "tracks", "mbid_release", "TEXT");
        EnsureColumn(conn, "tracks", "mbid_artist", "TEXT");
        EnsureColumn(conn, "tracks", "needs_enrichment", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn, "scrobble_queue", "mbid_recording", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "scrobble_queue", "mbid_release", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "scrobble_queue", "mbid_artist", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "random_mix_selection", "pending_removal", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn, "playlists", "position", "INTEGER NOT NULL DEFAULT 0");

        using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.CommandText = @"
                CREATE INDEX IF NOT EXISTS idx_tracks_artist_nocase ON tracks(artist COLLATE NOCASE, missing);
                CREATE INDEX IF NOT EXISTS idx_tracks_album_nocase ON tracks(album COLLATE NOCASE, missing);
                CREATE INDEX IF NOT EXISTS idx_tracks_album_artist_nocase ON tracks(album_artist COLLATE NOCASE, missing);";
            idxCmd.ExecuteNonQuery();
        }

        using var repairCmd = conn.CreateCommand();
        repairCmd.CommandText = @"
            UPDATE tracks
            SET play_count = CASE
                WHEN (SELECT COUNT(*) FROM play_events pe WHERE pe.track_id = tracks.id) > 0
                    THEN (SELECT COUNT(*) FROM play_events pe WHERE pe.track_id = tracks.id)
                WHEN last_played_at IS NOT NULL AND last_played_at != ''
                    THEN 1
                ELSE 0
            END
            WHERE play_count < 0 OR play_count > 100000;";
        repairCmd.ExecuteNonQuery();
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using var pragma = conn.CreateCommand();
        pragma.CommandText = $"PRAGMA table_info({table})";
        using var r = pragma.ExecuteReader();
        while (r.Read())
        {
            if (!r.IsDBNull(1) && string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        r.Close();

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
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
        cmd.CommandText = "SELECT file_path, file_mtime_ticks, file_size, missing, COALESCE(needs_enrichment, 0) FROM tracks";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var path = reader.GetString(0);
            map[path] = new TrackFingerprint(
                path,
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetInt32(3) == 1,
                reader.GetInt32(4) == 1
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
                        file_path, file_name, file_mtime_ticks, file_size, title, artist, album, album_artist,
                        track_number, duration_sec, format, sample_rate, bit_depth, cover_art,
                        mbid_recording, mbid_release, mbid_artist,
                        is_liked, play_count, last_played_at, indexed_at, updated_at, missing, needs_enrichment
                    ) VALUES (
                        $path, $fname, $mtime, $size, $title, $artist, $album, $albumArtist,
                        $num, $dur, $fmt, $sr, $bd, $cover,
                        $mbRec, $mbRel, $mbArt,
                        0, 0, NULL, $now, $now, 0, 0
                    )";
                ins.Parameters.AddWithValue("$path", item.FilePath);
                ins.Parameters.AddWithValue("$fname", item.FileName);
                ins.Parameters.AddWithValue("$mtime", item.FileMtimeUtcTicks);
                ins.Parameters.AddWithValue("$size", item.FileSize);
                ins.Parameters.AddWithValue("$title", item.Title);
                ins.Parameters.AddWithValue("$artist", item.Artist);
                ins.Parameters.AddWithValue("$album", item.Album);
                ins.Parameters.AddWithValue("$albumArtist", string.IsNullOrWhiteSpace(item.AlbumArtist) ? DBNull.Value : item.AlbumArtist.Trim());
                ins.Parameters.AddWithValue("$num", (object?)item.TrackNumber ?? DBNull.Value);
                ins.Parameters.AddWithValue("$dur", item.DurationSeconds);
                ins.Parameters.AddWithValue("$fmt", item.Format.ToString());
                ins.Parameters.AddWithValue("$sr", (object?)item.SampleRate ?? DBNull.Value);
                ins.Parameters.AddWithValue("$bd", (object?)item.BitDepth ?? DBNull.Value);
                ins.Parameters.AddWithValue("$cover", (object?)item.CoverArtBytes ?? DBNull.Value);
                ins.Parameters.AddWithValue("$mbRec", (object?)item.MbidRecording ?? DBNull.Value);
                ins.Parameters.AddWithValue("$mbRel", (object?)item.MbidRelease ?? DBNull.Value);
                ins.Parameters.AddWithValue("$mbArt", (object?)item.MbidArtist ?? DBNull.Value);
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
                        album_artist = $albumArtist,
                        track_number = $num,
                        duration_sec = $dur,
                        format = $fmt,
                        sample_rate = $sr,
                        bit_depth = $bd,
                        cover_art = COALESCE($cover, cover_art),
                        mbid_recording = $mbRec,
                        mbid_release = $mbRel,
                        mbid_artist = $mbArt,
                        updated_at = $now,
                        missing = 0,
                        needs_enrichment = 0
                    WHERE id = $id";
                upd.Parameters.AddWithValue("$fname", item.FileName);
                upd.Parameters.AddWithValue("$mtime", item.FileMtimeUtcTicks);
                upd.Parameters.AddWithValue("$size", item.FileSize);
                upd.Parameters.AddWithValue("$title", item.Title);
                upd.Parameters.AddWithValue("$artist", item.Artist);
                upd.Parameters.AddWithValue("$album", item.Album);
                upd.Parameters.AddWithValue("$albumArtist", string.IsNullOrWhiteSpace(item.AlbumArtist) ? DBNull.Value : item.AlbumArtist.Trim());
                upd.Parameters.AddWithValue("$num", (object?)item.TrackNumber ?? DBNull.Value);
                upd.Parameters.AddWithValue("$dur", item.DurationSeconds);
                upd.Parameters.AddWithValue("$fmt", item.Format.ToString());
                upd.Parameters.AddWithValue("$sr", (object?)item.SampleRate ?? DBNull.Value);
                upd.Parameters.AddWithValue("$bd", (object?)item.BitDepth ?? DBNull.Value);
                upd.Parameters.AddWithValue("$cover", (object?)item.CoverArtBytes ?? DBNull.Value);
                upd.Parameters.AddWithValue("$mbRec", (object?)item.MbidRecording ?? DBNull.Value);
                upd.Parameters.AddWithValue("$mbRel", (object?)item.MbidRelease ?? DBNull.Value);
                upd.Parameters.AddWithValue("$mbArt", (object?)item.MbidArtist ?? DBNull.Value);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", id);
                upd.ExecuteNonQuery();

                using (var clearNew = conn.CreateCommand())
                {
                    clearNew.Transaction = tx;
                    clearNew.CommandText = "DELETE FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks' AND track_id = $id";
                    clearNew.Parameters.AddWithValue("$id", id);
                    clearNew.ExecuteNonQuery();
                }

                if (wasMissing) restored++;
                else updated++;
            }
        }

        if (added > 0 || restored > 0)
        {
            using var clearDyn = conn.CreateCommand();
            clearDyn.Transaction = tx;
            clearDyn.CommandText = "DELETE FROM smart_temp_exclusions WHERE playlist_key IN ('never_played', 'random_mix', 'forgotten')";
            clearDyn.ExecuteNonQuery();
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
        if (fullScan || added > 0 || updated > 0 || restored > 0)
        {
            SetSetting("last_indexed_at", now);
        }
        var unchanged = Math.Max(0, presentPaths.Count - added - updated - restored);
        return new SyncSummary(added, updated, restored, markedMissing, unchanged);
    }

    public SmartPlaylistCounts GetSmartCounts(long? preserveNeverPlayedId = null)
    {
        var preserveId = preserveNeverPlayedId ?? -1L;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT
                COUNT(*) FILTER (WHERE missing = 0) AS library_count,
                COUNT(*) FILTER (
                    WHERE missing = 0
                      AND (
                          play_count = 0
                          OR (id = $preserveId AND id IN (SELECT track_id FROM never_played_selection))
                      )
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')
                ) AS never_played,
                COUNT(*) FILTER (
                    WHERE missing = 0
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks')
                ) AS newest_tracks,
                COUNT(*) FILTER (
                    WHERE missing = 0
                      AND play_count > 0
                      AND last_played_at IS NOT NULL
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
                ) AS forgotten,
                COUNT(*) FILTER (
                    WHERE missing = 0
                      AND last_played_at IS NOT NULL
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'recently_played')
                ) AS recently_played,
                COUNT(*) FILTER (
                    WHERE missing = 0
                      AND is_liked = 1
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'loved')
                ) AS loved,
                COUNT(*) FILTER (
                    WHERE missing = 0
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')
                ) AS random_mix
            FROM tracks";
        cmd.Parameters.AddWithValue("$preserveId", preserveId);

        using var r = cmd.ExecuteReader();
        if (r.Read())
        {
            var library = r.GetInt32(0);
            var neverPlayed = Math.Min(20, r.GetInt32(1));
            var newestTracks = Math.Min(20, r.GetInt32(2));
            var forgotten = Math.Min(20, r.GetInt32(3));
            var recent = Math.Min(20, r.GetInt32(4));
            var loved = r.GetInt32(5);
            var randomMix = Math.Min(20, r.GetInt32(6));
            return new SmartPlaylistCounts(
                library,
                neverPlayed,
                newestTracks,
                forgotten,
                recent,
                loved,
                randomMix);
        }
        return new SmartPlaylistCounts(0, 0, 0, 0, 0, 0, 0);
    }

    public void SyncNeverPlayedSelection(long? preserveTrackId = null, long? excludeTrackId = null)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        SyncNeverPlayedSelection(conn, tx, preserveTrackId, excludeTrackId);
        tx.Commit();
    }

    private static void SyncNeverPlayedSelection(
        SqliteConnection conn,
        SqliteTransaction? tx = null,
        long? preserveTrackId = null,
        long? excludeTrackId = null)
    {
        const int targetCount = 20;
        var preserveId = preserveTrackId ?? -1L;
        var excludeId = excludeTrackId ?? -1L;

        int existingCount;
        int validCount;
        using (var chk = conn.CreateCommand())
        {
            chk.Transaction = tx;
            chk.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM never_played_selection),
                    (SELECT COUNT(*)
                     FROM never_played_selection nps
                     JOIN tracks t ON t.id = nps.track_id
                     WHERE t.missing = 0
                       AND t.id != $excludeId
                       AND (t.play_count = 0 OR t.id = $preserveId)
                       AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played'))";
            chk.Parameters.AddWithValue("$preserveId", preserveId);
            chk.Parameters.AddWithValue("$excludeId", excludeId);
            using var r = chk.ExecuteReader();
            r.Read();
            existingCount = r.GetInt32(0);
            validCount = r.GetInt32(1);
        }

        if (existingCount == validCount && existingCount == targetCount)
        {
            return;
        }

        if (existingCount > validCount)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = @"
                DELETE FROM never_played_selection
                WHERE track_id = $excludeId
                   OR track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')
                   OR track_id NOT IN (
                    SELECT id FROM tracks WHERE missing = 0 AND (play_count = 0 OR id = $preserveId)
                )";
            del.Parameters.AddWithValue("$preserveId", preserveId);
            del.Parameters.AddWithValue("$excludeId", excludeId);
            del.ExecuteNonQuery();
            existingCount = validCount;
        }

        if (existingCount < targetCount)
        {
            var candidateIds = new List<long>(targetCount - existingCount);
            using (var pick = conn.CreateCommand())
            {
                pick.Transaction = tx;
                pick.CommandText = @"
                    SELECT id
                    FROM tracks
                    WHERE missing = 0 AND play_count = 0
                      AND id != $excludeId
                      AND id NOT IN (SELECT track_id FROM never_played_selection)
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')
                    ORDER BY RANDOM()
                    LIMIT $needed";
                pick.Parameters.AddWithValue("$excludeId", excludeId);
                pick.Parameters.AddWithValue("$needed", targetCount - existingCount);
                using var r = pick.ExecuteReader();
                while (r.Read())
                {
                    candidateIds.Add(r.GetInt64(0));
                }
            }

            if (candidateIds.Count > 0)
            {
                int nextPos;
                using (var maxCmd = conn.CreateCommand())
                {
                    maxCmd.Transaction = tx;
                    maxCmd.CommandText = "SELECT COALESCE(MAX(position), -1) FROM never_played_selection";
                    nextPos = Convert.ToInt32(maxCmd.ExecuteScalar()) + 1;
                }

                foreach (var id in candidateIds)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT OR IGNORE INTO never_played_selection (track_id, position) VALUES ($id, $pos)";
                    ins.Parameters.AddWithValue("$id", id);
                    ins.Parameters.AddWithValue("$pos", nextPos++);
                    ins.ExecuteNonQuery();
                }
            }
        }
        else if (existingCount > targetCount)
        {
            using var trim = conn.CreateCommand();
            trim.Transaction = tx;
            trim.CommandText = @"
                DELETE FROM never_played_selection
                WHERE track_id NOT IN (
                    SELECT track_id FROM never_played_selection ORDER BY position ASC LIMIT $limit
                )";
            trim.Parameters.AddWithValue("$limit", targetCount);
            trim.ExecuteNonQuery();
        }
    }

    private static void SyncForgottenSelection(SqliteConnection conn, SqliteTransaction? tx = null, long? excludeTrackId = null)
    {
        const int targetCount = 20;

        if (!excludeTrackId.HasValue)
        {
            using var chk = conn.CreateCommand();
            chk.Transaction = tx;
            chk.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM forgotten_selection),
                    (SELECT COUNT(*)
                     FROM forgotten_selection fs
                     JOIN tracks t ON t.id = fs.track_id
                     WHERE t.missing = 0
                       AND t.play_count > 0
                       AND t.last_played_at IS NOT NULL
                       AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten'))";
            using var r = chk.ExecuteReader();
            if (r.Read() && r.GetInt32(0) == targetCount && r.GetInt32(1) == targetCount)
            {
                return;
            }
        }

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            if (excludeTrackId.HasValue)
            {
                del.CommandText = @"
                    DELETE FROM forgotten_selection
                    WHERE track_id = $excl
                       OR track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
                       OR track_id NOT IN (
                        SELECT id FROM tracks WHERE missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL
                    )";
                del.Parameters.AddWithValue("$excl", excludeTrackId.Value);
            }
            else
            {
                del.CommandText = @"
                    DELETE FROM forgotten_selection
                    WHERE track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
                       OR track_id NOT IN (
                        SELECT id FROM tracks WHERE missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL
                    )";
            }
            del.ExecuteNonQuery();
        }

        int currentCount;
        using (var cnt = conn.CreateCommand())
        {
            cnt.Transaction = tx;
            cnt.CommandText = "SELECT COUNT(*) FROM forgotten_selection";
            currentCount = Convert.ToInt32(cnt.ExecuteScalar());
        }

        if (currentCount < targetCount)
        {
            var candidateIds = new List<long>(targetCount - currentCount);
            using (var pick = conn.CreateCommand())
            {
                pick.Transaction = tx;
                var orderExpr = excludeTrackId.HasValue
                    ? "CASE WHEN id = $excl THEN 1 ELSE 0 END ASC, last_played_at ASC, play_count ASC"
                    : "last_played_at ASC, play_count ASC";
                pick.CommandText = $@"
                    SELECT id
                    FROM tracks
                    WHERE missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL
                      AND id NOT IN (SELECT track_id FROM forgotten_selection)
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
                    ORDER BY {orderExpr}
                    LIMIT $needed";
                if (excludeTrackId.HasValue)
                {
                    pick.Parameters.AddWithValue("$excl", excludeTrackId.Value);
                }
                pick.Parameters.AddWithValue("$needed", targetCount - currentCount);
                using var r = pick.ExecuteReader();
                while (r.Read())
                {
                    candidateIds.Add(r.GetInt64(0));
                }
            }

            if (candidateIds.Count > 0)
            {
                int nextPos;
                using (var maxCmd = conn.CreateCommand())
                {
                    maxCmd.Transaction = tx;
                    maxCmd.CommandText = "SELECT COALESCE(MAX(position), -1) FROM forgotten_selection";
                    nextPos = Convert.ToInt32(maxCmd.ExecuteScalar()) + 1;
                }

                foreach (var id in candidateIds)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT OR IGNORE INTO forgotten_selection (track_id, position) VALUES ($id, $pos)";
                    ins.Parameters.AddWithValue("$id", id);
                    ins.Parameters.AddWithValue("$pos", nextPos++);
                    ins.ExecuteNonQuery();
                }
            }
        }
        else if (currentCount > targetCount)
        {
            using var trim = conn.CreateCommand();
            trim.Transaction = tx;
            trim.CommandText = @"
                DELETE FROM forgotten_selection
                WHERE track_id NOT IN (
                    SELECT track_id FROM forgotten_selection ORDER BY position ASC LIMIT $limit
                )";
            trim.Parameters.AddWithValue("$limit", targetCount);
            trim.ExecuteNonQuery();
        }
    }

    public void SyncRandomMixSelection(long? excludeTrackId = null)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        SyncRandomMixSelection(conn, tx, preserveTrackId: null, excludeTrackId: excludeTrackId);
        tx.Commit();
    }

    private static void SyncRandomMixSelection(
        SqliteConnection conn,
        SqliteTransaction? tx = null,
        long? preserveTrackId = null,
        long? excludeTrackId = null)
    {
        const int targetCount = 20;
        var preserveId = preserveTrackId ?? -1L;
        var excludeId = excludeTrackId ?? -1L;

        int existingCount;
        int validCount;
        using (var chk = conn.CreateCommand())
        {
            chk.Transaction = tx;
            chk.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM random_mix_selection),
                    (SELECT COUNT(*)
                     FROM random_mix_selection rms
                     JOIN tracks t ON t.id = rms.track_id
                     WHERE t.missing = 0
                       AND t.id != $excludeId
                       AND (rms.pending_removal = 0 OR t.id = $preserveId)
                       AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix'))";
            chk.Parameters.AddWithValue("$preserveId", preserveId);
            chk.Parameters.AddWithValue("$excludeId", excludeId);
            using var r = chk.ExecuteReader();
            r.Read();
            existingCount = r.GetInt32(0);
            validCount = r.GetInt32(1);
        }

        if (existingCount == validCount && existingCount == targetCount)
        {
            return;
        }

        if (existingCount > validCount)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = @"
                DELETE FROM random_mix_selection
                WHERE track_id = $excludeId
                   OR (pending_removal = 1 AND track_id != $preserveId)
                   OR track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')
                   OR track_id NOT IN (SELECT id FROM tracks WHERE missing = 0)";
            del.Parameters.AddWithValue("$preserveId", preserveId);
            del.Parameters.AddWithValue("$excludeId", excludeId);
            del.ExecuteNonQuery();
            existingCount = validCount;
        }

        if (existingCount < targetCount)
        {
            var candidateIds = new List<long>(targetCount - existingCount);
            using (var pick = conn.CreateCommand())
            {
                pick.Transaction = tx;
                pick.CommandText = @"
                    SELECT id
                    FROM tracks
                    WHERE missing = 0
                      AND id != $excludeId
                      AND id NOT IN (SELECT track_id FROM random_mix_selection)
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')
                    ORDER BY RANDOM()
                    LIMIT $needed";
                pick.Parameters.AddWithValue("$excludeId", excludeId);
                pick.Parameters.AddWithValue("$needed", targetCount - existingCount);
                using var r = pick.ExecuteReader();
                while (r.Read())
                {
                    candidateIds.Add(r.GetInt64(0));
                }
            }

            if (candidateIds.Count > 0)
            {
                int nextPos;
                using (var maxCmd = conn.CreateCommand())
                {
                    maxCmd.Transaction = tx;
                    maxCmd.CommandText = "SELECT COALESCE(MAX(position), -1) FROM random_mix_selection";
                    nextPos = Convert.ToInt32(maxCmd.ExecuteScalar()) + 1;
                }

                foreach (var id in candidateIds)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT OR IGNORE INTO random_mix_selection (track_id, position, pending_removal) VALUES ($id, $pos, 0)";
                    ins.Parameters.AddWithValue("$id", id);
                    ins.Parameters.AddWithValue("$pos", nextPos++);
                    ins.ExecuteNonQuery();
                }
            }
        }
        else if (existingCount > targetCount)
        {
            using var trim = conn.CreateCommand();
            trim.Transaction = tx;
            trim.CommandText = @"
                DELETE FROM random_mix_selection
                WHERE track_id NOT IN (
                    SELECT track_id FROM random_mix_selection ORDER BY position ASC LIMIT $limit
                )";
            trim.Parameters.AddWithValue("$limit", targetCount);
            trim.ExecuteNonQuery();
        }
    }

    private static string ResolveOrderBy(SortColumn sortColumn, bool sortAsc, string defaultOrder)
    {
        if (sortColumn == SortColumn.Default) return defaultOrder;
        var dir = sortAsc ? "ASC" : "DESC";
        return sortColumn switch
        {
            SortColumn.Title => $"title COLLATE NOCASE {dir}, artist COLLATE NOCASE ASC",
            SortColumn.Artist => $"artist COLLATE NOCASE {dir}, album COLLATE NOCASE ASC, COALESCE(track_number, 9999) ASC",
            SortColumn.Album => $"album COLLATE NOCASE {dir}, COALESCE(track_number, 9999) ASC, title COLLATE NOCASE ASC",
            SortColumn.Format => $"format {dir}, title COLLATE NOCASE ASC",
            SortColumn.PlayCount => $"play_count {dir}, title COLLATE NOCASE ASC",
            SortColumn.LastPlayedAt => $"COALESCE(last_played_at, '') {dir}, title COLLATE NOCASE ASC",
            SortColumn.DurationSeconds => $"duration_sec {dir}, title COLLATE NOCASE ASC",
            _ => defaultOrder
        };
    }

    private static DateTimeOffset? TryParseDate(SqliteDataReader r, int ordinal)
    {
        if (r.IsDBNull(ordinal)) return null;
        var raw = r.GetString(ordinal);
        return DateTimeOffset.TryParse(raw, out var dto) ? dto : null;
    }

    private static TrackItem ReadTrackRow(SqliteDataReader r, bool hasInlineCoverBlob)
    {
        byte[]? inlineCover = null;
        int coverLength = 0;
        if (hasInlineCoverBlob)
        {
            inlineCover = r.IsDBNull(13) ? null : (byte[])r[13];
            coverLength = inlineCover?.Length ?? 0;
        }
        else if (!r.IsDBNull(13))
        {
            coverLength = r.GetInt32(13);
        }

        return new TrackItem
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
            CoverArtBytes = inlineCover,
            CoverArtByteLength = coverLength,
            IsLiked = r.GetInt32(14) == 1,
            PlayCount = r.GetInt32(15),
            LastPlayedAt = TryParseDate(r, 16),
            Missing = r.GetInt32(17) == 1,
            MbidRecording = r.IsDBNull(18) ? null : r.GetString(18),
            MbidRelease = r.IsDBNull(19) ? null : r.GetString(19),
            MbidArtist = r.IsDBNull(20) ? null : r.GetString(20),
            NeedsEnrichment = r.GetInt32(21) == 1
        };
    }

    public byte[]? GetTrackCoverArt(long trackId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT cover_art FROM tracks WHERE id = $id LIMIT 1";
        cmd.Parameters.AddWithValue("$id", trackId);
        var val = cmd.ExecuteScalar();
        return val is byte[] bytes && bytes.Length > 0 ? bytes : null;
    }

    private static readonly Regex DiscSubfolderRegex = new(
        @"^(?:cd|disc|disk|vol(?:ume)?)\s*[-_.]?\s*\d+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> GenericCompilationArtists = new(StringComparer.OrdinalIgnoreCase)
    {
        "Various Artists", "Various", "VA", "V.A.", "Compilation", "Unknown Artist"
    };

    public static bool IsNonAlbumName(string? album)
    {
        if (string.IsNullOrWhiteSpace(album)) return true;
        var trimmed = album.Trim();
        return string.Equals(trimmed, "[standalone recordings]", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "standalone recordings", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeAlbumDirectory(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
        var normalizedPath = filePath.Replace('\\', '/');
        var lastSlash = normalizedPath.LastIndexOf('/');
        if (lastSlash <= 0) return string.Empty;

        var dir = normalizedPath[..lastSlash].TrimEnd('/');
        var folderSlash = dir.LastIndexOf('/');
        if (folderSlash >= 0)
        {
            var leaf = dir[(folderSlash + 1)..];
            if (DiscSubfolderRegex.IsMatch(leaf) && folderSlash > 0)
            {
                dir = dir[..folderSlash];
            }
        }
        return dir.ToLowerInvariant();
    }

    private static string ComputeAlbumGroupKey(
        string album,
        string? albumArtist,
        string? mbidRelease,
        string? filePath)
    {
        var albumKey = album.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(mbidRelease))
        {
            return $"mb:{albumKey}|{mbidRelease.Trim().ToLowerInvariant()}";
        }
        if (!string.IsNullOrWhiteSpace(albumArtist))
        {
            return $"aa:{albumKey}|{albumArtist.Trim().ToLowerInvariant()}";
        }
        var dir = NormalizeAlbumDirectory(filePath);
        return $"dir:{albumKey}|{dir}";
    }

    private static (string DisplayArtist, bool CanOpenArtist) ResolveAlbumArtistDisplay(
        IReadOnlyCollection<(string Artist, string? AlbumArtist)> tracks)
    {
        if (tracks.Count == 0)
        {
            return ("Unknown Artist", false);
        }

        var albumArtistCounts = new Dictionary<string, (string Canonical, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, aa) in tracks)
        {
            var trimmed = aa?.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            if (albumArtistCounts.TryGetValue(trimmed, out var cur))
            {
                albumArtistCounts[trimmed] = (cur.Canonical, cur.Count + 1);
            }
            else
            {
                albumArtistCounts[trimmed] = (trimmed, 1);
            }
        }

        if (albumArtistCounts.Count > 0)
        {
            var topAa = albumArtistCounts.Values
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Canonical, StringComparer.OrdinalIgnoreCase)
                .First()
                .Canonical;

            if (GenericCompilationArtists.Contains(topAa))
            {
                return (string.Equals(topAa, "Unknown Artist", StringComparison.OrdinalIgnoreCase)
                    ? "Unknown Artist"
                    : "Various Artists", false);
            }
            return (topAa, true);
        }

        var artistCounts = new Dictionary<string, (string Canonical, int Count)>(StringComparer.OrdinalIgnoreCase);
        var totalTracks = tracks.Count;
        foreach (var (art, _) in tracks)
        {
            var trimmed = art?.Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "Unknown Artist", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (artistCounts.TryGetValue(trimmed, out var cur))
            {
                artistCounts[trimmed] = (cur.Canonical, cur.Count + 1);
            }
            else
            {
                artistCounts[trimmed] = (trimmed, 1);
            }
        }

        if (artistCounts.Count == 0)
        {
            return ("Unknown Artist", false);
        }

        if (artistCounts.Count == 1)
        {
            var single = artistCounts.Values.First().Canonical;
            return GenericCompilationArtists.Contains(single)
                ? (single, false)
                : (single, true);
        }

        var topArtist = artistCounts.Values
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Canonical, StringComparer.OrdinalIgnoreCase)
            .First();

        if (topArtist.Count * 2 > totalTracks && !GenericCompilationArtists.Contains(topArtist.Canonical))
        {
            return (topArtist.Canonical, true);
        }

        return ("Various Artists", false);
    }

    private sealed class AlbumTrackMeta
    {
        public long Id { get; init; }
        public string Album { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public string AlbumArtist { get; init; } = string.Empty;
        public string MbidRelease { get; init; } = string.Empty;
        public string FilePath { get; init; } = string.Empty;
        public int PlayCount { get; init; }
        public double DurationSeconds { get; init; }
        public int CoverLength { get; init; }
    }

    private static (List<long> TrackIds, string DisplayArtist, bool CanOpenArtist, string? SampleFilePath, string? SampleMbidRelease) ResolveAlbumGroup(
        SqliteConnection conn,
        string albumName,
        string? artistHint,
        string? filePathHint,
        string? mbidReleaseHint)
    {
        var candidates = new List<AlbumTrackMeta>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path
                FROM tracks
                WHERE missing = 0 AND album = $album COLLATE NOCASE
                ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            cmd.Parameters.AddWithValue("$album", albumName.Trim());
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                candidates.Add(new AlbumTrackMeta
                {
                    Id = r.GetInt64(0),
                    Album = r.GetString(1),
                    Artist = r.GetString(2),
                    AlbumArtist = r.GetString(3),
                    MbidRelease = r.GetString(4),
                    FilePath = r.GetString(5)
                });
            }
        }

        if (candidates.Count == 0)
        {
            return ([], artistHint?.Trim() ?? string.Empty, !string.IsNullOrWhiteSpace(artistHint) && !GenericCompilationArtists.Contains(artistHint.Trim()), null, null);
        }

        var groups = candidates
            .GroupBy(c => ComputeAlbumGroupKey(c.Album, c.AlbumArtist, c.MbidRelease, c.FilePath), StringComparer.Ordinal)
            .Select(g => g.ToList())
            .ToList();

        List<AlbumTrackMeta> selectedGroup;
        if (groups.Count == 1)
        {
            selectedGroup = groups[0];
        }
        else
        {
            List<AlbumTrackMeta>? matched = null;

            if (!string.IsNullOrWhiteSpace(mbidReleaseHint))
            {
                var mbHint = mbidReleaseHint.Trim();
                matched = groups.FirstOrDefault(g => g.Any(t => string.Equals(t.MbidRelease, mbHint, StringComparison.OrdinalIgnoreCase)));
            }

            if (matched is null && !string.IsNullOrWhiteSpace(filePathHint))
            {
                var dirHint = NormalizeAlbumDirectory(filePathHint);
                if (!string.IsNullOrEmpty(dirHint))
                {
                    matched = groups.FirstOrDefault(g => g.Any(t => string.Equals(NormalizeAlbumDirectory(t.FilePath), dirHint, StringComparison.Ordinal)));
                }
            }

            if (matched is null && !string.IsNullOrWhiteSpace(artistHint))
            {
                var artHint = artistHint.Trim();
                if (GenericCompilationArtists.Contains(artHint))
                {
                    matched = groups.FirstOrDefault(g =>
                        !ResolveAlbumArtistDisplay(g.Select(t => (t.Artist, (string?)t.AlbumArtist)).ToList()).CanOpenArtist);
                }
                else
                {
                    matched = groups.FirstOrDefault(g =>
                        string.Equals(ResolveAlbumArtistDisplay(g.Select(t => (t.Artist, (string?)t.AlbumArtist)).ToList()).DisplayArtist, artHint, StringComparison.OrdinalIgnoreCase));
                    matched ??= groups.FirstOrDefault(g =>
                        g.Any(t => string.Equals(t.Artist, artHint, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(t.AlbumArtist, artHint, StringComparison.OrdinalIgnoreCase)));
                }
            }

            selectedGroup = matched ?? groups[0];
        }

        var (displayArtist, canOpenArtist) = ResolveAlbumArtistDisplay(
            selectedGroup.Select(t => (t.Artist, (string?)t.AlbumArtist)).ToList());
        var sampleFilePath = selectedGroup.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.FilePath))?.FilePath;
        var sampleMbid = selectedGroup.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.MbidRelease))?.MbidRelease;

        return (
            selectedGroup.Select(t => t.Id).ToList(),
            displayArtist,
            canOpenArtist,
            sampleFilePath,
            string.IsNullOrWhiteSpace(sampleMbid) ? null : sampleMbid
        );
    }

    public List<byte[]> GetPlaylistHeaderCovers(
        NavDestinationKind dest,
        SmartPlaylistType smartType,
        long? playlistId,
        string? searchQuery = null,
        long? preserveNeverPlayedId = null,
        long? preserveRandomMixId = null,
        string? artistName = null,
        string? albumName = null,
        string? albumFilePath = null,
        string? albumMbidRelease = null)
    {
        var list = new List<byte[]>(4);
        if (dest == NavDestinationKind.Library || dest == NavDestinationKind.Statistics || dest == NavDestinationKind.Settings)
        {
            return list;
        }

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        if (dest == NavDestinationKind.Artist)
        {
            if (string.IsNullOrWhiteSpace(artistName)) return list;
            cmd.Parameters.AddWithValue("$artist", artistName.Trim());
            var whereClause = "missing = 0 AND artist = $artist COLLATE NOCASE AND cover_art IS NOT NULL AND length(cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }
            cmd.CommandText = $@"
                SELECT cover_art
                FROM tracks
                WHERE id IN (
                    SELECT MIN(id)
                    FROM tracks
                    WHERE {whereClause}
                    GROUP BY LOWER(album)
                    ORDER BY MIN(album) COLLATE NOCASE ASC
                    LIMIT 4
                )
                ORDER BY album COLLATE NOCASE ASC";
        }
        else if (dest == NavDestinationKind.Album)
        {
            if (string.IsNullOrWhiteSpace(albumName)) return list;
            var (matchedIds, _, _, _, _) = ResolveAlbumGroup(conn, albumName, artistName, albumFilePath, albumMbidRelease);
            if (matchedIds.Count == 0) return list;
            var idListSql = string.Join(",", matchedIds);
            var whereClause = $"missing = 0 AND id IN ({idListSql}) AND cover_art IS NOT NULL AND length(cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }
            cmd.CommandText = $@"
                SELECT cover_art
                FROM tracks
                WHERE {whereClause}
                ORDER BY COALESCE(track_number, 9999) ASC, id ASC
                LIMIT 1";
        }
        else if (dest == NavDestinationKind.UserPlaylist)
        {
            if (!playlistId.HasValue) return list;
            var whereClause = "pt.playlist_id = $pid AND t.missing = 0 AND t.cover_art IS NOT NULL AND length(t.cover_art) > 0";
            cmd.Parameters.AddWithValue("$pid", playlistId.Value);

            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            cmd.CommandText = $@"
                SELECT t.cover_art
                FROM playlist_tracks pt
                JOIN tracks t ON t.id = pt.track_id
                WHERE {whereClause}
                ORDER BY pt.position ASC, pt.added_at ASC
                LIMIT 4";
        }
        else if (smartType == SmartPlaylistType.NeverPlayed)
        {
            SyncNeverPlayedSelection(conn, null, preserveNeverPlayedId);
            var preserveId = preserveNeverPlayedId ?? -1L;
            cmd.Parameters.AddWithValue("$preserveId", preserveId);
            var whereClause = "t.missing = 0 AND (t.play_count = 0 OR t.id = $preserveId) AND t.cover_art IS NOT NULL AND length(t.cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            cmd.CommandText = $@"
                SELECT t.cover_art
                FROM never_played_selection nps
                JOIN tracks t ON t.id = nps.track_id
                WHERE {whereClause}
                ORDER BY nps.position ASC
                LIMIT 4";
        }
        else if (smartType == SmartPlaylistType.RandomMix)
        {
            SyncRandomMixSelection(conn, null, preserveRandomMixId);
            var preserveId = preserveRandomMixId ?? -1L;
            cmd.Parameters.AddWithValue("$preserveId", preserveId);
            var whereClause = "t.missing = 0 AND (rms.pending_removal = 0 OR t.id = $preserveId) AND t.cover_art IS NOT NULL AND length(t.cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            cmd.CommandText = $@"
                SELECT t.cover_art
                FROM random_mix_selection rms
                JOIN tracks t ON t.id = rms.track_id
                WHERE {whereClause}
                ORDER BY rms.position ASC
                LIMIT 4";
        }
        else if (smartType == SmartPlaylistType.ForgottenTracks)
        {
            SyncForgottenSelection(conn);
            var whereClause = "t.missing = 0 AND t.play_count > 0 AND t.last_played_at IS NOT NULL AND t.cover_art IS NOT NULL AND length(t.cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            cmd.CommandText = $@"
                SELECT t.cover_art
                FROM forgotten_selection fs
                JOIN tracks t ON t.id = fs.track_id
                WHERE {whereClause}
                ORDER BY fs.position ASC
                LIMIT 4";
        }
        else if (smartType == SmartPlaylistType.NewestTracks || smartType == SmartPlaylistType.RecentlyPlayed)
        {
            var key = smartType == SmartPlaylistType.NewestTracks ? "newest_tracks" : "recently_played";
            var innerWhere = smartType == SmartPlaylistType.NewestTracks
                ? "missing = 0 AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks')"
                : "missing = 0 AND last_played_at IS NOT NULL AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'recently_played')";
            var innerOrder = smartType == SmartPlaylistType.NewestTracks ? "indexed_at DESC, id DESC" : "last_played_at DESC";
            var outerWhere = "t.cover_art IS NOT NULL AND length(t.cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                outerWhere += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }
            var fallbackOrder = smartType == SmartPlaylistType.NewestTracks ? "t.indexed_at DESC, t.id DESC" : "t.last_played_at DESC";
            cmd.Parameters.AddWithValue("$skey", key);
            cmd.CommandText = $@"
                SELECT t.cover_art
                FROM (
                    SELECT *
                    FROM tracks
                    WHERE {innerWhere}
                    ORDER BY {innerOrder}
                    LIMIT 20
                ) t
                LEFT JOIN smart_playlist_order spo ON spo.playlist_key = $skey AND spo.track_id = t.id
                WHERE {outerWhere}
                ORDER BY CASE WHEN spo.position IS NOT NULL THEN 0 ELSE 1 END ASC, spo.position ASC, {fallbackOrder}
                LIMIT 4";
        }
        else if (smartType == SmartPlaylistType.LovedTracks)
        {
            var whereClause = "t.missing = 0 AND t.is_liked = 1 AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'loved') AND t.cover_art IS NOT NULL AND length(t.cover_art) > 0";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }
            cmd.CommandText = $@"
                SELECT t.cover_art
                FROM tracks t
                LEFT JOIN smart_playlist_order spo ON spo.playlist_key = 'loved' AND spo.track_id = t.id
                WHERE {whereClause}
                ORDER BY CASE WHEN spo.position IS NOT NULL THEN 0 ELSE 1 END ASC, spo.position ASC, COALESCE(t.last_played_at, t.indexed_at) DESC, t.title COLLATE NOCASE ASC
                LIMIT 4";
        }
        else
        {
            var whereClause = smartType switch
            {
                SmartPlaylistType.ForgottenTracks => "missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')",
                _ => "missing = 0"
            };
            whereClause += " AND cover_art IS NOT NULL AND length(cover_art) > 0";

            var orderClause = smartType switch
            {
                SmartPlaylistType.ForgottenTracks => "last_played_at ASC, play_count ASC",
                _ => "artist COLLATE NOCASE ASC, album COLLATE NOCASE ASC, COALESCE(track_number, 9999) ASC, title COLLATE NOCASE ASC"
            };

            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            cmd.CommandText = $@"
                SELECT cover_art
                FROM tracks
                WHERE {whereClause}
                ORDER BY {orderClause}
                LIMIT 4";
        }

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!r.IsDBNull(0) && r[0] is byte[] bytes && bytes.Length > 0)
            {
                list.Add(bytes);
            }
        }
        return list;
    }

    public LibraryQuerySummary GetLibraryQuerySummary(string? searchQuery = null)
    {
        using var conn = OpenConnection();
        var whereClause = "missing = 0";
        var hasSearch = !string.IsNullOrWhiteSpace(searchQuery);
        if (hasSearch)
        {
            whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
        }

        int totalCount = 0;
        double totalDuration = 0;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $@"
                SELECT COUNT(*), COALESCE(SUM(duration_sec), 0)
                FROM tracks
                WHERE {whereClause}";
            if (hasSearch) cmd.Parameters.AddWithValue("$q", $"%{searchQuery!.Trim()}%");
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                totalCount = r.GetInt32(0);
                totalDuration = r.GetDouble(1);
            }
        }

        var formats = new List<string>();
        using (var fmtCmd = conn.CreateCommand())
        {
            fmtCmd.CommandText = $@"
                SELECT DISTINCT format
                FROM tracks
                WHERE {whereClause}
                ORDER BY format ASC";
            if (hasSearch) fmtCmd.Parameters.AddWithValue("$q", $"%{searchQuery!.Trim()}%");
            using var r = fmtCmd.ExecuteReader();
            while (r.Read())
            {
                if (!r.IsDBNull(0))
                {
                    var fmt = r.GetString(0).Trim().ToUpperInvariant();
                    if (!string.IsNullOrEmpty(fmt)) formats.Add(fmt);
                }
            }
        }

        return new LibraryQuerySummary(totalCount, totalDuration, string.Join(" / ", formats));
    }

    public List<TrackItem> GetTracks(
        SmartPlaylistType playlistType,
        string? searchQuery = null,
        SortColumn sortColumn = SortColumn.Default,
        bool sortAsc = true,
        int? limit = null,
        long? preserveNeverPlayedId = null,
        long? preserveRandomMixId = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        if (playlistType == SmartPlaylistType.NeverPlayed)
        {
            SyncNeverPlayedSelection(conn, null, preserveNeverPlayedId);
            var preserveId = preserveNeverPlayedId ?? -1L;
            cmd.Parameters.AddWithValue("$preserveId", preserveId);

            var npWhere = "t.missing = 0 AND (t.play_count = 0 OR t.id = $preserveId)";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                npWhere += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            var npOrder = ResolveOrderBy(sortColumn, sortAsc, "nps.position ASC");
            cmd.CommandText = $@"
                SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                       t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                       t.is_liked, t.play_count, t.last_played_at, t.missing,
                       t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                FROM never_played_selection nps
                JOIN tracks t ON t.id = nps.track_id
                WHERE {npWhere}
                ORDER BY {npOrder}
                LIMIT 20";

            var npList = new List<TrackItem>(20);
            using var npr = cmd.ExecuteReader();
            while (npr.Read())
            {
                npList.Add(ReadTrackRow(npr, hasInlineCoverBlob: false));
            }
            return npList;
        }

        if (playlistType == SmartPlaylistType.RandomMix)
        {
            SyncRandomMixSelection(conn, null, preserveRandomMixId);
            var preserveId = preserveRandomMixId ?? -1L;
            cmd.Parameters.AddWithValue("$preserveId", preserveId);

            var rmWhere = "t.missing = 0 AND (rms.pending_removal = 0 OR t.id = $preserveId)";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                rmWhere += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            var rmOrder = ResolveOrderBy(sortColumn, sortAsc, "rms.position ASC");
            cmd.CommandText = $@"
                SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                       t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                       t.is_liked, t.play_count, t.last_played_at, t.missing,
                       t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                FROM random_mix_selection rms
                JOIN tracks t ON t.id = rms.track_id
                WHERE {rmWhere}
                ORDER BY {rmOrder}
                LIMIT 20";

            var rmList = new List<TrackItem>(20);
            using var rmr = cmd.ExecuteReader();
            while (rmr.Read())
            {
                rmList.Add(ReadTrackRow(rmr, hasInlineCoverBlob: false));
            }
            return rmList;
        }

        if (playlistType == SmartPlaylistType.ForgottenTracks)
        {
            SyncForgottenSelection(conn);

            var ftWhere = "t.missing = 0 AND t.play_count > 0 AND t.last_played_at IS NOT NULL";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                ftWhere += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            var ftOrder = ResolveOrderBy(sortColumn, sortAsc, "fs.position ASC");
            cmd.CommandText = $@"
                SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                       t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                       t.is_liked, t.play_count, t.last_played_at, t.missing,
                       t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                FROM forgotten_selection fs
                JOIN tracks t ON t.id = fs.track_id
                WHERE {ftWhere}
                ORDER BY {ftOrder}
                LIMIT 20";

            var ftList = new List<TrackItem>(20);
            using var ftr = cmd.ExecuteReader();
            while (ftr.Read())
            {
                ftList.Add(ReadTrackRow(ftr, hasInlineCoverBlob: false));
            }
            return ftList;
        }

        if (playlistType == SmartPlaylistType.NewestTracks)
        {
            var ntWhere = "1 = 1";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                ntWhere = "(t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            var ntOrder = ResolveOrderBy(sortColumn, sortAsc, "CASE WHEN spo.position IS NOT NULL THEN 0 ELSE 1 END ASC, spo.position ASC, t.indexed_at DESC, t.id DESC");
            cmd.CommandText = $@"
                SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                       t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                       t.is_liked, t.play_count, t.last_played_at, t.missing,
                       t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                FROM (
                    SELECT *
                    FROM tracks
                    WHERE missing = 0
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks')
                    ORDER BY indexed_at DESC, id DESC
                    LIMIT 20
                ) t
                LEFT JOIN smart_playlist_order spo ON spo.playlist_key = 'newest_tracks' AND spo.track_id = t.id
                WHERE {ntWhere}
                ORDER BY {ntOrder}";

            var ntList = new List<TrackItem>(20);
            using var ntr = cmd.ExecuteReader();
            while (ntr.Read())
            {
                ntList.Add(ReadTrackRow(ntr, hasInlineCoverBlob: false));
            }
            return ntList;
        }

        if (playlistType == SmartPlaylistType.RecentlyPlayed)
        {
            var rpWhere = "1 = 1";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                rpWhere = "(t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            var rpOrder = ResolveOrderBy(sortColumn, sortAsc, "CASE WHEN spo.position IS NOT NULL THEN 0 ELSE 1 END ASC, spo.position ASC, t.last_played_at DESC");
            cmd.CommandText = $@"
                SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                       t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                       t.is_liked, t.play_count, t.last_played_at, t.missing,
                       t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                FROM (
                    SELECT *
                    FROM tracks
                    WHERE missing = 0
                      AND last_played_at IS NOT NULL
                      AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'recently_played')
                    ORDER BY last_played_at DESC
                    LIMIT 20
                ) t
                LEFT JOIN smart_playlist_order spo ON spo.playlist_key = 'recently_played' AND spo.track_id = t.id
                WHERE {rpWhere}
                ORDER BY {rpOrder}";

            var rpList = new List<TrackItem>(20);
            using var rpr = cmd.ExecuteReader();
            while (rpr.Read())
            {
                rpList.Add(ReadTrackRow(rpr, hasInlineCoverBlob: false));
            }
            return rpList;
        }

        if (playlistType == SmartPlaylistType.LovedTracks)
        {
            var ltWhere = "t.missing = 0 AND t.is_liked = 1 AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'loved')";
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                ltWhere += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            var ltOrder = ResolveOrderBy(sortColumn, sortAsc, "CASE WHEN spo.position IS NOT NULL THEN 0 ELSE 1 END ASC, spo.position ASC, COALESCE(t.last_played_at, t.indexed_at) DESC, t.title COLLATE NOCASE ASC");
            cmd.CommandText = $@"
                SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                       t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                       t.is_liked, t.play_count, t.last_played_at, t.missing,
                       t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                FROM tracks t
                LEFT JOIN smart_playlist_order spo ON spo.playlist_key = 'loved' AND spo.track_id = t.id
                WHERE {ltWhere}
                ORDER BY {ltOrder}";

            var ltList = new List<TrackItem>();
            using var ltr = cmd.ExecuteReader();
            while (ltr.Read())
            {
                ltList.Add(ReadTrackRow(ltr, hasInlineCoverBlob: false));
            }
            return ltList;
        }

        var whereClause = playlistType switch
        {
            SmartPlaylistType.ForgottenTracks => "missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')",
            SmartPlaylistType.RecentlyPlayed => "missing = 0 AND last_played_at IS NOT NULL AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'recently_played')",
            SmartPlaylistType.LovedTracks => "missing = 0 AND is_liked = 1 AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'loved')",
            _ => "missing = 0"
        };

        var defaultOrder = playlistType switch
        {
            SmartPlaylistType.ForgottenTracks => "last_played_at ASC, play_count ASC",
            SmartPlaylistType.RecentlyPlayed => "last_played_at DESC",
            SmartPlaylistType.LovedTracks => "COALESCE(last_played_at, indexed_at) DESC, title COLLATE NOCASE ASC",
            _ => "artist COLLATE NOCASE ASC, album COLLATE NOCASE ASC, COALESCE(track_number, 9999) ASC, title COLLATE NOCASE ASC"
        };

        var orderClause = ResolveOrderBy(sortColumn, sortAsc, defaultOrder);
        var limitClause = playlistType == SmartPlaylistType.RecentlyPlayed || playlistType == SmartPlaylistType.NewestTracks
            ? "LIMIT 20"
            : (playlistType == SmartPlaylistType.Library && limit.HasValue && limit.Value > 0 ? "LIMIT $limit" : "");
        if (playlistType == SmartPlaylistType.Library && limit.HasValue && limit.Value > 0)
        {
            cmd.Parameters.AddWithValue("$limit", limit.Value);
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        cmd.CommandText = $@"
            SELECT id, file_path, file_name, file_mtime_ticks, file_size, title, artist, album,
                   track_number, duration_sec, format, sample_rate, bit_depth, COALESCE(length(cover_art), 0),
                   is_liked, play_count, last_played_at, missing,
                   mbid_recording, mbid_release, mbid_artist, COALESCE(needs_enrichment, 0)
            FROM tracks
            WHERE {whereClause}
            ORDER BY {orderClause}
            {limitClause}";

        var list = new List<TrackItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(ReadTrackRow(r, hasInlineCoverBlob: false));
        }
        return list;
    }

    public List<TrackItem> GetPlaylistTracks(
        long playlistId,
        string? searchQuery = null,
        SortColumn sortColumn = SortColumn.Default,
        bool sortAsc = true)
    {
        var whereClause = "pt.playlist_id = $pid AND t.missing = 0";
        var orderClause = ResolveOrderBy(sortColumn, sortAsc, "pt.position ASC, pt.added_at ASC");

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("$pid", playlistId);

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            whereClause += " AND (t.title LIKE $q OR t.artist LIKE $q OR t.album LIKE $q)";
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        cmd.CommandText = $@"
            SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                   t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                   t.is_liked, t.play_count, t.last_played_at, t.missing,
                   t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
            FROM playlist_tracks pt
            JOIN tracks t ON t.id = pt.track_id
            WHERE {whereClause}
            ORDER BY {orderClause}";

        var list = new List<TrackItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(ReadTrackRow(r, hasInlineCoverBlob: false));
        }
        return list;
    }

    public List<TrackItem> GetArtistTracks(
        string artist,
        string? searchQuery = null,
        SortColumn sortColumn = SortColumn.Default,
        bool sortAsc = true)
    {
        var whereClause = "missing = 0 AND artist = $artist COLLATE NOCASE";
        var orderClause = ResolveOrderBy(sortColumn, sortAsc, "album COLLATE NOCASE ASC, COALESCE(track_number, 9999) ASC, title COLLATE NOCASE ASC");

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("$artist", artist.Trim());

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        cmd.CommandText = $@"
            SELECT id, file_path, file_name, file_mtime_ticks, file_size, title, artist, album,
                   track_number, duration_sec, format, sample_rate, bit_depth, COALESCE(length(cover_art), 0),
                   is_liked, play_count, last_played_at, missing,
                   mbid_recording, mbid_release, mbid_artist, COALESCE(needs_enrichment, 0)
            FROM tracks
            WHERE {whereClause}
            ORDER BY {orderClause}";

        var list = new List<TrackItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(ReadTrackRow(r, hasInlineCoverBlob: false));
        }
        return list;
    }

    public AlbumTracksResult GetAlbumTracks(
        string album,
        string? artistHint = null,
        string? filePathHint = null,
        string? mbidReleaseHint = null,
        string? searchQuery = null,
        SortColumn sortColumn = SortColumn.Default,
        bool sortAsc = true)
    {
        using var conn = OpenConnection();
        var (matchedIds, displayArtist, canOpenArtist, sampleFilePath, sampleMbid) =
            ResolveAlbumGroup(conn, album, artistHint, filePathHint, mbidReleaseHint);

        if (matchedIds.Count == 0)
        {
            return new AlbumTracksResult([], displayArtist, canOpenArtist, sampleFilePath, sampleMbid);
        }

        var idListSql = string.Join(",", matchedIds);
        var whereClause = $"missing = 0 AND id IN ({idListSql})";
        var orderClause = ResolveOrderBy(sortColumn, sortAsc, "COALESCE(track_number, 9999) ASC, title COLLATE NOCASE ASC");

        using var cmd = conn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            whereClause += " AND (title LIKE $q OR artist LIKE $q OR album LIKE $q)";
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        cmd.CommandText = $@"
            SELECT id, file_path, file_name, file_mtime_ticks, file_size, title, artist, album,
                   track_number, duration_sec, format, sample_rate, bit_depth, COALESCE(length(cover_art), 0),
                   is_liked, play_count, last_played_at, missing,
                   mbid_recording, mbid_release, mbid_artist, COALESCE(needs_enrichment, 0)
            FROM tracks
            WHERE {whereClause}
            ORDER BY {orderClause}";

        var list = new List<TrackItem>(matchedIds.Count);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(ReadTrackRow(r, hasInlineCoverBlob: false));
        }
        return new AlbumTracksResult(list, displayArtist, canOpenArtist, sampleFilePath, sampleMbid);
    }

    public List<ArtistBrowseItem> GetLibraryArtists(string? searchQuery = null)
    {
        var whereClause = "missing = 0";
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            whereClause += " AND artist LIKE $q";
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        cmd.CommandText = $@"
            SELECT MIN(artist) AS artist_name,
                   COUNT(*) AS track_count,
                   COUNT(DISTINCT CASE
                       WHEN LOWER(TRIM(album)) IN ('[standalone recordings]', 'standalone recordings', '') THEN NULL
                       ELSE LOWER(album)
                   END) AS album_count,
                   COALESCE(SUM(play_count), 0) AS plays,
                   COALESCE(SUM(duration_sec), 0) AS total_dur,
                   MAX(CASE WHEN cover_art IS NOT NULL AND length(cover_art) > 0 THEN id ELSE 0 END) AS sample_track_id,
                   MAX(CASE WHEN cover_art IS NOT NULL AND length(cover_art) > 0 THEN length(cover_art) ELSE 0 END) AS sample_cover_len
            FROM tracks
            WHERE {whereClause}
            GROUP BY LOWER(artist)
            ORDER BY artist_name COLLATE NOCASE ASC";

        var list = new List<ArtistBrowseItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ArtistBrowseItem
            {
                Artist = r.GetString(0),
                TrackCount = r.GetInt32(1),
                AlbumCount = r.GetInt32(2),
                PlayCount = r.GetInt32(3),
                TotalDurationSeconds = r.GetDouble(4),
                SampleTrackId = r.GetInt64(5),
                CoverArtByteLength = r.GetInt32(6)
            });
        }
        return list;
    }

    public List<AlbumBrowseItem> GetLibraryAlbums(string? searchQuery = null, string? artistFilter = null)
    {
        var allRows = new List<AlbumTrackMeta>();
        var trimmedArtistFilter = artistFilter?.Trim();
        using var conn = OpenConnection();

        List<string>? filteredAlbums = null;
        if (!string.IsNullOrEmpty(trimmedArtistFilter))
        {
            filteredAlbums = new List<string>();
            var seenAlbums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var albumCmd = conn.CreateCommand();
            albumCmd.CommandText = @"
                SELECT DISTINCT album
                FROM tracks
                WHERE missing = 0
                  AND (artist = $artistFilter COLLATE NOCASE OR album_artist = $artistFilter COLLATE NOCASE)";
            albumCmd.Parameters.AddWithValue("$artistFilter", trimmedArtistFilter);
            using var ar = albumCmd.ExecuteReader();
            while (ar.Read())
            {
                var albumName = ar.GetString(0);
                if (!IsNonAlbumName(albumName) && seenAlbums.Add(albumName))
                {
                    filteredAlbums.Add(albumName);
                }
            }

            if (filteredAlbums.Count == 0)
            {
                return [];
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            if (filteredAlbums is { Count: > 0 and <= 200 })
            {
                var paramNames = new List<string>(filteredAlbums.Count);
                for (int i = 0; i < filteredAlbums.Count; i++)
                {
                    var pName = $"$alb{i}";
                    paramNames.Add(pName);
                    cmd.Parameters.AddWithValue(pName, filteredAlbums[i]);
                }

                cmd.CommandText = $@"
                    SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path,
                           play_count, duration_sec, COALESCE(length(cover_art), 0)
                    FROM tracks
                    WHERE missing = 0 AND album COLLATE NOCASE IN ({string.Join(",", paramNames)})
                    ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            }
            else if (!string.IsNullOrEmpty(trimmedArtistFilter))
            {
                cmd.Parameters.AddWithValue("$artistFilter", trimmedArtistFilter);
                cmd.CommandText = @"
                    SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path,
                           play_count, duration_sec, COALESCE(length(cover_art), 0)
                    FROM tracks
                    WHERE missing = 0
                      AND album COLLATE NOCASE IN (
                          SELECT DISTINCT album
                          FROM tracks
                          WHERE missing = 0
                            AND (artist = $artistFilter COLLATE NOCASE OR album_artist = $artistFilter COLLATE NOCASE)
                      )
                    ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            }
            else
            {
                cmd.CommandText = @"
                    SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path,
                           play_count, duration_sec, COALESCE(length(cover_art), 0)
                    FROM tracks
                    WHERE missing = 0
                    ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            }

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var albumName = r.GetString(1);
                if (IsNonAlbumName(albumName)) continue;

                allRows.Add(new AlbumTrackMeta
                {
                    Id = r.GetInt64(0),
                    Album = albumName,
                    Artist = r.GetString(2),
                    AlbumArtist = r.GetString(3),
                    MbidRelease = r.GetString(4),
                    FilePath = r.GetString(5),
                    PlayCount = r.GetInt32(6),
                    DurationSeconds = r.GetDouble(7),
                    CoverLength = r.GetInt32(8)
                });
            }
        }

        var trimmedQuery = searchQuery?.Trim();
        var list = new List<AlbumBrowseItem>();

        foreach (var group in allRows.GroupBy(
            t => ComputeAlbumGroupKey(t.Album, t.AlbumArtist, t.MbidRelease, t.FilePath),
            StringComparer.Ordinal))
        {
            var tracks = group.ToList();
            if (!string.IsNullOrEmpty(trimmedArtistFilter) &&
                !tracks.Any(t => string.Equals(t.Artist, trimmedArtistFilter, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(t.AlbumArtist, trimmedArtistFilter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var canonicalAlbum = tracks[0].Album;
            var (displayArtist, canOpenArtist) = ResolveAlbumArtistDisplay(
                tracks.Select(t => (t.Artist, (string?)t.AlbumArtist)).ToList());

            if (!string.IsNullOrEmpty(trimmedQuery))
            {
                var matchesQuery =
                    canonicalAlbum.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase) ||
                    displayArtist.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase) ||
                    tracks.Any(t =>
                        t.Artist.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase) ||
                        t.AlbumArtist.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase));
                if (!matchesQuery) continue;
            }

            var coverSample = tracks.FirstOrDefault(t => t.CoverLength > 0);
            var sampleFilePath = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.FilePath))?.FilePath ?? string.Empty;
            var sampleMbid = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.MbidRelease))?.MbidRelease;

            list.Add(new AlbumBrowseItem
            {
                Album = canonicalAlbum,
                Artist = displayArtist,
                CanOpenArtist = canOpenArtist,
                SampleFilePath = sampleFilePath,
                MbidRelease = string.IsNullOrWhiteSpace(sampleMbid) ? null : sampleMbid,
                TrackCount = tracks.Count,
                PlayCount = tracks.Sum(t => t.PlayCount),
                TotalDurationSeconds = tracks.Sum(t => t.DurationSeconds),
                SampleTrackId = coverSample?.Id ?? 0,
                CoverArtByteLength = coverSample?.CoverLength ?? 0
            });
        }

        list.Sort((a, b) =>
        {
            var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Album, b.Album);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Artist, b.Artist);
        });

        return list;
    }

    public List<PlaylistItem> GetPlaylists()
        {
        var list = new List<PlaylistItem>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT p.id, p.name, p.color_dot,
                   (SELECT COUNT(*) FROM playlist_tracks pt JOIN tracks t ON t.id = pt.track_id WHERE pt.playlist_id = p.id AND t.missing = 0) AS track_count
            FROM playlists p
            ORDER BY p.position ASC, p.id ASC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PlaylistItem
            {
                Id = r.GetInt64(0),
                Name = r.GetString(1),
                ColorDot = r.GetString(2),
                TrackCount = r.GetInt32(3)
            });
        }
        return list;
    }

    public PlaylistItem CreatePlaylist(string name, string colorDot)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO playlists (name, color_dot, position, created_at)
            VALUES ($name, $dot, COALESCE((SELECT MAX(position) + 1 FROM playlists), 0), $now);
            SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$name", name.Trim());
        cmd.Parameters.AddWithValue("$dot", colorDot);
        cmd.Parameters.AddWithValue("$now", now);
        var id = Convert.ToInt64(cmd.ExecuteScalar());
        return new PlaylistItem { Id = id, Name = name.Trim(), ColorDot = colorDot, TrackCount = 0 };
    }

    public void DeletePlaylist(long playlistId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM playlists WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", playlistId);
        cmd.ExecuteNonQuery();
    }

    public void ReorderPlaylists(IReadOnlyList<long> playlistIds)
    {
        var seen = new HashSet<long>();
        var orderedIds = new List<long>(playlistIds.Count);
        foreach (var id in playlistIds)
        {
            if (id > 0 && seen.Add(id))
            {
                orderedIds.Add(id);
            }
        }

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var existingCmd = conn.CreateCommand())
        {
            existingCmd.Transaction = tx;
            existingCmd.CommandText = "SELECT id FROM playlists ORDER BY position ASC, id ASC";
            using var r = existingCmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt64(0);
                if (seen.Add(id))
                {
                    orderedIds.Add(id);
                }
            }
        }

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = "UPDATE playlists SET position = $pos WHERE id = $id";
            var posParam = updateCmd.Parameters.Add("$pos", SqliteType.Integer);
            var idParam = updateCmd.Parameters.Add("$id", SqliteType.Integer);
            for (var i = 0; i < orderedIds.Count; i++)
            {
                posParam.Value = i;
                idParam.Value = orderedIds[i];
                updateCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public void AddTrackToPlaylist(long playlistId, long trackId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT OR IGNORE INTO playlist_tracks (playlist_id, track_id, position, added_at)
            VALUES (
                $pid,
                $tid,
                COALESCE((SELECT MAX(position) + 1 FROM playlist_tracks WHERE playlist_id = $pid), 0),
                $now
            )";
        cmd.Parameters.AddWithValue("$pid", playlistId);
        cmd.Parameters.AddWithValue("$tid", trackId);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public void RemoveTrackFromPlaylist(long playlistId, long trackId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM playlist_tracks WHERE playlist_id = $pid AND track_id = $tid";
        cmd.Parameters.AddWithValue("$pid", playlistId);
        cmd.Parameters.AddWithValue("$tid", trackId);
        cmd.ExecuteNonQuery();
    }

    public void ReorderPlaylistTracks(long playlistId, IReadOnlyList<long> trackIds)
    {
        var seen = new HashSet<long>();
        var orderedIds = new List<long>(trackIds.Count);
        foreach (var id in trackIds)
        {
            if (id > 0 && seen.Add(id))
            {
                orderedIds.Add(id);
            }
        }

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var existingCmd = conn.CreateCommand())
        {
            existingCmd.Transaction = tx;
            existingCmd.CommandText = "SELECT track_id FROM playlist_tracks WHERE playlist_id = $pid ORDER BY position ASC, added_at ASC";
            existingCmd.Parameters.AddWithValue("$pid", playlistId);
            using var r = existingCmd.ExecuteReader();
            while (r.Read())
            {
                var tid = r.GetInt64(0);
                if (seen.Add(tid))
                {
                    orderedIds.Add(tid);
                }
            }
        }

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = "UPDATE playlist_tracks SET position = $pos WHERE playlist_id = $pid AND track_id = $tid";
            var posParam = updateCmd.Parameters.Add("$pos", SqliteType.Integer);
            var pidParam = updateCmd.Parameters.Add("$pid", SqliteType.Integer);
            var tidParam = updateCmd.Parameters.Add("$tid", SqliteType.Integer);
            pidParam.Value = playlistId;
            for (var i = 0; i < orderedIds.Count; i++)
            {
                posParam.Value = i;
                tidParam.Value = orderedIds[i];
                updateCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public void ReorderSmartPlaylistTracks(SmartPlaylistType smartType, IReadOnlyList<long> trackIds)
    {
        var seen = new HashSet<long>();
        var orderedIds = new List<long>(trackIds.Count);
        foreach (var id in trackIds)
        {
            if (id > 0 && seen.Add(id))
            {
                orderedIds.Add(id);
            }
        }
        if (orderedIds.Count == 0) return;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        if (smartType == SmartPlaylistType.NeverPlayed ||
            smartType == SmartPlaylistType.RandomMix ||
            smartType == SmartPlaylistType.ForgottenTracks)
        {
            var table = smartType switch
            {
                SmartPlaylistType.NeverPlayed => "never_played_selection",
                SmartPlaylistType.RandomMix => "random_mix_selection",
                _ => "forgotten_selection"
            };

            using (var existingCmd = conn.CreateCommand())
            {
                existingCmd.Transaction = tx;
                existingCmd.CommandText = $"SELECT track_id FROM {table} ORDER BY position ASC";
                using var r = existingCmd.ExecuteReader();
                while (r.Read())
                {
                    var tid = r.GetInt64(0);
                    if (seen.Add(tid))
                    {
                        orderedIds.Add(tid);
                    }
                }
            }

            using var updateCmd = conn.CreateCommand();
            updateCmd.Transaction = tx;
            updateCmd.CommandText = $"UPDATE {table} SET position = $pos WHERE track_id = $tid";
            var posParam = updateCmd.Parameters.Add("$pos", SqliteType.Integer);
            var tidParam = updateCmd.Parameters.Add("$tid", SqliteType.Integer);
            for (var i = 0; i < orderedIds.Count; i++)
            {
                posParam.Value = i;
                tidParam.Value = orderedIds[i];
                updateCmd.ExecuteNonQuery();
            }
        }
        else
        {
            var key = smartType switch
            {
                SmartPlaylistType.NewestTracks => "newest_tracks",
                SmartPlaylistType.RecentlyPlayed => "recently_played",
                SmartPlaylistType.LovedTracks => "loved",
                _ => string.Empty
            };
            if (string.IsNullOrEmpty(key)) return;

            using (var existingCmd = conn.CreateCommand())
            {
                existingCmd.Transaction = tx;
                existingCmd.CommandText = "SELECT track_id FROM smart_playlist_order WHERE playlist_key = $key ORDER BY position ASC";
                existingCmd.Parameters.AddWithValue("$key", key);
                using var r = existingCmd.ExecuteReader();
                while (r.Read())
                {
                    var tid = r.GetInt64(0);
                    if (seen.Add(tid))
                    {
                        orderedIds.Add(tid);
                    }
                }
            }

            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM smart_playlist_order WHERE playlist_key = $key";
                delCmd.Parameters.AddWithValue("$key", key);
                delCmd.ExecuteNonQuery();
            }

            using var insCmd = conn.CreateCommand();
            insCmd.Transaction = tx;
            insCmd.CommandText = "INSERT INTO smart_playlist_order (playlist_key, track_id, position) VALUES ($key, $tid, $pos)";
            var keyParam = insCmd.Parameters.Add("$key", SqliteType.Text);
            var tidParam = insCmd.Parameters.Add("$tid", SqliteType.Integer);
            var posParam = insCmd.Parameters.Add("$pos", SqliteType.Integer);
            keyParam.Value = key;
            for (var i = 0; i < orderedIds.Count; i++)
            {
                tidParam.Value = orderedIds[i];
                posParam.Value = i;
                insCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public void RemoveTrackFromSmartPlaylist(SmartPlaylistType smartType, long trackId)
    {
        var key = smartType switch
        {
            SmartPlaylistType.NeverPlayed => "never_played",
            SmartPlaylistType.NewestTracks => "newest_tracks",
            SmartPlaylistType.RandomMix => "random_mix",
            SmartPlaylistType.ForgottenTracks => "forgotten",
            SmartPlaylistType.RecentlyPlayed => "recently_played",
            SmartPlaylistType.LovedTracks => "loved",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(key)) return;

        var now = DateTimeOffset.UtcNow.ToString("O");
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        if (smartType == SmartPlaylistType.NeverPlayed)
        {
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM never_played_selection WHERE track_id = $id";
                del.Parameters.AddWithValue("$id", trackId);
                del.ExecuteNonQuery();
            }
            SyncNeverPlayedSelection(conn, tx, preserveTrackId: null, excludeTrackId: trackId);
            using var cnt = conn.CreateCommand();
            cnt.Transaction = tx;
            cnt.CommandText = "SELECT COUNT(*) FROM never_played_selection";
            if (Convert.ToInt32(cnt.ExecuteScalar()) < 20)
            {
                InsertSmartTempExclusion(conn, tx, key, trackId, now);
            }
        }
        else if (smartType == SmartPlaylistType.RandomMix)
        {
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM random_mix_selection WHERE track_id = $id";
                del.Parameters.AddWithValue("$id", trackId);
                del.ExecuteNonQuery();
            }
            SyncRandomMixSelection(conn, tx, preserveTrackId: null, excludeTrackId: trackId);
            using var cnt = conn.CreateCommand();
            cnt.Transaction = tx;
            cnt.CommandText = "SELECT COUNT(*) FROM random_mix_selection";
            if (Convert.ToInt32(cnt.ExecuteScalar()) < 20)
            {
                InsertSmartTempExclusion(conn, tx, key, trackId, now);
            }
        }
        else if (smartType == SmartPlaylistType.ForgottenTracks)
        {
            SyncForgottenSelection(conn, tx, excludeTrackId: trackId);
            using var cnt = conn.CreateCommand();
            cnt.Transaction = tx;
            cnt.CommandText = "SELECT COUNT(*) FROM forgotten_selection";
            if (Convert.ToInt32(cnt.ExecuteScalar()) < 20)
            {
                InsertSmartTempExclusion(conn, tx, key, trackId, now);
            }
        }
        else
        {
            InsertSmartTempExclusion(conn, tx, key, trackId, now);
        }

        using (var delOrder = conn.CreateCommand())
        {
            delOrder.Transaction = tx;
            delOrder.CommandText = "DELETE FROM smart_playlist_order WHERE playlist_key = $key AND track_id = $id";
            delOrder.Parameters.AddWithValue("$key", key);
            delOrder.Parameters.AddWithValue("$id", trackId);
            delOrder.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static void InsertSmartTempExclusion(
        SqliteConnection conn,
        SqliteTransaction tx,
        string playlistKey,
        long trackId,
        string excludedAt)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT OR REPLACE INTO smart_temp_exclusions (playlist_key, track_id, excluded_at)
            VALUES ($key, $tid, $now)";
        cmd.Parameters.AddWithValue("$key", playlistKey);
        cmd.Parameters.AddWithValue("$tid", trackId);
        cmd.Parameters.AddWithValue("$now", excludedAt);
        cmd.ExecuteNonQuery();
    }

    public bool RecordPlay(
        long trackId,
        double listenedSeconds,
        bool deferNeverPlayedRemoval = false,
        bool deferRandomMixRemoval = false)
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

        using (var clearRp = conn.CreateCommand())
        {
            clearRp.Transaction = tx;
            clearRp.CommandText = "DELETE FROM smart_temp_exclusions WHERE playlist_key = 'recently_played' AND track_id = $id";
            clearRp.Parameters.AddWithValue("$id", trackId);
            clearRp.ExecuteNonQuery();
        }

        var wasInRandomMix = false;
        if (deferRandomMixRemoval)
        {
            using var markRm = conn.CreateCommand();
            markRm.Transaction = tx;
            markRm.CommandText = "UPDATE random_mix_selection SET pending_removal = 1 WHERE track_id = $id";
            markRm.Parameters.AddWithValue("$id", trackId);
            wasInRandomMix = markRm.ExecuteNonQuery() > 0;
        }

        SyncNeverPlayedSelection(conn, tx, deferNeverPlayedRemoval ? trackId : null);
        SyncForgottenSelection(conn, tx, trackId);
        SyncRandomMixSelection(
            conn,
            tx,
            preserveTrackId: wasInRandomMix ? trackId : null,
            excludeTrackId: deferRandomMixRemoval ? null : trackId);

        tx.Commit();
        return wasInRandomMix;
    }

    public bool ToggleLike(long trackId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE tracks SET is_liked = CASE WHEN is_liked = 1 THEN 0 ELSE 1 END WHERE id = $id;
            DELETE FROM smart_temp_exclusions WHERE playlist_key = 'loved' AND track_id = $id;
            SELECT is_liked FROM tracks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", trackId);
        return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
    }

    public void ClearLibrary()
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            DELETE FROM never_played_selection;
            DELETE FROM forgotten_selection;
            DELETE FROM random_mix_selection;
            DELETE FROM smart_temp_exclusions;
            DELETE FROM smart_playlist_order;
            DELETE FROM playlist_tracks;
            DELETE FROM play_events;
            DELETE FROM tracks;
            UPDATE app_settings SET value = '' WHERE key IN ('music_directory', 'last_indexed_at');";
        cmd.ExecuteNonQuery();
        tx.Commit();
        CoverBitmapCache.Clear();
    }

    public LibraryStatsSummary GetStatistics(StatsPeriod period)
    {
        var summary = new LibraryStatsSummary();
        string? cutoffIso = period switch
        {
            StatsPeriod.Weekly => DateTimeOffset.UtcNow.AddDays(-7).ToString("O"),
            StatsPeriod.Monthly => DateTimeOffset.UtcNow.AddDays(-30).ToString("O"),
            StatsPeriod.Yearly => DateTimeOffset.UtcNow.AddDays(-365).ToString("O"),
            _ => null
        };

        using var conn = OpenConnection();

        using (var totalsCmd = conn.CreateCommand())
        {
            totalsCmd.CommandText = @"
                SELECT
                    COUNT(*) FILTER (WHERE missing = 0),
                    COALESCE(SUM(play_count) FILTER (WHERE missing = 0), 0),
                    COUNT(*) FILTER (WHERE missing = 0 AND play_count = 0),
                    COUNT(*) FILTER (WHERE missing = 0 AND is_liked = 1),
                    COALESCE((SELECT SUM(duration_listened_sec) FROM play_events), 0)
                FROM tracks";
            using var r = totalsCmd.ExecuteReader();
            if (r.Read())
            {
                summary.TotalTracks = r.GetInt32(0);
                var rawTotalPlays = r.IsDBNull(1) ? 0L : r.GetInt64(1);
                summary.TotalPlays = (int)Math.Clamp(rawTotalPlays, 0L, int.MaxValue);
                summary.NeverPlayedCount = r.GetInt32(2);
                summary.LovedCount = r.GetInt32(3);
                summary.TotalListeningSeconds = r.GetDouble(4);
            }
        }

        if (cutoffIso is null)
        {
            // Total period uses cumulative track play_count
            using (var aCmd = conn.CreateCommand())
            {
                aCmd.CommandText = @"
                    SELECT artist, SUM(play_count) AS plays, COUNT(*) AS track_count
                    FROM tracks
                    WHERE missing = 0 AND play_count > 0
                    GROUP BY artist
                    ORDER BY plays DESC, artist COLLATE NOCASE ASC
                    LIMIT 10";
                using var r = aCmd.ExecuteReader();
                int rank = 1;
                while (r.Read())
                {
                    summary.TopArtists.Add(new ArtistStatItem
                    {
                        Rank = rank++,
                        Artist = r.GetString(0),
                        PlayCount = r.GetInt32(1),
                        TrackCount = r.GetInt32(2)
                    });
                }
            }

            PopulateTopAlbumsFromTracks(conn, summary.TopAlbums, periodPlaysByTrackId: null);

            using (var tCmd = conn.CreateCommand())
            {
                tCmd.CommandText = @"
                    SELECT id, file_path, file_name, file_mtime_ticks, file_size, title, artist, album,
                           track_number, duration_sec, format, sample_rate, bit_depth, COALESCE(length(cover_art), 0),
                           is_liked, play_count, last_played_at, missing,
                           mbid_recording, mbid_release, mbid_artist, COALESCE(needs_enrichment, 0)
                    FROM tracks
                    WHERE missing = 0 AND play_count > 0
                    ORDER BY play_count DESC, last_played_at DESC
                    LIMIT 10";
                using var r = tCmd.ExecuteReader();
                int rank = 1;
                while (r.Read())
                {
                    var item = ReadTrackRow(r, hasInlineCoverBlob: false);
                    item.IndexNumber = rank++;
                    summary.TopTracks.Add(item);
                }
            }
        }
        else
        {
            using (var aCmd = conn.CreateCommand())
            {
                aCmd.CommandText = @"
                    SELECT t.artist, COUNT(pe.id) AS plays, COUNT(DISTINCT t.id) AS track_count
                    FROM play_events pe
                    JOIN tracks t ON t.id = pe.track_id
                    WHERE t.missing = 0 AND pe.played_at >= $cutoff
                    GROUP BY t.artist
                    ORDER BY plays DESC, t.artist COLLATE NOCASE ASC
                    LIMIT 10";
                aCmd.Parameters.AddWithValue("$cutoff", cutoffIso);
                using var r = aCmd.ExecuteReader();
                int rank = 1;
                while (r.Read())
                {
                    summary.TopArtists.Add(new ArtistStatItem
                    {
                        Rank = rank++,
                        Artist = r.GetString(0),
                        PlayCount = r.GetInt32(1),
                        TrackCount = r.GetInt32(2)
                    });
                }
            }

            var periodPlaysByTrack = new Dictionary<long, int>();
            using (var pCmd = conn.CreateCommand())
            {
                pCmd.CommandText = @"
                    SELECT t.id, COUNT(pe.id) AS plays
                    FROM play_events pe
                    JOIN tracks t ON t.id = pe.track_id
                    WHERE t.missing = 0 AND pe.played_at >= $cutoff
                    GROUP BY t.id";
                pCmd.Parameters.AddWithValue("$cutoff", cutoffIso);
                using var r = pCmd.ExecuteReader();
                while (r.Read())
                {
                    periodPlaysByTrack[r.GetInt64(0)] = r.GetInt32(1);
                }
            }

            if (periodPlaysByTrack.Count > 0)
            {
                PopulateTopAlbumsFromTracks(conn, summary.TopAlbums, periodPlaysByTrack);
            }

            using (var tCmd = conn.CreateCommand())
            {
                tCmd.CommandText = @"
                    SELECT t.id, t.file_path, t.file_name, t.file_mtime_ticks, t.file_size, t.title, t.artist, t.album,
                           t.track_number, t.duration_sec, t.format, t.sample_rate, t.bit_depth, COALESCE(length(t.cover_art), 0),
                           t.is_liked, agg.period_plays, agg.last_ev, t.missing,
                           t.mbid_recording, t.mbid_release, t.mbid_artist, COALESCE(t.needs_enrichment, 0)
                    FROM (
                        SELECT pe.track_id, COUNT(*) AS period_plays, MAX(pe.played_at) AS last_ev
                        FROM play_events pe
                        JOIN tracks tr ON tr.id = pe.track_id
                        WHERE tr.missing = 0 AND pe.played_at >= $cutoff
                        GROUP BY pe.track_id
                        ORDER BY period_plays DESC, last_ev DESC
                        LIMIT 10
                    ) agg
                    JOIN tracks t ON t.id = agg.track_id
                    ORDER BY agg.period_plays DESC, agg.last_ev DESC";
                tCmd.Parameters.AddWithValue("$cutoff", cutoffIso);
                using var r = tCmd.ExecuteReader();
                int rank = 1;
                while (r.Read())
                {
                    var item = ReadTrackRow(r, hasInlineCoverBlob: false);
                    item.IndexNumber = rank++;
                    summary.TopTracks.Add(item);
                }
            }
        }

        using (var evCmd = conn.CreateCommand())
        {
            evCmd.CommandText = @"
                SELECT pe.id, t.title, t.artist, t.album, pe.played_at, t.file_path, t.mbid_release
                FROM play_events pe
                JOIN tracks t ON t.id = pe.track_id
                ORDER BY pe.played_at DESC
                LIMIT 30";
            using var r = evCmd.ExecuteReader();
            while (r.Read())
            {
                var mbRel = r.IsDBNull(6) ? null : r.GetString(6);
                summary.RecentEvents.Add(new PlayEventItem
                {
                    Id = r.GetInt64(0),
                    Title = r.GetString(1),
                    Artist = r.GetString(2),
                    Album = r.GetString(3),
                    PlayedAt = TryParseDate(r, 4) ?? DateTimeOffset.UtcNow,
                    FilePath = r.IsDBNull(5) ? string.Empty : r.GetString(5),
                    MbidRelease = string.IsNullOrWhiteSpace(mbRel) ? null : mbRel
                });
            }
        }

        return summary;
    }

    private static void PopulateTopAlbumsFromTracks(
        SqliteConnection conn,
        List<AlbumStatItem> target,
        Dictionary<long, int>? periodPlaysByTrackId)
    {
        var candidateAlbums = new List<string>();
        var seenAlbums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var albumCmd = conn.CreateCommand())
        {
            if (periodPlaysByTrackId is null)
            {
                albumCmd.CommandText = @"
                    SELECT DISTINCT album
                    FROM tracks
                    WHERE missing = 0 AND play_count > 0";
            }
            else
            {
                if (periodPlaysByTrackId.Count == 0) return;
                var idListSql = string.Join(",", periodPlaysByTrackId.Keys);
                albumCmd.CommandText = $@"
                    SELECT DISTINCT album
                    FROM tracks
                    WHERE missing = 0 AND id IN ({idListSql})";
            }

            using var ar = albumCmd.ExecuteReader();
            while (ar.Read())
            {
                var albumName = ar.GetString(0);
                if (!IsNonAlbumName(albumName) && seenAlbums.Add(albumName))
                {
                    candidateAlbums.Add(albumName);
                }
            }
        }

        if (candidateAlbums.Count == 0) return;

        var allRows = new List<AlbumTrackMeta>();
        using (var cmd = conn.CreateCommand())
        {
            if (candidateAlbums.Count <= 250)
            {
                var paramNames = new List<string>(candidateAlbums.Count);
                for (int i = 0; i < candidateAlbums.Count; i++)
                {
                    var pName = $"$calb{i}";
                    paramNames.Add(pName);
                    cmd.Parameters.AddWithValue(pName, candidateAlbums[i]);
                }

                cmd.CommandText = $@"
                    SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path,
                           play_count, COALESCE(length(cover_art), 0)
                    FROM tracks
                    WHERE missing = 0 AND album COLLATE NOCASE IN ({string.Join(",", paramNames)})
                    ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            }
            else if (periodPlaysByTrackId is null)
            {
                cmd.CommandText = @"
                    SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path,
                           play_count, COALESCE(length(cover_art), 0)
                    FROM tracks
                    WHERE missing = 0
                      AND album COLLATE NOCASE IN (SELECT DISTINCT album FROM tracks WHERE missing = 0 AND play_count > 0)
                    ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            }
            else
            {
                var idListSql = string.Join(",", periodPlaysByTrackId.Keys);
                cmd.CommandText = $@"
                    SELECT id, album, artist, COALESCE(album_artist, ''), COALESCE(mbid_release, ''), file_path,
                           play_count, COALESCE(length(cover_art), 0)
                    FROM tracks
                    WHERE missing = 0
                      AND album COLLATE NOCASE IN (SELECT DISTINCT album FROM tracks WHERE missing = 0 AND id IN ({idListSql}))
                    ORDER BY COALESCE(track_number, 9999) ASC, id ASC";
            }

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var albumName = r.GetString(1);
                if (IsNonAlbumName(albumName)) continue;

                allRows.Add(new AlbumTrackMeta
                {
                    Id = r.GetInt64(0),
                    Album = albumName,
                    Artist = r.GetString(2),
                    AlbumArtist = r.GetString(3),
                    MbidRelease = r.GetString(4),
                    FilePath = r.GetString(5),
                    PlayCount = r.GetInt32(6),
                    CoverLength = r.GetInt32(7)
                });
            }
        }

        var ranked = new List<(AlbumStatItem Item, long CoverTrackId)>();
        foreach (var group in allRows.GroupBy(
            t => ComputeAlbumGroupKey(t.Album, t.AlbumArtist, t.MbidRelease, t.FilePath),
            StringComparer.Ordinal))
        {
            var tracks = group.ToList();
            var plays = periodPlaysByTrackId is null
                ? tracks.Sum(t => t.PlayCount)
                : tracks.Sum(t => periodPlaysByTrackId.GetValueOrDefault(t.Id));
            if (plays <= 0) continue;

            var (displayArtist, canOpenArtist) = ResolveAlbumArtistDisplay(
                tracks.Select(t => (t.Artist, (string?)t.AlbumArtist)).ToList());
            var coverTrackId = tracks.FirstOrDefault(t => t.CoverLength > 0)?.Id ?? 0;
            var sampleFilePath = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.FilePath))?.FilePath ?? string.Empty;
            var sampleMbid = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.MbidRelease))?.MbidRelease;

            ranked.Add((new AlbumStatItem
            {
                Album = tracks[0].Album,
                Artist = displayArtist,
                CanOpenArtist = canOpenArtist,
                SampleFilePath = sampleFilePath,
                MbidRelease = string.IsNullOrWhiteSpace(sampleMbid) ? null : sampleMbid,
                PlayCount = plays
            }, coverTrackId));
        }

        var top10 = ranked
            .OrderByDescending(x => x.Item.PlayCount)
            .ThenBy(x => x.Item.Album, StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();

        int rank = 1;
        foreach (var (item, coverTrackId) in top10)
        {
            item.Rank = rank++;
            if (coverTrackId > 0)
            {
                using var coverCmd = conn.CreateCommand();
                coverCmd.CommandText = "SELECT cover_art FROM tracks WHERE id = $id LIMIT 1";
                coverCmd.Parameters.AddWithValue("$id", coverTrackId);
                if (coverCmd.ExecuteScalar() is byte[] bytes && bytes.Length > 0)
                {
                    item.CoverArtBytes = bytes;
                }
            }
            target.Add(item);
        }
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
            if (!Enum.TryParse<ScrobbleProviderKind>(r.GetString(0), true, out var kind))
            {
                continue;
            }
            list.Add(new ScrobbleProviderConfig
            {
                Kind = kind,
                DisplayName = r.GetString(1),
                Enabled = r.GetInt32(2) == 1,
                Username = r.GetString(3),
                ApiKey = r.GetString(4),
                ApiSecret = r.GetString(5),
                SessionKey = r.GetString(6),
                UserToken = r.GetString(7),
                LastSyncAt = TryParseDate(r, 8)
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
                provider, track_id, artist, title, album, duration_sec, listened_at,
                mbid_recording, mbid_release, mbid_artist, status, attempts, created_at
            ) VALUES ($prov, $tid, $artist, $title, $album, $dur, $ts, $mbRec, $mbRel, $mbArt, 'pending', 0, $now);
            SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$prov", entry.Provider.ToString());
        cmd.Parameters.AddWithValue("$tid", (object?)entry.TrackId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$artist", entry.Artist);
        cmd.Parameters.AddWithValue("$title", entry.Title);
        cmd.Parameters.AddWithValue("$album", entry.Album);
        cmd.Parameters.AddWithValue("$dur", entry.DurationSeconds);
        cmd.Parameters.AddWithValue("$ts", entry.ListenedAtUnix);
        cmd.Parameters.AddWithValue("$mbRec", entry.MbidRecording ?? string.Empty);
        cmd.Parameters.AddWithValue("$mbRel", entry.MbidRelease ?? string.Empty);
        cmd.Parameters.AddWithValue("$mbArt", entry.MbidArtist ?? string.Empty);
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

    public List<ScrobbleQueueEntry> GetScrobbleQueue(int limit = 50)
    {
        var list = new List<ScrobbleQueueEntry>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, provider, track_id, artist, title, album, duration_sec, listened_at, status, error_message, attempts,
                   mbid_recording, mbid_release, mbid_artist
            FROM scrobble_queue
            ORDER BY id DESC
            LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var mbRec = r.IsDBNull(11) ? null : r.GetString(11);
            var mbRel = r.IsDBNull(12) ? null : r.GetString(12);
            var mbArt = r.IsDBNull(13) ? null : r.GetString(13);
            list.Add(new ScrobbleQueueEntry
            {
                Id = r.GetInt64(0),
                Provider = Enum.TryParse<ScrobbleProviderKind>(r.GetString(1), true, out var pk) ? pk : ScrobbleProviderKind.LastFm,
                TrackId = r.IsDBNull(2) ? null : r.GetInt64(2),
                Artist = r.GetString(3),
                Title = r.GetString(4),
                Album = r.GetString(5),
                DurationSeconds = r.GetInt32(6),
                ListenedAtUnix = r.GetInt64(7),
                Status = r.GetString(8),
                ErrorMessage = r.IsDBNull(9) ? null : r.GetString(9),
                Attempts = r.GetInt32(10),
                MbidRecording = string.IsNullOrWhiteSpace(mbRec) ? null : mbRec,
                MbidRelease = string.IsNullOrWhiteSpace(mbRel) ? null : mbRel,
                MbidArtist = string.IsNullOrWhiteSpace(mbArt) ? null : mbArt
            });
        }
        return list;
    }

    public List<ScrobbleQueueEntry> GetPendingOrFailedScrobbles()
    {
        var list = new List<ScrobbleQueueEntry>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, provider, track_id, artist, title, album, duration_sec, listened_at, status, error_message, attempts,
                   mbid_recording, mbid_release, mbid_artist
            FROM scrobble_queue
            WHERE status != 'sent'
            ORDER BY id ASC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var mbRec = r.IsDBNull(11) ? null : r.GetString(11);
            var mbRel = r.IsDBNull(12) ? null : r.GetString(12);
            var mbArt = r.IsDBNull(13) ? null : r.GetString(13);
            list.Add(new ScrobbleQueueEntry
            {
                Id = r.GetInt64(0),
                Provider = Enum.TryParse<ScrobbleProviderKind>(r.GetString(1), true, out var pk) ? pk : ScrobbleProviderKind.LastFm,
                TrackId = r.IsDBNull(2) ? null : r.GetInt64(2),
                Artist = r.GetString(3),
                Title = r.GetString(4),
                Album = r.GetString(5),
                DurationSeconds = r.GetInt32(6),
                ListenedAtUnix = r.GetInt64(7),
                Status = r.GetString(8),
                ErrorMessage = r.IsDBNull(9) ? null : r.GetString(9),
                Attempts = r.GetInt32(10),
                MbidRecording = string.IsNullOrWhiteSpace(mbRec) ? null : mbRec,
                MbidRelease = string.IsNullOrWhiteSpace(mbRel) ? null : mbRel,
                MbidArtist = string.IsNullOrWhiteSpace(mbArt) ? null : mbArt
            });
        }
        return list;
    }

    private sealed class LocalImportTrack
    {
        public long Id { get; init; }
        public string FullPathNorm { get; init; } = string.Empty;
        public string FileNameNorm { get; init; } = string.Empty;
        public long FileSize { get; init; }
        public string TitleNorm { get; init; } = string.Empty;
        public string ArtistNorm { get; init; } = string.Empty;
        public string AlbumNorm { get; init; } = string.Empty;
        public int PlayCount { get; init; }
        public string? LastPlayedAt { get; init; }
        public long LastPlayedMs { get; init; }
    }

    private static (string FullPath, string NormalizedLower) ResolveClementinePath(object? rawValue, string? dirPath)
    {
        string? DecodeRaw(object? val)
        {
            if (val is null || val is DBNull) return null;
            return val is byte[] bytes ? Encoding.UTF8.GetString(bytes) : val.ToString();
        }

        string UnescapeLocalUri(string input)
        {
            if (input.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var body = input[7..];
                if (body.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase))
                {
                    body = body["localhost".Length..];
                }
                if (Regex.IsMatch(body, @"^/[A-Za-z]:/"))
                {
                    body = body[1..];
                }
                try
                {
                    body = Uri.UnescapeDataString(body);
                }
                catch
                {
                    // Keep raw value if percent-encoding is malformed
                }
                return body;
            }
            return input;
        }

        var rawText = DecodeRaw(rawValue)?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rawText)) return (string.Empty, string.Empty);

        // Skip remote streams / virtual schemes (allow Windows drive letters like C:\ and file://)
        if (!rawText.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            (Regex.IsMatch(rawText, @"^[a-zA-Z][a-zA-Z0-9+.-]*://") ||
             rawText.StartsWith("cdda:", StringComparison.OrdinalIgnoreCase) ||
             rawText.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase) ||
             rawText.StartsWith("dvd:", StringComparison.OrdinalIgnoreCase) ||
             rawText.StartsWith("bluray:", StringComparison.OrdinalIgnoreCase)))
        {
            return (string.Empty, string.Empty);
        }

        var text = UnescapeLocalUri(rawText);
        if (!rawText.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(dirPath) &&
            !text.StartsWith('/') &&
            !text.StartsWith('\\') &&
            !Regex.IsMatch(text, @"^[A-Za-z]:[\\/]"))
        {
            var cleanDir = UnescapeLocalUri(dirPath.Trim()).Replace('\\', '/').TrimEnd('/');
            text = $"{cleanDir}/{text}";
        }

        var normLower = Regex.Replace(text.Replace('\\', '/'), "/+", "/").ToLowerInvariant();
        string fullPath;
        if (Path.DirectorySeparatorChar == '\\')
        {
            var uncPrefix = text.StartsWith("//") || text.StartsWith(@"\\");
            var body = Regex.Replace(text.Replace('/', '\\'), @"\\+", @"\");
            fullPath = uncPrefix && !body.StartsWith(@"\\") ? "\\" + body : body;
        }
        else
        {
            fullPath = Regex.Replace(text.Replace('\\', '/'), "/+", "/");
        }

        return (fullPath, normLower);
    }

    private static string NormalizeMetaText(object? rawValue)
    {
        if (rawValue is null || rawValue is DBNull) return string.Empty;
        var text = rawValue.ToString()?.Trim() ?? string.Empty;
        return Regex.Replace(text, @"\s+", " ").ToLowerInvariant();
    }

    private static string? ReadClemText(SqliteDataReader r, int ordinal)
    {
        if (r.IsDBNull(ordinal)) return null;
        var val = r.GetValue(ordinal);
        return val is byte[] bytes ? Encoding.UTF8.GetString(bytes) : val?.ToString();
    }

    private static void AddToBucket(Dictionary<string, List<LocalImportTrack>> map, string key, LocalImportTrack track)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        list.Add(track);
    }

    private static string? FindLongestCommonExistingDirectory(IEnumerable<string> filePaths)
    {
        string[]? commonParts = null;
        var rootPrefix = string.Empty;

        foreach (var path in filePaths)
        {
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(dir)) continue;

            var root = Path.GetPathRoot(dir) ?? string.Empty;
            var remainder = dir[root.Length..];
            var parts = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

            if (commonParts is null)
            {
                rootPrefix = root;
                commonParts = parts;
                continue;
            }

            if (!string.Equals(rootPrefix, root, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var len = Math.Min(commonParts.Length, parts.Length);
            var matched = 0;
            while (matched < len && string.Equals(commonParts[matched], parts[matched], StringComparison.OrdinalIgnoreCase))
            {
                matched++;
            }
            if (matched < commonParts.Length)
            {
                commonParts = commonParts[..matched];
            }
            if (commonParts.Length == 0) break;
        }

        if (commonParts is null) return null;
        var candidate = commonParts.Length > 0
            ? Path.Combine([rootPrefix, .. commonParts])
            : rootPrefix;
        return !string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate) ? candidate : null;
    }

    private sealed class ClementineSongRow
    {
        public string FullPath { get; init; } = string.Empty;
        public string PathNorm { get; init; } = string.Empty;
        public string? Title { get; init; }
        public string? Artist { get; init; }
        public string? Album { get; init; }
        public string? AlbumArtist { get; init; }
        public int? TrackNumber { get; init; }
        public double DurationSeconds { get; init; }
        public long Size { get; init; }
        public long MtimeUtcTicks { get; init; }
        public int? SampleRate { get; init; }
        public int? BitDepth { get; init; }
        public int PlayCount { get; set; }
        public long LastPlayedMs { get; set; }
        public bool IsSupportedAudio { get; init; }
    }

    public ClementineImportResult ImportClementineDatabase(string clementineDbPath)
    {
        if (!File.Exists(clementineDbPath))
        {
            throw new FileNotFoundException("Selected Clementine database file was not found.", clementineDbPath);
        }

        var clemConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = clementineDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        using var clemConn = new SqliteConnection(clemConnStr);
        clemConn.Open();

        using (var tableCmd = clemConn.CreateCommand())
        {
            tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'songs' LIMIT 1";
            if (tableCmd.ExecuteScalar() is null)
            {
                throw new InvalidDataException("Selected SQLite file does not contain a Clementine 'songs' table.");
            }
        }

        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var pragmaCmd = clemConn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA table_info(songs)";
            using var pr = pragmaCmd.ExecuteReader();
            while (pr.Read())
            {
                if (!pr.IsDBNull(1)) cols.Add(pr.GetString(1));
            }
        }

        if (!cols.Contains("playcount"))
        {
            throw new InvalidDataException("Selected database is missing the 'playcount' column in 'songs'.");
        }

        var hasDirectoriesTable = false;
        using (var dirTableCmd = clemConn.CreateCommand())
        {
            dirTableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'directories' LIMIT 1";
            hasDirectoriesTable = dirTableCmd.ExecuteScalar() is not null;
        }

        string? dirCol = null;
        string? dirKeyCol = null;
        string? dirPathCol = null;
        var clemDirectoryCandidates = new List<string>();
        if (hasDirectoriesTable)
        {
            if (cols.Contains("directory_id")) dirCol = "directory_id";
            else if (cols.Contains("directory")) dirCol = "directory";

            var dirCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var dirPragma = clemConn.CreateCommand())
            {
                dirPragma.CommandText = "PRAGMA table_info(directories)";
                using var dr = dirPragma.ExecuteReader();
                while (dr.Read())
                {
                    if (!dr.IsDBNull(1)) dirCols.Add(dr.GetString(1));
                }
            }

            dirPathCol = dirCols.Contains("path")
                ? "path"
                : dirCols.Contains("url")
                    ? "url"
                    : null;

            if (dirPathCol is not null)
            {
                using (var dirListCmd = clemConn.CreateCommand())
                {
                    dirListCmd.CommandText = $"SELECT {dirPathCol} FROM directories";
                    using var dlr = dirListCmd.ExecuteReader();
                    while (dlr.Read())
                    {
                        var (resolvedDir, _) = ResolveClementinePath(dlr.IsDBNull(0) ? null : dlr.GetValue(0), null);
                        if (!string.IsNullOrWhiteSpace(resolvedDir))
                        {
                            clemDirectoryCandidates.Add(resolvedDir);
                        }
                    }
                }

                if (dirCol is not null)
                {
                    if (dirCols.Contains("id")) dirKeyCol = "id";
                    else if (dirCols.Contains("directory_id")) dirKeyCol = "directory_id";
                    else
                    {
                        try
                        {
                            using var rowidCmd = clemConn.CreateCommand();
                            rowidCmd.CommandText = "SELECT rowid FROM directories LIMIT 0";
                            rowidCmd.ExecuteNonQuery();
                            dirKeyCol = "rowid";
                        }
                        catch
                        {
                            dirKeyCol = null;
                        }
                    }
                }
            }
        }

        var pathExpr = cols.Contains("filename")
            ? "s.filename AS clem_path"
            : cols.Contains("url")
                ? "s.url AS clem_path"
                : "'' AS clem_path";
        var titleExpr = cols.Contains("title") ? "s.title AS title" : "'' AS title";
        var artistExpr = cols.Contains("artist") ? "s.artist AS artist" : "'' AS artist";
        var albumExpr = cols.Contains("album") ? "s.album AS album" : "'' AS album";
        var albumArtistExpr = cols.Contains("albumartist") ? "s.albumartist AS albumartist" : "'' AS albumartist";
        var sizeExpr = cols.Contains("filesize") ? "COALESCE(s.filesize, 0) AS filesize" : "0 AS filesize";
        var lastPlayedExpr = cols.Contains("lastplayed") ? "COALESCE(s.lastplayed, -1) AS lastplayed" : "-1 AS lastplayed";
        var trackNumExpr = cols.Contains("track") ? "COALESCE(s.track, 0) AS track_num" : "0 AS track_num";
        var lengthExpr = cols.Contains("length") ? "COALESCE(s.length, 0) AS song_length" : "0 AS song_length";
        var mtimeExpr = cols.Contains("mtime") ? "COALESCE(s.mtime, 0) AS song_mtime" : "0 AS song_mtime";
        var sampleRateExpr = cols.Contains("samplerate") ? "COALESCE(s.samplerate, 0) AS song_sr" : "0 AS song_sr";
        var bitDepthExpr = cols.Contains("bitdepth") ? "COALESCE(s.bitdepth, 0) AS song_bd" : "0 AS song_bd";
        var unavailableWhere = cols.Contains("unavailable") ? "WHERE COALESCE(s.unavailable, 0) = 0" : string.Empty;

        var useDirJoin = dirCol is not null && dirKeyCol is not null && dirPathCol is not null;
        var dirExpr = useDirJoin ? $"d.{dirPathCol} AS dir_path" : "NULL AS dir_path";
        var dirJoin = useDirJoin ? $"LEFT JOIN directories d ON d.{dirKeyCol} = s.{dirCol}" : string.Empty;

        var clemEntries = new List<ClementineSongRow>();
        var seenNormPaths = new Dictionary<string, ClementineSongRow>(StringComparer.Ordinal);
        int totalSongsRead = 0;
        int tracksWithPlays = 0;

        using (var clemQuery = clemConn.CreateCommand())
        {
            clemQuery.CommandText = $@"
                SELECT
                    {pathExpr},
                    {dirExpr},
                    {titleExpr},
                    {artistExpr},
                    {albumExpr},
                    {sizeExpr},
                    COALESCE(s.playcount, 0) AS playcount,
                    {lastPlayedExpr},
                    {trackNumExpr},
                    {lengthExpr},
                    {mtimeExpr},
                    {sampleRateExpr},
                    {bitDepthExpr},
                    {albumArtistExpr}
                FROM songs s
                {dirJoin}
                {unavailableWhere}";

            using var cr = clemQuery.ExecuteReader();
            while (cr.Read())
            {
                totalSongsRead++;
                var dirPath = ReadClemText(cr, 1);
                var (fullPath, pathNorm) = ResolveClementinePath(cr.IsDBNull(0) ? null : cr.GetValue(0), dirPath);

                var maxValidUnix = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
                long rawLastUnix = -1;
                if (!cr.IsDBNull(7))
                {
                    var lv = cr.GetValue(7);
                    if (lv is long ll) rawLastUnix = ll;
                    else if (lv is int li) rawLastUnix = li;
                    else long.TryParse(lv?.ToString(), out rawLastUnix);
                }
                var lastMs = rawLastUnix > 0 && rawLastUnix <= maxValidUnix ? rawLastUnix * 1000L : 0L;

                long rawPlayCount = 0;
                if (!cr.IsDBNull(6))
                {
                    var pv = cr.GetValue(6);
                    if (pv is long pl) rawPlayCount = pl;
                    else if (pv is int pi) rawPlayCount = pi;
                    else long.TryParse(pv?.ToString(), out rawPlayCount);
                }
                // Guard against uninitialized/corrupted Clementine playcount values (e.g. garbage 32-bit memory ints)
                var playCount = rawPlayCount > 0 && rawPlayCount <= 100_000
                    ? (int)rawPlayCount
                    : (lastMs > 0 ? 1 : 0);
                if (playCount > 0 || lastMs > 0) tracksWithPlays++;

                var ext = Path.GetExtension(fullPath);
                var isSupportedAudio = !string.IsNullOrEmpty(fullPath) &&
                    (ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
                     ext.Equals(".flac", StringComparison.OrdinalIgnoreCase) ||
                     ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
                     ext.Equals(".wav", StringComparison.OrdinalIgnoreCase));

                // Ignore non-local/unsupported songs that also have no play stats to merge
                if (!isSupportedAudio && playCount == 0 && lastMs == 0) continue;

                var title = ReadClemText(cr, 2);
                var artist = ReadClemText(cr, 3);
                var album = ReadClemText(cr, 4);
                var albumArtist = ReadClemText(cr, 13);
                var size = cr.IsDBNull(5) ? 0L : Math.Max(0L, Convert.ToInt64(cr.GetValue(5)));
                var trackNumVal = cr.IsDBNull(8) ? 0 : Convert.ToInt32(cr.GetValue(8));
                var rawLen = cr.IsDBNull(9) ? 0L : Convert.ToInt64(cr.GetValue(9));
                var durationSec = rawLen > 100_000L
                    ? rawLen / 1_000_000_000.0
                    : (rawLen > 0 ? rawLen : 0.0);
                var mtimeUnix = cr.IsDBNull(10) ? 0L : Convert.ToInt64(cr.GetValue(10));
                var mtimeTicks = mtimeUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(mtimeUnix).UtcTicks : 0L;
                var srVal = cr.IsDBNull(11) ? 0 : Convert.ToInt32(cr.GetValue(11));
                var bdVal = cr.IsDBNull(12) ? 0 : Convert.ToInt32(cr.GetValue(12));

                if (!string.IsNullOrEmpty(pathNorm) && seenNormPaths.TryGetValue(pathNorm, out var dup))
                {
                    dup.PlayCount = Math.Max(dup.PlayCount, playCount);
                    dup.LastPlayedMs = Math.Max(dup.LastPlayedMs, lastMs);
                    continue;
                }

                var row = new ClementineSongRow
                {
                    FullPath = fullPath,
                    PathNorm = pathNorm,
                    Title = title,
                    Artist = artist,
                    Album = album,
                    AlbumArtist = albumArtist,
                    TrackNumber = trackNumVal > 0 ? trackNumVal : null,
                    DurationSeconds = durationSec,
                    Size = size,
                    MtimeUtcTicks = mtimeTicks,
                    SampleRate = srVal > 0 ? srVal : null,
                    BitDepth = bdVal > 0 ? bdVal : null,
                    PlayCount = playCount,
                    LastPlayedMs = lastMs,
                    IsSupportedAudio = isSupportedAudio
                };

                if (!string.IsNullOrEmpty(pathNorm))
                {
                    seenNormPaths[pathNorm] = row;
                }
                clemEntries.Add(row);
            }
        }

        var localById = new Dictionary<long, LocalImportTrack>();
        var byFullPath = new Dictionary<string, LocalImportTrack>(StringComparer.Ordinal);
        var byFileName = new Dictionary<string, List<LocalImportTrack>>(StringComparer.Ordinal);
        var byFileNameSize = new Dictionary<string, List<LocalImportTrack>>(StringComparer.Ordinal);
        var byArtistAlbumTitle = new Dictionary<string, List<LocalImportTrack>>(StringComparer.Ordinal);
        var byArtistTitle = new Dictionary<string, List<LocalImportTrack>>(StringComparer.Ordinal);

        using var conn = OpenConnection();
        using (var localCmd = conn.CreateCommand())
        {
            localCmd.CommandText = "SELECT id, file_path, file_name, file_size, title, artist, album, play_count, last_played_at FROM tracks";
            using var lr = localCmd.ExecuteReader();
            while (lr.Read())
            {
                var id = lr.GetInt64(0);
                var fullPathNorm = Regex.Replace(lr.GetString(1).Replace('\\', '/'), "/+", "/").ToLowerInvariant();
                var fileNameNorm = lr.GetString(2).Trim().ToLowerInvariant();
                var fileSize = lr.GetInt64(3);
                var titleNorm = NormalizeMetaText(lr.GetValue(4));
                var artistNorm = NormalizeMetaText(lr.GetValue(5));
                var albumNorm = NormalizeMetaText(lr.GetValue(6));
                var playCount = lr.GetInt32(7);
                var lastPlayedRaw = lr.IsDBNull(8) ? null : lr.GetString(8);
                long lastPlayedMs = 0;
                if (!string.IsNullOrWhiteSpace(lastPlayedRaw) && DateTimeOffset.TryParse(lastPlayedRaw, out var dto))
                {
                    lastPlayedMs = dto.ToUnixTimeMilliseconds();
                }

                var item = new LocalImportTrack
                {
                    Id = id,
                    FullPathNorm = fullPathNorm,
                    FileNameNorm = fileNameNorm,
                    FileSize = fileSize,
                    TitleNorm = titleNorm,
                    ArtistNorm = artistNorm,
                    AlbumNorm = albumNorm,
                    PlayCount = playCount,
                    LastPlayedAt = lastPlayedRaw,
                    LastPlayedMs = lastPlayedMs
                };

                localById[id] = item;
                if (!string.IsNullOrEmpty(fullPathNorm)) byFullPath[fullPathNorm] = item;
                AddToBucket(byFileName, fileNameNorm, item);
                if (!string.IsNullOrEmpty(fileNameNorm) && fileSize > 0)
                {
                    AddToBucket(byFileNameSize, $"{fileNameNorm}|{fileSize}", item);
                }
                if (!string.IsNullOrEmpty(artistNorm) && !string.IsNullOrEmpty(titleNorm))
                {
                    AddToBucket(byArtistAlbumTitle, $"{artistNorm}|{albumNorm}|{titleNorm}", item);
                    AddToBucket(byArtistTitle, $"{artistNorm}|{titleNorm}", item);
                }
            }
        }

        var mergedTargets = new Dictionary<long, (int PlayCount, long LastPlayedMs)>();
        var toInsert = new List<ClementineSongRow>();

        foreach (var entry in clemEntries)
        {
            var slashIdx = entry.PathNorm.LastIndexOf('/');
            var clemFileName = slashIdx >= 0 ? entry.PathNorm[(slashIdx + 1)..] : entry.PathNorm;
            var clemArtist = NormalizeMetaText(entry.Artist);
            var clemAlbum = NormalizeMetaText(entry.Album);
            var clemTitle = NormalizeMetaText(entry.Title);

            LocalImportTrack? matched = null;

            // 1. Exact normalized file path match
            if (!string.IsNullOrEmpty(entry.PathNorm))
            {
                byFullPath.TryGetValue(entry.PathNorm, out matched);
            }

            // 2. Unique filename + file size match (handles moved folders)
            if (matched is null && !string.IsNullOrEmpty(clemFileName) && entry.Size > 0 &&
                byFileNameSize.TryGetValue($"{clemFileName}|{entry.Size}", out var sizeMatches) &&
                sizeMatches.Count == 1)
            {
                matched = sizeMatches[0];
            }

            // 3. Unique Artist + Album + Title match
            if (matched is null && !string.IsNullOrEmpty(clemArtist) && !string.IsNullOrEmpty(clemTitle) &&
                byArtistAlbumTitle.TryGetValue($"{clemArtist}|{clemAlbum}|{clemTitle}", out var metaMatches) &&
                metaMatches.Count == 1)
            {
                matched = metaMatches[0];
            }

            // 4. Unique Artist + Title match
            if (matched is null && !string.IsNullOrEmpty(clemArtist) && !string.IsNullOrEmpty(clemTitle) &&
                byArtistTitle.TryGetValue($"{clemArtist}|{clemTitle}", out var atMatches) &&
                atMatches.Count == 1)
            {
                matched = atMatches[0];
            }

            // 5. Unique filename when artist or title also matches
            if (matched is null && !string.IsNullOrEmpty(clemFileName) &&
                byFileName.TryGetValue(clemFileName, out var fnMatches) &&
                fnMatches.Count == 1 &&
                ((!string.IsNullOrEmpty(clemTitle) && fnMatches[0].TitleNorm == clemTitle) ||
                 (!string.IsNullOrEmpty(clemArtist) && fnMatches[0].ArtistNorm == clemArtist)))
            {
                matched = fnMatches[0];
            }

            if (matched is null)
            {
                if (entry.IsSupportedAudio && !string.IsNullOrEmpty(entry.FullPath))
                {
                    toInsert.Add(entry);
                }
                continue;
            }

            if (mergedTargets.TryGetValue(matched.Id, out var prev))
            {
                mergedTargets[matched.Id] = (
                    Math.Max(prev.PlayCount, entry.PlayCount),
                    Math.Max(prev.LastPlayedMs, entry.LastPlayedMs)
                );
            }
            else
            {
                mergedTargets[matched.Id] = (entry.PlayCount, entry.LastPlayedMs);
            }
        }

        int updatedTracks = 0;
        int unchangedTracks = 0;
        int importedTracks = 0;
        var nowIso = DateTimeOffset.UtcNow.ToString("O");

        using var tx = conn.BeginTransaction();
        foreach (var kv in mergedTargets)
        {
            if (!localById.TryGetValue(kv.Key, out var current)) continue;

            var safeCurrentPlayCount = current.PlayCount is >= 0 and <= 100_000 ? current.PlayCount : 0;
            var nextPlayCount = Math.Max(safeCurrentPlayCount, kv.Value.PlayCount);
            var nextLastIso = kv.Value.LastPlayedMs > current.LastPlayedMs
                ? DateTimeOffset.FromUnixTimeMilliseconds(kv.Value.LastPlayedMs).ToString("O")
                : current.LastPlayedAt;

            if (nextPlayCount != current.PlayCount || !string.Equals(nextLastIso, current.LastPlayedAt, StringComparison.Ordinal))
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE tracks SET play_count = $pc, last_played_at = $lp, updated_at = $now WHERE id = $id";
                upd.Parameters.AddWithValue("$pc", nextPlayCount);
                upd.Parameters.AddWithValue("$lp", (object?)nextLastIso ?? DBNull.Value);
                upd.Parameters.AddWithValue("$now", nowIso);
                upd.Parameters.AddWithValue("$id", kv.Key);
                upd.ExecuteNonQuery();
                updatedTracks++;
            }
            else
            {
                unchangedTracks++;
            }
        }

        foreach (var entry in toInsert)
        {
            var fileName = Path.GetFileName(entry.FullPath);
            if (string.IsNullOrWhiteSpace(fileName)) continue;

            var ext = Path.GetExtension(entry.FullPath).ToUpperInvariant();
            var fmt = ext switch
            {
                ".FLAC" => AudioFormat.FLAC,
                ".OGG" => AudioFormat.OGG,
                ".WAV" => AudioFormat.WAV,
                _ => AudioFormat.MP3
            };

            var title = !string.IsNullOrWhiteSpace(entry.Title)
                ? entry.Title.Trim()
                : Path.GetFileNameWithoutExtension(entry.FullPath);
            var artist = !string.IsNullOrWhiteSpace(entry.Artist)
                ? entry.Artist.Trim()
                : "Unknown Artist";
            var parentName = Path.GetFileName(Path.GetDirectoryName(entry.FullPath) ?? string.Empty);
            var album = !string.IsNullOrWhiteSpace(entry.Album)
                ? entry.Album.Trim()
                : (!string.IsNullOrWhiteSpace(parentName) ? parentName : "Local Library");
            var lastPlayedIso = entry.LastPlayedMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(entry.LastPlayedMs).ToString("O")
                : null;

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = @"
                INSERT OR IGNORE INTO tracks (
                    file_path, file_name, file_mtime_ticks, file_size, title, artist, album, album_artist,
                    track_number, duration_sec, format, sample_rate, bit_depth, cover_art,
                    mbid_recording, mbid_release, mbid_artist,
                    is_liked, play_count, last_played_at, indexed_at, updated_at, missing, needs_enrichment
                ) VALUES (
                    $path, $fname, $mtime, $size, $title, $artist, $album, $albumArtist,
                    $num, $dur, $fmt, $sr, $bd, NULL,
                    NULL, NULL, NULL,
                    0, $pc, $lp, $now, $now, 0, 1
                )";
            ins.Parameters.AddWithValue("$path", entry.FullPath);
            ins.Parameters.AddWithValue("$fname", fileName);
            ins.Parameters.AddWithValue("$mtime", entry.MtimeUtcTicks);
            ins.Parameters.AddWithValue("$size", entry.Size);
            ins.Parameters.AddWithValue("$title", title);
            ins.Parameters.AddWithValue("$artist", artist);
            ins.Parameters.AddWithValue("$album", album);
            ins.Parameters.AddWithValue("$albumArtist", string.IsNullOrWhiteSpace(entry.AlbumArtist) ? DBNull.Value : entry.AlbumArtist.Trim());
            ins.Parameters.AddWithValue("$num", (object?)entry.TrackNumber ?? DBNull.Value);
            ins.Parameters.AddWithValue("$dur", entry.DurationSeconds);
            ins.Parameters.AddWithValue("$fmt", fmt.ToString());
            ins.Parameters.AddWithValue("$sr", (object?)entry.SampleRate ?? DBNull.Value);
            ins.Parameters.AddWithValue("$bd", (object?)entry.BitDepth ?? DBNull.Value);
            ins.Parameters.AddWithValue("$pc", entry.PlayCount);
            ins.Parameters.AddWithValue("$lp", (object?)lastPlayedIso ?? DBNull.Value);
            ins.Parameters.AddWithValue("$now", nowIso);
            if (ins.ExecuteNonQuery() > 0)
            {
                importedTracks++;
            }
        }

        if (updatedTracks > 0 || importedTracks > 0)
        {
            using var clearFg = conn.CreateCommand();
            clearFg.Transaction = tx;
            clearFg.CommandText = "DELETE FROM forgotten_selection";
            clearFg.ExecuteNonQuery();
        }
        if (importedTracks > 0)
        {
            using var clearDyn = conn.CreateCommand();
            clearDyn.Transaction = tx;
            clearDyn.CommandText = "DELETE FROM smart_temp_exclusions WHERE playlist_key IN ('never_played', 'random_mix', 'forgotten')";
            clearDyn.ExecuteNonQuery();
        }
        SyncNeverPlayedSelection(conn, tx);
        SyncForgottenSelection(conn, tx);
        SyncRandomMixSelection(conn, tx);

        tx.Commit();

        if (importedTracks > 0)
        {
            SetSetting("last_indexed_at", nowIso);
        }

        string? inferredMusicDir = null;
        if (string.IsNullOrWhiteSpace(GetSetting("music_directory", "")))
        {
            inferredMusicDir = clemDirectoryCandidates.FirstOrDefault(Directory.Exists)
                ?? FindLongestCommonExistingDirectory(toInsert.Select(x => x.FullPath));
            if (!string.IsNullOrWhiteSpace(inferredMusicDir))
            {
                SetSetting("music_directory", inferredMusicDir);
            }
        }

        var pendingEnrichment = GetPendingEnrichmentCount();
        return new ClementineImportResult(
            totalSongsRead,
            tracksWithPlays,
            mergedTargets.Count,
            updatedTracks,
            unchangedTracks,
            importedTracks,
            pendingEnrichment,
            inferredMusicDir);
    }

    public int GetPendingEnrichmentCount()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM tracks WHERE missing = 0 AND COALESCE(needs_enrichment, 0) = 1";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public List<(long Id, string FilePath, long FileMtimeUtcTicks, long FileSize)> GetTracksNeedingEnrichment(int limit = 25)
    {
        var list = new List<(long, string, long, long)>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, file_path, file_mtime_ticks, file_size
            FROM tracks
            WHERE missing = 0 AND COALESCE(needs_enrichment, 0) = 1
            ORDER BY id ASC
            LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add((r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)));
        }
        return list;
    }

    public void ApplyEnrichmentBatch(IEnumerable<(long Id, TrackItem? Metadata, bool MarkMissing)> updates)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        foreach (var (id, meta, markMissing) in updates)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            if (markMissing)
            {
                cmd.CommandText = "UPDATE tracks SET missing = 1, needs_enrichment = 0, updated_at = $now WHERE id = $id";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$id", id);
            }
            else if (meta is null)
            {
                cmd.CommandText = "UPDATE tracks SET needs_enrichment = 0, updated_at = $now WHERE id = $id";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$id", id);
            }
            else
            {
                cmd.CommandText = @"
                    UPDATE tracks SET
                        file_name = $fname,
                        file_mtime_ticks = $mtime,
                        file_size = $size,
                        title = $title,
                        artist = $artist,
                        album = $album,
                        album_artist = $albumArtist,
                        track_number = $num,
                        duration_sec = $dur,
                        format = $fmt,
                        sample_rate = $sr,
                        bit_depth = $bd,
                        cover_art = COALESCE($cover, cover_art),
                        mbid_recording = $mbRec,
                        mbid_release = $mbRel,
                        mbid_artist = $mbArt,
                        needs_enrichment = 0,
                        missing = 0,
                        updated_at = $now
                    WHERE id = $id";
                cmd.Parameters.AddWithValue("$fname", meta.FileName);
                cmd.Parameters.AddWithValue("$mtime", meta.FileMtimeUtcTicks);
                cmd.Parameters.AddWithValue("$size", meta.FileSize);
                cmd.Parameters.AddWithValue("$title", meta.Title);
                cmd.Parameters.AddWithValue("$artist", meta.Artist);
                cmd.Parameters.AddWithValue("$album", meta.Album);
                cmd.Parameters.AddWithValue("$albumArtist", string.IsNullOrWhiteSpace(meta.AlbumArtist) ? DBNull.Value : meta.AlbumArtist.Trim());
                cmd.Parameters.AddWithValue("$num", (object?)meta.TrackNumber ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$dur", meta.DurationSeconds);
                cmd.Parameters.AddWithValue("$fmt", meta.Format.ToString());
                cmd.Parameters.AddWithValue("$sr", (object?)meta.SampleRate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$bd", (object?)meta.BitDepth ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$cover", (object?)meta.CoverArtBytes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$mbRec", (object?)meta.MbidRecording ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$mbRel", (object?)meta.MbidRelease ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$mbArt", (object?)meta.MbidArtist ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$id", id);
            }

            cmd.ExecuteNonQuery();
            CoverBitmapCache.InvalidateTrack(id);
        }

        tx.Commit();
    }
}
