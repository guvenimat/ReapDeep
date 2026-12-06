import { useState, type ChangeEvent, type FormEvent } from 'react'
import { api, errorMessage } from '../../api/client'
import type { Cohort, CohortCondition, CohortDefinition, CohortKind, CountOp, Filter, FunnelOutcome, RfmSegmentKey } from '../../api/types'
import { AddButton, needsValue, OpSelect, propList, SuggestInput } from '../../components/editors'
import { Icon } from '../../components/icons'
import { Card, FormMessage, IconButton, Segmented } from '../../components/ui'
import { num } from '../../lib/format'
import { useDebounced, useQuery } from '../../lib/hooks'
import {
  cleanDefinition, COUNT_OPS, definitionProblem, emptyDefinition, MAX_CONDITIONS, MAX_GROUPS, MAX_WITHIN_DAYS, newCondition, parseIds,
} from './cohortRules'
import { RFM_SEGMENT_KEYS, RFM_SEGMENT_NAMES, RFM_WINDOWS } from '../rfm/segments'
import { useAiFeature } from '../ai/AiAccess'

const CONDITION_TYPES: { id: CohortCondition['type']; label: string }[] = [
  { id: 'performed_event', label: 'Did event' },
  { id: 'not_performed_event', label: 'Did not do event' },
  { id: 'person_property', label: 'Person property' },
  { id: 'rfm_segment', label: 'RFM segment' },
  { id: 'funnel', label: 'Funnel' },
]

const FUNNEL_WINDOWS = [{ s: 3600, label: '1 hour' }, { s: 86400, label: '1 day' }, { s: 7 * 86400, label: '7 days' }, { s: 30 * 86400, label: '30 days' }]

