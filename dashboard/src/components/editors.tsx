import { createContext, useContext, useEffect, useId, useMemo, useRef, useState, type InputHTMLAttributes, type KeyboardEvent, type ReactNode } from 'react'
import type { ActionDef, Breakdown, Cohort, Filter, Metadata, Op, Scope } from '../api/types'
import { Icon } from './icons'
import { IconButton, Segmented } from './ui'

export const MetaContext = createContext<Metadata | undefined>(undefined)
export const CohortsContext = createContext<Cohort[]>([])
export const ActionsContext = createContext<{ actions: ActionDef[]; reload: () => void }>({ actions: [], reload: () => {} })

export const ACTION_PREFIX = 'action:'

export function eventOrAction(value: string): { event: string } | { action: string } {
  return value.startsWith(ACTION_PREFIX) ? { action: value.slice(ACTION_PREFIX.length) } : { event: value }
}

export const MAX_BREAKDOWN_COHORTS = 5

export type SuggestList = 'events' | 'events-actions' | 'event-props' | 'person-props' | 'group-props'

export interface SuggestOption { value: string; type?: string }

const MAX_SUGGESTIONS = 200

export function suggestOptions(meta: Metadata | undefined, list: SuggestList, actions: ActionDef[] = [], groupType?: string): SuggestOption[] {
  if (list === 'events-actions') return [...actions.map((a) => ({ value: ACTION_PREFIX + a.name, type: 'action' })), ...(meta?.events ?? []).map((e) => ({ value: e.name }))]
  if (!meta) return []
  if (list === 'events') return meta.events.map((e) => ({ value: e.name }))
  if (list === 'person-props') return meta.person_properties.map((p) => ({ value: p.name, type: p.type ?? undefined }))
  if (list === 'group-props') return ((meta.group_types ?? []).find((g) => g.name === groupType)?.properties ?? []).map((name) => ({ value: name }))
  return [
    ...meta.event_columns.map((c) => ({ value: c })),
    ...meta.event_properties.filter((p) => !meta.event_columns.includes(p.name)).map((p) => ({ value: p.name, type: p.type ?? undefined })),
  ]
}

export function filterSuggestions(options: SuggestOption[], query: string | null): SuggestOption[] {
  const q = query?.trim().toLowerCase()
  return (q ? options.filter((o) => o.value.toLowerCase().includes(q)) : options).slice(0, MAX_SUGGESTIONS)
}

type SuggestInputProps = {
  list: SuggestList
  groupType?: string
  value: string
  onChange: (value: string) => void
  className?: string
} & Omit<InputHTMLAttributes<HTMLInputElement>, 'list' | 'value' | 'onChange' | 'className'>

