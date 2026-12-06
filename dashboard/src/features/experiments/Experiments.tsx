import { useState, type FormEvent } from 'react'
import { api, errorMessage } from '../../api/client'
import type { Experiment, ExperimentAnalysis, ExperimentComparison, ExperimentCorrection, ExperimentDesignAnswer, ExperimentInput, ExperimentMetric, ExperimentResults, ExperimentSeries, ExperimentStatus, ExperimentVariantResult, Filter, MetricKind, SampleSize } from '../../api/types'
import { Legend } from '../../components/charts/common'
import { TimeChart, type ChartSeries } from '../../components/charts/TimeChart'
import { FilterEditor, SuggestInput } from '../../components/editors'
import { Icon } from '../../components/icons'
import { Badge, Card, FormMessage, IconButton, Segmented, StatTile, Status } from '../../components/ui'
import { downloadCsv, experimentCsv } from '../../lib/csv'
import { ago, creatorLabel, dateTime, duration, num, pct } from '../../lib/format'
import { useQuery } from '../../lib/hooks'
import { ExplainCard } from '../ai/AiAnswer'
import { useAiFeature } from '../ai/AiAccess'
import { AnnotationNotes, useAnnotations } from '../insights/Annotations'

const KINDS: { id: MetricKind; label: string }[] = [
  { id: 'conversion', label: 'Conversion' },
  { id: 'funnel', label: 'Funnel' },
  { id: 'revenue', label: 'Revenue per person' },
]

const money = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const signed = (n: number, digits = 1) => `${n > 0 ? '+' : n < 0 ? '−' : ''}${Math.abs(n).toLocaleString('en-US', { maximumFractionDigits: digits, minimumFractionDigits: digits })}`
const rate = (r: number) => `${(r * 100).toLocaleString('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}%`
const pValue = (p: number | null) => (p === null ? '—' : p < 0.0001 ? '< 0.0001' : p.toFixed(4))

export function testLabel(test: ExperimentResults['test']) {
  return test.startsWith('welch_t') ? "Welch's t-test" : 'Two-proportion z-test'
}

export function correctionLabel(correction: ExperimentCorrection) {
  if (correction === 'holm') return 'Holm correction'
  if (correction === 'bh') return 'Benjamini–Hochberg correction'
  return 'no correction'
}

export function analysisLabel(analysis: ExperimentAnalysis) {
  return `${analysis.mode === 'sequential' ? 'sequential (always valid)' : 'fixed horizon'} · ${correctionLabel(analysis.correction)}`
}

export function pValueHeader(correction: ExperimentCorrection) {
  if (correction === 'holm') return 'p (Holm)'
  if (correction === 'bh') return 'p (BH)'
  return 'p'
}

const filterText = (filters?: Filter[] | null) =>
  (filters ?? []).map((f) => `${f.property} ${f.op}${f.op === 'is_set' || f.op === 'is_not_set' ? '' : ` ${f.value ?? ''}`}`).join(' and ')

export function describeMetric(m: ExperimentMetric) {
  const within = m.window_seconds ? ` within ${duration(m.window_seconds)}` : ''
  const base = m.kind === 'funnel'
    ? `Funnel ${(m.steps ?? []).join(' → ')}${within}`
    : m.kind === 'revenue'
      ? `Sum of ${m.property} on ${m.event} per person${within}`
      : `Did ${m.event}${within}`
  const where = filterText(m.filters)
  return where ? `${base} where ${where}` : base
}

function StatusBadge({ status }: { status: ExperimentStatus }) {
  if (status === 'running') return <Badge tone="good">Running</Badge>
  if (status === 'stopped') return <Badge tone="muted">Stopped</Badge>
  return <Badge tone="accent">Draft</Badge>
}

const day = (iso: string | null) => (iso ? new Date(iso).toLocaleDateString('en-US', { day: 'numeric', month: 'short', year: 'numeric' }) : '—')

export function Experiments({ id, canManage, navigate }: { id?: string; canManage: boolean; navigate: (id?: string) => void }) {
  if (id === 'new' && canManage) return <ExperimentEditor onSaved={(x) => navigate(String(x.id))} onCancel={() => navigate(undefined)} />
  if (id && id !== 'new') return <ExperimentDetail key={id} id={Number(id)} canManage={canManage} navigate={navigate} />
  return <ExperimentList canManage={canManage} navigate={navigate} />
}

