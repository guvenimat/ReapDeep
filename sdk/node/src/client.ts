import { createHash, randomUUID } from 'node:crypto'
import { FlagDefinitions, FlagValue, LocalFlag, flagText } from './flags.js'
import { VERSION } from './version.js'

export const LIB = 'node'
export const MAX_IMPORT_BATCH = 5000
const MAX_RETRY_DELAY = 30_000
const IDEMPOTENCY_HEADER = 'Idempotency-Key'
const REPLAY_HEADER = 'Idempotent-Replay'
const MAX_EXPOSURES = 50_000

export interface ReapDeepOptions {
  serverKey: string
  ingestionUrl?: string
  recommenderUrl?: string
  flushInterval?: number
  batchSize?: number
  maxQueueSize?: number
  flagRefreshInterval?: number
  maxAttempts?: number
  requestTimeout?: number
  sendFlagExposures?: boolean
  onError?: (error: unknown) => void
}

interface ResolvedOptions extends Required<Omit<ReapDeepOptions, 'onError'>> {
  onError?: (error: unknown) => void
}

export interface ServerEvent {
  event: string
  distinctId: string
  properties?: Record<string, unknown>
  timestamp?: Date | string
  eventId?: string
  groups?: Record<string, string>
}

export class ImportResult {
  readonly accepted: number
  readonly rejected: number
  readonly duplicates: number
  readonly replayedBatches: number

  constructor(accepted = 0, rejected = 0, duplicates = 0, replayedBatches = 0) {
    this.accepted = accepted
    this.rejected = rejected
    this.duplicates = duplicates
    this.replayedBatches = replayedBatches
  }

  add(other: ImportResult): ImportResult {
    return new ImportResult(
      this.accepted + other.accepted,
      this.rejected + other.rejected,
      this.duplicates + other.duplicates,
      this.replayedBatches + other.replayedBatches,
    )
  }
}

export class ReapDeepError extends Error {
  readonly statusCode: number | null

  constructor(message: string, statusCode: number | null = null) {
    super(message)
    this.name = 'ReapDeepError'
    this.statusCode = statusCode
  }
}

function sha256Hex(value: string): string {
  return createHash('sha256').update(value, 'utf8').digest('hex')
}

function newEventId(): string {
  return randomUUID().replace(/-/g, '')
}

function short(text: string): string {
  return text.length <= 300 ? text : text.slice(0, 300)
}

function transient(status: number): boolean {
  return status === 408 || status === 409 || status === 429 || status >= 500
}

export function retryDelay(retryAfter: string | null, attempt: number): number {
  let wait: number | null = null
  if (retryAfter) {
    const seconds = Number(retryAfter)
    if (Number.isFinite(seconds)) wait = seconds * 1000
    else {
      const date = Date.parse(retryAfter)
      if (Number.isFinite(date)) wait = date - Date.now()
    }
  }
  if (wait === null) wait = 500 * 2 ** (attempt - 1)
  return Math.min(Math.max(wait, 0), MAX_RETRY_DELAY)
}

function timestampValue(value: Date | string): string {
  return value instanceof Date ? value.toISOString() : value
}

function jsonValue(value: unknown, depth = 0): unknown {
  if (depth > 16) return null
  if (value === null || typeof value === 'string' || typeof value === 'boolean') return value
  if (typeof value === 'number') return Number.isFinite(value) ? value : null
  if (value instanceof Date) return value.toISOString()
  if (Array.isArray(value)) return value.map((item) => jsonValue(item, depth + 1))
  if (typeof value === 'object') {
    const result: Record<string, unknown> = {}
    for (const [name, item] of Object.entries(value as Record<string, unknown>)) {
      if (item === undefined) continue
      result[name] = jsonValue(item, depth + 1)
    }
    return result
  }
  return String(value)
}

function eventPayload(event: ServerEvent): Record<string, unknown> {
  const properties: Record<string, unknown> = {}
  if (event.properties) {
    for (const [name, value] of Object.entries(event.properties)) {
      if (name === '$lib' || name === '$lib_version') continue
      if (name === '$groups' && event.groups && Object.keys(event.groups).length > 0) continue
      properties[name] = jsonValue(value)
    }
  }
  if (event.groups && Object.keys(event.groups).length > 0) {
    properties.$groups = Object.fromEntries(Object.entries(event.groups).map(([name, key]) => [name, String(key)]))
  }
  properties.$lib = LIB
  properties.$lib_version = VERSION
  const payload: Record<string, unknown> = { event: event.event, distinct_id: event.distinctId }
  if (event.eventId !== undefined && event.eventId !== null) payload.event_id = event.eventId
  if (event.timestamp !== undefined) payload.timestamp = timestampValue(event.timestamp)
  payload.properties = properties
  return payload
}

