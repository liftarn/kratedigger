import express from 'express';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { createServer as createViteServer } from 'vite';
import type {
  ScrobbleProviderId,
  SmartPlaylistKey,
  StatsPeriod,
  TrackUpsertInput,
} from './src/types/music.ts';
import {
  addTrackToPlaylist,
  clearLibrary,
  createPlaylist,
  deletePlaylist,
  finalizeNeverPlayedSelection,
  finalizeRandomMixSelection,
  getLibraryStats,
  getPlaylists,
  getScrobbleProvidersView,
  getScrobbleQueue,
  getSettings,
  getSmartCounts,
  getTrackById,
  getTrackFingerprints,
  getTracks,
  importClementineDatabase,
  removeTrackFromPlaylist,
  removeTrackFromSmartPlaylist,
  reorderPlaylistTracks,
  reorderPlaylists,
  recordTrackPlay,
  syncLibraryTracks,
  toggleTrackLike,
  updateScrobbleProvider,
  updateSettings,
} from './server/db.ts';
import {
  authenticateAudioScrobblerMobile,
  pollAudioScrobblerBrowserAuth,
  retryQueuedScrobbles,
  scrobbleToEnabledProviders,
  sendLoveFeedback,
  sendNowPlayingToEnabledProviders,
  startAudioScrobblerBrowserAuth,
  testScrobbleProviderConnection,
} from './server/scrobbler.ts';

const PORT = Number(process.env.PORT || 3000);
const isProduction = process.env.NODE_ENV === 'production';

