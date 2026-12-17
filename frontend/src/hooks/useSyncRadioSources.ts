import { useEffect, useRef } from 'react'
import * as api from '../api/client'
import { errorMessage } from '../lib/format'
import { usePlayerStore } from '../store/player'
import { useRadioSettingsStore } from '../store/radioSettings'
import { useSourcesStore } from '../store/sources'
import { pushToast } from '../store/toasts'

export function useSyncRadioSources(): void {
  const selectedKey = useSourcesStore((state) => state.selected.join(','))
  const previousKey = useRef(selectedKey)

  useEffect(() => {
    if (previousKey.current === selectedKey) {
      return
    }
    previousKey.current = selectedKey

    const player = usePlayerStore.getState()
    const current = player.queue[player.currentIndex]
    const previousSessionId = player.radioSessionId
    if (player.context !== 'radio' || !previousSessionId || !current) {
      return
    }

    let cancelled = false
    const timer = window.setTimeout(() => {
      const sources = useSourcesStore.getState().selected
      const settings = useRadioSettingsStore.getState()
      const share = settings.newSharePercent / 100
      const diversity = settings.diversityPercent / 100
      void api
        .startRadio(sources, share, diversity)
        .then((response) => {
          if (cancelled) {
            return
          }
          for (const warning of response.warnings) {
            pushToast(warning, 'warning')
          }
          const latest = usePlayerStore.getState()
          if (latest.context !== 'radio' || latest.radioSessionId !== previousSessionId) {
            return
          }
          latest.applyRadioContinuation(response.sessionId, response.items)
        })
        .catch((error: unknown) => {
          if (!cancelled) {
            pushToast(errorMessage(error, 'Не удалось обновить радио под новые настройки.'), 'warning')
          }
        })
    }, 450)

    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [selectedKey])
}
