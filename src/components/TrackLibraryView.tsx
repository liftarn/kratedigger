import {
  ArrowDown,
  ArrowUp,
  Clock,
  Disc3,
  FolderOpen,
  FolderSync,
  GripVertical,
  Heart,
  ListEnd,
  ListPlus,
  Play,
  RefreshCw,
  Search,
  Shuffle,
  Trash2,
} from 'lucide-react';
import { useState } from 'react';
import type { ScanProgress } from '../lib/directoryHandles.ts';
import {
  formatDuration,
  formatExactTimestamp,
  formatLastPlayed,
  formatTotalDuration,
} from '../lib/formatters.ts';
import type {
  AudioFormat,
  PlaylistRecord,
  SmartPlaylistKey,
  TrackRecord,
} from '../types/music.ts';
import { ArtworkThumb } from './ArtworkThumb.tsx';
import { HeaderArtwork } from './HeaderArtwork.tsx';

export type SortColumn =
  | 'default'
  | 'title'
  | 'artist'
  | 'album'
  | 'format'
  | 'play_count'
  | 'last_played_at'
  | 'duration_sec';

interface TrackLibraryViewProps {
  viewKind: 'library' | 'smart' | 'playlist';
  smartKey?: SmartPlaylistKey;
  playlist?: PlaylistRecord | null;
  tracks: TrackRecord[];
  totalCount?: number;
  totalDurationSec?: number;
  libraryFormats?: AudioFormat[];
  loading: boolean;
  indexedDirectoryName: string;
  lastIndexedAt: string;
  needsFolderRelink: boolean;
  hasSavedHandle: boolean;
  scanning: boolean;
  scanProgress: ScanProgress | null;
  currentTrack: TrackRecord | null;
  isPlaying: boolean;
  searchQuery: string;
  sortColumn: SortColumn;
  sortDirection: 'asc' | 'desc';
  playlists: PlaylistRecord[];
  onSearchChange: (q: string) => void;
  onSortChange: (col: SortColumn) => void;
  onPlayTrack: (track: TrackRecord, list: TrackRecord[]) => void;
  onPlayAll: (shuffle: boolean) => void;
  onToggleLike: (trackId: number) => void;
  onSelectFolder: () => void;
  onResumeSavedFolder: () => void;
  onAddToQueue: (track: TrackRecord) => void;
  onAddTrackToPlaylist: (playlistId: number, trackId: number) => void;
  onRemoveTrackFromPlaylist: (playlistId: number, trackId: number) => void;
  onRemoveTrackFromSmartPlaylist: (smartKey: SmartPlaylistKey, trackId: number) => void;
  onReorderPlaylistTracks: (playlistId: number, trackIds: number[]) => Promise<void> | void;
  onLoadMore?: () => void;
}

function getHeaderMeta(
  viewKind: 'library' | 'smart' | 'playlist',
  smartKey?: SmartPlaylistKey,
  playlist?: PlaylistRecord | null
) {
  if (viewKind === 'smart') {
    switch (smartKey) {
      case 'never_played':
        return {
          kicker: 'Smart Playlist · Live Query',
          title: 'Never Played',
          description:
            'A random selection of 20 unplayed tracks — finished tracks are replaced with new ones automatically.',
          seed: 'smart-never-played',
        };
      case 'newest_tracks':
        return {
          kicker: 'Smart Playlist · Live Query',
          title: 'Newest Tracks',
          description:
            'Up to 20 of the most recently added tracks in your library ordered newest-first.',
          seed: 'smart-newest-tracks',
        };
      case 'random_mix':
        return {
          kicker: 'Smart Playlist · Live Query',
          title: 'Random Mix',
          description:
            'A random selection of 20 tracks from your library — finished tracks are replaced with new ones automatically.',
          seed: 'smart-random-mix',
        };
      case 'forgotten':
        return {
          kicker: 'Smart Playlist · Live Query',
          title: 'Forgotten Tracks',
          description:
            'Up to 20 previously played tracks ordered by longest time since your last listen — listened tracks are replaced with new ones automatically.',
          seed: 'smart-forgotten-tracks',
        };
      case 'recently_played':
        return {
          kicker: 'Smart Playlist · Live Query',
          title: 'Recently Played',
          description:
            'Up to 20 of your most recently played tracks ordered newest-first from the local database.',
          seed: 'smart-recently-played',
        };
      case 'loved':
        return {
          kicker: 'Smart Playlist · Live Query',
          title: 'Loved Tracks',
          description:
            'Tracks marked as loved across your library and synced with scrobbler feedback.',
          seed: 'smart-loved-tracks',
        };
    }
  }
  if (viewKind === 'playlist' && playlist) {
    return {
      kicker: 'User Playlist',
      title: playlist.name,
      description: 'Curated playlist stored in your local SQLite library database.',
      seed: `playlist-${playlist.id}-${playlist.name}`,
    };
  }
  return {
    kicker: 'Local Music Library',
    title: 'All Tracks',
    description: '',
    seed: 'aether-library-root',
  };
}

