import {
  AudioLines,
  Clapperboard,
  CloudRain,
  Coffee,
  Flame,
  Guitar,
  Headphones,
  Heart,
  HeartHandshake,
  MicVocal,
  PartyPopper,
  Piano,
  Sun,
  Trees,
  Wind,
  Zap,
} from 'lucide-react'
import type { LucideIcon } from 'lucide-react'

export interface GenreTheme {
  icon: LucideIcon
  accent: string
  description: string
}

const fallbackTheme: GenreTheme = {
  icon: AudioLines,
  accent: '#8f8f98',
  description: 'Разная музыка из открытых источников.',
}

export const genreThemes: Record<string, GenreTheme> = {
  electronic: {
    icon: Zap,
    accent: '#8796c9',
    description: 'Синтезаторы, ритм и бесконечный пульс — от ambient-электроники до техно.',
  },
  rock: {
    icon: Guitar,
    accent: '#c47d68',
    description: 'Гитары, драйв и энергия — инди, панк, классический рок и всё вокруг.',
  },
  pop: {
    icon: Headphones,
    accent: '#c58aa6',
    description: 'Яркие мелодии и цепляющие припевы, которые хочется напевать.',
  },
  'hip-hop': {
    icon: MicVocal,
    accent: '#b3a06a',
    description: 'Биты, рифмы и грув — хип-хоп, рэп, трэп и инструментальные биты.',
  },
  'rnb-soul': {
    icon: Heart,
    accent: '#b57b8d',
    description: 'Тёплый вокал, соул, ритм-н-блюз, фанк и диско.',
  },
  jazz: {
    icon: Coffee,
    accent: '#b08f68',
    description: 'Импровизация, свинг и мягкие гармонии — от бибопа до smooth jazz.',
  },
  classical: {
    icon: Piano,
    accent: '#929bbd',
    description: 'Оркестр, фортепиано и камерная музыка — классика и неоклассика.',
  },
  'folk-acoustic': {
    icon: Trees,
    accent: '#84a48b',
    description: 'Акустические инструменты, фолк, кантри и тёплые авторские песни.',
  },
  ambient: {
    icon: Wind,
    accent: '#78a3a4',
    description: 'Пространственные звуки, дроны и звуковые ландшафты для концентрации и отдыха.',
  },
  metal: {
    icon: Flame,
    accent: '#9c7f7f',
    description: 'Тяжёлые риффы и мощная энергия — от классики жанра до современных направлений.',
  },
  reggae: {
    icon: Sun,
    accent: '#92a462',
    description: 'Расслабленный ритм, даб, ска и солнечное настроение.',
  },
  latin: {
    icon: PartyPopper,
    accent: '#c38a6b',
    description: 'Сальса, босса-нова, самба и латинские ритмы для движения.',
  },
  blues: {
    icon: CloudRain,
    accent: '#7490b0',
    description: 'Глубокая душевная музыка — дельта-блюз, чикагский блюз и блюз-рок.',
  },
  soundtrack: {
    icon: Clapperboard,
    accent: '#9790b5',
    description: 'Музыка для кино, игр и сцены — саундтреки и атмосферные темы.',
  },
  russian: {
    icon: HeartHandshake,
    accent: '#bb8585',
    description: 'Популярные русскоязычные хиты — поп, рок, рэп и другие знакомые треки.',
  },
  other: fallbackTheme,
}

const genreLabels: Record<string, string> = {
  electronic: 'Electronic',
  rock: 'Rock',
  pop: 'Pop',
  'hip-hop': 'Hip-Hop',
  'rnb-soul': 'R&B / Soul',
  jazz: 'Jazz',
  classical: 'Classical',
  'folk-acoustic': 'Folk / Acoustic',
  ambient: 'Ambient',
  metal: 'Metal',
  reggae: 'Reggae',
  latin: 'Latin',
  blues: 'Blues',
  soundtrack: 'Soundtrack',
  russian: 'Русское',
  other: 'Другое',
}

export function getGenreTheme(slug: string | undefined): GenreTheme {
  return (slug && genreThemes[slug]) || fallbackTheme
}

export function genreLabel(slug: string): string {
  return genreLabels[slug] ?? slug
}
