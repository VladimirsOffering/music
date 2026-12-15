import { Archive, MonitorPlay } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import type { SourceId } from '../types'

const sourceConfig: Record<SourceId, { label: string; icon: LucideIcon }> = {
  internetArchive: { label: 'Internet Archive', icon: Archive },
  youtube: { label: 'YouTube', icon: MonitorPlay },
}

export function SourceBadge({ source }: { source: SourceId }) {
  const config = sourceConfig[source] ?? sourceConfig.internetArchive
  const Icon = config.icon

  return (
    <span className={`source-badge source-badge--${source}`} title={`Источник: ${config.label}`}>
      <Icon size={12} aria-hidden="true" />
      <span>{config.label}</span>
    </span>
  )
}
