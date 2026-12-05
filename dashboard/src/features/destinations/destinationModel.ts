export type DestinationStatus = 'active' | 'paused' | 'failing'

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

export function validateDestinationForm(input: {
  type: 'webhook' | 'kafka' | 's3'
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
  if (input.type === 's3') {
    if (!input.bucket.trim()) errors.push('Bucket is required')
    if (!input.region.trim()) errors.push('Region is required')
    if (input.backfillDays < 0 || input.backfillDays > 30) errors.push('Backfill days must be between 0 and 30')
  }
  return errors
}
