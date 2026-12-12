import { Disc3 } from 'lucide-react';
import { useState } from 'react';
import { getArtworkGradient } from '../lib/formatters.ts';

interface ArtworkThumbProps {
  coverDataUrl: string | null;
  seed: string;
  alt: string;
  sizeClass?: string;
  iconSize?: number;
  roundedClass?: string;
}

export function ArtworkThumb({
  coverDataUrl,
  seed,
  alt,
  sizeClass = 'w-10 h-10',
  iconSize = 18,
  roundedClass = 'rounded-lg',
}: ArtworkThumbProps) {
  const [imgError, setImgError] = useState(false);
  const gradient = getArtworkGradient(seed);

  if (coverDataUrl && !imgError) {
    return (
      <img
        src={coverDataUrl}
        alt={alt}
        referrerPolicy="no-referrer"
        onError={() => setImgError(true)}
        className={`${sizeClass} ${roundedClass} object-cover shrink-0 border border-slate-200/70 dark:border-white/10`}
      />
    );
  }

  return (
    <div
      className={`${sizeClass} ${roundedClass} bg-gradient-to-br ${gradient} flex items-center justify-center shrink-0 border border-slate-200/60 dark:border-white/10 text-white/85`}
      aria-label={alt}
    >
      <Disc3 size={iconSize} strokeWidth={1.75} />
    </div>
  );
}
