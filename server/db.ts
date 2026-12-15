import fs from 'node:fs';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import type {
  AppSettings,
  AudioFormat,
  ClementineImportResult,
  LibraryStatsSummary,
  PlayEventRecord,
  PlaylistRecord,
  ScrobbleProviderId,
  ScrobbleProviderView,
  ScrobbleQueueRecord,
  SmartPlaylistCounts,
  SmartPlaylistKey,
  StatsPeriod,
  SyncResult,
  ThemeMode,
  TopAlbumStat,
  TrackFingerprint,
  TrackRecord,
  TrackUpsertInput,
} from '../src/types/music.ts';

export interface ScrobbleProviderInternal {
  id: ScrobbleProviderId;
  display_name: string;
  enabled: boolean;
  username: string;
  api_key: string;
  api_secret: string;
  session_key: string;
  user_token: string;
  custom_endpoint: string;
  last_sync_at: string | null;
}

const DATA_DIR = process.env.KRATEDIGGER_DATA_DIR?.trim()
  ? path.resolve(process.env.KRATEDIGGER_DATA_DIR.trim())
  : path.resolve(process.cwd(), 'data');
fs.mkdirSync(DATA_DIR, { recursive: true });
const DB_PATH = path.join(DATA_DIR, 'aether.db');

const db = new DatabaseSync(DB_PATH);
db.exec(`
  PRAGMA journal_mode = WAL;
  PRAGMA foreign_keys = ON;

  CREATE TABLE IF NOT EXISTS tracks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    relative_path TEXT NOT NULL UNIQUE,
    file_name TEXT NOT NULL,
    file_mtime INTEGER NOT NULL,
    file_size INTEGER NOT NULL,
    title TEXT NOT NULL,
    artist TEXT NOT NULL,
    album TEXT NOT NULL,
    track_number INTEGER,
    year INTEGER,
    genre TEXT,
    duration_sec REAL NOT NULL DEFAULT 0,
    format TEXT NOT NULL,
    sample_rate INTEGER,
    bit_depth INTEGER,
    bitrate INTEGER,
    cover_data_url TEXT,
    is_liked INTEGER NOT NULL DEFAULT 0,
    play_count INTEGER NOT NULL DEFAULT 0,
    last_played_at TEXT,
    indexed_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    missing INTEGER NOT NULL DEFAULT 0
  );

  CREATE INDEX IF NOT EXISTS idx_tracks_missing_play ON tracks(missing, play_count);
  CREATE INDEX IF NOT EXISTS idx_tracks_play_count ON tracks(play_count);
  CREATE INDEX IF NOT EXISTS idx_tracks_last_played ON tracks(last_played_at);
  CREATE INDEX IF NOT EXISTS idx_tracks_liked ON tracks(is_liked);
  CREATE INDEX IF NOT EXISTS idx_tracks_format ON tracks(format);
  CREATE INDEX IF NOT EXISTS idx_tracks_artist_album ON tracks(artist, album);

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
    PRIMARY KEY (playlist_id, track_id)
  );

  CREATE TABLE IF NOT EXISTS never_played_selection (
    track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
    position INTEGER NOT NULL DEFAULT 0
  );

  CREATE TABLE IF NOT EXISTS random_mix_selection (
    track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
    position INTEGER NOT NULL DEFAULT 0,
    pending_removal INTEGER NOT NULL DEFAULT 0
  );

  CREATE TABLE IF NOT EXISTS forgotten_selection (
    track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
    position INTEGER NOT NULL DEFAULT 0
  );

  CREATE TABLE IF NOT EXISTS smart_temp_exclusions (
    playlist_key TEXT NOT NULL,
    track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
    excluded_at TEXT NOT NULL,
    PRIMARY KEY (playlist_key, track_id)
  );

  CREATE TABLE IF NOT EXISTS play_events (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
    played_at TEXT NOT NULL,
    duration_listened_sec REAL NOT NULL DEFAULT 0
  );

  CREATE INDEX IF NOT EXISTS idx_play_events_played_at ON play_events(played_at);
  CREATE INDEX IF NOT EXISTS idx_play_events_track_id ON play_events(track_id);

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
    custom_endpoint TEXT NOT NULL DEFAULT '',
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
    created_at TEXT NOT NULL,
    sent_at TEXT
  );
`);

function ensureColumn(table: string, column: string, definition: string): void {
  const existing = db.prepare(`PRAGMA table_info(${table})`).all() as Array<{ name?: string }>;
  const hasCol = existing.some((c) => String(c.name ?? '').toLowerCase() === column.toLowerCase());
  if (!hasCol) {
    db.exec(`ALTER TABLE ${table} ADD COLUMN ${column} ${definition}`);
  }
}

ensureColumn('tracks', 'mbid_recording', 'TEXT');
ensureColumn('tracks', 'mbid_release', 'TEXT');
ensureColumn('tracks', 'mbid_artist', 'TEXT');
ensureColumn('random_mix_selection', 'pending_removal', 'INTEGER NOT NULL DEFAULT 0');
ensureColumn('playlists', 'position', 'INTEGER NOT NULL DEFAULT 0');
ensureColumn('scrobble_queue', 'mbid_recording', "TEXT NOT NULL DEFAULT ''");
ensureColumn('scrobble_queue', 'mbid_release', "TEXT NOT NULL DEFAULT ''");
ensureColumn('scrobble_queue', 'mbid_artist', "TEXT NOT NULL DEFAULT ''");

db.exec(`
  UPDATE tracks
  SET play_count = CASE
    WHEN (SELECT COUNT(*) FROM play_events pe WHERE pe.track_id = tracks.id) > 0
      THEN (SELECT COUNT(*) FROM play_events pe WHERE pe.track_id = tracks.id)
    WHEN last_played_at IS NOT NULL AND last_played_at != ''
      THEN 1
    ELSE 0
  END
  WHERE play_count < 0 OR play_count > 100000;
`);

// Seed default settings and scrobble provider rows (no built-in audio tracks)
const seedSettingStmt = db.prepare(
  'INSERT OR IGNORE INTO app_settings (key, value) VALUES (?, ?)'
);
seedSettingStmt.run('theme_mode', 'dark');
seedSettingStmt.run('indexed_directory_name', '');
seedSettingStmt.run('scan_on_startup', 'true');
seedSettingStmt.run('last_indexed_at', '');

const seedProviderStmt = db.prepare(
  'INSERT OR IGNORE INTO scrobble_providers (id, display_name) VALUES (?, ?)'
);
seedProviderStmt.run('lastfm', 'Last.fm');
seedProviderStmt.run('librefm', 'Libre.fm');
seedProviderStmt.run('listenbrainz', 'ListenBrainz');

function sanitizeCoverDataUrl(value: string | null | undefined): string | null {
  if (!value || typeof value !== 'string') return null;
  if (/^data:image\/(jpeg|jpg|png|webp|gif);base64,[A-Za-z0-9+/=]+$/i.test(value)) {
    return value.slice(0, 1_500_000);
  }
  return null;
}

function normalizeFormat(fmt: string): AudioFormat {
  const upper = String(fmt || '').toUpperCase();
  if (upper === 'FLAC' || upper === 'OGG' || upper === 'WAV' || upper === 'MP3') {
    return upper;
  }
  return 'MP3';
}

function mapTrackRow(row: Record<string, unknown>): TrackRecord {
  return {
    id: Number(row.id),
    relative_path: String(row.relative_path),
    file_name: String(row.file_name),
    file_mtime: Number(row.file_mtime),
    file_size: Number(row.file_size),
    title: String(row.title),
    artist: String(row.artist),
    album: String(row.album),
    track_number: row.track_number === null ? null : Number(row.track_number),
    year: row.year === null ? null : Number(row.year),
    genre: row.genre === null ? null : String(row.genre),
    duration_sec: Number(row.duration_sec),
    format: normalizeFormat(String(row.format)),
    sample_rate: row.sample_rate === null ? null : Number(row.sample_rate),
    bit_depth: row.bit_depth === null ? null : Number(row.bit_depth),
    bitrate: row.bitrate === null ? null : Number(row.bitrate),
    cover_data_url: row.cover_data_url ? String(row.cover_data_url) : null,
    is_liked: Boolean(row.is_liked),
    play_count: Number(row.play_count),
    last_played_at: row.last_played_at ? String(row.last_played_at) : null,
    mbid_recording: row.mbid_recording ? String(row.mbid_recording) : null,
    mbid_release: row.mbid_release ? String(row.mbid_release) : null,
    mbid_artist: row.mbid_artist ? String(row.mbid_artist) : null,
    indexed_at: String(row.indexed_at),
    updated_at: String(row.updated_at),
    missing: Boolean(row.missing),
  };
}

function maskSecret(secret: string): string {
  if (!secret) return '';
  if (secret.length <= 4) return '••••';
  return `••••${secret.slice(-4)}`;
}

