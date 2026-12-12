import {
  BarChart3,
  Clock,
  Heart,
  History,
  Library,
  Plus,
  Settings,
  Sparkles,
  Trash2,
} from 'lucide-react';
import { useState } from 'react';
import type {
  PlaylistRecord,
  SmartPlaylistCounts,
  SmartPlaylistKey,
} from '../types/music.ts';
import { KratediggerIcon } from './KratediggerIcon.tsx';

export type NavDestination =
  | { type: 'library' }
  | { type: 'smart'; key: SmartPlaylistKey }
  | { type: 'playlist'; id: number }
  | { type: 'stats' }
  | { type: 'settings' };

interface SidebarProps {
  active: NavDestination;
  onSelect: (dest: NavDestination) => void;
  counts: SmartPlaylistCounts;
  playlists: PlaylistRecord[];
  onCreatePlaylist: (name: string) => Promise<void>;
  onDeletePlaylist: (id: number) => Promise<void>;
  mobileOpen: boolean;
  onCloseMobile: () => void;
}

export function Sidebar({
  active,
  onSelect,
  counts,
  playlists,
  onCreatePlaylist,
  onDeletePlaylist,
  mobileOpen,
  onCloseMobile,
}: SidebarProps) {
  const [creatingPlaylist, setCreatingPlaylist] = useState(false);
  const [newPlaylistName, setNewPlaylistName] = useState('');

  const handleCreateSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const trimmed = newPlaylistName.trim();
    if (!trimmed) return;
    await onCreatePlaylist(trimmed);
    setNewPlaylistName('');
    setCreatingPlaylist(false);
  };

  const isNavActive = (check: NavDestination): boolean => {
    if (check.type !== active.type) return false;
    if (check.type === 'smart' && active.type === 'smart') {
      return check.key === active.key;
    }
    if (check.type === 'playlist' && active.type === 'playlist') {
      return check.id === active.id;
    }
    return true;
  };

  const smartItems: Array<{
    key: SmartPlaylistKey;
    label: string;
    count: number;
    icon: typeof Sparkles;
  }> = [
    {
      key: 'never_played',
      label: 'Never Played',
      count: counts.never_played,
      icon: Sparkles,
    },
    {
      key: 'forgotten',
      label: 'Forgotten Tracks',
      count: counts.forgotten,
      icon: Clock,
    },
    {
      key: 'recently_played',
      label: 'Recently Played',
      count: counts.recently_played,
      icon: History,
    },
    {
      key: 'loved',
      label: 'Loved Tracks',
      count: counts.loved,
      icon: Heart,
    },
  ];

  const navBtnBase =
    'w-full flex items-center justify-between gap-2.5 px-3 py-2 rounded-lg text-[13.5px] font-medium transition-colors duration-150 whitespace-nowrap';
  const navActiveClass =
    'bg-indigo-600/12 text-indigo-700 dark:bg-white/[0.08] dark:text-white border border-indigo-500/20 dark:border-white/[0.08]';
  const navInactiveClass =
    'text-slate-600 hover:text-slate-900 hover:bg-slate-200/60 dark:text-slate-400 dark:hover:text-slate-100 dark:hover:bg-white/[0.04] border border-transparent';

  return (
    <>
      {mobileOpen && (
        <div
          className="fixed inset-0 z-30 bg-black/50 lg:hidden"
          onClick={onCloseMobile}
          aria-hidden="true"
        />
      )}

      <aside
        className={`fixed lg:static inset-y-0 left-0 z-40 w-[248px] shrink-0 flex flex-col bg-slate-50 dark:bg-[#0D0E15] border-r border-slate-200/80 dark:border-white/[0.07] transition-transform duration-200 ${
          mobileOpen ? 'translate-x-0' : '-translate-x-full lg:translate-x-0'
        }`}
      >
        {/* Brand Header */}
        <div className="px-4 pt-5 pb-4 flex items-center justify-between">
          <div className="flex items-center gap-2.5 min-w-0">
            <div className="w-8 h-8 rounded-xl bg-gradient-to-br from-indigo-500 to-violet-600 flex items-center justify-center text-white shadow-sm shrink-0">
              <KratediggerIcon className="w-[18px] h-[18px]" />
            </div>
            <div className="font-display text-[16px] font-bold tracking-tight text-slate-900 dark:text-white leading-tight truncate">
              Kratedigger
            </div>
          </div>
        </div>

        {/* Navigation Content */}
        <div className="flex-1 overflow-y-auto px-3 pb-4 space-y-6">
          {/* Discover */}
          <div>
            <div className="px-3 mb-2 text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500">
              Discover
            </div>
            <nav className="space-y-0.5">
              <button
                type="button"
                onClick={() => {
                  onSelect({ type: 'library' });
                  onCloseMobile();
                }}
                className={`${navBtnBase} ${
                  isNavActive({ type: 'library' }) ? navActiveClass : navInactiveClass
                }`}
              >
                <span className="flex items-center gap-2.5 min-w-0">
                  <Library size={16} className="shrink-0" />
                  <span className="truncate">Library</span>
                </span>
                <span className="text-[11px] font-mono-tabular text-slate-400 dark:text-slate-500">
                  {counts.library}
                </span>
              </button>

              <button
                type="button"
                onClick={() => {
                  onSelect({ type: 'stats' });
                  onCloseMobile();
                }}
                className={`${navBtnBase} ${
                  isNavActive({ type: 'stats' }) ? navActiveClass : navInactiveClass
                }`}
              >
                <span className="flex items-center gap-2.5 min-w-0">
                  <BarChart3 size={16} className="shrink-0" />
                  <span className="truncate">Statistics</span>
                </span>
              </button>

              <button
                type="button"
                onClick={() => {
                  onSelect({ type: 'settings' });
                  onCloseMobile();
                }}
                className={`${navBtnBase} ${
                  isNavActive({ type: 'settings' }) ? navActiveClass : navInactiveClass
                }`}
              >
                <span className="flex items-center gap-2.5 min-w-0">
                  <Settings size={16} className="shrink-0" />
                  <span className="truncate">Settings</span>
                </span>
              </button>
            </nav>
          </div>

          {/* Clementine-style Smart Playlists */}
          <div>
            <div className="px-3 mb-2 text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500">
              Smart Playlists
            </div>
            <nav className="space-y-0.5">
              {smartItems.map((item) => {
                const Icon = item.icon;
                const activeState = isNavActive({ type: 'smart', key: item.key });
                return (
                  <button
                    key={item.key}
                    type="button"
                    onClick={() => {
                      onSelect({ type: 'smart', key: item.key });
                      onCloseMobile();
                    }}
                    className={`${navBtnBase} ${activeState ? navActiveClass : navInactiveClass}`}
                  >
                    <span className="flex items-center gap-2.5 min-w-0">
                      <Icon
                        size={15}
                        className={`shrink-0 ${
                          item.key === 'loved' && activeState
                            ? 'text-rose-500'
                            : activeState
                              ? 'text-indigo-500 dark:text-indigo-400'
                              : ''
                        }`}
                      />
                      <span className="truncate">{item.label}</span>
                    </span>
                    <span className="text-[11px] font-mono-tabular text-slate-400 dark:text-slate-500">
                      {item.count}
                    </span>
                  </button>
                );
              })}
            </nav>
          </div>

          {/* Custom User Playlists */}
          <div>
            <div className="px-3 mb-2 flex items-center justify-between">
              <span className="text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500">
                Playlists
              </span>
              <button
                type="button"
                onClick={() => setCreatingPlaylist((v) => !v)}
                className="p-1 rounded-md text-slate-400 hover:text-slate-900 dark:hover:text-white hover:bg-slate-200/60 dark:hover:bg-white/[0.06] transition-colors"
                title="Create Playlist"
                aria-label="Create Playlist"
              >
                <Plus size={14} />
              </button>
            </div>

            {creatingPlaylist && (
              <form onSubmit={handleCreateSubmit} className="px-2 mb-2">
                <div className="flex items-center gap-1.5">
                  <input
                    type="text"
                    value={newPlaylistName}
                    onChange={(e) => setNewPlaylistName(e.target.value)}
                    placeholder="Playlist name..."
                    autoFocus
                    className="w-full min-w-0 px-2.5 py-1.5 text-xs rounded-md bg-white dark:bg-[#161829] border border-slate-300 dark:border-white/15 text-slate-900 dark:text-white placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-indigo-500"
                  />
                  <button
                    type="submit"
                    className="px-2.5 py-1.5 text-xs font-medium rounded-md bg-indigo-600 text-white hover:bg-indigo-500 shrink-0"
                  >
                    Add
                  </button>
                </div>
              </form>
            )}

            {playlists.length === 0 ? (
              <div className="px-3 py-1.5 text-xs text-slate-400 dark:text-slate-500">
                No custom playlists yet
              </div>
            ) : (
              <nav className="space-y-0.5">
                {playlists.map((pl) => {
                  const activeState = isNavActive({ type: 'playlist', id: pl.id });
                  return (
                    <div
                      key={pl.id}
                      className={`group flex items-center justify-between rounded-lg transition-colors ${
                        activeState
                          ? 'bg-indigo-600/12 text-indigo-700 dark:bg-indigo-500/15 dark:text-indigo-300 border border-indigo-500/25'
                          : 'text-slate-600 hover:text-slate-900 hover:bg-slate-200/60 dark:text-slate-400 dark:hover:text-slate-100 dark:hover:bg-white/[0.04] border border-transparent'
                      }`}
                    >
                      <button
                        type="button"
                        onClick={() => {
                          onSelect({ type: 'playlist', id: pl.id });
                          onCloseMobile();
                        }}
                        className="flex-1 min-w-0 flex items-center gap-2.5 px-3 py-2 text-[13.5px] font-medium text-left"
                      >
                        <span
                          className="w-2 h-2 rounded-full shrink-0"
                          style={{ backgroundColor: pl.color_dot }}
                        />
                        <span className="truncate">{pl.name}</span>
                      </button>
                      <div className="flex items-center gap-1 pr-2">
                        <span className="text-[11px] font-mono-tabular text-slate-400 dark:text-slate-500">
                          {pl.track_count}
                        </span>
                        <button
                          type="button"
                          onClick={() => onDeletePlaylist(pl.id)}
                          className="opacity-0 group-hover:opacity-100 p-1 rounded text-slate-400 hover:text-rose-500 transition-opacity"
                          title="Delete playlist"
                          aria-label={`Delete ${pl.name}`}
                        >
                          <Trash2 size={12} />
                        </button>
                      </div>
                    </div>
                  );
                })}
              </nav>
            )}
          </div>
        </div>
      </aside>
    </>
  );
}
