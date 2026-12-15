export type SourceId = 'internetArchive' | 'youtube'

export type FeedbackValue = 'like' | 'dislike' | null

export interface Genre {
  slug: string
  name: string
}

export interface SourceInfo {
  id: SourceId
  name: string
}

export interface Meta {
  genres: Genre[]
  sources: SourceInfo[]
}

export interface Track {
  id: number
  source: SourceId
  sourceKey: string
  title: string
  artist: string
  album: string | null
  artworkUrl: string | null
  durationSeconds: number
  streamUrl: string | null
  sourcePageUrl: string | null
  genres: string[]
  feedback: FeedbackValue
}

export interface TrackListResponse {
  items: Track[]
  warnings: string[]
}

export interface RadioStartResponse {
  sessionId: string
  items: Track[]
  warnings: string[]
}

export interface RadioRefillResponse {
  items: Track[]
  warnings: string[]
}

export interface YandexImportSkippedTrack {
  title: string
  artists: string[]
  reason: string
}

export interface YandexImportResponse {
  playlistTitle: string
  total: number
  imported: number
  skipped: YandexImportSkippedTrack[]
}

export interface OpencodeUsageResponse {
  enabled: boolean
  input: number
  output: number
  reasoning: number
  cacheRead: number
  cacheWrite: number
  total: number
}

export interface OpencodePromptResponse {
  prompt: string
  maxLength: number
}