export function CohortEditor({ cohort, onSaved, onCancel }: { cohort?: Cohort; onSaved: (c: Cohort) => void; onCancel: () => void }) {
  const [name, setName] = useState(cohort?.name ?? '')
  const [description, setDescription] = useState(cohort?.description ?? '')
  const [kind, setKind] = useState<CohortKind>(cohort?.kind ?? 'dynamic')
  const [definition, setDefinition] = useState<CohortDefinition>(cohort?.definition ?? emptyDefinition())
  const [membersText, setMembersText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [aiSentence, setAiSentence] = useState('')
  const [aiBusy, setAiBusy] = useState(false)
  const [aiError, setAiError] = useState<string>()
  const [aiExplanation, setAiExplanation] = useState<string>()
  const ai = useAiFeature('query')

  const ids = parseIds(membersText)
  const problem = kind === 'dynamic' ? definitionProblem(definition) : undefined
  const canSave = name.trim() !== '' && !busy && (kind === 'dynamic' ? !problem : cohort ? true : ids.length > 0)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!canSave) return
    setBusy(true)
    setError(undefined)
    try {
      const def = kind === 'dynamic' ? cleanDefinition(definition) : undefined
      let saved = cohort
        ? await api.updateCohort(cohort.id, { name: name.trim(), description: description.trim(), definition: def })
        : await api.createCohort({ name: name.trim(), description: description.trim(), kind, definition: def, members: kind === 'static' ? ids : undefined })
      if (cohort && kind === 'static' && ids.length > 0) saved = await api.replaceCohortMembers(cohort.id, ids)
      onSaved(saved)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  const generate = async () => {
    const sentence = aiSentence.trim()
    if (!sentence) return
    setAiBusy(true)
    setAiError(undefined)
    try {
      const answer = await api.aiCohort(sentence)
      setName(answer.name)
      setDefinition(answer.definition)
      setAiExplanation(answer.explanation)
    } catch (err) {
      setAiError(errorMessage(err))
    } finally {
      setAiBusy(false)
    }
  }

  const readFile = async (e: ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0]
    if (file) setMembersText(await file.text())
  }

  return (
    <form className="cohort-editor" onSubmit={submit} data-testid="cohort-editor">
      <Card title={cohort ? `Edit ${cohort.name}` : 'New cohort'} actions={
        <>
          <button type="button" onClick={onCancel}>Cancel</button>
          <button type="submit" className="primary" disabled={!canSave} data-testid="save-cohort">{busy ? 'Saving…' : cohort ? 'Save changes' : 'Create cohort'}</button>
        </>
      }>
        <div className="field-pair">
          <label className="field"><span>Name</span>
            <input value={name} onChange={(e) => setName(e.target.value)} maxLength={200} required placeholder="e.g. Window shoppers" aria-label="Cohort name" />
          </label>
          <label className="field"><span>Description</span>
            <input value={description} onChange={(e) => setDescription(e.target.value)} maxLength={1000} placeholder="Optional" />
          </label>
        </div>
        {!cohort && (
          <div className="kind-choice">
            <Segmented<CohortKind> label="Cohort type" value={kind} onChange={setKind}
              options={[{ id: 'dynamic', label: 'Dynamic · rules' }, { id: 'static', label: 'Static · list of ids' }]} />
            <span className="editor-hint">
              {kind === 'dynamic' ? 'Recalculated automatically; membership follows the rules.' : 'A fixed list of persons or distinct_ids, for example from a CSV export.'}
            </span>
          </div>
        )}
        {!cohort && kind === 'dynamic' && ai && (
          <div className="editor-block" data-ai-cohort="">
            <label className="field" htmlFor="cohort-ai-sentence"><span>Describe with AI</span>
              <textarea id="cohort-ai-sentence" rows={2} maxLength={500} value={aiSentence}
                onChange={(e) => setAiSentence(e.target.value)} placeholder="e.g. users who purchased at least twice in the last 30 days but never opened the app on mobile"
                data-ai-cohort-input="" />
            </label>
            <div className="row">
              <button type="button" onClick={generate} disabled={aiBusy || !aiSentence.trim()} data-ai-cohort-generate="">{aiBusy ? 'Generating…' : 'Generate'}</button>
              {aiExplanation && <span className="editor-hint" data-ai-cohort-explanation="">{aiExplanation}</span>}
            </div>
            {aiError && <p className="form-message error" role="alert" data-ai-cohort-error="">{aiError}</p>}
          </div>
        )}
        <FormMessage error={error} />
      </Card>

      {kind === 'dynamic'
        ? <RulesEditor definition={definition} onChange={setDefinition} problem={problem} />
        : (
          <Card title="Members" meta={cohort ? `${num(cohort.static_members ?? 0)} ids now; paste a new list to replace them` : 'One id per line, or comma separated'}>
            <textarea className="ids-input" value={membersText} onChange={(e) => setMembersText(e.target.value)} rows={8}
              placeholder={'user-00001\nuser-00002\n01a18760-1db6-7084-affc-aab516032624'} aria-label="Member ids" />
            <div className="row">
              <label className="file-button">
                <Icon name="copy" />Load CSV
                <input type="file" accept=".csv,.txt,text/csv,text/plain" onChange={readFile} />
              </label>
              <span className="editor-hint">{num(ids.length)} unique ids · person ids include all of the person's distinct_ids</span>
            </div>
          </Card>
        )}
    </form>
  )
}

