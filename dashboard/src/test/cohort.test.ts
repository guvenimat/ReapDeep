import { describe, expect, it } from 'vitest'
import type { CohortDefinition, Filter } from '../api/types'
import { cleanDefinition } from '../features/cohorts/cohortRules'

const funnelDefinition = (step_filters?: Filter[][]): CohortDefinition => ({
  groups: [{
    conditions: [{
      type: 'funnel', steps: ['view', 'buy'], outcome: 'converted', step: 2, window_seconds: 3600, within_days: 30, step_filters,
    }],
  }],
})

describe('cohort step filters', () => {
  it('keeps step filters and matches the step count', () => {
    const cleaned = cleanDefinition(funnelDefinition([[], [{ scope: 'event', property: 'source', op: 'eq', value: 'banner' }]]))
    const condition = cleaned.groups[0].conditions[0]

    expect(condition.type).toBe('funnel')
    if (condition.type !== 'funnel') return
    expect(condition.step_filters).toEqual([[], [{ scope: 'event', property: 'source', op: 'eq', value: 'banner' }]])
  })

  it('drops empty filters and omits step_filters when every step is empty', () => {
    const cleaned = cleanDefinition(funnelDefinition([
      [{ scope: 'event', property: ' ', op: 'eq', value: 'x' }],
      [{ scope: 'event', property: 'source', op: 'eq', value: ' ' }],
    ]))
    const condition = cleaned.groups[0].conditions[0]

    expect(condition.type).toBe('funnel')
    if (condition.type !== 'funnel') return
    expect(condition.step_filters).toBeUndefined()
  })

  it('pads step_filters to the number of steps', () => {
    const definition = funnelDefinition([[{ scope: 'event', property: 'source', op: 'eq', value: 'banner' }]])
    const cleaned = cleanDefinition(definition)
    const condition = cleaned.groups[0].conditions[0]

    expect(condition.type).toBe('funnel')
    if (condition.type !== 'funnel') return
    expect(condition.step_filters).toHaveLength(2)
    expect(condition.step_filters?.[1]).toEqual([])
  })
})
