import crypto from 'node:crypto';
import type { ScrobbleProviderId } from '../src/types/music.ts';
import {
  enqueueScrobble,
  getRetryableScrobbles,
  getScrobbleProvidersInternal,
  markProviderSynced,
  updateScrobbleProvider,
  updateScrobbleStatus,
  type ScrobbleProviderInternal,
} from './db.ts';

const LASTFM_ENDPOINT = 'https://ws.audioscrobbler.com/2.0/';
const LIBREFM_ENDPOINT = 'https://libre.fm/2.0/';
const LASTFM_AUTH_PAGE = 'https://www.last.fm/api/auth/';
const LIBREFM_AUTH_PAGE = 'https://libre.fm/api/auth/';
const LISTENBRAINZ_SUBMIT_URL = 'https://api.listenbrainz.org/1/submit-listens';
const LISTENBRAINZ_VALIDATE_URL = 'https://api.listenbrainz.org/1/validate-token';
const LISTENBRAINZ_FEEDBACK_URL = 'https://api.listenbrainz.org/1/feedback/recording-feedback';
const LISTENBRAINZ_LOOKUP_URL = 'https://api.listenbrainz.org/1/metadata/lookup/';

function resolveAudioScrobblerAppCredentials(
  providerId: 'lastfm' | 'librefm',
  provider: ScrobbleProviderInternal,
  apiKeyInput?: string,
  apiSecretInput?: string
): { apiKey: string; apiSecret: string } {
  let apiKey = (apiKeyInput ?? '').trim() || provider.api_key.trim();
  let apiSecret = (apiSecretInput ?? '').trim() || provider.api_secret.trim();

  if (providerId === 'librefm') {
    const envKey = process.env.LIBREFM_API_KEY?.trim() || '';
    const envSec = process.env.LIBREFM_API_SECRET?.trim() || '';
    let changed = false;
    if (!apiKey) {
      apiKey = envKey || crypto.randomBytes(16).toString('hex');
      changed = true;
    }
    if (!apiSecret) {
      apiSecret = envSec || crypto.randomBytes(16).toString('hex');
      changed = true;
    }
    if (changed || (apiKeyInput && apiKeyInput.trim()) || (apiSecretInput && apiSecretInput.trim())) {
      updateScrobbleProvider('librefm', {
        api_key: apiKey,
        api_secret: apiSecret,
      });
    }
    return { apiKey, apiSecret };
  }

  if (!apiKey) apiKey = process.env.LASTFM_API_KEY?.trim() || '';
  if (!apiSecret) apiSecret = process.env.LASTFM_API_SECRET?.trim() || '';

  if ((apiKeyInput && apiKeyInput.trim()) || (apiSecretInput && apiSecretInput.trim())) {
    updateScrobbleProvider('lastfm', {
      api_key: apiKey,
      api_secret: apiSecret,
    });
  }
  return { apiKey, apiSecret };
}

function signAudioScrobblerParams(
  params: Record<string, string>,
  apiSecret: string
): string {
  const keys = Object.keys(params)
    .filter((k) => k !== 'format' && k !== 'callback')
    .sort();
  let signatureBase = '';
  for (const k of keys) {
    signatureBase += `${k}${params[k]}`;
  }
  signatureBase += apiSecret;
  return crypto.createHash('md5').update(signatureBase, 'utf8').digest('hex');
}

function getAudioScrobblerEndpoint(id: ScrobbleProviderId): string {
  return id === 'librefm' ? LIBREFM_ENDPOINT : LASTFM_ENDPOINT;
}