export function getSettings(): AppSettings {
  const rows = db
    .prepare('SELECT key, value FROM app_settings')
    .all() as Array<{ key: string; value: string }>;
  const map = new Map(rows.map((r) => [r.key, r.value]));
  const rawTheme = map.get('theme_mode');
  const theme_mode: ThemeMode =
    rawTheme === 'light' || rawTheme === 'dark' || rawTheme === 'system'
      ? rawTheme
      : 'dark';
  return {
    theme_mode,
    indexed_directory_name: map.get('indexed_directory_name') ?? '',
    scan_on_startup: (map.get('scan_on_startup') ?? 'true') === 'true',
    last_indexed_at: map.get('last_indexed_at') ?? '',
  };
}

export function updateSettings(patch: Partial<AppSettings>): AppSettings {
  const upsert = db.prepare(
    'INSERT INTO app_settings (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value'
  );
  if (
    patch.theme_mode === 'light' ||
    patch.theme_mode === 'dark' ||
    patch.theme_mode === 'system'
  ) {
    upsert.run('theme_mode', patch.theme_mode);
  }
  if (typeof patch.indexed_directory_name === 'string') {
    upsert.run('indexed_directory_name', patch.indexed_directory_name.slice(0, 260));
  }
  if (typeof patch.scan_on_startup === 'boolean') {
    upsert.run('scan_on_startup', patch.scan_on_startup ? 'true' : 'false');
  }
  return getSettings();
}

export function getTrackFingerprints(): TrackFingerprint[] {
  const rows = db
    .prepare('SELECT relative_path, file_mtime, file_size, missing FROM tracks')
    .all() as Array<{
    relative_path: string;
    file_mtime: number;
    file_size: number;
    missing: number;
  }>;
  return rows.map((r) => ({
    relative_path: r.relative_path,
    file_mtime: Number(r.file_mtime),
    file_size: Number(r.file_size),
    missing: Boolean(r.missing),
  }));
}

export function syncLibraryTracks(input: {
  directoryName: string;
  upserts: TrackUpsertInput[];
  presentPaths: string[];
  fullScan: boolean;
}): SyncResult {
  const now = new Date().toISOString();
  let added = 0;
  let updated = 0;
  let restored = 0;
  let markedMissing = 0;
  let unchanged = 0;

  const findStmt = db.prepare(
    'SELECT id, file_mtime, file_size, missing FROM tracks WHERE relative_path = ?'
  );
  const insertStmt = db.prepare(`
    INSERT INTO tracks (
      relative_path, file_name, file_mtime, file_size, title, artist, album,
      track_number, year, genre, duration_sec, format, sample_rate, bit_depth,
      bitrate, cover_data_url, mbid_recording, mbid_release, mbid_artist,
      is_liked, play_count, last_played_at, indexed_at, updated_at, missing
    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, 0, NULL, ?, ?, 0)
  `);
  const updateStmt = db.prepare(`
    UPDATE tracks SET
      file_name = ?,
      file_mtime = ?,
      file_size = ?,
      title = ?,
      artist = ?,
      album = ?,
      track_number = ?,
      year = ?,
      genre = ?,
      duration_sec = ?,
      format = ?,
      sample_rate = ?,
      bit_depth = ?,
      bitrate = ?,
      cover_data_url = COALESCE(?, cover_data_url),
      mbid_recording = ?,
      mbid_release = ?,
      mbid_artist = ?,
      updated_at = ?,
      missing = 0
    WHERE id = ?
  `);

  db.exec('BEGIN IMMEDIATE');
  try {
    for (const item of input.upserts) {
      const relPath = String(item.relative_path || '').trim();
      if (!relPath) continue;
      const existing = findStmt.get(relPath) as
        | { id: number; file_mtime: number; file_size: number; missing: number }
        | undefined;
      const cleanCover = sanitizeCoverDataUrl(item.cover_data_url);
      const format = normalizeFormat(item.format);
      const title = String(item.title || item.file_name || 'Unknown Track').slice(0, 300);
      const artist = String(item.artist || 'Unknown Artist').slice(0, 300);
      const album = String(item.album || 'Unknown Album').slice(0, 300);
      const durationSec = Number.isFinite(item.duration_sec) ? Math.max(0, item.duration_sec) : 0;
      const mbidRecording = item.mbid_recording ? String(item.mbid_recording).trim().slice(0, 64) : null;
      const mbidRelease = item.mbid_release ? String(item.mbid_release).trim().slice(0, 64) : null;
      const mbidArtist = item.mbid_artist ? String(item.mbid_artist).trim().slice(0, 260) : null;

      if (!existing) {
        insertStmt.run(
          relPath,
          String(item.file_name || relPath).slice(0, 300),
          Math.round(Number(item.file_mtime) || 0),
          Math.round(Number(item.file_size) || 0),
          title,
          artist,
          album,
          item.track_number ?? null,
          item.year ?? null,
          item.genre ? String(item.genre).slice(0, 120) : null,
          durationSec,
          format,
          item.sample_rate ?? null,
          item.bit_depth ?? null,
          item.bitrate ?? null,
          cleanCover,
          mbidRecording,
          mbidRelease,
          mbidArtist,
          now,
          now
        );
        added++;
      } else {
        const changed =
          Number(existing.file_mtime) !== Math.round(Number(item.file_mtime) || 0) ||
          Number(existing.file_size) !== Math.round(Number(item.file_size) || 0) ||
          Boolean(existing.missing);

        if (changed) {
          updateStmt.run(
            String(item.file_name || relPath).slice(0, 300),
            Math.round(Number(item.file_mtime) || 0),
            Math.round(Number(item.file_size) || 0),
            title,
            artist,
            album,
            item.track_number ?? null,
            item.year ?? null,
            item.genre ? String(item.genre).slice(0, 120) : null,
            durationSec,
            format,
            item.sample_rate ?? null,
            item.bit_depth ?? null,
            item.bitrate ?? null,
            cleanCover,
            mbidRecording,
            mbidRelease,
            mbidArtist,
            now,
            existing.id
          );
          db.prepare(
            "DELETE FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks' AND track_id = ?"
          ).run(existing.id);
          if (existing.missing) {
            restored++;
          } else {
            updated++;
          }
        } else {
          unchanged++;
        }
      }
    }

    if (added > 0 || restored > 0) {
      db.prepare(
        "DELETE FROM smart_temp_exclusions WHERE playlist_key IN ('never_played', 'random_mix', 'forgotten')"
      ).run();
    }

    if (input.fullScan) {
      const presentSet = new Set(input.presentPaths);
      const activeRows = db
        .prepare('SELECT id, relative_path FROM tracks WHERE missing = 0')
        .all() as Array<{ id: number; relative_path: string }>;
      const markMissingStmt = db.prepare(
        'UPDATE tracks SET missing = 1, updated_at = ? WHERE id = ?'
      );
      for (const row of activeRows) {
        if (!presentSet.has(row.relative_path)) {
          markMissingStmt.run(now, row.id);
          markedMissing++;
        }
      }
      unchanged = Math.max(0, presentSet.size - added - updated - restored);
    }

    const settingUpsert = db.prepare(
      'INSERT INTO app_settings (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value'
    );
    if (input.directoryName) {
      settingUpsert.run('indexed_directory_name', input.directoryName.slice(0, 260));
    }
    settingUpsert.run('last_indexed_at', now);

    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }

  const totalRow = db
    .prepare('SELECT COUNT(*) AS count FROM tracks WHERE missing = 0')
    .get() as { count: number };

  return {
    added,
    updated,
    restored,
    markedMissing,
    unchanged,
    totalActive: Number(totalRow.count),
  };
}

function syncNeverPlayedSelection(preserveTrackId?: number, excludeTrackId?: number): void {
  const targetCount = 20;
  const preserveId =
    typeof preserveTrackId === 'number' && Number.isFinite(preserveTrackId)
      ? preserveTrackId
      : -1;
  const excludeId =
    typeof excludeTrackId === 'number' && Number.isFinite(excludeTrackId)
      ? excludeTrackId
      : -1;

  const chk = db
    .prepare(`
      SELECT
        (SELECT COUNT(*) FROM never_played_selection) AS total_count,
        (SELECT COUNT(*)
         FROM never_played_selection nps
         JOIN tracks t ON t.id = nps.track_id
         WHERE t.missing = 0
           AND t.id != ?
           AND (t.play_count = 0 OR t.id = ?)
           AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')) AS valid_count
    `)
    .get(excludeId, preserveId) as { total_count: number; valid_count: number };

  let currentCount = Number(chk?.total_count ?? 0);
  const validCount = Number(chk?.valid_count ?? 0);

  if (currentCount === validCount && currentCount === targetCount) {
    return;
  }

  if (currentCount > validCount) {
    db.prepare(`
      DELETE FROM never_played_selection
      WHERE track_id = ?
         OR track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')
         OR track_id NOT IN (
        SELECT id FROM tracks WHERE missing = 0 AND (play_count = 0 OR id = ?)
      )
    `).run(excludeId, preserveId);
    currentCount = validCount;
  }

  if (currentCount < targetCount) {
    const candidates = db
      .prepare(`
        SELECT id
        FROM tracks
        WHERE missing = 0 AND play_count = 0
          AND id != ?
          AND id NOT IN (SELECT track_id FROM never_played_selection)
          AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')
        ORDER BY RANDOM()
        LIMIT ?
      `)
      .all(excludeId, targetCount - currentCount) as Array<{ id: number }>;

    if (candidates.length > 0) {
      const maxRow = db
        .prepare('SELECT COALESCE(MAX(position), -1) AS max_pos FROM never_played_selection')
        .get() as { max_pos: number };
      let nextPos = Number(maxRow?.max_pos ?? -1) + 1;

      const insertStmt = db.prepare(
        'INSERT OR IGNORE INTO never_played_selection (track_id, position) VALUES (?, ?)'
      );
      for (const row of candidates) {
        insertStmt.run(Number(row.id), nextPos++);
      }
    }
  } else if (currentCount > targetCount) {
    db.prepare(`
      DELETE FROM never_played_selection
      WHERE track_id NOT IN (
        SELECT track_id FROM never_played_selection ORDER BY position ASC LIMIT ?
      )
    `).run(targetCount);
  }
}

