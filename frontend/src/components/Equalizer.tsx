export function Equalizer({ active = true }: { active?: boolean }) {
  return (
    <span className={`equalizer ${active ? 'is-active' : ''}`} aria-hidden="true">
      <span />
      <span />
      <span />
    </span>
  )
}
