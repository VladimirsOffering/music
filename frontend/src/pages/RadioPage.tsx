import { useCallback, useEffect, useRef, useState } from 'react'
import type { CSSProperties } from 'react'
import { useMutation } from '@tanstack/react-query'
import {
  AudioLines,
  LoaderCircle,
  Maximize2,
  Minimize2,
  Pause,
  Play,
  RefreshCw,
  RotateCcw,
  ThumbsDown,
  ThumbsUp,
} from 'lucide-react'
import * as api from '../api/client'
import { Artwork } from '../components/Artwork'
import { OpencodePromptField } from '../components/OpencodePromptField'
import { SourceBadge } from '../components/SourceBadge'
import { WarningsBanner } from '../components/StateViews'
import { useFeedbackControl } from '../hooks/useFeedbackControl'
import { errorMessage, formatDuration } from '../lib/format'
import { genreLabel } from '../lib/genres'
import { getPlayerEngine } from '../player/engine'
import { usePlayerStore } from '../store/player'
import { useRadioSettingsStore } from '../store/radioSettings'
import { useSourcesStore } from '../store/sources'
import { pushToast } from '../store/toasts'

export function RadioPage() {
  const selected = useSourcesStore((state) => state.selected)
  const newSharePercent = useRadioSettingsStore((state) => state.newSharePercent)
  const setNewSharePercent = useRadioSettingsStore((state) => state.setNewSharePercent)
  const diversityPercent = useRadioSettingsStore((state) => state.diversityPercent)
  const setDiversityPercent = useRadioSettingsStore((state) => state.setDiversityPercent)
  const showVideo = useRadioSettingsStore((state) => state.showVideo)
  const setShowVideo = useRadioSettingsStore((state) => state.setShowVideo)
  const queue = usePlayerStore((state) => state.queue)
  const currentIndex = usePlayerStore((state) => state.currentIndex)
  const context = usePlayerStore((state) => state.context)
  const isPlaying = usePlayerStore((state) => state.isPlaying)
  const isLoading = usePlayerStore((state) => state.isLoading)
  const isFillingRadio = usePlayerStore((state) => state.isFillingRadio)
  const readyTrackIds = usePlayerStore((state) => state.readyTrackIds)
  const togglePlay = usePlayerStore((state) => state.togglePlay)
  const playQueue = usePlayerStore((state) => state.playQueue)
  const playFromQueue = usePlayerStore((state) => state.playFromQueue)
  const currentTrack = context === 'radio' ? (queue[currentIndex] ?? null) : null
  const readySet = new Set(readyTrackIds)
  const upcomingAll = queue
    .map((track, index) => ({ track, index }))
    .slice(currentIndex + 1)
    .filter((item) => item.track.feedback !== 'dislike')
  const upcoming = upcomingAll.filter((item) => readySet.has(item.track.id))
  const feedback = useFeedbackControl(currentTrack?.id ?? -1, currentTrack?.feedback ?? null)
  const [warnings, setWarnings] = useState<string[]>([])
  const [expandedTrackId, setExpandedTrackId] = useState<number | null>(null)
  const videoSurfaceRef = useRef<HTMLDivElement | null>(null)
  const promptFlushRef = useRef<(() => Promise<void>) | null>(null)
  const registerPromptFlush = useCallback((flush: () => Promise<void>) => {
    promptFlushRef.current = flush
  }, [])
  const showCurrentVideo = showVideo && currentTrack?.source === 'youtube'
  const videoExpanded = showCurrentVideo && expandedTrackId === currentTrack?.id

  useEffect(() => {
    const engine = getPlayerEngine()
    engine.setVideoSurface(showCurrentVideo ? videoSurfaceRef.current : null, showCurrentVideo)
    return () => {
      engine.setVideoSurface(null, false)
    }
  }, [showCurrentVideo, videoExpanded])

  useEffect(() => {
    if (!videoExpanded) {
      return
    }

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setExpandedTrackId(null)
      }
    }
    window.addEventListener('keydown', handleKeyDown)

    return () => {
      window.removeEventListener('keydown', handleKeyDown)
    }
  }, [videoExpanded])

  const startMutation = useMutation({
    mutationFn: ({ sources, share, diversity }: { sources: typeof selected; share: number; diversity: number }) =>
      api.startRadio(sources, share, diversity),
    onSuccess: (response) => {
      setWarnings(response.warnings)
      for (const warning of response.warnings) {
        pushToast(warning, 'warning')
      }
      if (response.items.length > 0) {
        playQueue(response.items, 0, 'radio', response.sessionId)
      } else {
        pushToast('Не удалось собрать поток: нет доступных треков.', 'warning')
      }
    },
    onError: (error) => {
      pushToast(errorMessage(error, 'Не удалось запустить радио.'), 'error')
    },
  })

  const resetRepeats = useMutation({
    mutationFn: api.resetRadioHistory,
    onSuccess: () => {
      pushToast('История повторов сброшена.', 'success')
    },
    onError: (error) => {
      pushToast(errorMessage(error, 'Не удалось сбросить историю повторов.'), 'error')
    },
  })

  const handleStart = async () => {
    await promptFlushRef.current?.().catch(() => undefined)
    startMutation.mutate({
      sources: selected,
      share: newSharePercent / 100,
      diversity: diversityPercent / 100,
    })
  }

  const videoToggle = (
    <label className="video-toggle" title="Показывать видео текущего трека">
      <input
        className="video-toggle__input"
        type="checkbox"
        checked={showVideo}
        aria-label="Показывать видео"
        onChange={(event) => {
          setShowVideo(event.target.checked)
          if (!event.target.checked) {
            setExpandedTrackId(null)
          }
        }}
      />
      <span className="video-toggle__switch" aria-hidden="true" />
      <span className="video-toggle__label">Видео</span>
    </label>
  )

  return (
    <div className="page radio-page">
      <section className={`radio-hero ${currentTrack ? 'radio-hero--active' : ''}`}>
        {currentTrack ? (
          <div
            className={`radio-current ${showCurrentVideo ? 'radio-current--video' : ''} ${videoExpanded ? 'radio-current--expanded' : ''}`}
          >
            <div
              className={`radio-current__art ${showCurrentVideo ? 'radio-current__art--video' : ''} ${videoExpanded ? 'radio-current__art--expanded' : ''}`}
            >
              <div
                className="radio-current__media-frame"
                style={currentTrack.artworkUrl ? ({ '--media-backdrop': `url(${currentTrack.artworkUrl})` } as CSSProperties) : undefined}
              >
                <div className="radio-current__media-backdrop" aria-hidden="true" />
                <div className="radio-current__media-content">
                  {showCurrentVideo ? (
                    <div
                      ref={videoSurfaceRef}
                      className="radio-current__video"
                      style={currentTrack.artworkUrl ? { backgroundImage: `url(${currentTrack.artworkUrl})` } : undefined}
                      aria-label="Видео текущего трека"
                    />
                  ) : (
                    <Artwork track={currentTrack} size="xl" />
                  )}
                </div>
              </div>

              <div className="radio-current__media-toolbar">
                {videoToggle}
                {showCurrentVideo ? (
                  <button
                    type="button"
                    className="media-expand-btn"
                    onClick={() => setExpandedTrackId(videoExpanded ? null : currentTrack.id)}
                    aria-label={videoExpanded ? 'Свернуть видео' : 'Увеличить видео'}
                    title={videoExpanded ? 'Свернуть видео' : 'Увеличить видео'}
                  >
                    {videoExpanded ? (
                      <Minimize2 size={17} aria-hidden="true" />
                    ) : (
                      <Maximize2 size={17} aria-hidden="true" />
                    )}
                  </button>
                ) : null}
              </div>
            </div>

            <div className="radio-current__body">
              <div className="eyebrow">
                {isPlaying ? 'Сейчас играет' : 'Пауза'}
              </div>
              <h1 className="radio-current__title">{currentTrack.title}</h1>
              <p className="radio-current__artist">{currentTrack.artist}</p>

              <div className="pill-row">
                <SourceBadge source={currentTrack.source} />
                {currentTrack.genres.map((genre) => (
                  <span key={genre} className="pill">
                    {genreLabel(genre)}
                  </span>
                ))}
              </div>

              <div className="radio-current__actions">
                <div className="radio-current__primary">
                  <button
                    type="button"
                    className="btn btn--primary btn--lg radio-current__play"
                    onClick={togglePlay}
                    disabled={isLoading}
                    aria-label={isPlaying ? 'Пауза' : 'Слушать'}
                  >
                    {isLoading ? (
                      <LoaderCircle className="spin" size={20} aria-hidden="true" />
                    ) : isPlaying ? (
                      <Pause size={20} fill="currentColor" aria-hidden="true" />
                    ) : (
                      <Play size={20} fill="currentColor" aria-hidden="true" />
                    )}
                    {isPlaying ? 'Пауза' : 'Слушать'}
                  </button>

                  <div className="radio-feedback-actions">
                    <button
                      type="button"
                      className={`round-btn radio-current__feedback ${feedback.feedback === 'like' ? 'is-like' : ''}`}
                      onClick={feedback.toggleLike}
                      disabled={feedback.isPending}
                      aria-label={feedback.feedback === 'like' ? 'Убрать лайк' : 'Нравится'}
                      aria-pressed={feedback.feedback === 'like'}
                      title="Нравится — больше похожего"
                    >
                      <ThumbsUp size={19} aria-hidden="true" />
                    </button>
                    <button
                      type="button"
                      className={`round-btn radio-current__feedback ${feedback.feedback === 'dislike' ? 'is-dislike' : ''}`}
                      onClick={feedback.toggleDislike}
                      disabled={feedback.isPending}
                      aria-label={feedback.feedback === 'dislike' ? 'Вернуть трек' : 'Не нравится'}
                      aria-pressed={feedback.feedback === 'dislike'}
                      title="Не нравится — скрыть и изменить поток"
                    >
                      <ThumbsDown size={19} aria-hidden="true" />
                    </button>
                  </div>
                </div>

                <div className="radio-quick-settings" aria-label="Настройки подбора">
                  <label className="quick-setting__label" htmlFor="radio-new-share">
                    <span>Новые треки</span>
                    <span className="quick-setting__value">{newSharePercent}%</span>
                  </label>
                  <input
                    id="radio-new-share"
                    className="range quick-setting__range"
                    type="range"
                    min={0}
                    max={100}
                    step={5}
                    value={newSharePercent}
                    onChange={(event) => setNewSharePercent(Number(event.target.value))}
                    style={{ '--range-progress': `${newSharePercent}%` } as CSSProperties}
                    aria-label="Доля новых треков"
                    title="Доля новых треков: чем выше, тем меньше лайкнутых в потоке"
                  />
                  <label className="quick-setting__label" htmlFor="radio-diversity">
                    <span>Разнообразие</span>
                    <span className="quick-setting__value">{diversityPercent}%</span>
                  </label>
                  <input
                    id="radio-diversity"
                    className="range quick-setting__range"
                    type="range"
                    min={0}
                    max={100}
                    step={5}
                    value={diversityPercent}
                    onChange={(event) => setDiversityPercent(Number(event.target.value))}
                    style={{ '--range-progress': `${diversityPercent}%` } as CSSProperties}
                    aria-label="Разнообразие подбора"
                    title="Разнообразие: больше случайности при подборе треков"
                  />
                </div>

                <div className="radio-stream-actions">
                  <button
                    type="button"
                    className="btn btn--ghost"
                    onClick={handleStart}
                    disabled={startMutation.isPending}
                  >
                    {startMutation.isPending ? (
                      <LoaderCircle className="spin" size={16} aria-hidden="true" />
                    ) : (
                      <RefreshCw size={16} aria-hidden="true" />
                    )}
                    {startMutation.isPending ? 'Обновляем…' : 'Новый поток'}
                  </button>

                  <button
                    type="button"
                    className="btn btn--ghost"
                    onClick={() => resetRepeats.mutate()}
                    disabled={resetRepeats.isPending}
                    title="Разрешить снова предлагать уже выданные треки"
                  >
                    {resetRepeats.isPending ? (
                      <LoaderCircle className="spin" size={16} aria-hidden="true" />
                    ) : (
                      <RotateCcw size={16} aria-hidden="true" />
                    )}
                    {resetRepeats.isPending ? 'Сбрасываем…' : 'Сбросить повторы'}
                  </button>
                </div>
              </div>

            </div>
          </div>
        ) : (
          <div className="radio-empty">
            <div className="radio-empty__visual">
              <div className="vinyl" aria-hidden="true">
                <span className="vinyl__groove vinyl__groove--one" />
                <span className="vinyl__groove vinyl__groove--two" />
                <span className="vinyl__label">
                  <AudioLines size={22} />
                </span>
              </div>
              {videoToggle}
            </div>

            <div className="radio-empty__body">
              <div className="eyebrow">Радио</div>
              <h1>Поток треков</h1>

              <div className="radio-empty__actions">
                <button
                  type="button"
                  className="btn btn--primary btn--lg"
                  onClick={handleStart}
                  disabled={startMutation.isPending}
                >
                  {startMutation.isPending ? (
                    <LoaderCircle className="spin" size={20} aria-hidden="true" />
                  ) : (
                    <Play size={20} fill="currentColor" aria-hidden="true" />
                  )}
                  {startMutation.isPending ? 'Настраиваем поток…' : 'Включить радио'}
                </button>
                {startMutation.isPending ? (
                  <span className="muted radio-empty__loading-note">Загружаем каталог…</span>
                ) : null}
              </div>

            </div>
          </div>
        )}
      </section>

      <WarningsBanner warnings={warnings} />

      <OpencodePromptField registerFlush={registerPromptFlush} />

      {currentTrack ? (
        <section className="upcoming-section" aria-label="Следующие треки">
          <div className="upcoming-head">
            <h2>Следующие треки</h2>
            {upcoming.length > 0 ? (
              <span className="upcoming-count">Готово: {upcoming.length}</span>
            ) : null}
          </div>

          {upcoming.length === 0 ? (
            <div className="upcoming-empty">
              {upcomingAll.length > 0 || isFillingRadio ? (
                <>
                  <LoaderCircle className="spin" size={18} aria-hidden="true" />
                  Подготавливаем следующие треки…
                </>
              ) : (
                'Следующих треков пока нет'
              )}
            </div>
          ) : (
            <div className="upcoming-list">
              {upcoming.map(({ track, index }, position) => (
                <button
                  key={`${track.id}-${index}`}
                  type="button"
                  className="upcoming-row"
                  onClick={() => playFromQueue(index)}
                  aria-label={`Слушать ${track.title} — ${track.artist}`}
                >
                  <span className="upcoming-row__num">{position + 1}</span>
                  <Artwork track={track} size="sm" />
                  <span className="upcoming-row__info">
                    <span className="upcoming-row__title">{track.title}</span>
                    <span className="upcoming-row__artist">{track.artist}</span>
                  </span>
                  <SourceBadge source={track.source} />
                  <span className="upcoming-row__duration">{formatDuration(track.durationSeconds)}</span>
                </button>
              ))}
            </div>
          )}
        </section>
      ) : null}
    </div>
  )
}
