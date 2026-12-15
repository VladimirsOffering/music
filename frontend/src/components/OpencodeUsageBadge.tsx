import { useOpencodeUsage } from '../hooks/useOpencodeUsage'

const fullNumber = new Intl.NumberFormat('ru-RU')
const compactNumber = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 1 })
const megaNumber = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 2 })

function formatTokens(value: number): string {
  if (value < 1000) {
    return fullNumber.format(value)
  }
  if (value < 1_000_000) {
    return `${compactNumber.format(value / 1000)}K`
  }
  return `${megaNumber.format(value / 1_000_000)}M`
}

export function OpencodeUsageBadge() {
  const usage = useOpencodeUsage()
  if (!usage.visible) {
    return null
  }

  const breakdown = [
    `Вход: ${fullNumber.format(usage.input)}`,
    `Выход: ${fullNumber.format(usage.output)}`,
    `Reasoning: ${fullNumber.format(usage.reasoning)}`,
    `Кэш чтение: ${fullNumber.format(usage.cacheRead)}`,
    `Кэш запись: ${fullNumber.format(usage.cacheWrite)}`,
  ].join(' · ')

  return (
    <div
      className="usage-chip"
      title={breakdown}
      aria-label={`Расход токенов opencode за текущую сессию: ${fullNumber.format(usage.total)}. ${breakdown}`}
    >
      <span className="usage-chip__label">opencode</span>
      <span className="usage-chip__value">{formatTokens(usage.total)} токенов</span>
    </div>
  )
}