async function startServer() {
  const app = express();
  const httpServer = http.createServer(app);
  app.use(express.json({ limit: '15mb' }));

  app.get('/api/health', (_req, res) => {
    res.json({ ok: true });
  });

  // Settings
  app.get('/api/settings', (_req, res) => {
    res.json(getSettings());
  });

  app.patch('/api/settings', (req, res) => {
    const body = (req.body ?? {}) as Record<string, unknown>;
    const updated = updateSettings({
      theme_mode:
        body.theme_mode === 'light' || body.theme_mode === 'dark' || body.theme_mode === 'system'
          ? body.theme_mode
          : undefined,
      indexed_directory_name:
        typeof body.indexed_directory_name === 'string' ? body.indexed_directory_name : undefined,
      scan_on_startup:
        typeof body.scan_on_startup === 'boolean' ? body.scan_on_startup : undefined,
    });
    res.json(updated);
  });

  // Library fingerprints & incremental sync
  app.get('/api/library/fingerprints', (_req, res) => {
    res.json({ fingerprints: getTrackFingerprints() });
  });

  app.post('/api/library/sync', (req, res) => {
    const body = (req.body ?? {}) as {
      directoryName?: unknown;
      upserts?: unknown;
      presentPaths?: unknown;
      fullScan?: unknown;
    };

    const directoryName =
      typeof body.directoryName === 'string' ? body.directoryName : '';
    const upserts = Array.isArray(body.upserts)
      ? (body.upserts as TrackUpsertInput[])
      : [];
    const presentPaths = Array.isArray(body.presentPaths)
      ? body.presentPaths.filter((p): p is string => typeof p === 'string')
      : [];
    const fullScan = Boolean(body.fullScan);

    const summary = syncLibraryTracks({
      directoryName,
      upserts,
      presentPaths,
      fullScan,
    });
    res.json({
      summary,
      counts: getSmartCounts(),
      settings: getSettings(),
    });
  });

  app.post(
    '/api/library/import-clementine',
    express.raw({ type: 'application/octet-stream', limit: '64mb' }),
    (req, res) => {
      const buf = Buffer.isBuffer(req.body) ? req.body : Buffer.alloc(0);
      if (buf.length < 100 || buf.subarray(0, 16).toString('utf8') !== 'SQLite format 3\0') {
        res.status(400).json({ error: 'Please select a valid Clementine SQLite database file.' });
        return;
      }

      const tempPath = path.join(os.tmpdir(), `kratedigger-clem-${crypto.randomUUID()}.db`);
      try {
        fs.writeFileSync(tempPath, buf);
        const result = importClementineDatabase(tempPath);
        res.json({
          result,
          counts: getSmartCounts(),
        });
      } catch (err) {
        res.status(400).json({
          error: err instanceof Error ? err.message : 'Failed to import Clementine database.',
        });
      } finally {
        try {
          if (fs.existsSync(tempPath)) fs.unlinkSync(tempPath);
        } catch {
          // Ignore temp file cleanup errors
        }
      }
    }
  );

  app.delete('/api/library', (_req, res) => {
    clearLibrary();
    res.json({
      ok: true,
      counts: getSmartCounts(),
      settings: getSettings(),
    });
  });

  // Tracks & Smart Playlists
  app.get('/api/tracks', (req, res) => {
    const view = typeof req.query.view === 'string' ? req.query.view : 'library';
    const playlistId =
      typeof req.query.playlistId === 'string' && req.query.playlistId !== ''
        ? Number(req.query.playlistId)
        : undefined;
    const format = typeof req.query.format === 'string' ? req.query.format : undefined;
    const q = typeof req.query.q === 'string' ? req.query.q : undefined;
    const sort = typeof req.query.sort === 'string' ? req.query.sort : undefined;
    const dir = typeof req.query.dir === 'string' ? req.query.dir : undefined;
    const limit =
      typeof req.query.limit === 'string' && req.query.limit !== ''
        ? Number(req.query.limit)
        : undefined;
    const preserveNeverPlayedId =
      typeof req.query.preserveNeverPlayedId === 'string' &&
      req.query.preserveNeverPlayedId !== ''
        ? Number(req.query.preserveNeverPlayedId)
        : undefined;
    const preserveRandomMixId =
      typeof req.query.preserveRandomMixId === 'string' &&
      req.query.preserveRandomMixId !== ''
        ? Number(req.query.preserveRandomMixId)
        : undefined;

    const result = getTracks({
      view,
      playlistId,
      format,
      q,
      sort,
      dir,
      limit,
      preserveNeverPlayedId,
      preserveRandomMixId,
    });
    const counts = getSmartCounts(preserveNeverPlayedId);
    res.json({
      tracks: result.tracks,
      totalCount: result.totalCount,
      totalDurationSec: result.totalDurationSec,
      formats: result.formats,
      counts,
    });
  });

  app.post('/api/smart/never-played/sync', (_req, res) => {
    const counts = finalizeNeverPlayedSelection();
    res.json({ ok: true, counts });
  });

  app.post('/api/smart/random-mix/sync', (req, res) => {
    const body = (req.body ?? {}) as { excludeTrackId?: unknown };
    const excludeTrackId =
      typeof body.excludeTrackId === 'number' && Number.isFinite(body.excludeTrackId)
        ? body.excludeTrackId
        : undefined;
    const counts = finalizeRandomMixSelection(excludeTrackId);
    res.json({ ok: true, counts });
  });

  app.delete('/api/smart/:view/tracks/:trackId', (req, res) => {
    const view = req.params.view as SmartPlaylistKey;
    const validViews: SmartPlaylistKey[] = [
      'never_played',
      'newest_tracks',
      'random_mix',
      'forgotten',
      'recently_played',
      'loved',
    ];
    if (!validViews.includes(view)) {
      res.status(400).json({ error: 'Invalid smart playlist key' });
      return;
    }
    const trackId = Number(req.params.trackId);
    if (!Number.isFinite(trackId)) {
      res.status(400).json({ error: 'Invalid track ID' });
      return;
    }
    const counts = removeTrackFromSmartPlaylist(view, trackId);
    res.json({ ok: true, counts });
  });

  app.post('/api/tracks/:id/like', async (req, res) => {
    const id = Number(req.params.id);
    if (!Number.isFinite(id)) {
      res.status(400).json({ error: 'Invalid track ID' });
      return;
    }
    const updated = toggleTrackLike(id);
    if (!updated) {
      res.status(404).json({ error: 'Track not found' });
      return;
    }
    sendLoveFeedback(
      {
        artist: updated.artist,
        title: updated.title,
        album: updated.album,
        mbid_recording: updated.mbid_recording,
      },
      updated.is_liked
    ).catch(() => {});
    res.json({ track: updated, counts: getSmartCounts() });
  });

  app.post('/api/tracks/:id/record-play', async (req, res) => {
    const id = Number(req.params.id);
    if (!Number.isFinite(id)) {
      res.status(400).json({ error: 'Invalid track ID' });
      return;
    }
    const body = (req.body ?? {}) as {
      durationListenedSec?: unknown;
      scrobble?: unknown;
      deferNeverPlayedRemoval?: unknown;
      deferRandomMixRemoval?: unknown;
    };
    const durationListenedSec =
      typeof body.durationListenedSec === 'number' ? body.durationListenedSec : 0;
    const deferNeverPlayedRemoval = Boolean(body.deferNeverPlayedRemoval);
    const deferRandomMixRemoval = Boolean(body.deferRandomMixRemoval);

    const recordResult = recordTrackPlay(
      id,
      durationListenedSec,
      deferNeverPlayedRemoval,
      deferRandomMixRemoval
    );
    if (!recordResult) {
      res.status(404).json({ error: 'Track not found' });
      return;
    }
    const { track: updated, wasInRandomMix } = recordResult;

    let scrobbleResults: Array<{
      provider: ScrobbleProviderId;
      ok: boolean;
      error?: string;
    }> = [];
    if (body.scrobble !== false) {
      scrobbleResults = await scrobbleToEnabledProviders({
        track_id: updated.id,
        artist: updated.artist,
        title: updated.title,
        album: updated.album,
        duration_sec: updated.duration_sec,
        mbid_recording: updated.mbid_recording,
        mbid_release: updated.mbid_release,
        mbid_artist: updated.mbid_artist,
      });
    }

    res.json({
      track: updated,
      wasInRandomMix,
      counts: getSmartCounts(deferNeverPlayedRemoval ? id : undefined),
      scrobbleResults,
    });
  });

  // Playlists
  app.get('/api/playlists', (_req, res) => {
    res.json({ playlists: getPlaylists() });
  });

  app.post('/api/playlists', (req, res) => {
    const body = (req.body ?? {}) as { name?: unknown; color_dot?: unknown };
    const name = typeof body.name === 'string' ? body.name : 'New Playlist';
    const colorDot = typeof body.color_dot === 'string' ? body.color_dot : '#6366f1';
    const created = createPlaylist(name, colorDot);
    res.status(201).json({ playlist: created });
  });

  app.put('/api/playlists/reorder', (req, res) => {
    const body = (req.body ?? {}) as { playlistIds?: unknown };
    if (!Array.isArray(body.playlistIds)) {
      res.status(400).json({ error: 'playlistIds array is required' });
      return;
    }
    const playlistIds = body.playlistIds
      .map((id) => Number(id))
      .filter((id) => Number.isFinite(id) && id > 0);
    const playlists = reorderPlaylists(playlistIds);
    res.json({ ok: true, playlists });
  });

  app.delete('/api/playlists/:id', (req, res) => {
    const id = Number(req.params.id);
    if (!Number.isFinite(id)) {
      res.status(400).json({ error: 'Invalid playlist ID' });
      return;
    }
    deletePlaylist(id);
    res.json({ ok: true });
  });

  app.put('/api/playlists/:id/tracks/reorder', (req, res) => {
    const playlistId = Number(req.params.id);
    const body = (req.body ?? {}) as { trackIds?: unknown };
    if (!Number.isFinite(playlistId) || !Array.isArray(body.trackIds)) {
      res.status(400).json({ error: 'Invalid playlist ID or trackIds array' });
      return;
    }
    const trackIds = body.trackIds
      .map((id) => Number(id))
      .filter((id) => Number.isFinite(id) && id > 0);
    reorderPlaylistTracks(playlistId, trackIds);
    res.json({ ok: true });
  });

  app.post('/api/playlists/:id/tracks', (req, res) => {
    const playlistId = Number(req.params.id);
    const body = (req.body ?? {}) as { trackId?: unknown };
    const trackId = Number(body.trackId);
    if (!Number.isFinite(playlistId) || !Number.isFinite(trackId)) {
      res.status(400).json({ error: 'Invalid playlist or track ID' });
      return;
    }
    addTrackToPlaylist(playlistId, trackId);
    res.json({ ok: true, playlists: getPlaylists() });
  });

  app.delete('/api/playlists/:id/tracks/:trackId', (req, res) => {
    const playlistId = Number(req.params.id);
    const trackId = Number(req.params.trackId);
    if (!Number.isFinite(playlistId) || !Number.isFinite(trackId)) {
      res.status(400).json({ error: 'Invalid playlist or track ID' });
      return;
    }
    removeTrackFromPlaylist(playlistId, trackId);
    res.json({ ok: true, playlists: getPlaylists() });
  });

  // Statistics
  app.get('/api/stats', (req, res) => {
    const raw = typeof req.query.period === 'string' ? req.query.period : 'total';
    const period: StatsPeriod =
      raw === 'weekly' || raw === 'monthly' || raw === 'yearly' || raw === 'total'
        ? raw
        : 'total';
    res.json(getLibraryStats(period));
  });

  // Scrobbling
  app.get('/api/scrobble/providers', (_req, res) => {
    res.json({ providers: getScrobbleProvidersView() });
  });

  app.put('/api/scrobble/providers/:id', (req, res) => {
    const id = req.params.id as ScrobbleProviderId;
    if (id !== 'lastfm' && id !== 'librefm' && id !== 'listenbrainz') {
      res.status(400).json({ error: 'Unknown scrobble provider' });
      return;
    }
    const body = (req.body ?? {}) as {
      enabled?: unknown;
      username?: unknown;
      api_key?: unknown;
      api_secret?: unknown;
      session_key?: unknown;
      user_token?: unknown;
      clear_session?: unknown;
      clear_token?: unknown;
    };
    const updated = updateScrobbleProvider(id, {
      enabled: typeof body.enabled === 'boolean' ? body.enabled : undefined,
      username: typeof body.username === 'string' ? body.username : undefined,
      api_key: typeof body.api_key === 'string' ? body.api_key : undefined,
      api_secret: typeof body.api_secret === 'string' ? body.api_secret : undefined,
      session_key: typeof body.session_key === 'string' ? body.session_key : undefined,
      user_token: typeof body.user_token === 'string' ? body.user_token : undefined,
      clear_session: body.clear_session === true,
      clear_token: body.clear_token === true,
    });
    res.json({ provider: updated });
  });

  app.post('/api/scrobble/providers/:id/auth-start', async (req, res) => {
    const id = req.params.id;
    if (id !== 'lastfm' && id !== 'librefm') {
      res.status(400).json({ error: 'Browser auth applies to Last.fm and Libre.fm only' });
      return;
    }
    const body = (req.body ?? {}) as {
      api_key?: unknown;
      api_secret?: unknown;
    };
    const result = await startAudioScrobblerBrowserAuth(
      id,
      typeof body.api_key === 'string' ? body.api_key : undefined,
      typeof body.api_secret === 'string' ? body.api_secret : undefined
    );
    res.status(result.ok ? 200 : 400).json({
      ...result,
      providers: getScrobbleProvidersView(),
    });
  });

  app.post('/api/scrobble/providers/:id/auth-poll', async (req, res) => {
    const id = req.params.id;
    if (id !== 'lastfm' && id !== 'librefm') {
      res.status(400).json({ error: 'Browser auth applies to Last.fm and Libre.fm only' });
      return;
    }
    const body = (req.body ?? {}) as { token?: unknown };
    const result = await pollAudioScrobblerBrowserAuth(
      id,
      typeof body.token === 'string' ? body.token : ''
    );
    res.json({
      ...result,
      providers: result.status === 'connected' ? getScrobbleProvidersView() : undefined,
    });
  });

  app.post('/api/scrobble/providers/:id/auth-mobile', async (req, res) => {
    const id = req.params.id;
    if (id !== 'lastfm' && id !== 'librefm') {
      res.status(400).json({ error: 'Mobile session auth applies to Last.fm and Libre.fm only' });
      return;
    }
    const body = (req.body ?? {}) as {
      username?: unknown;
      password?: unknown;
      api_key?: unknown;
      api_secret?: unknown;
    };
    const result = await authenticateAudioScrobblerMobile(
      id,
      typeof body.username === 'string' ? body.username : '',
      typeof body.password === 'string' ? body.password : '',
      typeof body.api_key === 'string' ? body.api_key : undefined,
      typeof body.api_secret === 'string' ? body.api_secret : undefined
    );
    res.status(result.ok ? 200 : 400).json({
      ...result,
      providers: getScrobbleProvidersView(),
    });
  });

  app.post('/api/scrobble/providers/:id/test', async (req, res) => {
    const id = req.params.id as ScrobbleProviderId;
    if (id !== 'lastfm' && id !== 'librefm' && id !== 'listenbrainz') {
      res.status(400).json({ error: 'Unknown scrobble provider' });
      return;
    }
    const result = await testScrobbleProviderConnection(id);
    res.status(result.ok ? 200 : 400).json({
      ...result,
      providers: getScrobbleProvidersView(),
    });
  });

  app.post('/api/scrobble/now-playing', async (req, res) => {
    const body = (req.body ?? {}) as { trackId?: unknown };
    const trackId = Number(body.trackId);
    const track = Number.isFinite(trackId) ? getTrackById(trackId) : null;
    if (!track) {
      res.status(404).json({ error: 'Track not found' });
      return;
    }
    const results = await sendNowPlayingToEnabledProviders({
      artist: track.artist,
      title: track.title,
      album: track.album,
      duration_sec: track.duration_sec,
      mbid_recording: track.mbid_recording,
      mbid_release: track.mbid_release,
      mbid_artist: track.mbid_artist,
    });
    res.json({ results });
  });

  app.get('/api/scrobble/queue', (req, res) => {
    const limit = typeof req.query.limit === 'string' ? Number(req.query.limit) : 50;
    res.json({ queue: getScrobbleQueue(Number.isFinite(limit) ? limit : 50) });
  });

  app.post('/api/scrobble/retry', async (_req, res) => {
    const summary = await retryQueuedScrobbles();
    res.json({ summary, queue: getScrobbleQueue(50) });
  });

  if (!isProduction) {
    const vite = await createViteServer({
      server: {
        middlewareMode: true,
        port: PORT,
        ws: { server: httpServer },
        allowedHosts: true,
      },
      appType: 'spa',
    });
    app.use(vite.middlewares);
  } else {
    const distPath = path.resolve(process.cwd(), 'dist');
    if (fs.existsSync(distPath)) {
      app.use(express.static(distPath));
      app.get('*', (_req, res) => {
        res.sendFile(path.join(distPath, 'index.html'));
      });
    }
  }

  httpServer.listen(PORT, '0.0.0.0', () => {
    console.log(`Kratedigger server listening on http://0.0.0.0:${PORT}`);
  });
}

startServer().catch((err) => {
  console.error('Failed to start Kratedigger server:', err);
  process.exit(1);
});
