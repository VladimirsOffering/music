import type { CSSProperties } from 'react'
import { Link } from 'react-router-dom'
import { ChevronRight } from 'lucide-react'
import { ErrorState, LoadingState } from '../components/StateViews'
import { useMeta } from '../hooks/useMeta'
import { errorMessage } from '../lib/format'
import { getGenreTheme } from '../lib/genres'

export function CatalogPage() {
  const { data: meta, isPending, error, refetch } = useMeta()

  if (isPending) {
    return (
      <div className="page">
        <LoadingState label="Загружаем жанры…" />
      </div>
    )
  }

  if (error || !meta) {
    return (
      <div className="page">
        <ErrorState
          message={errorMessage(error, 'Не удалось загрузить список жанров.')}
          onRetry={() => void refetch()}
        />
      </div>
    )
  }

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <p className="eyebrow">Каталог</p>
          <h1>Музыка по жанрам</h1>
        </div>
      </header>

      <div className="genre-grid">
        {meta.genres.map((genre) => {
          const theme = getGenreTheme(genre.slug)
          const Icon = theme.icon

          return (
            <Link
              key={genre.slug}
              to={`/catalog/${genre.slug}`}
              className="genre-card"
              style={{ '--genre-accent': theme.accent } as CSSProperties}
            >
              <span className="genre-card__icon">
                <Icon size={20} aria-hidden="true" />
              </span>
              <span className="genre-card__body">
                <span className="genre-card__name">{genre.name}</span>
                <span className="genre-card__more">Открыть жанр</span>
              </span>
              <ChevronRight className="genre-card__arrow" size={18} aria-hidden="true" />
              <Icon className="genre-card__ghost" size={96} aria-hidden="true" />
            </Link>
          )
        })}
      </div>
    </div>
  )
}