function RulesEditor({ definition, onChange, problem }: { definition: CohortDefinition; onChange: (d: CohortDefinition) => void; problem?: string }) {
  const total = definition.groups.reduce((n, g) => n + g.conditions.length, 0)
  const setGroup = (gi: number, conditions: CohortCondition[]) =>
    onChange({ groups: definition.groups.map((g, k) => (k === gi ? { conditions } : g)).filter((g) => g.conditions.length > 0) })

  return (
    <Card title="Who is in this cohort" meta={<PreviewCount definition={definition} problem={problem} />}>
      <div className="rule-groups">
        {definition.groups.map((g, gi) => (
          <div key={gi} className="rule-group-wrap">
            {gi > 0 && <div className="or-divider"><span>or</span></div>}
            <div className="rule-group" data-testid="rule-group">
              <div className="rule-group-head">
                <span className="eyebrow">{definition.groups.length > 1 ? `Group ${gi + 1} · ` : ''}Match all of</span>
                {definition.groups.length > 1 && <IconButton icon="close" label="Remove group" onClick={() => setGroup(gi, [])} />}
              </div>
              {g.conditions.map((c, ci) => (
                <ConditionRow key={ci} condition={c}
                  onChange={(next) => setGroup(gi, g.conditions.map((x, k) => (k === ci ? next : x)))}
                  onRemove={g.conditions.length > 1 || definition.groups.length > 1 ? () => setGroup(gi, g.conditions.filter((_, k) => k !== ci)) : undefined} />
              ))}
              {total < MAX_CONDITIONS && (
                <AddButton onClick={() => setGroup(gi, [...g.conditions, newCondition('performed_event')])}>And</AddButton>
              )}
            </div>
          </div>
        ))}
      </div>
      {definition.groups.length < MAX_GROUPS && total < MAX_CONDITIONS && (
        <AddButton onClick={() => onChange({ groups: [...definition.groups, { conditions: [newCondition('performed_event')] }] })}>Or another group</AddButton>
      )}
    </Card>
  )
}

function PreviewCount({ definition, problem }: { definition: CohortDefinition; problem?: string }) {
  const body = useDebounced(problem ? '' : JSON.stringify(cleanDefinition(definition)), 500)
  const preview = useQuery((signal) => (body ? api.previewCohort(JSON.parse(body), signal) : Promise.resolve(null)), [body])
  if (problem) return <span className="preview-count muted">{problem}</span>
  if (preview.error) return <span className="preview-count error">{preview.error}</span>
  if (!preview.data || preview.loading) return <span className="preview-count muted">Counting…</span>
  return <span className="preview-count" data-testid="cohort-preview"><strong>{num(preview.data.persons)}</strong> persons match right now</span>
}

const withEvent = (t: CohortCondition['type']) => t === 'performed_event' || t === 'not_performed_event'

function ConditionRow({ condition: c, onChange, onRemove }: {
  condition: CohortCondition; onChange: (c: CohortCondition) => void; onRemove?: () => void
}) {
  const changeType = (type: CohortCondition['type']) => {
    const next = newCondition(type)
    if (withEvent(next.type) && (c.type === 'performed_event' || c.type === 'not_performed_event'))
      onChange({ ...next, event: c.event, action: c.action, within_days: c.within_days } as CohortCondition)
    else onChange(next)
  }
  return (
    <div className="condition">
      <div className="row">
        <select value={c.type} onChange={(e) => changeType(e.target.value as CohortCondition['type'])} aria-label="Condition type" className="condition-type">
          {CONDITION_TYPES.map((t) => <option key={t.id} value={t.id}>{t.label}</option>)}
        </select>
        {c.type === 'person_property'
          ? <SuggestInput list={propList('person')} placeholder="property" value={c.property} onChange={(v) => onChange({ ...c, property: v })} aria-label="Person property" />
          : c.type === 'rfm_segment'
            ? <span className="editor-hint">customers scored on their purchases</span>
            : c.type === 'funnel'
              ? <span className="editor-hint">persons by how far they got</span>
            : <SuggestInput list="events-actions" placeholder="event or action" value={c.event || (c.action ? `action:${c.action}` : '')}
                onChange={(v) => onChange({ ...c, event: v, action: undefined })} aria-label="Event or action" />}
        {onRemove && <IconButton icon="close" label="Remove condition" onClick={onRemove} />}
      </div>
      {c.type === 'person_property' && (
        <div className="row">
          <OpSelect value={c.op} onChange={(op) => onChange({ ...c, op })} />
          {needsValue(c.op) && <input placeholder="value" value={c.value ?? ''} onChange={(e) => onChange({ ...c, value: e.target.value })} aria-label="Property value" />}
        </div>
      )}
      {c.type === 'performed_event' && (
        <div className="row sentence">
          <select value={c.count_op} onChange={(e) => onChange({ ...c, count_op: e.target.value as CountOp })} aria-label="Count operator" className="op">
            {COUNT_OPS.map((o) => <option key={o.id} value={o.id}>{o.label}</option>)}
          </select>
          <input type="number" min={1} max={10000} className="narrow" value={c.count} aria-label="Count"
            onChange={(e) => onChange({ ...c, count: Math.max(1, Math.min(10000, Number(e.target.value) || 1)) })} />
          <span>times in the last</span>
          <DaysInput value={c.within_days} onChange={(within_days) => onChange({ ...c, within_days })} />
        </div>
      )}
      {c.type === 'not_performed_event' && (
        <div className="row sentence">
          <span>in the last</span>
          <DaysInput value={c.within_days} onChange={(within_days) => onChange({ ...c, within_days })} />
        </div>
      )}
      {c.type === 'rfm_segment' && <RfmConditionEditor condition={c} onChange={onChange} />}
      {c.type === 'funnel' && <FunnelConditionEditor condition={c} onChange={onChange} />}
      {c.type === 'performed_event' && (
        <EventFilters filters={c.filters ?? []} onChange={(filters) => onChange({ ...c, filters })} />
      )}
    </div>
  )
}

