import type { CohortCondition, CohortDefinition, CountOp, Filter, Op } from '../../api/types'
import { eventOrAction } from '../../components/editors'
import { RFM_SEGMENT_NAMES, RFM_WINDOWS } from '../rfm/segments'

export const MAX_GROUPS = 5
export const MAX_CONDITIONS = 10
export const MAX_WITHIN_DAYS = 90

export const COUNT_OPS: { id: CountOp; label: string }[] = [
  { id: 'gte', label: 'at least' },
  { id: 'lte', label: 'at most' },
  { id: 'eq', label: 'exactly' },
]

const OP_TEXT: Partial<Record<Op, string>> = { eq: 'is', neq: 'is not', contains: 'contains', is_set: 'is set' }

export const newCondition = (type: CohortCondition['type']): CohortCondition =>
  type === 'performed_event'
    ? { type, event: '', count_op: 'gte', count: 1, within_days: 30 }
    : type === 'not_performed_event'
      ? { type, event: '', within_days: 30 }
      : type === 'rfm_segment'
        ? { type, segments: [], within_days: 365 }
        : type === 'funnel'
          ? { type, steps: ['', ''], outcome: 'dropped', step: 1, window_seconds: 86400, within_days: 30 }
          : { type, property: '', op: 'eq', value: '' }

export const emptyDefinition = (): CohortDefinition => ({ groups: [{ conditions: [newCondition('performed_event')] }] })

const conditionComplete = (c: CohortCondition) => {
  if (c.type === 'person_property') return c.property.trim() !== '' && (c.op === 'is_set' || (c.value ?? '').trim() !== '')
  if (c.type === 'rfm_segment') return c.segments.length > 0 && RFM_WINDOWS.includes(c.within_days)
  if (c.type === 'funnel')
    return c.steps.length >= 2 && c.steps.every((s) => s.trim() !== '') && c.within_days >= 1 && c.within_days <= MAX_WITHIN_DAYS &&
      (c.outcome === 'dropped' ? c.step >= 1 && c.step < c.steps.length : c.step >= 2 && c.step <= c.steps.length)
  const days = c.within_days >= 1 && c.within_days <= MAX_WITHIN_DAYS
  return (c.event.trim() !== '' || !!c.action?.trim()) && days && (c.type === 'not_performed_event' || c.count >= 1)
}

const hasPositive = (conditions: CohortCondition[]) => conditions.some((c) => c.type !== 'not_performed_event')

const completeFilter = (f: Filter) => f.property.trim() !== '' && (f.op === 'is_set' || (f.value ?? '').trim() !== '')
const cleanFilters = (filters?: Filter[]) => {
  const kept = (filters ?? []).filter(completeFilter)
  return kept.length ? kept : undefined
}

export function definitionProblem(def: CohortDefinition): string | undefined {
  if (def.groups.length === 0) return 'Add at least one group'
  if (def.groups.reduce((n, g) => n + g.conditions.length, 0) > MAX_CONDITIONS) return `At most ${MAX_CONDITIONS} conditions`
  if (def.groups.some((g) => g.conditions.length === 0)) return 'Every group needs a condition'
  if (def.groups.some((g) => !hasPositive(g.conditions))) return 'Each group needs a "did", person property, RFM or funnel condition, not only "did not"'
  if (def.groups.some((g) => g.conditions.some((c) => !conditionComplete(c)))) return 'Fill in every condition'
  return undefined
}

export function cleanDefinition(def: CohortDefinition): CohortDefinition {
  return {
    groups: def.groups.map((g) => ({
      conditions: g.conditions.map((c) => {
        if (c.type === 'person_property') return { ...c, property: c.property.trim(), value: c.op === 'is_set' ? undefined : c.value?.trim() }
        if (c.type === 'rfm_segment') return { ...c, event: c.event?.trim() || undefined }
        if (c.type === 'funnel') {
          const steps = c.steps.map((s) => s.trim())
          const stepFilters = steps.map((_, i) => cleanFilters(c.step_filters?.[i]) ?? [])
          return { ...c, steps, step_filters: stepFilters.some((f) => f.length > 0) ? stepFilters : undefined }
        }
        if (c.type === 'not_performed_event') {
          const parsed = eventOrAction(c.event.trim())
          return 'action' in parsed ? { ...c, event: '', action: parsed.action } : { ...c, event: parsed.event, action: undefined }
        }
        const parsed = eventOrAction(c.event.trim())
        const named = 'action' in parsed ? { ...c, event: '', action: parsed.action } : { ...c, event: parsed.event, action: undefined }
        return { ...named, filters: cleanFilters(c.filters) }
      }),
    })),
  }
}

const times = (n: number) => `${n} time${n === 1 ? '' : 's'}`
const days = (n: number) => `${n} day${n === 1 ? '' : 's'}`

export function describeCondition(c: CohortCondition): string {
  if (c.type === 'person_property') return `${c.property} ${OP_TEXT[c.op] ?? c.op}${c.op === 'is_set' ? '' : ` "${c.value ?? ''}"`}`
  if (c.type === 'rfm_segment')
    return `RFM segment is ${c.segments.map((k) => RFM_SEGMENT_NAMES[k]).join(' or ')} (last ${days(c.within_days)}${c.event && c.event !== 'purchase' ? `, ${c.event}` : ''})`
  if (c.type === 'funnel') {
    const at = c.steps[c.step - 1]
    const what = c.outcome === 'dropped' ? `dropped after ${at}` : `reached ${at}`
    return `${what} in the funnel ${c.steps.join(' > ')} (last ${days(c.within_days)})`
  }
  const activity = c.action ? `action ${c.action}` : c.event
  if (c.type === 'not_performed_event') return `did not do ${activity} in the last ${days(c.within_days)}`
  const label = COUNT_OPS.find((o) => o.id === c.count_op)?.label ?? 'at least'
  const where = (c.filters ?? []).map((f) => ` where ${f.property} ${OP_TEXT[f.op] ?? f.op}${f.op === 'is_set' ? '' : ` "${f.value ?? ''}"`}`).join('')
  return `did ${activity} ${label} ${times(c.count)} in the last ${days(c.within_days)}${where}`
}

export function parseIds(text: string): string[] {
  return [...new Set(text.split(/[\n\r,;\t]+/).map((s) => s.trim().replace(/^"|"$/g, '')).filter(Boolean))]
}