function syncForgottenSelection(excludeTrackId?: number): void {
  const targetCount = 20;

  if (typeof excludeTrackId !== 'number' || !Number.isFinite(excludeTrackId)) {
    const chk = db
      .prepare(`
        SELECT
          (SELECT COUNT(*) FROM forgotten_selection) AS total_count,
          (SELECT COUNT(*)
           FROM forgotten_selection fs
           JOIN tracks t ON t.id = fs.track_id
           WHERE t.missing = 0
             AND t.play_count > 0
             AND t.last_played_at IS NOT NULL
             AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')) AS valid_count
      `)
      .get() as { total_count: number; valid_count: number };
    if (
      Number(chk?.total_count ?? 0) === targetCount &&
      Number(chk?.valid_count ?? 0) === targetCount
    ) {
      return;
    }
  }

  if (typeof excludeTrackId === 'number' && Number.isFinite(excludeTrackId)) {
    db.prepare(`
      DELETE FROM forgotten_selection
      WHERE track_id = ?
         OR track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
         OR track_id NOT IN (
        SELECT id FROM tracks WHERE missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL
      )
    `).run(excludeTrackId);
  } else {
    db.exec(`
      DELETE FROM forgotten_selection
      WHERE track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
         OR track_id NOT IN (
        SELECT id FROM tracks WHERE missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL
      )
    `);
  }

  const countRow = db
    .prepare('SELECT COUNT(*) AS count FROM forgotten_selection')
    .get() as { count: number };
  const currentCount = Number(countRow?.count ?? 0);

  if (currentCount < targetCount) {
    const maxRow = db
      .prepare('SELECT COALESCE(MAX(position), -1) AS max_pos FROM forgotten_selection')
      .get() as { max_pos: number };
    let nextPos = Number(maxRow?.max_pos ?? -1) + 1;

    const hasExclude = typeof excludeTrackId === 'number' && Number.isFinite(excludeTrackId);
    const orderExpr = hasExclude
      ? 'CASE WHEN id = ? THEN 1 ELSE 0 END ASC, last_played_at ASC, play_count ASC'
      : 'last_played_at ASC, play_count ASC';

    const stmt = db.prepare(`
      SELECT id
      FROM tracks
      WHERE missing = 0 AND play_count > 0 AND last_played_at IS NOT NULL
        AND id NOT IN (SELECT track_id FROM forgotten_selection)
        AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
      ORDER BY ${orderExpr}
      LIMIT ?
    `);

    const candidates = (
      hasExclude
        ? stmt.all(excludeTrackId!, targetCount - currentCount)
        : stmt.all(targetCount - currentCount)
    ) as Array<{ id: number }>;

    const insertStmt = db.prepare(
      'INSERT OR IGNORE INTO forgotten_selection (track_id, position) VALUES (?, ?)'
    );
    for (const row of candidates) {
      insertStmt.run(Number(row.id), nextPos++);
    }
  } else if (currentCount > targetCount) {
    db.prepare(`
      DELETE FROM forgotten_selection
      WHERE track_id NOT IN (
        SELECT track_id FROM forgotten_selection ORDER BY position ASC LIMIT ?
      )
    `).run(targetCount);
  }
}

function syncRandomMixSelection(preserveTrackId?: number, excludeTrackId?: number): void {
  const targetCount = 20;
  const preserveId =
    typeof preserveTrackId === 'number' && Number.isFinite(preserveTrackId)
      ? preserveTrackId
      : -1;
  const excludeId =
    typeof excludeTrackId === 'number' && Number.isFinite(excludeTrackId)
      ? excludeTrackId
      : -1;

  const chk = db
    .prepare(`
      SELECT
        (SELECT COUNT(*) FROM random_mix_selection) AS total_count,
        (SELECT COUNT(*)
         FROM random_mix_selection rms
         JOIN tracks t ON t.id = rms.track_id
         WHERE t.missing = 0
           AND t.id != ?
           AND (rms.pending_removal = 0 OR t.id = ?)
           AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')) AS valid_count
    `)
    .get(excludeId, preserveId) as { total_count: number; valid_count: number };

  let currentCount = Number(chk?.total_count ?? 0);
  const validCount = Number(chk?.valid_count ?? 0);

  if (currentCount === validCount && currentCount === targetCount) {
    return;
  }

  if (currentCount > validCount) {
    db.prepare(`
      DELETE FROM random_mix_selection
      WHERE track_id = ?
         OR (pending_removal = 1 AND track_id != ?)
         OR track_id IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')
         OR track_id NOT IN (SELECT id FROM tracks WHERE missing = 0)
    `).run(excludeId, preserveId);
    currentCount = validCount;
  }

  if (currentCount < targetCount) {
    const candidates = db
      .prepare(`
        SELECT id
        FROM tracks
        WHERE missing = 0
          AND id != ?
          AND id NOT IN (SELECT track_id FROM random_mix_selection)
          AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')
        ORDER BY RANDOM()
        LIMIT ?
      `)
      .all(excludeId, targetCount - currentCount) as Array<{ id: number }>;

    if (candidates.length > 0) {
      const maxRow = db
        .prepare('SELECT COALESCE(MAX(position), -1) AS max_pos FROM random_mix_selection')
        .get() as { max_pos: number };
      let nextPos = Number(maxRow?.max_pos ?? -1) + 1;

      const insertStmt = db.prepare(
        'INSERT OR IGNORE INTO random_mix_selection (track_id, position, pending_removal) VALUES (?, ?, 0)'
      );
      for (const row of candidates) {
        insertStmt.run(Number(row.id), nextPos++);
      }
    }
  } else if (currentCount > targetCount) {
    db.prepare(`
      DELETE FROM random_mix_selection
      WHERE track_id NOT IN (
        SELECT track_id FROM random_mix_selection ORDER BY position ASC LIMIT ?
      )
    `).run(targetCount);
  }
}