export function TrackLibraryView({
  viewKind,
  smartKey,
  playlist,
  tracks,
  totalCount,
  totalDurationSec,
  libraryFormats,
  loading,
  indexedDirectoryName,
  lastIndexedAt,
  needsFolderRelink,
  hasSavedHandle,
  scanning,
  scanProgress,
  currentTrack,
  isPlaying,
  searchQuery,
  sortColumn,
  sortDirection,
  playlists,
  onSearchChange,
  onSortChange,
  onPlayTrack,
  onPlayAll,
  onToggleLike,
  onSelectFolder,
  onResumeSavedFolder,
  onAddToQueue,
  onAddTrackToPlaylist,
  onRemoveTrackFromPlaylist,
  onRemoveTrackFromSmartPlaylist,
  onReorderPlaylistTracks,
  onLoadMore,
}: TrackLibraryViewProps) {
  const [playlistMenuTrackId, setPlaylistMenuTrackId] = useState<number | null>(null);
  const [dragTrackIdx, setDragTrackIdx] = useState<number | null>(null);
  const [dragOverTrackIdx, setDragOverTrackIdx] = useState<number | null>(null);

  const canReorderTracks =
    viewKind === 'playlist' && Boolean(playlist) && !searchQuery.trim() && tracks.length > 1;

  const meta = getHeaderMeta(viewKind, smartKey, playlist);
  const effectiveTotalCount =
    viewKind === 'library' && typeof totalCount === 'number' ? totalCount : tracks.length;
  const totalDuration =
    viewKind === 'library' && typeof totalDurationSec === 'number'
      ? totalDurationSec
      : tracks.reduce((acc, t) => acc + (t.duration_sec || 0), 0);
  const formatSet =
    viewKind === 'library' && libraryFormats && libraryFormats.length > 0
      ? libraryFormats
      : Array.from(new Set(tracks.map((t) => t.format)));
  const hasMoreTracks = viewKind === 'library' && tracks.length < effectiveTotalCount;
  const remainingTracks = Math.max(0, effectiveTotalCount - tracks.length);

  const renderSortIcon = (col: SortColumn) => {
    if (sortColumn !== col) return null;
    return sortDirection === 'asc' ? (
      <ArrowUp size={12} className="inline ml-1" />
    ) : (
      <ArrowDown size={12} className="inline ml-1" />
    );
  };

  return (
    <div className="flex-1 overflow-y-auto">
      {/* Atmospheric Header */}
      <div className="px-6 lg:px-8 pt-6 pb-6 bg-gradient-to-b from-indigo-500/[0.08] via-indigo-500/[0.02] to-transparent dark:from-indigo-950/50 dark:via-[#141730]/60 dark:to-transparent">
        <div className="flex flex-col md:flex-row md:items-end gap-6">
          <HeaderArtwork
            viewKind={viewKind}
            tracks={tracks}
            seed={meta.seed}
            alt={meta.title}
          />

          <div className="flex-1 min-w-0">
            <div className="text-xs font-medium text-indigo-600 dark:text-indigo-400 mb-1.5">
              {meta.kicker}
            </div>
            <h1 className="font-display text-3xl sm:text-4xl lg:text-[42px] font-bold tracking-tight text-slate-900 dark:text-white leading-tight text-balance">
              {meta.title}
            </h1>
            {meta.description && (
              <p className="mt-2 text-sm text-slate-600 dark:text-slate-300 max-w-2xl leading-relaxed">
                {meta.description}
              </p>
            )}

            {/* Unboxed Metadata Strip (Library view only) */}
            {viewKind === 'library' && (
              <div className="mt-3 flex flex-wrap items-center gap-x-2.5 gap-y-1 text-xs text-slate-500 dark:text-slate-400">
                <span className="font-medium text-slate-700 dark:text-slate-200">
                  {indexedDirectoryName ? `Folder: ${indexedDirectoryName}` : 'No folder indexed'}
                </span>
                <span aria-hidden="true">·</span>
                <span className="tabular-nums">
                  {effectiveTotalCount.toLocaleString()}{' '}
                  {effectiveTotalCount === 1 ? 'track' : 'tracks'}
                  {hasMoreTracks ? ` (showing ${tracks.length.toLocaleString()})` : ''},{' '}
                  {formatTotalDuration(totalDuration)}
                </span>
                {formatSet.length > 0 && (
                  <>
                    <span aria-hidden="true">·</span>
                    <span className="font-mono-tabular text-indigo-600 dark:text-indigo-400">
                      {formatSet.join(' / ')}
                    </span>
                  </>
                )}
                {lastIndexedAt && (
                  <>
                    <span aria-hidden="true">·</span>
                    <span>Synced {formatLastPlayed(lastIndexedAt)}</span>
                  </>
                )}
              </div>
            )}

            {/* Primary Actions */}
            <div className="mt-5 flex flex-wrap items-center gap-2.5">
              <button
                type="button"
                onClick={() => onPlayAll(false)}
                disabled={tracks.length === 0}
                className="inline-flex items-center gap-2 px-5 py-2.5 rounded-full bg-indigo-600 hover:bg-indigo-500 text-white text-sm font-semibold shadow-sm disabled:opacity-40 transition-colors whitespace-nowrap shrink-0"
              >
                <Play size={16} fill="currentColor" />
                <span>Play</span>
              </button>

              <button
                type="button"
                onClick={() => onPlayAll(true)}
                disabled={tracks.length === 0}
                className="inline-flex items-center gap-2 px-4 py-2.5 rounded-full bg-slate-200/80 hover:bg-slate-200 text-slate-800 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] dark:text-white text-sm font-medium disabled:opacity-40 transition-colors whitespace-nowrap shrink-0"
              >
                <Shuffle size={15} />
                <span>Shuffle</span>
              </button>
            </div>
          </div>
        </div>

        {/* Scan Progress Banner */}
        {scanning && scanProgress && (
          <div className="mt-5 px-4 py-3 rounded-xl bg-white dark:bg-[#161829] border border-indigo-500/30 flex items-center justify-between gap-4">
            <div className="flex items-center gap-3 min-w-0">
              <RefreshCw size={16} className="text-indigo-500 animate-spin shrink-0" />
              <div className="text-xs text-slate-700 dark:text-slate-200 truncate">
                {scanProgress.phase === 'walking' &&
                  (scanProgress.addedSoFar && scanProgress.addedSoFar > 0
                    ? `Scanning folder (${scanProgress.addedSoFar} tracks added — ready to play)... ${scanProgress.currentFile ?? ''}`
                    : `Scanning folder (${scanProgress.processed} checked)... ${scanProgress.currentFile ?? ''}`)}
                {scanProgress.phase === 'parsing' &&
                  (scanProgress.addedSoFar && scanProgress.addedSoFar > 0
                    ? `Scanning library (${scanProgress.addedSoFar} tracks added — ready to play): ${scanProgress.currentFile ?? ''}`
                    : `Reading audio metadata: ${scanProgress.currentFile ?? ''}`)}
                {scanProgress.phase === 'syncing' && 'Finalizing library sync...'}
              </div>
            </div>
            {scanProgress.total > 0 && (
              <span className="text-xs font-mono-tabular text-indigo-600 dark:text-indigo-400 shrink-0">
                {Math.min(100, Math.round((scanProgress.processed / scanProgress.total) * 100))}%
              </span>
            )}
          </div>
        )}

        {/* Startup Folder Re-link Banner when browser needs permission to read files */}
        {!scanning && needsFolderRelink && indexedDirectoryName && (
          <div className="mt-5 px-4 py-3 rounded-xl bg-amber-500/10 border border-amber-500/25 flex flex-wrap items-center justify-between gap-3">
            <div className="text-xs text-amber-900 dark:text-amber-200">
              <span className="font-semibold">Folder access needed for playback & startup sync:</span>{' '}
              Reconnect <span className="font-mono-tabular">{indexedDirectoryName}</span> to stream
              local audio files and check for new or modified tracks.
            </div>
            <button
              type="button"
              onClick={hasSavedHandle ? onResumeSavedFolder : onSelectFolder}
              className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-lg bg-amber-600 hover:bg-amber-500 text-white text-xs font-semibold transition-colors whitespace-nowrap shrink-0"
            >
              <FolderSync size={14} />
              <span>{hasSavedHandle ? 'Resume & Check Changes' : 'Reconnect Folder'}</span>
            </button>
          </div>
        )}
      </div>

      {/* Search Toolbar */}
      <div className="px-6 lg:px-8 py-3 border-y border-slate-200/70 dark:border-white/[0.06] flex flex-wrap items-center justify-between gap-3">
        <div className="relative flex-1 min-w-[220px] max-w-sm">
          <Search
            size={15}
            className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-400 pointer-events-none"
          />
          <input
            type="text"
            value={searchQuery}
            onChange={(e) => onSearchChange(e.target.value)}
            placeholder="Filter by title, artist, or album..."
            className="w-full pl-9 pr-3 py-1.5 text-sm rounded-lg bg-slate-100 dark:bg-white/[0.05] border border-slate-200 dark:border-white/[0.08] text-slate-900 dark:text-white placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-indigo-500"
          />
        </div>
      </div>

      {/* Track Table / Empty State */}
      <div className="px-4 lg:px-8 pb-8">
        {loading ? (
          <div className="py-12 space-y-2.5">
            {Array.from({ length: 6 }).map((_, i) => (
              <div
                key={i}
                className="h-12 rounded-lg bg-slate-100 dark:bg-white/[0.04] animate-pulse"
              />
            ))}
          </div>
        ) : tracks.length === 0 && !scanning ? (
          <div className="my-12 max-w-lg mx-auto text-center px-6 py-10 rounded-2xl bg-slate-50 dark:bg-white/[0.03] border border-slate-200/80 dark:border-white/[0.07]">
            <div className="w-12 h-12 rounded-xl bg-indigo-500/12 text-indigo-600 dark:text-indigo-400 flex items-center justify-center mx-auto mb-4">
              <Disc3 size={24} />
            </div>
            <h2 className="font-display text-lg font-semibold text-slate-900 dark:text-white">
              {indexedDirectoryName
                ? 'No matching tracks in this view'
                : 'Select your music directory'}
            </h2>
            <p className="mt-1.5 text-sm text-slate-500 dark:text-slate-400 leading-relaxed">
              {indexedDirectoryName
                ? 'Try clearing your search filter or scanning your folder for new audio files.'
                : 'Choose a folder containing MP3, FLAC, OGG, or WAV files. Kratedigger will index tags locally, track play counts, and check for folder updates automatically.'}
            </p>
            {!indexedDirectoryName && (
              <button
                type="button"
                onClick={onSelectFolder}
                className="mt-5 inline-flex items-center gap-2 px-5 py-2.5 rounded-full bg-indigo-600 hover:bg-indigo-500 text-white text-sm font-semibold transition-colors"
              >
                <FolderOpen size={16} />
                <span>Select Music Directory</span>
              </button>
            )}
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="border-b border-slate-200/80 dark:border-white/[0.07] text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500">
                  <th className="py-3 pl-3 pr-2 w-10 text-center">#</th>
                  <th className="py-3 px-2">
                    <button
                      type="button"
                      onClick={() => onSortChange('title')}
                      className="hover:text-slate-700 dark:hover:text-slate-300 uppercase"
                    >
                      Title{renderSortIcon('title')}
                    </button>
                  </th>
                  <th className="py-3 px-2 hidden md:table-cell">
                    <button
                      type="button"
                      onClick={() => onSortChange('artist')}
                      className="hover:text-slate-700 dark:hover:text-slate-300 uppercase"
                    >
                      Artist{renderSortIcon('artist')}
                    </button>
                  </th>
                  <th className="py-3 px-2 hidden lg:table-cell">
                    <button
                      type="button"
                      onClick={() => onSortChange('album')}
                      className="hover:text-slate-700 dark:hover:text-slate-300 uppercase"
                    >
                      Album{renderSortIcon('album')}
                    </button>
                  </th>
                  <th className="py-3 px-2 hidden sm:table-cell w-16">
                    <button
                      type="button"
                      onClick={() => onSortChange('format')}
                      className="hover:text-slate-700 dark:hover:text-slate-300 uppercase"
                    >
                      Fmt{renderSortIcon('format')}
                    </button>
                  </th>
                  <th className="py-3 px-2 w-16 text-right">
                    <button
                      type="button"
                      onClick={() => onSortChange('play_count')}
                      className="hover:text-slate-700 dark:hover:text-slate-300 uppercase"
                    >
                      Plays{renderSortIcon('play_count')}
                    </button>
                  </th>
                  <th className="py-3 px-2 hidden xl:table-cell w-28 text-right">
                    <button
                      type="button"
                      onClick={() => onSortChange('last_played_at')}
                      className="hover:text-slate-700 dark:hover:text-slate-300 uppercase"
                    >
                      Last Played{renderSortIcon('last_played_at')}
                    </button>
                  </th>
                  <th className="py-3 px-2 w-10 text-center" aria-label="Loved" />
                  <th className="py-3 pl-2 pr-3 w-16 text-right">
                    <button
                      type="button"
                      onClick={() => onSortChange('duration_sec')}
                      className="inline-flex items-center justify-end hover:text-slate-700 dark:hover:text-slate-300"
                      title="Duration"
                      aria-label="Sort by duration"
                    >
                      <Clock size={14} />
                      {renderSortIcon('duration_sec')}
                    </button>
                  </th>
                  <th className="py-3 pr-2 w-24 text-right" aria-label="Track actions" />
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-white/[0.04]">
                {tracks.map((track, idx) => {
                  const isCurrent = currentTrack?.id === track.id;
                  const isDragging = dragTrackIdx === idx;
                  const isDropTarget =
                    canReorderTracks &&
                    dragOverTrackIdx === idx &&
                    dragTrackIdx !== null &&
                    dragTrackIdx !== idx;
                  const dropRowClass = isDropTarget
                    ? dragTrackIdx < idx
                      ? 'border-b-2 border-b-indigo-500 bg-indigo-500/[0.08]'
                      : 'border-t-2 border-t-indigo-500 bg-indigo-500/[0.08]'
                    : '';

                  return (
                    <tr
                      key={track.id}
                      draggable={canReorderTracks}
                      onDragStart={(e) => {
                        if (!canReorderTracks) return;
                        setDragTrackIdx(idx);
                        e.dataTransfer.effectAllowed = 'move';
                        e.dataTransfer.setData('text/plain', String(idx));
                      }}
                      onDragOver={(e) => {
                        if (!canReorderTracks || dragTrackIdx === null) return;
                        e.preventDefault();
                        e.dataTransfer.dropEffect = 'move';
                        if (dragOverTrackIdx !== idx) {
                          setDragOverTrackIdx(idx);
                        }
                      }}
                      onDrop={(e) => {
                        if (!canReorderTracks || !playlist) return;
                        e.preventDefault();
                        const raw = e.dataTransfer.getData('text/plain');
                        const from = dragTrackIdx ?? (raw !== '' ? Number(raw) : -1);
                        if (
                          Number.isInteger(from) &&
                          from >= 0 &&
                          from < tracks.length &&
                          from !== idx
                        ) {
                          const next = [...tracks];
                          const [moved] = next.splice(from, 1);
                          next.splice(idx, 0, moved);
                          void onReorderPlaylistTracks(
                            playlist.id,
                            next.map((item) => item.id)
                          );
                        }
                        setDragTrackIdx(null);
                        setDragOverTrackIdx(null);
                      }}
                      onDragEnd={() => {
                        setDragTrackIdx(null);
                        setDragOverTrackIdx(null);
                      }}
                      onDoubleClick={() => onPlayTrack(track, tracks)}
                      className={`group transition-colors duration-150 cursor-pointer ${
                        isCurrent
                          ? 'bg-indigo-500/[0.08] dark:bg-white/[0.06]'
                          : 'hover:bg-slate-100/80 dark:hover:bg-white/[0.04]'
                      } ${dropRowClass} ${isDragging ? 'opacity-45' : ''}`}
                    >
                      <td className="py-2.5 pl-3 pr-2 text-center font-mono-tabular text-xs text-slate-400 dark:text-slate-500">
                        <div className="inline-flex items-center justify-center gap-1">
                          {canReorderTracks && (
                            <span
                              className="opacity-0 group-hover:opacity-80 text-slate-400 cursor-grab active:cursor-grabbing"
                              title="Drag to reorder"
                            >
                              <GripVertical size={12} />
                            </span>
                          )}
                          {isCurrent && isPlaying ? (
                            <div className="inline-flex items-end gap-0.5 h-3.5" aria-label="Playing">
                              <span className="w-0.5 h-full bg-indigo-500 eq-bar-1" />
                              <span className="w-0.5 h-full bg-indigo-500 eq-bar-2" />
                              <span className="w-0.5 h-full bg-indigo-500 eq-bar-3" />
                            </div>
                          ) : (
                            <>
                              <span className="group-hover:hidden">{idx + 1}</span>
                              <button
                                type="button"
                                onClick={(e) => {
                                  e.stopPropagation();
                                  onPlayTrack(track, tracks);
                                }}
                                className="hidden group-hover:inline-flex text-slate-700 dark:text-white"
                                aria-label={`Play ${track.title}`}
                              >
                                <Play size={13} fill="currentColor" />
                              </button>
                            </>
                          )}
                        </div>
                      </td>

                      <td className="py-2.5 px-2 min-w-[200px]">
                        <div className="flex items-center gap-3 min-w-0">
                          <ArtworkThumb
                            coverDataUrl={track.cover_data_url}
                            seed={`${track.artist}-${track.album}`}
                            alt={track.title}
                            sizeClass="w-9 h-9"
                            iconSize={16}
                            roundedClass="rounded-md"
                          />
                          <div className="min-w-0">
                            <div
                              className={`text-[13.5px] font-medium truncate ${
                                isCurrent
                                  ? 'text-indigo-600 dark:text-indigo-400'
                                  : 'text-slate-900 dark:text-white'
                              }`}
                            >
                              {track.title}
                            </div>
                            <div className="text-xs text-slate-500 dark:text-slate-400 truncate md:hidden">
                              {track.artist}
                            </div>
                          </div>
                        </div>
                      </td>

                      <td className="py-2.5 px-2 hidden md:table-cell text-[13px] text-slate-600 dark:text-slate-300 max-w-[180px] truncate">
                        {track.artist}
                      </td>

                      <td className="py-2.5 px-2 hidden lg:table-cell text-[13px] text-slate-500 dark:text-slate-400 max-w-[200px] truncate">
                        {track.album}
                      </td>

                      <td className="py-2.5 px-2 hidden sm:table-cell font-mono-tabular text-[11px] text-slate-500 dark:text-slate-400">
                        {track.format}
                      </td>

                      <td className="py-2.5 px-2 text-right font-mono-tabular text-xs text-slate-600 dark:text-slate-300">
                        {track.play_count}
                      </td>

                      <td
                        className="py-2.5 px-2 hidden xl:table-cell text-right font-mono-tabular text-xs text-slate-500 dark:text-slate-400 whitespace-nowrap"
                        title={formatExactTimestamp(track.last_played_at)}
                      >
                        {formatLastPlayed(track.last_played_at)}
                      </td>

                      <td className="py-2.5 px-2 text-center">
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            onToggleLike(track.id);
                          }}
                          className={`p-1 rounded-full transition-colors ${
                            track.is_liked
                              ? 'text-rose-500'
                              : 'opacity-0 group-hover:opacity-100 text-slate-400 hover:text-rose-500'
                          }`}
                          aria-label={track.is_liked ? 'Unlove track' : 'Love track'}
                        >
                          <Heart
                            size={14}
                            fill={track.is_liked ? 'currentColor' : 'none'}
                          />
                        </button>
                      </td>

                      <td className="py-2.5 pl-2 pr-3 text-right font-mono-tabular text-xs text-slate-500 dark:text-slate-400">
                        {formatDuration(track.duration_sec)}
                      </td>

                      <td className="py-2.5 pr-2 relative">
                        <div className="flex items-center justify-end gap-0.5">
                          <button
                            type="button"
                            onClick={(e) => {
                              e.stopPropagation();
                              onAddToQueue(track);
                            }}
                            className="opacity-0 group-hover:opacity-100 focus:opacity-100 p-1 rounded text-slate-400 hover:text-indigo-600 dark:hover:text-indigo-400 transition-opacity"
                            title="Add to queue"
                            aria-label={`Add ${track.title} to queue`}
                          >
                            <ListEnd size={14} />
                          </button>

                          {viewKind !== 'playlist' && playlists.length > 0 && (
                            <div className="relative">
                              <button
                                type="button"
                                onClick={(e) => {
                                  e.stopPropagation();
                                  setPlaylistMenuTrackId(
                                    playlistMenuTrackId === track.id ? null : track.id
                                  );
                                }}
                                className={`p-1 rounded text-slate-400 hover:text-slate-900 dark:hover:text-white transition-opacity ${
                                  playlistMenuTrackId === track.id
                                    ? 'opacity-100 text-slate-900 dark:text-white'
                                    : 'opacity-0 group-hover:opacity-100 focus:opacity-100'
                                }`}
                                title="Add to playlist"
                                aria-label="Add to playlist"
                              >
                                <ListPlus size={14} />
                              </button>
                              {playlistMenuTrackId === track.id && (
                                <div
                                  onClick={(e) => e.stopPropagation()}
                                  className="absolute right-0 top-7 z-30 w-44 py-1 rounded-lg bg-white dark:bg-[#1B1E33] border border-slate-200 dark:border-white/10 shadow-xl"
                                >
                                  <div className="px-3 py-1 text-[10px] font-semibold uppercase tracking-wider text-slate-400">
                                    Add to Playlist
                                  </div>
                                  {playlists.map((pl) => (
                                    <button
                                      key={pl.id}
                                      type="button"
                                      onClick={() => {
                                        onAddTrackToPlaylist(pl.id, track.id);
                                        setPlaylistMenuTrackId(null);
                                      }}
                                      className="w-full text-left px-3 py-1.5 text-xs text-slate-700 dark:text-slate-200 hover:bg-slate-100 dark:hover:bg-white/[0.06] truncate"
                                    >
                                      {pl.name}
                                    </button>
                                  ))}
                                </div>
                              )}
                            </div>
                          )}

                          {viewKind === 'playlist' && playlist && (
                            <button
                              type="button"
                              onClick={(e) => {
                                e.stopPropagation();
                                onRemoveTrackFromPlaylist(playlist.id, track.id);
                              }}
                              className="opacity-0 group-hover:opacity-100 focus:opacity-100 p-1 rounded text-slate-400 hover:text-rose-500 transition-opacity"
                              title="Remove from playlist"
                              aria-label="Remove from playlist"
                            >
                              <Trash2 size={14} />
                            </button>
                          )}

                          {viewKind === 'smart' && smartKey && (
                            <button
                              type="button"
                              onClick={(e) => {
                                e.stopPropagation();
                                onRemoveTrackFromSmartPlaylist(smartKey, track.id);
                              }}
                              className="opacity-0 group-hover:opacity-100 focus:opacity-100 p-1 rounded text-slate-400 hover:text-rose-500 transition-opacity"
                              title="Remove from smart playlist"
                              aria-label="Remove from smart playlist"
                            >
                              <Trash2 size={14} />
                            </button>
                          )}
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>

            {viewKind === 'library' && effectiveTotalCount > 0 && (
              <div className="mt-4 pt-3 border-t border-slate-200/70 dark:border-white/[0.06] flex flex-wrap items-center justify-between gap-3">
                <span className="text-xs text-slate-500 dark:text-slate-400 tabular-nums">
                  Showing {tracks.length.toLocaleString()} of{' '}
                  {effectiveTotalCount.toLocaleString()} tracks
                </span>
                {hasMoreTracks && onLoadMore && (
                  <button
                    type="button"
                    onClick={onLoadMore}
                    className="inline-flex items-center gap-1.5 px-4 py-1.5 rounded-lg bg-slate-200/80 hover:bg-slate-200 text-slate-800 dark:bg-white/[0.08] dark:hover:bg-white/[0.14] dark:text-white text-xs font-medium transition-colors whitespace-nowrap shrink-0"
                  >
                    Load {Math.min(200, remainingTracks).toLocaleString()} more
                  </button>
                )}
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
