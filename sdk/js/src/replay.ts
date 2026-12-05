import { record } from '@rrweb/record'
import type { ReapDeep } from './index'

export interface ReplayOptions {
  sampleRate?: number
  maskAllText?: boolean
  blockSelector?: string
}

interface RrwebEvent {
  type?: number
  timestamp?: number
  data?: { source?: number }
}

interface PendingChunk {
  body: string
}

type SendResult = 'ok' | 'retry' | 'drop'

const FLUSH_INTERVAL_MS = 10_000
const MAX_BUFFER_BYTES = 512 * 1024
const MAX_KEEPALIVE_BYTES = 60_000
const INTERACTION_SOURCES = new Set([1, 2, 3, 5])

export function replaySampleHash(sessionId: string): number {
  let hash = 2166136261
  for (const byte of new TextEncoder().encode(sessionId)) {
    hash ^= byte
    hash = Math.imul(hash, 16777619) >>> 0
  }
  return hash
}

export function isSampled(sessionId: string, sampleRate: number): boolean {
  return replaySampleHash(sessionId) % 100 < Math.floor(sampleRate * 100)
}

export function enableReplay(
  client: Pick<ReapDeep, 'getApiKey' | 'getApiHost' | 'getDistinctId' | 'peekSessionId' | 'touchSession'>,
  options: ReplayOptions = {},
): () => void {
  if (typeof window === 'undefined' || typeof document === 'undefined') return () => {}

  const sampleRate = options.sampleRate ?? 1
  if (!Number.isFinite(sampleRate) || sampleRate < 0 || sampleRate > 1) throw new RangeError('reapdeep: sampleRate must be between 0 and 1')

  let buffer: RrwebEvent[] = []
  let bufferBytes = 0
  let currentSessionId = client.peekSessionId()
  let stopped = false
  let flushing = false
  let flushAgain = false
  let pending: PendingChunk | undefined

  const windowId = replayWindowId()
  const enabled = isSampled(currentSessionId, sampleRate)

  const stopRecord = record({
    emit(event) {
      if (stopped) return
      const value = event as RrwebEvent
      buffer.push(value)
      bufferBytes += byteLength(JSON.stringify(value))
      if (bufferBytes >= MAX_BUFFER_BYTES) void flush()
    },
    maskAllInputs: true,
    maskInputOptions: { password: true },
    maskTextSelector: options.maskAllText ? '*' : '.rd-mask, [data-rd-mask]',
    blockSelector: ['.rd-no-capture', '[data-rd-no-capture]', options.blockSelector].filter(Boolean).join(','),
    recordCanvas: false,
    recordCrossOriginIframes: false,
    inlineStylesheet: true,
    collectFonts: false,
  })

  if (!enabled) {
    stopRecord?.()
    return () => {}
  }

  const timer = setInterval(() => void flush(), FLUSH_INTERVAL_MS)
  const onPageHide = () => void flush()
  const onVisibility = () => {
    if (document.visibilityState === 'hidden') void flush()
  }
  window.addEventListener('pagehide', onPageHide)
  document.addEventListener('visibilitychange', onVisibility)

  function nextSeq(sessionId: string): number {
    const key = seqKey(client.getApiKey(), sessionId, windowId)
    try {
      const raw = sessionStorage.getItem(key)
      const value = raw === null ? 0 : Number.parseInt(raw, 10)
      const seq = Number.isFinite(value) && value >= 0 ? value : 0
      sessionStorage.setItem(key, String(seq + 1))
      return seq
    } catch {
      return 0
    }
  }

  async function flush(ignoreStopped = false): Promise<void> {
    if ((stopped && !ignoreStopped) || flushing) {
      if (flushing) flushAgain = true
      return
    }
    flushing = true
    try {
      if (pending) {
        await send(pending.body)
        pending = undefined
      }
      if (buffer.length === 0) return

      const hasInteraction = buffer.some((event) => event.type === 3 && INTERACTION_SOURCES.has(event.data?.source ?? -1))
      const nextSessionId = hasInteraction ? client.touchSession() : client.peekSessionId()

      if (nextSessionId !== currentSessionId) {
        await sendBuffer(currentSessionId)
        currentSessionId = nextSessionId
        buffer = []
        bufferBytes = 0
        record.takeFullSnapshot()
        return
      }

      await sendBuffer(currentSessionId)
    } finally {
      flushing = false
      if (flushAgain) {
        flushAgain = false
        void flush()
      }
    }
  }

  async function sendBuffer(sessionId: string): Promise<void> {
    const events = buffer
    if (events.length === 0) return
    buffer = []
    bufferBytes = 0

    const first = events.find((event) => typeof event.timestamp === 'number')?.timestamp
    const last = [...events].reverse().find((event) => typeof event.timestamp === 'number')?.timestamp
    if (first === undefined || last === undefined) return

    const ndjson = events.map((event) => JSON.stringify(event)).join('\n') + '\n'
    const encoded = await encode(ndjson)
    const body = JSON.stringify({
      api_key: client.getApiKey(),
      session_id: sessionId,
      window_id: windowId,
      distinct_id: client.getDistinctId(),
      seq: nextSeq(sessionId),
      first_timestamp: first,
      last_timestamp: last,
      encoding: encoded.encoding,
      data: base64(encoded.bytes),
    })
    pending = { body }
    const result = await send(body)
    if (result !== 'retry') pending = undefined
  }

  function send(body: string): Promise<SendResult> {
    return fetch(`${client.getApiHost()}/replay`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body,
      keepalive: byteLength(body) < MAX_KEEPALIVE_BYTES,
    })
      .then((response) => {
        if (response.ok) return 'ok'
        if (response.status >= 400 && response.status < 500 && response.status !== 408 && response.status !== 429) return 'drop'
        return 'retry'
      })
      .catch(() => 'retry')
  }

  function disable(): void {
    if (stopped) return
    stopped = true
    clearInterval(timer)
    window.removeEventListener('pagehide', onPageHide)
    document.removeEventListener('visibilitychange', onVisibility)
    stopRecord?.()
    if (buffer.length > 0) void flush(true)
  }

  return disable
}

