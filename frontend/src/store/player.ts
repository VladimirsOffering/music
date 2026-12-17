import { create } from 'zustand'
import * as api from '../api/client'
import { errorMessage } from '../lib/format'
import { getPlayerEngine } from '../player/engine'
import type { FeedbackValue, Track } from '../types'
import { useRadioSettingsStore } from './radioSettings'
import { pushToast } from './toasts'

export type PlayerContext = 'radio' | 'list'

export interface PlayerState {
  queue: Track[]
  currentIndex: number
  context: PlayerContext | null
  radioSessionId: string | null
  isPlaying: boolean
  isLoading: boolean
  isFillingRadio: boolean
  readyTrackIds: number[]
  currentTime: number
  duration: number
  volume: number
  playQueue: (tracks: Track[], startIndex: number, context: PlayerContext, radioSessionId?: string | null) => void
  playFromQueue: (index: number) => void
  togglePlay: () => void
  next: () => Promise<void>
  prev: () => void
  seek: (seconds: number) => void
  setVolume: (volume: number) => void
  updateTrackFeedback: (trackId: number, feedback: FeedbackValue) => void
  refillRadio: (force?: boolean) => Promise<boolean>
  ensureRadioAhead: () => Promise<void>
  appendRadio: (items: Track[]) => void
  applyRadioContinuation: (sessionId: string, items: Track[]) => void
  handleEngineError: (message: string) => void
  stop: () => void
}

const RADIO_AHEAD_TARGET = 30
const RADIO_LOW_WATERMARK = 29
const RADIO_CACHE_KEY = 'volna-radio-cache-v1'

interface CachedRadioState {
  queue: Track[]
  currentIndex: number
  radioSessionId: string
  currentTime: number
}

let refillPromise: Promise<boolean> | null = null
let radioAheadPromise: Promise<void> | null = null
let errorStreak = 0

const engine = getPlayerEngine()

function findPlayable(queue: Track[], start: number, step: 1 | -1): number {
  for (let index = start; index >= 0 && index < queue.length; index += step) {
    if (queue[index] && queue[index].feedback !== 'dislike') {
      return index
    }
  }
  return -1
}

function countPlayableAhead(queue: Track[], currentIndex: number): number {
  let count = 0
  for (let index = currentIndex + 1; index < queue.length; index++) {
    if (queue[index] && queue[index].feedback !== 'dislike') {
      count++
    }
  }
  return count
}

function isCachedTrack(value: unknown): value is Track {
  if (!value || typeof value !== 'object') {
    return false
  }
  const track = value as Partial<Track>
  return (
    typeof track.id === 'number' &&
    (track.source === 'internetArchive' || track.source === 'youtube') &&
    typeof track.sourceKey === 'string' &&
    typeof track.title === 'string' &&
    typeof track.artist === 'string' &&
    Array.isArray(track.genres) &&
    typeof track.durationSeconds === 'number' &&
    Number.isFinite(track.durationSeconds)
  )
}

function loadCachedRadio(): CachedRadioState | null {
  try {
    const raw = localStorage.getItem(RADIO_CACHE_KEY)
    if (!raw) {
      return null
    }

    const parsed: unknown = JSON.parse(raw)
    if (!parsed || typeof parsed !== 'object') {
      return null
    }

    const data = parsed as {
      queue?: unknown
      currentIndex?: unknown
      radioSessionId?: unknown
      currentTime?: unknown
    }
    if (
      !Array.isArray(data.queue) ||
      data.queue.length === 0 ||
      !data.queue.every(isCachedTrack) ||
      typeof data.radioSessionId !== 'string' ||
      data.radioSessionId.length === 0 ||
      typeof data.currentIndex !== 'number' ||
      !Number.isFinite(data.currentIndex)
    ) {
      return null
    }

    const queue = data.queue as Track[]
    const requestedIndex = Math.max(0, Math.min(Math.floor(data.currentIndex), queue.length - 1))
    let index = queue[requestedIndex]?.feedback !== 'dislike'
      ? requestedIndex
      : findPlayable(queue, requestedIndex + 1, 1)
    if (index < 0) {
      index = findPlayable(queue, requestedIndex - 1, -1)
    }
    if (index < 0) {
      return null
    }

    const duration = Math.max(0, queue[index].durationSeconds)
    const rawTime = typeof data.currentTime === 'number' && Number.isFinite(data.currentTime)
      ? data.currentTime
      : 0
    const currentTime = Math.min(Math.max(0, rawTime), duration)

    return {
      queue,
      currentIndex: index,
      radioSessionId: data.radioSessionId,
      currentTime,
    }
  } catch {
    return null
  }
}

