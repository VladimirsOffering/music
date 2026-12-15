import type { Track } from '../types'

export interface EngineEvents {
  onTime: (currentTime: number, duration: number) => void
  onPlaying: () => void
  onPaused: () => void
  onEnded: () => void
  onLoading: (loading: boolean) => void
  onError: (message: string) => void
  onAutoAdvance: () => void
  onPreloadChange: (readyTrackIds: number[]) => void
}

interface YouTubePlayer {
  loadVideoById: (options: { videoId: string; startSeconds?: number }) => void
  cueVideoById: (options: { videoId: string; startSeconds?: number }) => void
  playVideo: () => void
  pauseVideo: () => void
  mute: () => void
  unMute: () => void
  seekTo: (seconds: number, allowSeekAhead: boolean) => void
  setVolume: (volume: number) => void
  getCurrentTime: () => number
  getDuration: () => number
}

interface YouTubeReadyEvent {
  target: YouTubePlayer
}

interface YouTubeStateEvent {
  data: number
  target: YouTubePlayer
}

interface YouTubeErrorEvent {
  data: number
  target: YouTubePlayer
}

interface YouTubeNamespace {
  Player: new (
    elementId: string,
    options: {
      height?: string
      width?: string
      videoId?: string
      playerVars?: Record<string, string | number>
      events?: {
        onReady?: (event: YouTubeReadyEvent) => void
        onStateChange?: (event: YouTubeStateEvent) => void
        onError?: (event: YouTubeErrorEvent) => void
      }
    },
  ) => YouTubePlayer
}

declare global {
  interface Window {
    YT?: YouTubeNamespace
    onYouTubeIframeAPIReady?: () => void
  }
}

const YT_STATE_ENDED = 0
const YT_STATE_PLAYING = 1
const YT_STATE_PAUSED = 2
const YT_STATE_BUFFERING = 3

const YT_SLOT_COUNT = 11
const PRELOAD_AHEAD = 9
const MAX_PARALLEL_PREBUFFERS = PRELOAD_AHEAD
const PREBUFFER_SETTLE_MS = 120
const CROSSFADE_DURATION_MS = 800
const CROSSFADE_LEAD_SECONDS = 1.3

const noop = () => undefined

function trackKey(track: Track): string {
  return `${track.source}:${track.id}:${track.sourceKey}:${track.streamUrl ?? ''}`
}

class PlayerEngine {
  private audio: HTMLAudioElement | null = null
  private audioTrackKey: string | null = null
  private pendingAudioStart: number | null = null
  private currentTrack: Track | null = null
  private volume = 80

  private readonly ytPlayers: Array<YouTubePlayer | null> = Array.from({ length: YT_SLOT_COUNT }, () => null)
  private readonly ytPlayerPromises: Array<Promise<YouTubePlayer> | null> = Array.from({ length: YT_SLOT_COUNT }, () => null)
  private readonly ytSlotKeys: Array<string | null> = Array.from({ length: YT_SLOT_COUNT }, () => null)
  private readonly ytLoadedKeys: Array<string | null> = Array.from({ length: YT_SLOT_COUNT }, () => null)
  private readonly ytContainerIds = Array.from({ length: YT_SLOT_COUNT }, (_, slot) => `volna-youtube-player-${slot}`)
  private readonly ytFadingSlots = new Set<number>()
  private readonly ytPrebufferingSlots = new Set<number>()
  private readonly ytPrimedSlots = new Set<number>()
  private readonly ytPrebufferTimers = new Map<number, number>()
  private activeYtSlot = 0
  private ytApiPromise: Promise<void> | null = null
  private ytPollTimer: number | null = null
  private ytWatchdogTimer: number | null = null
  private ytIsPlaying = false
  private ytHasVideo = false

  private preloadTracks: Track[] = []
  private readonly preloadAudios = new Map<string, HTMLAudioElement>()
  private lastReadySignature = ''
  private videoSurface: HTMLElement | null = null
  private videoEnabled = false
  private videoResizeObserver: ResizeObserver | null = null
  private readonly handleVideoViewportResize = () => {
    this.refreshVideoDisplay()
  }

  private crossfadeTriggered = false
  private crossfadePending = false
  private autoAdvanceAwaitingLoad = false
  private crossfadeOutgoingAudio: HTMLAudioElement | null = null
  private crossfadeOutgoingYtSlot: number | null = null
  private crossfadeTimer: number | null = null

  private events: EngineEvents = {
    onTime: noop,
    onPlaying: noop,
    onPaused: noop,
    onEnded: noop,
    onLoading: noop,
    onError: noop,
    onAutoAdvance: noop,
    onPreloadChange: noop,
  }

  setEvents(events: EngineEvents): void {
    this.events = events
  }

  hasCurrentTrack(track: Track): boolean {
    return this.currentTrack !== null && trackKey(this.currentTrack) === trackKey(track)
  }

