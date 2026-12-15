import { useState } from 'react'
import type { FeedbackValue } from '../types'
import { useTrackFeedback } from './useTrackFeedback'

interface OptimisticFeedback {
  trackId: number
  base: FeedbackValue
  value: FeedbackValue
}

export function useFeedbackControl(trackId: number, serverFeedback: FeedbackValue) {
  const mutation = useTrackFeedback()
  const [optimistic, setOptimistic] = useState<OptimisticFeedback | null>(null)

  const activeOptimistic =
    optimistic && optimistic.trackId === trackId && optimistic.base === serverFeedback
      ? optimistic.value
      : undefined
  const feedback = activeOptimistic !== undefined ? activeOptimistic : serverFeedback

  const setFeedback = (value: FeedbackValue) => {
    setOptimistic({ trackId, base: serverFeedback, value })
    mutation.mutate(
      { trackId, value },
      {
        onError: () => {
          setOptimistic(null)
        },
      },
    )
  }

  return {
    feedback,
    isPending: mutation.isPending,
    toggleLike: () => setFeedback(feedback === 'like' ? null : 'like'),
    toggleDislike: () => setFeedback(feedback === 'dislike' ? null : 'dislike'),
    setFeedback,
  }
}