async function postAudioScrobblerForm(
  providerId: 'lastfm' | 'librefm',
  params: Record<string, string>,
  apiSecret: string
): Promise<{ ok: boolean; data?: Record<string, unknown>; error?: string }> {
  const signedParams: Record<string, string> = {
    ...params,
    api_sig: signAudioScrobblerParams(params, apiSecret),
    format: 'json',
  };

  const body = new URLSearchParams(signedParams);
  const endpoint = getAudioScrobblerEndpoint(providerId);

  try {
    const res = await fetch(endpoint, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded; charset=utf-8',
        'User-Agent': 'Kratedigger/1.0',
      },
      body: body.toString(),
      signal: AbortSignal.timeout(10000),
    });
    const text = await res.text();
    let json: Record<string, unknown> = {};
    try {
      json = JSON.parse(text) as Record<string, unknown>;
    } catch {
      return { ok: false, error: `HTTP ${res.status}: ${text.slice(0, 160)}` };
    }
    if (!res.ok || json.error) {
      return {
        ok: false,
        data: json,
        error: String(json.message || `Scrobbler error ${json.error || res.status}`),
      };
    }
    return { ok: true, data: json };
  } catch (err) {
    return {
      ok: false,
      error: err instanceof Error ? err.message : 'Network error reaching scrobbler',
    };
  }
}

export async function startAudioScrobblerBrowserAuth(
  providerId: 'lastfm' | 'librefm',
  apiKeyInput?: string,
  apiSecretInput?: string
): Promise<{ ok: boolean; token?: string; authUrl?: string; error?: string }> {
  const provider = getScrobbleProvidersInternal().find((p) => p.id === providerId);
  if (!provider) return { ok: false, error: 'Provider not found' };

  const { apiKey, apiSecret } = resolveAudioScrobblerAppCredentials(
    providerId,
    provider,
    apiKeyInput,
    apiSecretInput
  );

  if (!apiKey || !apiSecret) {
    return {
      ok: false,
      error: `Enter your ${provider.display_name} API Key and Shared Secret first.`,
    };
  }

  const res = await postAudioScrobblerForm(
    providerId,
    {
      method: 'auth.getToken',
      api_key: apiKey,
    },
    apiSecret
  );

  const token = typeof res.data?.token === 'string' ? res.data.token : '';
  if (!res.ok || !token) {
    return { ok: false, error: res.error || 'Unable to start browser authorization.' };
  }

  const authBase = providerId === 'librefm' ? LIBREFM_AUTH_PAGE : LASTFM_AUTH_PAGE;
  const authUrl = `${authBase}?api_key=${encodeURIComponent(apiKey)}&token=${encodeURIComponent(token)}`;
  return { ok: true, token, authUrl };
}

export async function pollAudioScrobblerBrowserAuth(
  providerId: 'lastfm' | 'librefm',
  token: string
): Promise<{
  status: 'pending' | 'connected' | 'failed';
  username?: string;
  message: string;
}> {
  const cleanToken = token.trim();
  if (!cleanToken) {
    return { status: 'failed', message: 'Missing authorization token.' };
  }

  const provider = getScrobbleProvidersInternal().find((p) => p.id === providerId);
  if (!provider) return { status: 'failed', message: 'Provider not found' };

  const { apiKey, apiSecret } = resolveAudioScrobblerAppCredentials(providerId, provider);
  if (!apiKey || !apiSecret) {
    return { status: 'failed', message: 'API Key and Shared Secret are missing.' };
  }

  const res = await postAudioScrobblerForm(
    providerId,
    {
      method: 'auth.getSession',
      api_key: apiKey,
      token: cleanToken,
    },
    apiSecret
  );

  if (res.ok && res.data?.session) {
    const session = res.data.session as { key?: string; name?: string };
    if (session.key) {
      const username = session.name || provider.username;
      updateScrobbleProvider(providerId, {
        enabled: true,
        username,
        api_key: apiKey,
        api_secret: apiSecret,
        session_key: session.key,
      });
      markProviderSynced(providerId);
      return {
        status: 'connected',
        username,
        message: `Connected to ${provider.display_name}${username ? ` as ${username}` : ''}.`,
      };
    }
  }

  const errCode = typeof res.data?.error === 'number' ? res.data.error : 0;
  const errMsg = (res.error || '').toLowerCase();
  if (
    errCode === 14 ||
    errMsg.includes('not been authorized') ||
    errMsg.includes('unauthorized token')
  ) {
    return { status: 'pending', message: 'Waiting for browser approval...' };
  }

  return {
    status: 'failed',
    message: res.error || 'Authorization did not succeed.',
  };
}

