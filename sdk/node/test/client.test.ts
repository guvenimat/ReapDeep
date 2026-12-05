import { readFileSync } from 'node:fs'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  ImportResult,
  LocalFlag,
  ReapDeep,
  ReapDeepError,
  VERSION,
  batchBody,
  retryDelay,
} from '../src/index.js'
import type { FlagDefinitions, ReapDeepOptions, ServerEvent } from '../src/index.js'

const DEFINITIONS: FlagDefinitions = {
  flags: [
    { key: 'new-checkout', salt: 's1', rollout_percentage: 40, variants: [], conditions: [] },
    { key: 'similar-model', salt: 's2', rollout_percentage: 100,
      variants: [{ key: 'co_viewed', percentage: 50 }, { key: 'co_viewed_weighted', percentage: 50 }], conditions: [] },
    { key: 'vip', salt: 's3', rollout_percentage: 100, variants: [], conditions: [
      { property: 'plan', op: 'in', value: ['pro', 'Team'] },
      { property: 'orders', op: 'gte', value: 3 },
      { property: 'email', op: 'not_contains', value: '@example.test' },
    ] },
    { key: 'not-beta', salt: 's4', rollout_percentage: 50, variants: [], conditions: [
      { property: '$cohort', op: 'not_in_cohort', value: 7 },
    ] },
  ],
}

interface Call {
  url: string
  init: RequestInit
}

let calls: Call[] = []
let responses: Array<() => Response> = []

function json(status: number, body: unknown, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } })
}

function accepted(count: number, replay = false): Response {
  return json(202, { accepted: count, rejected: 0, duplicates: 0 }, replay ? { 'Idempotent-Replay': 'true' } : {})
}

function headersOf(call: Call): Record<string, string> {
  return call.init.headers as Record<string, string>
}

function bodyOf(call: Call): { batch: Array<Record<string, unknown>> } {
  return JSON.parse(String(call.init.body)) as { batch: Array<Record<string, unknown>> }
}

function stubHangingFetch(): void {
  vi.stubGlobal('fetch', vi.fn((input: string | URL | Request, init?: RequestInit) => {
    calls.push({ url: String(input), init: init ?? {} })
    return new Promise<Response>((_, reject) => {
      const signal = init?.signal
      const abort = () => reject(new DOMException('The operation was aborted.', 'AbortError'))
      if (signal?.aborted) {
        abort()
        return
      }
      signal?.addEventListener('abort', abort, { once: true })
    })
  }))
}

function client(overrides: Partial<ReapDeepOptions> = {}): ReapDeep {
  const result = new ReapDeep({
    serverKey: 'sk_test',
    ingestionUrl: 'http://ingest',
    recommenderUrl: 'http://reco',
    flushInterval: 3_600_000,
    ...overrides,
  }, false)
  ;(result as unknown as { sleep: (milliseconds: number) => Promise<void> }).sleep = async () => {}
  return result
}

