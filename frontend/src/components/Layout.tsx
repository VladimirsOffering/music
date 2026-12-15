import { useEffect } from 'react'
import { NavLink, Outlet, Link } from 'react-router-dom'
import { AudioLines, EyeOff, Heart, LibraryBig, Radio, Search } from 'lucide-react'
import { getPlayerEngine } from '../player/engine'
import { useSourcesStore } from '../store/sources'
import { OpencodeUsageBadge } from './OpencodeUsageBadge'
import { PlayerBar } from './PlayerBar'
import { SourceSelector } from './SourceSelector'
import { Toaster } from './Toaster'

const navItems = [
  { to: '/radio', label: 'Радио', icon: Radio },
  { to: '/catalog', label: 'Каталог', icon: LibraryBig },
  { to: '/search', label: 'Поиск', icon: Search },
  { to: '/liked', label: 'Лайки', icon: Heart },
  { to: '/hidden', label: 'Скрытые', icon: EyeOff },
]

export function Layout() {
  const hasYouTube = useSourcesStore((state) => state.selected.includes('youtube'))

  useEffect(() => {
    if (!hasYouTube) {
      return
    }

    const warmUp = () => {
      getPlayerEngine().preloadYouTube()
    }
    window.addEventListener('pointerdown', warmUp, { once: true, passive: true })
    window.addEventListener('keydown', warmUp, { once: true })
    const timer = window.setTimeout(warmUp, 2500)

    return () => {
      window.removeEventListener('pointerdown', warmUp)
      window.removeEventListener('keydown', warmUp)
      window.clearTimeout(timer)
    }
  }, [hasYouTube])

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <Link to="/radio" className="brand" aria-label="Волна — на главную">
          <span className="brand__mark">
            <AudioLines size={21} aria-hidden="true" />
          </span>
          <span className="brand__text">
            <span className="brand__name">Волна</span>
          </span>
        </Link>

        <nav className="nav" aria-label="Разделы">
          {navItems.map(({ to, label, icon: Icon }) => (
            <NavLink
              key={to}
              to={to}
              className={({ isActive }) => `nav__item ${isActive ? 'is-active' : ''}`}
            >
              <Icon size={18} aria-hidden="true" />
              <span>{label}</span>
            </NavLink>
          ))}
        </nav>

      </aside>

      <div className="app-main">
        <header className="topbar">
          <OpencodeUsageBadge />
          <SourceSelector />
        </header>
        <main className="content">
          <Outlet />
        </main>
      </div>

      <PlayerBar />
      <Toaster />
    </div>
  )
}