function replayWindowId(): string {
  try {
    const existing = sessionStorage.getItem('reapdeep_replay_window')
    if (existing && /^[A-Za-z0-9_-]{1,64}$/.test(existing)) return existing
    const id = crypto.randomUUID()
    sessionStorage.setItem('reapdeep_replay_window', id)
    return id
  } catch {
    return crypto.randomUUID()
  }
}

function seqKey(apiKey: string, sessionId: string, windowId: string): string {
  return `reapdeep_replay_seq_${apiKey}_${sessionId}_${windowId}`
}

function byteLength(value: string): number {
  return new TextEncoder().encode(value).length
}

async function encode(text: string): Promise<{ bytes: Uint8Array; encoding: 'gzip' | 'none' }> {
  const source = new TextEncoder().encode(text)
  if (typeof globalThis.CompressionStream === 'undefined') return { bytes: source, encoding: 'none' }
  try {
    const compression = new CompressionStream('gzip')
    const writer = compression.writable.getWriter()
    await writer.write(source)
    await writer.close()
    const reader = compression.readable.getReader()
    const chunks: Uint8Array[] = []
    let length = 0
    for (;;) {
      const { done, value } = await reader.read()
      if (done) break
      chunks.push(value)
      length += value.length
    }
    const bytes = new Uint8Array(length)
    let offset = 0
    for (const chunk of chunks) {
      bytes.set(chunk, offset)
      offset += chunk.length
    }
    return { bytes, encoding: 'gzip' }
  } catch {
    return { bytes: source, encoding: 'none' }
  }
}

function base64(bytes: Uint8Array): string {
  let binary = ''
  const chunk = 0x8000
  for (let i = 0; i < bytes.length; i += chunk) binary += String.fromCharCode(...bytes.subarray(i, i + chunk))
  return btoa(binary)
}

export { enableReplay as enable }
