import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { gunzipSync } from 'node:zlib'
import { enableReplay, isSampled, replaySampleHash } from '../src/replay'

const hoisted = vi.hoisted(() => {
  const options = { value: undefined as undefined | Record<string, unknown> }
  const takeFullSnapshot = vi.fn()
  const stop = vi.fn()
  const record = vi.fn((value: Record<string, unknown>) => {
    options.value = value
    return stop
  }) as unknown as { (value: Record<string, unknown>): () => void; takeFullSnapshot: () => void }
  record.takeFullSnapshot = takeFullSnapshot
  return { options, record, takeFullSnapshot, stop }
})

vi.mock('@rrweb/record', () => ({ record: hoisted.record }))

interface Body {
  api_key: string
  session_id: string
  window_id: string
  distinct_id: string
  seq: number
  first_timestamp: number
  last_timestamp: number
  encoding: 'gzip' | 'none'
  data: string
}

let fetchMock: ReturnType<typeof vi.fn>
let session: string
let disable: (() => void) | undefined

const client = {
  getApiKey: () => 'pk_test',
  getApiHost: () => 'http://ingest.local/',
  getDistinctId: () => 'distinct-1',
  peekSessionId: () => session,
  touchSession: () => session,
}

const emit = (event: unknown) => (hoisted.options.value!.emit as (value: unknown) => void)(event)
const bodies = (): Body[] => fetchMock.mock.calls.filter((call) => call[1]?.body).map((call) => JSON.parse(call[1].body as string))
const decodable = (body: Body) =>
  body.encoding === 'gzip' ? gunzipSync(Buffer.from(body.data, 'base64')).toString() : Buffer.from(body.data, 'base64').toString()

async function tick(): Promise<void> {
  await vi.advanceTimersByTimeAsync(10_000)
  for (let i = 0; i < 20; i++) await Promise.resolve()
}

beforeEach(() => {
  vi.useFakeTimers()
  session = 'session-1'
  sessionStorage.clear()
  hoisted.options.value = undefined
  hoisted.record.mockClear()
  hoisted.takeFullSnapshot.mockClear()
  hoisted.stop.mockClear()
  fetchMock = vi.fn().mockResolvedValue({ ok: true, status: 204 })
  vi.stubGlobal('fetch', fetchMock)
  vi.stubGlobal('CompressionStream', undefined)
})