function RfmConditionEditor({ condition: c, onChange }: {
  condition: Extract<CohortCondition, { type: 'rfm_segment' }>; onChange: (c: CohortCondition) => void
}) {
  const toggle = (key: RfmSegmentKey) =>
    onChange({ ...c, segments: c.segments.includes(key) ? c.segments.filter((k) => k !== key) : [...c.segments, key] })
  return (
    <>
      <div className="segment-choices" role="group" aria-label="RFM segments">
        {RFM_SEGMENT_KEYS.map((k) => (
          <label key={k} className={`chip-check${c.segments.includes(k) ? ' on' : ''}`}>
            <input type="checkbox" checked={c.segments.includes(k)} onChange={() => toggle(k)} />
            {RFM_SEGMENT_NAMES[k]}
          </label>
        ))}
      </div>
      <div className="row sentence">
        <span>scored on</span>
        <SuggestInput list="events" placeholder="purchase" value={c.event ?? ''} className="narrow-event" aria-label="Purchase event"
          onChange={(v) => onChange({ ...c, event: v })} />
        <span>in the last</span>
        <select value={c.within_days} onChange={(e) => onChange({ ...c, within_days: Number(e.target.value) })} aria-label="RFM window" className="op">
          {RFM_WINDOWS.map((d) => <option key={d} value={d}>{d} days</option>)}
        </select>
      </div>
    </>
  )
}