function ExperimentList({ canManage, navigate }: { canManage: boolean; navigate: (id?: string) => void }) {
  const [version, setVersion] = useState(0)
  const [message, setMessage] = useState<{ text: string; error?: boolean }>()
  const list = useQuery((signal) => api.experiments(signal), [version])
  const experiments = list.data?.experiments ?? []

  const remove = async (x: Experiment) => {
    if (!window.confirm(`Delete the experiment "${x.name}"? The flag and its events stay.`)) return
    try {
      await api.deleteExperiment(x.id)
      setMessage({ text: `Deleted "${x.name}"` })
      setVersion((v) => v + 1)
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    }
  }

  return (
    <>
    <Card testId="experiments-card" title="Experiments" meta="Compare the variants of a multivariate flag on a goal; exposures come from the SDK's $feature_flag_called events"
      actions={canManage ? <button type="button" className="primary" onClick={() => navigate('new')} data-testid="new-experiment"><Icon name="plus" />New experiment</button> : undefined}>
      <FormMessage error={message?.error ? message.text : undefined} success={message?.error ? undefined : message?.text} />
      <Status state={list} empty={experiments.length === 0} emptyTitle="No experiments yet"
        emptyText="Create a multivariate feature flag, then an experiment that measures which variant converts or earns more.">
        <div className="table-wrap">
          <table data-testid="experiments-table">
            <thead>
              <tr><th>Experiment</th><th>Flag</th><th>Goal</th><th>Status</th><th>Dates</th>{canManage && <th><span className="sr-only">Actions</span></th>}</tr>
            </thead>
            <tbody>
              {experiments.map((x) => (
                <tr key={x.id} className="experiment-row" data-experiment-id={x.id}>
                  <td>
                    <button type="button" className="link strong" onClick={() => navigate(String(x.id))}>{x.name}</button>
                    {x.description && <span className="cell-sub">{x.description}</span>}
                  </td>
                  <td>
                    <code className="chip">{x.flag_key}</code>
                    <span className="cell-sub">{x.variants.map((v) => `${v.key} ${v.percentage}%`).join(' · ')}</span>
                  </td>
                  <td>{describeMetric(x.metric)}</td>
                  <td><StatusBadge status={x.status} /></td>
                  <td className="nowrap muted">{day(x.start_date)} – {x.end_date ? day(x.end_date) : x.status === 'running' ? 'now' : '—'}</td>
                  {canManage && (
                    <td className="actions">
                      <IconButton icon="trash" label={`Delete ${x.name}`} tone="danger" disabled={x.status === 'running'} onClick={() => void remove(x)} />
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Status>
    </Card>
    <SampleSizeCard />
    </>
  )
}

function SampleSizeCard() {
  const [baseline, setBaseline] = useState(10)
  const [lift, setLift] = useState(20)
  const [variants, setVariants] = useState(2)
  const [alpha, setAlpha] = useState(5)
  const [power, setPower] = useState(80)
  const [result, setResult] = useState<SampleSize>()
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)

  const calculate = async () => {
    setBusy(true)
    setError(undefined)
    try {
      setResult(await api.sampleSize({
        baseline_rate: baseline / 100, relative_lift: lift / 100, alpha: alpha / 100, power: power / 100, variants,
      }))
    } catch (err) {
      setResult(undefined)
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card testId="sample-size" title="Sample size" meta="Persons each variant needs so a two-proportion test can detect the lift"
      actions={<button type="button" className="primary" onClick={calculate} disabled={busy} data-testid="calculate-sample-size">{busy ? 'Calculating…' : 'Calculate'}</button>}>
      <div className="row sample-size-inputs">
        <label className="field" htmlFor="sample-baseline"><span>Baseline conversion</span>
          <span className="inline"><input id="sample-baseline" type="number" min={0.1} max={99.9} step={0.1} value={baseline}
            onChange={(e) => setBaseline(Number(e.target.value) || 0.1)} />%</span>
        </label>
        <label className="field" htmlFor="sample-lift"><span>Relative lift to detect</span>
          <span className="inline"><input id="sample-lift" type="number" min={1} max={1000} step={1} value={lift}
            onChange={(e) => setLift(Number(e.target.value) || 1)} />%</span>
        </label>
        <label className="field" htmlFor="sample-variants"><span>Variants (including control)</span>
          <input id="sample-variants" type="number" min={2} max={10} value={variants} onChange={(e) => setVariants(Math.max(2, Math.min(10, Number(e.target.value) || 2)))} />
        </label>
        <label className="field" htmlFor="sample-alpha"><span>Alpha</span>
          <span className="inline"><input id="sample-alpha" type="number" min={0.1} max={50} step={0.1} value={alpha}
            onChange={(e) => setAlpha(Number(e.target.value) || 0.1)} />%</span>
        </label>
        <label className="field" htmlFor="sample-power"><span>Power</span>
          <span className="inline"><input id="sample-power" type="number" min={51} max={99} value={power}
            onChange={(e) => setPower(Number(e.target.value) || 51)} />%</span>
        </label>
      </div>
      <FormMessage error={error} />
      {result && (
        <p className="sample-size-result" data-testid="sample-size-result">
          <strong>{num(result.per_variant)}</strong> persons per variant · <strong>{num(result.total)}</strong> total for {result.variants} variants
          <span className="muted small"> (alpha {rate(result.alpha)}, power {rate(result.power)})</span>
        </p>
      )}
    </Card>
  )
}

function ExperimentDetail({ id, canManage, navigate }: { id: number; canManage: boolean; navigate: (id?: string) => void }) {
  const [version, setVersion] = useState(0)
  const [editing, setEditing] = useState(false)
  const [message, setMessage] = useState<{ text: string; error?: boolean }>()
  const detail = useQuery((signal) => api.experiment(id, signal), [id, version])
  const x = detail.data

  const act = async (fn: () => Promise<Experiment>, done: string) => {
    setMessage(undefined)
    try {
      await fn()
      setMessage({ text: done })
      setVersion((v) => v + 1)
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    }
  }

  if (x && editing)
    return <ExperimentEditor experiment={x} onCancel={() => setEditing(false)} onSaved={() => { setEditing(false); setVersion((v) => v + 1) }} />

  const actions = (
    <>
      <button type="button" onClick={() => navigate(undefined)}><Icon name="chevron-left" />All experiments</button>
      {x && canManage && x.status !== 'running' && <button type="button" onClick={() => setEditing(true)} data-testid="edit-experiment">Edit</button>}
      {x && canManage && x.status === 'draft' && (
        <button type="button" className="primary" data-testid="start-experiment"
          onClick={() => window.confirm(`Start "${x.name}"? The variants of ${x.flag_key} are locked until you stop it.`) && void act(() => api.startExperiment(x.id), 'Experiment started')}>Start</button>
      )}
      {x && canManage && x.status === 'running' && (
        <button type="button" data-testid="stop-experiment"
          onClick={() => window.confirm(`Stop "${x.name}"? Results keep the data up to now and the flag's variants unlock.`) && void act(() => api.stopExperiment(x.id), 'Experiment stopped')}>Stop</button>
      )}
    </>
  )

  return (
    <div className="stack">
      <Card testId="experiment-card" title={x ? <>{x.name} <StatusBadge status={x.status} /></> : 'Experiment'}
        meta={x && <>Flag <code className="chip">{x.flag_key}</code>{!x.flag_enabled && ' (disabled)'} · {describeMetric(x.metric)} · compared with <code className="chip">{x.control_variant}</code></>}
        actions={actions}>
        <FormMessage error={message?.error ? message.text : undefined} success={message?.error ? undefined : message?.text} />
        <Status state={detail}>
          {x && (
            <>
              {x.description && <p className="experiment-description">{x.description}</p>}
              <p className="footnote">
                {x.start_date ? <>From {dateTime(x.start_date)} to {x.end_date ? dateTime(x.end_date) : 'now'}. </> : 'Not started yet; results appear once it has a start date. '}
                {x.status === 'running' && <><Icon name="lock" size={13} /> Variants of {x.flag_key} are locked while it runs. </>}
                Updated {ago(x.updated_at)} by {creatorLabel(x.updated_by)}.
              </p>
            </>
          )}
        </Status>
      </Card>
      {x?.start_date && <ExperimentResultsCard experiment={x} version={version} />}
    </div>
  )
}

function ExperimentResultsCard({ experiment, version }: { experiment: Experiment; version: number }) {
  const results = useQuery((signal) => api.experimentResults(experiment.id, signal), [experiment.id, version])
  const r = results.data
  const revenue = experiment.metric.kind === 'revenue'
  const exposed = r?.variants.reduce((s, v) => s + v.persons, 0) ?? 0

  return (
    <Card testId="experiment-results" title="Results"
      meta={r && `${testLabel(r.test)} against ${r.control_variant} · ${analysisLabel(r.analysis)} · ${dateTime(r.date_from)} – ${dateTime(r.date_to)}`}
      actions={r && (
        <button type="button" className="icon-button" onClick={() => downloadCsv(experimentCsv(r, experiment.metric))}
          aria-label="Download CSV" title="Download CSV" data-testid="experiment-export-csv"><Icon name="download" /></button>
      )}>
      <Status state={results} empty={exposed === 0} emptyTitle="No exposures yet"
        emptyText={`Persons are counted from their first $feature_flag_called event for ${experiment.flag_key} in the experiment's dates.`}>
        {r && (
          <div className="stack">
            {r.srm?.warning && (
              <div className="notice warn" role="alert" data-testid="srm-warning">
                <Icon name="bell" />
                <span><strong>Sample ratio mismatch.</strong> Exposed persons do not match the flag's split ({r.variants.map((v) => `${v.key} ${v.percentage}%`).join(', ')}):
                  chi-square {r.srm.chi_square.toFixed(2)}, p = {pValue(r.srm.p_value)} &lt; {r.srm.threshold}. Check how the flag is read before trusting these results.</span>
              </div>
            )}
            <div className="stats">
              <StatTile label="Exposed persons" value={num(exposed)} hint="First exposure inside the dates" testId="experiment-exposed" />
              <StatTile label="Excluded" value={num(r.excluded_persons)} hint="Saw more than one variant" />
              <StatTile label="Sample ratio" value={r.srm ? (r.srm.warning ? 'Mismatch' : 'OK') : '—'} hint={r.srm ? `p = ${pValue(r.srm.p_value)}` : 'Needs exposures'} />
              <StatTile label="Goal" value={revenue ? 'Revenue' : experiment.metric.kind === 'funnel' ? 'Funnel' : 'Conversion'} hint={describeMetric(experiment.metric)} />
            </div>
            {r.series.length > 0 && <ExperimentChart results={r} metric={experiment.metric} />}
            <ResultsTable variants={r.variants} revenue={revenue} analysis={r.analysis} currency={r.base_currency} />
            {r.secondary.map((s, i) => (
              <div className="editor-block" key={i} data-testid="secondary-result">
                <div className="editor-title">Secondary: {describeMetric(s.metric)}</div>
                {s.error ? <p className="form-message error">{s.error}</p> : <ResultsTable variants={s.variants} revenue={s.metric.kind === 'revenue'} analysis={s.analysis} currency={r.base_currency} />}
              </div>
            ))}
            <ExplainCard title="AI interpretation" feature="experiment_explain" load={() => api.explainExperiment(experiment.id)}
              hint="A plain-language reading of these results with a rule-based decision (ship, keep running, stop) and follow-up ideas." />
          </div>
        )}
      </Status>
    </Card>
  )
}

export function chartableSeries(buckets: string[], input: ExperimentSeries[]): { buckets: string[]; series: ChartSeries[] } {
  const first = buckets.findIndex((_, i) => input.some((s) => s.values[i] != null))
  if (first < 0) return { buckets: [], series: [] }
  const trimmed = buckets.slice(first)
  return {
    buckets: trimmed,
    series: input.map((s, i) => {
      let previous: number | null = null
      const values = trimmed.map((_, j) => {
        const value = s.values[first + j] ?? previous ?? 0
        previous = value
        return value
      })
      return { key: s.variant, label: s.variant, colorIndex: i, values }
    }),
  }
}

function ExperimentChart({ results, metric }: { results: ExperimentResults; metric: ExperimentMetric }) {
  const chart = chartableSeries(results.series[0]?.buckets ?? [], results.series)
  const annotations = useAnnotations(chart.buckets, results.interval)
  const title = metric.kind === 'revenue' ? 'Cumulative revenue per person by exposure date'
    : metric.kind === 'funnel' ? 'Cumulative funnel conversion by exposure date'
      : 'Cumulative conversion rate by exposure date'
  if (chart.buckets.length === 0) return null
  return (
    <Card testId="experiment-chart" title={title} meta={describeMetric(metric)}>
      <Legend items={chart.series.map((s) => ({ label: s.label, colorIndex: s.colorIndex }))} />
      <TimeChart buckets={chart.buckets} interval={results.interval} series={chart.series} mode="line" notes={annotations.notes} />
      <AnnotationNotes notes={annotations.notes} from={annotations.from} to={annotations.to} onChange={annotations.reload} />
    </Card>
  )
}

function ResultsTable({ variants, revenue, analysis, currency }: { variants: ExperimentVariantResult[]; revenue: boolean; analysis: ExperimentAnalysis; currency?: string | null }) {
  const values = variants.flatMap((v) => (v.comparison ? [v.comparison.relative_low, v.comparison.relative_high, v.comparison.relative_lift] : []))
    .filter((n): n is number => n !== null)
  const extent = Math.max(0.05, ...values.map(Math.abs))
  const amount = (n: number) => `${money.format(n)}${currency ? ` ${currency}` : ''}`
  const value = (v: ExperimentVariantResult) => (revenue ? amount(v.mean) : rate(v.mean))
  const diff = (n: number) => (revenue ? signed(n, 2) : `${signed(n * 100)} pp`)
  const interval = analysis.mode === 'sequential' ? 'confidence sequence' : '95% CI'

  return (
    <div className="table-wrap">
      <table className="experiment-table">
        <thead>
          <tr>
            <th>Variant</th><th className="num">Persons</th><th className="num">{revenue ? 'Buyers' : 'Converted'}</th>
            <th className="num">{revenue ? 'Mean per person' : 'Conversion rate'}</th><th className="num">Difference ({interval})</th>
            <th>Relative lift ({interval})</th><th className="num">Chance to beat control</th><th className="num">Chance to be best</th>
            <th className="num">{pValueHeader(analysis.correction)}</th><th>Result</th>
          </tr>
        </thead>
        <tbody>
          {variants.map((v) => (
            <tr key={v.key} className="experiment-variant" data-variant={v.key}>
              <td><code className="chip">{v.key}</code>{v.is_control && <span className="cell-sub">control · {v.percentage}%</span>}{!v.is_control && <span className="cell-sub">{v.percentage}%</span>}</td>
              <td className="num">{num(v.persons)}</td>
              <td className="num">{num(v.conversions)}</td>
              <td className="num strong">{value(v)}{revenue && v.standard_deviation !== null && <span className="cell-sub">sd {amount(v.standard_deviation)}</span>}</td>
              <td className="num">{v.comparison ? <>{diff(v.comparison.difference)}<CiText c={v.comparison} format={diff} /></> : <span className="muted">—</span>}</td>
              <td>{v.comparison ? <LiftBar c={v.comparison} extent={extent} /> : <span className="muted">{v.is_control ? 'baseline' : 'not enough data'}</span>}</td>
              <td className="num">{v.comparison?.probability_to_beat_control == null ? <span className="muted">—</span> : rate(v.comparison.probability_to_beat_control)}</td>
              <td className="num">{v.probability_to_be_best === null ? <span className="muted">—</span> : rate(v.probability_to_be_best)}</td>
              <td className="num">{v.comparison ? pValue(v.comparison.adjusted_p_value ?? v.comparison.p_value) : '—'}</td>
              <td>{v.comparison ? <Verdict c={v.comparison} /> : null}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function CiText({ c, format }: { c: ExperimentComparison; format: (n: number) => string }) {
  if (c.difference_low === null || c.difference_high === null) return null
  return <span className="cell-sub">{format(c.difference_low)} to {format(c.difference_high)}</span>
}

function LiftBar({ c, extent }: { c: ExperimentComparison; extent: number }) {
  if (c.relative_lift === null) return <span className="muted">—</span>
  const pos = (n: number) => `${Math.min(100, Math.max(0, 50 + (n / extent) * 50))}%`
  const low = c.relative_low ?? c.relative_lift
  const high = c.relative_high ?? c.relative_lift
  const tone = c.significant ? (c.relative_lift > 0 ? 'good' : 'bad') : 'neutral'
  return (
    <div className="lift">
      <span className="lift-value">{signed(c.relative_lift * 100)}%</span>
      <span className="lift-track" aria-hidden>
        <span className="lift-zero" />
        <span className={`lift-range ${tone}`} style={{ left: pos(low), width: `calc(${pos(high)} - ${pos(low)})` }} />
        <span className={`lift-point ${tone}`} style={{ left: pos(c.relative_lift) }} />
      </span>
      {c.relative_low !== null && c.relative_high !== null && <span className="cell-sub">{signed(c.relative_low * 100)}% to {signed(c.relative_high * 100)}%</span>}
    </div>
  )
}

function Verdict({ c }: { c: ExperimentComparison }) {
  if (c.p_value === null) return <Badge tone="muted">No test</Badge>
  if (!c.significant) return <Badge tone="muted">Not significant</Badge>
  return c.difference > 0 ? <Badge tone="good">Significant win</Badge> : <Badge tone="danger">Significant loss</Badge>
}

const hours = (seconds?: number | null) => (seconds ? String(Math.round((seconds / 3600) * 100) / 100) : '')
const toDay = (iso: string | null) => (iso ? iso.slice(0, 10) : '')

const metricFilters = (filters?: Filter[] | null) => {
  const kept = (filters ?? []).filter((f) => f.scope === 'event' && f.property.trim() !== '' && (f.op === 'is_set' || (f.value ?? '').trim() !== ''))
  return kept.length ? kept : null
}

function normalizeMetric(metric: ExperimentMetric): ExperimentMetric {
  const filters = metricFilters(metric.filters)
  if (metric.kind === 'funnel')
    return { kind: 'funnel', steps: (metric.steps ?? []).map((s) => s.trim()).filter(Boolean), window_seconds: metric.window_seconds ?? null, filters }
  return {
    kind: metric.kind, event: (metric.event ?? '').trim(), window_seconds: metric.window_seconds ?? null,
    property: metric.kind === 'revenue' ? (metric.property ?? '').trim() : null, filters,
  }
}

function SecondaryMetricRow({ metric, index, onChange, onRemove }: {
  metric: ExperimentMetric; index: number; onChange: (m: ExperimentMetric) => void; onRemove: () => void
}) {
  return (
    <div data-testid="secondary-metric">
      <div className="row">
        <select value={metric.kind} onChange={(e) => onChange({ ...metric, kind: e.target.value as MetricKind })}
          aria-label={`Secondary ${index + 1} kind`}>
          {KINDS.map((k) => <option key={k.id} value={k.id}>{k.label}</option>)}
        </select>
        {metric.kind === 'funnel' ? (
          <input value={(metric.steps ?? []).join(', ')} placeholder="step, step, ..."
            onChange={(e) => onChange({ ...metric, kind: 'funnel', steps: e.target.value.split(',') })} aria-label={`Secondary ${index + 1} steps`} />
        ) : (
          <>
            <SuggestInput list="events" placeholder="event" value={metric.event ?? ''} onChange={(event) => onChange({ ...metric, event })}
              aria-label={`Secondary ${index + 1} event`} />
            {metric.kind === 'revenue' && (
              <SuggestInput list="event-props" placeholder="amount property" value={metric.property ?? ''}
                onChange={(property) => onChange({ ...metric, property })} aria-label={`Secondary ${index + 1} property`} />
            )}
          </>
        )}
        <input type="number" min={0} step="any" className="narrow" value={hours(metric.window_seconds)} placeholder="window"
          onChange={(e) => onChange({ ...metric, window_seconds: e.target.value.trim() === '' ? null : Math.round(Number(e.target.value) * 3600) })}
          aria-label={`Secondary ${index + 1} window`} />
        <span className="muted small">hours</span>
        <IconButton icon="close" label={`Remove secondary metric ${index + 1}`} onClick={onRemove} />
      </div>
      <FilterEditor filters={metric.filters ?? []} onChange={(filters) => onChange({ ...metric, filters })} eventOnly />
    </div>
  )
}

function ExperimentEditor({ experiment, onSaved, onCancel }: { experiment?: Experiment; onSaved: (x: Experiment) => void; onCancel: () => void }) {
  const flags = useQuery((signal) => api.flags(signal), [])
  const multivariate = (flags.data?.flags ?? []).filter((f) => f.variants.length >= 2)
  const [name, setName] = useState(experiment?.name ?? '')
  const [description, setDescription] = useState(experiment?.description ?? '')
  const [flagId, setFlagId] = useState<number | undefined>(experiment?.flag_id)
  const [control, setControl] = useState(experiment?.control_variant ?? '')
  const [kind, setKind] = useState<MetricKind>(experiment?.metric.kind ?? 'conversion')
  const [event, setEvent] = useState(experiment?.metric.event ?? '')
  const [steps, setSteps] = useState<string[]>(experiment?.metric.steps ?? ['', ''])
  const [property, setProperty] = useState(experiment?.metric.property ?? '')
  const [filters, setFilters] = useState<Filter[]>(experiment?.metric.filters ?? [])
  const [windowHours, setWindowHours] = useState(hours(experiment?.metric.window_seconds))
  const [secondary, setSecondary] = useState<ExperimentMetric[]>(experiment?.secondary_metrics ?? [])
  const [analysis, setAnalysis] = useState<ExperimentAnalysis>(experiment?.analysis ?? { mode: 'fixed', correction: 'none', minimum_effect: 0.1 })
  const [minimumEffect, setMinimumEffect] = useState(Math.round((experiment?.analysis.minimum_effect ?? 0.1) * 100))
  const [startDate, setStartDate] = useState(toDay(experiment?.start_date ?? null))
  const [endDate, setEndDate] = useState(toDay(experiment?.end_date ?? null))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [designHypothesis, setDesignHypothesis] = useState('')
  const [designEffect, setDesignEffect] = useState(10)
  const [designVariants, setDesignVariants] = useState(2)
  const [design, setDesign] = useState<ExperimentDesignAnswer>()
  const [designBusy, setDesignBusy] = useState(false)
  const [designError, setDesignError] = useState<string>()
  const designAi = useAiFeature('experiment_explain')

  const flag = multivariate.find((f) => f.id === flagId) ?? multivariate[0]
  const selectedFlag = flagId ?? flag?.id
  const variants = flag?.variants ?? experiment?.variants ?? []
  const valid = name.trim() !== '' && selectedFlag !== undefined &&
    (kind === 'funnel' ? steps.filter((s) => s.trim()).length >= 2 : event.trim() !== '' && (kind !== 'revenue' || property.trim() !== '')) &&
    secondary.every((m) => m.kind === 'funnel'
      ? (m.steps ?? []).filter((s) => s.trim()).length >= 2
      : !!m.event?.trim() && (m.kind !== 'revenue' || !!m.property?.trim()))

  const generateDesign = async () => {
    const text = designHypothesis.trim()
    if (!text) return
    setDesignBusy(true)
    setDesignError(undefined)
    try {
      setDesign(await api.aiExperimentDesign(text, designEffect / 100, designVariants))
    } catch (err) {
      setDesignError(errorMessage(err))
    } finally {
      setDesignBusy(false)
    }
  }

  const useDesign = () => {
    if (!design) return
    setName(design.name)
    setDescription(designHypothesis.trim())
    setKind('funnel')
    setSteps(design.primary_metric.steps ?? [design.entry_event, design.goal_event])
    setWindowHours(String((design.primary_metric.window_seconds ?? 604800) / 3600))
    setProperty('')
    setFilters(design.primary_metric.filters ?? [])
    setSecondary(design.secondary_metrics)
    setMinimumEffect(Math.round(design.assumptions.minimum_effect * 100))
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(undefined)
    try {
      const windowSeconds = windowHours.trim() === '' ? null : Math.round(Number(windowHours) * 3600)
      const metric = normalizeMetric(kind === 'funnel'
        ? { kind, steps: steps.map((s) => s.trim()).filter(Boolean), window_seconds: windowSeconds, filters }
        : { kind, event: event.trim(), window_seconds: windowSeconds, property: kind === 'revenue' ? property.trim() : null, filters })
      const body: ExperimentInput = {
        name: name.trim(), description: description.trim(), flag_id: selectedFlag!, control_variant: variants.some((v) => v.key === control) ? control : '',
        metric,
        secondary_metrics: secondary.map(normalizeMetric),
        analysis: { ...analysis, minimum_effect: Math.max(0.01, Math.min(1, minimumEffect / 100)) },
        start_date: startDate === toDay(experiment?.start_date ?? null) && experiment ? undefined : startDate,
        end_date: endDate === toDay(experiment?.end_date ?? null) && experiment ? undefined : endDate,
      }
      onSaved(experiment ? await api.updateExperiment(experiment.id, body) : await api.createExperiment(body))
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={submit} data-testid="experiment-editor">
      {!experiment && designAi && (
        <div data-ai-design="">
          <Card title="Design with AI" meta="A hypothesis becomes a funnel metric; ReapDeep computes the sample size and duration from the last 28 days">
            <div className="field-pair">
              <label className="field" htmlFor="design-hypothesis"><span>Hypothesis</span>
                <textarea id="design-hypothesis" rows={2} maxLength={1000} value={designHypothesis} onChange={(e) => setDesignHypothesis(e.target.value)}
                  placeholder="A one-page checkout sells more" data-ai-design-input="" />
              </label>
              <label className="field" htmlFor="design-effect"><span>Minimum effect</span>
                <span className="inline"><input id="design-effect" type="number" min={1} max={100} value={designEffect}
                  onChange={(e) => setDesignEffect(Math.max(1, Math.min(100, Number(e.target.value) || 1)))} />%</span>
              </label>
              <label className="field" htmlFor="design-variants"><span>Variants</span>
                <input id="design-variants" type="number" min={2} max={5} value={designVariants}
                  onChange={(e) => setDesignVariants(Math.max(2, Math.min(5, Number(e.target.value) || 2)))} />
              </label>
            </div>
            <div className="row">
              <button type="button" className="primary" onClick={generateDesign} disabled={designBusy || !designHypothesis.trim()} data-ai-design-generate="">{designBusy ? 'Designing…' : 'Generate'}</button>
              {design && <button type="button" onClick={useDesign} data-ai-design-use="">Use this design</button>}
            </div>
            {designError && <p className="form-message error" role="alert" data-ai-design-error="">{designError}</p>}
            {design && (
              <div data-ai-design-result="">
                <p className="strong">{design.name}</p>
                <p className="muted small">{design.rationale}</p>
                <div className="stats">
                  <StatTile label="Baseline" value={pct(design.baseline_rate)} />
                  <StatTile label="Daily traffic" value={num(Math.round(design.daily_traffic))} />
                  <StatTile label="Per variant" value={num(design.sample_size_per_variant)} />
                  <StatTile label="Total" value={num(design.total_sample)} />
                  <StatTile label="Estimated days" value={design.estimated_days === null ? '—' : num(design.estimated_days)} />
                </div>
                {design.warnings.length > 0 && <ul data-ai-design-warnings="">{design.warnings.map((w) => <li key={w}>{w}</li>)}</ul>}
              </div>
            )}
          </Card>
        </div>
      )}
      <Card title={experiment ? `Edit ${experiment.name}` : 'New experiment'} actions={<>
        <button type="button" onClick={onCancel}>Cancel</button>
        <button type="submit" className="primary" disabled={busy || !valid}>{busy ? 'Saving…' : experiment ? 'Save changes' : 'Create experiment'}</button>
      </>}>
        <div className="flag-editor">
          <div className="field-pair">
            <label className="field" htmlFor="experiment-name"><span>Name</span>
              <input id="experiment-name" value={name} onChange={(e) => setName(e.target.value)} maxLength={200} placeholder="New checkout flow" />
            </label>
            <label className="field" htmlFor="experiment-description"><span>Hypothesis</span>
              <input id="experiment-description" value={description} onChange={(e) => setDescription(e.target.value)} maxLength={1000} placeholder="The one-page checkout sells more" />
            </label>
          </div>

          <div className="field-pair">
            <label className="field" htmlFor="experiment-flag"><span>Feature flag</span>
              <select id="experiment-flag" value={selectedFlag ?? ''} disabled={experiment !== undefined && experiment.status !== 'draft'}
                onChange={(e) => { setFlagId(Number(e.target.value)); setControl('') }}>
                {multivariate.length === 0 && <option value="">No multivariate flags yet</option>}
                {multivariate.map((f) => <option key={f.id} value={f.id}>{f.key} ({f.variants.map((v) => `${v.key} ${v.percentage}%`).join(', ')})</option>)}
              </select>
            </label>
            <label className="field" htmlFor="experiment-control"><span>Control variant</span>
              <select id="experiment-control" value={variants.some((v) => v.key === control) ? control : variants[0]?.key ?? ''} onChange={(e) => setControl(e.target.value)}>
                {variants.map((v) => <option key={v.key} value={v.key}>{v.key}</option>)}
              </select>
            </label>
          </div>

          <div className="editor-block">
            <span className="editor-title">Goal</span>
            <span className="editor-hint">Counted per person, only after their first exposure to the flag. Persons who saw more than one variant are left out.</span>
            <Segmented label="Goal metric" value={kind} onChange={setKind} options={KINDS} />
            {kind === 'funnel' ? (
              <>
                {steps.map((s, i) => (
                  <div className="row" key={i}>
                    <span className="muted small">{i + 1}.</span>
                    <SuggestInput list="events" placeholder="event" value={s} onChange={(v) => setSteps(steps.map((x, j) => (j === i ? v : x)))} aria-label={`Step ${i + 1} event`} />
                    {steps.length > 2 && <IconButton icon="close" label="Remove step" onClick={() => setSteps(steps.filter((_, j) => j !== i))} />}
                  </div>
                ))}
                {steps.length < 8 && <button type="button" className="add-button" onClick={() => setSteps([...steps, ''])}>+ Add step</button>}
              </>
            ) : (
              <div className="row">
                <SuggestInput list="events" placeholder="event, e.g. purchase" value={event} onChange={setEvent} aria-label="Goal event" />
                {kind === 'revenue' && <SuggestInput list="event-props" placeholder="amount property" value={property} onChange={setProperty} aria-label="Amount property" />}
              </div>
            )}
            <div className="row sentence">
              <span>{kind === 'funnel' ? 'Complete the steps within' : 'Count it within'}</span>
              <input type="number" min={0} step="any" className="narrow" value={windowHours} onChange={(e) => setWindowHours(e.target.value)} aria-label="Window in hours"
                placeholder={kind === 'funnel' ? '168' : 'any'} />
              <span>hours {kind === 'funnel' ? '(default 7 days)' : 'of the first exposure (empty: until the end)'}</span>
            </div>
            <FilterEditor filters={filters} onChange={setFilters} eventOnly />
          </div>

          <div className="editor-block">
            <span className="editor-title">Secondary metrics</span>
            <span className="editor-hint">Up to three more goals. Each is compared with the same control, after the same exposure.</span>
            {secondary.map((m, i) => (
              <SecondaryMetricRow key={i} metric={m} index={i} onChange={(next) => setSecondary(secondary.map((x, j) => (j === i ? next : x)))}
                onRemove={() => setSecondary(secondary.filter((_, j) => j !== i))} />
            ))}
            {secondary.length < 3 && (
              <button type="button" className="add-button" data-testid="add-secondary-metric"
                onClick={() => setSecondary([...secondary, { kind: 'conversion', event: '' }])}>+ Add secondary metric</button>
            )}
          </div>

          <div className="editor-block">
            <span className="editor-title">Analysis</span>
            <div className="field-pair">
              <label className="field" htmlFor="experiment-mode"><span>Mode</span>
                <select id="experiment-mode" value={analysis.mode} onChange={(e) => setAnalysis({ ...analysis, mode: e.target.value as ExperimentAnalysis['mode'] })}>
                  <option value="fixed">Fixed horizon</option>
                  <option value="sequential">Sequential — look any time</option>
                </select>
                <span className="editor-hint">Fixed compares at the planned end; sequential keeps p-values valid when you look early.</span>
              </label>
              <label className="field" htmlFor="experiment-correction"><span>Correction</span>
                <select id="experiment-correction" value={analysis.correction} onChange={(e) => setAnalysis({ ...analysis, correction: e.target.value as ExperimentAnalysis['correction'] })}>
                  <option value="none">None</option>
                  <option value="holm">Holm</option>
                  <option value="bh">Benjamini–Hochberg</option>
                </select>
                <span className="editor-hint">Holm controls any false win; Benjamini–Hochberg controls the false discovery rate.</span>
              </label>
            </div>
            {analysis.mode === 'sequential' && (
              <label className="field" htmlFor="experiment-minimum-effect"><span>Minimum effect</span>
                <span className="inline"><input id="experiment-minimum-effect" type="number" min={1} max={100} value={minimumEffect}
                  onChange={(e) => setMinimumEffect(Math.max(1, Math.min(100, Number(e.target.value) || 1)))} />%</span>
                <span className="editor-hint">The relative effect the sequential test is tuned to detect.</span>
              </label>
            )}
          </div>

          <div className="field-pair">
            <label className="field" htmlFor="experiment-start"><span>Start date</span>
              <input id="experiment-start" type="date" value={startDate} onChange={(e) => setStartDate(e.target.value)} />
            </label>
            <label className="field" htmlFor="experiment-end"><span>End date</span>
              <input id="experiment-end" type="date" value={endDate} onChange={(e) => setEndDate(e.target.value)} />
            </label>
          </div>
          <p className="footnote">Leave the start date empty to start counting when you press Start. Dates are in the project's time zone. While the experiment runs the flag's variants and percentages cannot change; rollout, targeting and on/off still can.</p>
          <FormMessage error={error} />
        </div>
      </Card>
    </form>
  )
}
