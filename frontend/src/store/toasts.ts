import { create } from 'zustand'

export type ToastTone = 'info' | 'success' | 'warning' | 'error'

export interface Toast {
  id: number
  message: string
  tone: ToastTone
}

interface ToastsState {
  toasts: Toast[]
  push: (message: string, tone?: ToastTone) => void
  dismiss: (id: number) => void
}

let nextId = 1

export const useToastsStore = create<ToastsState>((set, get) => ({
  toasts: [],
  push: (message, tone = 'info') => {
    if (get().toasts.some((toast) => toast.message === message)) {
      return
    }

    const id = nextId++
    set((state) => ({ toasts: [...state.toasts.slice(-3), { id, message, tone }] }))
    window.setTimeout(
      () => {
        set((state) => ({ toasts: state.toasts.filter((toast) => toast.id !== id) }))
      },
      tone === 'error' || tone === 'warning' ? 6500 : 4000,
    )
  },
  dismiss: (id) => {
    set((state) => ({ toasts: state.toasts.filter((toast) => toast.id !== id) }))
  },
}))

export function pushToast(message: string, tone: ToastTone = 'info'): void {
  useToastsStore.getState().push(message, tone)
}
