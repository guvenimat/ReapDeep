import { useContext, useState } from 'react'
import { api, errorMessage } from '../../api/client'
import type { Breakdown, CohortDefinition, Filter, FunnelResponse } from '../../api/types'
import { readState, toDateRange, type Range } from '../../app/route'
import { Legend, MAX_SERIES, seriesColor } from '../../components/charts/common'
import { FunnelChart, type FunnelGroup } from '../../components/charts/FunnelChart'
import { AddButton, BreakdownEditor, completeBreakdown, completeFilters, EditorSection, FilterEditor, MetaContext, SuggestInput, eventOrAction } from '../../components/editors'
import { Card, FormMessage, IconButton, Segmented, StatTile, Status } from '../../components/ui'
import { breakdownLabel, duration, ms, num, pct, shortId } from '../../lib/format'
import { useDebounced, useQuery } from '../../lib/hooks'
import { useCanEdit } from '../../lib/access'
import { SaveInsight } from '../insights/SaveInsight'
import { funnelsCsv } from '../../lib/csv'
import { ExplainCard } from '../ai/AiAnswer'
import { CorrelationCard } from './Correlation'

export interface FunnelState { steps: string[]; step_filters?: Filter[][]; window_seconds: number; filters: Filter[]; breakdown?: Breakdown; sampling: number; aggregation_group_type?: string }

export const FUNNEL_DEFAULT: FunnelState = { steps: ['$pageview', '$identify'], window_seconds: 7 * 86400, filters: [], sampling: 1 }
const WINDOWS = [
  { id: 3600, label: '1h' }, { id: 86400, label: '1d' }, { id: 7 * 86400, label: '7d' }, { id: 30 * 86400, label: '30d' },
]
const SAMPLING = [
  { id: 1, label: 'Exact' }, { id: 0.25, label: '25%' }, { id: 0.1, label: '10%' },
]

const stepName = (s: { event: string } | { action: string }) => ('action' in s ? s.action : s.event)

export function funnelBody(state: FunnelState, range: Range) {
  return {
    steps: state.steps
      .map((s, i) => ({ step: s, filters: completeFilters(state.step_filters?.[i] ?? []) }))
      .filter((s) => s.step.trim())
      .map(({ step, filters }) => ({ ...eventOrAction(step), ...(filters.length ? { filters } : {}) })),
    window_seconds: state.window_seconds,
    filters: completeFilters(state.filters),
    breakdown: completeBreakdown(state.breakdown),
    sampling: state.sampling,
    ...(state.aggregation_group_type ? { aggregation_group_type: state.aggregation_group_type } : {}),
    ...toDateRange(range),
  }
}

export function funnelCohortDefinition(body: ReturnType<typeof funnelBody>, step: number, rangeDays: number): CohortDefinition {
  if ('aggregation_group_type' in body && body.aggregation_group_type) throw new Error('A group funnel cannot be saved as a cohort')
  if (body.steps.some((s) => 'action' in s)) throw new Error('A dynamic cohort cannot follow a funnel with actions yet; save a static cohort instead')
  if (body.filters.some((f) => f.scope !== 'event'))
    throw new Error('A dynamic funnel cohort cannot keep filters; save a fixed list instead')
  const stepFilters = body.steps.map((s) => {
    const own = s.filters ?? []
    if (own.some((f) => f.scope !== 'event'))
      throw new Error('A dynamic funnel cohort cannot keep filters; save a fixed list instead')
    return [...own, ...body.filters]
  })
  return {
    groups: [{ conditions: [{
      type: 'funnel',
      steps: body.steps.map(stepName),
      ...(stepFilters.some((f) => f.length > 0) ? { step_filters: stepFilters } : {}),
      outcome: 'dropped',
      step,
      window_seconds: Math.min(90 * 86400, Math.max(60, body.window_seconds)),
      within_days: Math.min(90, Math.max(1, rangeDays || 30)),
    }] }],
  }
}

export function funnelGroups(data?: FunnelResponse, breakdownProperty?: string | null): FunnelGroup[] {
  return (data?.results ?? []).slice(0, MAX_SERIES).map((r, i) => ({
    label: r.breakdown_value === null ? 'All' : breakdownLabel(r.breakdown_value, breakdownProperty), colorIndex: i, counts: r.steps.map((s) => s.count),
  }))
}

