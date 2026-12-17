import { create } from 'zustand'
import { persist } from 'zustand/middleware'

interface RadioSettingsState {
  newSharePercent: number
  diversityPercent: number
  showVideo: boolean
  setNewSharePercent: (value: number) => void
  setDiversityPercent: (value: number) => void
  setShowVideo: (value: boolean) => void
}

export const useRadioSettingsStore = create<RadioSettingsState>()(
  persist(
    (set) => ({
      newSharePercent: 60,
      diversityPercent: 20,
      showVideo: false,
      setNewSharePercent: (value) => {
        const clamped = Math.max(0, Math.min(100, Math.round(value)))
        set({ newSharePercent: clamped })
      },
      setDiversityPercent: (value) => {
        const clamped = Math.max(0, Math.min(100, Math.round(value)))
        set({ diversityPercent: clamped })
      },
      setShowVideo: (value) => {
        set({ showVideo: value })
      },
    }),
    {
      name: 'volna-radio-settings-v1',
      version: 1,
      partialize: (state) => ({
        newSharePercent: state.newSharePercent,
        diversityPercent: state.diversityPercent,
        showVideo: state.showVideo,
      }),
      merge: (persistedState, currentState) => {
        const persisted = persistedState as {
          newSharePercent?: unknown
          diversityPercent?: unknown
          showVideo?: unknown
        } | undefined
        const value = typeof persisted?.newSharePercent === 'number' && Number.isFinite(persisted.newSharePercent)
          ? Math.max(0, Math.min(100, Math.round(persisted.newSharePercent)))
          : currentState.newSharePercent
        const diversity = typeof persisted?.diversityPercent === 'number' && Number.isFinite(persisted.diversityPercent)
          ? Math.max(0, Math.min(100, Math.round(persisted.diversityPercent)))
          : currentState.diversityPercent
        const showVideo = typeof persisted?.showVideo === 'boolean'
          ? persisted.showVideo
          : currentState.showVideo
        return { ...currentState, newSharePercent: value, diversityPercent: diversity, showVideo }
      },
    },
  ),
)
