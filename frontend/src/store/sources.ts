import { create } from 'zustand'
import { persist } from 'zustand/middleware'
import type { SourceId } from '../types'

export const ALL_SOURCES: SourceId[] = ['internetArchive', 'youtube']

interface SourcesState {
  selected: SourceId[]
  toggle: (id: SourceId) => void
  setSelected: (ids: SourceId[]) => void
}

function normalizeSources(ids: unknown): SourceId[] {
  if (!Array.isArray(ids)) {
    return [...ALL_SOURCES]
  }

  const valid = ALL_SOURCES.filter((id) => ids.includes(id))
  return valid.length > 0 ? valid : [...ALL_SOURCES]
}

export const useSourcesStore = create<SourcesState>()(
  persist(
    (set, get) => ({
      selected: [...ALL_SOURCES],
      toggle: (id) => {
        const current = get().selected
        if (current.includes(id)) {
          if (current.length === 1) {
            return
          }
          set({ selected: current.filter((source) => source !== id) })
          return
        }

        set({ selected: ALL_SOURCES.filter((source) => current.includes(source) || source === id) })
      },
      setSelected: (ids) => {
        set({ selected: normalizeSources(ids) })
      },
    }),
    {
      name: 'volna-sources-v1',
      version: 1,
      partialize: (state) => ({ selected: state.selected }),
      merge: (persistedState, currentState) => {
        const persisted = persistedState as { selected?: unknown } | undefined
        return {
          ...currentState,
          selected: normalizeSources(persisted?.selected),
        }
      },
    },
  ),
)