export function Funnels({ params, range, onChange, onInsight }: {
  params: URLSearchParams; range: Range; onChange: (q: string) => void; onInsight: (id?: string) => void
}) {
  const state = readState(params, FUNNEL_DEFAULT)
  const meta = useContext(MetaContext)
  const set = (patch: Partial<FunnelState>) => onChange(JSON.stringify({ ...state, ...patch }))

  const request = useDebounced(JSON.stringify(funnelBody(state, range)))
  const q = useQuery((signal) => {
    const body = JSON.parse(request)
    return body.steps.length >= 2 ? api.funnels(body, signal) : Promise.reject(new Error('Enter at least 2 steps'))
  }, [request])

  const results = (q.data?.results ?? []).slice(0, MAX_SERIES)
  const groups = funnelGroups(q.data, state.breakdown?.property)
  const stepNames = q.data?.results[0]?.steps.map((s) => s.event) ?? []
  const overall = q.data?.results.length === 1 ? q.data.results[0].steps : undefined
  const last = overall?.[overall.length - 1]
  const worst = overall?.slice(1).reduce((w, s) => (s.conversion_from_previous < w.conversion_from_previous ? s : w), overall[1])
  const times = q.data?.times
  const timeOf = (step: number) => times?.steps.find((t) => t.step === step)
  const [dropped, setDropped] = useState<number>()
  const body = JSON.parse(request)

  const changeSteps = (steps: string[], removed?: number) => {
    const filters = state.step_filters
      ? steps.map((_, i) => state.step_filters![removed === undefined || i < removed ? i : i + 1] ?? [])
      : undefined
    set({ steps, step_filters: filters?.some((f) => f.length > 0) ? filters : undefined })
  }
  const setStepFilters = (index: number, filters: Filter[]) => {
    const all = state.steps.map((_, i) => state.step_filters?.[i] ?? [])
    all[index] = filters
    set({ step_filters: all.some((f) => f.length > 0) ? all : undefined })
  }

  return (
    <div className="layout">
      <aside className="panel">
        <EditorSection title="Steps">
          {state.steps.map((s, i) => (
            <div key={i}>
              <div className="row step-row">
                <span className="step-no">{i + 1}</span>
                <SuggestInput list="events-actions" placeholder="event or action" value={s} aria-label={`Step ${i + 1}`}
                  onChange={(v) => set({ steps: state.steps.map((x, k) => (k === i ? v : x)) })} />
                {state.steps.length > 2 && (
                  <IconButton icon="close" label="Remove step" onClick={() => changeSteps(state.steps.filter((_, k) => k !== i), i)} />
                )}
              </div>
              {(state.step_filters?.[i]?.length ?? 0) > 0 ? (
                <FilterEditor filters={state.step_filters![i]} onChange={(filters) => setStepFilters(i, filters)} eventOnly />
              ) : (
                <button type="button" className="link small" onClick={() => setStepFilters(i, [{ scope: 'event', property: '', op: 'eq', value: '' }])}>
                  + filter
                </button>
              )}
            </div>
          ))}
          {state.steps.length < 8 && <AddButton onClick={() => changeSteps([...state.steps, ''])}>Add step</AddButton>}
        </EditorSection>
        <EditorSection title="Conversion window">
          <Segmented<number> size="sm" label="Conversion window" value={state.window_seconds} options={WINDOWS} onChange={(v) => set({ window_seconds: v })} />
        </EditorSection>
        <EditorSection title="Precision" hint="Sampling hashes persons and scales the counts back up; it trades exactness for speed on large projects.">
          <Segmented<number> size="sm" label="Sampling" value={state.sampling} options={SAMPLING} onChange={(v) => set({ sampling: v })} />
        </EditorSection>
        <EditorSection title="Aggregate by" hint="Group funnels count a step when any member of the group does it.">
          <select value={state.aggregation_group_type ?? ''} onChange={(e) => set({ aggregation_group_type: e.target.value || undefined })} aria-label="Aggregate by">
            <option value="">Person</option>
            {(meta?.group_types ?? []).map((g) => <option key={g.name} value={g.name}>{g.name}</option>)}
          </select>
        </EditorSection>
        <FilterEditor filters={state.filters} onChange={(filters) => set({ filters })} allowGroup />
        <BreakdownEditor value={state.breakdown} onChange={(breakdown) => set({ breakdown })} allowCohort allowGroup />
      </aside>

      <section className="content">
        <SaveInsight kind="funnels" query={state} params={params} onInsight={onInsight} csv={q.data && funnelsCsv(q.data)} />
        <Status state={q} empty={groups.every((g) => g.counts[0] === 0)}>
          {overall && last && (
            <div className="stats">
              <StatTile label="Entered" value={num(overall[0].count)} hint={overall[0].event} />
              <StatTile label="Converted" value={pct(last.conversion_from_first)} hint={`${num(last.count)} reached ${last.event}`} />
              {worst && <StatTile label="Biggest drop-off" value={pct(1 - worst.conversion_from_previous)} hint={`Before ${worst.event}`} />}
              {times?.median_seconds != null && (
                <StatTile label="Median time to convert" value={duration(times.median_seconds)} testId="funnel-median-time"
                  hint={`average ${duration(times.avg_seconds ?? 0)}, first to last step`} />
              )}
            </div>
          )}

          <ExplainCard load={() => api.explainInsight('funnels', JSON.parse(request))}
            hint="Where people drop off the most and what to try at that step." />
          <Card testId="funnel-chart" title="Conversion"
            meta={<>{q.data && q.data.sampling < 1 && <span data-testid="funnel-sampled">Sampled: {pct(q.data.sampling)} of persons, counts scaled · </span>}{ms(q.data?.took_ms ?? 0)}</>}>
            <Legend items={groups.map((g) => ({ label: g.label, colorIndex: g.colorIndex }))} />
            <FunnelChart steps={stepNames} groups={groups} />
          </Card>
          {results.length > 0 && <CorrelationCard request={request} />}

          <Card title="Step details">
            <div className="table-wrap">
              <table data-testid="funnel-table">
                <thead>
                  <tr>
                    {groups.length > 1 && <th>Breakdown</th>}
                    <th>Step</th>
                    <th className="num">Persons</th>
                    <th className="num">Of first step</th>
                    <th className="num">Of previous step</th>
                    <th className="num">Drop-off</th>
                    <th className="num" title="Median time from the previous step, for persons who converted">Median time</th>
                  </tr>
                </thead>
                <tbody>
                  {results.flatMap((r, gi) =>
                    r.steps.map((s) => (
                      <tr key={`${gi}-${s.step}`}>
                        {groups.length > 1 && (
                          <td className="nowrap">{s.step === 1 && <><span className="swatch" style={{ background: seriesColor(gi) }} />{groups[gi].label}</>}</td>
                        )}
                        <td className="nowrap"><span className="muted tabular">{s.step}.</span> {s.event}</td>
                        <td className="num strong">{num(s.count)}</td>
                        <td className="num">{pct(s.conversion_from_first)}</td>
                        <td className="num">{s.step === 1 ? '—' : pct(s.conversion_from_previous)}</td>
                        <td className="num">
                          {s.step === 1 ? '—' : groups.length === 1 && !state.aggregation_group_type && r.steps[s.step - 2].count > s.count ? (
                            <button type="button" className={`link dropoff${dropped === s.step - 1 ? ' active' : ''}`} data-step={s.step - 1}
                              title={`${num(r.steps[s.step - 2].count - s.count)} persons dropped before ${s.event}; show them`}
                              onClick={() => setDropped(dropped === s.step - 1 ? undefined : s.step - 1)}>
                              {pct(1 - s.conversion_from_previous)}
                            </button>
                          ) : pct(1 - s.conversion_from_previous)}
                        </td>
                        <td className="num muted">{s.step === 1 || timeOf(s.step)?.median_seconds == null ? '—' : duration(timeOf(s.step)!.median_seconds!)}</td>
                      </tr>
                    )),
                  )}
                </tbody>
              </table>
            </div>
            {times && <p className="footnote">Click a drop-off to list the persons who left at that step. Times follow each person from their first {stepNames[0]} to the earliest next step inside the window, so they can cover slightly fewer persons than the counts.</p>}
          </Card>

          {dropped !== undefined && overall && groups.length === 1 && !state.aggregation_group_type && (
            <DroppedPersons key={`${request}|${dropped}`} body={body} step={dropped} from={overall[dropped - 1].event} to={overall[dropped].event}
              onClose={() => setDropped(undefined)} />
          )}
        </Status>
      </section>
    </div>
  )
}