export function batchBody(events: Iterable<ServerEvent>): string {
  return JSON.stringify({ batch: [...events].map(eventPayload) })
}

function flagProperties(properties?: Record<string, unknown>): Record<string, string> {
  const result: Record<string, string> = {}
  if (!properties) return result
  for (const [name, value] of Object.entries(properties)) {
    if (value === null || value === undefined || Array.isArray(value) || typeof value === 'object') continue
    result[name] = flagText(value)
  }
  return result
}

export class ReapDeep {
  private readonly options: ResolvedOptions
  private readonly batchUrl: string
  private readonly flagsUrl: string
  private readonly background: boolean
  private queue: ServerEvent[] = []
  private dropped = 0
  private stopped = false
  private closed = false
  private timer: ReturnType<typeof setTimeout> | undefined
  private flagTimer: ReturnType<typeof setTimeout> | undefined
  private beforeExit: (() => void) | undefined
  private flushLock: Promise<void> = Promise.resolve()
  private flags: Map<string, LocalFlag> | null = null
  private exposures = new Map<string, string>()
  private sleep: (milliseconds: number) => Promise<void> = (milliseconds) => new Promise((resolve) => {
    const timer = setTimeout(resolve, milliseconds)
    timer.unref()
  })

  constructor(options: ReapDeepOptions, background = true) {
    if (!options.serverKey) throw new Error('serverKey is required')
    const batchSize = options.batchSize ?? 500
    const maxQueueSize = options.maxQueueSize ?? 10_000
    const maxAttempts = options.maxAttempts ?? 4
    const requestTimeout = options.requestTimeout ?? 30_000
    if (batchSize < 1 || batchSize > MAX_IMPORT_BATCH) throw new Error(`batchSize must be between 1 and ${MAX_IMPORT_BATCH}`)
    if (maxQueueSize < batchSize) throw new Error('maxQueueSize must be at least batchSize')
    if (maxAttempts < 1) throw new Error('maxAttempts must be at least 1')
    if (requestTimeout < 1) throw new Error('requestTimeout must be at least 1')
    this.options = {
      serverKey: options.serverKey,
      ingestionUrl: options.ingestionUrl ?? 'http://localhost:8000',
      recommenderUrl: options.recommenderUrl ?? 'http://localhost:8002',
      flushInterval: options.flushInterval ?? 5000,
      batchSize,
      maxQueueSize,
      flagRefreshInterval: options.flagRefreshInterval ?? 30_000,
      maxAttempts,
      requestTimeout,
      sendFlagExposures: options.sendFlagExposures ?? true,
      onError: options.onError,
    }
    this.batchUrl = this.options.ingestionUrl.replace(/\/+$/, '') + '/batch'
    this.flagsUrl = this.options.recommenderUrl.replace(/\/+$/, '') + '/flags/definitions'
    this.background = background
    if (this.background) {
      this.beforeExit = () => { void this.shutdown() }
      process.once('beforeExit', this.beforeExit)
    }
    this.scheduleFlush()
  }

  get queuedEvents(): number {
    return this.queue.length
  }

  get droppedEvents(): number {
    return this.dropped
  }

  get flagsLoaded(): boolean {
    return this.flags !== null
  }

  capture(
    eventName: string,
    distinctId: string,
    properties?: Record<string, unknown>,
    timestamp?: Date | string,
    eventId?: string,
    groups?: Record<string, string>,
  ): void {
    if (!eventName) throw new Error('eventName is required')
    if (!distinctId) throw new Error('distinctId is required')
    if (this.queue.length >= this.options.maxQueueSize) {
      this.dropped++
      return
    }
    this.queue.push({
      event: eventName,
      distinctId,
      properties,
      timestamp: timestamp ?? new Date(),
      eventId: eventId ?? newEventId(),
      groups,
    })
    if (this.background && this.queue.length >= this.options.batchSize) {
      if (this.timer !== undefined) {
        clearTimeout(this.timer)
        this.timer = undefined
      }
      void this.flush().catch((error) => this.report(error)).finally(() => this.scheduleFlush())
    }
  }

