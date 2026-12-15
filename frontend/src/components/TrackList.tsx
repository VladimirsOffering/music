import { usePlayerStore } from '../store/player'
import type { Track } from '../types'
import { TrackRow } from './TrackRow'

interface TrackListProps {
  tracks: Track[]
  variant?: 'default' | 'hidden'
}

export function TrackList({ tracks, variant = 'default' }: TrackListProps) {
  const playQueue = usePlayerStore((state) => state.playQueue)
  const playable = tracks.filter((track) => track.feedback !== 'dislike')

  const handlePlay = (track: Track) => {
    const index = playable.findIndex((item) => item.id === track.id)
    if (index >= 0) {
      playQueue(playable, index, 'list')
    }
  }

  return (
    <div className="track-list">
      {tracks.map((track, index) => (
        <TrackRow
          key={track.id}
          track={track}
          index={index + 1}
          variant={variant}
          onPlay={handlePlay}
        />
      ))}
    </div>
  )
}