function saveCachedRadio(
  state: Pick<PlayerState, 'queue' | 'currentIndex' | 'radioSessionId' | 'currentTime'>,
): void {
  if (!state.radioSessionId || state.queue.length === 0) {
    return
  }

  try {
    const payload: CachedRadioState = {
      queue: state.queue,
      currentIndex: state.currentIndex,
      radioSessionId: state.radioSessionId,
      currentTime: state.currentTime,
    }
    localStorage.setItem(RADIO_CACHE_KEY, JSON.stringify(payload))
  } catch {
    // ignore
  }
}

function clearCachedRadio(): void {
  try {
    localStorage.removeItem(RADIO_CACHE_KEY)
  } catch {
    // ignore
  }
}

const cachedRadio = loadCachedRadio()
const initialIndex = cachedRadio?.currentIndex ?? 0
const initialTrack = cachedRadio?.queue[initialIndex] ?? null

export const usePlayerStore = create<PlayerState>((set, get) => ({
  queue: cachedRadio?.queue ?? [],
  currentIndex: initialIndex,
  context: cachedRadio ? 'radio' : null,
  radioSessionId: cachedRadio?.radioSessionId ?? null,
  isPlaying: false,
  isLoading: false,
  isFillingRadio: false,
  readyTrackIds: [],
  currentTime: cachedRadio?.currentTime ?? 0,
  duration: initialTrack?.durationSeconds ?? 0,
  volume: 80,

  playQueue: (tracks, startIndex, context, radioSessionId = null) => {
    if (tracks.length === 0) {
      return
    }

    const safeStart = Math.max(0, Math.min(startIndex, tracks.length - 1))
    let index = findPlayable(tracks, safeStart, 1)
    if (index < 0) {
      index = findPlayable(tracks, safeStart, -1)
    }
    if (index < 0) {
      pushToast('Все треки в списке скрыты. Верните их в разделе «Скрытые».', 'warning')
      return
    }

    const track = tracks[index]
    errorStreak = 0

    set({
      queue: tracks.map((item) => ({ ...item })),
      currentIndex: index,
      context,
      radioSessionId: context === 'radio' ? radioSessionId : null,
      isPlaying: false,
      isLoading: true,
      currentTime: 0,
      duration: track.durationSeconds,
    })

    engine.loadAndPlay(track)

    if (context === 'radio') {
      void get().ensureRadioAhead()
    }
  },

  playFromQueue: (index) => {
    const state = get()
    const track = state.queue[index]
    if (!track || track.feedback === 'dislike') {
      return
    }

    errorStreak = 0
    set({
      currentIndex: index,
      isLoading: true,
      isPlaying: false,
      currentTime: 0,
      duration: track.durationSeconds,
    })
    engine.loadAndPlay(track)

    if (state.context === 'radio') {
      void get().ensureRadioAhead()
    }
  },

  togglePlay: () => {
    const state = get()
    const track = state.queue[state.currentIndex]
    if (!track || state.isLoading) {
      return
    }

    if (state.isPlaying) {
      engine.pause()
      set({ isPlaying: false, isLoading: false })
      return
    }

    if (!engine.hasCurrentTrack(track)) {
      const duration = state.duration > 0 ? state.duration : track.durationSeconds
      const startAt = duration > 0 && state.currentTime >= duration - 0.5 ? 0 : state.currentTime
      set({ isLoading: true, isPlaying: false, currentTime: startAt, duration: track.durationSeconds })
      engine.loadAndPlay(track, startAt)
      return
    }

    if (state.duration > 0 && state.currentTime >= state.duration - 0.5) {
      set({ isLoading: true, isPlaying: false, currentTime: 0, duration: track.durationSeconds })
      engine.loadAndPlay(track)
      return
    }

    set({ isLoading: true })
    engine.resume()
  },

  next: async () => {
    const state = get()
    if (state.queue.length === 0) {
      return
    }

    let nextIndex = findPlayable(state.queue, state.currentIndex + 1, 1)

    if (nextIndex < 0 && state.context === 'radio' && state.radioSessionId) {
      const previousLength = state.queue.length
      const appended = await get().refillRadio(true)
      if (appended) {
        nextIndex = findPlayable(get().queue, previousLength, 1)
      }
    }

    if (nextIndex < 0) {
      engine.stop()
      const latest = get()
      const current = latest.queue[latest.currentIndex]
      if (current?.feedback === 'dislike') {
        set({
          queue: [],
          currentIndex: 0,
          context: null,
          radioSessionId: null,
          isPlaying: false,
          isLoading: false,
          currentTime: 0,
          duration: 0,
        })
      } else {
        set({ isPlaying: false, isLoading: false })
      }
      return
    }

    const fresh = get()
    const track = fresh.queue[nextIndex]
    if (!track) {
      return
    }

    set({
      currentIndex: nextIndex,
      isLoading: true,
      isPlaying: false,
      currentTime: 0,
      duration: track.durationSeconds,
    })
    engine.loadAndPlay(track)

    if (fresh.context === 'radio' && countPlayableAhead(fresh.queue, nextIndex) <= RADIO_LOW_WATERMARK) {
      void get().ensureRadioAhead()
    }
  },

  prev: () => {
    const state = get()
    if (state.queue.length === 0) {
      return
    }

    const prevIndex = findPlayable(state.queue, state.currentIndex - 1, -1)
    if (prevIndex < 0) {
      if (state.currentTime > 3) {
        get().seek(0)
      }
      return
    }

    const track = state.queue[prevIndex]
    set({
      currentIndex: prevIndex,
      isLoading: true,
      isPlaying: false,
      currentTime: 0,
      duration: track.durationSeconds,
    })
    engine.loadAndPlay(track)
  },

  seek: (seconds) => {
    const state = get()
    if (!state.queue[state.currentIndex]) {
      return
    }

    const clamped = Math.max(0, state.duration > 0 ? Math.min(seconds, state.duration) : seconds)
    set({ currentTime: clamped })
    engine.seek(clamped)
  },

  setVolume: (volume) => {
    const clamped = Math.max(0, Math.min(100, volume))
    set({ volume: clamped })
    engine.setVolume(clamped)
  },

  updateTrackFeedback: (trackId, feedback) => {
    set((state) => ({
      queue: state.queue.map((track) => (track.id === trackId ? { ...track, feedback } : track)),
    }))
  },

  refillRadio: async (force = false) => {
    const state = get()
    const sessionId = state.radioSessionId
    if (state.context !== 'radio' || !sessionId) {
      return false
    }

    if (!force && state.queue.length - 1 - state.currentIndex > 3) {
      return false
    }

    if (refillPromise) {
      return refillPromise
    }

    refillPromise = (async () => {
      try {
        const settings = useRadioSettingsStore.getState()
        const response = await api.refillRadio(
          sessionId,
          settings.newSharePercent / 100,
          settings.diversityPercent / 100,
        )
        for (const warning of response.warnings) {
          pushToast(warning, 'warning')
        }

        const latest = get()
        if (latest.radioSessionId !== sessionId) {
          return false
        }

        if (response.items.length > 0) {
          get().appendRadio(response.items)
          return true
        }

        return false
      } catch (error) {
        pushToast(errorMessage(error, 'Не удалось продолжить радио-поток.'), 'error')
        return false
      } finally {
        refillPromise = null
      }
    })()

    return refillPromise
  },

  ensureRadioAhead: async () => {
    const initial = get()
    if (initial.context !== 'radio' || !initial.radioSessionId) {
      return
    }

    if (countPlayableAhead(initial.queue, initial.currentIndex) >= RADIO_AHEAD_TARGET) {
      if (!radioAheadPromise) {
        set({ isFillingRadio: false })
      }
      return
    }

    if (radioAheadPromise) {
      await radioAheadPromise
      const after = get()
      if (
        after.context === 'radio' &&
        after.radioSessionId &&
        countPlayableAhead(after.queue, after.currentIndex) < RADIO_AHEAD_TARGET
      ) {
        await after.ensureRadioAhead()
      }
      return
    }

    const sessionId = initial.radioSessionId
    radioAheadPromise = (async () => {
      set({ isFillingRadio: true })
      try {
        for (let attempt = 0; attempt < 8; attempt++) {
          const current = get()
          if (current.context !== 'radio' || current.radioSessionId !== sessionId) {
            return
          }
          if (countPlayableAhead(current.queue, current.currentIndex) >= RADIO_AHEAD_TARGET) {
            return
          }
          const appended = await get().refillRadio(true)
          if (!appended) {
            return
          }
        }
      } finally {
        set({ isFillingRadio: false })
        radioAheadPromise = null
      }
    })()

    return radioAheadPromise
  },

  appendRadio: (items) => {
    if (items.length === 0) {
      return
    }

    set((state) => (state.context === 'radio' ? { queue: [...state.queue, ...items] } : {}))
  },

  applyRadioContinuation: (sessionId, items) => {
    set((state) => {
      const current = state.queue[state.currentIndex]
      if (!current || state.context !== 'radio') {
        return {}
      }

      const continuation = items.filter((track) => track.id !== current.id && track.feedback !== 'dislike')
      return {
        radioSessionId: sessionId,
        queue: [current, ...continuation],
        currentIndex: 0,
      }
    })
    void get().ensureRadioAhead()
  },

  handleEngineError: (message) => {
    const state = get()
    const track = state.queue[state.currentIndex]
    if (!track) {
      return
    }

    const isYouTubeApiError =
      message.startsWith('YouTube не отвечает') ||
      message.startsWith('Не удалось загрузить YouTube IFrame API') ||
      message.startsWith('YouTube-плеер не ответил') ||
      message.startsWith('YouTube IFrame API недоступен')

    if (isYouTubeApiError) {
      pushToast(message, 'error')
      engine.stop()
      set({ isPlaying: false, isLoading: false })
      return
    }

    errorStreak += 1

    if (track.source === 'youtube') {
      void api.markUnplayable(track.id).catch(() => undefined)
      if (errorStreak > 3) {
        engine.stop()
        set({ isPlaying: false, isLoading: false })
        pushToast(
          'Не удалось воспроизвести несколько треков подряд. Проверьте подключение к источнику или выберите другой источник.',
          'error',
        )
        return
      }
      void get().next()
      return
    }

    pushToast(message, 'error')
    if (errorStreak > 3) {
      engine.stop()
      set({ isPlaying: false, isLoading: false })
      pushToast(
        'Не удалось воспроизвести несколько треков подряд. Проверьте подключение к источнику или выберите другой источник.',
        'error',
      )
      return
    }

    void get().next()
  },

  stop: () => {
    engine.stop()
    set({ isPlaying: false, isLoading: false })
  },
}))

