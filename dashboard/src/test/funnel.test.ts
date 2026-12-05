import { describe, expect, it } from 'vitest'
import type { Filter } from '../api/types'
import { FUNNEL_DEFAULT, funnelBody, funnelCohortDefinition } from '../features/funnels/Funnels'

const range = { preset: '7d' as const }
const eventFilter = (property: string, value: string): Filter => ({ scope: 'event', property, op: 'eq', value })

describe('funnel cohort mapping', () => {
  it('maps step filters and appends event filters to every step', () => {
    const body = funnelBody({
      ...FUNNEL_DEFAULT,
      steps: ['view', 'buy'],
      filters: [eventFilter('source', 'banner')],
      step_filters: [[], [eventFilter('plan', 'pro')]],
    }, range)
    const definition = funnelCohortDefinition(body, 1, 30)
    const condition = definition.groups[0].conditions[0]

    expect(condition.type).toBe('funnel')
    if (condition.type !== 'funnel') return
    expect(condition.steps).toEqual(['view', 'buy'])
    expect(condition.step_filters).toEqual([
      [eventFilter('source', 'banner')],
      [eventFilter('plan', 'pro'), eventFilter('source', 'banner')],
    ])
  })

  it('refuses person and cohort filters from the funnel', () => {
    const body = funnelBody({ ...FUNNEL_DEFAULT, steps: ['view', 'buy'], filters: [{ scope: 'person', property: 'plan', op: 'eq', value: 'pro' }] }, range)

    expect(() => funnelCohortDefinition(body, 1, 30)).toThrow('A dynamic funnel cohort cannot keep filters; save a fixed list instead')
  })

  it('omits step_filters when every step and the funnel are empty', () => {
    const body = funnelBody({ ...FUNNEL_DEFAULT, steps: ['view', 'buy'] }, range)
    const definition = funnelCohortDefinition(body, 1, 30)
    const condition = definition.groups[0].conditions[0]

    expect(condition.type).toBe('funnel')
    if (condition.type !== 'funnel') return
    expect(condition.step_filters).toBeUndefined()
  })
})