export async function authenticateAudioScrobblerMobile(
  providerId: 'lastfm' | 'librefm',
  username: string,
  password: string,
  apiKeyInput?: string,
  apiSecretInput?: string
): Promise<{ ok: boolean; username?: string; error?: string }> {
  const provider = getScrobbleProvidersInternal().find((p) => p.id === providerId);
  if (!provider) return { ok: false, error: 'Provider not found' };

  const { apiKey, apiSecret } = resolveAudioScrobblerAppCredentials(
    providerId,
    provider,
    apiKeyInput,
    apiSecretInput
  );

  if (!apiKey || !apiSecret) {
    return { ok: false, error: 'API Key and API Secret are required before signing in.' };
  }
  if (!username.trim() || !password) {
    return { ok: false, error: 'Username and password are required.' };
  }

  const res = await postAudioScrobblerForm(
    providerId,
    {
      method: 'auth.getMobileSession',
      username: username.trim(),
      password,
      api_key: apiKey,
    },
    apiSecret
  );

  if (!res.ok || !res.data?.session) {
    return { ok: false, error: res.error || 'Authentication failed' };
  }

  const session = res.data.session as { key?: string; name?: string };
  if (!session.key) {
    return { ok: false, error: 'No session key returned by scrobbler API.' };
  }

  updateScrobbleProvider(providerId, {
    enabled: true,
    username: session.name || username.trim(),
    api_key: apiKey,
    api_secret: apiSecret,
    session_key: session.key,
  });
  markProviderSynced(providerId);

  return { ok: true, username: session.name || username.trim() };
}

export async function testScrobbleProviderConnection(
  providerId: ScrobbleProviderId
): Promise<{ ok: boolean; message: string }> {
  const provider = getScrobbleProvidersInternal().find((p) => p.id === providerId);
  if (!provider) return { ok: false, message: 'Provider not found' };

  if (providerId === 'listenbrainz') {
    if (!provider.user_token) {
      return { ok: false, message: 'Enter and save your ListenBrainz user token first.' };
    }
    try {
      const res = await fetch(LISTENBRAINZ_VALIDATE_URL, {
        headers: {
          Authorization: `Token ${provider.user_token}`,
          'User-Agent': 'Kratedigger/1.0',
        },
        signal: AbortSignal.timeout(10000),
      });
      const json = (await res.json()) as {
        valid?: boolean;
        user_name?: string;
        message?: string;
      };
      if (res.ok && json.valid) {
        if (json.user_name) {
          updateScrobbleProvider('listenbrainz', { username: json.user_name });
        }
        markProviderSynced('listenbrainz');
        return {
          ok: true,
          message: `Token verified for ListenBrainz user "${json.user_name || provider.username || 'authenticated'}".`,
        };
      }
      return { ok: false, message: json.message || 'ListenBrainz token validation failed.' };
    } catch (err) {
      return {
        ok: false,
        message: err instanceof Error ? err.message : 'Unable to reach ListenBrainz.',
      };
    }
  }

  const { apiKey } = resolveAudioScrobblerAppCredentials(
    providerId as 'lastfm' | 'librefm',
    provider
  );

  if (!apiKey || !provider.session_key) {
    return {
      ok: false,
      message: `Not connected — click Connect with ${provider.display_name} first.`,
    };
  }

  const endpoint = getAudioScrobblerEndpoint(providerId);
  const url = new URL(endpoint);
  url.searchParams.set('method', 'user.getInfo');
  url.searchParams.set('api_key', apiKey);
  if (provider.username) {
    url.searchParams.set('user', provider.username);
  }
  url.searchParams.set('format', 'json');

  try {
    const res = await fetch(url.toString(), {
      headers: { 'User-Agent': 'Kratedigger/1.0' },
      signal: AbortSignal.timeout(10000),
    });
    const json = (await res.json()) as {
      user?: { name?: string; playcount?: string };
      error?: number;
      message?: string;
    };
    if (!res.ok || json.error) {
      return {
        ok: false,
        message: json.message || `${provider.display_name} returned error ${json.error || res.status}`,
      };
    }
    markProviderSynced(providerId);
    return {
      ok: true,
      message: `Connected to ${provider.display_name}${json.user?.name ? ` as ${json.user.name}` : ''}.`,
    };
  } catch (err) {
    return {
      ok: false,
      message: err instanceof Error ? err.message : `Unable to reach ${provider.display_name}.`,
    };
  }
}

