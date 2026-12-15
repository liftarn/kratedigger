import { X } from 'lucide-react';
import { formatDuration, formatExactTimestamp } from '../lib/formatters.ts';
import type { TrackRecord } from '../types/music.ts';
import { ArtworkThumb } from './ArtworkThumb.tsx';

interface QueueDrawerProps {
  open: boolean;
  onClose: () => void;
  queue: TrackRecord[];
  currentTrack: TrackRecord | null;
  onSelectTrack: (track: TrackRecord) => void;
}

export function QueueDrawer({
  open,
  onClose,
  queue,
  currentTrack,
  onSelectTrack,
}: QueueDrawerProps) {
  if (!open) return null;

  const currentIndex = currentTrack
    ? queue.findIndex((t) => t.id === currentTrack.id)
    : -1;
  const upNext = currentIndex >= 0 ? queue.slice(currentIndex + 1, currentIndex + 30) : queue.slice(0, 30);

  return (
    <aside className="w-80 shrink-0 border-l border-slate-200/80 dark:border-white/[0.07] bg-slate-50 dark:bg-[#0F111B] flex flex-col overflow-hidden">
      <div className="px-4 py-3.5 border-b border-slate-200/80 dark:border-white/[0.06] flex items-center justify-between">
        <h2 className="font-display text-sm font-semibold text-slate-900 dark:text-white">
          Play Queue
        </h2>
        <button
          type="button"
          onClick={onClose}
          className="p-1 rounded-md text-slate-400 hover:text-slate-800 dark:hover:text-white"
          aria-label="Close Queue"
        >
          <X size={16} />
        </button>
      </div>

      <div className="flex-1 overflow-y-auto p-4 space-y-5">
        {currentTrack && (
          <div>
            <div className="text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500 mb-2">
              Now Playing
            </div>
            <div className="p-3 rounded-xl bg-white dark:bg-[#161829] border border-slate-200 dark:border-white/[0.07] space-y-2.5">
              <div className="flex items-center gap-3">
                <ArtworkThumb
                  coverDataUrl={currentTrack.cover_data_url}
                  seed={`${currentTrack.artist}-${currentTrack.album}`}
                  alt={currentTrack.title}
                  sizeClass="w-11 h-11"
                  iconSize={18}
                />
                <div className="min-w-0">
                  <div className="text-sm font-semibold text-indigo-600 dark:text-indigo-400 truncate">
                    {currentTrack.title}
                  </div>
                  <div className="text-xs text-slate-500 dark:text-slate-400 truncate">
                    {currentTrack.artist}
                  </div>
                </div>
              </div>
              <div className="pt-2 border-t border-slate-100 dark:border-white/[0.06] grid grid-cols-2 gap-y-1 text-[11px]">
                <span className="text-slate-400">Format</span>
                <span className="text-right font-mono-tabular text-slate-700 dark:text-slate-200">
                  {currentTrack.format}
                  {currentTrack.sample_rate
                    ? ` · ${(currentTrack.sample_rate / 1000).toFixed(1)}kHz`
                    : ''}
                </span>
                <span className="text-slate-400">Play Count</span>
                <span className="text-right font-mono-tabular text-slate-700 dark:text-slate-200">
                  {currentTrack.play_count}
                </span>
                <span className="text-slate-400">Last Played</span>
                <span className="text-right font-mono-tabular text-slate-700 dark:text-slate-200 truncate">
                  {formatExactTimestamp(currentTrack.last_played_at)}
                </span>
              </div>
            </div>
          </div>
        )}

        <div>
          <div className="text-[11px] font-semibold tracking-wider text-slate-400 dark:text-slate-500 mb-2">
            Up Next ({upNext.length})
          </div>
          {upNext.length === 0 ? (
            <div className="text-xs text-slate-400 dark:text-slate-500 py-4">
              End of current playlist queue.
            </div>
          ) : (
            <div className="space-y-1">
              {upNext.map((track, idx) => (
                <button
                  key={`${track.id}-${idx}`}
                  type="button"
                  onClick={() => onSelectTrack(track)}
                  className="w-full flex items-center gap-2.5 p-2 rounded-lg hover:bg-slate-200/70 dark:hover:bg-white/[0.05] text-left transition-colors"
                >
                  <ArtworkThumb
                    coverDataUrl={track.cover_data_url}
                    seed={`${track.artist}-${track.album}`}
                    alt={track.title}
                    sizeClass="w-8 h-8"
                    iconSize={14}
                    roundedClass="rounded-md"
                  />
                  <div className="min-w-0 flex-1">
                    <div className="text-xs font-medium text-slate-900 dark:text-slate-100 truncate">
                      {track.title}
                    </div>
                    <div className="text-[11px] text-slate-500 dark:text-slate-400 truncate">
                      {track.artist}
                    </div>
                  </div>
                  <span className="text-[11px] font-mono-tabular text-slate-400 shrink-0">
                    {formatDuration(track.duration_sec)}
                  </span>
                </button>
              ))}
            </div>
          )}
        </div>
      </div>
    </aside>
  );
}
