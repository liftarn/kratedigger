import {
  BarChart3,
  CalendarPlus,
  Clock,
  GripVertical,
  Heart,
  History,
  Library,
  Plus,
  Settings,
  Shuffle,
  Sparkles,
  Trash2,
} from 'lucide-react';
import { useEffect, useState } from 'react';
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
  onReorderPlaylists: (playlistIds: number[]) => Promise<void> | void;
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
  onReorderPlaylists,
  mobileOpen,
  onCloseMobile,
}: SidebarProps) {
  const [creatingPlaylist, setCreatingPlaylist] = useState(false);
  const [newPlaylistName, setNewPlaylistName] = useState('');
  const [pendingDeletePlaylist, setPendingDeletePlaylist] = useState<PlaylistRecord | null>(null);
  const [deletingPlaylist, setDeletingPlaylist] = useState(false);
  const [dragPlaylistIdx, setDragPlaylistIdx] = useState<number | null>(null);
  const [dragOverPlaylistIdx, setDragOverPlaylistIdx] = useState<number | null>(null);

  useEffect(() => {
    if (!pendingDeletePlaylist) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !deletingPlaylist) {
        setPendingDeletePlaylist(null);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [deletingPlaylist, pendingDeletePlaylist]);

  const handleConfirmDeletePlaylist = async () => {
    if (!pendingDeletePlaylist || deletingPlaylist) return;
    setDeletingPlaylist(true);
    try {
      await onDeletePlaylist(pendingDeletePlaylist.id);
      setPendingDeletePlaylist(null);
    } finally {
      setDeletingPlaylist(false);
    }
  };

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
      key: 'newest_tracks',
      label: 'Newest Tracks',
      count: counts.newest_tracks,
      icon: CalendarPlus,
    },
    {
      key: 'random_mix',
      label: 'Random Mix',
      count: counts.random_mix,
      icon: Shuffle,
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
                {playlists.map((pl, idx) => {
                  const activeState = isNavActive({ type: 'playlist', id: pl.id });
                  const canReorder = playlists.length > 1 && !pendingDeletePlaylist;
                  const isDragging = dragPlaylistIdx === idx;
                  const isDropTarget =
                    dragOverPlaylistIdx === idx &&
                    dragPlaylistIdx !== null &&
                    dragPlaylistIdx !== idx;
                  const dropClass = isDropTarget
                    ? dragPlaylistIdx < idx
                      ? 'border-b-2 border-b-indigo-500 bg-indigo-500/10'
                      : 'border-t-2 border-t-indigo-500 bg-indigo-500/10'
                    : '';

                  return (
                    <div
                      key={pl.id}
                      draggable={canReorder}
                      onDragStart={(e) => {
                        if (!canReorder) return;
                        setDragPlaylistIdx(idx);
                        e.dataTransfer.effectAllowed = 'move';
                        e.dataTransfer.setData('text/plain', String(idx));
                      }}
                      onDragOver={(e) => {
                        if (!canReorder || dragPlaylistIdx === null) return;
                        e.preventDefault();
                        e.dataTransfer.dropEffect = 'move';
                        if (dragOverPlaylistIdx !== idx) {
                          setDragOverPlaylistIdx(idx);
                        }
                      }}
                      onDrop={(e) => {
                        e.preventDefault();
                        const raw = e.dataTransfer.getData('text/plain');
                        const from = dragPlaylistIdx ?? (raw !== '' ? Number(raw) : -1);
                        if (
                          Number.isInteger(from) &&
                          from >= 0 &&
                          from < playlists.length &&
                          from !== idx
                        ) {
                          const next = [...playlists];
                          const [moved] = next.splice(from, 1);
                          next.splice(idx, 0, moved);
                          void onReorderPlaylists(next.map((item) => item.id));
                        }
                        setDragPlaylistIdx(null);
                        setDragOverPlaylistIdx(null);
                      }}
                      onDragEnd={() => {
                        setDragPlaylistIdx(null);
                        setDragOverPlaylistIdx(null);
                      }}
                      className={`group flex items-center justify-between rounded-lg transition-colors ${
                        activeState
                          ? 'bg-indigo-600/12 text-indigo-700 dark:bg-indigo-500/15 dark:text-indigo-300 border border-indigo-500/25'
                          : 'text-slate-600 hover:text-slate-900 hover:bg-slate-200/60 dark:text-slate-400 dark:hover:text-slate-100 dark:hover:bg-white/[0.04] border border-transparent'
                      } ${dropClass} ${isDragging ? 'opacity-45' : ''}`}
                    >
                      <button
                        type="button"
                        onClick={() => {
                          onSelect({ type: 'playlist', id: pl.id });
                          onCloseMobile();
                        }}
                        className="flex-1 min-w-0 flex items-center gap-2 px-2.5 py-2 text-[13.5px] font-medium text-left"
                      >
                        {canReorder && (
                          <GripVertical
                            size={12}
                            className="opacity-0 group-hover:opacity-70 text-slate-400 shrink-0 cursor-grab active:cursor-grabbing"
                          />
                        )}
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
                          onClick={() => setPendingDeletePlaylist(pl)}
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

      {pendingDeletePlaylist && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/55 backdrop-blur-[2px]"
          onClick={() => {
            if (!deletingPlaylist) setPendingDeletePlaylist(null);
          }}
        >
          <div
            role="dialog"
            aria-modal="true"
            aria-labelledby="delete-playlist-title"
            onClick={(e) => e.stopPropagation()}
            className="w-full max-w-sm rounded-2xl bg-white dark:bg-[#17192B] border border-slate-200 dark:border-white/10 shadow-2xl p-5"
          >
            <h2
              id="delete-playlist-title"
              className="font-display text-base font-semibold text-slate-900 dark:text-white"
            >
              Delete playlist?
            </h2>
            <p className="mt-2 text-sm text-slate-600 dark:text-slate-300 leading-relaxed">
              Are you sure you want to delete{' '}
              <span className="font-medium text-slate-900 dark:text-white">
                {pendingDeletePlaylist.name}
              </span>
              ? Your audio files and play counts will not be affected.
            </p>
            <div className="mt-5 flex items-center justify-end gap-2">
              <button
                type="button"
                disabled={deletingPlaylist}
                onClick={() => setPendingDeletePlaylist(null)}
                className="px-3.5 py-2 rounded-lg text-xs font-medium text-slate-700 dark:text-slate-200 bg-slate-100 hover:bg-slate-200 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] disabled:opacity-50 transition-colors"
              >
                Cancel
              </button>
              <button
                type="button"
                disabled={deletingPlaylist}
                onClick={handleConfirmDeletePlaylist}
                className="px-3.5 py-2 rounded-lg text-xs font-semibold text-white bg-rose-600 hover:bg-rose-500 disabled:opacity-50 transition-colors"
              >
                {deletingPlaylist ? 'Deleting...' : 'Delete'}
              </button>
            </div>
          </div>
        </div>
      )}
    </>
  );
}
