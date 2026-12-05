import { useCallback, useEffect, useState } from 'react'
import type { DateRange, Interval } from '../api/types'
import type { IconName } from '../components/icons'

export type Tab = 'dashboards' | 'stickiness' | 'ai' | 'platform' | 'web' | 'heatmaps' | 'recordings' | 'trends' | 'funnels' | 'retention' | 'paths' | 'lifecycle' | 'rfm' | 'alerts' | 'destinations' | 'flags' | 'experiments' | 'events' | 'persons' | 'groups' | 'cohorts' | 'catalog' | 'settings'
export interface TabInfo { id: Tab; label: string; icon: IconName; description: string; group: 'analyze' | 'data' | 'admin' }
export const TABS: TabInfo[] = [
  { id: 'dashboards', label: 'Dashboards', icon: 'dashboards', description: 'Saved insights, side by side', group: 'analyze' },
  { id: 'web', label: 'Web analytics', icon: 'globe', description: 'Visitors, sessions, pages, traffic sources and devices', group: 'analyze' },
  { id: 'heatmaps', label: 'Heatmaps', icon: 'heatmap', description: 'Click density on a page', group: 'analyze' },
  { id: 'recordings', label: 'Recordings', icon: 'recordings', description: 'Session replay from browsers that recorded it', group: 'analyze' },
  { id: 'trends', label: 'Trends', icon: 'trends', description: 'Event volume and unique users over time', group: 'analyze' },
  { id: 'funnels', label: 'Funnels', icon: 'funnels', description: 'Conversion through ordered steps', group: 'analyze' },
  { id: 'retention', label: 'Retention', icon: 'retention', description: 'How many people come back, by cohort', group: 'analyze' },
  { id: 'paths', label: 'Paths', icon: 'paths', description: 'What people do after a starting event', group: 'analyze' },
  { id: 'lifecycle', label: 'Lifecycle', icon: 'lifecycle', description: 'New, returning, resurrecting and dormant persons per period', group: 'analyze' },
  { id: 'stickiness', label: 'Stickiness', icon: 'retention', description: 'How many days or weeks people come back to do something', group: 'analyze' },
  { id: 'rfm', label: 'RFM', icon: 'rfm', description: 'Customers segmented by recency, frequency and monetary value', group: 'analyze' },
  { id: 'ai', label: 'AI insights', icon: 'sparkles', description: 'Ask in plain language and get a weekly strategy note with experiment ideas', group: 'analyze' },
  { id: 'alerts', label: 'Alerts', icon: 'bell', description: 'Notifications when a saved trend crosses a threshold or changes sharply', group: 'analyze' },
  { id: 'destinations', label: 'Destinations', icon: 'external', description: 'Send events to a webhook, a customer Kafka topic or a daily S3 export', group: 'data' },
  { id: 'events', label: 'Events', icon: 'events', description: 'Raw event stream', group: 'data' },
  { id: 'persons', label: 'Persons', icon: 'persons', description: 'Identified people and their history', group: 'data' },
  { id: 'groups', label: 'Groups', icon: 'users', description: 'Companies and teams with their properties and activity', group: 'data' },
  { id: 'cohorts', label: 'Cohorts', icon: 'users', description: 'Segments of people by what they did and who they are', group: 'data' },
  { id: 'flags', label: 'Feature flags', icon: 'flag', description: 'Roll features out gradually and split visitors into variants', group: 'data' },
  { id: 'experiments', label: 'Experiments', icon: 'flask', description: 'A/B tests on multivariate flags: which variant converts or earns more', group: 'data' },
  { id: 'catalog', label: 'Catalog', icon: 'catalog', description: 'Products and the recommendations served to your site', group: 'data' },
  { id: 'platform', label: 'Platform', icon: 'key', description: 'Customers and the AI features each of them can use', group: 'admin' },
  { id: 'settings', label: 'Settings', icon: 'settings', description: 'Project, members, API keys and account', group: 'admin' },
]

export interface Route { tab: Tab; id?: string; params: URLSearchParams }

function parse(): Route {
  const [path, query = ''] = location.hash.replace(/^#\/?/, '').split('?')
  const [tab, id] = path.split('/')
  return {
    tab: TABS.some((t) => t.id === tab) ? (tab as Tab) : 'dashboards',
    id: id ? decodeURIComponent(id) : undefined,
    params: new URLSearchParams(query),
  }
}

function build(r: Route) {
  const q = r.params.toString()
  return `#/${r.tab}${r.id ? '/' + encodeURIComponent(r.id) : ''}${q ? '?' + q : ''}`
}

export function useRoute() {
  const [route, setRoute] = useState(parse)
  useEffect(() => {
    const on = () => setRoute(parse())
    window.addEventListener('hashchange', on)
    return () => window.removeEventListener('hashchange', on)
  }, [])

  const navigate = useCallback((tab: Tab, id?: string) => {
    const keep = new URLSearchParams()
    for (const k of ['range', 'from', 'to']) {
      const v = parse().params.get(k)
      if (v) keep.set(k, v)
    }
    location.hash = build({ tab, id, params: keep })
  }, [])

  const setParams = useCallback((patch: Record<string, string | undefined>) => {
    const r = parse()
    for (const [k, v] of Object.entries(patch)) {
      if (v === undefined || v === '') r.params.delete(k)
      else r.params.set(k, v)
    }
    history.replaceState(null, '', build(r))
    setRoute(r)
  }, [])

  return { route, navigate, setParams }
}

export function readState<T>(params: URLSearchParams, fallback: T): T {
  const raw = params.get('q')
  if (!raw) return fallback
  try {
    return { ...fallback, ...(JSON.parse(raw) as Partial<T>) }
  } catch {
    return fallback
  }
}

export type Range = ReturnType<typeof rangeFromParams>

export type RangePreset = '24h' | '7d' | '30d' | 'custom'
export const RANGE_PRESETS: { id: RangePreset; label: string }[] = [
  { id: '24h', label: '24h' },
  { id: '7d', label: '7d' },
  { id: '30d', label: '30d' },
  { id: 'custom', label: 'Custom' },
]

const ymd = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`

export function rangeFromParams(params: URLSearchParams): { preset: RangePreset; from?: string; to?: string } {
  const preset = (params.get('range') as RangePreset) || '7d'
  return { preset: RANGE_PRESETS.some((p) => p.id === preset) ? preset : '7d', from: params.get('from') ?? undefined, to: params.get('to') ?? undefined }
}

export function toDateRange(r: ReturnType<typeof rangeFromParams>): DateRange {
  const now = new Date()
  switch (r.preset) {
    case '24h':
      return { date_from: new Date(Math.floor(now.getTime() / 60_000) * 60_000 - 24 * 3600_000).toISOString() }
    case '30d':
      return { date_from: ymd(new Date(now.getTime() - 29 * 86400_000)), date_to: ymd(now) }
    case 'custom':
      return { date_from: r.from, date_to: r.to }
    default:
      return { date_from: ymd(new Date(now.getTime() - 6 * 86400_000)), date_to: ymd(now) }
  }
}

export const defaultInterval = (preset: RangePreset): Interval => (preset === '24h' ? 'hour' : 'day')