export function SuggestInput({ list, groupType, value, onChange, className, ...inputProps }: SuggestInputProps) {
  const meta = useContext(MetaContext)
  const { actions } = useContext(ActionsContext)
  const options = useMemo(() => suggestOptions(meta, list, actions, groupType), [meta, list, actions, groupType])
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState<string | null>(null)
  const [active, setActive] = useState(-1)
  const input = useRef<HTMLInputElement>(null)
  const listRef = useRef<HTMLDivElement>(null)
  const id = useId()
  const shown = useMemo(() => filterSuggestions(options, query), [options, query])
  const expanded = open && shown.length > 0

  useEffect(() => {
    if (expanded && active >= 0) listRef.current?.children[active]?.scrollIntoView?.({ block: 'nearest' })
  }, [expanded, active])

  const showAll = () => {
    setQuery(null)
    setActive(-1)
    setOpen(true)
  }
  const close = () => {
    setOpen(false)
    setActive(-1)
  }
  const choose = (v: string) => {
    onChange(v)
    setQuery(null)
    close()
  }
  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault()
      if (!expanded) return showAll()
      const step = e.key === 'ArrowDown' ? 1 : -1
      setActive((a) => (a + step + shown.length) % shown.length)
    } else if (e.key === 'Enter' && expanded && active >= 0) {
      e.preventDefault()
      choose(shown[active].value)
    } else if (e.key === 'Escape' && open) {
      e.preventDefault()
      close()
    }
  }

  return (
    <div className={className ? `suggest ${className}` : 'suggest'}>
      <input {...inputProps} ref={input} value={value} role="combobox" autoComplete="off"
        aria-autocomplete="list" aria-expanded={expanded} aria-controls={`${id}-list`}
        aria-activedescendant={expanded && active >= 0 ? `${id}-${active}` : undefined}
        onChange={(e) => {
          onChange(e.target.value)
          setQuery(e.target.value)
          setActive(-1)
          setOpen(true)
        }}
        onFocus={showAll} onClick={() => !open && showAll()} onBlur={close} onKeyDown={onKeyDown} />
      <button type="button" className="suggest-toggle" tabIndex={-1} aria-label="Show options"
        onMouseDown={(e) => e.preventDefault()}
        onClick={() => {
          if (expanded) return close()
          input.current?.focus()
          showAll()
        }}>
        <Icon name="chevron-down" size={14} />
      </button>
      {expanded && (
        <div className="suggest-list" role="listbox" id={`${id}-list`} ref={listRef}>
          {shown.map((o, i) => (
            <div key={o.value} id={`${id}-${i}`} role="option" tabIndex={-1} aria-selected={o.value === value}
              className={i === active ? 'suggest-option active' : 'suggest-option'}
              onMouseDown={(e) => {
                e.preventDefault()
                choose(o.value)
              }}
              onMouseEnter={() => setActive(i)}>
              <span className="suggest-value">{o.value}</span>
              {o.type && <span className="suggest-type">{o.type}</span>}
            </div>
          ))}
        </div>
      )}
    </div>
  )
}

export function EditorSection({ title, hint, children }: { title: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <div className="editor-block">
      <div className="editor-title">{title}</div>
      {children}
      {hint && <p className="editor-hint">{hint}</p>}
    </div>
  )
}

export function AddButton({ children, onClick }: { children: ReactNode; onClick: () => void }) {
  return (
    <button type="button" className="add-button" onClick={onClick}>
      <Icon name="plus" size={14} />{children}
    </button>
  )
}

export const propList = (scope: Scope): SuggestList =>
  scope === 'person' ? 'person-props' : scope === 'group' ? 'group-props' : 'event-props'

export const OPS: { id: Op; label: string; needsValue: boolean }[] = [
  { id: 'eq', label: '=', needsValue: true },
  { id: 'neq', label: '≠', needsValue: true },
  { id: 'contains', label: 'contains', needsValue: true },
  { id: 'is_set', label: 'is set', needsValue: false },
]

export function OpSelect({ value, onChange }: { value: Op; onChange: (op: Op) => void }) {
  return (
    <select value={value} onChange={(e) => onChange(e.target.value as Op)} aria-label="Operator" className="op">
      {OPS.map((o) => <option key={o.id} value={o.id}>{o.label}</option>)}
    </select>
  )
}

export const needsValue = (op: Op) => OPS.find((o) => o.id === op)?.needsValue !== false

function CohortSelect({ value, onChange }: { value: string; onChange: (id: string) => void }) {
  const cohorts = useContext(CohortsContext)
  return (
    <select value={value} onChange={(e) => onChange(e.target.value)} aria-label="Cohort" className="grow-select">
      <option value="">Choose a cohort…</option>
      {cohorts.map((c) => (
        <option key={c.id} value={String(c.id)} disabled={c.member_count === null}>
          {c.name}{c.member_count === null ? ' (calculating)' : ''}
        </option>
      ))}
    </select>
  )
}

