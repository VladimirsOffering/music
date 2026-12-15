import { useEffect, useState } from 'react'
import type { CSSProperties, MouseEvent as ReactMouseEvent } from 'react'
import { createPortal } from 'react-dom'
import { ArrowLeft, LoaderCircle, Pause, Play, SkipBack, SkipForward, ThumbsDown, ThumbsUp, Volume2 } from 'lucide-react'
import { useFeedbackControl } from '../hooks/useFeedbackControl'
import { useSyncRadioSources } from '../hooks/useSyncRadioSources'
import { formatDuration } from '../lib/format'
import { usePlayerStore } from '../store/player'
import { Artwork } from './Artwork'
import { Equalizer } from './Equalizer'
import { SourceBadge } from './SourceBadge'

export function PlayerBar() {
  useSyncRadioSources()

  const queue = usePlayerStore((state) => state.queue)
  const currentIndex = usePlayerStore((state) => state.currentIndex)
  const context = usePlayerStore((state) => state.context)
  const isPlaying = usePlayerStore((state) => state.isPlaying)
  const isLoading = usePlayerStore((state) => state.isLoading)
  const currentTime = usePlayerStore((state) => state.currentTime)
  const duration = usePlayerStore((state) => state.duration)
  const volume = usePlayerStore((state) => state.volume)
  const hasNext = usePlayerStore(
    (state) =>
      state.context === 'radio' ||
      state.queue.slice(state.currentIndex + 1).some((track) => track.feedback !== 'dislike'),
  )
  const togglePlay = usePlayerStore((state) => state.togglePlay)
  const next = usePlayerStore((state) => state.next)
  const prev = usePlayerStore((state) => state.prev)
  const seek = usePlayerStore((state) => state.seek)
  const setVolume = usePlayerStore((state) => state.setVolume)
  const currentTrack = queue[currentIndex] ?? null

  const feedback = useFeedbackControl(currentTrack?.id ?? -1, currentTrack?.feedback ?? null)
  const [preview, setPreview] = useState<{ trackId: number; value: number } | null>(null)
  const [expanded, setExpanded] = useState(false)
  const isExpanded = expanded && Boolean(currentTrack)

  useEffect(() => {
    if (!isExpanded) {
      return
    }

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setExpanded(false)
      }
    }
    const previousOverflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    window.addEventListener('keydown', handleKeyDown)

    return () => {
      document.body.style.overflow = previousOverflow
      window.removeEventListener('keydown', handleKeyDown)
    }
  }, [isExpanded])

  if (!currentTrack) {
    return (
      <footer className="player player--empty" aria-label="Плеер">
        <div className="player__empty">
          <span className="player__empty-icon">
            <Equalizer active={false} />
          </span>
          <div>
            <strong>Плеер ждёт музыку</strong>
            <span>Включите радио или выберите трек в каталоге</span>
          </div>
        </div>
      </footer>
    )
  }

  const rangeMax = Math.max(duration, 1)
  const activePreview = preview && preview.trackId === currentTrack.id ? preview.value : null
  const progressValue = activePreview ?? Math.min(currentTime, rangeMax)
  const progressPercent = Math.min(100, Math.max(0, (progressValue / rangeMax) * 100))
  const isRadio = context === 'radio'

  const handleRangeChange = (value: number) => {
    if (activePreview !== null) {
      setPreview({ trackId: currentTrack.id, value })
      return
    }
    seek(value)
  }

  const beginPreview = () => {
    setPreview({ trackId: currentTrack.id, value: Math.min(currentTime, rangeMax) })
  }

  const commitPreview = () => {
    if (activePreview !== null) {
      seek(activePreview)
      setPreview(null)
    }
  }

  const handlePlayerClick = (event: ReactMouseEvent<HTMLElement>) => {
    const target = event.target as Element | null
    if (target?.closest('button, input, a')) {
      return
    }
    setExpanded(true)
  }

  const rangeSlider = (
    <input
      className="range"
      type="range"
      min={0}
      max={rangeMax}
      step={0.5}
      value={Math.min(progressValue, rangeMax)}
      onChange={(event) => handleRangeChange(Number(event.target.value))}
      onPointerDown={beginPreview}
      onPointerUp={commitPreview}
      onPointerCancel={commitPreview}
      onBlur={() => setPreview(null)}
      style={{ '--range-progress': `${progressPercent}%` } as CSSProperties}
      aria-label="Позиция трека"
    />
  )

  return (
    <>
      <footer className="player" aria-label="Плеер" onClick={handlePlayerClick}>
        <div className="player__info">
        <Artwork track={currentTrack} size="md" />
        <div className="player__meta">
          <div className="player__title" title={currentTrack.title}>
            {currentTrack.title}
          </div>
          <div className="player__artist-row">
            <span className="player__artist" title={currentTrack.artist}>
              {currentTrack.artist}
            </span>
            {isRadio ? (
              <span className="player__context">
                <Equalizer active={isPlaying} />
                Радио
              </span>
            ) : (
              <SourceBadge source={currentTrack.source} />
            )}
          </div>
        </div>
      </div>

      <div className="player__center">
        <div className="player__controls">
          <button
            type="button"
            className="icon-btn"
            onClick={prev}
            disabled={currentIndex === 0}
            aria-label="Предыдущий трек"
            title="Предыдущий трек"
          >
            <SkipBack size={20} fill="currentColor" aria-hidden="true" />
          </button>
          <button
            type="button"
            className="player__play"
            onClick={togglePlay}
            disabled={isLoading}
            aria-label={isLoading ? 'Загрузка' : isPlaying ? 'Пауза' : 'Играть'}
            title={isPlaying ? 'Пауза' : 'Играть'}
          >
            {isLoading ? (
              <LoaderCircle className="spin" size={21} aria-hidden="true" />
            ) : isPlaying ? (
              <Pause size={21} fill="currentColor" aria-hidden="true" />
            ) : (
              <Play size={21} fill="currentColor" aria-hidden="true" />
            )}
          </button>
          <button
            type="button"
            className="icon-btn"
            onClick={() => void next()}
            disabled={!hasNext}
            aria-label="Следующий трек"
            title="Следующий трек"
          >
            <SkipForward size={20} fill="currentColor" aria-hidden="true" />
          </button>
        </div>

        <div className="player__progress">
          <span className="player__time">{formatDuration(progressValue, '0:00')}</span>
          {rangeSlider}
          <span className="player__time">{formatDuration(duration, '0:00')}</span>
        </div>
      </div>

      <div className="player__side">
        <div className="player__feedback">
          <button
            type="button"
            className={`icon-btn feedback-btn ${feedback.feedback === 'like' ? 'is-like' : ''}`}
            onClick={feedback.toggleLike}
            disabled={feedback.isPending}
            aria-label={feedback.feedback === 'like' ? 'Убрать лайк' : 'Нравится'}
            aria-pressed={feedback.feedback === 'like'}
            title={feedback.feedback === 'like' ? 'Убрать лайк' : 'Нравится'}
          >
            <ThumbsUp size={18} aria-hidden="true" />
          </button>
          <button
            type="button"
            className={`icon-btn feedback-btn ${feedback.feedback === 'dislike' ? 'is-dislike' : ''}`}
            onClick={feedback.toggleDislike}
            disabled={feedback.isPending}
            aria-label={feedback.feedback === 'dislike' ? 'Вернуть трек' : 'Не нравится — скрыть трек'}
            aria-pressed={feedback.feedback === 'dislike'}
            title={feedback.feedback === 'dislike' ? 'Вернуть трек' : 'Не нравится — скрыть везде'}
          >
            <ThumbsDown size={18} aria-hidden="true" />
          </button>
        </div>
        <div className="player__volume">
          <Volume2 size={18} aria-hidden="true" />
          <input
            className="range range--volume"
            type="range"
            min={0}
            max={100}
            step={1}
            value={volume}
            onChange={(event) => setVolume(Number(event.target.value))}
            style={{ '--range-progress': `${volume}%` } as CSSProperties}
            aria-label="Громкость"
          />
        </div>
        </div>
      </footer>

      {isExpanded && currentTrack
        ? createPortal(
            <div className="now-playing" role="dialog" aria-modal="true" aria-label="Сейчас играет">
              <header className="now-playing__top">
                <button
                  type="button"
                  className="now-playing__back"
                  onClick={() => setExpanded(false)}
                  aria-label="Назад"
                  autoFocus
                >
                  <ArrowLeft size={22} aria-hidden="true" />
                </button>
              </header>

              <div className="now-playing__body">
                <div className="now-playing__content">
                  <Artwork track={currentTrack} size="xl" className="now-playing__art" />

                  <div className="now-playing__meta">
                    <h2>{currentTrack.title}</h2>
                    <p>{currentTrack.artist}</p>
                  </div>

                  <div className="now-playing__progress">
                    {rangeSlider}
                    <div className="now-playing__times">
                      <span>{formatDuration(progressValue, '0:00')}</span>
                      <span>{formatDuration(duration, '0:00')}</span>
                    </div>
                  </div>

                  <div className="now-playing__controls">
                    <button
                      type="button"
                      className="icon-btn now-playing__skip"
                      onClick={prev}
                      disabled={currentIndex === 0}
                      aria-label="Предыдущий трек"
                    >
                      <SkipBack size={28} fill="currentColor" aria-hidden="true" />
                    </button>
                    <button
                      type="button"
                      className="now-playing__play"
                      onClick={togglePlay}
                      disabled={isLoading}
                      aria-label={isLoading ? 'Загрузка' : isPlaying ? 'Пауза' : 'Играть'}
                    >
                      {isLoading ? (
                        <LoaderCircle className="spin" size={30} aria-hidden="true" />
                      ) : isPlaying ? (
                        <Pause size={30} fill="currentColor" aria-hidden="true" />
                      ) : (
                        <Play size={30} fill="currentColor" aria-hidden="true" />
                      )}
                    </button>
                    <button
                      type="button"
                      className="icon-btn now-playing__skip"
                      onClick={() => void next()}
                      disabled={!hasNext}
                      aria-label="Следующий трек"
                    >
                      <SkipForward size={28} fill="currentColor" aria-hidden="true" />
                    </button>
                  </div>

                  <div className="now-playing__feedback">
                    <button
                      type="button"
                      className={`round-btn ${feedback.feedback === 'like' ? 'is-like' : ''}`}
                      onClick={feedback.toggleLike}
                      disabled={feedback.isPending}
                      aria-label={feedback.feedback === 'like' ? 'Убрать лайк' : 'Нравится'}
                      aria-pressed={feedback.feedback === 'like'}
                    >
                      <ThumbsUp size={20} aria-hidden="true" />
                    </button>
                    <button
                      type="button"
                      className={`round-btn ${feedback.feedback === 'dislike' ? 'is-dislike' : ''}`}
                      onClick={feedback.toggleDislike}
                      disabled={feedback.isPending}
                      aria-label={feedback.feedback === 'dislike' ? 'Вернуть трек' : 'Не нравится'}
                      aria-pressed={feedback.feedback === 'dislike'}
                    >
                      <ThumbsDown size={20} aria-hidden="true" />
                    </button>
                  </div>
                </div>
              </div>
            </div>,
            document.body,
          )
        : null}
    </>
  )
}