engine.setEvents({
  onTime: (currentTime, duration) => {
    const state = usePlayerStore.getState()
    usePlayerStore.setState({
      currentTime,
      duration: duration > 0 ? duration : state.duration,
    })
  },
  onPlaying: () => {
    errorStreak = 0
    usePlayerStore.setState({ isPlaying: true, isLoading: false })
  },
  onPaused: () => {
    usePlayerStore.setState({ isPlaying: false })
  },
  onLoading: (loading) => {
    usePlayerStore.setState({ isLoading: loading })
  },
  onEnded: () => {
    void usePlayerStore.getState().next()
  },
  onError: (message) => {
    usePlayerStore.getState().handleEngineError(message)
  },
  onAutoAdvance: () => {
    void usePlayerStore.getState().next()
  },
  onPreloadChange: (readyTrackIds) => {
    usePlayerStore.setState({ readyTrackIds })
  },
})

const PRELOAD_AHEAD = 9
let lastPreloadSignature: string | null = null

function upcomingTracks(state: { queue: Track[]; currentIndex: number }): Track[] {
  const upcoming: Track[] = []
  for (let index = state.currentIndex + 1; index < state.queue.length && upcoming.length < PRELOAD_AHEAD; index++) {
    const track = state.queue[index]
    if (track && track.feedback !== 'dislike') {
      upcoming.push(track)
    }
  }
  return upcoming
}

