import type {
  ExperimentMetric, ExperimentResults, Filter, FunnelResponse, LifecycleResponse, PathsResponse, RetentionResponse, RfmResponse,
  StickinessResponse, TrendResponse, WebAnalyticsResponse,
} from '../api/types'

export type Cell = string | number | boolean | null | undefined
export interface CsvTable { name: string; headers: string[]; rows: Cell[][] }

const FORMULA_START = /^[=+\-@\t\r]/

function cell(value: Cell): string {
  if (value === null || value === undefined) return ''
  let text = typeof value === 'number' ? (Number.isFinite(value) ? String(value) : '')
    : typeof value === 'boolean' ? (value ? 'true' : 'false') : value
  if (typeof value === 'string' && FORMULA_START.test(text)) text = `'${text}`
  return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text
}

export function toCsv(table: CsvTable): string {
  return [table.headers, ...table.rows].map((row) => row.map(cell).join(',')).join('\r\n') + '\r\n'
}

export function downloadCsv(table: CsvTable): void {
  const blob = new Blob(['﻿', toCsv(table)], { type: 'text/csv;charset=utf-8' })
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = `${table.name.replace(/[^\w.-]+/g, '-').replace(/^-+|-+$/g, '') || 'export'}.csv`
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

export function trendsCsv(data: TrendResponse): CsvTable {
  const buckets = [...new Set(data.results.flatMap((r) => r.data.map((d) => d.bucket)))].sort()
  const label = (r: TrendResponse['results'][number]) =>
    [r.series ?? r.event, r.metric, r.property, r.breakdown_value, r.compare ? 'previous period' : null].filter((p) => p !== null && p !== '').join(' · ')
  return {
    name: 'trends',
    headers: ['bucket', ...data.results.map(label)],
    rows: buckets.map((b) => [b, ...data.results.map((r) => r.data.find((d) => d.bucket === b)?.count ?? null)]),
  }
}

export function funnelsCsv(data: FunnelResponse): CsvTable {
  return {
    name: 'funnel',
    headers: ['breakdown', 'step', 'event', 'persons', 'conversion_from_first', 'conversion_from_previous'],
    rows: data.results.flatMap((r) => r.steps.map((s) => [r.breakdown_value ?? '', s.step, s.event, s.count, s.conversion_from_first, s.conversion_from_previous])),
  }
}

export function retentionCsv(data: RetentionResponse): CsvTable {
  const periods = Array.from({ length: data.periods }, (_, i) => `${data.period}_${i}`)
  return {
    name: 'retention',
    headers: ['cohort_start', 'size', ...periods],
    rows: [
      ...data.cohorts.map((c) => [c.cohort_start, c.size, ...periods.map((_, i) => c.counts[i] ?? null)]),
      ['average', null, ...periods.map((_, i) => data.average[i] ?? null)],
    ],
  }
}

export function pathsCsv(data: PathsResponse): CsvTable {
  const depth = Math.max(0, ...data.paths.map((p) => p.nodes.length))
  return {
    name: 'paths',
    headers: [...Array.from({ length: depth }, (_, i) => `step_${i + 1}`), 'persons'],
    rows: data.paths.map((p) => [...Array.from({ length: depth }, (_, i) => p.nodes[i] ?? null), p.persons]),
  }
}

export function lifecycleCsv(data: LifecycleResponse): CsvTable {
  return {
    name: 'lifecycle',
    headers: ['period_start', 'new', 'returning', 'resurrecting', 'dormant'],
    rows: data.periods.map((p) => [p.start, p.new, p.returning, p.resurrecting, p.dormant]),
  }
}

export function rfmCsv(data: RfmResponse): CsvTable {
  return {
    name: 'rfm-segments',
    headers: ['segment', 'persons', 'share', 'avg_recency_days', 'avg_frequency', 'avg_monetary', 'revenue', 'revenue_share', 'currency'],
    rows: data.segments.map((s) => [s.name, s.persons, s.share, s.avg_recency_days, s.avg_frequency, s.avg_monetary, s.revenue, s.revenue_share, data.base_currency ?? '']),
  }
}

export function stickinessCsv(data: StickinessResponse): CsvTable {
  return {
    name: 'stickiness',
    headers: ['periods', 'persons', 'share'],
    rows: data.buckets.map((b) => [b.periods, b.persons, b.share]),
  }
}

export function webCsv(data: WebAnalyticsResponse): CsvTable {
  return {
    name: 'web-analytics',
    headers: ['bucket', 'visitors', 'pageviews'],
    rows: [
      ['period total', data.current.visitors, data.current.pageviews],
      ...data.series.map((s) => [s.bucket, s.visitors, s.pageviews]),
    ],
  }
}

const filterText = (filters?: Filter[] | null) =>
  (filters ?? []).map((f) => `${f.property} ${f.op}${f.op === 'is_set' || f.op === 'is_not_set' ? '' : ` ${f.value ?? ''}`}`).join(' and ')

export function experimentCsv(data: ExperimentResults, primary?: ExperimentMetric): CsvTable {
  const metricName = (metric: ExperimentMetric) => {
    const name = metric.kind === 'funnel' ? `funnel:${(metric.steps ?? []).join('>')}` : `${metric.kind}:${metric.event ?? ''}${metric.property ? `:${metric.property}` : ''}`
    const filters = filterText(metric.filters)
    return filters ? `${name} where ${filters}` : name
  }
  const primaryFilters = filterText(primary?.filters)
  const variantRow = (metric: string, mode: string, correction: string, v: ExperimentResults['variants'][number]) => [
    metric, mode, correction, v.key, v.percentage, v.is_control, v.persons, v.conversions, v.mean, v.standard_deviation,
    v.comparison?.difference ?? null, v.comparison?.difference_low ?? null, v.comparison?.difference_high ?? null,
    v.comparison?.relative_lift ?? null, v.comparison?.relative_low ?? null, v.comparison?.relative_high ?? null,
    v.comparison?.statistic ?? null, v.comparison?.p_value ?? null, v.comparison?.adjusted_p_value ?? null,
    v.comparison?.probability_to_beat_control ?? null, v.probability_to_be_best ?? null,
    v.comparison?.credible_low ?? null, v.comparison?.credible_high ?? null, v.comparison?.significant ?? null,
  ]
  return {
    name: 'experiment-results',
    headers: [
      'metric', 'mode', 'correction', 'variant', 'percentage', 'control', 'persons', 'conversions', 'mean', 'standard_deviation',
      'difference', 'difference_low', 'difference_high', 'relative_lift', 'relative_low', 'relative_high',
      'statistic', 'p_value', 'adjusted_p_value', 'probability_to_beat_control', 'probability_to_be_best',
      'credible_low', 'credible_high', 'significant',
    ],
    rows: [
      ...data.variants.map((v) => variantRow(primaryFilters ? `primary where ${primaryFilters}` : 'primary', data.analysis.mode, data.analysis.correction, v)),
      ...data.secondary.filter((s) => !s.error).flatMap((s) => s.variants.map((v) => variantRow(metricName(s.metric), s.analysis.mode, s.analysis.correction, v))),
    ],
  }
}