beforeEach(() => {
  calls = []
  responses = []
  vi.stubGlobal('fetch', vi.fn(async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input)
    const request: Call = { url, init: init ?? {} }
    calls.push(request)
    const next = responses.shift()
    if (next) return next()
    if (url.endsWith('/batch')) {
      const body = JSON.parse(String(init?.body ?? '{}')) as { batch?: unknown[] }
      return json(202, { accepted: body.batch?.length ?? 0, rejected: 0, duplicates: 0 })
    }
    return json(404, { error: 'not found' })
  }))
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('client', () => {
  it('writes events with any property shape', async () => {
    const instance = client()
    instance.capture('purchase', 'user-1', {
      amount: 49.9,
      count: 2,
      paid: true,
      tags: ['a', 'b'],
      meta: { k: 'v' },
      broken: Number.NaN,
      $lib: 'spoofed',
    }, new Date('2026-03-01T12:00:00+03:00'), 'evt-1')
    await instance.flush()

    const event = bodyOf(calls[0]!).batch[0]!
    const properties = event.properties as Record<string, unknown>
    expect(event.timestamp).toBe('2026-03-01T09:00:00.000Z')
    expect(event.event_id).toBe('evt-1')
    expect(properties.amount).toBe(49.9)
    expect(properties.paid).toBe(true)
    expect((properties.tags as string[])[1]).toBe('b')
    expect((properties.meta as Record<string, string>).k).toBe('v')
    expect(properties.broken).toBeNull()
    expect(properties.$lib).toBe('node')
    expect(properties.$lib_version).toBe('0.1.0')
  })

  it('writes groups into each event', async () => {
    const instance = client()
    instance.capture('page', 'u-1', undefined, undefined, undefined, { company: 'acme' })
    await instance.flush()
    const event = bodyOf(calls[0]!).batch[0]!
    expect((event.properties as Record<string, Record<string, string>>).$groups.company).toBe('acme')
  })

  it('writes group identify type, key and set', async () => {
    const instance = client()
    await instance.groupIdentify('u-1', 'company', 'acme', { plan: 'pro' })
    await instance.flush()
    const event = bodyOf(calls[0]!).batch[0]!
    const properties = event.properties as Record<string, unknown>
    expect(event.event).toBe('$groupidentify')
    expect(properties.$group_type).toBe('company')
    expect(properties.$group_key).toBe('acme')
    expect((properties.$group_set as Record<string, string>).plan).toBe('pro')
    expect((properties.$groups as Record<string, string>).company).toBe('acme')
  })

  it('identifies with anonymous id only when it differs', async () => {
    const instance = client()
    instance.identify('u-1', 'anon-1', { plan: 'pro' })
    instance.identify('u-1', 'u-1')
    await instance.flush()
    const events = bodyOf(calls[0]!).batch
    expect((events[0]!.properties as Record<string, unknown>).$anon_distinct_id).toBe('anon-1')
    expect(((events[0]!.properties as Record<string, Record<string, string>>).$set).plan).toBe('pro')
    expect((events[1]!.properties as Record<string, unknown>).$anon_distinct_id).toBeUndefined()
  })

  it('sends set, set_once and unset person properties', async () => {
    const instance = client()
    instance.setPersonProperties('u-1', { plan: 'pro' }, { first: '1' }, ['trial'])
    await instance.flush()
    const properties = bodyOf(calls[0]!).batch[0]!.properties as Record<string, unknown>
    expect((properties.$set as Record<string, string>).plan).toBe('pro')
    expect((properties.$set_once as Record<string, string>).first).toBe('1')
    expect(properties.$unset).toEqual(['trial'])
  })

  it('retries transient failures with the same body and server key', async () => {
    responses = [() => json(503, {}), () => json(503, {})]
    const instance = client()
    instance.capture('signup', 'user-1')
    await instance.flush()

    expect(calls).toHaveLength(3)
    expect(new Set(calls.map((call) => String(call.init.body))).size).toBe(1)
    expect(calls.every((call) => headersOf(call).Authorization === 'Bearer sk_test')).toBe(true)
    expect(instance.queuedEvents).toBe(0)
  })

  it('does not retry a rejected batch and counts it as dropped', async () => {
    responses = [() => json(401, { error: 'no', code: 'ingestion.server_key_required' })]
    const instance = client()
    instance.capture('signup', 'user-1')
    await expect(instance.flush()).rejects.toMatchObject({ statusCode: 401 })
    expect(calls).toHaveLength(1)
    expect(instance.droppedEvents).toBe(1)
  })

  it('lets retry-after win over backoff', () => {
    expect(retryDelay('1', 3)).toBe(1000)
    expect(retryDelay(null, 3)).toBe(2000)
    expect(retryDelay(null, 12)).toBe(30000)
  })

  it('retries request timeouts and gives up with ReapDeepError', async () => {
    stubHangingFetch()
    const instance = client({ requestTimeout: 20, maxAttempts: 2 })
    instance.capture('view', 'u1')
    await expect(instance.flush()).rejects.toBeInstanceOf(ReapDeepError)
    expect(calls).toHaveLength(2)
  })

  it('turns a flag request timeout into ReapDeepError', async () => {
    stubHangingFetch()
    const instance = client({ requestTimeout: 20 })
    await expect(instance.loadFlags()).rejects.toBeInstanceOf(ReapDeepError)
    expect(calls).toHaveLength(1)
  })

  it('validates the request timeout', () => {
    expect(() => client({ requestTimeout: 0 })).toThrow('requestTimeout must be at least 1')
  })

  it('imports in chunks of 5000 with event ids and sums results', async () => {
    const instance = client()
    const at = new Date('2026-10-01T12:00:00Z')
    const result = await instance.importEvents(Array.from({ length: 12_001 }, (_, index) => ({
      event: 'order',
      distinctId: `c${index}`,
      timestamp: at,
    })))

    expect(result).toEqual(new ImportResult(12_001, 0, 0))
    expect(calls.map((call) => bodyOf(call).batch.length)).toEqual([5000, 5000, 2001])
    expect(calls.every((call) => bodyOf(call).batch.every((event) => typeof event.event_id === 'string' && event.event_id.length > 0))).toBe(true)
  })

  it('reruns an import with the same keys and counts replays', async () => {
    responses = [() => accepted(5000), () => accepted(2000), () => accepted(5000, true), () => accepted(2000, true)]
    const instance = client()
    const at = new Date('2026-10-01T12:00:00Z')
    const orders: ServerEvent[] = Array.from({ length: 7000 }, (_, index) => ({
      event: 'order',
      distinctId: `c${index}`,
      properties: { amount: index },
      timestamp: new Date(at.getTime() + index * 60_000),
    }))

    const first = await instance.importEvents(orders)
    const second = await instance.importEvents(orders)
    const keys = calls.map((call) => headersOf(call)['Idempotency-Key']!)

    expect(keys.slice(0, 2)).toEqual(keys.slice(2))
    expect(keys[0]).not.toBe(keys[1])
    expect(keys.every((key) => /^import-[0-9a-f]{64}$/.test(key))).toBe(true)
    expect(bodyOf(calls[0]!).batch[0]!.event_id).not.toBe(bodyOf(calls[2]!).batch[0]!.event_id)
    expect([first.accepted, first.replayedBatches]).toEqual([7000, 0])
    expect([second.accepted, second.replayedBatches]).toEqual([7000, 2])
  })

  it('derives import keys from content and given event ids', async () => {
    const instance = client()
    const at = new Date('2026-10-01T12:00:00Z')
    async function key(eventId: string, amount: number): Promise<string> {
      await instance.importEvents([{ event: 'order', distinctId: 'c1', properties: { amount }, timestamp: at, eventId }])
      return headersOf(calls[calls.length - 1]!)['Idempotency-Key']!
    }
    expect(await key('e1', 5)).toBe(await key('e1', 5))
    expect(await key('e1', 5)).not.toBe(await key('e1', 6))
    expect(await key('e1', 5)).not.toBe(await key('e2', 5))
  })

  it('carries a key on background batches and retries in-progress answers', async () => {
    responses = [() => json(409, { error: 'in progress', code: 'ingestion.request_in_progress' }, { 'Retry-After': '0' })]
    const instance = client()
    instance.capture('view', 'u1')
    await instance.shutdown()

    expect(calls).toHaveLength(2)
    const keys = calls.map((call) => headersOf(call)['Idempotency-Key']!)
    expect(keys[0]).toBe(keys[1])
    expect(keys[0]).toMatch(/^batch-[0-9a-f]{64}$/)
  })

  it('drops the newest events when full and flushes the rest on shutdown', async () => {
    const instance = client({ batchSize: 2, maxQueueSize: 3 })
    for (let index = 0; index < 5; index++) instance.capture('view', `u${index}`)
    expect(instance.droppedEvents).toBe(2)
    await instance.shutdown()
    expect(calls.reduce((total, call) => total + bodyOf(call).batch.length, 0)).toBe(3)
  })

  it('flushes queued events on beforeExit without leaking listeners', async () => {
    const before = process.listenerCount('beforeExit')
    const instance = new ReapDeep({
      serverKey: 'sk_test',
      ingestionUrl: 'http://ingest',
      recommenderUrl: 'http://reco',
      flushInterval: 3_600_000,
    }, true)
    ;(instance as unknown as { sleep: (milliseconds: number) => Promise<void> }).sleep = async () => {}
    try {
      instance.capture('view', 'u1')
      process.emit('beforeExit', 0)
      await vi.waitFor(() => expect(calls).toHaveLength(1), { timeout: 1000 })
      expect(bodyOf(calls[0]!).batch[0]!.event).toBe('view')
    } finally {
      await instance.shutdown()
    }
    expect(process.listenerCount('beforeExit')).toBe(before)
  })

  it('keeps the periodic flush alive after a size-triggered flush', async () => {
    vi.useFakeTimers()
    const instance = new ReapDeep({
      serverKey: 'sk_test',
      ingestionUrl: 'http://ingest',
      recommenderUrl: 'http://reco',
      flushInterval: 1000,
      batchSize: 2,
    }, true)
    ;(instance as unknown as { sleep: (milliseconds: number) => Promise<void> }).sleep = async () => {}
    try {
      instance.capture('first', 'u1')
      instance.capture('second', 'u2')
      await instance.flush()
      for (let index = 0; index < 5; index++) await Promise.resolve()
      expect(calls).toHaveLength(1)

      instance.capture('third', 'u3')
      await vi.advanceTimersByTimeAsync(1000)

      expect(calls).toHaveLength(2)
      expect(bodyOf(calls[1]!).batch).toHaveLength(1)
      expect(bodyOf(calls[1]!).batch[0]!.event).toBe('third')
    } finally {
      await instance.shutdown()
    }
  })

  it('evaluates flags locally and sends each exposure once', async () => {
    responses = [() => json(200, DEFINITIONS)]
    const instance = client()
    expect(instance.getFlag('vip', 'user-1')).toBeNull()
    await instance.loadFlags()
    const properties = { plan: 'Pro', orders: 5, email: 'a@example.com', tags: ['x'] }

    expect(instance.isEnabled('vip', 'user-1', properties)).toBe(true)
    expect(instance.isEnabled('vip', 'user-1', properties)).toBe(true)
    expect(instance.isEnabled('vip', 'user-1', { plan: 'free' })).toBe(false)
    expect(instance.getFlag('unknown', 'user-1')).toBeNull()
    const variant = instance.getFlag('similar-model', 'user-1')
    expect(['co_viewed', 'co_viewed_weighted']).toContain(variant?.variant)
    const before = instance.queuedEvents
    expect(Object.keys(instance.getAllFlags('user-1'))).toHaveLength(4)
    expect(instance.queuedEvents).toBe(before)
    await instance.flush()

    const exposures = calls
      .filter((call) => call.url.endsWith('/batch'))
      .flatMap((call) => bodyOf(call).batch)
      .filter((event) => event.event === '$feature_flag_called')
      .map((event) => (event.properties as Record<string, unknown>).$feature_flag_response)
    expect(exposures).toEqual([true, false, variant?.variant])
    expect(headersOf(calls[0]!).Authorization).toBe('Bearer sk_test')
    expect(calls[0]!.url).toBe('http://reco/flags/definitions')
  })

  it('keeps server timestamps as sent', async () => {
    const instance = client()
    const at = new Date(Date.now() - 300 * 24 * 60 * 60 * 1000)
    instance.capture('order', 'u1', undefined, at)
    await instance.flush()
    expect(bodyOf(calls[0]!).batch[0]!.timestamp).toBe(at.toISOString())
  })

  it('keeps the ip property for the server', async () => {
    const instance = client()
    instance.capture('order', 'u1', { $ip: '203.0.113.77', plan: 'pro' })
    await instance.flush()
    const properties = bodyOf(calls[0]!).batch[0]!.properties as Record<string, unknown>
    expect(properties.$ip).toBe('203.0.113.77')
    expect(properties.plan).toBe('pro')
  })
})