export function getTracks(params: {
  view?: string;
  playlistId?: number;
  format?: string;
  q?: string;
  sort?: string;
  dir?: string;
  limit?: number;
  preserveNeverPlayedId?: number;
  preserveRandomMixId?: number;
}): {
  tracks: TrackRecord[];
  totalCount: number;
  totalDurationSec: number;
  formats: AudioFormat[];
} {
  const preserveId =
    typeof params.preserveNeverPlayedId === 'number' &&
    Number.isFinite(params.preserveNeverPlayedId)
      ? params.preserveNeverPlayedId
      : -1;
  const preserveRandomId =
    typeof params.preserveRandomMixId === 'number' &&
    Number.isFinite(params.preserveRandomMixId)
      ? params.preserveRandomMixId
      : -1;

  const conditions: string[] = ['t.missing = 0'];
  const values: Array<string | number> = [];
  let fromClause = 'tracks t';
  let joinClause = '';
  let defaultOrder = 't.artist ASC, t.album ASC, COALESCE(t.track_number, 9999) ASC, t.title ASC';
  const isLibraryView =
    !params.playlistId &&
    (!params.view || params.view === 'library');

  if (params.playlistId && Number.isFinite(params.playlistId)) {
    joinClause = 'INNER JOIN playlist_tracks pt ON pt.track_id = t.id';
    conditions.push('pt.playlist_id = ?');
    values.push(params.playlistId);
    defaultOrder = 'pt.position ASC, t.id ASC';
  } else {
    switch (params.view) {
      case 'never_played':
        syncNeverPlayedSelection(preserveId > 0 ? preserveId : undefined);
        joinClause = 'INNER JOIN never_played_selection nps ON nps.track_id = t.id';
        conditions.push('(t.play_count = 0 OR t.id = ?)');
        values.push(preserveId);
        defaultOrder = 'nps.position ASC';
        break;
      case 'random_mix':
        syncRandomMixSelection(preserveRandomId > 0 ? preserveRandomId : undefined);
        joinClause = 'INNER JOIN random_mix_selection rms ON rms.track_id = t.id';
        conditions.push('(rms.pending_removal = 0 OR t.id = ?)');
        values.push(preserveRandomId);
        defaultOrder = 'rms.position ASC';
        break;
      case 'forgotten':
        syncForgottenSelection();
        joinClause = 'INNER JOIN forgotten_selection fs ON fs.track_id = t.id';
        conditions.push('t.play_count > 0 AND t.last_played_at IS NOT NULL');
        defaultOrder = 'fs.position ASC';
        break;
      case 'newest_tracks':
        fromClause =
          "(SELECT * FROM tracks WHERE missing = 0 AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks') ORDER BY indexed_at DESC, id DESC LIMIT 20) t";
        defaultOrder = 't.indexed_at DESC, t.id DESC';
        break;
      case 'recently_played':
        fromClause =
          "(SELECT * FROM tracks WHERE missing = 0 AND last_played_at IS NOT NULL AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'recently_played') ORDER BY last_played_at DESC LIMIT 20) t";
        conditions.push('t.last_played_at IS NOT NULL');
        defaultOrder = 't.last_played_at DESC';
        break;
      case 'loved':
        conditions.push(
          "t.is_liked = 1 AND t.id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'loved')"
        );
        defaultOrder = 'COALESCE(t.last_played_at, t.indexed_at) DESC, t.title ASC';
        break;
      default:
        break;
    }
  }

  if (params.format && ['MP3', 'FLAC', 'OGG', 'WAV'].includes(params.format.toUpperCase())) {
    conditions.push('t.format = ?');
    values.push(params.format.toUpperCase());
  }

  if (params.q && params.q.trim()) {
    const like = `%${params.q.trim()}%`;
    conditions.push('(t.title LIKE ? OR t.artist LIKE ? OR t.album LIKE ? OR t.file_name LIKE ?)');
    values.push(like, like, like, like);
  }

  const sortMap: Record<string, string> = {
    title: 't.title',
    artist: 't.artist',
    album: 't.album',
    format: 't.format',
    play_count: 't.play_count',
    last_played_at: 't.last_played_at',
    duration_sec: 't.duration_sec',
  };

  let orderClause = defaultOrder;
  if (params.sort && sortMap[params.sort]) {
    const dir = params.dir === 'desc' ? 'DESC' : 'ASC';
    if (params.sort === 'last_played_at') {
      orderClause = `CASE WHEN t.last_played_at IS NULL THEN 1 ELSE 0 END ASC, t.last_played_at ${dir}, t.title ASC`;
    } else {
      orderClause = `${sortMap[params.sort]} ${dir}, t.title ASC`;
    }
  }

  const libraryLimit =
    typeof params.limit === 'number' && Number.isFinite(params.limit) && params.limit > 0
      ? Math.min(50000, Math.floor(params.limit))
      : 200;

  let limitClause = '';
  const queryValues = [...values];
  if (
    params.view === 'never_played' ||
    params.view === 'newest_tracks' ||
    params.view === 'random_mix' ||
    params.view === 'forgotten' ||
    params.view === 'recently_played'
  ) {
    limitClause = 'LIMIT 20';
  } else if (isLibraryView) {
    limitClause = 'LIMIT ?';
    queryValues.push(libraryLimit);
  }

  const whereSql = conditions.join(' AND ');
  const sql = `
    SELECT t.*
    FROM ${fromClause}
    ${joinClause}
    WHERE ${whereSql}
    ORDER BY ${orderClause}
    ${limitClause}
  `;

  const rows = db.prepare(sql).all(...queryValues) as Array<Record<string, unknown>>;
  const tracks = rows.map(mapTrackRow);

  if (isLibraryView) {
    const agg = db
      .prepare(`
        SELECT COUNT(*) AS total_count, COALESCE(SUM(t.duration_sec), 0) AS total_duration_sec
        FROM ${fromClause}
        ${joinClause}
        WHERE ${whereSql}
      `)
      .get(...values) as { total_count: number; total_duration_sec: number };
    const fmtRows = db
      .prepare(`
        SELECT DISTINCT t.format AS format
        FROM ${fromClause}
        ${joinClause}
        WHERE ${whereSql}
        ORDER BY t.format ASC
      `)
      .all(...values) as Array<{ format: string }>;

    return {
      tracks,
      totalCount: Number(agg?.total_count ?? tracks.length),
      totalDurationSec: Number(agg?.total_duration_sec ?? 0),
      formats: fmtRows.map((r) => normalizeFormat(r.format)),
    };
  }

  return {
    tracks,
    totalCount: tracks.length,
    totalDurationSec: tracks.reduce((sum, t) => sum + (t.duration_sec || 0), 0),
    formats: Array.from(new Set(tracks.map((t) => t.format))),
  };
}

export function getTrackById(id: number): TrackRecord | null {
  const row = db.prepare('SELECT * FROM tracks WHERE id = ?').get(id) as
    | Record<string, unknown>
    | undefined;
  return row ? mapTrackRow(row) : null;
}

export function getSmartCounts(preserveNeverPlayedId?: number): SmartPlaylistCounts {
  const preserveId =
    typeof preserveNeverPlayedId === 'number' && Number.isFinite(preserveNeverPlayedId)
      ? preserveNeverPlayedId
      : -1;

  const row = db
    .prepare(`
      SELECT
        COUNT(*) AS library,
        SUM(
          CASE
            WHEN (
              play_count = 0
              OR (id = ? AND id IN (SELECT track_id FROM never_played_selection))
            )
            AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'never_played')
            THEN 1 ELSE 0
          END
        ) AS never_played,
        SUM(
          CASE
            WHEN id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'newest_tracks')
            THEN 1 ELSE 0
          END
        ) AS newest_tracks,
        SUM(
          CASE
            WHEN id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'random_mix')
            THEN 1 ELSE 0
          END
        ) AS random_mix,
        SUM(
          CASE
            WHEN play_count > 0 AND last_played_at IS NOT NULL
              AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'forgotten')
            THEN 1 ELSE 0
          END
        ) AS forgotten,
        SUM(
          CASE
            WHEN last_played_at IS NOT NULL
              AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'recently_played')
            THEN 1 ELSE 0
          END
        ) AS recently_played,
        SUM(
          CASE
            WHEN is_liked = 1
              AND id NOT IN (SELECT track_id FROM smart_temp_exclusions WHERE playlist_key = 'loved')
            THEN 1 ELSE 0
          END
        ) AS loved
      FROM tracks
      WHERE missing = 0
    `)
    .get(preserveId) as Record<string, number | null>;

  return {
    library: Number(row.library ?? 0),
    never_played: Math.min(20, Number(row.never_played ?? 0)),
    newest_tracks: Math.min(20, Number(row.newest_tracks ?? 0)),
    random_mix: Math.min(20, Number(row.random_mix ?? 0)),
    forgotten: Math.min(20, Number(row.forgotten ?? 0)),
    recently_played: Math.min(20, Number(row.recently_played ?? 0)),
    loved: Number(row.loved ?? 0),
  };
}

export function finalizeNeverPlayedSelection(): SmartPlaylistCounts {
  syncNeverPlayedSelection();
  return getSmartCounts();
}

export function finalizeRandomMixSelection(excludeTrackId?: number): SmartPlaylistCounts {
  syncRandomMixSelection(undefined, excludeTrackId);
  return getSmartCounts();
}

