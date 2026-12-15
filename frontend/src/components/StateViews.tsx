import type { ReactNode } from 'react'
import { Info, LoaderCircle, RefreshCw } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'

export function LoadingState({ label = 'Загружаем…', hint }: { label?: string; hint?: string }) {
  return (
    <div className="state-view" role="status">
      <LoaderCircle className="spin" size={26} aria-hidden="true" />
      <div>
        <p className="state-view__title">{label}</p>
        {hint ? <p className="state-view__hint">{hint}</p> : null}
      </div>
    </div>
  )
}

export function ErrorState({ message, onRetry }: { message: string; onRetry?: () => void }) {
  return (
    <div className="state-view state-view--error" role="alert">
      <Info size={24} aria-hidden="true" />
      <div>
        <p className="state-view__title">{message}</p>
        {onRetry ? (
          <button type="button" className="btn btn--ghost btn--sm" onClick={onRetry}>
            <RefreshCw size={15} aria-hidden="true" />
            Повторить
          </button>
        ) : null}
      </div>
    </div>
  )
}

export function EmptyState({
  icon: Icon,
  title,
  description,
  action,
}: {
  icon: LucideIcon
  title: string
  description: string
  action?: ReactNode
}) {
  return (
    <div className="empty-state">
      <div className="empty-state__icon">
        <Icon size={28} aria-hidden="true" />
      </div>
      <h3>{title}</h3>
      <p>{description}</p>
      {action ? <div className="empty-state__action">{action}</div> : null}
    </div>
  )
}

export function WarningsBanner({ warnings }: { warnings: string[] }) {
  if (warnings.length === 0) {
    return null
  }

  return (
    <div className="alert alert--warning" role="status">
      <Info size={18} aria-hidden="true" />
      <div>
        <strong>Некоторые источники недоступны</strong>
        <ul>
          {warnings.map((warning) => (
            <li key={warning}>{warning}</li>
          ))}
        </ul>
      </div>
    </div>
  )
}
