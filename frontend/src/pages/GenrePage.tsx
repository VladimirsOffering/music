import type { CSSProperties } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useQuery, keepPreviousData } from '@tanstack/react-query'
import { ArrowLeft, Compass, LoaderCircle, RefreshCw, SearchX } from 'lucide-react'
import * as api from '../api/client'
import { TrackList } from '../components/TrackList'
import { EmptyState, ErrorState, LoadingState, WarningsBanner } from '../components/StateViews'
import { useMeta } from '../hooks/useMeta'
import { errorMessage } from '../lib/format'
import { genreLabel, getGenreTheme } from '../lib/genres'
import { useSourcesStore } from '../store/sources'

export function GenrePage() {
  const { slug = '' } = useParams()
  const { data: meta } = useMeta()
  const selected = useSourcesStore((state) => state.selected)
  const selectedKey = selected.join(',')

  const genre = meta?.genres.find((item) => item.slug === slug)
  const theme = getGenreTheme(slug)
  const Icon = theme.icon
  const genreKnown = !meta || Boolean(genre)

  const query = useQuery({
    queryKey: ['catalog', slug, selectedKey],
    queryFn: () => api.getCatalog({ genre: slug, sources: selected, limit: 60 }),
    enabled: Boolean(slug) && genreKnown,
    placeholderData: keepPreviousData,
    staleTime: 2 * 60_000,
  })

  return (
    <div className="page">
      <Link to="/catalog" className="back-link">
        <ArrowLeft size={16} aria-hidden="true" />
        Все жанры
      </Link>

      {!genreKnown ? (
        <EmptyState
          icon={Compass}
          title="Жанр не найден"
          description="Возможно, ссылка устарела. Вернитесь в каталог и выберите жанр из списка."
          action={
            <Link to="/catalog" className="btn btn--primary">
              В каталог
            </Link>
          }
        />
      ) : (
        <>
          <header
            className="genre-hero"
            style={{ '--genre-accent': theme.accent } as CSSProperties}
          >
            <span className="genre-hero__icon">
              <Icon size={26} aria-hidden="true" />
            </span>
            <div>
              <p className="eyebrow">Жанр</p>
              <h1>{genre?.name ?? genreLabel(slug)}</h1>
              <p>{theme.description}</p>
            </div>
          </header>

          {query.isPending ? (
            <LoadingState label="Загружаем треки…" />
          ) : query.isError ? (
            <ErrorState
              message={errorMessage(query.error, 'Не удалось загрузить треки жанра.')}
              onRetry={() => void query.refetch()}
            />
          ) : (
            <>
              <WarningsBanner warnings={query.data.warnings} />

              {query.data.items.length === 0 ? (
                <EmptyState
                  icon={SearchX}
                  title="В этом жанре пока нет треков"
                  description="Попробуйте включить другой источник или обновить загрузку."
                  action={
                    <button
                      type="button"
                      className="btn btn--ghost"
                      onClick={() => void query.refetch()}
                    >
                      <RefreshCw size={16} aria-hidden="true" />
                      Обновить
                    </button>
                  }
                />
              ) : (
                <>
                  <div className="list-toolbar">
                    <span>Треков: {query.data.items.length}</span>
                    {query.isFetching ? (
                      <span className="list-toolbar__loading">
                        <LoaderCircle className="spin" size={14} aria-hidden="true" />
                        Обновляем выдачу…
                      </span>
                    ) : null}
                  </div>
                  <TrackList tracks={query.data.items} />
                </>
              )}
            </>
          )}
        </>
      )}
    </div>
  )
}
