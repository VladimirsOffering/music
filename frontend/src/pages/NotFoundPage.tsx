import { Link } from 'react-router-dom'
import { Compass } from 'lucide-react'
import { EmptyState } from '../components/StateViews'

export function NotFoundPage() {
  return (
    <div className="page">
      <EmptyState
        icon={Compass}
        title="Страница не найдена"
        description="Такого раздела нет. Вернитесь на главную — там уже ждёт радио-поток."
        action={
          <Link to="/radio" className="btn btn--primary">
            На главную
          </Link>
        }
      />
    </div>
  )
}
