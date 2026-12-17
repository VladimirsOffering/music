import type {
  FeedbackValue,
  Meta,
  OpencodePromptResponse,
  OpencodeUsageResponse,
  RadioRefillResponse,
  RadioStartResponse,
  SourceId,
  Track,
  TrackListResponse,
  YandexImportResponse,
} from '../types'

export class ApiError extends Error {
  status: number

  constructor(message: string, status: number) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

interface RequestOptions {
  method?: string
  body?: unknown
}

async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const { method = 'GET', body } = options
  let response: Response

  try {
    response = await fetch(path, {
      method,
      headers: body !== undefined ? { 'Content-Type': 'application/json' } : undefined,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    })
  } catch {
    throw new ApiError(
      'Не удалось связаться с сервером. Убедитесь, что backend запущен.',
      0,
    )
  }

  if (response.status === 204) {
    return undefined as T
  }

  const text = await response.text()
  let payload: unknown = null
  if (text) {
    try {
      payload = JSON.parse(text) as unknown
    } catch {
      payload = null
    }
  }

  if (!response.ok) {
    let message = `Ошибка запроса (${response.status}).`
    if (payload && typeof payload === 'object') {
      const candidate = payload as Record<string, unknown>
      if (typeof candidate.error === 'string') {
        message = candidate.error
      } else if (typeof candidate.detail === 'string') {
        message = candidate.detail
      } else if (typeof candidate.title === 'string') {
        message = candidate.title
      }
    }
    throw new ApiError(message, response.status)
  }

  return payload as T
}

function sourceParam(sources: SourceId[]): string {
  return sources.join(',')
}

export function getMeta(): Promise<Meta> {
  return request<Meta>('/api/meta')
}

export function getCatalog(params: {
  genre: string
  sources: SourceId[]
  limit?: number
  offset?: number
}): Promise<TrackListResponse> {
  const query = new URLSearchParams({
    genre: params.genre,
    sources: sourceParam(params.sources),
  })
  if (params.limit !== undefined) {
    query.set('limit', String(params.limit))
  }
  if (params.offset !== undefined) {
    query.set('offset', String(params.offset))
  }
  return request<TrackListResponse>(`/api/catalog?${query.toString()}`)
}

export function searchTracks(query: string, sources: SourceId[]): Promise<TrackListResponse> {
  const params = new URLSearchParams({
    q: query,
    sources: sourceParam(sources),
  })
  return request<TrackListResponse>(`/api/search?${params.toString()}`)
}

export function setTrackFeedback(trackId: number, value: FeedbackValue): Promise<Track> {
  return request<Track>(`/api/tracks/${trackId}/feedback`, {
    method: 'PUT',
    body: { value },
  })
}

export function getLibrary(kind: 'likes' | 'hidden'): Promise<TrackListResponse> {
  return request<TrackListResponse>(`/api/library/${kind}`)
}

export function getOpencodeUsage(): Promise<OpencodeUsageResponse> {
  return request<OpencodeUsageResponse>('/api/opencode/usage')
}

export function getOpencodePrompt(): Promise<OpencodePromptResponse> {
  return request<OpencodePromptResponse>('/api/opencode/prompt')
}

export function saveOpencodePrompt(prompt: string): Promise<OpencodePromptResponse> {
  return request<OpencodePromptResponse>('/api/opencode/prompt', {
    method: 'PUT',
    body: { prompt },
  })
}

export function resetRadioHistory(): Promise<void> {
  return request<void>('/api/radio/reset-history', { method: 'POST' })
}

export function startRadio(
  sources: SourceId[],
  newShare = 0.6,
  diversity = 0.35,
): Promise<RadioStartResponse> {
  return request<RadioStartResponse>('/api/radio/sessions', {
    method: 'POST',
    body: { sources, newShare, diversity },
  })
}

export function refillRadio(
  sessionId: string,
  newShare = 0.6,
  diversity = 0.35,
): Promise<RadioRefillResponse> {
  return request<RadioRefillResponse>(`/api/radio/sessions/${encodeURIComponent(sessionId)}/refill`, {
    method: 'POST',
    body: { newShare, diversity },
  })
}

export function markUnplayable(trackId: number): Promise<void> {
  return request<void>(`/api/tracks/${trackId}/unplayable`, { method: 'POST' })
}

export function resolveYouTube(url: string): Promise<Track> {
  return request<Track>('/api/youtube/resolve', {
    method: 'POST',
    body: { url },
  })
}

export function importYandexPlaylist(url: string): Promise<YandexImportResponse> {
  return request<YandexImportResponse>('/api/import/yandex', {
    method: 'POST',
    body: { url },
  })
}
