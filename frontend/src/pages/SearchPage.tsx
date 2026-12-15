import { useState } from 'react'
import type { FormEvent } from 'react'
import { useMutation, useQuery, keepPreviousData } from '@tanstack/react-query'
import { LoaderCircle, MonitorPlay, Search, SearchX, X } from 'lucide-react'
import * as api from '../api/client'
import { TrackList } from '../components/TrackList'
import { EmptyState, ErrorState, LoadingState, WarningsBanner } from '../components/StateViews'
import { useDebouncedValue } from '../hooks/useDebouncedValue'
import { errorMessage } from '../lib/format'
import { usePlayerStore } from '../store/player'
import { useSourcesStore } from '../store/sources'
import { pushToast } from '../store/toasts'

export function SearchPage() {
  const [query, setQuery] = useState('')
  const [youtubeUrl, setYoutubeUrl] = useState('')
  const debouncedQuery = useDebouncedValue(query.trim(), 450)
  const selected = useSourcesStore((state) => state.selected)
  const selectedKey = selected.join(',')
  const playQueue = usePlayerStore((state) => state.playQueue)

  const searchQuery = useQuery({
    queryKey: ['search', debouncedQuery, selectedKey],
    queryFn: () => api.searchTracks(debouncedQuery, selected),
    enabled: debouncedQuery.length > 0,
    placeholderData: keepPreviousData,
  })

  const resolveMutation = useMutation({
    mutationFn: (url: string) => api.resolveYouTube(url),
    onSuccess: (track) => {
      setYoutubeUrl('')
      pushToast(`Видео добавлено: ${track.title}`, 'success')
      playQueue([track], 0, 'list')
    },
    onError: (error) => {
      pushToast(errorMessage(error, 'Не удалось добавить видео по ссылке.'), 'error')
    },
  })

  const trimmedQuery = query.trim()
  const isTyping = trimmedQuery.length > 0 && debouncedQuery.length === 0
  const isDebouncing = trimmedQuery.length > 0 && trimmedQuery !== debouncedQuery

  const handleSearchSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
  }

  const handleResolveSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const url = youtubeUrl.trim()
    if (!url) {
      pushToast('Вставьте ссылку на видео YouTube.', 'info')
      return
    }
    resolveMutation.mutate(url)
  }

  return (
    <div className="page search-page">
      <header className="page-header">
        <div>
          <p className="eyebrow">Поиск</p>
          <h1>Найдите свой трек</h1>
        </div>
      </header>

      <form className="search-box" onSubmit={handleSearchSubmit} role="search">
        <Search className="search-box__icon" size={22} aria-hidden="true" />
        <input
          className="search-box__input"
          type="search"
          value={query}
          onChange={(event) => setQuery(event.target.value)}
          placeholder="Трек, исполнитель или жанр…"
          aria-label="Поисковый запрос"
          autoComplete="off"
          spellCheck={false}
        />
        {query.length > 0 ? (
          <button
            type="button"
            className="search-box__clear"
            onClick={() => setQuery('')}
            aria-label="Очистить поиск"
          >
            <X size={18} aria-hidden="true" />
          </button>
        ) : null}
      </form>

      {trimmedQuery.length === 0 ? (
        <div className="search-idle">
          <div className="search-idle__icon">
            <Search size={26} aria-hidden="true" />
          </div>
          <h3>Введите запрос</h3>
        </div>
      ) : isTyping ? (
        <LoadingState label="Ищем…" />
      ) : searchQuery.isPending ? (
        <LoadingState label="Ищем треки…" />
      ) : searchQuery.isError ? (
        <ErrorState
          message={errorMessage(searchQuery.error, 'Не удалось выполнить поиск.')}
          onRetry={() => void searchQuery.refetch()}
        />
      ) : (
        <>
          <WarningsBanner warnings={searchQuery.data.warnings} />
          <div className="list-toolbar">
            <span>Результатов: {searchQuery.data.items.length}</span>
            {searchQuery.isFetching || isDebouncing ? (
              <span className="list-toolbar__loading">
                <LoaderCircle className="spin" size={14} aria-hidden="true" />
                Обновляем выдачу…
              </span>
            ) : null}
          </div>

          {searchQuery.data.items.length === 0 ? (
            <EmptyState
              icon={SearchX}
              title="Ничего не нашлось"
              description="Попробуйте изменить запрос или включить другие источники."
            />
          ) : (
            <TrackList tracks={searchQuery.data.items} />
          )}
        </>
      )}

      <section className="youtube-link-card">
        <div className="youtube-link-card__head">
          <span className="youtube-link-card__icon">
            <MonitorPlay size={20} aria-hidden="true" />
          </span>
          <h2>Добавить видео по ссылке</h2>
        </div>
        <form className="youtube-link-form" onSubmit={handleResolveSubmit}>
          <input
            className="input"
            type="url"
            value={youtubeUrl}
            onChange={(event) => setYoutubeUrl(event.target.value)}
            placeholder="https://youtu.be/…"
            aria-label="Ссылка на видео YouTube"
            autoComplete="off"
          />
          <button
            type="submit"
            className="btn btn--primary"
            disabled={resolveMutation.isPending}
          >
            {resolveMutation.isPending ? (
              <LoaderCircle className="spin" size={17} aria-hidden="true" />
            ) : (
              <MonitorPlay size={17} aria-hidden="true" />
            )}
            {resolveMutation.isPending ? 'Добавляем…' : 'Добавить'}
          </button>
        </form>
      </section>
    </div>
  )
}
