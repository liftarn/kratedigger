import fs from 'node:fs';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import type {
  AppSettings,
  AudioFormat,
  LibraryStatsSummary,
  PlayEventRecord,
  PlaylistRecord,
  ScrobbleProviderId,
  ScrobbleProviderView,
  ScrobbleQueueRecord,
  SmartPlaylistCounts,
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

const DATA_DIR = path.resolve(process.cwd(), 'data');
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

  CREATE INDEX IF NOT EXISTS idx_tracks_play_count ON tracks(play_count);
  CREATE INDEX IF NOT EXISTS idx_tracks_last_played ON tracks(last_played_at);
  CREATE INDEX IF NOT EXISTS idx_tracks_liked ON tracks(is_liked);
  CREATE INDEX IF NOT EXISTS idx_tracks_format ON tracks(format);

  CREATE TABLE IF NOT EXISTS playlists (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    color_dot TEXT NOT NULL DEFAULT '#6366f1',
    created_at TEXT NOT NULL
  );

  CREATE TABLE IF NOT EXISTS playlist_tracks (
    playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
    track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
    position INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (playlist_id, track_id)
  );

  CREATE TABLE IF NOT EXISTS play_events (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
    played_at TEXT NOT NULL,
    duration_listened_sec REAL NOT NULL DEFAULT 0
  );

  CREATE INDEX IF NOT EXISTS idx_play_events_played_at ON play_events(played_at);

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
      bitrate, cover_data_url, is_liked, play_count, last_played_at,
      indexed_at, updated_at, missing
    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, 0, NULL, ?, ?, 0)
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
            now,
            existing.id
          );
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