  setVideoSurface(surface: HTMLElement | null, enabled: boolean): void {
    if (surface !== this.videoSurface || enabled !== this.videoEnabled) {
      this.videoResizeObserver?.disconnect()
      this.videoResizeObserver = null
      if (this.videoSurface) {
        window.removeEventListener('resize', this.handleVideoViewportResize)
      }
      this.videoSurface = surface
      this.videoEnabled = enabled
      if (surface && enabled) {
        window.addEventListener('resize', this.handleVideoViewportResize, { passive: true })
        if (typeof ResizeObserver !== 'undefined') {
          this.videoResizeObserver = new ResizeObserver(() => this.refreshVideoDisplay())
          this.videoResizeObserver.observe(surface)
        }
      }
    }
    this.refreshVideoDisplay()
  }

  refreshVideoDisplay(): void {
    let activeHost: HTMLElement | null = null
    for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
      const host = document.getElementById(this.ytContainerIds[slot])
      if (!host) {
        continue
      }
      if (slot === this.activeYtSlot) {
        activeHost = host
      } else {
        host.classList.remove('is-video-visible')
      }
    }

    if (!activeHost) {
      return
    }

    if (!this.videoEnabled || !this.videoSurface || this.currentTrack?.source !== 'youtube') {
      activeHost.classList.remove('is-video-visible')
      return
    }

    const rect = this.videoSurface.getBoundingClientRect()
    if (rect.width <= 0 || rect.height <= 0) {
      activeHost.classList.remove('is-video-visible')
      return
    }

