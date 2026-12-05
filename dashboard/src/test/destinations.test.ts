import { describe, expect, it } from 'vitest'
import { exportDayText, secretPatch, statusLabel, validateDestinationForm } from '../features/destinations/destinationModel'

const base = {
  type: 'webhook' as const,
  url: 'https://example.com/hook',
  bootstrapServers: '',
  topic: '',
  protocol: 'PLAINTEXT',
  saslMechanism: 'PLAIN',
  username: '',
  password: '',
  bucket: '',
  region: '',
  backfillDays: 0,
  eventNames: [] as string[],
  allowPrivateTargets: false,
}

describe('destination helpers', () => {
  it('keeps only non-empty secret fields', () => {
    expect(secretPatch({ sasl_username: 'u', sasl_password: '', ca_pem: undefined })).toEqual({ sasl_username: 'u' })
  })

  it('validates webhook https unless private targets are allowed', () => {
    expect(validateDestinationForm(base)).toEqual([])
    expect(validateDestinationForm({ ...base, url: 'http://example.com/hook' })).toContain('Webhook URL must use https')
    expect(validateDestinationForm({ ...base, url: 'http://example.com/hook', allowPrivateTargets: true })).toEqual([])
  })

  it('validates kafka sasl credentials and required fields', () => {
    const kafka = { ...base, type: 'kafka' as const, protocol: 'SASL_SSL' }
    expect(validateDestinationForm(kafka)).toContain('Bootstrap servers are required')
    expect(validateDestinationForm({ ...kafka, bootstrapServers: 'b:9092', topic: 't' })).toContain('SASL needs a username and password')
  })

  it('bounds s3 backfill days', () => {
    const s3 = { ...base, type: 's3' as const, bucket: 'b', region: 'us-east-1', backfillDays: 31 }
    expect(validateDestinationForm(s3)).toContain('Backfill days must be between 0 and 30')
  })

  it('formats status and export days', () => {
    expect(statusLabel('active')).toBe('Active')
    expect(statusLabel('failing')).toBe('Failing')
    expect(exportDayText('2026-12-05')).toBe('2026-12-05')
  })

  it('validates warehouse fields', () => {
    const clickhouse = { ...base, type: 'clickhouse' as const, clickhouseUrl: 'http://clickhouse:8123', clickhouseDatabase: 'analytics_sink', clickhouseTablePrefix: 'reapdeep_' }
    expect(validateDestinationForm(clickhouse)).toEqual([])
    expect(validateDestinationForm({ ...clickhouse, clickhouseDatabase: 'bad-name' })).toContain('ClickHouse database is invalid')
    const bigquery = { ...base, type: 'bigquery' as const, bigqueryProjectId: 'reapdeep-local', bigqueryDataset: 'analytics_sink', bigqueryTablePrefix: 'reapdeep_', bigqueryEndpoint: 'http://bigquery-emulator:9050' }
    expect(validateDestinationForm(bigquery)).toEqual([])
    expect(validateDestinationForm({ ...bigquery, bigqueryProjectId: 'bad project' })).toContain('BigQuery project id is invalid')
  })
})
