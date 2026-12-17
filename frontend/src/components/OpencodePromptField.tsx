import { useEffect, useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import * as api from '../api/client'
import { errorMessage } from '../lib/format'
import { pushToast } from '../store/toasts'

type SaveStatus = 'idle' | 'saving' | 'saved' | 'error'

interface OpencodePromptFieldProps {
  registerFlush?: (flush: () => Promise<void>) => void
}

export function OpencodePromptField({ registerFlush }: OpencodePromptFieldProps) {
  const promptQuery = useQuery({
    queryKey: ['opencode-prompt'],
    queryFn: api.getOpencodePrompt,
    staleTime: Infinity,
    retry: false,
  })
  const [value, setValue] = useState('')
  const [status, setStatus] = useState<SaveStatus>('idle')
  const [maxLength, setMaxLength] = useState(300)
  const initializedRef = useRef(false)
  const latestRef = useRef('')
  const savedRef = useRef('')
  const saveChainRef = useRef<Promise<void>>(Promise.resolve())
  const timerRef = useRef<number | null>(null)

  useEffect(() => {
    if (initializedRef.current || !promptQuery.data) {
      return
    }

    initializedRef.current = true
    setValue(promptQuery.data.prompt)
    setMaxLength(promptQuery.data.maxLength)
    latestRef.current = promptQuery.data.prompt
    savedRef.current = promptQuery.data.prompt
  }, [promptQuery.data])

  useEffect(() => {
    return () => {
      if (timerRef.current !== null) {
        window.clearTimeout(timerRef.current)
      }
    }
  }, [])

  const persist = (nextValue: string): Promise<void> => {
    const next = nextValue.trim()
    if (next === savedRef.current) {
      setStatus('idle')
      return saveChainRef.current
    }

    setStatus('saving')
    const task = saveChainRef.current.then(async () => {
      const pending = latestRef.current.trim()
      if (pending === savedRef.current) {
        setStatus('idle')
        return
      }

      try {
        const response = await api.saveOpencodePrompt(pending)
        savedRef.current = response.prompt
        setMaxLength(response.maxLength)
        if (latestRef.current.trim() === pending) {
          latestRef.current = response.prompt
          setValue(response.prompt)
        }
        setStatus(latestRef.current.trim() === savedRef.current ? 'saved' : 'saving')
      } catch (error) {
        setStatus('error')
        pushToast(errorMessage(error, 'Не удалось сохранить пожелания для ИИ.'), 'error')
      }
    })
    saveChainRef.current = task
    return task
  }

  const scheduleSave = (nextValue: string) => {
    latestRef.current = nextValue
    setStatus('saving')
    if (timerRef.current !== null) {
      window.clearTimeout(timerRef.current)
    }
    timerRef.current = window.setTimeout(() => {
      timerRef.current = null
      void persist(latestRef.current)
    }, 600)
  }

  const flush = (): Promise<void> => {
    if (timerRef.current !== null) {
      window.clearTimeout(timerRef.current)
      timerRef.current = null
    }
    return persist(latestRef.current)
  }

  useEffect(() => {
    registerFlush?.(flush)
  })

  const statusText = status === 'saving'
    ? 'Сохраняется…'
    : status === 'saved'
      ? 'Сохранено'
      : status === 'error'
        ? 'Ошибка сохранения'
        : promptQuery.isLoading
          ? 'Загрузка…'
          : promptQuery.isError
            ? 'Не удалось загрузить'
            : ''

  return (
    <section className="ai-prompt" aria-label="Дополнительные пожелания для ИИ">
      <div className="ai-prompt__head">
        <h2>Дополнительные пожелания для ИИ</h2>
        {statusText ? <span className="ai-prompt__status">{statusText}</span> : null}
      </div>
      <textarea
        className="ai-prompt__input"
        value={value}
        onChange={(event) => {
          setValue(event.target.value)
          scheduleSave(event.target.value)
        }}
        onBlur={() => {
          void flush()
        }}
        maxLength={maxLength}
        rows={3}
        disabled={promptQuery.isLoading}
        placeholder="Например: больше русского рока 2000-х, без тяжёлого металла…"
        aria-label="Дополнительные пожелания для ИИ"
      />
      <div className="ai-prompt__foot">
        <span>{value.length}/{maxLength}</span>
      </div>
    </section>
  )
}