describe('fixtures', () => {
  it('matches the shared flag vectors', () => {
    const document = JSON.parse(readFileSync(new URL('../../testdata/flag-vectors.json', import.meta.url), 'utf8')) as {
      flags: FlagDefinitions['flags']
      people: Array<{ identity: string; properties: Record<string, string> }>
      expected: Record<string, Record<string, { enabled: boolean; variant: string | null }>>
    }
    const flags = LocalFlag.parseDefinitions({ flags: document.flags })
    let checked = 0
    for (const person of document.people) {
      for (const flag of flags) {
        const expected = document.expected[flag.key]![person.identity]!
        const result = flag.evaluate(person.identity, person.properties)
        expect(result.enabled, `${flag.key}/${person.identity}`).toBe(expected.enabled)
        expect(result.variant, `${flag.key}/${person.identity}`).toBe(expected.variant)
        checked++
      }
    }
    expect(checked).toBe(18 * 8)
  })

  it('keeps serialized fields inside the shared ingestion fixture', () => {
    const fixture = JSON.parse(readFileSync(new URL('../../testdata/ingestion-fields.json', import.meta.url), 'utf8')) as {
      batch_request: string[]
      event: string[]
    }
    const body = JSON.parse(batchBody([{
      event: 'order_completed',
      distinctId: 'customer-42',
      properties: { amount: 49.9, $ip: '203.0.113.7' },
      timestamp: new Date('2026-10-01T12:00:00Z'),
      eventId: 'order-1',
      groups: { company: 'acme' },
    }])) as { batch: Array<Record<string, unknown>> }
    expect(Object.keys(body).every((key) => fixture.batch_request.includes(key))).toBe(true)
    expect(Object.keys(body.batch[0]!).every((key) => fixture.event.includes(key))).toBe(true)
    expect(new Set(Object.keys(body.batch[0]!))).toEqual(new Set(['event', 'distinct_id', 'event_id', 'timestamp', 'properties']))
  })

  it('keeps the package version in one place', () => {
    const packageJson = JSON.parse(readFileSync(new URL('../package.json', import.meta.url), 'utf8')) as { version: string }
    expect(VERSION).toBe(packageJson.version)
  })
})
