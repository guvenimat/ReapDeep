export interface TimelineMarker {
  seq: number
  time: number
  label: string
}

export function parseNdjson(text: string): unknown[] {
  const events: unknown[] = []
  for (const line of text.split('\n')) {
    const value = line.trim()
    if (!value) continue
    events.push(JSON.parse(value))
  }
  return events
}

export function mergeEvents(events: unknown[]): unknown[] {
  return events.toSorted((left, right) => timestamp(left) - timestamp(right))
}

function timestamp(event: unknown): number {
  return typeof event === 'object' && event !== null && 'timestamp' in event && typeof event.timestamp === 'number' ? event.timestamp : 0
}

export function timelineMarkers(events: { timestamp: string; event: string; columns: Record<string, string> }[], startedAtMs: number): TimelineMarker[] {
  return events.map((event, index) => ({
    seq: index,
    time: Math.max(0, Date.parse(event.timestamp) - startedAtMs),
    label: event.event || event.columns.pathname || 'event',
  }))
}

export function formatDuration(seconds: number): string {
  if (seconds < 60) return `${Math.round(seconds)} s`
  if (seconds < 3600) return `${(seconds / 60).toLocaleString('en-US', { maximumFractionDigits: 1 })} min`
  return `${(seconds / 3600).toLocaleString('en-US', { maximumFractionDigits: 1 })} h`
}

export async function decodeChunk(encoding: 'gzip' | 'none', data: string): Promise<Uint8Array> {
  const binary = atob(data)
  const bytes = Uint8Array.from(binary, (value) => value.charCodeAt(0))
  if (encoding === 'none') return bytes
  const compression = new DecompressionStream('gzip')
  const writer = compression.writable.getWriter()
  await writer.write(bytes)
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
  const result = new Uint8Array(length)
  let offset = 0
  for (const chunk of chunks) {
    result.set(chunk, offset)
    offset += chunk.length
  }
  return result
}