  identify(distinctId: string, anonymousId?: string, set?: Record<string, unknown>): void {
    const properties: Record<string, unknown> = {}
    if (anonymousId && anonymousId !== distinctId) properties.$anon_distinct_id = anonymousId
    if (set && Object.keys(set).length > 0) properties.$set = set
    this.capture('$identify', distinctId, properties)
  }

  setPersonProperties(
    distinctId: string,
    set?: Record<string, unknown>,
    setOnce?: Record<string, unknown>,
    unset?: string[],
  ): void {
    const properties: Record<string, unknown> = {}
    if (set && Object.keys(set).length > 0) properties.$set = set
    if (setOnce && Object.keys(setOnce).length > 0) properties.$set_once = setOnce
    if (unset && unset.length > 0) properties.$unset = unset
    if (Object.keys(properties).length > 0) this.capture('$set', distinctId, properties)
  }

  async groupIdentify(
    distinctId: string,
    groupType: string,
    groupKey: string,
    properties?: Record<string, unknown>,
    timestamp?: Date | string,
    eventId?: string,
  ): Promise<void> {
    if (!distinctId) throw new Error('distinctId is required')
    if (!groupType) throw new Error('groupType is required')
    if (!groupKey) throw new Error('groupKey is required')
    const values: Record<string, unknown> = { $group_type: groupType, $group_key: groupKey }
    if (properties && Object.keys(properties).length > 0) values.$group_set = properties
    this.capture('$groupidentify', distinctId, values, timestamp, eventId, { [groupType]: groupKey })
  }

  flush(): Promise<void> {
    const run = async (): Promise<void> => {
      const failures: ReapDeepError[] = []
      while (this.queue.length > 0) {
        const batch = this.queue.splice(0, this.options.batchSize)
        try {
          await this.sendBatch(batch)
        } catch (error) {
          this.dropped += batch.length
          failures.push(error instanceof ReapDeepError ? error : new ReapDeepError(String(error)))
        }
      }
      if (failures.length > 0) {
        throw new ReapDeepError(
          `${failures.length} batch(es) could not be sent and were dropped: ${failures[0]!.message}`,
          failures[0]!.statusCode,
        )
      }
    }
    const next = this.flushLock.then(run, run)
    this.flushLock = next.then(() => undefined, () => undefined)
    return next
  }

  async importEvents(events: Iterable<ServerEvent>): Promise<ImportResult> {
    let total = new ImportResult()
    let chunk: ServerEvent[] = []
    for (const event of events) {
      chunk.push(event)
      if (chunk.length < MAX_IMPORT_BATCH) continue
      total = total.add(await this.sendImport(chunk))
      chunk = []
    }
    if (chunk.length > 0) total = total.add(await this.sendImport(chunk))
    return total
  }

  async loadFlags(): Promise<void> {
    try {
      const response = await fetch(this.flagsUrl, {
        method: 'GET',
        headers: { Authorization: `Bearer ${this.options.serverKey}` },
        signal: AbortSignal.timeout(this.options.requestTimeout),
      })
      const text = await response.text()
      if (!response.ok) throw new ReapDeepError(`Loading feature flags failed: ${response.status} ${short(text)}`, response.status)
      const document = JSON.parse(text) as FlagDefinitions
      this.flags = new Map(LocalFlag.parseDefinitions(document).map((flag) => [flag.key, flag]))
      this.scheduleFlagRefresh()
    } catch (error) {
      if (error instanceof ReapDeepError) throw error
      throw new ReapDeepError(`Loading feature flags failed: ${error instanceof Error ? error.message : String(error)}`)
    }
  }

  getFlag(key: string, distinctId: string, personProperties?: Record<string, unknown>): FlagValue | null {
    const flag = this.flags?.get(key)
    if (!flag) return null
    const value = flag.evaluate(distinctId, flagProperties(personProperties))
    if (this.options.sendFlagExposures) this.expose(key, distinctId, value)
    return value
  }

  isEnabled(key: string, distinctId: string, personProperties?: Record<string, unknown>): boolean {
    return this.getFlag(key, distinctId, personProperties)?.enabled === true
  }

  getAllFlags(distinctId: string, personProperties?: Record<string, unknown>): Record<string, FlagValue> {
    if (!this.flags) return {}
    const properties = flagProperties(personProperties)
    return Object.fromEntries([...this.flags].map(([key, flag]) => [key, flag.evaluate(distinctId, properties)]))
  }

