import { useEffect, useState } from 'react'
import { api } from '../../api/client'
import type { HeatmapEvent, HeatmapResponse, HeatmapViewport } from '../../api/types'
import { readState, toDateRange, type Range } from '../../app/route'
import { Card, Segmented, StatTile, Status } from '../../components/ui'
import { useDebounced, useQuery } from '../../lib/hooks'
import { num } from '../../lib/format'
import { PagePicker } from './PagePicker'
import { HeatmapMap } from './HeatmapMap'

const BASE_KEY = (projectId: number) => `reapdeep.heatmapBase.${projectId}`

export interface HeatmapState {
  pathname: string
  event: HeatmapEvent
  viewport: HeatmapViewport
}

export const HEATMAP_DEFAULT: HeatmapState = { pathname: '', event: '$autocapture', viewport: 'all' }

const EVENT_OPTIONS: { id: HeatmapEvent; label: string }[] = [
  { id: '$autocapture', label: 'Clicks' },
  { id: '$rageclick', label: 'Rage clicks' },
]

const VIEWPORT_OPTIONS: { id: HeatmapViewport; label: string }[] = [
  { id: 'all', label: 'All' },
  { id: 'desktop', label: 'Desktop' },
  { id: 'tablet', label: 'Tablet' },
  { id: 'mobile', label: 'Mobile' },
]

function storedBase(projectId: number): string {
  try {
    return localStorage.getItem(BASE_KEY(projectId)) ?? ''
  } catch {
    return ''
  }
}

function saveBase(projectId: number, value: string): void {
  try {
    localStorage.setItem(BASE_KEY(projectId), value)
  } catch {
  }
}

export function heatmapBody(state: HeatmapState, range: Range) {
  return {
    ...toDateRange(range),
    ...(state.pathname ? { pathname: state.pathname } : {}),
    event: state.event,
    viewport: state.viewport,
    filters: [],
  }
}

export function Heatmaps({ projectId, params, range, onChange }: {
  projectId: number
  params: URLSearchParams
  range: Range
  onChange: (q: string) => void
}) {
  const state = readState(params, HEATMAP_DEFAULT)
  const set = (patch: Partial<HeatmapState>) => onChange(JSON.stringify({ ...state, ...patch }))
  const request = useDebounced(JSON.stringify(heatmapBody(state, range)))
  const q = useQuery((signal) => api.heatmap(JSON.parse(request), signal), [request])
  const data = q.data
  const [baseUrl, setBaseUrl] = useState(() => storedBase(projectId))
  const [baseTouched, setBaseTouched] = useState(() => !!storedBase(projectId))
  const [showPage, setShowPage] = useState(true)

  useEffect(() => {
    if (!state.pathname && data?.pages[0]) set({ pathname: data.pages[0].pathname })
  }, [data, state.pathname])

  useEffect(() => {
    const host = data?.pages.find((page) => page.pathname === state.pathname)?.host ?? data?.host
    if (!baseTouched && host) setBaseUrl(`https://${host}`)
  }, [baseTouched, data, state.pathname])

  const changeBase = (value: string) => {
    setBaseTouched(true)
    setBaseUrl(value)
    saveBase(projectId, value)
  }

  return (
    <section className="content" data-testid="heatmaps">
      <div className="card heatmap-controls">
        <PagePicker pages={data?.pages ?? []} value={state.pathname} onChange={(pathname) => set({ pathname })} />
        <div className="heatmap-field">
          <label htmlFor="heatmap-base">Base URL</label>
          <input id="heatmap-base" value={baseUrl} placeholder="https://shop.example" onChange={(event) => changeBase(event.target.value)} />
        </div>
        <Segmented<HeatmapEvent> label="Event" value={state.event} options={EVENT_OPTIONS} onChange={(event) => set({ event })} />
        <Segmented<HeatmapViewport> label="Viewport" value={state.viewport} options={VIEWPORT_OPTIONS} onChange={(viewport) => set({ viewport })} />
        <label className="switch heatmap-toggle">
          <input type="checkbox" checked={showPage} onChange={(event) => setShowPage(event.target.checked)} />
          <span className="switch-track" aria-hidden />
          Show page
        </label>
      </div>
      <Status state={q} empty={!data || data.total_clicks === 0} emptyTitle="No clicks in this range"
        emptyText="Load the autocapture script on pages that send clicks, then pick a page.">
        {data && (
          <>
            <div className="stats heatmap-stats">
              <StatTile label="Clicks" value={num(data.total_clicks)} hint={`${data.points.length} density bins`} />
            </div>
            <Card testId="heatmap-chart" title={state.pathname || 'Click density'} meta={data.host ?? undefined}>
              <HeatmapMap data={data} pathname={state.pathname} baseUrl={baseUrl} viewport={state.viewport} showPage={showPage} />
              <p className="footnote">Pages that block embedding show a blank frame; the density map still shows where clicks happened.</p>
            </Card>
            <Card testId="heatmap-elements" title="Elements">
              <Elements data={data} />
            </Card>
          </>
        )}
      </Status>
    </section>
  )
}

function Elements({ data }: { data: HeatmapResponse }) {
  if (data.elements.length === 0) return <p className="editor-hint">No element clicks.</p>
  return (
    <div className="table-wrap">
      <table className="web-table">
        <thead><tr><th>Selector</th><th>Tag</th><th>Text</th><th className="num">Clicks</th><th className="num">Visitors</th></tr></thead>
        <tbody>
          {data.elements.map((element) => (
            <tr key={element.selector} className="web-row" data-selector={element.selector} data-tag={element.tag}>
              <td className="web-label"><span className="truncate" title={element.selector}>{element.selector || '(none)'}</span></td>
              <td>{element.tag || '(none)'}</td>
              <td><span className="truncate" title={element.text}>{element.text || '(none)'}</span></td>
              <td className="num strong">{num(element.clicks)}</td>
              <td className="num">{num(element.visitors)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