const UUID_EXACT_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function cleanSingleMbid(value?: string | null): string | undefined {
  if (!value) return undefined;
  const trimmed = value.trim().toLowerCase();
  return UUID_EXACT_RE.test(trimmed) ? trimmed : undefined;
}

function cleanArtistMbids(value?: string | null): string[] | undefined {
  if (!value) return undefined;
  const list = value
    .split(/[,;/\s]+/)
    .map((s) => s.trim().toLowerCase())
    .filter((s) => UUID_EXACT_RE.test(s));
  return list.length > 0 ? Array.from(new Set(list)) : undefined;
}

export async function sendNowPlayingToEnabledProviders(track: {
  artist: string;
  title: string;
  album: string;
  duration_sec: number;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
}): Promise<Array<{ provider: ScrobbleProviderId; ok: boolean; error?: string }>> {
  const providers = getScrobbleProvidersInternal().filter((p) => p.enabled);
  const results: Array<{ provider: ScrobbleProviderId; ok: boolean; error?: string }> = [];
  const recMbid = cleanSingleMbid(track.mbid_recording);
  const relMbid = cleanSingleMbid(track.mbid_release);
  const artMbids = cleanArtistMbids(track.mbid_artist);

  for (const p of providers) {
    if (p.id === 'listenbrainz') {
      if (!p.user_token) continue;
      try {
        const res = await fetch(LISTENBRAINZ_SUBMIT_URL, {
          method: 'POST',
          headers: {
            Authorization: `Token ${p.user_token}`,
            'Content-Type': 'application/json',
            'User-Agent': 'Kratedigger/1.0',
          },
          body: JSON.stringify({
            listen_type: 'playing_now',
            payload: [
              {
                track_metadata: {
                  artist_name: track.artist,
                  track_name: track.title,
                  release_name: track.album || undefined,
                  additional_info: {
                    duration_ms: Math.round(track.duration_sec * 1000),
                    recording_mbid: recMbid,
                    release_mbid: relMbid,
                    artist_mbids: artMbids,
                    media_player: 'Kratedigger',
                    submission_client: 'Kratedigger',
                  },
                },
              },
            ],
          }),
          signal: AbortSignal.timeout(8000),
        });
        if (!res.ok) {
          const txt = await res.text();
          results.push({ provider: p.id, ok: false, error: txt.slice(0, 140) });
        } else {
          results.push({ provider: p.id, ok: true });
        }
      } catch (err) {
        results.push({
          provider: p.id,
          ok: false,
          error: err instanceof Error ? err.message : 'Network error',
        });
      }
      continue;
    }

    const { apiKey, apiSecret } = resolveAudioScrobblerAppCredentials(
      p.id as 'lastfm' | 'librefm',
      p
    );
    if (!apiKey || !apiSecret || !p.session_key) continue;
    const params: Record<string, string> = {
      method: 'track.updateNowPlaying',
      artist: track.artist,
      track: track.title,
      api_key: apiKey,
      sk: p.session_key,
    };
    if (track.album) params.album = track.album;
    if (track.duration_sec > 0) params.duration = String(Math.round(track.duration_sec));
    if (recMbid) params.mbid = recMbid;

    const res = await postAudioScrobblerForm(p.id, params, apiSecret);
    results.push({ provider: p.id, ok: res.ok, error: res.error });
  }

  return results;
}