export function FilterEditor({ filters, onChange, eventOnly, allowGroup }: { filters: Filter[]; onChange: (f: Filter[]) => void; eventOnly?: boolean; allowGroup?: boolean }) {
  const meta = useContext(MetaContext)
  const update = (i: number, patch: Partial<Filter>) => onChange(filters.map((f, k) => (k === i ? { ...f, ...patch } : f)))
  const changeScope = (i: number, scope: Scope) =>
    update(i, scope === 'cohort'
      ? { scope, property: '', op: 'in', value: undefined, group_type: undefined }
      : scope === 'group'
        ? { scope, property: '', op: 'eq', value: undefined, as_of: undefined, group_type: meta?.group_types[0]?.name }
        : { scope, op: filters[i].scope === 'cohort' ? 'eq' : filters[i].op, as_of: undefined, group_type: undefined })
  return (
    <EditorSection title="Filters">
      {filters.map((f, i) => (
        <div className="editor-item" key={i}>
          <div className="row">
            {eventOnly ? <span className="editor-hint">Event</span> : <ScopeSelect value={f.scope} onChange={(scope) => changeScope(i, scope)} allowCohort allowGroup={allowGroup} />}
            {f.scope === 'cohort'
              ? <CohortSelect value={f.property} onChange={(property) => update(i, { property })} />
              : f.scope === 'group'
                ? <GroupTypeSelect value={f.group_type ?? ''} onChange={(group_type) => update(i, { group_type, property: '' })} />
                : null}
            {f.scope !== 'cohort' && <SuggestInput list={propList(f.scope)} groupType={f.group_type} placeholder="property" value={f.property} onChange={(v) => update(i, { property: v })} aria-label="Filter property" />}
            <IconButton icon="close" label="Remove filter" onClick={() => onChange(filters.filter((_, k) => k !== i))} />
          </div>
          {f.scope === 'cohort' ? (
            <>
              <Segmented<Op> size="sm" label="Cohort membership" value={f.op} onChange={(op) => update(i, { op })}
                options={[{ id: 'in', label: 'In cohort' }, { id: 'not_in', label: 'Not in cohort' }]} />
              <div className="row">
                <label className="inline" htmlFor={`cohort-as-of-${i}`}>as of
                  <input id={`cohort-as-of-${i}`} type="date" value={f.as_of ?? ''} aria-label="Cohort as of"
                    onChange={(e) => update(i, { as_of: e.target.value || undefined })} />
                </label>
                <span className="editor-hint">Optional: use the daily snapshot from that day instead of current membership.</span>
              </div>
            </>
          ) : (
            <div className="row">
              <OpSelect value={f.op} onChange={(op) => update(i, { op })} />
              {needsValue(f.op) && <input placeholder="value" value={f.value ?? ''} onChange={(e) => update(i, { value: e.target.value })} aria-label="Filter value" />}
            </div>
          )}
        </div>
      ))}
      <AddButton onClick={() => onChange([...filters, { scope: 'event', property: '', op: 'eq', value: '' }])}>Add filter</AddButton>
    </EditorSection>
  )
}