function DroppedPersons({ body, step, from, to, onClose }: {
  body: ReturnType<typeof funnelBody>; step: number; from: string; to: string; onClose: () => void
}) {
  const canEdit = useCanEdit()
  const request = { steps: body.steps, window_seconds: body.window_seconds, filters: body.filters, date_from: body.date_from, date_to: body.date_to, step, kind: 'dropped' }
  const q = useQuery((signal) => api.funnelPersons({ ...request, limit: 100 }, signal), [JSON.stringify(request)])
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ text: string; id?: number; error?: boolean }>()
  const actionBlocked = body.steps.some((s) => 'action' in s)
  const filterBlocked = body.filters.some((f: Filter) => f.scope !== 'event')
  const blocked = actionBlocked || filterBlocked

  const saveDynamic = async () => {
    const rangeEnd = body.date_to ? new Date(body.date_to).getTime() + (body.date_to.length === 10 ? 86400000 : 0) : Date.now()
    const rangeDays = Math.ceil((rangeEnd - (body.date_from ? new Date(body.date_from).getTime() : rangeEnd - 30 * 86400000)) / 86400000)
    setBusy(true)
    setMessage(undefined)
    try {
      const steps = body.steps.map(stepName)
      const cohort = await api.createCohort({
        name: `Dropped after ${from} (dynamic)`,
        description: `Reached ${from} but not ${to} in the funnel ${steps.join(' > ')}; recalculated with the cohorts`,
        kind: 'dynamic',
        definition: funnelCohortDefinition(body, step, rangeDays),
      })
      setMessage({ text: `Saved "${cohort.name}"; it follows the funnel over the last ${Math.min(90, Math.max(1, rangeDays || 30))} days`, id: cohort.id })
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    } finally {
      setBusy(false)
    }
  }

  const saveCohort = async () => {
    setBusy(true)
    setMessage(undefined)
    try {
      const all = await api.funnelPersons({ ...request, limit: 10000 })
      const cohort = await api.createCohort({
        name: `Dropped after ${from} (${new Date().toISOString().slice(0, 10)})`,
        description: `Reached ${from} but not ${to} in the funnel ${body.steps.map(stepName).join(' > ')}`,
        kind: 'static',
        members: all.persons.map((p) => p.id),
      })
      setMessage({ text: `Saved ${num(all.persons.length)} persons as "${cohort.name}"`, id: cohort.id })
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card testId="funnel-dropped" title={`Dropped after ${from}`}
      meta={q.data ? `${num(q.data.total)} persons reached step ${step} but not ${to}` : undefined}
      actions={<>
        {canEdit && <button type="button" className="small" onClick={saveCohort} disabled={busy || !q.data?.total} data-testid="save-dropped-cohort">
          {busy ? 'Saving…' : 'Save as cohort'}
        </button>}
        {canEdit && <button type="button" className="small" onClick={saveDynamic} disabled={busy || blocked} data-action="save-dynamic-cohort"
          title={actionBlocked ? 'A dynamic cohort cannot follow a funnel with actions yet; save a static cohort instead'
            : filterBlocked ? 'A dynamic funnel cohort cannot keep filters; save a fixed list instead'
              : 'Keeps following this funnel as new events arrive'}>
          Save as dynamic cohort
        </button>}
        {canEdit && (body.breakdown || body.sampling < 1) && <span className="muted small">The cohort ignores the breakdown and sampling</span>}
        <IconButton icon="close" label="Close" onClick={onClose} />
      </>}>
      <FormMessage error={message?.error ? message.text : undefined} />
      {message && !message.error && <div className="form-message good" role="status">{message.text} · <a href={`#/cohorts/${message.id}`}>open</a></div>}
      <Status state={q} empty={q.data?.total === 0} emptyTitle="Nobody dropped here">
        <div className="table-wrap">
          <table>
            <thead><tr><th>Person</th><th>Distinct ids</th></tr></thead>
            <tbody>
              {q.data?.persons.map((p) => (
                <tr key={p.id}>
                  <td><a href={`#/persons/${encodeURIComponent(p.id)}`}>{String(p.properties.email ?? p.properties.name ?? shortId(p.id))}</a>
                    {!p.is_identified && <span className="cell-sub">anonymous</span>}</td>
                  <td className="muted">{p.distinct_ids.length}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {q.data && q.data.total > q.data.persons.length && <p className="footnote">Showing the first {q.data.persons.length}; a fixed list takes up to 10,000, a dynamic cohort keeps following the funnel.</p>}
      </Status>
    </Card>
  )
}
