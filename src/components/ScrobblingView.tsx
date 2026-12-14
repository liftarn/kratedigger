import {
  AlertCircle,
  CheckCircle2,
  ChevronDown,
  Clock,
  ExternalLink,
  KeyRound,
  Link2,
  RefreshCw,
  Save,
  ShieldCheck,
  Unlink,
} from 'lucide-react';
import { useEffect, useState } from 'react';
import { formatExactTimestamp } from '../lib/formatters.ts';
import type {
  ScrobbleProviderId,
  ScrobbleProviderView,
  ScrobbleQueueRecord,
} from '../types/music.ts';

interface ScrobblingViewProps {
  providers: ScrobbleProviderView[];
  queue: ScrobbleQueueRecord[];
  onRefresh: () => Promise<void>;
  onNotify: (message: string, tone?: 'info' | 'success' | 'error') => void;
  embedded?: boolean;
}

interface ProviderDraft {
  username: string;
  api_key: string;
  api_secret: string;
  session_key: string;
  user_token: string;
  auth_password: string;
}

interface PendingBrowserAuth {
  token: string;
  authUrl: string;
}

export function ScrobblingView({
  providers,
  queue,
  onRefresh,
  onNotify,
  embedded = false,
}: ScrobblingViewProps) {
  const [drafts, setDrafts] = useState<Record<string, ProviderDraft>>({});
  const [busyId, setBusyId] = useState<string | null>(null);
  const [retrying, setRetrying] = useState(false);
  const [editingKeyId, setEditingKeyId] = useState<Record<string, boolean>>({});
  const [pendingAuth, setPendingAuth] = useState<Record<string, PendingBrowserAuth>>({});
  const [statusByProvider, setStatusByProvider] = useState<
    Record<string, { ok: boolean; text: string }>
  >({});

  const getDraft = (p: ScrobbleProviderView): ProviderDraft => {
    return (
      drafts[p.id] ?? {
        username: p.username,
        api_key: p.api_key,
        api_secret: '',
        session_key: '',
        user_token: '',
        auth_password: '',
      }
    );
  };

  const setField = (
    p: ScrobbleProviderView,
    field: keyof ProviderDraft,
    value: string
  ) => {
    const current = getDraft(p);
    setDrafts((prev) => ({
      ...prev,
      [p.id]: { ...current, [field]: value },
    }));
  };

  useEffect(() => {
    const entries = Object.entries(pendingAuth) as Array<
      ['lastfm' | 'librefm', PendingBrowserAuth]
    >;
    if (entries.length === 0) return;

    const timer = window.setInterval(async () => {
      for (const [id, auth] of entries) {
        try {
          const res = await fetch(`/api/scrobble/providers/${id}/auth-poll`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ token: auth.token }),
          });
          const json = (await res.json()) as {
            status?: 'pending' | 'connected' | 'failed';
            message?: string;
          };
          if (json.status === 'connected') {
            setPendingAuth((prev) => {
              const copy = { ...prev };
              delete copy[id];
              return copy;
            });
            await onRefresh();
            const okText = json.message || `Connected to ${id}.`;
            setStatusByProvider((prev) => ({
              ...prev,
              [id]: { ok: true, text: okText },
            }));
            onNotify(okText, 'success');
          } else if (json.status === 'failed') {
            setPendingAuth((prev) => {
              const copy = { ...prev };
              delete copy[id];
              return copy;
            });
            setStatusByProvider((prev) => ({
              ...prev,
              [id]: { ok: false, text: json.message || 'Authorization failed.' },
            }));
          }
        } catch {
          // Keep polling on transient failures
        }
      }
    }, 2000);

    return () => window.clearInterval(timer);
  }, [onNotify, onRefresh, pendingAuth]);

  const handleToggleEnabled = async (p: ScrobbleProviderView) => {
    setBusyId(p.id);
    try {
      const res = await fetch(`/api/scrobble/providers/${p.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ enabled: !p.enabled }),
      });
      if (res.ok) {
        await onRefresh();
        onNotify(
          `${p.display_name} scrobbling ${!p.enabled ? 'enabled' : 'paused'}.`,
          'info'
        );
      }
    } finally {
      setBusyId(null);
    }
  };

  const handleSave = async (p: ScrobbleProviderView) => {
    const d = getDraft(p);
    setBusyId(p.id);
    try {
      const res = await fetch(`/api/scrobble/providers/${p.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          username: d.username,
          api_key: d.api_key,
          api_secret: d.api_secret || undefined,
          session_key: d.session_key || undefined,
          user_token: d.user_token || undefined,
        }),
      });
      if (res.ok) {
        setDrafts((prev) => {
          const copy = { ...prev };
          delete copy[p.id];
          return copy;
        });
        setEditingKeyId((prev) => ({ ...prev, [p.id]: false }));
        await onRefresh();
        setStatusByProvider((prev) => ({
          ...prev,
          [p.id]: { ok: true, text: 'Credentials saved to local SQLite database.' },
        }));
      }
    } finally {
      setBusyId(null);
    }
  };

  const handleStartBrowserConnect = async (p: ScrobbleProviderView) => {
    if (p.id === 'listenbrainz') return;
    const d = getDraft(p);
    setBusyId(p.id);
    try {
      const res = await fetch(`/api/scrobble/providers/${p.id}/auth-start`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          api_key: d.api_key || undefined,
          api_secret: d.api_secret || undefined,
        }),
      });
      const json = (await res.json()) as {
        ok?: boolean;
        token?: string;
        authUrl?: string;
        error?: string;
      };
      if (res.ok && json.ok && json.token && json.authUrl) {
        setDrafts((prev) => {
          const copy = { ...prev };
          delete copy[p.id];
          return copy;
        });
        setEditingKeyId((prev) => ({ ...prev, [p.id]: false }));
        await onRefresh();
        setPendingAuth((prev) => ({
          ...prev,
          [p.id]: { token: json.token!, authUrl: json.authUrl! },
        }));
        setStatusByProvider((prev) => {
          const copy = { ...prev };
          delete copy[p.id];
          return copy;
        });
      } else {
        setStatusByProvider((prev) => ({
          ...prev,
          [p.id]: { ok: false, text: json.error || 'Could not prepare browser authorization.' },
        }));
      }
    } finally {
      setBusyId(null);
    }
  };

  const handleCancelBrowserConnect = (id: ScrobbleProviderId) => {
    setPendingAuth((prev) => {
      const copy = { ...prev };
      delete copy[id];
      return copy;
    });
  };

  const handleDisconnect = async (p: ScrobbleProviderView) => {
    handleCancelBrowserConnect(p.id);
    setBusyId(p.id);
    try {
      const res = await fetch(`/api/scrobble/providers/${p.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          enabled: false,
          clear_session: p.id !== 'listenbrainz',
          clear_token: p.id === 'listenbrainz',
        }),
      });
      if (res.ok) {
        await onRefresh();
        setStatusByProvider((prev) => ({
          ...prev,
          [p.id]: { ok: true, text: `Disconnected from ${p.display_name}.` },
        }));
      }
    } finally {
      setBusyId(null);
    }
  };

  const handleMobileAuth = async (p: ScrobbleProviderView) => {
    if (p.id === 'listenbrainz') return;
    const d = getDraft(p);
    setBusyId(p.id);
    try {
      const res = await fetch(`/api/scrobble/providers/${p.id}/auth-mobile`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          username: d.username,
          password: d.auth_password,
          api_key: d.api_key || undefined,
          api_secret: d.api_secret || undefined,
        }),
      });
      const json = (await res.json()) as {
        ok?: boolean;
        username?: string;
        error?: string;
      };
      if (res.ok && json.ok) {
        setField(p, 'auth_password', '');
        await onRefresh();
        setStatusByProvider((prev) => ({
          ...prev,
          [p.id]: {
            ok: true,
            text: `Connected to ${p.display_name} as ${json.username}.`,
          },
        }));
      } else {
        setStatusByProvider((prev) => ({
          ...prev,
          [p.id]: { ok: false, text: json.error || 'Sign-in failed.' },
        }));
      }
    } finally {
      setBusyId(null);
    }
  };

  const handleTestConnection = async (id: ScrobbleProviderId) => {
    setBusyId(id);
    try {
      const res = await fetch(`/api/scrobble/providers/${id}/test`, {
        method: 'POST',
      });
      const json = (await res.json()) as { ok: boolean; message: string };
      await onRefresh();
      setStatusByProvider((prev) => ({
        ...prev,
        [id]: { ok: Boolean(json.ok), text: json.message },
      }));
    } finally {
      setBusyId(null);
    }
  };

  const handleRetryQueue = async () => {
    setRetrying(true);
    try {
      const res = await fetch('/api/scrobble/retry', { method: 'POST' });
      const json = (await res.json()) as {
        summary: { attempted: number; sent: number; failed: number };
      };
      await onRefresh();
      onNotify(
        `Retry finished: ${json.summary.sent} sent, ${json.summary.failed} failed.`,
        json.summary.failed > 0 ? 'error' : 'success'
      );
    } finally {
      setRetrying(false);
    }
  };

  const pendingOrFailedCount = queue.filter((q) => q.status !== 'sent').length;

  return (
    <div className={embedded ? 'space-y-6' : 'flex-1 overflow-y-auto px-6 lg:px-8 py-6 space-y-8'}>
      <div>
        {embedded ? (
          <h2 className="font-display text-lg font-semibold text-slate-900 dark:text-white">
            Scrobbling (Last.fm, Libre.fm & ListenBrainz)
          </h2>
        ) : (
          <h1 className="font-display text-3xl font-bold tracking-tight text-slate-900 dark:text-white">
            Last.fm, Libre.fm & ListenBrainz
          </h1>
        )}
        <p className="mt-1 text-xs text-slate-500 dark:text-slate-400 max-w-2xl">
          Connect one or more scrobbling services. Kratedigger submits Now Playing updates when
          tracks start and logs scrobbles after half the track (or 4 minutes) has played.
        </p>
      </div>

      {/* Provider Cards */}
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
        {providers.map((p) => {
          const d = getDraft(p);
          const isBusy = busyId === p.id;
          const status = statusByProvider[p.id];
          const isLb = p.id === 'listenbrainz';
          const isLastFm = p.id === 'lastfm';
          const isConnected = isLb ? p.has_user_token : p.has_session_key;
          const authWait = pendingAuth[p.id];
          const showKeySetup =
            isLastFm && (!p.has_app_credentials || Boolean(editingKeyId[p.id]));

          return (
            <section
              key={p.id}
              className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] p-5 flex flex-col justify-between gap-4"
            >
              <div className="space-y-4">
                <div className="flex items-start justify-between gap-3">
                  <div>
                    <h2 className="font-display text-lg font-semibold text-slate-900 dark:text-white">
                      {p.display_name}
                    </h2>
                    <div className="text-xs text-slate-500 dark:text-slate-400 mt-0.5">
                      {isLb
                        ? 'api.listenbrainz.org/1/submit-listens'
                        : p.id === 'librefm'
                          ? 'libre.fm/2.0/ (GNU FM)'
                          : 'ws.audioscrobbler.com/2.0/'}
                    </div>
                  </div>

                  <button
                    type="button"
                    role="switch"
                    aria-checked={p.enabled}
                    onClick={() => handleToggleEnabled(p)}
                    disabled={isBusy}
                    className={`relative inline-flex h-6 w-11 shrink-0 cursor-pointer rounded-full border-2 border-transparent transition-colors ${
                      p.enabled ? 'bg-indigo-600' : 'bg-slate-300 dark:bg-white/15'
                    }`}
                  >
                    <span
                      className={`pointer-events-none inline-block h-5 w-5 transform rounded-full bg-white shadow transition ${
                        p.enabled ? 'translate-x-5' : 'translate-x-0'
                      }`}
                    />
                  </button>
                </div>

                {isConnected && (
                  <div className="flex items-center justify-between gap-2 px-3 py-2 rounded-lg bg-emerald-500/10 border border-emerald-500/20 text-xs text-emerald-700 dark:text-emerald-300">
                    <span className="font-semibold truncate">
                      {p.username ? `Connected as ${p.username}` : 'Connected'}
                    </span>
                    <button
                      type="button"
                      onClick={() => handleDisconnect(p)}
                      disabled={isBusy}
                      className="inline-flex items-center gap-1 text-rose-600 dark:text-rose-400 hover:underline font-medium shrink-0"
                    >
                      <Unlink size={12} />
                      <span>Disconnect</span>
                    </button>
                  </div>
                )}

                {isLb ? (
                  <div className="space-y-3">
                    <div>
                      <div className="flex items-center justify-between mb-1">
                        <label className="block text-xs font-medium text-slate-600 dark:text-slate-300">
                          User Token{' '}
                          {p.has_user_token && (
                            <span className="font-mono-tabular text-emerald-600 dark:text-emerald-400 ml-1">
                              ({p.user_token_masked})
                            </span>
                          )}
                        </label>
                        <a
                          href="https://listenbrainz.org/settings/"
                          target="_blank"
                          rel="noopener noreferrer"
                          className="inline-flex items-center gap-1 text-[11px] font-medium text-indigo-600 dark:text-indigo-400 hover:underline"
                        >
                          <span>Get Token</span>
                          <ExternalLink size={11} />
                        </a>
                      </div>
                      <input
                        type="password"
                        value={d.user_token}
                        onChange={(e) => setField(p, 'user_token', e.target.value)}
                        placeholder={
                          p.has_user_token
                            ? 'Enter new token to replace saved token'
                            : 'Paste ListenBrainz user token'
                        }
                        className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                      />
                    </div>
                    <div>
                      <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                        Username (optional)
                      </label>
                      <input
                        type="text"
                        value={d.username}
                        onChange={(e) => setField(p, 'username', e.target.value)}
                        placeholder="Auto-detected on Test"
                        className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                      />
                    </div>
                    <div className="flex items-center justify-between gap-2 pt-1">
                      <button
                        type="button"
                        onClick={() => handleSave(p)}
                        disabled={isBusy}
                        className="flex-1 inline-flex items-center justify-center gap-1.5 px-3.5 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-white text-xs font-semibold disabled:opacity-50 transition-colors"
                      >
                        <Save size={13} />
                        <span>Save</span>
                      </button>
                      <button
                        type="button"
                        onClick={() => handleTestConnection(p.id)}
                        disabled={isBusy}
                        className="flex-1 inline-flex items-center justify-center gap-1.5 px-3.5 py-2 rounded-lg bg-slate-100 hover:bg-slate-200 dark:bg-white/[0.06] dark:hover:bg-white/[0.12] text-slate-700 dark:text-slate-200 text-xs font-medium disabled:opacity-50 transition-colors"
                      >
                        <ShieldCheck size={13} />
                        <span>Test</span>
                      </button>
                    </div>
                  </div>
                ) : (
                  <div className="space-y-3">
                    {p.id === 'librefm' && (
                      <p className="text-xs text-slate-500 dark:text-slate-400">
                        No API key setup needed. Connect directly using Libre.fm in your browser.
                      </p>
                    )}

                    {showKeySetup && (
                      <div className="rounded-xl bg-slate-50 dark:bg-white/[0.03] border border-slate-200 dark:border-white/[0.08] p-3 space-y-2.5">
                        <div className="flex items-center justify-between gap-2">
                          <span className="text-xs font-semibold text-slate-800 dark:text-slate-100">
                            One-time Last.fm API Key
                          </span>
                          <a
                            href="https://www.last.fm/api/account/create"
                            target="_blank"
                            rel="noopener noreferrer"
                            className="inline-flex items-center gap-1 px-2 py-1 rounded-md bg-slate-200/80 hover:bg-slate-300/80 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] text-[11px] font-medium text-slate-800 dark:text-slate-100"
                          >
                            <span>Create Free Key</span>
                            <ExternalLink size={11} />
                          </a>
                        </div>
                        <p className="text-[11px] text-slate-500 dark:text-slate-400">
                          Only an Application Name is required on Last.fm (leave Callback URL blank), then paste your API Key and Shared Secret once.
                        </p>
                        <input
                          type="text"
                          value={d.api_key}
                          onChange={(e) => setField(p, 'api_key', e.target.value)}
                          placeholder="Last.fm API Key"
                          className="w-full px-3 py-2 text-xs rounded-lg bg-white dark:bg-[#111322] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                        />
                        <input
                          type="password"
                          value={d.api_secret}
                          onChange={(e) => setField(p, 'api_secret', e.target.value)}
                          placeholder={p.has_api_secret ? `Secret saved (${p.api_secret_masked})` : 'Last.fm Shared Secret'}
                          className="w-full px-3 py-2 text-xs rounded-lg bg-white dark:bg-[#111322] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                        />
                      </div>
                    )}

                    {authWait ? (
                      <div className="rounded-xl bg-indigo-500/10 border border-indigo-500/25 p-3 space-y-2.5">
                        <p className="text-xs text-slate-700 dark:text-slate-200">
                          Open the {p.display_name} approval page below and click{' '}
                          <span className="font-semibold">Yes, allow access</span>. Kratedigger will
                          finish connecting automatically.
                        </p>
                        <div className="flex items-center gap-2">
                          <a
                            href={authWait.authUrl}
                            target="_blank"
                            rel="noopener noreferrer"
                            className="flex-1 inline-flex items-center justify-center gap-1.5 px-3 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-white text-xs font-semibold transition-colors"
                          >
                            <span>Authorize on {p.display_name}</span>
                            <ExternalLink size={12} />
                          </a>
                          <button
                            type="button"
                            onClick={() => handleCancelBrowserConnect(p.id)}
                            className="px-3 py-2 rounded-lg bg-slate-200/80 hover:bg-slate-300/80 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] text-xs font-medium text-slate-700 dark:text-slate-200"
                          >
                            Cancel
                          </button>
                        </div>
                      </div>
                    ) : (
                      <button
                        type="button"
                        onClick={() => handleStartBrowserConnect(p)}
                        disabled={
                          isBusy ||
                          (showKeySetup &&
                            (!d.api_key.trim() || (!d.api_secret.trim() && !p.has_api_secret)))
                        }
                        className="w-full inline-flex items-center justify-center gap-2 px-4 py-2.5 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-white text-xs font-semibold disabled:opacity-50 transition-colors"
                      >
                        <Link2 size={14} />
                        <span>
                          {isConnected
                            ? `Reconnect ${p.display_name}`
                            : `Connect with ${p.display_name}`}
                        </span>
                      </button>
                    )}

                    <div className="flex items-center justify-between gap-2">
                      {isConnected && (
                        <button
                          type="button"
                          onClick={() => handleTestConnection(p.id)}
                          disabled={isBusy}
                          className="flex-1 inline-flex items-center justify-center gap-1.5 px-3 py-1.5 rounded-lg bg-slate-100 hover:bg-slate-200 dark:bg-white/[0.06] dark:hover:bg-white/[0.12] text-slate-700 dark:text-slate-200 text-xs font-medium disabled:opacity-50 transition-colors"
                        >
                          <ShieldCheck size={13} />
                          <span>Test Connection</span>
                        </button>
                      )}
                      {isLastFm && p.has_app_credentials && !p.has_built_in_credentials && !editingKeyId[p.id] && (
                        <button
                          type="button"
                          onClick={() => setEditingKeyId((prev) => ({ ...prev, [p.id]: true }))}
                          className="text-[11px] text-slate-500 dark:text-slate-400 hover:text-slate-800 dark:hover:text-slate-200 px-2 py-1"
                        >
                          Change API Key
                        </button>
                      )}
                    </div>

                    <details className="group pt-1 border-t border-slate-100 dark:border-white/[0.06]">
                      <summary className="flex items-center justify-between cursor-pointer list-none text-xs text-slate-500 dark:text-slate-400 hover:text-slate-800 dark:hover:text-slate-200 py-1">
                        <span>Advanced &amp; manual options</span>
                        <ChevronDown size={14} className="transition-transform group-open:rotate-180" />
                      </summary>
                      <div className="pt-2.5 space-y-2.5">
                        <div>
                          <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">
                            Username
                          </label>
                          <input
                            type="text"
                            value={d.username}
                            onChange={(e) => setField(p, 'username', e.target.value)}
                            placeholder={`${p.display_name} username`}
                            className="w-full px-3 py-1.5 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white"
                          />
                        </div>
                        <div className="grid grid-cols-2 gap-2">
                          <input
                            type="text"
                            value={d.api_key}
                            onChange={(e) => setField(p, 'api_key', e.target.value)}
                            placeholder="API key"
                            className="w-full px-3 py-1.5 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white"
                          />
                          <input
                            type="password"
                            value={d.api_secret}
                            onChange={(e) => setField(p, 'api_secret', e.target.value)}
                            placeholder={p.has_api_secret ? `Secret (${p.api_secret_masked})` : 'Shared secret'}
                            className="w-full px-3 py-1.5 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white"
                          />
                        </div>
                        <input
                          type="password"
                          value={d.session_key}
                          onChange={(e) => setField(p, 'session_key', e.target.value)}
                          placeholder={p.has_session_key ? `Session (${p.session_key_masked})` : 'Manual session key'}
                          className="w-full px-3 py-1.5 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white"
                        />
                        <div className="flex items-center gap-2">
                          <input
                            type="password"
                            value={d.auth_password}
                            onChange={(e) => setField(p, 'auth_password', e.target.value)}
                            placeholder="Legacy password sign-in"
                            className="flex-1 min-w-0 px-3 py-1.5 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white"
                          />
                          <button
                            type="button"
                            onClick={() => handleMobileAuth(p)}
                            disabled={isBusy}
                            className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg bg-slate-200 hover:bg-slate-300 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] text-slate-900 dark:text-white text-xs font-medium shrink-0"
                          >
                            <KeyRound size={12} />
                            <span>Authorize</span>
                          </button>
                        </div>
                        <button
                          type="button"
                          onClick={() => handleSave(p)}
                          disabled={isBusy}
                          className="w-full inline-flex items-center justify-center gap-1.5 px-3 py-1.5 rounded-lg bg-slate-100 hover:bg-slate-200 dark:bg-white/[0.06] dark:hover:bg-white/[0.12] text-slate-700 dark:text-slate-200 text-xs font-medium"
                        >
                          <Save size={12} />
                          <span>Save Manual Changes</span>
                        </button>
                      </div>
                    </details>
                  </div>
                )}

                {status && (
                  <div
                    className={`flex items-start gap-2 px-3 py-2 rounded-lg text-xs ${
                      status.ok
                        ? 'bg-emerald-500/10 text-emerald-700 dark:text-emerald-300 border border-emerald-500/20'
                        : 'bg-rose-500/10 text-rose-700 dark:text-rose-300 border border-rose-500/20'
                    }`}
                  >
                    {status.ok ? (
                      <CheckCircle2 size={14} className="shrink-0 mt-0.5" />
                    ) : (
                      <AlertCircle size={14} className="shrink-0 mt-0.5" />
                    )}
                    <span>{status.text}</span>
                  </div>
                )}
              </div>
            </section>
          );
        })}
      </div>

      {/* Scrobble Activity & Retry Queue */}
      <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] overflow-hidden">
        <div className="px-5 py-4 border-b border-slate-200 dark:border-white/[0.07] flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
              Scrobble Queue & Submission Log
            </h2>
            <p className="text-xs text-slate-500 dark:text-slate-400">
              Failed scrobbles stay queued locally in SQLite for automatic or manual retry.
            </p>
          </div>
          <button
            type="button"
            onClick={handleRetryQueue}
            disabled={retrying || pendingOrFailedCount === 0}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-slate-900 dark:bg-white text-white dark:text-slate-950 text-xs font-semibold disabled:opacity-40 transition-colors"
          >
            <RefreshCw size={13} className={retrying ? 'animate-spin' : ''} />
            <span>Retry Queued ({pendingOrFailedCount})</span>
          </button>
        </div>

        {queue.length === 0 ? (
          <div className="px-5 py-10 text-center text-sm text-slate-500 dark:text-slate-400">
            No scrobbles submitted yet. Enable a provider and play a track past the scrobble
            threshold.
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="border-b border-slate-200/80 dark:border-white/[0.06] text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500 uppercase">
                  <th className="py-2.5 px-5">Service</th>
                  <th className="py-2.5 px-3">Track</th>
                  <th className="py-2.5 px-3">Listened At</th>
                  <th className="py-2.5 px-3">Status</th>
                  <th className="py-2.5 px-5">Details</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-white/[0.04] text-xs">
                {queue.map((item) => (
                  <tr key={item.id} className="hover:bg-slate-50 dark:hover:bg-white/[0.02]">
                    <td className="py-2.5 px-5 font-medium text-slate-800 dark:text-slate-200 capitalize">
                      {item.provider === 'listenbrainz'
                        ? 'ListenBrainz'
                        : item.provider === 'librefm'
                          ? 'Libre.fm'
                          : 'Last.fm'}
                    </td>
                    <td className="py-2.5 px-3">
                      <div className="font-medium text-slate-900 dark:text-white">
                        {item.title}
                      </div>
                      <div className="text-slate-500 dark:text-slate-400">{item.artist}</div>
                    </td>
                    <td className="py-2.5 px-3 font-mono-tabular text-slate-500 dark:text-slate-400 whitespace-nowrap">
                      {formatExactTimestamp(new Date(item.listened_at * 1000).toISOString())}
                    </td>
                    <td className="py-2.5 px-3 whitespace-nowrap">
                      {item.status === 'sent' ? (
                        <span className="inline-flex items-center gap-1 text-emerald-600 dark:text-emerald-400 font-medium">
                          <CheckCircle2 size={13} />
                          <span>Sent</span>
                        </span>
                      ) : item.status === 'failed' ? (
                        <span className="inline-flex items-center gap-1 text-rose-600 dark:text-rose-400 font-medium">
                          <AlertCircle size={13} />
                          <span>Failed ({item.attempts})</span>
                        </span>
                      ) : (
                        <span className="inline-flex items-center gap-1 text-amber-600 dark:text-amber-400 font-medium">
                          <Clock size={13} />
                          <span>Pending</span>
                        </span>
                      )}
                    </td>
                    <td className="py-2.5 px-5 text-slate-500 dark:text-slate-400 max-w-xs truncate">
                      {item.error_message || (item.sent_at ? 'Accepted by API' : 'Queued')}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
