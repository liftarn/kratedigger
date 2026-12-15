import {
  CheckCircle2,
  Heart,
  ListMusic,
  Pause,
  Play,
  Repeat,
  Repeat1,
  Shuffle,
  SkipBack,
  SkipForward,
  Volume2,
  VolumeX,
} from 'lucide-react';
import { formatDuration } from '../lib/formatters.ts';
import type { TrackRecord } from '../types/music.ts';
import { ArtworkThumb } from './ArtworkThumb.tsx';

interface TransportBarProps {
  currentTrack: TrackRecord | null;
  canPlay: boolean;
  isPlaying: boolean;
  currentTime: number;
  duration: number;
  volume: number;
  isMuted: boolean;
  shuffle: boolean;
  repeatMode: 'off' | 'all' | 'one';
  scrobbledThisPlay: boolean;
  scrobbleProgressPct: number;
  queueOpen: boolean;
  onTogglePlay: () => void;
  onPrev: () => void;
  onNext: () => void;
  onSeek: (seconds: number) => void;
  onVolumeChange: (volume: number) => void;
  onToggleMute: () => void;
  onToggleShuffle: () => void;
  onCycleRepeat: () => void;
  onToggleLike: (trackId: number) => void;
  onToggleQueue: () => void;
}

export function TransportBar({
  currentTrack,
  canPlay,
  isPlaying,
  currentTime,
  duration,
  volume,
  isMuted,
  shuffle,
  repeatMode,
  scrobbledThisPlay,
  scrobbleProgressPct,
  queueOpen,
  onTogglePlay,
  onPrev,
  onNext,
  onSeek,
  onVolumeChange,
  onToggleMute,
  onToggleShuffle,
  onCycleRepeat,
  onToggleLike,
  onToggleQueue,
}: TransportBarProps) {
  const safeDuration = duration > 0 ? duration : currentTrack?.duration_sec ?? 0;
  const progressRatio = safeDuration > 0 ? Math.min(100, (currentTime / safeDuration) * 100) : 0;

  return (
    <footer className="h-[82px] shrink-0 bg-white/95 dark:bg-[#0D0E15]/95 backdrop-blur-md border-t border-slate-200/80 dark:border-white/[0.08] px-4 lg:px-6 flex items-center justify-between gap-4 z-20">
      {/* Left: Now Playing Info */}
      <div className="flex items-center gap-3 min-w-0 w-[260px] lg:w-[300px]">
        {currentTrack ? (
          <>
            <ArtworkThumb
              coverDataUrl={currentTrack.cover_data_url}
              seed={`${currentTrack.artist}-${currentTrack.album}`}
              alt={`${currentTrack.title} cover art`}
              sizeClass="w-12 h-12"
              iconSize={20}
              roundedClass="rounded-lg"
            />
            <div className="min-w-0 flex-1">
              <div className="text-[13.5px] font-semibold text-slate-900 dark:text-white truncate">
                {currentTrack.title}
              </div>
              <div className="text-xs text-slate-500 dark:text-slate-400 truncate">
                {currentTrack.artist}
              </div>
            </div>
            <button
              type="button"
              onClick={() => onToggleLike(currentTrack.id)}
              className={`p-1.5 rounded-full transition-colors shrink-0 ${
                currentTrack.is_liked
                  ? 'text-rose-500 hover:text-rose-400'
                  : 'text-slate-400 hover:text-slate-700 dark:hover:text-slate-200'
              }`}
              title={currentTrack.is_liked ? 'Remove from Loved Tracks' : 'Love track'}
              aria-label="Toggle Loved"
            >
              <Heart
                size={16}
                fill={currentTrack.is_liked ? 'currentColor' : 'none'}
              />
            </button>
          </>
        ) : (
          <div className="flex items-center gap-3 text-slate-400 dark:text-slate-500">
            <div className="w-12 h-12 rounded-lg bg-slate-100 dark:bg-white/[0.04] border border-slate-200 dark:border-white/[0.06]" />
            <div className="text-xs">No track loaded</div>
          </div>
        )}
      </div>

      {/* Center: Transport Controls + Progress Scrubber */}
      <div className="flex-1 max-w-2xl flex flex-col items-center gap-1.5 min-w-0">
        <div className="flex items-center gap-4">
          <button
            type="button"
            onClick={onToggleShuffle}
            className={`p-1.5 rounded-md transition-colors ${
              shuffle
                ? 'text-indigo-600 dark:text-indigo-400'
                : 'text-slate-400 hover:text-slate-800 dark:hover:text-slate-200'
            }`}
            title="Shuffle"
            aria-label="Toggle Shuffle"
          >
            <Shuffle size={16} />
          </button>

          <button
            type="button"
            onClick={onPrev}
            disabled={!currentTrack}
            className="p-1.5 rounded-md text-slate-600 dark:text-slate-300 hover:text-slate-950 dark:hover:text-white disabled:opacity-35 transition-colors"
            title="Previous Track"
            aria-label="Previous Track"
          >
            <SkipBack size={18} fill="currentColor" />
          </button>

          <button
            type="button"
            onClick={onTogglePlay}
            disabled={!canPlay}
            className="w-9 h-9 rounded-full bg-slate-900 dark:bg-white text-white dark:text-slate-950 flex items-center justify-center hover:scale-105 active:scale-95 disabled:opacity-35 transition-transform shadow-sm"
            title={isPlaying ? 'Pause' : 'Play'}
            aria-label={isPlaying ? 'Pause' : 'Play'}
          >
            {isPlaying ? (
              <Pause size={17} fill="currentColor" />
            ) : (
              <Play size={17} fill="currentColor" className="ml-0.5" />
            )}
          </button>

          <button
            type="button"
            onClick={onNext}
            disabled={!currentTrack}
            className="p-1.5 rounded-md text-slate-600 dark:text-slate-300 hover:text-slate-950 dark:hover:text-white disabled:opacity-35 transition-colors"
            title="Next Track"
            aria-label="Next Track"
          >
            <SkipForward size={18} fill="currentColor" />
          </button>

          <button
            type="button"
            onClick={onCycleRepeat}
            className={`p-1.5 rounded-md transition-colors ${
              repeatMode !== 'off'
                ? 'text-indigo-600 dark:text-indigo-400'
                : 'text-slate-400 hover:text-slate-800 dark:hover:text-slate-200'
            }`}
            title={`Repeat: ${repeatMode}`}
            aria-label="Cycle Repeat Mode"
          >
            {repeatMode === 'one' ? <Repeat1 size={16} /> : <Repeat size={16} />}
          </button>
        </div>

        {/* Progress Scrubber */}
        <div className="w-full flex items-center gap-2.5">
          <span className="text-[11px] font-mono-tabular text-slate-500 dark:text-slate-400 w-10 text-right shrink-0">
            {formatDuration(currentTime)}
          </span>
          <div className="relative flex-1 h-4 flex items-center group">
            <div className="w-full h-1 rounded-full bg-slate-200 dark:bg-white/10 overflow-hidden">
              <div
                className="h-full bg-indigo-600 dark:bg-indigo-500 transition-[width] duration-100"
                style={{ width: `${progressRatio}%` }}
              />
            </div>
            <input
              type="range"
              min={0}
              max={safeDuration > 0 ? safeDuration : 100}
              step={0.25}
              value={Math.min(currentTime, safeDuration || 100)}
              disabled={!currentTrack || safeDuration <= 0}
              onChange={(e) => onSeek(Number(e.target.value))}
              aria-label="Seek audio position"
              className="absolute inset-0 w-full h-full opacity-0 cursor-pointer disabled:cursor-default"
            />
          </div>
          <span className="text-[11px] font-mono-tabular text-slate-500 dark:text-slate-400 w-10 shrink-0">
            {formatDuration(safeDuration)}
          </span>
        </div>
      </div>

      {/* Right: Scrobble Status, Queue & Volume */}
      <div className="hidden sm:flex items-center justify-end gap-3 w-[240px] lg:w-[280px]">
        {currentTrack && (
          <div
            className="hidden xl:flex items-center gap-1.5 text-[11px] font-mono-tabular text-slate-500 dark:text-slate-400 whitespace-nowrap"
            title="Play count and scrobble threshold progress"
          >
            {scrobbledThisPlay ? (
              <span className="flex items-center gap-1 text-emerald-600 dark:text-emerald-400">
                <CheckCircle2 size={13} />
                <span>Recorded</span>
              </span>
            ) : (
              <span>Scrobble {Math.min(100, Math.round(scrobbleProgressPct))}%</span>
            )}
          </div>
        )}

        <button
          type="button"
          onClick={onToggleQueue}
          className={`p-2 rounded-lg transition-colors ${
            queueOpen
              ? 'bg-indigo-600/12 text-indigo-600 dark:bg-white/10 dark:text-indigo-400'
              : 'text-slate-500 hover:text-slate-900 dark:text-slate-400 dark:hover:text-white'
          }`}
          title="Play Queue"
          aria-label="Toggle Play Queue"
        >
          <ListMusic size={17} />
        </button>

        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={onToggleMute}
            className="p-1.5 text-slate-500 hover:text-slate-900 dark:text-slate-400 dark:hover:text-white transition-colors"
            title={isMuted ? 'Unmute' : 'Mute'}
            aria-label={isMuted ? 'Unmute' : 'Mute'}
          >
            {isMuted || volume === 0 ? <VolumeX size={17} /> : <Volume2 size={17} />}
          </button>
          <div className="relative w-20 h-4 flex items-center">
            <div className="w-full h-1 rounded-full bg-slate-200 dark:bg-white/15 overflow-hidden">
              <div
                className="h-full bg-slate-700 dark:bg-white"
                style={{ width: `${(isMuted ? 0 : volume) * 100}%` }}
              />
            </div>
            <input
              type="range"
              min={0}
              max={1}
              step={0.02}
              value={isMuted ? 0 : volume}
              onChange={(e) => onVolumeChange(Number(e.target.value))}
              aria-label="Volume"
              className="absolute inset-0 w-full h-full opacity-0 cursor-pointer"
            />
          </div>
        </div>
      </div>
    </footer>
  );
}
