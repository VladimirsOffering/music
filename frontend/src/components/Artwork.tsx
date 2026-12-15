import { useState } from 'react'
import { AudioLines } from 'lucide-react'
import { getGenreTheme } from '../lib/genres'
import type { Track } from '../types'

interface ArtworkProps {
  track: Track
  size?: 'sm' | 'md' | 'lg' | 'xl'
  className?: string
}

export function Artwork({ track, size = 'md', className = '' }: ArtworkProps) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const theme = getGenreTheme(track.genres[0] ?? 'other')
  const showImage = Boolean(track.artworkUrl) && failedUrl !== track.artworkUrl

  return (
    <div
      className={`artwork artwork--${size} ${className}`.trim()}
      style={{ color: theme.accent }}
    >
      {showImage ? (
        <img
          src={track.artworkUrl ?? undefined}
          alt=""
          loading="lazy"
          draggable={false}
          onError={() => setFailedUrl(track.artworkUrl ?? null)}
        />
      ) : (
        <AudioLines className="artwork__fallback" aria-hidden="true" />
      )}
    </div>
  )
}