export function removeTrackFromSmartPlaylist(
  view: SmartPlaylistKey,
  trackId: number
): SmartPlaylistCounts {
  const now = new Date().toISOString();
  db.exec('BEGIN IMMEDIATE');
  try {
    if (view === 'never_played') {
      db.prepare('DELETE FROM never_played_selection WHERE track_id = ?').run(trackId);
      syncNeverPlayedSelection(undefined, trackId);
      const selCount = db
        .prepare('SELECT COUNT(*) AS cnt FROM never_played_selection')
        .get() as { cnt: number };
      if (Number(selCount?.cnt ?? 0) < 20) {
        db.prepare(
          'INSERT OR REPLACE INTO smart_temp_exclusions (playlist_key, track_id, excluded_at) VALUES (?, ?, ?)'
        ).run(view, trackId, now);
      }
    } else if (view === 'random_mix') {
      db.prepare('DELETE FROM random_mix_selection WHERE track_id = ?').run(trackId);
      syncRandomMixSelection(undefined, trackId);
      const selCount = db
        .prepare('SELECT COUNT(*) AS cnt FROM random_mix_selection')
        .get() as { cnt: number };
      if (Number(selCount?.cnt ?? 0) < 20) {
        db.prepare(
          'INSERT OR REPLACE INTO smart_temp_exclusions (playlist_key, track_id, excluded_at) VALUES (?, ?, ?)'
        ).run(view, trackId, now);
      }
    } else if (view === 'forgotten') {
      syncForgottenSelection(trackId);
      const selCount = db
        .prepare('SELECT COUNT(*) AS cnt FROM forgotten_selection')
        .get() as { cnt: number };
      if (Number(selCount?.cnt ?? 0) < 20) {
        db.prepare(
          'INSERT OR REPLACE INTO smart_temp_exclusions (playlist_key, track_id, excluded_at) VALUES (?, ?, ?)'
        ).run(view, trackId, now);
      }
    } else if (view === 'newest_tracks' || view === 'recently_played' || view === 'loved') {
      db.prepare(
        'INSERT OR REPLACE INTO smart_temp_exclusions (playlist_key, track_id, excluded_at) VALUES (?, ?, ?)'
      ).run(view, trackId, now);
    }
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
  return getSmartCounts();
}

export function toggleTrackLike(trackId: number): TrackRecord | null {
  const existing = getTrackById(trackId);
  if (!existing) return null;
  const next = existing.is_liked ? 0 : 1;
  db.prepare('UPDATE tracks SET is_liked = ?, updated_at = ? WHERE id = ?').run(
    next,
    new Date().toISOString(),
    trackId
  );
  db.prepare("DELETE FROM smart_temp_exclusions WHERE playlist_key = 'loved' AND track_id = ?").run(
    trackId
  );
  return getTrackById(trackId);
}

export function recordTrackPlay(
  trackId: number,
  durationListenedSec: number,
  deferNeverPlayedRemoval = false,
  deferRandomMixRemoval = false
): { track: TrackRecord; wasInRandomMix: boolean } | null {
  const existing = getTrackById(trackId);
  if (!existing) return null;
  const now = new Date().toISOString();
  const safeDuration = Number.isFinite(durationListenedSec)
    ? Math.max(0, durationListenedSec)
    : existing.duration_sec;

  let wasInRandomMix = false;
  db.exec('BEGIN IMMEDIATE');
  try {
    db.prepare(
      'UPDATE tracks SET play_count = play_count + 1, last_played_at = ?, updated_at = ? WHERE id = ?'
    ).run(now, now, trackId);
    db.prepare(
      'INSERT INTO play_events (track_id, played_at, duration_listened_sec) VALUES (?, ?, ?)'
    ).run(trackId, now, safeDuration);
    db.prepare(
      "DELETE FROM smart_temp_exclusions WHERE playlist_key = 'recently_played' AND track_id = ?"
    ).run(trackId);
    syncNeverPlayedSelection(deferNeverPlayedRemoval ? trackId : undefined);

    const inMixRow = db
      .prepare('SELECT 1 AS found FROM random_mix_selection WHERE track_id = ? LIMIT 1')
      .get(trackId) as { found?: number } | undefined;
    wasInRandomMix = Boolean(inMixRow?.found);

    if (wasInRandomMix) {
      if (deferRandomMixRemoval) {
        db.prepare('UPDATE random_mix_selection SET pending_removal = 1 WHERE track_id = ?').run(
          trackId
        );
        syncRandomMixSelection(trackId);
      } else {
        syncRandomMixSelection(undefined, trackId);
      }
    }

    syncForgottenSelection(trackId);
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
  const updated = getTrackById(trackId);
  return updated ? { track: updated, wasInRandomMix } : null;
}

export function clearLibrary(): void {
  db.exec('BEGIN IMMEDIATE');
  try {
    db.prepare('DELETE FROM never_played_selection').run();
    db.prepare('DELETE FROM random_mix_selection').run();
    db.prepare('DELETE FROM forgotten_selection').run();
    db.prepare('DELETE FROM smart_temp_exclusions').run();
    db.prepare('DELETE FROM play_events').run();
    db.prepare('DELETE FROM playlist_tracks').run();
    db.prepare('DELETE FROM tracks').run();
    db.prepare(
      "INSERT INTO app_settings (key, value) VALUES ('indexed_directory_name', '') ON CONFLICT(key) DO UPDATE SET value = ''"
    ).run();
    db.prepare(
      "INSERT INTO app_settings (key, value) VALUES ('last_indexed_at', '') ON CONFLICT(key) DO UPDATE SET value = ''"
    ).run();
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
}

export function getPlaylists(): PlaylistRecord[] {
  const rows = db
    .prepare(`
      SELECT
        p.id,
        p.name,
        p.color_dot,
        p.created_at,
        COUNT(t.id) AS track_count,
        COALESCE(SUM(t.duration_sec), 0) AS total_duration_sec
      FROM playlists p
      LEFT JOIN playlist_tracks pt ON pt.playlist_id = p.id
      LEFT JOIN tracks t ON t.id = pt.track_id AND t.missing = 0
      GROUP BY p.id
      ORDER BY p.position ASC, p.created_at ASC
    `)
    .all() as Array<Record<string, unknown>>;

  return rows.map((r) => ({
    id: Number(r.id),
    name: String(r.name),
    color_dot: String(r.color_dot),
    track_count: Number(r.track_count ?? 0),
    total_duration_sec: Number(r.total_duration_sec ?? 0),
    created_at: String(r.created_at),
  }));
}

export function createPlaylist(name: string, colorDot: string): PlaylistRecord {
  const cleanName = String(name || 'New Playlist').trim().slice(0, 80) || 'New Playlist';
  const cleanDot = /^#[0-9a-fA-F]{6}$/.test(colorDot) ? colorDot : '#6366f1';
  const now = new Date().toISOString();
  const maxRow = db
    .prepare('SELECT COALESCE(MAX(position), -1) AS max_pos FROM playlists')
    .get() as { max_pos: number };
  const nextPos = Number(maxRow?.max_pos ?? -1) + 1;
  const res = db
    .prepare('INSERT INTO playlists (name, color_dot, position, created_at) VALUES (?, ?, ?, ?)')
    .run(cleanName, cleanDot, nextPos, now);
  return {
    id: Number(res.lastInsertRowid),
    name: cleanName,
    color_dot: cleanDot,
    track_count: 0,
    total_duration_sec: 0,
    created_at: now,
  };
}

export function deletePlaylist(id: number): void {
  db.prepare('DELETE FROM playlists WHERE id = ?').run(id);
}

export function reorderPlaylists(playlistIds: number[]): PlaylistRecord[] {
  const seen = new Set<number>();
  const orderedIds: number[] = [];
  for (const rawId of playlistIds) {
    const id = Math.floor(Number(rawId));
    if (Number.isFinite(id) && id > 0 && !seen.has(id)) {
      seen.add(id);
      orderedIds.push(id);
    }
  }

  db.exec('BEGIN IMMEDIATE');
  try {
    const allRows = db
      .prepare('SELECT id FROM playlists ORDER BY position ASC, created_at ASC')
      .all() as Array<{ id: number }>;
    for (const row of allRows) {
      const id = Number(row.id);
      if (!seen.has(id)) {
        seen.add(id);
        orderedIds.push(id);
      }
    }

    const updateStmt = db.prepare('UPDATE playlists SET position = ? WHERE id = ?');
    orderedIds.forEach((id, idx) => {
      updateStmt.run(idx, id);
    });
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }

  return getPlaylists();
}

export function addTrackToPlaylist(playlistId: number, trackId: number): void {
  const maxRow = db
    .prepare('SELECT COALESCE(MAX(position), 0) AS max_pos FROM playlist_tracks WHERE playlist_id = ?')
    .get(playlistId) as { max_pos: number };
  db.prepare(
    'INSERT OR IGNORE INTO playlist_tracks (playlist_id, track_id, position) VALUES (?, ?, ?)'
  ).run(playlistId, trackId, Number(maxRow.max_pos) + 1);
}

export function removeTrackFromPlaylist(playlistId: number, trackId: number): void {
  db.prepare('DELETE FROM playlist_tracks WHERE playlist_id = ? AND track_id = ?').run(
    playlistId,
    trackId
  );
}

export function reorderPlaylistTracks(playlistId: number, trackIds: number[]): void {
  const seen = new Set<number>();
  const orderedIds: number[] = [];
  for (const rawId of trackIds) {
    const id = Math.floor(Number(rawId));
    if (Number.isFinite(id) && id > 0 && !seen.has(id)) {
      seen.add(id);
      orderedIds.push(id);
    }
  }

  db.exec('BEGIN IMMEDIATE');
  try {
    const existingRows = db
      .prepare('SELECT track_id FROM playlist_tracks WHERE playlist_id = ? ORDER BY position ASC, track_id ASC')
      .all(playlistId) as Array<{ track_id: number }>;
    for (const row of existingRows) {
      const tid = Number(row.track_id);
      if (!seen.has(tid)) {
        seen.add(tid);
        orderedIds.push(tid);
      }
    }

    const updateStmt = db.prepare(
      'UPDATE playlist_tracks SET position = ? WHERE playlist_id = ? AND track_id = ?'
    );
    orderedIds.forEach((trackId, idx) => {
      updateStmt.run(idx, playlistId, trackId);
    });
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
}

export function getLibraryStats(period: StatsPeriod = 'total'): LibraryStatsSummary {
  const totals = db
    .prepare(`
      SELECT
        COUNT(*) AS total_tracks,
        COALESCE(SUM(play_count), 0) AS total_plays,
        SUM(CASE WHEN play_count = 0 THEN 1 ELSE 0 END) AS never_played_count,
        SUM(CASE WHEN is_liked = 1 THEN 1 ELSE 0 END) AS loved_count
      FROM tracks
      WHERE missing = 0
    `)
    .get() as Record<string, number | null>;

  const timeRow = db
    .prepare('SELECT COALESCE(SUM(duration_listened_sec), 0) AS total_listening_sec FROM play_events')
    .get() as { total_listening_sec: number };

  let topTracks: TrackRecord[] = [];
  let topAlbums: TopAlbumStat[] = [];
  let topArtists: Array<{ artist: string; play_count: number; track_count: number }> = [];

  if (period === 'total') {
    const topTrackRows = db
      .prepare(
        'SELECT * FROM tracks WHERE missing = 0 AND play_count > 0 ORDER BY play_count DESC, last_played_at DESC LIMIT 10'
      )
      .all() as Array<Record<string, unknown>>;
    topTracks = topTrackRows.map(mapTrackRow);

    const albumCoverStmt = db.prepare(
      'SELECT cover_data_url FROM tracks WHERE missing = 0 AND album = ? AND cover_data_url IS NOT NULL LIMIT 1'
    );

    const topAlbumRows = db
      .prepare(`
        SELECT
          album,
          MIN(artist) AS artist,
          SUM(play_count) AS play_count,
          COUNT(*) AS track_count
        FROM tracks
        WHERE missing = 0 AND play_count > 0
        GROUP BY album
        ORDER BY play_count DESC, track_count DESC
        LIMIT 10
      `)
      .all() as Array<Record<string, unknown>>;
    topAlbums = topAlbumRows.map((r) => {
      const albumName = String(r.album);
      const covRow = albumCoverStmt.get(albumName) as { cover_data_url?: string | null } | undefined;
      return {
        album: albumName,
        artist: String(r.artist),
        play_count: Number(r.play_count),
        track_count: Number(r.track_count),
        cover_data_url: covRow?.cover_data_url ? String(covRow.cover_data_url) : null,
      };
    });

    const topArtistRows = db
      .prepare(`
        SELECT artist, SUM(play_count) AS play_count, COUNT(*) AS track_count
        FROM tracks
        WHERE missing = 0 AND play_count > 0
        GROUP BY artist
        ORDER BY play_count DESC, track_count DESC
        LIMIT 10
      `)
      .all() as Array<{ artist: string; play_count: number; track_count: number }>;
    topArtists = topArtistRows.map((r) => ({
      artist: r.artist,
      play_count: Number(r.play_count),
      track_count: Number(r.track_count),
    }));
  } else {
    const days = period === 'weekly' ? 7 : period === 'monthly' ? 30 : 365;
    const cutoffIso = new Date(Date.now() - days * 86400 * 1000).toISOString();

    const topTrackRows = db
      .prepare(`
        SELECT
          t.*,
          agg.period_plays,
          agg.period_last_played
        FROM (
          SELECT
            pe.track_id,
            COUNT(*) AS period_plays,
            MAX(pe.played_at) AS period_last_played
          FROM play_events pe
          INNER JOIN tracks tr ON tr.id = pe.track_id
          WHERE tr.missing = 0 AND pe.played_at >= ?
          GROUP BY pe.track_id
          ORDER BY period_plays DESC, period_last_played DESC
          LIMIT 10
        ) agg
        INNER JOIN tracks t ON t.id = agg.track_id
        ORDER BY agg.period_plays DESC, agg.period_last_played DESC
      `)
      .all(cutoffIso) as Array<Record<string, unknown>>;
    topTracks = topTrackRows.map((row) => ({
      ...mapTrackRow(row),
      play_count: Number(row.period_plays ?? 0),
      last_played_at: row.period_last_played ? String(row.period_last_played) : null,
    }));

    const albumCoverStmt = db.prepare(
      'SELECT cover_data_url FROM tracks WHERE missing = 0 AND album = ? AND cover_data_url IS NOT NULL LIMIT 1'
    );

    const topAlbumRows = db
      .prepare(`
        SELECT
          t.album,
          MIN(t.artist) AS artist,
          COUNT(pe.id) AS play_count,
          COUNT(DISTINCT t.id) AS track_count
        FROM play_events pe
        INNER JOIN tracks t ON t.id = pe.track_id
        WHERE t.missing = 0 AND pe.played_at >= ?
        GROUP BY t.album
        ORDER BY play_count DESC, track_count DESC
        LIMIT 10
      `)
      .all(cutoffIso) as Array<Record<string, unknown>>;
    topAlbums = topAlbumRows.map((r) => {
      const albumName = String(r.album);
      const covRow = albumCoverStmt.get(albumName) as { cover_data_url?: string | null } | undefined;
      return {
        album: albumName,
        artist: String(r.artist),
        play_count: Number(r.play_count),
        track_count: Number(r.track_count),
        cover_data_url: covRow?.cover_data_url ? String(covRow.cover_data_url) : null,
      };
    });

    const topArtistRows = db
      .prepare(`
        SELECT
          t.artist,
          COUNT(pe.id) AS play_count,
          COUNT(DISTINCT t.id) AS track_count
        FROM play_events pe
        INNER JOIN tracks t ON t.id = pe.track_id
        WHERE t.missing = 0 AND pe.played_at >= ?
        GROUP BY t.artist
        ORDER BY play_count DESC, track_count DESC
        LIMIT 10
      `)
      .all(cutoffIso) as Array<{ artist: string; play_count: number; track_count: number }>;
    topArtists = topArtistRows.map((r) => ({
      artist: r.artist,
      play_count: Number(r.play_count),
      track_count: Number(r.track_count),
    }));
  }

  const recentRows = db
    .prepare(`
      SELECT
        pe.id,
        pe.track_id,
        t.title,
        t.artist,
        t.album,
        t.format,
        t.cover_data_url,
        pe.played_at,
        pe.duration_listened_sec
      FROM play_events pe
      INNER JOIN tracks t ON t.id = pe.track_id
      ORDER BY pe.played_at DESC
      LIMIT 25
    `)
    .all() as Array<Record<string, unknown>>;

  const recent_events: PlayEventRecord[] = recentRows.map((r) => ({
    id: Number(r.id),
    track_id: Number(r.track_id),
    title: String(r.title),
    artist: String(r.artist),
    album: String(r.album),
    format: normalizeFormat(String(r.format)),
    cover_data_url: r.cover_data_url ? String(r.cover_data_url) : null,
    played_at: String(r.played_at),
    duration_listened_sec: Number(r.duration_listened_sec),
  }));

  return {
    period,
    total_tracks: Number(totals.total_tracks ?? 0),
    total_plays: Number(totals.total_plays ?? 0),
    total_listening_sec: Number(timeRow.total_listening_sec ?? 0),
    never_played_count: Number(totals.never_played_count ?? 0),
    loved_count: Number(totals.loved_count ?? 0),
    top_tracks: topTracks,
    top_albums: topAlbums,
    top_artists: topArtists,
    recent_events,
  };
}

export function getScrobbleProvidersInternal(): ScrobbleProviderInternal[] {
  const rows = db
    .prepare('SELECT * FROM scrobble_providers ORDER BY id ASC')
    .all() as Array<Record<string, unknown>>;
  return rows.map((r) => ({
    id: String(r.id) as ScrobbleProviderId,
    display_name: String(r.display_name),
    enabled: Boolean(r.enabled),
    username: String(r.username ?? ''),
    api_key: String(r.api_key ?? ''),
    api_secret: String(r.api_secret ?? ''),
    session_key: String(r.session_key ?? ''),
    user_token: String(r.user_token ?? ''),
    custom_endpoint: String(r.custom_endpoint ?? ''),
    last_sync_at: r.last_sync_at ? String(r.last_sync_at) : null,
  }));
}

export function getScrobbleProvidersView(): ScrobbleProviderView[] {
  const hasEnvLastFm = Boolean(
    process.env.LASTFM_API_KEY?.trim() && process.env.LASTFM_API_SECRET?.trim()
  );
  return getScrobbleProvidersInternal().map((p) => {
    const hasBuiltIn = p.id === 'librefm' || (p.id === 'lastfm' && hasEnvLastFm);
    const hasSavedPair = Boolean(p.api_key && p.api_secret);
    return {
      id: p.id,
      display_name: p.display_name,
      enabled: p.enabled,
      username: p.username,
      api_key: p.api_key,
      has_api_secret: Boolean(p.api_secret),
      api_secret_masked: maskSecret(p.api_secret),
      has_app_credentials: hasBuiltIn || hasSavedPair,
      has_built_in_credentials: hasBuiltIn,
      has_session_key: Boolean(p.session_key),
      session_key_masked: maskSecret(p.session_key),
      has_user_token: Boolean(p.user_token),
      user_token_masked: maskSecret(p.user_token),
      last_sync_at: p.last_sync_at,
    };
  });
}

export function updateScrobbleProvider(
  id: ScrobbleProviderId,
  patch: {
    enabled?: boolean;
    username?: string;
    api_key?: string;
    api_secret?: string;
    session_key?: string;
    user_token?: string;
    clear_session?: boolean;
    clear_token?: boolean;
  }
): ScrobbleProviderView | null {
  const existing = getScrobbleProvidersInternal().find((p) => p.id === id);
  if (!existing) return null;

  const nextEnabled = typeof patch.enabled === 'boolean' ? (patch.enabled ? 1 : 0) : existing.enabled ? 1 : 0;
  const nextUsername = typeof patch.username === 'string' ? patch.username.trim().slice(0, 120) : existing.username;
  const nextApiKey = typeof patch.api_key === 'string' ? patch.api_key.trim().slice(0, 200) : existing.api_key;
  const nextApiSecret =
    typeof patch.api_secret === 'string' && patch.api_secret.trim() !== ''
      ? patch.api_secret.trim().slice(0, 200)
      : existing.api_secret;
  const nextSessionKey = patch.clear_session
    ? ''
    : typeof patch.session_key === 'string' && patch.session_key.trim() !== ''
      ? patch.session_key.trim().slice(0, 200)
      : existing.session_key;
  const nextUserToken = patch.clear_token
    ? ''
    : typeof patch.user_token === 'string' && patch.user_token.trim() !== ''
      ? patch.user_token.trim().slice(0, 200)
      : existing.user_token;

  db.prepare(`
    UPDATE scrobble_providers
    SET enabled = ?, username = ?, api_key = ?, api_secret = ?, session_key = ?, user_token = ?
    WHERE id = ?
  `).run(nextEnabled, nextUsername, nextApiKey, nextApiSecret, nextSessionKey, nextUserToken, id);

  return getScrobbleProvidersView().find((p) => p.id === id) ?? null;
}

export function markProviderSynced(id: ScrobbleProviderId): void {
  db.prepare('UPDATE scrobble_providers SET last_sync_at = ? WHERE id = ?').run(
    new Date().toISOString(),
    id
  );
}

export function enqueueScrobble(input: {
  provider: ScrobbleProviderId;
  track_id: number | null;
  artist: string;
  title: string;
  album: string;
  duration_sec: number;
  listened_at: number;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
}): number {
  const res = db
    .prepare(`
      INSERT INTO scrobble_queue (
        provider, track_id, artist, title, album, duration_sec, listened_at,
        mbid_recording, mbid_release, mbid_artist, status, attempts, created_at
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 'pending', 0, ?)
    `)
    .run(
      input.provider,
      input.track_id,
      input.artist,
      input.title,
      input.album,
      Math.round(input.duration_sec),
      Math.round(input.listened_at),
      input.mbid_recording ?? '',
      input.mbid_release ?? '',
      input.mbid_artist ?? '',
      new Date().toISOString()
    );
  return Number(res.lastInsertRowid);
}

export function updateScrobbleStatus(
  id: number,
  status: 'pending' | 'sent' | 'failed',
  errorMessage: string | null
): void {
  db.prepare(`
    UPDATE scrobble_queue
    SET status = ?, error_message = ?, attempts = attempts + 1, sent_at = CASE WHEN ? = 'sent' THEN ? ELSE sent_at END
    WHERE id = ?
  `).run(status, errorMessage, status, new Date().toISOString(), id);
}

export function getScrobbleQueue(limit = 50): ScrobbleQueueRecord[] {
  const rows = db
    .prepare('SELECT * FROM scrobble_queue ORDER BY id DESC LIMIT ?')
    .all(Math.min(200, Math.max(1, limit))) as Array<Record<string, unknown>>;

  return rows.map((r) => ({
    id: Number(r.id),
    provider: String(r.provider) as ScrobbleProviderId,
    track_id: r.track_id === null ? null : Number(r.track_id),
    artist: String(r.artist),
    title: String(r.title),
    album: String(r.album ?? ''),
    duration_sec: Number(r.duration_sec ?? 0),
    listened_at: Number(r.listened_at),
    mbid_recording: r.mbid_recording ? String(r.mbid_recording) : null,
    mbid_release: r.mbid_release ? String(r.mbid_release) : null,
    mbid_artist: r.mbid_artist ? String(r.mbid_artist) : null,
    status: String(r.status) as 'pending' | 'sent' | 'failed',
    error_message: r.error_message ? String(r.error_message) : null,
    attempts: Number(r.attempts ?? 0),
    created_at: String(r.created_at),
    sent_at: r.sent_at ? String(r.sent_at) : null,
  }));
}

export function getRetryableScrobbles(): ScrobbleQueueRecord[] {
  const rows = db
    .prepare("SELECT * FROM scrobble_queue WHERE status IN ('pending', 'failed') ORDER BY id ASC LIMIT 50")
    .all() as Array<Record<string, unknown>>;

  return rows.map((r) => ({
    id: Number(r.id),
    provider: String(r.provider) as ScrobbleProviderId,
    track_id: r.track_id === null ? null : Number(r.track_id),
    artist: String(r.artist),
    title: String(r.title),
    album: String(r.album ?? ''),
    duration_sec: Number(r.duration_sec ?? 0),
    listened_at: Number(r.listened_at),
    mbid_recording: r.mbid_recording ? String(r.mbid_recording) : null,
    mbid_release: r.mbid_release ? String(r.mbid_release) : null,
    mbid_artist: r.mbid_artist ? String(r.mbid_artist) : null,
    status: String(r.status) as 'pending' | 'sent' | 'failed',
    error_message: r.error_message ? String(r.error_message) : null,
    attempts: Number(r.attempts ?? 0),
    created_at: String(r.created_at),
    sent_at: r.sent_at ? String(r.sent_at) : null,
  }));
}

function normalizeClemPath(raw: unknown, dirPath?: string | null): string {
  let text = '';
  if (raw instanceof Uint8Array) {
    text = Buffer.from(raw).toString('utf8');
  } else if (raw !== null && raw !== undefined) {
    text = String(raw);
  }
  text = text.trim();
  if (!text) return '';

  if (text.toLowerCase().startsWith('file://')) {
    text = text.slice(7);
    if (text.startsWith('localhost/')) {
      text = text.slice('localhost'.length);
    }
    if (/^\/[A-Za-z]:\//.test(text)) {
      text = text.slice(1);
    }
    try {
      text = decodeURIComponent(text);
    } catch {
      // Keep raw string if percent-encoding is malformed
    }
  } else if (dirPath && !text.startsWith('/') && !/^[A-Za-z]:[\\/]/.test(text)) {
    const cleanDir = dirPath.replace(/\\/g, '/').replace(/\/+$/, '');
    text = `${cleanDir}/${text}`;
  }

  return text.replace(/\\/g, '/').replace(/\/+/g, '/').toLowerCase();
}

function normalizeMetaText(raw: unknown): string {
  if (raw === null || raw === undefined) return '';
  return String(raw).trim().replace(/\s+/g, ' ').toLowerCase();
}

export function importClementineDatabase(clementineDbPath: string): ClementineImportResult {
  const clemDb = new DatabaseSync(clementineDbPath, { readOnly: true });
  try {
    const songsTable = clemDb
      .prepare("SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'songs' LIMIT 1")
      .get() as { name?: string } | undefined;
    if (!songsTable?.name) {
      throw new Error("Selected SQLite file does not contain a Clementine 'songs' table.");
    }

    const colRows = clemDb.prepare('PRAGMA table_info(songs)').all() as Array<{ name?: string }>;
    const cols = new Set(colRows.map((c) => String(c.name ?? '').toLowerCase()));
    if (!cols.has('playcount')) {
      throw new Error("Selected database is missing the 'playcount' column in 'songs'.");
    }

    const hasDirectoriesTable = Boolean(
      (
        clemDb
          .prepare("SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'directories' LIMIT 1")
          .get() as { name?: string } | undefined
      )?.name
    );

    let dirCol: string | null = null;
    let dirKeyCol: string | null = null;
    let dirPathCol: string | null = null;
    if (hasDirectoriesTable) {
      if (cols.has('directory_id')) dirCol = 'directory_id';
      else if (cols.has('directory')) dirCol = 'directory';

      if (dirCol) {
        const dirColRows = clemDb
          .prepare('PRAGMA table_info(directories)')
          .all() as Array<{ name?: string }>;
        const dirCols = new Set(dirColRows.map((c) => String(c.name ?? '').toLowerCase()));

        dirPathCol = dirCols.has('path') ? 'path' : dirCols.has('url') ? 'url' : null;
        if (dirPathCol) {
          if (dirCols.has('id')) dirKeyCol = 'id';
          else if (dirCols.has('directory_id')) dirKeyCol = 'directory_id';
          else {
            try {
              clemDb.prepare('SELECT rowid FROM directories LIMIT 0').all();
              dirKeyCol = 'rowid';
            } catch {
              dirKeyCol = null;
            }
          }
        }
      }
    }

    const pathExpr = cols.has('filename')
      ? 's.filename AS clem_path'
      : cols.has('url')
        ? 's.url AS clem_path'
        : "'' AS clem_path";
    const titleExpr = cols.has('title') ? 's.title AS title' : "'' AS title";
    const artistExpr = cols.has('artist') ? 's.artist AS artist' : "'' AS artist";
    const albumExpr = cols.has('album') ? 's.album AS album' : "'' AS album";
    const sizeExpr = cols.has('filesize') ? 'COALESCE(s.filesize, 0) AS filesize' : '0 AS filesize';
    const lastPlayedExpr = cols.has('lastplayed')
      ? 'COALESCE(s.lastplayed, -1) AS lastplayed'
      : '-1 AS lastplayed';
    const useDirJoin = Boolean(dirCol && dirKeyCol && dirPathCol);
    const dirExpr = useDirJoin ? `d.${dirPathCol} AS dir_path` : 'NULL AS dir_path';
    const dirJoin = useDirJoin ? `LEFT JOIN directories d ON d.${dirKeyCol} = s.${dirCol}` : '';

    const clemRows = clemDb
      .prepare(
        `
        SELECT
          ${pathExpr},
          ${dirExpr},
          ${titleExpr},
          ${artistExpr},
          ${albumExpr},
          ${sizeExpr},
          COALESCE(s.playcount, 0) AS playcount,
          ${lastPlayedExpr}
        FROM songs s
        ${dirJoin}
        WHERE COALESCE(s.playcount, 0) > 0 OR COALESCE(s.lastplayed, 0) > 0
      `
      )
      .all() as Array<Record<string, unknown>>;

    interface LocalTrackRow {
      id: number;
      relNorm: string;
      fileNameNorm: string;
      fileSize: number;
      titleNorm: string;
      artistNorm: string;
      albumNorm: string;
      playCount: number;
      lastPlayedAt: string | null;
      lastPlayedMs: number;
    }

    const localRowsRaw = db
      .prepare(
        'SELECT id, relative_path, file_name, file_size, title, artist, album, play_count, last_played_at FROM tracks'
      )
      .all() as Array<Record<string, unknown>>;

    const localById = new Map<number, LocalTrackRow>();
    const byRelPath = new Map<string, LocalTrackRow>();
    const byFileName = new Map<string, LocalTrackRow[]>();
    const byFileNameSize = new Map<string, LocalTrackRow[]>();
    const byArtistAlbumTitle = new Map<string, LocalTrackRow[]>();
    const byArtistTitle = new Map<string, LocalTrackRow[]>();

    const pushToBucket = (map: Map<string, LocalTrackRow[]>, key: string, item: LocalTrackRow) => {
      if (!key) return;
      const list = map.get(key);
      if (list) list.push(item);
      else map.set(key, [item]);
    };

    for (const r of localRowsRaw) {
      const id = Number(r.id);
      const relNorm = String(r.relative_path ?? '')
        .replace(/\\/g, '/')
        .replace(/\/+/g, '/')
        .toLowerCase();
      const fileNameNorm = String(r.file_name ?? '').trim().toLowerCase();
      const fileSize = Number(r.file_size ?? 0);
      const titleNorm = normalizeMetaText(r.title);
      const artistNorm = normalizeMetaText(r.artist);
      const albumNorm = normalizeMetaText(r.album);
      const lastPlayedAt = r.last_played_at ? String(r.last_played_at) : null;
      const parsedMs = lastPlayedAt ? Date.parse(lastPlayedAt) : 0;
      const row: LocalTrackRow = {
        id,
        relNorm,
        fileNameNorm,
        fileSize,
        titleNorm,
        artistNorm,
        albumNorm,
        playCount: Number(r.play_count ?? 0),
        lastPlayedAt,
        lastPlayedMs: Number.isFinite(parsedMs) ? parsedMs : 0,
      };
      localById.set(id, row);
      if (relNorm) byRelPath.set(relNorm, row);
      pushToBucket(byFileName, fileNameNorm, row);
      if (fileNameNorm && fileSize > 0) {
        pushToBucket(byFileNameSize, `${fileNameNorm}|${fileSize}`, row);
      }
      if (artistNorm && titleNorm) {
        pushToBucket(byArtistAlbumTitle, `${artistNorm}|${albumNorm}|${titleNorm}`, row);
        pushToBucket(byArtistTitle, `${artistNorm}|${titleNorm}`, row);
      }
    }

    const mergedTargets = new Map<number, { playCount: number; lastPlayedMs: number }>();

    const maxValidUnix = Math.floor(Date.now() / 1000) + 86400;
    for (const cr of clemRows) {
      const clemLastUnix = Number(cr.lastplayed ?? -1);
      const clemLastMs =
        Number.isFinite(clemLastUnix) && clemLastUnix > 0 && clemLastUnix <= maxValidUnix
          ? Math.round(clemLastUnix * 1000)
          : 0;
      const rawPlayCount = Number(cr.playcount ?? 0);
      const clemPlayCount =
        Number.isFinite(rawPlayCount) && rawPlayCount > 0 && rawPlayCount <= 100_000
          ? Math.floor(rawPlayCount)
          : clemLastMs > 0
            ? 1
            : 0;

      if (clemPlayCount === 0 && clemLastMs === 0) continue;

      const dirPath = cr.dir_path ? String(cr.dir_path) : null;
      const clemPathNorm = normalizeClemPath(cr.clem_path, dirPath);
      const clemFileName = clemPathNorm ? path.posix.basename(clemPathNorm) : '';
      const clemSize = Number(cr.filesize ?? 0);
      const clemArtist = normalizeMetaText(cr.artist);
      const clemAlbum = normalizeMetaText(cr.album);
      const clemTitle = normalizeMetaText(cr.title);

      let matched: LocalTrackRow | undefined;

      // 1. Exact or relative-path suffix match against filename candidates
      if (clemPathNorm) {
        matched = byRelPath.get(clemPathNorm);
        if (!matched && clemFileName) {
          const candidates = byFileName.get(clemFileName) ?? [];
          matched = candidates.find(
            (t) =>
              t.relNorm === clemPathNorm ||
              (t.relNorm.length > 0 && clemPathNorm.endsWith(`/${t.relNorm}`))
          );
        }
      }

      // 2. Unique filename + file size match
      if (!matched && clemFileName && clemSize > 0) {
        const sizeCandidates = byFileNameSize.get(`${clemFileName}|${clemSize}`) ?? [];
        if (sizeCandidates.length === 1) {
          matched = sizeCandidates[0];
        }
      }

      // 3. Unique Artist + Album + Title match
      if (!matched && clemArtist && clemTitle) {
        const metaCandidates =
          byArtistAlbumTitle.get(`${clemArtist}|${clemAlbum}|${clemTitle}`) ?? [];
        if (metaCandidates.length === 1) {
          matched = metaCandidates[0];
        }
      }

      // 4. Unique Artist + Title match
      if (!matched && clemArtist && clemTitle) {
        const atCandidates = byArtistTitle.get(`${clemArtist}|${clemTitle}`) ?? [];
        if (atCandidates.length === 1) {
          matched = atCandidates[0];
        }
      }

      // 5. Unique filename when metadata/artist or title also agrees
      if (!matched && clemFileName) {
        const fnCandidates = byFileName.get(clemFileName) ?? [];
        if (
          fnCandidates.length === 1 &&
          ((clemTitle && fnCandidates[0].titleNorm === clemTitle) ||
            (clemArtist && fnCandidates[0].artistNorm === clemArtist))
        ) {
          matched = fnCandidates[0];
        }
      }

      if (!matched) continue;

      const prev = mergedTargets.get(matched.id);
      if (prev) {
        prev.playCount = Math.max(prev.playCount, clemPlayCount);
        prev.lastPlayedMs = Math.max(prev.lastPlayedMs, clemLastMs);
      } else {
        mergedTargets.set(matched.id, {
          playCount: clemPlayCount,
          lastPlayedMs: clemLastMs,
        });
      }
    }

    let updatedTracks = 0;
    let unchangedTracks = 0;
    const nowIso = new Date().toISOString();

    db.exec('BEGIN IMMEDIATE');
    try {
      const updateStmt = db.prepare(
        'UPDATE tracks SET play_count = ?, last_played_at = ?, updated_at = ? WHERE id = ?'
      );
      for (const [trackId, target] of mergedTargets.entries()) {
        const current = localById.get(trackId);
        if (!current) continue;

        const safeCurrentPlayCount =
          current.playCount >= 0 && current.playCount <= 100_000 ? current.playCount : 0;
        const nextPlayCount = Math.max(safeCurrentPlayCount, target.playCount);
        const nextLastIso =
          target.lastPlayedMs > current.lastPlayedMs
            ? new Date(target.lastPlayedMs).toISOString()
            : current.lastPlayedAt;

        if (nextPlayCount !== current.playCount || nextLastIso !== current.lastPlayedAt) {
          updateStmt.run(nextPlayCount, nextLastIso, nowIso, trackId);
          updatedTracks++;
        } else {
          unchangedTracks++;
        }
      }
      if (updatedTracks > 0) {
        db.prepare('DELETE FROM forgotten_selection').run();
      }
      syncNeverPlayedSelection();
      syncRandomMixSelection();
      syncForgottenSelection();
      db.exec('COMMIT');
    } catch (err) {
      db.exec('ROLLBACK');
      throw err;
    }

    return {
      clementineTracksWithPlays: clemRows.length,
      matchedTracks: mergedTargets.size,
      updatedTracks,
      unchangedTracks,
    };
  } finally {
    clemDb.close();
  }
}

