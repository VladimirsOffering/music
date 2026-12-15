import { Archive, Check, MonitorPlay } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { useSourcesStore } from '../store/sources'
import { pushToast } from '../store/toasts'
import type { SourceId } from '../types'

const sourceOptions: { id: SourceId; label: string; icon: LucideIcon }[] = [
  { id: 'internetArchive', label: 'Internet Archive', icon: Archive },
  { id: 'youtube', label: 'YouTube', icon: MonitorPlay },
]

export function SourceSelector() {
  const selected = useSourcesStore((state) => state.selected)
  const toggle = useSourcesStore((state) => state.toggle)

  const handleToggle = (id: SourceId) => {
    if (selected.length === 1 && selected.includes(id)) {
      pushToast('Должен быть выбран хотя бы один источник.', 'info')
      return
    }
    toggle(id)
  }

  return (
    <div className="source-selector" role="group" aria-label="Источники музыки">
      <span className="source-selector__label">Источники</span>
      <div className="source-selector__options">
        {sourceOptions.map(({ id, label, icon: Icon }) => {
          const active = selected.includes(id)
          return (
            <button
              key={id}
              type="button"
              className={`source-toggle ${active ? 'is-active' : ''}`}
              aria-pressed={active}
              onClick={() => handleToggle(id)}
              title={active ? `Отключить ${label}` : `Включить ${label}`}
            >
              <Icon size={15} aria-hidden="true" />
              <span>{label}</span>
              {active ? <Check size={13} aria-hidden="true" /> : null}
            </button>
          )
        })}
      </div>
    </div>
  )
}
