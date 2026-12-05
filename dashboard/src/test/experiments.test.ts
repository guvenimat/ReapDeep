import { describe, expect, it } from 'vitest'
import { analysisLabel, chartableSeries, correctionLabel, describeMetric, pValueHeader, testLabel } from '../features/experiments/Experiments'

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

describe('experiment analysis labels', () => {
  it('names the test, mode and correction', () => {
    expect(testLabel('two_proportion_z')).toBe('Two-proportion z-test')
    expect(testLabel('welch_t_sequential')).toBe("Welch's t-test")
    expect(analysisLabel({ mode: 'fixed', correction: 'none', minimum_effect: 0.1 })).toBe('fixed horizon · no correction')
    expect(analysisLabel({ mode: 'sequential', correction: 'holm', minimum_effect: 0.1 })).toBe('sequential (always valid) · Holm correction')
    expect(correctionLabel('bh')).toBe('Benjamini–Hochberg correction')
    expect(pValueHeader('holm')).toBe('p (Holm)')
    expect(pValueHeader('bh')).toBe('p (BH)')
    expect(pValueHeader('none')).toBe('p')
  })
})

describe('experiment chart series', () => {
  it('trims leading all-null buckets and carries the last drawn value', () => {
    const buckets = ['2026-11-01', '2026-11-02', '2026-11-03', '2026-11-04']
    const chart = chartableSeries(buckets, [
      { variant: 'control', buckets, persons: [0, 0, 10, 20], values: [null, null, 20, 25] },
      { variant: 'test', buckets, persons: [0, 5, 5, 10], values: [null, 10, null, 15] },
    ])

    expect(chart.buckets).toEqual(['2026-11-02', '2026-11-03', '2026-11-04'])
    expect(chart.series.map((s) => s.values)).toEqual([[0, 20, 25], [10, 10, 15]])
  })

  it('draws nothing when every bucket is null', () => {
    const buckets = ['2026-11-01', '2026-11-02']
    const chart = chartableSeries(buckets, [
      { variant: 'control', buckets, persons: [0, 0], values: [null, null] },
    ])

    expect(chart.buckets).toEqual([])
    expect(chart.series).toEqual([])
  })
})
