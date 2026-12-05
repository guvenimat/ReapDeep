import { useEffect, useMemo, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { Replayer } from '@rrweb/replay'
import '@rrweb/replay/dist/style.css'
import '../styles/tokens.css'
import '../styles/base.css'
import './replay.css'
import { replayApi } from './api'
import { decodeChunk, formatDuration, mergeEvents, parseNdjson, timelineMarkers } from './helpers'
import type { EventRow, ReplayChunkData, ReplaySessionDetail } from '../api/types'

type ReplayEvents = ConstructorParameters<typeof Replayer>[0]

function App() {
  const sessionId = decodeURIComponent(location.hash.replace(/^#/, ''))
  const [detail, setDetail] = useState<ReplaySessionDetail>()
  const [windowId, setWindowId] = useState<string>()
  const [events, setEvents] = useState<EventRow[]>([])
  const [error, setError] = useState('')
  const [playing, setPlaying] = useState(false)
  const [speed, setSpeed] = useState(1)
  const [skipInactive, setSkipInactive] = useState(true)
  const [position, setPosition] = useState(0)
  const host = useRef<HTMLDivElement>(null)
  const replayer = useRef<Replayer | undefined>(undefined)

  const windows = useMemo(() => {
    if (!detail) return []
    const map = new Map<string, number>()
    for (const chunk of detail.chunks) {
      const current = map.get(chunk.window_id)
      if (current === undefined || chunk.first_timestamp < current) map.set(chunk.window_id, chunk.first_timestamp)
    }
    return [...map.entries()].toSorted((left, right) => left[1] - right[1]).map(([id]) => id)
  }, [detail])

  useEffect(() => {
    if (!sessionId) {
      setError('Missing recording id')
      return
    }
    let cancelled = false
    setDetail(undefined)
    setEvents([])
    setError('')
    void Promise.all([replayApi.recording(sessionId), replayApi.events(sessionId)])
      .then(([recording, timeline]) => {
        if (cancelled) return
        setDetail(recording)
        setEvents(timeline.events)
        setWindowId(windowsOf(recording)[0])
      })
      .catch((reason: Error) => !cancelled && setError(reason.message))
    return () => { cancelled = true }
  }, [sessionId])

  useEffect(() => {
    if (!detail || !windowId || !host.current) return
    let cancelled = false
    void loadWindow(sessionId, windowId).then((loaded) => {
      if (cancelled || !host.current) return
      replayer.current?.destroy()
      host.current.replaceChildren()
      const player = new Replayer(loaded as ReplayEvents, {
        root: host.current,
        speed,
        skipInactive,
        showWarning: false,
        useVirtualDom: true,
      })
      player.on('finish', () => setPlaying(false))
      replayer.current = player
      setPlaying(false)
      setPosition(0)
    }).catch((reason: Error) => !cancelled && setError(reason.message))
    return () => {
      cancelled = true
      replayer.current?.destroy()
      replayer.current = undefined
    }
  }, [detail, windowId])

  useEffect(() => {
    if (!replayer.current) return
    const timer = setInterval(() => setPosition(replayer.current?.getCurrentTime() ?? 0), 500)
    return () => clearInterval(timer)
  }, [detail, windowId])

  const duration = detail ? Math.max(1, Date.parse(detail.recording.ended_at) - Date.parse(detail.recording.started_at)) : 1
  const markers = detail ? timelineMarkers(events, Date.parse(detail.recording.started_at)) : []

  const toggle = () => {
    const player = replayer.current
    if (!player) return
    if (playing) {
      player.pause()
      setPlaying(false)
    } else {
      player.play(player.getTimeOffset())
      setPlaying(true)
    }
  }

  const seek = (value: number) => {
    setPosition(value)
    replayer.current?.play(value)
    setPlaying(true)
  }

  return (
    <div className="replay-page">
      <header className="replay-head">
        <div>
          <h1>Session replay</h1>
          <p>{detail ? `${detail.recording.session_id} · ${formatDuration(detail.recording.duration_seconds)} · ${detail.recording.chunk_count} chunks` : 'Loading recording'}</p>
        </div>
        {windows.length > 1 && (
          <label className="replay-window" htmlFor="replay-window">
            Window
            <select id="replay-window" value={windowId} onChange={(event) => setWindowId(event.target.value)}>
              {windows.map((id, index) => <option key={id} value={id}>{index + 1}</option>)}
            </select>
          </label>
        )}
      </header>
      {error && <div className="replay-error">{error}</div>}
      <div className="replay-stage" ref={host} />
      <div className="replay-controls">
        <button type="button" onClick={toggle}>{playing ? 'Pause' : 'Play'}</button>
        <input aria-label="Seek" type="range" min={0} max={duration} value={Math.min(position, duration)} onChange={(event) => seek(Number(event.target.value))} />
        <span className="tabular">{formatDuration(position / 1000)} / {formatDuration(duration / 1000)}</span>
        {[1, 2, 4, 8].map((value) => (
          <button key={value} type="button" className={speed === value ? 'active' : undefined}
            onClick={() => { setSpeed(value); replayer.current?.setConfig({ speed: value }) }}>{value}x</button>
        ))}
        <label className="replay-check">
          <input type="checkbox" checked={skipInactive} onChange={(event) => { setSkipInactive(event.target.checked); replayer.current?.setConfig({ skipInactive: event.target.checked }) }} />
          Skip inactivity
        </label>
      </div>
      <section className="replay-timeline">
        <div className="editor-title">Events</div>
        {markers.length === 0 && <p className="muted small">No events in this session.</p>}
        {markers.map((marker) => (
          <button key={marker.seq} type="button" className="replay-marker" onClick={() => seek(marker.time)}>
            <span className="tabular">{formatDuration(marker.time / 1000)}</span>
            <span className="mono">{marker.label}</span>
          </button>
        ))}
      </section>
    </div>
  )
}

async function loadWindow(sessionId: string, windowId: string): Promise<unknown[]> {
  const chunks: ReplayChunkData[] = []
  let from = 0
  for (;;) {
    const page = await replayApi.chunks(sessionId, windowId, from)
    chunks.push(...page.chunks)
    if (page.next_seq === null) break
    from = page.next_seq
  }
  const events: unknown[] = []
  for (const chunk of chunks) {
    const bytes = await decodeChunk(chunk.encoding, chunk.data)
    events.push(...parseNdjson(new TextDecoder().decode(bytes)))
  }
  return mergeEvents(events)
}

function windowsOf(detail: ReplaySessionDetail): string[] {
  const map = new Map<string, number>()
  for (const chunk of detail.chunks) {
    const current = map.get(chunk.window_id)
    if (current === undefined || chunk.first_timestamp < current) map.set(chunk.window_id, chunk.first_timestamp)
  }
  return [...map.entries()].toSorted((left, right) => left[1] - right[1]).map(([id]) => id)
}

createRoot(document.getElementById('root')!).render(<App />)