async function dispatchSingleScrobble(
  p: ScrobbleProviderInternal,
  item: {
    artist: string;
    title: string;
    album: string;
    duration_sec: number;
    listened_at: number;
    mbid_recording?: string | null;
    mbid_release?: string | null;
    mbid_artist?: string | null;
  }
): Promise<{ ok: boolean; error?: string }> {
  const recMbid = cleanSingleMbid(item.mbid_recording);
  const relMbid = cleanSingleMbid(item.mbid_release);
  const artMbids = cleanArtistMbids(item.mbid_artist);

  if (p.id === 'listenbrainz') {
    if (!p.user_token) {
      return { ok: false, error: 'Missing ListenBrainz user token' };
    }
    try {
      const res = await fetch(LISTENBRAINZ_SUBMIT_URL, {
        method: 'POST',
        headers: {
          Authorization: `Token ${p.user_token}`,
          'Content-Type': 'application/json',
          'User-Agent': 'Kratedigger/1.0',
        },
        body: JSON.stringify({
          listen_type: 'single',
          payload: [
            {
              listened_at: item.listened_at,
              track_metadata: {
                artist_name: item.artist,
                track_name: item.title,
                release_name: item.album || undefined,
                additional_info: {
                  duration_ms:
                    item.duration_sec > 0 ? Math.round(item.duration_sec * 1000) : undefined,
                  recording_mbid: recMbid,
                  release_mbid: relMbid,
                  artist_mbids: artMbids,
                  media_player: 'Kratedigger',
                  submission_client: 'Kratedigger',
                },
              },
            },
          ],
        }),
        signal: AbortSignal.timeout(10000),
      });
      if (!res.ok) {
        const txt = await res.text();
        return { ok: false, error: `HTTP ${res.status}: ${txt.slice(0, 140)}` };
      }
      markProviderSynced(p.id);
      return { ok: true };
    } catch (err) {
      return { ok: false, error: err instanceof Error ? err.message : 'Network error' };
    }
  }

  const { apiKey, apiSecret } = resolveAudioScrobblerAppCredentials(
    p.id as 'lastfm' | 'librefm',
    p
  );

  if (!apiKey || !apiSecret || !p.session_key) {
    return { ok: false, error: `Missing credentials or session key for ${p.display_name}` };
  }

  const params: Record<string, string> = {
    method: 'track.scrobble',
    artist: item.artist,
    track: item.title,
    timestamp: String(item.listened_at),
    api_key: apiKey,
    sk: p.session_key,
  };
  if (item.album) params.album = item.album;
  if (item.duration_sec > 0) params.duration = String(Math.round(item.duration_sec));
  if (recMbid) params.mbid = recMbid;

  const res = await postAudioScrobblerForm(p.id, params, apiSecret);
  if (res.ok) {
    markProviderSynced(p.id);
  }
  return { ok: res.ok, error: res.error };
}

export async function scrobbleToEnabledProviders(track: {
  track_id: number | null;
  artist: string;
  title: string;
  album: string;
  duration_sec: number;
  listened_at?: number;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
}): Promise<Array<{ provider: ScrobbleProviderId; ok: boolean; error?: string }>> {
  const providers = getScrobbleProvidersInternal().filter((p) => p.enabled);
  const listenedAt = track.listened_at ?? Math.floor(Date.now() / 1000);
  const results: Array<{ provider: ScrobbleProviderId; ok: boolean; error?: string }> = [];

  for (const p of providers) {
    const queueId = enqueueScrobble({
      provider: p.id,
      track_id: track.track_id,
      artist: track.artist,
      title: track.title,
      album: track.album,
      duration_sec: track.duration_sec,
      listened_at: listenedAt,
      mbid_recording: track.mbid_recording,
      mbid_release: track.mbid_release,
      mbid_artist: track.mbid_artist,
    });

    const outcome = await dispatchSingleScrobble(p, {
      artist: track.artist,
      title: track.title,
      album: track.album,
      duration_sec: track.duration_sec,
      listened_at: listenedAt,
      mbid_recording: track.mbid_recording,
      mbid_release: track.mbid_release,
      mbid_artist: track.mbid_artist,
    });

    updateScrobbleStatus(queueId, outcome.ok ? 'sent' : 'failed', outcome.error ?? null);
    results.push({ provider: p.id, ok: outcome.ok, error: outcome.error });
  }

  return results;
}

