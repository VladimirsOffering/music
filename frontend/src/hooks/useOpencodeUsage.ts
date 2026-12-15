import { useQuery } from '@tanstack/react-query'
import * as api from '../api/client'
import type { OpencodeUsageResponse } from '../types'

let sessionBaseline: OpencodeUsageResponse | null = null

export interface OpencodeUsageSession {
  visible: boolean
  input: number
  output: number
  reasoning: number
  cacheRead: number
  cacheWrite: number
  total: number
}

const emptyUsage: OpencodeUsageSession = {
  visible: false,
  input: 0,
  output: 0,
  reasoning: 0,
  cacheRead: 0,
  cacheWrite: 0,
  total: 0,
}

export function useOpencodeUsage(): OpencodeUsageSession {
  const query = useQuery<OpencodeUsageResponse>({
    queryKey: ['opencode-usage'],
    queryFn: api.getOpencodeUsage,
    refetchInterval: 2000,
    staleTime: 0,
    retry: false,
  })

  const data = query.data
  if (!data) {
    return emptyUsage
  }

  const baseline = sessionBaseline === null || data.total < sessionBaseline.total
    ? data
    : sessionBaseline
  sessionBaseline = baseline
  const input = Math.max(0, data.input - baseline.input)
  const output = Math.max(0, data.output - baseline.output)
  const reasoning = Math.max(0, data.reasoning - baseline.reasoning)
  const cacheRead = Math.max(0, data.cacheRead - baseline.cacheRead)
  const cacheWrite = Math.max(0, data.cacheWrite - baseline.cacheWrite)
  const total = input + output + reasoning + cacheRead + cacheWrite

  return {
    visible: data.enabled || total > 0,
    input,
    output,
    reasoning,
    cacheRead,
    cacheWrite,
    total,
  }
}
