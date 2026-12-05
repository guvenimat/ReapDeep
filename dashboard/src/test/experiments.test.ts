import { describe, expect, it } from 'vitest'
import { describeMetric } from '../features/experiments/Experiments'

describe('experiment metric descriptions', () => {
  it('shows the filters of a conversion metric', () => {
    expect(describeMetric({
      kind: 'conversion', event: 'purchase',
      filters: [{ scope: 'event', property: 'plan', op: 'eq', value: 'pro' }],
    })).toBe('Did purchase where plan eq pro')
  })

  it('shows the filters of a funnel metric', () => {
    expect(describeMetric({
      kind: 'funnel', steps: ['view', 'buy'], window_seconds: 3600,
      filters: [{ scope: 'event', property: 'source', op: 'is_set' }],
    })).toBe('Funnel view → buy within 1 h where source is_set')
  })

  it('keeps the metric text when there are no filters', () => {
    expect(describeMetric({ kind: 'revenue', event: 'purchase', property: 'amount' })).toBe('Sum of amount on purchase per person')
  })
})
