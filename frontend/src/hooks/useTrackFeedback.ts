import { useMutation, useQueryClient } from '@tanstack/react-query'
import * as api from '../api/client'
import { errorMessage } from '../lib/format'
import { usePlayerStore } from '../store/player'
import { pushToast } from '../store/toasts'
import type { FeedbackValue } from '../types'

export interface FeedbackVariables {
  trackId: number
  value: FeedbackValue
}

export function useTrackFeedback() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ trackId, value }: FeedbackVariables) => api.setTrackFeedback(trackId, value),
    onSuccess: (updated, variables) => {
      usePlayerStore.getState().updateTrackFeedback(updated.id, updated.feedback)

      void queryClient.invalidateQueries({ queryKey: ['library'] })
      void queryClient.invalidateQueries({ queryKey: ['catalog'] })
      void queryClient.invalidateQueries({ queryKey: ['search'] })

      if (variables.value === 'dislike') {
        const player = usePlayerStore.getState()
        const current = player.queue[player.currentIndex]
        if (current?.id === updated.id) {
          void player.next()
        }
      }
    },
    onError: (error) => {
      pushToast(errorMessage(error, 'Не удалось сохранить оценку.'), 'error')
    },
  })
}
