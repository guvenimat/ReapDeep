import { describe, expect, it } from 'vitest'
import { formatDuration, mergeEvents, parseNdjson, timelineMarkers } from '../replay/helpers'

describe('replay helpers', () => {
  it('parses NDJSON and ignores blank lines', () => {
    expect(parseNdjson('{"type":2}\n\n{"type":3}\n')).toEqual([{ type: 2 }, { type: 3 }])
  })

  it('rejects invalid NDJSON lines', () => {
    expect(() => parseNdjson('{not json}')).toThrow()
  })

  it('orders chunks by event timestamp', () => {
    expect(mergeEvents([{ timestamp: 20 }, { timestamp: 10 }])).toEqual([{ timestamp: 10 }, { timestamp: 20 }])
  })

  it('maps timeline events to offsets and labels', () => {
    const start = Date.parse('2026-12-05T10:00:00Z')
    expect(timelineMarkers([
      { timestamp: '2026-12-05T10:00:05Z', event: '$pageview', columns: { pathname: '/' } },
      { timestamp: '2026-12-05T10:00:09Z', event: 'purchase', columns: {} },
    ], start)).toEqual([
      { seq: 0, time: 5000, label: '$pageview' },
      { seq: 1, time: 9000, label: 'purchase' },
    ])
  })

  it('formats durations', () => {
    expect(formatDuration(45)).toBe('45 s')
    expect(formatDuration(90)).toBe('1.5 min')
    expect(formatDuration(5400)).toBe('1.5 h')
  })
})