afterEach(() => {
  disable?.()
  disable = undefined
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('replay', () => {
  it('passes the mandatory privacy options to rrweb', () => {
    disable = enableReplay(client, { blockSelector: '.extra' })
    expect(hoisted.record).toHaveBeenCalledOnce()
    expect(hoisted.options.value).toMatchObject({
      maskAllInputs: true,
      maskInputOptions: { password: true },
      maskTextSelector: '.rd-mask, [data-rd-mask]',
      blockSelector: '.rd-no-capture,[data-rd-no-capture],.extra',
      recordCanvas: false,
      recordCrossOriginIframes: false,
      inlineStylesheet: true,
      collectFonts: false,
    })
  })

  it('masks all text when requested', () => {
    disable = enableReplay(client, { maskAllText: true })
    expect(hoisted.options.value!.maskTextSelector).toBe('*')
  })

  it('uses the known FNV-1a sampling vectors', () => {
    expect(replaySampleHash('a')).toBe(3826002220)
    expect(replaySampleHash('b')).toBe(3876335077)
    expect(replaySampleHash('session-1')).toBe(1936347597)
    expect(replaySampleHash('İstanbul')).toBe(2478284176)
    expect(isSampled('a', 0.21)).toBe(true)
    expect(isSampled('a', 0.2)).toBe(false)
    expect(isSampled('a', 1)).toBe(true)
    expect(isSampled('a', 0)).toBe(false)
  })

  it('does not record when sampled out', () => {
    disable = enableReplay(client, { sampleRate: 0 })
    expect(hoisted.record).toHaveBeenCalledOnce()
    expect(hoisted.stop).toHaveBeenCalledOnce()
    expect(hoisted.options.value!.emit).toBeTypeOf('function')
  })

  it('flushes on the timer as NDJSON with a full snapshot', async () => {
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    emit({ type: 3, timestamp: 1100, data: { source: 0 } })
    await tick()
    const [body] = bodies()
    expect(body.session_id).toBe('session-1')
    expect(body.window_id).toMatch(/^[A-Za-z0-9_-]{1,64}$/)
    expect(body.seq).toBe(0)
    expect(body.encoding).toBe('none')
    expect(decodable(body).trim().split('\n')).toHaveLength(2)
  })

  it('uses encoding none when CompressionStream is unavailable', async () => {
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    const [body] = bodies()
    expect(body.encoding).toBe('none')
    expect(decodable(body)).toContain('"type":2')
  })

  it('uses gzip when CompressionStream is available', async () => {
    class FakeCompressionStream {
      readable: ReadableStream<Uint8Array>
      writable: WritableStream<Uint8Array>
      constructor() {
        let controller: ReadableStreamDefaultController<Uint8Array>
        this.readable = new ReadableStream({ start(value) { controller = value } })
        this.writable = new WritableStream({
          write(value) { controller.enqueue(value) },
          close() { controller.close() },
        })
      }
    }
    vi.stubGlobal('CompressionStream', FakeCompressionStream)
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    const [body] = bodies()
    expect(body.encoding).toBe('gzip')
  })


  it('records a later sampled session after an unsampled one', async () => {
    disable = enableReplay(client, { sampleRate: 0.5 })
    session = 'b'
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    expect(fetchMock).not.toHaveBeenCalled()
    session = 'a'
    emit({ type: 2, timestamp: 1100, data: {} })
    await tick()
    emit({ type: 2, timestamp: 1200, data: {} })
    await tick()
    expect(bodies().map((body) => body.session_id)).toEqual(['a'])
  })

  it('does not upload chunks of an unsampled session after rotation', async () => {
    disable = enableReplay(client, { sampleRate: 0.5 })
    session = 'a'
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    session = 'b'
    emit({ type: 2, timestamp: 1100, data: {} })
    await tick()
    emit({ type: 2, timestamp: 1200, data: {} })
    await tick()
    expect(bodies().every((body) => body.session_id === 'a')).toBe(true)
  })

  it('flushes the old buffer under the old id and takes a full snapshot on rotation', async () => {
    disable = enableReplay(client)
    emit({ type: 3, timestamp: 1000, data: { source: 2 } })
    session = 'session-2'
    emit({ type: 3, timestamp: 1100, data: { source: 2 } })
    await tick()
    expect(bodies().map((body) => body.session_id)).toEqual(['session-1'])
    expect(hoisted.takeFullSnapshot).toHaveBeenCalledOnce()
  })

  it('refreshes activity only for interaction events', async () => {
    const touch = vi.fn(() => session)
    const peek = vi.fn(() => session)
    disable = enableReplay({ ...client, touchSession: touch, peekSessionId: peek })
    emit({ type: 3, timestamp: 1000, data: { source: 0 } })
    await tick()
    expect(touch).not.toHaveBeenCalled()
    expect(peek).toHaveBeenCalled()
    emit({ type: 3, timestamp: 1100, data: { source: 5 } })
    await tick()
    expect(touch).toHaveBeenCalledOnce()
  })

  it('increments seq per session and window in sessionStorage', async () => {
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    emit({ type: 2, timestamp: 2000, data: {} })
    await tick()
    expect(bodies().map((body) => body.seq)).toEqual([0, 1])
  })

  it('retries once then drops a failed chunk', async () => {
    fetchMock.mockResolvedValue({ ok: false, status: 503 })
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    await tick()
    await tick()
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('drops permanent errors without retrying', async () => {
    fetchMock.mockResolvedValue({ ok: false, status: 400 })
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    expect(fetchMock).toHaveBeenCalledOnce()
  })

  it('uses keepalive only for small bodies', async () => {
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await tick()
    expect(fetchMock.mock.calls[0][1].keepalive).toBe(true)
  })


  it('disable during an in-flight flush still sends the remaining buffer', async () => {
    let resolveFirst: ((value: { ok: boolean; status: number }) => void) | undefined
    const first = new Promise<{ ok: boolean; status: number }>((resolve) => { resolveFirst = resolve })
    fetchMock.mockReturnValueOnce(first).mockResolvedValue({ ok: true, status: 204 })
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    await vi.advanceTimersByTimeAsync(10_000)
    expect(fetchMock).toHaveBeenCalledTimes(1)
    emit({ type: 2, timestamp: 1100, data: {} })
    disable()
    resolveFirst!({ ok: true, status: 204 })
    for (let i = 0; i < 10; i++) await Promise.resolve()
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('stops recording and flushes on disable', async () => {
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, data: {} })
    disable()
    await Promise.resolve()
    await Promise.resolve()
    await Promise.resolve()
    expect(hoisted.stop).toHaveBeenCalledOnce()
    expect(fetchMock).toHaveBeenCalledOnce()
  })

  it('flushes when the buffer reaches 512 KB', async () => {
    disable = enableReplay(client)
    emit({ type: 2, timestamp: 1000, text: 'x'.repeat(600_000) })
    await Promise.resolve()
    await Promise.resolve()
    await Promise.resolve()
    expect(fetchMock).toHaveBeenCalledOnce()
  })
})