export async function retryQueuedScrobbles(): Promise<{
  attempted: number;
  sent: number;
  failed: number;
}> {
  const pending = getRetryableScrobbles();
  const providers = getScrobbleProvidersInternal();
  let attempted = 0;
  let sent = 0;
  let failed = 0;

  for (const item of pending) {
    const provider = providers.find((p) => p.id === item.provider);
    if (!provider || !provider.enabled) continue;
    attempted++;
    const outcome = await dispatchSingleScrobble(provider, {
      artist: item.artist,
      title: item.title,
      album: item.album,
      duration_sec: item.duration_sec,
      listened_at: item.listened_at,
      mbid_recording: item.mbid_recording,
      mbid_release: item.mbid_release,
      mbid_artist: item.mbid_artist,
    });
    updateScrobbleStatus(item.id, outcome.ok ? 'sent' : 'failed', outcome.error ?? null);
    if (outcome.ok) sent++;
    else failed++;
  }

  return { attempted, sent, failed };
}

async function resolveListenBrainzRecordingMbid(
  userToken: string,
  artist: string,
  title: string,
  album?: string | null
): Promise<string | undefined> {
  if (!artist.trim() || !title.trim()) return undefined;
  const qs = new URLSearchParams({
    artist_name: artist.trim(),
    recording_name: title.trim(),
  });
  const cleanAlbum = album?.trim();
  if (cleanAlbum && cleanAlbum.toLowerCase() !== 'unknown album') {
    qs.set('release_name', cleanAlbum);
  }
  try {
    const res = await fetch(`${LISTENBRAINZ_LOOKUP_URL}?${qs.toString()}`, {
      method: 'GET',
      headers: {
        Authorization: `Token ${userToken}`,
        'User-Agent': 'Kratedigger/1.0',
      },
      signal: AbortSignal.timeout(8000),
    });
    if (!res.ok) return undefined;
    const json = (await res.json()) as { recording_mbid?: string | null };
    return cleanSingleMbid(json.recording_mbid);
  } catch {
    return undefined;
  }
}

export async function sendLoveFeedback(
  track: {
    artist: string;
    title: string;
    album?: string | null;
    mbid_recording?: string | null;
  },
  loved: boolean
): Promise<void> {
  const providers = getScrobbleProvidersInternal().filter((p) => p.enabled);
  const storedMbid = cleanSingleMbid(track.mbid_recording);

  for (const p of providers) {
    if (p.id === 'listenbrainz') {
      if (!p.user_token) continue;
      const recordingMbid =
        storedMbid ??
        (await resolveListenBrainzRecordingMbid(
          p.user_token,
          track.artist,
          track.title,
          track.album
        ));
      if (!recordingMbid) continue;
      try {
        await fetch(LISTENBRAINZ_FEEDBACK_URL, {
          method: 'POST',
          headers: {
            Authorization: `Token ${p.user_token}`,
            'Content-Type': 'application/json',
            'User-Agent': 'Kratedigger/1.0',
          },
          body: JSON.stringify({
            recording_mbid: recordingMbid,
            score: loved ? 1 : 0,
          }),
          signal: AbortSignal.timeout(8000),
        });
      } catch {
        // Non-fatal
      }
      continue;
    }

    if (p.id === 'lastfm' || p.id === 'librefm') {
      const { apiKey, apiSecret } = resolveAudioScrobblerAppCredentials(p.id, p);
      if (!apiKey || !apiSecret || !p.session_key) continue;
      await postAudioScrobblerForm(
        p.id,
        {
          method: loved ? 'track.love' : 'track.unlove',
          artist: track.artist,
          track: track.title,
          api_key: apiKey,
          sk: p.session_key,
        },
        apiSecret
      );
    }
  }
}