  async shutdown(): Promise<void> {
    if (this.beforeExit !== undefined) {
      process.removeListener('beforeExit', this.beforeExit)
      this.beforeExit = undefined
    }
    if (this.closed) return
    this.closed = true
    this.stopped = true
    if (this.timer !== undefined) {
      clearTimeout(this.timer)
      this.timer = undefined
    }
    if (this.flagTimer !== undefined) {
      clearTimeout(this.flagTimer)
      this.flagTimer = undefined
    }
    try {
      await this.flush()
    } catch (error) {
      this.report(error)
    }
  }

  close(): Promise<void> {
    return this.shutdown()
  }

  private async sendImport(events: ServerEvent[]): Promise<ImportResult> {
    const key = 'import-' + sha256Hex(batchBody(events))
    const prepared = events.map((event) => event.eventId === undefined ? { ...event, eventId: newEventId() } : event)
    return this.sendBatch(prepared, key)
  }

  private async sendBatch(events: ServerEvent[], idempotencyKey?: string): Promise<ImportResult> {
    const body = batchBody(events)
    const key = idempotencyKey ?? 'batch-' + sha256Hex(body)
    let lastError: ReapDeepError | null = null
    for (let attempt = 1; attempt <= this.options.maxAttempts; attempt++) {
      let retryAfter: string | null = null
      try {
        const response = await fetch(this.batchUrl, {
          method: 'POST',
          headers: {
            Authorization: `Bearer ${this.options.serverKey}`,
            'Content-Type': 'application/json',
            [IDEMPOTENCY_HEADER]: key,
          },
          body,
          signal: AbortSignal.timeout(this.options.requestTimeout),
        })
        if (response.ok) {
          const document = await response.json() as { accepted: number; rejected: number; duplicates: number }
          return new ImportResult(
            Number(document.accepted),
            Number(document.rejected),
            Number(document.duplicates),
            response.headers.get(REPLAY_HEADER) === 'true' ? 1 : 0,
          )
        }
        const text = await response.text()
        retryAfter = response.headers.get('Retry-After')
        if (!transient(response.status)) throw new ReapDeepError(`Ingestion rejected the batch: ${response.status} ${short(text)}`, response.status)
        lastError = new ReapDeepError(`Ingestion rejected the batch: ${response.status} ${short(text)}`, response.status)
      } catch (error) {
        if (error instanceof ReapDeepError && error.statusCode !== null && !transient(error.statusCode)) throw error
        lastError = error instanceof ReapDeepError ? error : new ReapDeepError(`Ingestion did not accept the batch: ${String(error)}`)
      }
      if (attempt >= this.options.maxAttempts) {
        throw new ReapDeepError(`Ingestion did not accept the batch after ${attempt} attempts`, lastError?.statusCode ?? null)
      }
      await this.sleep(retryDelay(retryAfter, attempt))
    }
    throw new ReapDeepError('Ingestion did not accept the batch', lastError?.statusCode ?? null)
  }

  private expose(key: string, distinctId: string, value: FlagValue): void {
    const response = value.variant ?? (value.enabled ? 'true' : 'false')
    const cacheKey = key + '\n' + distinctId
    if (this.exposures.get(cacheKey) === response) return
    if (this.exposures.size >= MAX_EXPOSURES) this.exposures.clear()
    this.exposures.set(cacheKey, response)
    this.capture('$feature_flag_called', distinctId, {
      $feature_flag: key,
      $feature_flag_response: value.variant ?? value.enabled,
    })
  }

  private scheduleFlush(): void {
    if (!this.background || this.stopped || this.timer !== undefined) return
    this.timer = setTimeout(() => {
      this.timer = undefined
      void this.flush().catch((error) => this.report(error)).finally(() => this.scheduleFlush())
    }, this.options.flushInterval)
    this.timer.unref()
  }

  private scheduleFlagRefresh(): void {
    if (!this.background || this.stopped || this.flagTimer !== undefined) return
    this.flagTimer = setTimeout(() => {
      this.flagTimer = undefined
      void this.loadFlags().catch((error) => this.report(error)).finally(() => this.scheduleFlagRefresh())
    }, this.options.flagRefreshInterval)
    this.flagTimer.unref()
  }

  private report(error: unknown): void {
    try {
      this.options.onError?.(error)
    } catch {
    }
  }
}
