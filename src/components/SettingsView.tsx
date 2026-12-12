import {
  FolderOpen,
  Monitor,
  Moon,
  RefreshCw,
  Sun,
  Trash2,
} from 'lucide-react';
import { useState } from 'react';
import { formatExactTimestamp } from '../lib/formatters.ts';
import type {
  AppSettings,
  ScrobbleProviderView,
  ScrobbleQueueRecord,
  ThemeMode,
} from '../types/music.ts';
import { ScrobblingView } from './ScrobblingView.tsx';

interface SettingsViewProps {
  settings: AppSettings;
  themeMode: ThemeMode;
  resolvedTheme: 'light' | 'dark';
  scanning: boolean;
  providers: ScrobbleProviderView[];
  scrobbleQueue: ScrobbleQueueRecord[];
  onChangeTheme: (mode: ThemeMode) => void;
  onUpdateSettings: (patch: Partial<AppSettings>) => Promise<void>;
  onSelectFolder: () => void;
  onScanForChanges: () => void;
  onClearLibrary: () => Promise<void>;
  onRefreshScrobbling: () => Promise<void>;
  onNotify: (message: string, tone?: 'info' | 'success' | 'error') => void;
}

export function SettingsView({
  settings,
  themeMode,
  resolvedTheme,
  scanning,
  providers,
  scrobbleQueue,
  onChangeTheme,
  onUpdateSettings,
  onSelectFolder,
  onScanForChanges,
  onClearLibrary,
  onRefreshScrobbling,
  onNotify,
}: SettingsViewProps) {
  const [confirmClear, setConfirmClear] = useState(false);

  return (
    <div className="flex-1 overflow-y-auto px-6 lg:px-8 py-6 space-y-6 max-w-6xl">
      <div>
        <h1 className="font-display text-3xl font-bold tracking-tight text-slate-900 dark:text-white">
          Settings
        </h1>
        <p className="mt-1.5 text-sm text-slate-500 dark:text-slate-400">
          Configure appearance, music directory indexing, startup change detection, and scrobbling
          services.
        </p>
      </div>

      {/* Appearance */}
      <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] p-5 space-y-4">
        <div>
          <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
            Appearance
          </h2>
          <p className="text-xs text-slate-500 dark:text-slate-400 mt-0.5">
            Choose Light mode, Dark mode, or follow your operating system setting automatically
            (currently <span className="font-medium capitalize">{resolvedTheme}</span>).
          </p>
        </div>

        <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
          {(
            [
              {
                id: 'light',
                title: 'Light',
                desc: 'Crisp studio daylight palette',
                Icon: Sun,
              },
              {
                id: 'dark',
                title: 'Dark',
                desc: 'Nocturnal obsidian studio theme',
                Icon: Moon,
              },
              {
                id: 'system',
                title: 'Follow System',
                desc: 'Matches your OS dark/light preference',
                Icon: Monitor,
              },
            ] as const
          ).map(({ id, title, desc, Icon }) => {
            const active = themeMode === id;
            return (
              <button
                key={id}
                type="button"
                onClick={() => onChangeTheme(id)}
                className={`p-4 rounded-xl text-left border transition-colors ${
                  active
                    ? 'bg-indigo-600/10 border-indigo-500 text-slate-900 dark:text-white'
                    : 'bg-slate-50 dark:bg-white/[0.03] border-slate-200 dark:border-white/[0.08] text-slate-700 dark:text-slate-300 hover:border-slate-300 dark:hover:border-white/20'
                }`}
              >
                <div className="flex items-center gap-2 font-medium text-sm">
                  <Icon
                    size={16}
                    className={active ? 'text-indigo-600 dark:text-indigo-400' : ''}
                  />
                  <span>{title}</span>
                </div>
                <div className="mt-1 text-xs text-slate-500 dark:text-slate-400">{desc}</div>
              </button>
            );
          })}
        </div>
      </section>

      {/* Music Directory & Startup Scanning */}
      <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] p-5 space-y-5">
        <div>
          <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
            Music Directory & Change Detection
          </h2>
          <p className="text-xs text-slate-500 dark:text-slate-400 mt-0.5">
            Indexes MP3, FLAC, OGG, and WAV files recursively. Modified files update tags while
            preserving play counts and last-played timestamps.
          </p>
        </div>

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4 py-3 border-y border-slate-100 dark:border-white/[0.06] text-xs">
          <div>
            <div className="text-slate-400">Indexed Folder</div>
            <div className="mt-0.5 font-mono-tabular font-medium text-slate-900 dark:text-white">
              {settings.indexed_directory_name || 'No directory selected'}
            </div>
          </div>
          <div>
            <div className="text-slate-400">Last Synced</div>
            <div className="mt-0.5 font-mono-tabular font-medium text-slate-900 dark:text-white">
              {settings.last_indexed_at
                ? formatExactTimestamp(settings.last_indexed_at)
                : 'Never'}
            </div>
          </div>
        </div>

        <div className="flex items-center justify-between gap-4">
          <div>
            <div className="text-sm font-medium text-slate-900 dark:text-white">
              Scan for folder changes on startup
            </div>
            <div className="text-xs text-slate-500 dark:text-slate-400">
              Detects newly added tracks and updated tags when Kratedigger opens.
            </div>
          </div>
          <button
            type="button"
            role="switch"
            aria-checked={settings.scan_on_startup}
            onClick={() =>
              onUpdateSettings({ scan_on_startup: !settings.scan_on_startup })
            }
            className={`relative inline-flex h-6 w-11 shrink-0 cursor-pointer rounded-full border-2 border-transparent transition-colors ${
              settings.scan_on_startup
                ? 'bg-indigo-600'
                : 'bg-slate-300 dark:bg-white/15'
            }`}
          >
            <span
              className={`pointer-events-none inline-block h-5 w-5 transform rounded-full bg-white shadow transition ${
                settings.scan_on_startup ? 'translate-x-5' : 'translate-x-0'
              }`}
            />
          </button>
        </div>

        <div className="flex flex-wrap items-center gap-3">
          <button
            type="button"
            onClick={onSelectFolder}
            disabled={scanning}
            className="inline-flex items-center gap-2 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-white text-xs font-semibold disabled:opacity-50 transition-colors"
          >
            <FolderOpen size={14} />
            <span>Select Music Folder</span>
          </button>

          <button
            type="button"
            onClick={onScanForChanges}
            disabled={scanning}
            className="inline-flex items-center gap-2 px-4 py-2 rounded-lg bg-slate-100 hover:bg-slate-200 dark:bg-white/[0.06] dark:hover:bg-white/[0.12] text-slate-800 dark:text-slate-200 text-xs font-medium disabled:opacity-50 transition-colors"
          >
            <RefreshCw size={14} className={scanning ? 'animate-spin' : ''} />
            <span>Scan for Changes Now</span>
          </button>

          {!confirmClear ? (
            <button
              type="button"
              onClick={() => setConfirmClear(true)}
              className="inline-flex items-center gap-2 px-4 py-2 rounded-lg text-rose-600 dark:text-rose-400 hover:bg-rose-500/10 text-xs font-medium transition-colors ml-auto"
            >
              <Trash2 size={14} />
              <span>Reset Library</span>
            </button>
          ) : (
            <div className="flex items-center gap-2 ml-auto">
              <span className="text-xs text-rose-600 dark:text-rose-400">
                Clear all tracks & stats?
              </span>
              <button
                type="button"
                onClick={async () => {
                  await onClearLibrary();
                  setConfirmClear(false);
                }}
                className="px-3 py-1.5 rounded-lg bg-rose-600 hover:bg-rose-500 text-white text-xs font-semibold"
              >
                Confirm
              </button>
              <button
                type="button"
                onClick={() => setConfirmClear(false)}
                className="px-3 py-1.5 rounded-lg bg-slate-200 dark:bg-white/10 text-xs font-medium text-slate-700 dark:text-slate-200"
              >
                Cancel
              </button>
            </div>
          )}
        </div>
      </section>

      {/* Scrobbling Configuration & Queue */}
      <ScrobblingView
        embedded
        providers={providers}
        queue={scrobbleQueue}
        onRefresh={onRefreshScrobbling}
        onNotify={onNotify}
      />
    </div>
  );
}
