export type DestinationStatus = 'active' | 'paused' | 'failing'
export type DestinationFormType = 'webhook' | 'kafka' | 's3' | 'clickhouse' | 'bigquery'

const prefixPattern = /^[a-z_][a-z0-9_]{0,40}$/
const databasePattern = /^[A-Za-z_][A-Za-z0-9_]{0,62}$/
const projectPattern = /^[a-z][a-z0-9-]{4,28}[a-z0-9]$/
const datasetPattern = /^[A-Za-z0-9_]+$/

export function secretPatch(values: Record<string, string | undefined>): Record<string, string> {
  const patch: Record<string, string> = {}
  for (const [key, value] of Object.entries(values)) if (value && value.trim() !== '') patch[key] = value
  return patch
}

export function statusLabel(status: DestinationStatus): string {
  return status === 'active' ? 'Active' : status === 'paused' ? 'Paused' : 'Failing'
}

export function exportDayText(day: string): string {
  return day.slice(0, 10)
}

export function isBatchType(type: DestinationFormType): boolean {
  return type === 's3' || type === 'clickhouse' || type === 'bigquery'
}

export function validateDestinationForm(input: {
  type: DestinationFormType
  url: string
  bootstrapServers: string
  topic: string
  protocol: string
  saslMechanism: string
  username: string
  password: string
  bucket: string
  region: string
  backfillDays: number
  eventNames: string[]
  allowPrivateTargets: boolean
  clickhouseUrl?: string
  clickhouseDatabase?: string
  clickhouseTablePrefix?: string
  bigqueryProjectId?: string
  bigqueryDataset?: string
  bigqueryTablePrefix?: string
  bigqueryEndpoint?: string
}): string[] {
  const errors: string[] = []
  if (input.eventNames.length > 50) errors.push('At most 50 event names can be selected')
  if (input.type === 'webhook') {
    if (!/^https?:\/\//i.test(input.url)) errors.push('Webhook URL must be an http or https URL')
    else if (!input.allowPrivateTargets && !/^https:\/\//i.test(input.url)) errors.push('Webhook URL must use https')
    if (/^https?:\/\/[^/]*@/i.test(input.url)) errors.push('Webhook URL cannot contain credentials')
  }
  if (input.type === 'kafka') {
    if (!input.bootstrapServers.trim()) errors.push('Bootstrap servers are required')
    if (!input.topic.trim()) errors.push('Topic is required')
    if (input.protocol.startsWith('SASL') && (!input.username.trim() || !input.password.trim())) errors.push('SASL needs a username and password')
  }
  if (input.type === 's3' || input.type === 'clickhouse' || input.type === 'bigquery') {
    if (input.backfillDays < 0 || input.backfillDays > 30) errors.push('Backfill days must be between 0 and 30')
  }
  if (input.type === 's3') {
    if (!input.bucket.trim()) errors.push('Bucket is required')
    if (!input.region.trim()) errors.push('Region is required')
  }
  if (input.type === 'clickhouse') {
    if (!/^https?:\/\//i.test(input.clickhouseUrl ?? '')) errors.push('ClickHouse URL must be an http or https URL')
    if (!databasePattern.test(input.clickhouseDatabase ?? '')) errors.push('ClickHouse database is invalid')
    if (!prefixPattern.test(input.clickhouseTablePrefix ?? '')) errors.push('Table prefix must be lowercase letters, digits and underscores')
  }
  if (input.type === 'bigquery') {
    if (!projectPattern.test(input.bigqueryProjectId ?? '')) errors.push('BigQuery project id is invalid')
    if (!datasetPattern.test(input.bigqueryDataset ?? '')) errors.push('BigQuery dataset is invalid')
    if (!prefixPattern.test(input.bigqueryTablePrefix ?? '')) errors.push('Table prefix must be lowercase letters, digits and underscores')
    if (input.bigqueryEndpoint && !/^https?:\/\//i.test(input.bigqueryEndpoint)) errors.push('BigQuery endpoint must be an http or https URL')
  }
  return errors
}
