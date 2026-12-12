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
const LISTENBRAINZ_SUBMIT_URL = 'https://api.listenbrainz.org/1/submit-listens';
const LISTENBRAINZ_VALIDATE_URL = 'https://api.listenbrainz.org/1/validate-token';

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

export async function authenticateAudioScrobblerMobile(
  providerId: 'lastfm' | 'librefm',
  username: string,
  password: string,
  apiKeyInput?: string,
  apiSecretInput?: string
): Promise<{ ok: boolean; username?: string; error?: string }> {
  const provider = getScrobbleProvidersInternal().find((p) => p.id === providerId);
  if (!provider) return { ok: false, error: 'Provider not found' };

  const apiKey = (apiKeyInput || provider.api_key).trim();
  const apiSecret = (apiSecretInput || provider.api_secret).trim();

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

  if (!provider.api_key || !provider.session_key) {
    return {
      ok: false,
      message: `Configure API Key, API Secret, and Session Key (or sign in) for ${provider.display_name} first.`,
    };
  }

  const endpoint = getAudioScrobblerEndpoint(providerId);
  const url = new URL(endpoint);
  url.searchParams.set('method', 'user.getInfo');
  url.searchParams.set('api_key', provider.api_key);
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

export async function sendNowPlayingToEnabledProviders(track: {
  artist: string;
  title: string;
  album: string;
  duration_sec: number;
}): Promise<Array<{ provider: ScrobbleProviderId; ok: boolean; error?: string }>> {
  const providers = getScrobbleProvidersInternal().filter((p) => p.enabled);
  const results: Array<{ provider: ScrobbleProviderId; ok: boolean; error?: string }> = [];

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

    if (!p.api_key || !p.api_secret || !p.session_key) continue;
    const params: Record<string, string> = {
      method: 'track.updateNowPlaying',
      artist: track.artist,
      track: track.title,
      api_key: p.api_key,
      sk: p.session_key,
    };
    if (track.album) params.album = track.album;
    if (track.duration_sec > 0) params.duration = String(Math.round(track.duration_sec));

    const res = await postAudioScrobblerForm(p.id, params, p.api_secret);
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
  }
): Promise<{ ok: boolean; error?: string }> {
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

  if (!p.api_key || !p.api_secret || !p.session_key) {
    return { ok: false, error: `Missing credentials or session key for ${p.display_name}` };
  }

  const params: Record<string, string> = {
    method: 'track.scrobble',
    artist: item.artist,
    track: item.title,
    timestamp: String(item.listened_at),
    api_key: p.api_key,
    sk: p.session_key,
  };
  if (item.album) params.album = item.album;
  if (item.duration_sec > 0) params.duration = String(Math.round(item.duration_sec));

  const res = await postAudioScrobblerForm(p.id, params, p.api_secret);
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
    });

    const outcome = await dispatchSingleScrobble(p, {
      artist: track.artist,
      title: track.title,
      album: track.album,
      duration_sec: track.duration_sec,
      listened_at: listenedAt,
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
    });
    updateScrobbleStatus(item.id, outcome.ok ? 'sent' : 'failed', outcome.error ?? null);
    if (outcome.ok) sent++;
    else failed++;
  }

  return { attempted, sent, failed };
}

export async function sendLoveFeedback(
  artist: string,
  title: string,
  loved: boolean
): Promise<void> {
  const providers = getScrobbleProvidersInternal().filter((p) => p.enabled);
  for (const p of providers) {
    if (p.id === 'lastfm' || p.id === 'librefm') {
      if (!p.api_key || !p.api_secret || !p.session_key) continue;
      await postAudioScrobblerForm(
        p.id,
        {
          method: loved ? 'track.love' : 'track.unlove',
          artist,
          track: title,
          api_key: p.api_key,
          sk: p.session_key,
        },
        p.api_secret
      );
    }
  }
}
