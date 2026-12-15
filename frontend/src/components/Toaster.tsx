import { Check, Info, X } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { useToastsStore } from '../store/toasts'
import type { ToastTone } from '../store/toasts'

const toneIcons: Record<ToastTone, LucideIcon> = {
  info: Info,
  success: Check,
  warning: Info,
  error: Info,
}

export function Toaster() {
  const toasts = useToastsStore((state) => state.toasts)
  const dismiss = useToastsStore((state) => state.dismiss)

  if (toasts.length === 0) {
    return null
  }

  return (
    <div className="toaster" aria-live="polite">
      {toasts.map((toast) => {
        const Icon = toneIcons[toast.tone]
        return (
          <div key={toast.id} className={`toast toast--${toast.tone}`} role="status">
            <Icon size={18} aria-hidden="true" />
            <span className="toast__message">{toast.message}</span>
            <button
              type="button"
              className="toast__close"
              onClick={() => dismiss(toast.id)}
              aria-label="Закрыть уведомление"
            >
              <X size={15} aria-hidden="true" />
            </button>
          </div>
        )
      })}
    </div>
  )
}
