import { useMemo, useState } from 'react';
import { getArtworkGradient } from '../lib/formatters.ts';
import type { TrackRecord } from '../types/music.ts';
import { KratediggerIcon } from './KratediggerIcon.tsx';

interface HeaderArtworkProps {
  viewKind: 'library' | 'smart' | 'playlist';
  tracks: TrackRecord[];
  seed: string;
  alt: string;
}

export function HeaderArtwork({
  viewKind,
  tracks,
  seed,
  alt,
}: HeaderArtworkProps) {
  const [brokenUrls, setBrokenUrls] = useState<Record<string, true>>({});
  const gradient = getArtworkGradient(seed);

  const covers = useMemo(() => {
    if (viewKind === 'library') return [];
    return tracks
      .slice(0, 4)
      .map((t) => t.cover_data_url)
      .filter((c): c is string => Boolean(c))
      .filter((c) => !brokenUrls[c]);
  }, [viewKind, tracks, brokenUrls]);

  const handleImgError = (url: string) => {
    setBrokenUrls((prev) => (prev[url] ? prev : { ...prev, [url]: true }));
  };

  if (viewKind === 'library' || covers.length === 0) {
    return (
      <div
        className={`w-36 h-36 sm:w-44 sm:h-44 rounded-2xl shadow-lg bg-gradient-to-br ${gradient} flex items-center justify-center shrink-0 border border-slate-200/60 dark:border-white/10 text-white/90`}
        aria-label={alt}
      >
        <KratediggerIcon className="w-16 h-16 sm:w-20 sm:h-20" />
      </div>
    );
  }

  if (covers.length === 1) {
    return (
      <div className="w-36 h-36 sm:w-44 sm:h-44 rounded-2xl shadow-lg overflow-hidden shrink-0 border border-slate-200/70 dark:border-white/10">
        <img
          src={covers[0]}
          alt={alt}
          referrerPolicy="no-referrer"
          onError={() => handleImgError(covers[0])}
          className="w-full h-full object-cover"
        />
      </div>
    );
  }

  if (covers.length === 2) {
    return (
      <div className="w-36 h-36 sm:w-44 sm:h-44 rounded-2xl shadow-lg overflow-hidden shrink-0 border border-slate-200/70 dark:border-white/10 grid grid-cols-2 gap-px bg-slate-200/60 dark:bg-black/40">
        {covers.map((src, idx) => (
          <img
            key={`${idx}-${src.slice(0, 32)}`}
            src={src}
            alt={`${alt} cover ${idx + 1}`}
            referrerPolicy="no-referrer"
            onError={() => handleImgError(src)}
            className="w-full h-full object-cover min-w-0 min-h-0"
          />
        ))}
      </div>
    );
  }

  if (covers.length === 3) {
    return (
      <div className="w-36 h-36 sm:w-44 sm:h-44 rounded-2xl shadow-lg overflow-hidden shrink-0 border border-slate-200/70 dark:border-white/10 grid grid-cols-2 grid-rows-2 gap-px bg-slate-200/60 dark:bg-black/40">
        <img
          src={covers[0]}
          alt={`${alt} cover 1`}
          referrerPolicy="no-referrer"
          onError={() => handleImgError(covers[0])}
          className="w-full h-full object-cover row-span-2 min-w-0 min-h-0"
        />
        <img
          src={covers[1]}
          alt={`${alt} cover 2`}
          referrerPolicy="no-referrer"
          onError={() => handleImgError(covers[1])}
          className="w-full h-full object-cover min-w-0 min-h-0"
        />
        <img
          src={covers[2]}
          alt={`${alt} cover 3`}
          referrerPolicy="no-referrer"
          onError={() => handleImgError(covers[2])}
          className="w-full h-full object-cover min-w-0 min-h-0"
        />
      </div>
    );
  }

  return (
    <div className="w-36 h-36 sm:w-44 sm:h-44 rounded-2xl shadow-lg overflow-hidden shrink-0 border border-slate-200/70 dark:border-white/10 grid grid-cols-2 grid-rows-2 gap-px bg-slate-200/60 dark:bg-black/40">
      {covers.slice(0, 4).map((src, idx) => (
        <img
          key={`${idx}-${src.slice(0, 32)}`}
          src={src}
          alt={`${alt} cover ${idx + 1}`}
          referrerPolicy="no-referrer"
          onError={() => handleImgError(src)}
          className="w-full h-full object-cover min-w-0 min-h-0"
        />
      ))}
    </div>
  );
}
