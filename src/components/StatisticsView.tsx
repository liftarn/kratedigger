import { Play } from 'lucide-react';
import {
  formatExactTimestamp,
  formatLastPlayed,
  formatTotalDuration,
} from '../lib/formatters.ts';
import type {
  LibraryStatsSummary,
  StatsPeriod,
  TrackRecord,
} from '../types/music.ts';
import { ArtworkThumb } from './ArtworkThumb.tsx';

interface StatisticsViewProps {
  stats: LibraryStatsSummary | null;
  loading: boolean;
  period: StatsPeriod;
  onPeriodChange: (period: StatsPeriod) => void;
  onPlayTrack: (track: TrackRecord, list: TrackRecord[]) => void;
}

const PERIOD_OPTIONS: Array<{ id: StatsPeriod; label: string }> = [
  { id: 'weekly', label: 'Weekly' },
  { id: 'monthly', label: 'Monthly' },
  { id: 'yearly', label: 'Yearly' },
  { id: 'total', label: 'Total' },
];

export function StatisticsView({
  stats,
  loading,
  period,
  onPeriodChange,
  onPlayTrack,
}: StatisticsViewProps) {
  const periodLabel =
    period === 'weekly'
      ? 'Past 7 Days'
      : period === 'monthly'
        ? 'Past 30 Days'
        : period === 'yearly'
          ? 'Past 12 Months'
          : 'All Time';

  if (loading && !stats) {
    return (
      <div className="flex-1 overflow-y-auto px-6 lg:px-8 py-6">
        <div className="h-8 w-48 rounded bg-slate-200 dark:bg-white/10 animate-pulse mb-6" />
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-4">
          {Array.from({ length: 4 }).map((_, i) => (
            <div
              key={i}
              className="h-24 rounded-xl bg-slate-100 dark:bg-white/[0.04] animate-pulse"
            />
          ))}
        </div>
      </div>
    );
  }

  if (!stats) return null;

  return (
    <div className="flex-1 overflow-y-auto px-6 lg:px-8 py-6 space-y-8">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="font-display text-3xl font-bold tracking-tight text-slate-900 dark:text-white">
            Listening Statistics
          </h1>
          <p className="mt-1.5 text-sm text-slate-500 dark:text-slate-400">
            Play counts, listening history, and top ten charts across your library.
          </p>
        </div>

        {/* Period Tabs */}
        <div
          className="inline-flex items-center gap-1 p-1 rounded-lg bg-slate-100 dark:bg-white/[0.04] border border-slate-200/80 dark:border-white/[0.07]"
          role="tablist"
          aria-label="Top lists timeframe"
        >
          {PERIOD_OPTIONS.map((opt) => {
            const active = period === opt.id;
            return (
              <button
                key={opt.id}
                type="button"
                role="tab"
                aria-selected={active}
                onClick={() => onPeriodChange(opt.id)}
                className={`px-3.5 py-1.5 rounded-md text-xs font-medium transition-colors whitespace-nowrap shrink-0 ${
                  active
                    ? 'bg-white text-slate-900 shadow-xs dark:bg-[#1E2136] dark:text-white'
                    : 'text-slate-500 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
                }`}
              >
                {opt.label}
              </button>
            );
          })}
        </div>
      </div>

      {/* 4-Column Metric Strip */}
      <div className="grid grid-cols-2 lg:grid-cols-4 rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] divide-y lg:divide-y-0 lg:divide-x divide-slate-200 dark:divide-white/[0.07]">
        <div className="p-5">
          <div className="text-xs text-slate-500 dark:text-slate-400">Total Plays</div>
          <div className="mt-1.5 font-display text-3xl font-bold tabular-nums text-slate-900 dark:text-white">
            {stats.total_plays}
          </div>
          <div className="mt-1 text-xs text-slate-400 tabular-nums">
            Across {stats.total_tracks} indexed tracks
          </div>
        </div>

        <div className="p-5">
          <div className="text-xs text-slate-500 dark:text-slate-400">Listening Time</div>
          <div className="mt-1.5 font-display text-3xl font-bold tabular-nums text-slate-900 dark:text-white">
            {formatTotalDuration(stats.total_listening_sec)}
          </div>
          <div className="mt-1 text-xs text-slate-400">Recorded playback duration</div>
        </div>

        <div className="p-5">
          <div className="text-xs text-slate-500 dark:text-slate-400">Never Played</div>
          <div className="mt-1.5 font-display text-3xl font-bold tabular-nums text-slate-900 dark:text-white">
            {stats.never_played_count}
          </div>
          <div className="mt-1 text-xs text-slate-400">Unheard tracks waiting</div>
        </div>

        <div className="p-5">
          <div className="text-xs text-slate-500 dark:text-slate-400">Loved Tracks</div>
          <div className="mt-1.5 font-display text-3xl font-bold tabular-nums text-rose-600 dark:text-rose-400">
            {stats.loved_count}
          </div>
          <div className="mt-1 text-xs text-slate-400">Marked as favorites</div>
        </div>
      </div>

      {/* Top 10 Lists: Artists, Albums, Tracks */}
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-6">
        {/* Top 10 Artists */}
        <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] overflow-hidden">
          <div className="px-5 py-4 border-b border-slate-200 dark:border-white/[0.07] flex items-center justify-between gap-2">
            <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
              Top 10 Artists
            </h2>
            <span className="text-xs text-slate-400 dark:text-slate-500">{periodLabel}</span>
          </div>
          {stats.top_artists.length === 0 ? (
            <div className="p-6 text-sm text-slate-500 dark:text-slate-400">
              No artist plays recorded in this period.
            </div>
          ) : (
            <div className="divide-y divide-slate-100 dark:divide-white/[0.04]">
              {stats.top_artists.map((a, idx) => (
                <div
                  key={a.artist}
                  className="px-5 py-3 flex items-center justify-between gap-3"
                >
                  <div className="flex items-center gap-3 min-w-0">
                    <span className="w-5 text-xs font-mono-tabular text-slate-400 shrink-0">
                      {idx + 1}
                    </span>
                    <div className="min-w-0">
                      <div className="text-sm font-medium text-slate-900 dark:text-white truncate">
                        {a.artist}
                      </div>
                      <div className="text-xs text-slate-500 dark:text-slate-400 tabular-nums">
                        {a.track_count} {a.track_count === 1 ? 'track' : 'tracks'}
                      </div>
                    </div>
                  </div>
                  <span className="text-xs font-mono-tabular font-semibold text-indigo-600 dark:text-indigo-400 shrink-0">
                    {a.play_count} {a.play_count === 1 ? 'play' : 'plays'}
                  </span>
                </div>
              ))}
            </div>
          )}
        </section>

        {/* Top 10 Albums */}
        <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] overflow-hidden">
          <div className="px-5 py-4 border-b border-slate-200 dark:border-white/[0.07] flex items-center justify-between gap-2">
            <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
              Top 10 Albums
            </h2>
            <span className="text-xs text-slate-400 dark:text-slate-500">{periodLabel}</span>
          </div>
          {stats.top_albums.length === 0 ? (
            <div className="p-6 text-sm text-slate-500 dark:text-slate-400">
              No album plays recorded in this period.
            </div>
          ) : (
            <div className="divide-y divide-slate-100 dark:divide-white/[0.04]">
              {stats.top_albums.map((al, idx) => (
                <div
                  key={`${al.album}-${al.artist}`}
                  className="px-5 py-3 flex items-center justify-between gap-3"
                >
                  <div className="flex items-center gap-3 min-w-0">
                    <span className="w-5 text-xs font-mono-tabular text-slate-400 shrink-0">
                      {idx + 1}
                    </span>
                    <ArtworkThumb
                      coverDataUrl={al.cover_data_url}
                      seed={`${al.artist}-${al.album}`}
                      alt={al.album}
                      sizeClass="w-9 h-9"
                      iconSize={15}
                      roundedClass="rounded-md"
                    />
                    <div className="min-w-0">
                      <div className="text-sm font-medium text-slate-900 dark:text-white truncate">
                        {al.album}
                      </div>
                      <div className="text-xs text-slate-500 dark:text-slate-400 truncate">
                        {al.artist}
                      </div>
                    </div>
                  </div>
                  <span className="text-xs font-mono-tabular font-semibold text-indigo-600 dark:text-indigo-400 shrink-0">
                    {al.play_count} {al.play_count === 1 ? 'play' : 'plays'}
                  </span>
                </div>
              ))}
            </div>
          )}
        </section>

        {/* Top 10 Tracks */}
        <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] overflow-hidden">
          <div className="px-5 py-4 border-b border-slate-200 dark:border-white/[0.07] flex items-center justify-between gap-2">
            <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
              Top 10 Tracks
            </h2>
            <span className="text-xs text-slate-400 dark:text-slate-500">{periodLabel}</span>
          </div>
          {stats.top_tracks.length === 0 ? (
            <div className="p-6 text-sm text-slate-500 dark:text-slate-400">
              No track plays recorded in this period.
            </div>
          ) : (
            <div className="divide-y divide-slate-100 dark:divide-white/[0.04]">
              {stats.top_tracks.map((t, idx) => (
                <button
                  key={t.id}
                  type="button"
                  onClick={() => onPlayTrack(t, stats.top_tracks)}
                  className="w-full px-5 py-3 flex items-center justify-between gap-3 hover:bg-slate-50 dark:hover:bg-white/[0.03] text-left transition-colors group"
                >
                  <div className="flex items-center gap-3 min-w-0">
                    <span className="w-5 text-xs font-mono-tabular text-slate-400 shrink-0">
                      {idx + 1}
                    </span>
                    <ArtworkThumb
                      coverDataUrl={t.cover_data_url}
                      seed={`${t.artist}-${t.album}`}
                      alt={t.title}
                      sizeClass="w-9 h-9"
                      iconSize={15}
                      roundedClass="rounded-md"
                    />
                    <div className="min-w-0">
                      <div className="text-sm font-medium text-slate-900 dark:text-white truncate flex items-center gap-1.5">
                        <span className="truncate">{t.title}</span>
                        <Play
                          size={12}
                          className="opacity-0 group-hover:opacity-100 text-indigo-500 shrink-0"
                        />
                      </div>
                      <div className="text-xs text-slate-500 dark:text-slate-400 truncate">
                        {t.artist}
                      </div>
                    </div>
                  </div>
                  <div className="text-right shrink-0">
                    <div className="text-xs font-mono-tabular font-semibold text-indigo-600 dark:text-indigo-400">
                      {t.play_count} {t.play_count === 1 ? 'play' : 'plays'}
                    </div>
                    <div className="text-[11px] font-mono-tabular text-slate-400">
                      {formatLastPlayed(t.last_played_at)}
                    </div>
                  </div>
                </button>
              ))}
            </div>
          )}
        </section>
      </div>

      {/* Recent Play Log */}
      <section className="rounded-2xl bg-white dark:bg-[#151728] border border-slate-200 dark:border-white/[0.08] overflow-hidden">
        <div className="px-5 py-4 border-b border-slate-200 dark:border-white/[0.07]">
          <h2 className="font-display text-base font-semibold text-slate-900 dark:text-white">
            Recent Play Log
          </h2>
        </div>
        {stats.recent_events.length === 0 ? (
          <div className="p-6 text-sm text-slate-500 dark:text-slate-400">
            Completed listens will be logged here with exact timestamps.
          </div>
        ) : (
          <div className="divide-y divide-slate-100 dark:divide-white/[0.04] max-h-80 overflow-y-auto">
            {stats.recent_events.map((ev) => (
              <div
                key={ev.id}
                className="px-5 py-2.5 flex items-center justify-between gap-3 text-xs"
              >
                <div className="min-w-0">
                  <div className="font-medium text-slate-900 dark:text-white truncate">
                    {ev.title}
                  </div>
                  <div className="text-slate-500 dark:text-slate-400 truncate">
                    {ev.artist} · {ev.album}
                  </div>
                </div>
                <div className="font-mono-tabular text-slate-400 shrink-0 text-right">
                  {formatExactTimestamp(ev.played_at)}
                </div>
              </div>
            ))}
          </div>
        )}
      </section>
    </div>
  );
}