function preloadSignature(tracks: Track[]): string {
  return tracks
    .map((track) => `${track.source}:${track.id}:${track.sourceKey}:${track.streamUrl ?? ''}`)
    .join('||')
}

usePlayerStore.subscribe((state) => {
  const upcoming = upcomingTracks(state)
  const signature = preloadSignature(upcoming)
  if (signature === lastPreloadSignature) {
    return
  }

  lastPreloadSignature = signature
  engine.setPreloadWindow(upcoming)
})

let cacheSignature = ''
let cachedAtTime = 0

function radioCacheSignature(
  state: Pick<PlayerState, 'queue' | 'currentIndex' | 'radioSessionId'>,
): string {
  return `${state.radioSessionId ?? ''}|${state.currentIndex}|${state.queue
    .map((track) => `${track.id}:${track.feedback ?? ''}`)
    .join(',')}`
}

usePlayerStore.subscribe((state) => {
  if (state.context !== 'radio' || !state.radioSessionId) {
    if (state.queue.length === 0 && cacheSignature) {
      cacheSignature = ''
      cachedAtTime = 0
      clearCachedRadio()
    }
    return
  }

  if (state.queue.length === 0) {
    return
  }

  const signature = radioCacheSignature(state)
  if (signature === cacheSignature && Math.abs(state.currentTime - cachedAtTime) < 5) {
    return
  }

  cacheSignature = signature
  cachedAtTime = state.currentTime
  saveCachedRadio(state)
})

const restoredState = usePlayerStore.getState()
const restoredUpcoming = upcomingTracks(restoredState)
const restoredSignature = preloadSignature(restoredUpcoming)
if (restoredSignature) {
  lastPreloadSignature = restoredSignature
  engine.setPreloadWindow(restoredUpcoming)
}