function FunnelConditionEditor({ condition: c, onChange }: {
  condition: Extract<CohortCondition, { type: 'funnel' }>; onChange: (c: CohortCondition) => void
}) {
  const setSteps = (steps: string[], removed?: number) => {
    const max = c.outcome === 'dropped' ? steps.length - 1 : steps.length
    const stepFilters = c.step_filters
      ? steps.map((_, i) => c.step_filters![removed === undefined || i < removed ? i : i + 1] ?? [])
      : undefined
    onChange({ ...c, steps, step_filters: stepFilters, step: Math.min(Math.max(c.step, c.outcome === 'dropped' ? 1 : 2), Math.max(1, max)) })
  }
  const setStepFilters = (index: number, filters: Filter[]) => {
    const all = c.steps.map((_, i) => (c.step_filters ?? [])[i] ?? [])
    all[index] = filters
    onChange({ ...c, step_filters: all })
  }
  const choices = c.outcome === 'dropped' ? c.steps.slice(0, -1) : c.steps.slice(1)
  const offset = c.outcome === 'dropped' ? 1 : 2
  return (
    <>
      <div className="condition-filters">
        {c.steps.map((s, i) => (
          <div key={i}>
            <div className="row">
              <span className="where">{i + 1}.</span>
              <SuggestInput list="events" placeholder="event" value={s} aria-label={`Funnel step ${i + 1}`}
                onChange={(v) => setSteps(c.steps.map((x, k) => (k === i ? v : x)))} />
              {c.steps.length > 2 && <IconButton icon="close" label="Remove step" onClick={() => setSteps(c.steps.filter((_, k) => k !== i), i)} />}
            </div>
            <EventFilters filters={(c.step_filters ?? [])[i] ?? []} onChange={(filters) => setStepFilters(i, filters)} />
          </div>
        ))}
        {c.steps.length < 8 && <button type="button" className="link small" onClick={() => setSteps([...c.steps, ''])}>+ step</button>}
      </div>
      <div className="row sentence">
        <select value={c.outcome} aria-label="Funnel outcome" className="op fit"
          onChange={(e) => {
            const outcome = e.target.value as FunnelOutcome
            onChange({ ...c, outcome, step: outcome === 'dropped' ? Math.min(c.step, c.steps.length - 1) : Math.max(2, c.step) })
          }}>
          <option value="dropped">dropped after</option>
          <option value="converted">reached</option>
        </select>
        <select value={c.step} aria-label="Funnel step" className="op fit" onChange={(e) => onChange({ ...c, step: Number(e.target.value) })}>
          {choices.map((s, i) => <option key={i} value={i + offset}>{i + offset}. {s || 'step'}</option>)}
        </select>
        <span>within</span>
        <select value={c.window_seconds} aria-label="Conversion window" className="op" onChange={(e) => onChange({ ...c, window_seconds: Number(e.target.value) })}>
          {FUNNEL_WINDOWS.some((w) => w.s === c.window_seconds) ? null : <option value={c.window_seconds}>{num(c.window_seconds)} s</option>}
          {FUNNEL_WINDOWS.map((w) => <option key={w.s} value={w.s}>{w.label}</option>)}
        </select>
        <span>in the last</span>
        <DaysInput value={c.within_days} onChange={(within_days) => onChange({ ...c, within_days })} />
      </div>
    </>
  )
}

function DaysInput({ value, onChange }: { value: number; onChange: (n: number) => void }) {
  return (
    <>
      <input type="number" min={1} max={MAX_WITHIN_DAYS} className="narrow" value={value} aria-label="Days"
        onChange={(e) => onChange(Math.max(1, Math.min(MAX_WITHIN_DAYS, Number(e.target.value) || 1)))} />
      <span>days</span>
    </>
  )
}

function EventFilters({ filters, onChange }: { filters: Filter[]; onChange: (f: Filter[]) => void }) {
  const update = (i: number, patch: Partial<Filter>) => onChange(filters.map((f, k) => (k === i ? { ...f, ...patch } : f)))
  return (
    <div className="condition-filters">
      {filters.map((f, i) => (
        <div className="row" key={i}>
          <span className="where">where</span>
          <SuggestInput list={propList('event')} placeholder="event property" value={f.property} onChange={(v) => update(i, { property: v })} aria-label="Event property" />
          <OpSelect value={f.op} onChange={(op) => update(i, { op })} />
          {needsValue(f.op) && <input placeholder="value" value={f.value ?? ''} onChange={(e) => update(i, { value: e.target.value })} aria-label="Event property value" />}
          <IconButton icon="close" label="Remove event filter" onClick={() => onChange(filters.filter((_, k) => k !== i))} />
        </div>
      ))}
      {filters.length < 5 && (
        <button type="button" className="link small" onClick={() => onChange([...filters, { scope: 'event', property: '', op: 'eq', value: '' }])}>+ where…</button>
      )}
    </div>
  )
}
