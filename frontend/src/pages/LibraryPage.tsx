import { useState } from 'react'
import type { FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { EyeOff, Heart, LibraryBig, LoaderCircle, MonitorPlay, Radio } from 'lucide-react'
import * as api from '../api/client'
import { TrackList } from '../components/TrackList'
import { EmptyState, ErrorState, LoadingState } from '../components/StateViews'
import { errorMessage } from '../lib/format'
import { pushToast } from '../store/toasts'
import type { YandexImportResponse } from '../types'

const libraryCopy = {
  likes: {
    eyebrow: 'Коллекция',
    title: 'Понравившиеся',
  },
  hidden: {
    eyebrow: 'Коллекция',
    title: 'Скрытые',
  },
} as const

export function LibraryPage({ kind }: { kind: 'likes' | 'hidden' }) {
  const copy = libraryCopy[kind]
  const isHidden = kind === 'hidden'
  const queryClient = useQueryClient()
  const [importUrl, setImportUrl] = useState('')
  const [importResult, setImportResult] = useState<YandexImportResponse | null>(null)

  const query = useQuery({
    queryKey: ['library', kind],
    queryFn: () => api.getLibrary(kind),
    staleTime: 15_000,
  })

  const importMutation = useMutation({
    mutationFn: (url: string) => api.importYandexPlaylist(url),
    onSuccess: (result) => {
      setImportResult(result)
      pushToast(
        `Импортировано ${result.imported} из ${result.total} треков.`,
        result.imported > 0 ? 'success' : 'warning',
      )
      void queryClient.invalidateQueries({ queryKey: ['library'] })
      void queryClient.invalidateQueries({ queryKey: ['catalog'] })
      void queryClient.invalidateQueries({ queryKey: ['search'] })
    },
    onError: (error) => {
      pushToast(errorMessage(error, 'Не удалось импортировать плейлист.'), 'error')
    },
  })

  const handleImport = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const url = importUrl.trim()
    if (!url) {
      pushToast('Вставьте ссылку на плейлист Яндекс Музыки.', 'info')
      return
    }
    importMutation.mutate(url)
  }

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <p className="eyebrow">{copy.eyebrow}</p>
          <h1>{copy.title}</h1>
        </div>
      </header>

      {!isHidden ? (
        <section className="import-card" aria-label="Импорт из Яндекс Музыки">
          <h2 className="import-card__title">Импорт из Яндекс Музыки</h2>
          <form className="import-form" onSubmit={handleImport}>
            <div className="import-form__field">
              <span className="import-form__icon">
                <MonitorPlay size={18} aria-hidden="true" />
              </span>
              <input
                className="input import-form__input"
                type="url"
                value={importUrl}
                onChange={(event) => setImportUrl(event.target.value)}
                placeholder="https://music.yandex.ru/playlists/…"
                aria-label="Ссылка на плейлист Яндекс Музыки"
                autoComplete="off"
                disabled={importMutation.isPending}
              />
            </div>
            <button type="submit" className="btn btn--primary" disabled={importMutation.isPending}>
              {importMutation.isPending ? (
                <LoaderCircle className="spin" size={17} aria-hidden="true" />
              ) : (
                <MonitorPlay size={17} aria-hidden="true" />
              )}
              {importMutation.isPending ? 'Импортируем…' : 'Импортировать'}
            </button>
          </form>

          {importResult ? (
            <div className="import-result" role="status">
              <p className="import-result__summary">
                Импортировано <strong>{importResult.imported}</strong> из{' '}
                <strong>{importResult.total}</strong> треков
                {importResult.skipped.length > 0
                  ? ` · не найдено на YouTube: ${importResult.skipped.length}`
                  : ''}
                .
              </p>
              {importResult.skipped.length > 0 ? (
                <details className="import-result__details">
                  <summary>Показать ненайденные треки</summary>
                  <ul>
                    {importResult.skipped.map((item, index) => (
                      <li key={`${item.title}-${index}`}>
                        <strong>{item.artists.join(', ')}</strong> — {item.title}
                        <span className="import-result__reason">{item.reason}</span>
                      </li>
                    ))}
                  </ul>
                </details>
              ) : null}
            </div>
          ) : null}
        </section>
      ) : null}

      {query.isPending ? (
        <LoadingState label="Загружаем коллекцию…" />
      ) : query.isError ? (
        <ErrorState
          message={errorMessage(query.error, 'Не удалось загрузить коллекцию.')}
          onRetry={() => void query.refetch()}
        />
      ) : query.data.items.length === 0 ? (
        isHidden ? (
          <EmptyState
            icon={EyeOff}
            title="Скрытых треков нет"
            description="Дизлайкнутые треки появятся здесь, и их можно будет вернуть."
            action={
              <Link to="/catalog" className="btn btn--ghost">
                <LibraryBig size={17} aria-hidden="true" />
                В каталог
              </Link>
            }
          />
        ) : (
          <EmptyState
            icon={Heart}
            title="Пока нет понравившихся треков"
            description="Лайкайте треки, чтобы они появились здесь."
            action={
              <Link to="/radio" className="btn btn--primary">
                <Radio size={17} aria-hidden="true" />
                Включить радио
              </Link>
            }
          />
        )
      ) : (
        <>
          <div className="list-toolbar">
            <span>Треков: {query.data.items.length}</span>
            {query.isFetching ? (
              <span className="list-toolbar__loading">
                <LoaderCircle className="spin" size={14} aria-hidden="true" />
                Обновляем…
              </span>
            ) : null}
          </div>
          <TrackList tracks={query.data.items} variant={isHidden ? 'hidden' : 'default'} />
        </>
      )}
    </div>
  )
}
