import {
  AlertCircle,
  CheckCircle2,
  Clock,
  KeyRound,
  RefreshCw,
  Save,
  ShieldCheck,
} from 'lucide-react';
import { useState } from 'react';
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
            text: `Signed in to ${p.display_name} as ${json.username}. Session key stored.`,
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

          return (
            <section
              key={p.id}
              className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] p-5 flex flex-col justify-between gap-5"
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

                {isLb ? (
                  <div className="space-y-3">
                    <div>
                      <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                        ListenBrainz Username
                      </label>
                      <input
                        type="text"
                        value={d.username}
                        onChange={(e) => setField(p, 'username', e.target.value)}
                        placeholder="Optional (auto-detected on verify)"
                        className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                      />
                    </div>
                    <div>
                      <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                        User Token{' '}
                        {p.has_user_token && (
                          <span className="font-mono-tabular text-emerald-600 dark:text-emerald-400 ml-1">
                            Saved ({p.user_token_masked})
                          </span>
                        )}
                      </label>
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
                  </div>
                ) : (
                  <div className="space-y-3">
                    <div>
                      <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                        Username
                      </label>
                      <input
                        type="text"
                        value={d.username}
                        onChange={(e) => setField(p, 'username', e.target.value)}
                        placeholder={`${p.display_name} username`}
                        className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                      />
                    </div>

                    <div className="grid grid-cols-2 gap-2.5">
                      <div>
                        <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                          API Key
                        </label>
                        <input
                          type="text"
                          value={d.api_key}
                          onChange={(e) => setField(p, 'api_key', e.target.value)}
                          placeholder="API key"
                          className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                        />
                      </div>
                      <div>
                        <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                          API Secret{' '}
                          {p.has_api_secret && (
                            <span className="font-mono-tabular text-emerald-600 dark:text-emerald-400">
                              ({p.api_secret_masked})
                            </span>
                          )}
                        </label>
                        <input
                          type="password"
                          value={d.api_secret}
                          onChange={(e) => setField(p, 'api_secret', e.target.value)}
                          placeholder={p.has_api_secret ? 'Saved' : 'Shared secret'}
                          className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                        />
                      </div>
                    </div>

                    <div>
                      <label className="block text-xs font-medium text-slate-600 dark:text-slate-300 mb-1">
                        Session Key{' '}
                        {p.has_session_key && (
                          <span className="font-mono-tabular text-emerald-600 dark:text-emerald-400 ml-1">
                            Active ({p.session_key_masked})
                          </span>
                        )}
                      </label>
                      <input
                        type="password"
                        value={d.session_key}
                        onChange={(e) => setField(p, 'session_key', e.target.value)}
                        placeholder={
                          p.has_session_key
                            ? 'Enter new session key to replace'
                            : 'Paste session key or fetch below'
                        }
                        className="w-full px-3 py-2 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                      />
                    </div>

                    <div className="pt-2 border-t border-slate-100 dark:border-white/[0.06]">
                      <div className="text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1.5">
                        Or sign in to obtain a session key (password is never stored)
                      </div>
                      <div className="flex items-center gap-2">
                        <input
                          type="password"
                          value={d.auth_password}
                          onChange={(e) => setField(p, 'auth_password', e.target.value)}
                          placeholder="Account password"
                          className="flex-1 min-w-0 px-3 py-1.5 text-xs rounded-lg bg-slate-50 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.1] text-slate-900 dark:text-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
                        />
                        <button
                          type="button"
                          onClick={() => handleMobileAuth(p)}
                          disabled={isBusy}
                          className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-slate-200 hover:bg-slate-300 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] text-slate-900 dark:text-white text-xs font-medium whitespace-nowrap shrink-0"
                        >
                          <KeyRound size={13} />
                          <span>Authorize</span>
                        </button>
                      </div>
                    </div>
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

              <div className="pt-3 border-t border-slate-100 dark:border-white/[0.06] flex items-center justify-between gap-2">
                <button
                  type="button"
                  onClick={() => handleSave(p)}
                  disabled={isBusy}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-white text-xs font-semibold disabled:opacity-50 transition-colors"
                >
                  <Save size={13} />
                  <span>Save</span>
                </button>

                <button
                  type="button"
                  onClick={() => handleTestConnection(p.id)}
                  disabled={isBusy}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-slate-100 hover:bg-slate-200 dark:bg-white/[0.06] dark:hover:bg-white/[0.12] text-slate-700 dark:text-slate-200 text-xs font-medium disabled:opacity-50 transition-colors"
                >
                  <ShieldCheck size={13} />
                  <span>Test Connection</span>
                </button>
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
