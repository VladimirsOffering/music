import { EyeOff, LoaderCircle, Play, RotateCcw, ThumbsDown, ThumbsUp } from 'lucide-react'
import { useFeedbackControl } from '../hooks/useFeedbackControl'
import { formatDuration } from '../lib/format'
import { genreLabel } from '../lib/genres'
import { usePlayerStore } from '../store/player'
import type { Track } from '../types'
import { Artwork } from './Artwork'
import { Equalizer } from './Equalizer'
import { SourceBadge } from './SourceBadge'

interface TrackRowProps {
  track: Track
  index: number
  variant?: 'default' | 'hidden'
  onPlay: (track: Track) => void
}

export function TrackRow({ track, index, variant = 'default', onPlay }: TrackRowProps) {
  const isCurrent = usePlayerStore((state) => state.queue[state.currentIndex]?.id === track.id)
  const isPlaying = usePlayerStore((state) => state.isPlaying)
  const isLoading = usePlayerStore((state) => state.isLoading)
  const { feedback, isPending, toggleLike, toggleDislike, setFeedback } = useFeedbackControl(
    track.id,
    track.feedback,
  )

  const hidden = variant === 'hidden'
  const currentPlaying = isCurrent && isPlaying
  const currentLoading = isCurrent && isLoading
  const genrePills = track.genres.slice(0, 2)

  const details = (
    <>
      <Artwork track={track} size="sm" />
      <div className="track-row__info">
        <div className="track-row__title">{track.title}</div>
        <div className="track-row__sub">
          <span className="track-row__artist">{track.artist}</span>
          <span className="track-row__dot" aria-hidden="true">
            ·
          </span>
          <SourceBadge source={track.source} />
        </div>
      </div>
      <div className="track-row__genres">
        {genrePills.map((genre) => (
          <span key={genre} className="pill pill--sm">
            {genreLabel(genre)}
          </span>
        ))}
      </div>
      <span className="track-row__duration">{formatDuration(track.durationSeconds)}</span>
    </>
  )

  return (
    <div className={`track-row ${isCurrent ? 'is-current' : ''} ${hidden ? 'track-row--hidden' : ''}`}>
      {hidden ? (
        <div className="track-row__main track-row__main--static">
          <div className="track-row__index">
            <EyeOff size={15} aria-hidden="true" />
          </div>
          {details}
        </div>
      ) : (
        <button
          type="button"
          className="track-row__main"
          onClick={() => onPlay(track)}
          aria-label={`Слушать ${track.title} — ${track.artist}`}
        >
          <div className="track-row__index">
            {currentLoading ? (
              <LoaderCircle className="spin" size={16} aria-hidden="true" />
            ) : currentPlaying ? (
              <Equalizer />
            ) : isCurrent ? (
              <Play size={14} fill="currentColor" aria-hidden="true" />
            ) : (
              <>
                <span className="track-row__num">{index}</span>
                <Play className="track-row__hover-play" size={15} fill="currentColor" aria-hidden="true" />
              </>
            )}
          </div>
          {details}
        </button>
      )}

      <div className="track-row__actions">
        {hidden ? (
          <button
            type="button"
            className="btn btn--ghost btn--sm restore-btn"
            onClick={() => setFeedback(null)}
            disabled={isPending}
          >
            <RotateCcw size={15} aria-hidden="true" />
            Вернуть
          </button>
        ) : (
          <>
            <button
              type="button"
              className={`icon-btn feedback-btn ${feedback === 'like' ? 'is-like' : ''}`}
              onClick={toggleLike}
              disabled={isPending}
              aria-label={feedback === 'like' ? 'Убрать лайк' : 'Нравится'}
              aria-pressed={feedback === 'like'}
              title={feedback === 'like' ? 'Убрать лайк' : 'Нравится'}
            >
              <ThumbsUp size={17} aria-hidden="true" />
            </button>
            <button
              type="button"
              className={`icon-btn feedback-btn ${feedback === 'dislike' ? 'is-dislike' : ''}`}
              onClick={toggleDislike}
              disabled={isPending}
              aria-label={feedback === 'dislike' ? 'Вернуть трек' : 'Не нравится — скрыть трек'}
              aria-pressed={feedback === 'dislike'}
              title={feedback === 'dislike' ? 'Вернуть трек' : 'Не нравится — скрыть везде'}
            >
              <ThumbsDown size={17} aria-hidden="true" />
            </button>
          </>
        )}
      </div>
    </div>
  )
}