export function BreakdownEditor({ value, onChange, maxLimit = 8, allowCohort, allowGroup }: {
  value?: Breakdown; onChange: (b?: Breakdown) => void; maxLimit?: number; allowCohort?: boolean; allowGroup?: boolean
}) {
  const cohorts = useContext(CohortsContext)
  const meta = useContext(MetaContext)
  const changeScope = (scope: Scope) =>
    onChange(scope === 'cohort'
      ? { scope, property: '', cohort_ids: [] }
      : scope === 'group'
        ? { scope, property: '', limit: 5, group_type: meta?.group_types[0]?.name }
        : { scope, property: value?.scope === 'cohort' ? '$browser' : value?.property ?? '', limit: 5, group_type: undefined })
  const toggleCohort = (id: number) => {
    const ids = value?.cohort_ids ?? []
    onChange({ ...value!, cohort_ids: ids.includes(id) ? ids.filter((x) => x !== id) : [...ids, id] })
  }
  return (
    <EditorSection title="Breakdown">
      {value ? (
        <div className="editor-item">
          <div className="row">
            <ScopeSelect value={value.scope} onChange={changeScope} allowCohort={allowCohort} allowGroup={allowGroup} />
            {value.scope === 'group' && <GroupTypeSelect value={value.group_type ?? ''} onChange={(group_type) => onChange({ ...value, group_type, property: '' })} />}
            {value.scope !== 'cohort' && (
              <SuggestInput list={propList(value.scope)} groupType={value.group_type} placeholder="property" value={value.property} onChange={(v) => onChange({ ...value, property: v })} aria-label="Breakdown property" />
            )}
            <span className="spacer" />
            <IconButton icon="close" label="Remove breakdown" onClick={() => onChange(undefined)} />
          </div>
          {value.scope === 'cohort' ? (
            <div className="check-list" role="group" aria-label="Cohorts to compare">
              {cohorts.length === 0 && <span className="editor-hint">No cohorts yet. Create one in the Cohorts tab.</span>}
              {cohorts.map((c) => {
                const checked = value.cohort_ids?.includes(c.id) ?? false
                const full = (value.cohort_ids?.length ?? 0) >= MAX_BREAKDOWN_COHORTS
                return (
                  <label key={c.id} className="check">
                    <input type="checkbox" checked={checked} disabled={c.member_count === null || (!checked && full)} onChange={() => toggleCohort(c.id)} />
                    <span>{c.name}</span>
                  </label>
                )
              })}
              <span className="editor-hint">Up to {MAX_BREAKDOWN_COHORTS} cohorts; a person can be in more than one.</span>
            </div>
          ) : (
            <label className="inline">Top
              <input type="number" min={1} max={maxLimit} value={value.limit ?? 5} className="narrow"
                onChange={(e) => onChange({ ...value, limit: Math.min(maxLimit, Math.max(1, Number(e.target.value) || 1)) })} />
              values
            </label>
          )}
        </div>
      ) : (
        <AddButton onClick={() => onChange({ scope: 'event', property: '$browser', limit: 5 })}>Add breakdown</AddButton>
      )}
    </EditorSection>
  )
}

function GroupTypeSelect({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const meta = useContext(MetaContext)
  return (
    <select value={value} onChange={(e) => onChange(e.target.value)} aria-label="Group type" className="scope">
      {(meta?.group_types ?? []).map((g) => <option key={g.name} value={g.name}>{g.name}</option>)}
    </select>
  )
}

function ScopeSelect({ value, onChange, allowCohort, allowGroup }: { value: Scope; onChange: (s: Scope) => void; allowCohort?: boolean; allowGroup?: boolean }) {
  return (
    <select value={value} onChange={(e) => onChange(e.target.value as Scope)} aria-label="Scope" className="scope">
      <option value="event">Event</option>
      <option value="person">Person</option>
      {allowGroup && <option value="group">Group</option>}
      {allowCohort && <option value="cohort">Cohort</option>}
    </select>
  )
}

export const completeFilters = (filters: Filter[]) =>
  filters.filter((f) => f.scope === 'cohort'
    ? f.property !== '' && (f.op === 'in' || f.op === 'not_in')
    : f.scope === 'group'
      ? !!f.group_type && f.property.trim() && (f.op === 'is_set' || (f.value ?? '').trim() !== '')
      : f.property.trim() && (f.op === 'is_set' || (f.value ?? '').trim() !== ''))

export const completeBreakdown = (b?: Breakdown) => {
  if (!b) return undefined
  if (b.scope === 'cohort') return b.cohort_ids?.length ? { scope: b.scope, property: '', cohort_ids: b.cohort_ids } : undefined
  if (b.scope === 'group') return b.group_type && b.property.trim() ? b : undefined
  return b.property.trim() ? b : undefined
}