export function getTracks(params: {
  view?: string;
  playlistId?: number;
  format?: string;
  q?: string;
  sort?: string;
  dir?: string;
}): TrackRecord[] {
  const conditions: string[] = ['t.missing = 0'];
  const values: Array<string | number> = [];
  let joinClause = '';
  let defaultOrder = 't.artist ASC, t.album ASC, COALESCE(t.track_number, 9999) ASC, t.title ASC';

  if (params.playlistId && Number.isFinite(params.playlistId)) {
    joinClause = 'INNER JOIN playlist_tracks pt ON pt.track_id = t.id';
    conditions.push('pt.playlist_id = ?');
    values.push(params.playlistId);
    defaultOrder = 'pt.position ASC, t.id ASC';
  } else {
    switch (params.view) {
      case 'never_played':
        conditions.push('t.play_count = 0');
        defaultOrder = 't.artist ASC, t.album ASC, t.title ASC';
        break;
      case 'forgotten':
        conditions.push('t.play_count > 0 AND t.last_played_at IS NOT NULL');
        defaultOrder = 't.last_played_at ASC, t.play_count ASC';
        break;
      case 'recently_played':
        conditions.push('t.last_played_at IS NOT NULL');
        defaultOrder = 't.last_played_at DESC';
        break;
      case 'loved':
        conditions.push('t.is_liked = 1');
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

  const limitClause = params.view === 'recently_played' && !params.sort ? 'LIMIT 100' : '';
  const sql = `
    SELECT t.*
    FROM tracks t
    ${joinClause}
    WHERE ${conditions.join(' AND ')}
    ORDER BY ${orderClause}
    ${limitClause}
  `;

  const rows = db.prepare(sql).all(...values) as Array<Record<string, unknown>>;
  return rows.map(mapTrackRow);
}

export function getTrackById(id: number): TrackRecord | null {
  const row = db.prepare('SELECT * FROM tracks WHERE id = ?').get(id) as
    | Record<string, unknown>
    | undefined;
  return row ? mapTrackRow(row) : null;
}

export function getSmartCounts(): SmartPlaylistCounts {
  const row = db
    .prepare(`
      SELECT
        COUNT(*) AS library,
        SUM(CASE WHEN play_count = 0 THEN 1 ELSE 0 END) AS never_played,
        SUM(CASE WHEN play_count > 0 AND last_played_at IS NOT NULL THEN 1 ELSE 0 END) AS forgotten,
        SUM(CASE WHEN last_played_at IS NOT NULL THEN 1 ELSE 0 END) AS recently_played,
        SUM(CASE WHEN is_liked = 1 THEN 1 ELSE 0 END) AS loved
      FROM tracks
      WHERE missing = 0
    `)
    .get() as Record<string, number | null>;

  return {
    library: Number(row.library ?? 0),
    never_played: Number(row.never_played ?? 0),
    forgotten: Number(row.forgotten ?? 0),
    recently_played: Math.min(100, Number(row.recently_played ?? 0)),
    loved: Number(row.loved ?? 0),
  };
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
  return getTrackById(trackId);
}

export function recordTrackPlay(trackId: number, durationListenedSec: number): TrackRecord | null {
  const existing = getTrackById(trackId);
  if (!existing) return null;
  const now = new Date().toISOString();
  const safeDuration = Number.isFinite(durationListenedSec)
    ? Math.max(0, durationListenedSec)
    : existing.duration_sec;

  db.exec('BEGIN IMMEDIATE');
  try {
    db.prepare(
      'UPDATE tracks SET play_count = play_count + 1, last_played_at = ?, updated_at = ? WHERE id = ?'
    ).run(now, now, trackId);
    db.prepare(
      'INSERT INTO play_events (track_id, played_at, duration_listened_sec) VALUES (?, ?, ?)'
    ).run(trackId, now, safeDuration);
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
  return getTrackById(trackId);
}

export function clearLibrary(): void {
  db.exec('BEGIN IMMEDIATE');
  try {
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
      ORDER BY p.created_at ASC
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
  const res = db
    .prepare('INSERT INTO playlists (name, color_dot, created_at) VALUES (?, ?, ?)')
    .run(cleanName, cleanDot, now);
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

    const topAlbumRows = db
      .prepare(`
        SELECT
          album,
          MIN(artist) AS artist,
          SUM(play_count) AS play_count,
          COUNT(*) AS track_count,
          MAX(cover_data_url) AS cover_data_url
        FROM tracks
        WHERE missing = 0
        GROUP BY album
        HAVING SUM(play_count) > 0
        ORDER BY play_count DESC, track_count DESC
        LIMIT 10
      `)
      .all() as Array<Record<string, unknown>>;
    topAlbums = topAlbumRows.map((r) => ({
      album: String(r.album),
      artist: String(r.artist),
      play_count: Number(r.play_count),
      track_count: Number(r.track_count),
      cover_data_url: r.cover_data_url ? String(r.cover_data_url) : null,
    }));

    const topArtistRows = db
      .prepare(`
        SELECT artist, SUM(play_count) AS play_count, COUNT(*) AS track_count
        FROM tracks
        WHERE missing = 0
        GROUP BY artist
        HAVING SUM(play_count) > 0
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
          COUNT(pe.id) AS period_plays,
          MAX(pe.played_at) AS period_last_played
        FROM play_events pe
        INNER JOIN tracks t ON t.id = pe.track_id
        WHERE t.missing = 0 AND pe.played_at >= ?
        GROUP BY t.id
        ORDER BY period_plays DESC, period_last_played DESC
        LIMIT 10
      `)
      .all(cutoffIso) as Array<Record<string, unknown>>;
    topTracks = topTrackRows.map((row) => ({
      ...mapTrackRow(row),
      play_count: Number(row.period_plays ?? 0),
      last_played_at: row.period_last_played ? String(row.period_last_played) : null,
    }));

    const topAlbumRows = db
      .prepare(`
        SELECT
          t.album,
          MIN(t.artist) AS artist,
          COUNT(pe.id) AS play_count,
          COUNT(DISTINCT t.id) AS track_count,
          MAX(t.cover_data_url) AS cover_data_url
        FROM play_events pe
        INNER JOIN tracks t ON t.id = pe.track_id
        WHERE t.missing = 0 AND pe.played_at >= ?
        GROUP BY t.album
        ORDER BY play_count DESC, track_count DESC
        LIMIT 10
      `)
      .all(cutoffIso) as Array<Record<string, unknown>>;
    topAlbums = topAlbumRows.map((r) => ({
      album: String(r.album),
      artist: String(r.artist),
      play_count: Number(r.play_count),
      track_count: Number(r.track_count),
      cover_data_url: r.cover_data_url ? String(r.cover_data_url) : null,
    }));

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
  return getScrobbleProvidersInternal().map((p) => ({
    id: p.id,
    display_name: p.display_name,
    enabled: p.enabled,
    username: p.username,
    api_key: p.api_key,
    has_api_secret: Boolean(p.api_secret),
    api_secret_masked: maskSecret(p.api_secret),
    has_session_key: Boolean(p.session_key),
    session_key_masked: maskSecret(p.session_key),
    has_user_token: Boolean(p.user_token),
    user_token_masked: maskSecret(p.user_token),
    last_sync_at: p.last_sync_at,
  }));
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
  const nextSessionKey =
    typeof patch.session_key === 'string' && patch.session_key.trim() !== ''
      ? patch.session_key.trim().slice(0, 200)
      : existing.session_key;
  const nextUserToken =
    typeof patch.user_token === 'string' && patch.user_token.trim() !== ''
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
}): number {
  const res = db
    .prepare(`
      INSERT INTO scrobble_queue (
        provider, track_id, artist, title, album, duration_sec, listened_at, status, attempts, created_at
      ) VALUES (?, ?, ?, ?, ?, ?, ?, 'pending', 0, ?)
    `)
    .run(
      input.provider,
      input.track_id,
      input.artist,
      input.title,
      input.album,
      Math.round(input.duration_sec),
      Math.round(input.listened_at),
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
    status: String(r.status) as 'pending' | 'sent' | 'failed',
    error_message: r.error_message ? String(r.error_message) : null,
    attempts: Number(r.attempts ?? 0),
    created_at: String(r.created_at),
    sent_at: r.sent_at ? String(r.sent_at) : null,
  }));
}
