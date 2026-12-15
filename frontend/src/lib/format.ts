import type { SourceId } from '../types'

export function formatDuration(totalSeconds: number, unknownLabel = '—'): string {
  if (!Number.isFinite(totalSeconds) || totalSeconds <= 0) {
    return unknownLabel
  }

  const whole = Math.floor(totalSeconds)
  const seconds = whole % 60
  const minutes = Math.floor(whole / 60) % 60
  const hours = Math.floor(whole / 3600)

  if (hours > 0) {
    return `${hours}:${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`
  }

  return `${minutes}:${String(seconds).padStart(2, '0')}`
}

export function sourceLabel(source: SourceId): string {
  return source === 'youtube' ? 'YouTube' : 'Internet Archive'
}

export function errorMessage(error: unknown, fallback: string): string {
  return error instanceof Error && error.message ? error.message : fallback
}
