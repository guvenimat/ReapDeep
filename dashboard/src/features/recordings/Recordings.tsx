import { useState } from 'react'
import type { ReplaySessionRow } from '../../api/types'
import { api } from '../../api/client'
import { toDateRange, type Range } from '../../app/route'
import { Card, EmptyState, Status } from '../../components/ui'
import { dateTime, duration, num, shortId } from '../../lib/format'
import { useQuery } from '../../lib/hooks'

export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toLocaleString('en-US', { maximumFractionDigits: 1 })} KB`
  return `${(bytes / (1024 * 1024)).toLocaleString('en-US', { maximumFractionDigits: 1 })} MB`
}

export function Recordings({ id, projectId, range, navigate }: { id?: string; projectId: number; range: Range; navigate: (id?: string) => void }) {
  const [distinctId, setDistinctId] = useState('')
  const [more, setMore] = useState<ReplaySessionRow[]>([])
  const [cursor, setCursor] = useState<string | null | undefined>(undefined)
  const dates = toDateRange(range)
  const body = { from: dates.date_from, to: dates.date_to, distinct_id: distinctId.trim() || undefined }
  const request = useQuery((signal) => api.recordings(body, signal), [projectId, JSON.stringify(body)])
  const rows = [...(request.data?.recordings ?? []), ...more]
  const next = cursor ?? request.data?.next_cursor ?? null
  const selected = rows.find((row) => row.session_id === id)

  const loadMore = async () => {
    if (!next) return
    const page = await api.recordings({ ...body, cursor: next })
    setMore((current) => [...current, ...page.recordings])
    setCursor(page.next_cursor)
  }

  return (
    <div className={id ? 'split' : 'stack'}>
      <div className="stack">
        <div className="toolbar">
          <div className="search-input grow">
            <input placeholder="distinct_id" value={distinctId} onChange={(event) => { setDistinctId(event.target.value); setMore([]); setCursor(undefined) }} aria-label="Filter recordings by distinct_id" />
          </div>
          {next && <button type="button" onClick={() => void loadMore()}>Load more</button>}
        </div>
        <Status state={request} empty={rows.length === 0} emptyTitle="No recordings in this range"
          emptyText="Recordings come from real browsers that load the replay script and have replay enabled in Settings.">
          <Card className="flush" testId="recordings">
            <div className="table-wrap">
              <table data-testid="recordings-table">
                <thead><tr><th>Started</th><th>Duration</th><th>Person</th><th>Chunks</th><th>Size</th></tr></thead>
                <tbody>
                  {rows.map((row) => (
                    <tr key={row.session_id} className={`clickable${row.session_id === id ? ' open' : ''}`}
                      data-recording-session={row.session_id} onClick={() => navigate(row.session_id)}>
                      <td className="nowrap tabular muted">{dateTime(row.started_at)}</td>
                      <td className="nowrap">{duration(row.duration_seconds)}</td>
                      <td className="mono" title={row.distinct_id}>{shortId(row.distinct_id)}</td>
                      <td className="num">{num(row.chunk_count)}</td>
                      <td className="num nowrap">{formatBytes(row.size_bytes)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Card>
        </Status>
      </div>
      {id && selected && (
        <aside className="card detail-panel" data-testid="recording-detail">
          <div className="editor-title">Recording {shortId(selected.session_id)}</div>
          <iframe data-testid="recording-player" title={`Session replay ${selected.session_id}`} sandbox="allow-same-origin allow-scripts"
            src={`/replay.html?project=${projectId}#${encodeURIComponent(selected.session_id)}`}
            style={{ width: '100%', height: 'calc(100vh - 220px)', border: 0, borderRadius: 8 }} />
        </aside>
      )}
      {id && !selected && !request.loading && (
        <EmptyState icon="recordings" title="Recording not found">Pick a recording from the list.</EmptyState>
      )}
    </div>
  )
}
