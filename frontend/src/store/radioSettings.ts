import { create } from 'zustand'
import { persist } from 'zustand/middleware'

interface RadioSettingsState {
  newSharePercent: number
  showVideo: boolean
  setNewSharePercent: (value: number) => void
  setShowVideo: (value: boolean) => void
}

export const useRadioSettingsStore = create<RadioSettingsState>()(
  persist(
    (set) => ({
      newSharePercent: 60,
      showVideo: false,
      setNewSharePercent: (value) => {
        const clamped = Math.max(0, Math.min(100, Math.round(value)))
        set({ newSharePercent: clamped })
      },
      setShowVideo: (value) => {
        set({ showVideo: value })
      },
    }),
    {
      name: 'volna-radio-settings-v1',
      version: 1,
      partialize: (state) => ({ newSharePercent: state.newSharePercent, showVideo: state.showVideo }),
      merge: (persistedState, currentState) => {
        const persisted = persistedState as { newSharePercent?: unknown; showVideo?: unknown } | undefined
        const value = typeof persisted?.newSharePercent === 'number' && Number.isFinite(persisted.newSharePercent)
          ? Math.max(0, Math.min(100, Math.round(persisted.newSharePercent)))
          : currentState.newSharePercent
        const showVideo = typeof persisted?.showVideo === 'boolean'
          ? persisted.showVideo
          : currentState.showVideo
        return { ...currentState, newSharePercent: value, showVideo }
      },
    },
  ),
)