    activeHost.style.setProperty('--video-left', `${rect.left + window.scrollX}px`)
    activeHost.style.setProperty('--video-top', `${rect.top + window.scrollY}px`)
    activeHost.style.setProperty('--video-width', `${rect.width}px`)
    activeHost.style.setProperty('--video-height', `${rect.height}px`)
    activeHost.classList.add('is-video-visible')
  }

  setPreloadWindow(tracks: Track[]): void {
    const current = this.currentTrack
    const filtered = tracks
      .filter(track => !current || track.source !== current.source || track.id !== current.id)
      .slice(0, PRELOAD_AHEAD)
    const desiredKeys = new Set(filtered.map(trackKey))
    this.preloadTracks = filtered

    for (const [key, audio] of [...this.preloadAudios.entries()]) {
      const stillDesired = desiredKeys.has(key) && filtered.some(track => track.source === 'internetArchive' && trackKey(track) === key)
      if (!stillDesired) {
        this.preloadAudios.delete(key)
        this.disposeAudioElement(audio)
      }
    }

    for (const track of filtered) {
      if (track.source !== 'internetArchive' || !track.streamUrl) {
        continue
      }
      const key = trackKey(track)
      if (this.preloadAudios.has(key)) {
        continue
      }
      const audio = this.createAudio()
      audio.volume = this.volume / 100
      audio.src = track.streamUrl
      audio.load()
      this.preloadAudios.set(key, audio)
    }

    this.applyPreloadYouTubeSlots()
    this.primePendingYouTubeSlots()
    this.notifyPreloadState()
  }

  loadAndPlay(track: Track, startAt = 0): void {
    const fromAutoAdvance = this.autoAdvanceAwaitingLoad
    this.autoAdvanceAwaitingLoad = false
    if (!fromAutoAdvance) {
      this.cancelCrossfade(true)
    }

    this.currentTrack = track
    this.crossfadeTriggered = false
    this.ytIsPlaying = false
    this.refreshVideoDisplay()
    this.events.onLoading(true)

    if (track.source === 'youtube') {
      const keepOutgoingAudio = this.crossfadePending && this.crossfadeOutgoingAudio === this.audio
      if (!keepOutgoingAudio) {
        this.releaseAudio()
      }
      if (this.tryPromotePreloadedYouTube(track, startAt)) {
        return
      }

      this.cancelCrossfade(true)
      void this.playYouTube(track, startAt)
      return
    }

    const keepOutgoingYoutube = this.crossfadePending && this.crossfadeOutgoingYtSlot === this.activeYtSlot
    if (!keepOutgoingYoutube) {
      this.stopYouTubePlayback()
    }

    if (this.tryPromotePreloadedAudio(track, startAt)) {
      return
    }

    this.cancelCrossfade(true)
    this.playAudio(track, startAt)
  }

  pause(): void {
    const track = this.currentTrack
    if (!track) {
      return
    }

    if (this.crossfadePending || this.crossfadeTimer !== null) {
      this.cancelCrossfade(true)
    }

    if (track.source === 'youtube') {
      this.activeYouTubePlayer()?.pauseVideo()
      return
    }

    this.audio?.pause()
  }

  resume(): void {
    const track = this.currentTrack
    if (!track) {
      return
    }

    this.events.onLoading(true)

    if (track.source === 'youtube') {
      const player = this.activeYouTubePlayer()
      if (!player || !this.ytHasVideo) {
        void this.playYouTube(track, 0)
        return
      }

      this.ytIsPlaying = false
      player.playVideo()
      this.startYouTubePolling()
      this.startYouTubeWatchdog()
      return
    }

    if (!this.audio || !this.audioTrackKey) {
      this.playAudio(track, 0)
      return
    }

    void this.audio.play().catch((error: unknown) => {
      if (this.currentTrack?.id !== track.id) {
        return
      }
      this.handleAudioPlayError(error)
    })
  }

  seek(seconds: number): void {
    const track = this.currentTrack
    if (!track) {
      return
    }

    const target = Math.max(0, seconds)

    if (track.source === 'youtube') {
      const player = this.activeYouTubePlayer()
      if (!player) {
        return
      }

      player.seekTo(target, true)
      const playerDuration = this.safeYouTubeDuration()
      const duration = playerDuration > 0 ? playerDuration : track.durationSeconds
      this.events.onTime(duration > 0 ? Math.min(target, duration) : target, duration)
      return
    }

    if (!this.audio) {
      return
    }

    try {
      const duration = Number.isFinite(this.audio.duration) && this.audio.duration > 0
        ? this.audio.duration
        : track.durationSeconds
      this.audio.currentTime = duration > 0 ? Math.min(target, duration) : target
    } catch {
      return
    }
  }

  setVolume(volume: number): void {
    const clamped = Math.max(0, Math.min(100, volume))
    this.volume = clamped

    for (const audio of this.preloadAudios.values()) {
      audio.volume = clamped / 100
    }

    if (this.crossfadePending || this.crossfadeTimer !== null) {
      return
    }

    this.applyActiveTargetVolume()
    for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
      if (slot === this.activeYtSlot) {
        continue
      }
      try {
        this.ytPlayers[slot]?.setVolume(clamped)
      } catch {
        continue
      }
    }
  }

  stop(): void {
    this.cancelCrossfade(true)
    if (this.currentTrack?.source === 'youtube') {
      this.stopYouTubePlayback()
      this.activeYouTubePlayer()?.pauseVideo()
      return
    }

    this.audio?.pause()
  }

  preloadYouTube(): void {
    if (window.YT?.Player || this.ytApiPromise) {
      return
    }
    void this.loadYouTubeApi().catch(() => undefined)
  }

  private activeYouTubePlayer(): YouTubePlayer | null {
    return this.ytPlayers[this.activeYtSlot] ?? null
  }

  private findFreeYtSlot(): number {
    for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
      if (slot === this.activeYtSlot || this.ytFadingSlots.has(slot)) {
        continue
      }
      if (this.ytSlotKeys[slot] === null && this.ytLoadedKeys[slot] === null) {
        return slot
      }
    }
    return -1
  }

  private applyPreloadYouTubeSlots(): void {
    const desired = this.preloadTracks.filter(track => track.source === 'youtube')
    const desiredKeys = new Set(desired.map(trackKey))

    for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
      if (slot === this.activeYtSlot || this.ytFadingSlots.has(slot)) {
        continue
      }
      const slotKey = this.ytSlotKeys[slot]
      if (slotKey !== null && !desiredKeys.has(slotKey)) {
        this.resetYtSlot(slot)
      }
    }

    for (const track of desired) {
      const key = trackKey(track)
      if (this.ytSlotKeys[this.activeYtSlot] === key) {
        continue
      }
      let alreadyAssigned = false
      for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
        if (this.ytSlotKeys[slot] === key || this.ytLoadedKeys[slot] === key) {
          alreadyAssigned = true
          break
        }
      }
      if (alreadyAssigned) {
        continue
      }

      const freeSlot = this.findFreeYtSlot()
      if (freeSlot < 0) {
        break
      }
      this.ytSlotKeys[freeSlot] = key
      this.ytLoadedKeys[freeSlot] = null
      void this.preloadYouTubeSlotAsync(freeSlot, key)
    }
  }

  private resetYtSlot(slot: number): void {
    const timer = this.ytPrebufferTimers.get(slot)
    if (timer !== undefined) {
      window.clearTimeout(timer)
      this.ytPrebufferTimers.delete(slot)
    }
    this.ytSlotKeys[slot] = null
    this.ytLoadedKeys[slot] = null
    this.ytPrebufferingSlots.delete(slot)
    this.ytPrimedSlots.delete(slot)
    try {
      this.ytPlayers[slot]?.pauseVideo()
    } catch {
      // ignore
    }
  }

  private primePendingYouTubeSlots(): void {
    if (this.ytPrebufferingSlots.size >= MAX_PARALLEL_PREBUFFERS) {
      return
    }

    for (const track of this.preloadTracks) {
      if (this.ytPrebufferingSlots.size >= MAX_PARALLEL_PREBUFFERS) {
        break
      }
      if (track.source !== 'youtube') {
        continue
      }
      if (this.currentTrack && track.id === this.currentTrack.id && track.source === this.currentTrack.source) {
        continue
      }

      const key = trackKey(track)
      let slot = -1
      for (let index = 0; index < YT_SLOT_COUNT; index++) {
        if (index === this.activeYtSlot || this.ytFadingSlots.has(index)) {
          continue
        }
        if (this.ytLoadedKeys[index] === key && this.ytPlayers[index]) {
          slot = index
          break
        }
      }
      if (slot < 0) {
        continue
      }
      if (this.ytPrimedSlots.has(slot) || this.ytPrebufferingSlots.has(slot)) {
        continue
      }

      const player = this.ytPlayers[slot]
      if (!player) {
        continue
      }
      this.ytPrebufferingSlots.add(slot)
      try {
        player.mute()
        player.setVolume(0)
        player.loadVideoById({ videoId: track.sourceKey, startSeconds: 0 })
      } catch {
        this.ytPrebufferingSlots.delete(slot)
      }
    }
  }

  private notifyPreloadState(): void {
    const ready: number[] = []
    for (const track of this.preloadTracks) {
      if (this.currentTrack && track.id === this.currentTrack.id && track.source === this.currentTrack.source) {
        continue
      }
      const key = trackKey(track)
      if (track.source === 'youtube') {
        let readySlot = false
        for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
          if (slot === this.activeYtSlot || this.ytFadingSlots.has(slot)) {
            continue
          }
          if (this.ytPrimedSlots.has(slot) && this.ytLoadedKeys[slot] === key) {
            readySlot = true
            break
          }
        }
        if (readySlot) {
          ready.push(track.id)
        }
      } else if (track.source === 'internetArchive') {
        const audio = this.preloadAudios.get(key)
        if (audio && audio.readyState >= 2) {
          ready.push(track.id)
        }
      }
    }

    const signature = ready.join(',')
    if (signature === this.lastReadySignature) {
      return
    }
    this.lastReadySignature = signature
    this.events.onPreloadChange(ready)
  }

  private async preloadYouTubeSlotAsync(slot: number, key: string): Promise<void> {
    try {
      const player = await this.ensureYouTubePlayer(slot)
      if (this.ytSlotKeys[slot] !== key || slot === this.activeYtSlot || this.ytFadingSlots.has(slot)) {
        return
      }

      player.setVolume(this.volume)
      if (this.ytSlotKeys[slot] !== key) {
        return
      }
      this.ytLoadedKeys[slot] = key
      this.primePendingYouTubeSlots()
      this.notifyPreloadState()
    } catch {
      if (this.ytSlotKeys[slot] === key) {
        this.resetYtSlot(slot)
        this.notifyPreloadState()
      }
    }
  }

  private createAudio(): HTMLAudioElement {
    const audio = new Audio()
    audio.preload = 'auto'
    audio.volume = this.volume / 100

    const isActiveAudio = () => audio === this.audio && this.currentTrack?.source === 'internetArchive'

    audio.addEventListener('timeupdate', () => {
      if (!isActiveAudio() || !this.currentTrack) {
        return
      }
      const duration = Number.isFinite(audio.duration) && audio.duration > 0
        ? audio.duration
        : this.currentTrack.durationSeconds
      const trackId = this.currentTrack.id
      this.checkCrossfade(audio.currentTime, duration)
      if (this.currentTrack?.id !== trackId) {
        return
      }
      this.events.onTime(audio.currentTime, duration)
    })

    audio.addEventListener('loadedmetadata', () => {
      if (!isActiveAudio() || !this.currentTrack) {
        return
      }
      if (this.pendingAudioStart !== null) {
        const target = this.pendingAudioStart
        this.pendingAudioStart = null
        try {
          audio.currentTime = target
        } catch {
          // ignore
        }
      }
      const duration = Number.isFinite(audio.duration) && audio.duration > 0
        ? audio.duration
        : this.currentTrack.durationSeconds
      this.events.onTime(audio.currentTime, duration)
    })

    audio.addEventListener('playing', () => {
      if (!isActiveAudio()) {
        return
      }
      this.events.onLoading(false)
      this.events.onPlaying()
      this.beginCrossfadeIfPending()
    })

    audio.addEventListener('waiting', () => {
      if (isActiveAudio()) {
        this.events.onLoading(true)
      }
    })

    audio.addEventListener('canplay', () => {
      if (isActiveAudio()) {
        this.events.onLoading(false)
      } else {
        this.notifyPreloadState()
      }
    })

    audio.addEventListener('loadeddata', () => {
      if (!isActiveAudio()) {
        this.notifyPreloadState()
      }
    })

    audio.addEventListener('pause', () => {
      if (isActiveAudio()) {
        this.events.onPaused()
      }
    })

    audio.addEventListener('ended', () => {
      if (!isActiveAudio() || this.crossfadeTriggered) {
        return
      }
      this.events.onEnded()
    })

    audio.addEventListener('error', () => {
      if (!isActiveAudio() || !this.currentTrack) {
        this.notifyPreloadState()
        return
      }
      this.cancelCrossfade(true)
      this.events.onLoading(false)
      this.events.onError('Не удалось загрузить аудио из Internet Archive. Трек будет пропущен.')
    })

    return audio
  }

  private getAudio(): HTMLAudioElement {
    if (!this.audio) {
      this.audio = this.createAudio()
    }
    return this.audio
  }

  private disposeAudioElement(audio: HTMLAudioElement): void {
    try {
      audio.pause()
      audio.removeAttribute('src')
      audio.load()
    } catch {
      return
    }
  }

  private tryPromotePreloadedAudio(track: Track, startAt: number): boolean {
    const key = trackKey(track)
    const promoted = this.preloadAudios.get(key)
    if (!promoted) {
      return false
    }

    this.preloadAudios.delete(key)
    const previous = this.audio
    this.audio = promoted
    this.audioTrackKey = key

    if (this.crossfadePending) {
      promoted.volume = 0
    } else {
      if (previous && previous !== promoted) {
        this.disposeAudioElement(previous)
      }
      promoted.volume = this.volume / 100
    }

    this.playAudio(track, startAt)
    this.notifyPreloadState()
    return true
  }

  private tryPromotePreloadedYouTube(track: Track, startAt: number): boolean {
    const key = trackKey(track)
    let slot = -1
    for (let index = 0; index < YT_SLOT_COUNT; index++) {
      if (index === this.activeYtSlot || this.ytFadingSlots.has(index)) {
        continue
      }
      if (this.ytLoadedKeys[index] === key && this.ytPrimedSlots.has(index)) {
        slot = index
        break
      }
    }
    if (slot < 0) {
      for (let index = 0; index < YT_SLOT_COUNT; index++) {
        if (index === this.activeYtSlot || this.ytFadingSlots.has(index)) {
          continue
        }
        if (this.ytLoadedKeys[index] === key) {
          slot = index
          break
        }
      }
    }
    if (slot < 0) {
      return false
    }

    const player = this.ytPlayers[slot]
    if (!player) {
      return false
    }

    const previousSlot = this.activeYtSlot
    this.stopYouTubePolling()
    this.clearYouTubeWatchdog()
    this.ytIsPlaying = false

    const outgoingIsPrevious = this.crossfadePending && this.crossfadeOutgoingYtSlot === previousSlot
    if (!outgoingIsPrevious) {
      this.resetYtSlot(previousSlot)
    }

    const wasPrimed = this.ytPrimedSlots.has(slot) || this.ytPrebufferingSlots.has(slot)
    const prebufferTimer = this.ytPrebufferTimers.get(slot)
    if (prebufferTimer !== undefined) {
      window.clearTimeout(prebufferTimer)
      this.ytPrebufferTimers.delete(slot)
    }
    this.ytPrebufferingSlots.delete(slot)
    this.ytPrimedSlots.delete(slot)

    this.activeYtSlot = slot
    this.ytSlotKeys[slot] = key
    this.ytLoadedKeys[slot] = key
    this.ytHasVideo = true

    try {
      player.unMute()
    } catch {
      // ignore
    }
    player.setVolume(this.crossfadePending ? 0 : this.volume)
    if (wasPrimed || startAt > 0) {
      try {
        player.seekTo(Math.max(0, startAt), true)
      } catch {
        // ignore
      }
    }
    player.playVideo()
    this.startYouTubePolling()
    this.startYouTubeWatchdog()
    this.refreshVideoDisplay()
    this.notifyPreloadState()
    return true
  }

  private playAudio(track: Track, startAt: number): void {
    if (!track.streamUrl) {
      this.cancelCrossfade(true)
      this.events.onLoading(false)
      this.events.onError('У трека нет ссылки на аудио. Он будет пропущен.')
      return
    }

    const audio = this.getAudio()
    if (!this.crossfadePending) {
      audio.volume = this.volume / 100
    }
    const key = trackKey(track)

    if (this.audioTrackKey !== key) {
      this.audioTrackKey = key
      this.pendingAudioStart = startAt > 0 ? startAt : null
      audio.src = track.streamUrl
      audio.load()
    } else {
      this.pendingAudioStart = null
      if (Math.abs(audio.currentTime - startAt) > 1) {
        try {
          audio.currentTime = startAt
        } catch {
          this.events.onLoading(false)
          this.events.onError('Не удалось перемотать трек. Попробуйте ещё раз.')
          return
        }
      }
    }

    void audio.play().catch((error: unknown) => {
      if (this.currentTrack?.id !== track.id) {
        return
      }
      this.handleAudioPlayError(error)
    })
  }

  private handleAudioPlayError(error: unknown): void {
    this.cancelCrossfade(true)
    this.events.onLoading(false)
    if (error instanceof DOMException && error.name === 'NotAllowedError') {
      this.events.onPaused()
      return
    }
    this.events.onError('Не удалось начать воспроизведение. Трек будет пропущен.')
  }

  private releaseAudio(): void {
    if (!this.audio) {
      return
    }

    this.disposeAudioElement(this.audio)
    this.audioTrackKey = null
    this.pendingAudioStart = null
  }

  private checkCrossfade(currentTime: number, duration: number): void {
    if (this.crossfadeTriggered || this.crossfadePending || this.crossfadeTimer !== null || !this.currentTrack) {
      return
    }
    if (!Number.isFinite(duration) || duration <= 0) {
      return
    }
    if (this.currentTrack.source === 'youtube') {
      if (!this.ytIsPlaying) {
        return
      }
    } else if (!this.audio || this.audio.paused) {
      return
    }

    const remaining = duration - currentTime
    if (remaining > CROSSFADE_LEAD_SECONDS || remaining <= 0.15) {
      return
    }

    const nextTrack = this.preloadTracks[0]
    if (!nextTrack || !this.isReadyForCrossfade(nextTrack)) {
      return
    }

    this.crossfadeTriggered = true
    this.stopYouTubePolling()
    this.clearYouTubeWatchdog()
    this.ytIsPlaying = false

    if (this.currentTrack.source === 'youtube') {
      this.crossfadeOutgoingYtSlot = this.activeYtSlot
      this.ytFadingSlots.add(this.activeYtSlot)
    } else {
      this.crossfadeOutgoingAudio = this.audio
    }

    this.crossfadePending = true
    this.autoAdvanceAwaitingLoad = true
    this.events.onAutoAdvance()
  }

  private isReadyForCrossfade(track: Track): boolean {
    const key = trackKey(track)
    if (track.source === 'internetArchive') {
      const audio = this.preloadAudios.get(key)
      return Boolean(audio && audio.readyState >= 2)
    }

    for (let slot = 0; slot < YT_SLOT_COUNT; slot++) {
      if (slot !== this.activeYtSlot &&
          !this.ytFadingSlots.has(slot) &&
          this.ytLoadedKeys[slot] === key &&
          this.ytPrimedSlots.has(slot) &&
          this.ytPlayers[slot]) {
        return true
      }
    }
    return false
  }

  private beginCrossfadeIfPending(): void {
    if (!this.crossfadePending || this.crossfadeTimer !== null) {
      return
    }

    this.crossfadePending = false
    const target = this.volume
    const startedAt = performance.now()
    const outgoingAudio = this.crossfadeOutgoingAudio
    const outgoingSlot = this.crossfadeOutgoingYtSlot

    this.crossfadeTimer = window.setInterval(() => {
      const progress = Math.min(1, (performance.now() - startedAt) / CROSSFADE_DURATION_MS)
      this.setOutgoingVolume(1 - progress, target, outgoingAudio, outgoingSlot)
      this.setActiveVolume(progress * target)
      if (progress >= 1) {
        this.finishCrossfade()
      }
    }, 50)
  }

  private setOutgoingVolume(
    factor: number,
    target: number,
    outgoingAudio: HTMLAudioElement | null,
    outgoingSlot: number | null,
  ): void {
    if (outgoingAudio) {
      outgoingAudio.volume = Math.max(0, Math.min(1, (target / 100) * factor))
    }
    if (outgoingSlot !== null) {
      try {
        this.ytPlayers[outgoingSlot]?.setVolume(Math.max(0, Math.min(100, Math.round(target * factor))))
      } catch {
        // ignore
      }
    }
  }

  private setActiveVolume(factor: number): void {
    const current = this.currentTrack
    if (!current) {
      return
    }

    if (current.source === 'youtube') {
      try {
        this.activeYouTubePlayer()?.setVolume(Math.max(0, Math.min(100, Math.round(this.volume * factor))))
      } catch {
        // ignore
      }
      return
    }

    if (this.audio) {
      this.audio.volume = Math.max(0, Math.min(1, (this.volume / 100) * factor))
    }
  }

  private applyActiveTargetVolume(): void {
    this.setActiveVolume(1)
  }

  private finishCrossfade(): void {
    if (this.crossfadeTimer !== null) {
      window.clearInterval(this.crossfadeTimer)
      this.crossfadeTimer = null
    }

    this.stopOutgoing()
    this.applyActiveTargetVolume()
    this.applyPreloadYouTubeSlots()
    this.primePendingYouTubeSlots()
    this.notifyPreloadState()
  }

  private cancelCrossfade(stopOutgoing: boolean): void {
    if (this.crossfadeTimer !== null) {
      window.clearInterval(this.crossfadeTimer)
      this.crossfadeTimer = null
    }
    this.crossfadePending = false
    this.autoAdvanceAwaitingLoad = false

    if (stopOutgoing) {
      this.stopOutgoing()
    } else {
      this.crossfadeOutgoingAudio = null
      this.crossfadeOutgoingYtSlot = null
    }

    this.applyActiveTargetVolume()
    this.notifyPreloadState()
  }

  private stopOutgoing(): void {
    const outgoingAudio = this.crossfadeOutgoingAudio
    const outgoingSlot = this.crossfadeOutgoingYtSlot
    this.crossfadeOutgoingAudio = null
    this.crossfadeOutgoingYtSlot = null

    if (outgoingAudio) {
      this.disposeAudioElement(outgoingAudio)
    }

    if (outgoingSlot !== null) {
      this.resetYtSlot(outgoingSlot)
      this.ytFadingSlots.delete(outgoingSlot)
    }
  }

  private async playYouTube(track: Track, startAt: number): Promise<void> {
    try {
      const slot = this.activeYtSlot
      const player = await this.ensureYouTubePlayer(slot)
      if (this.currentTrack?.id !== track.id || track.source !== 'youtube') {
        return
      }

      this.stopYouTubePlayback()
      this.ytIsPlaying = false
      this.ytHasVideo = true
      const key = trackKey(track)
      this.ytSlotKeys[slot] = key
      this.ytLoadedKeys[slot] = null
      player.setVolume(this.crossfadePending ? 0 : this.volume)
      player.loadVideoById({ videoId: track.sourceKey, startSeconds: Math.max(0, startAt) })
      this.ytLoadedKeys[slot] = key
      this.startYouTubePolling()
      this.startYouTubeWatchdog()
      this.refreshVideoDisplay()
    } catch (error) {
      if (this.currentTrack?.id !== track.id) {
        return
      }
      this.cancelCrossfade(true)
      this.events.onLoading(false)
      const message = error instanceof Error && error.message
        ? error.message
        : 'Не удалось запустить YouTube-плеер. Трек будет пропущен.'
      this.events.onError(message)
    }
  }

  private loadYouTubeApi(): Promise<void> {
    if (window.YT?.Player) {
      return Promise.resolve()
    }

    if (this.ytApiPromise) {
      return this.ytApiPromise
    }

    this.ytApiPromise = new Promise<void>((resolve, reject) => {
      const script = document.createElement('script')
      let settled = false
      let pollTimer: number | null = null
      let timeoutTimer: number | null = null

      const cleanup = () => {
        if (pollTimer !== null) {
          window.clearInterval(pollTimer)
          pollTimer = null
        }
        if (timeoutTimer !== null) {
          window.clearTimeout(timeoutTimer)
          timeoutTimer = null
        }
      }

      const finish = () => {
        if (settled || !window.YT?.Player) {
          return
        }
        settled = true
        cleanup()
        resolve()
      }

      const fail = (message: string) => {
        if (settled) {
          return
        }
        settled = true
        cleanup()
        script.remove()
        this.ytApiPromise = null
        reject(new Error(message))
      }

      timeoutTimer = window.setTimeout(
        () => fail('YouTube не отвечает. Проверьте доступ к youtube.com и попробуйте снова.'),
        30_000,
      )

      pollTimer = window.setInterval(finish, 50)

      const previousReady = window.onYouTubeIframeAPIReady
      window.onYouTubeIframeAPIReady = () => {
        previousReady?.()
        finish()
      }

      script.src = 'https://www.youtube.com/iframe_api'
      script.async = true
      script.onload = () => finish()
      script.onerror = () => fail('Не удалось загрузить YouTube IFrame API. Проверьте доступ к youtube.com.')
      document.head.appendChild(script)
    })

    return this.ytApiPromise
  }

  private ensureYouTubePlayer(slot: number): Promise<YouTubePlayer> {
    const existing = this.ytPlayers[slot]
    if (existing) {
      return Promise.resolve(existing)
    }

    const pending = this.ytPlayerPromises[slot]
    if (pending) {
      return pending
    }

    const containerId = this.ytContainerIds[slot]
    const promise = (async () => {
      await this.loadYouTubeApi()
      const yt = window.YT
      if (!yt) {
        throw new Error('YouTube IFrame API недоступен.')
      }

      if (!document.getElementById(containerId)) {
        const host = document.createElement('div')
        host.id = containerId
        host.setAttribute('aria-hidden', 'true')
        document.body.appendChild(host)
      }

      const player = await new Promise<YouTubePlayer>((resolve, reject) => {
        let settled = false
        const timeout = window.setTimeout(() => {
          if (settled) {
            return
          }
          settled = true
          reject(new Error('YouTube-плеер не ответил. Проверьте доступ к youtube.com.'))
        }, 25_000)

        new yt.Player(containerId, {
          height: '1',
          width: '1',
          playerVars: {
            autoplay: 0,
            controls: 0,
            disablekb: 1,
            playsinline: 1,
            rel: 0,
            origin: window.location.origin,
          },
          events: {
            onReady: (event) => {
              if (settled) {
                return
              }
              settled = true
              window.clearTimeout(timeout)
              resolve(event.target)
            },
            onStateChange: (event) => this.handleYouTubeState(slot, event),
            onError: (event) => this.handleYouTubeError(slot, event),
          },
        })
      })

      this.ytPlayers[slot] = player
      player.setVolume(this.volume)
      return player
    })().catch((error: unknown) => {
      this.ytPlayerPromises[slot] = null
      this.ytPlayers[slot] = null
      document.getElementById(containerId)?.remove()
      throw error
    })

    this.ytPlayerPromises[slot] = promise
    return promise
  }

  private handleYouTubeState(slot: number, event: YouTubeStateEvent): void {
    if (slot !== this.activeYtSlot) {
      if (
        this.ytPrebufferingSlots.has(slot) &&
        event.data === YT_STATE_PLAYING &&
        !this.ytPrebufferTimers.has(slot)
      ) {
        const timer = window.setTimeout(() => {
          this.ytPrebufferTimers.delete(slot)
          if (!this.ytPrebufferingSlots.has(slot) || slot === this.activeYtSlot) {
            return
          }
          try {
            event.target.pauseVideo()
          } catch {
            // ignore
          }
          this.ytPrebufferingSlots.delete(slot)
          this.ytPrimedSlots.add(slot)
          this.notifyPreloadState()
          this.primePendingYouTubeSlots()
        }, PREBUFFER_SETTLE_MS)
        this.ytPrebufferTimers.set(slot, timer)
      }
      return
    }

    if (this.currentTrack?.source !== 'youtube') {
      return
    }

    switch (event.data) {
      case YT_STATE_PLAYING:
        this.ytIsPlaying = true
        this.clearYouTubeWatchdog()
        this.events.onLoading(false)
        this.events.onPlaying()
        this.startYouTubePolling()
        this.beginCrossfadeIfPending()
        break
      case YT_STATE_PAUSED:
        this.ytIsPlaying = false
        this.clearYouTubeWatchdog()
        this.stopYouTubePolling()
        this.events.onPaused()
        break
      case YT_STATE_BUFFERING:
        this.events.onLoading(true)
        break
      case YT_STATE_ENDED: {
        this.ytIsPlaying = false
        this.clearYouTubeWatchdog()
        this.stopYouTubePolling()
        const duration = this.safeYouTubeDuration() || this.currentTrack.durationSeconds
        this.events.onTime(duration, duration)
        if (!this.crossfadeTriggered) {
          this.events.onEnded()
        }
        break
      }
      default:
        break
    }
  }

  private handleYouTubeError(slot: number, event: YouTubeErrorEvent): void {
    if (slot !== this.activeYtSlot || this.currentTrack?.source !== 'youtube') {
      if (slot !== this.activeYtSlot) {
        this.resetYtSlot(slot)
        this.notifyPreloadState()
        this.primePendingYouTubeSlots()
      }
      return
    }

    this.cancelCrossfade(true)
    this.ytIsPlaying = false
    this.clearYouTubeWatchdog()
    this.stopYouTubePolling()
    this.events.onLoading(false)
    const message = event.data === 101 || event.data === 150
      ? 'YouTube запретил встраивание этого видео. Трек будет пропущен.'
      : 'YouTube не смог воспроизвести этот трек. Он будет пропущен.'
    this.events.onError(message)
  }

  private stopYouTubePlayback(): void {
    this.ytIsPlaying = false
    this.clearYouTubeWatchdog()
    this.stopYouTubePolling()
    try {
      this.activeYouTubePlayer()?.pauseVideo()
    } catch {
      // ignore
    }
  }

  private startYouTubePolling(): void {
    this.stopYouTubePolling()
    this.ytPollTimer = window.setInterval(() => {
      const player = this.activeYouTubePlayer()
      if (this.currentTrack?.source !== 'youtube' || !player) {
        return
      }
      try {
        const trackId = this.currentTrack.id
        const duration = this.safeYouTubeDuration()
        const effectiveDuration = duration > 0 ? duration : this.currentTrack.durationSeconds
        const currentTime = player.getCurrentTime()
        this.checkCrossfade(currentTime, effectiveDuration)
        if (this.currentTrack?.id !== trackId) {
          return
        }
        this.events.onTime(currentTime, effectiveDuration)
      } catch {
        return
      }
    }, 250)
  }

  private stopYouTubePolling(): void {
    if (this.ytPollTimer !== null) {
      window.clearInterval(this.ytPollTimer)
      this.ytPollTimer = null
    }
  }

  private startYouTubeWatchdog(): void {
    this.clearYouTubeWatchdog()
    this.ytWatchdogTimer = window.setTimeout(() => {
      this.ytWatchdogTimer = null
      if (this.ytIsPlaying || this.currentTrack?.source !== 'youtube') {
        return
      }
      this.cancelCrossfade(true)
      this.stopYouTubePolling()
      this.events.onLoading(false)
      this.events.onPaused()
    }, 12_000)
  }

  private clearYouTubeWatchdog(): void {
    if (this.ytWatchdogTimer !== null) {
      window.clearTimeout(this.ytWatchdogTimer)
      this.ytWatchdogTimer = null
    }
  }

  private safeYouTubeDuration(): number {
    try {
      const duration = this.activeYouTubePlayer()?.getDuration() ?? 0
      return Number.isFinite(duration) && duration > 0 ? duration : 0
    } catch {
      return 0
    }
  }
}

let engineInstance: PlayerEngine | null = null

export function getPlayerEngine(): PlayerEngine {
  if (!engineInstance) {
    engineInstance = new PlayerEngine()
  }
  return engineInstance
}
