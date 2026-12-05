import { createHash } from 'node:crypto'

const BUCKETS = 10_000

export interface FlagValue {
  enabled: boolean
  variant: string | null
}

export interface FlagVariant {
  key: string
  percentage: number
}

export interface FlagCondition {
  property: string
  op: string
  value?: unknown
}

export interface FlagDefinition {
  key: string
  salt: string
  rollout_percentage: number
  variants: FlagVariant[]
  conditions: FlagCondition[]
}

export interface FlagDefinitions {
  flags: FlagDefinition[]
}

export const OFF: FlagValue = { enabled: false, variant: null }

export function flagText(value: unknown): string {
  if (typeof value === 'string') return value
  if (typeof value === 'boolean') return value ? 'true' : 'false'
  if (typeof value === 'number') return Number.isFinite(value) ? String(value) : ''
  return String(value)
}

function conditionText(value: unknown): string {
  if (typeof value === 'string') return value
  if (value === true) return 'true'
  if (value === false) return 'false'
  return JSON.stringify(value)
}

function numberValue(value: unknown): number | null {
  if (typeof value === 'boolean') return null
  if (typeof value === 'number') return Number.isFinite(value) ? value : null
  if (typeof value === 'string') {
    const parsed = Number(value)
    return Number.isFinite(parsed) ? parsed : null
  }
  return null
}

function bucket(key: string, salt: string, purpose: string, identity: string): number {
  const digest = createHash('sha256').update(`${key}.${salt}.${purpose}.${identity}`, 'utf8').digest()
  return Number(digest.readBigUInt64BE(0) % BigInt(BUCKETS))
}

class LocalCondition {
  private readonly property: string
  private readonly op: string
  private readonly values: string[]
  private readonly number: number | null

  constructor(condition: FlagCondition) {
    this.property = condition.property
    this.op = condition.op
    const value = condition.value
    this.values = value === undefined || value === null
      ? []
      : Array.isArray(value)
        ? value.map(conditionText)
        : [conditionText(value)]
    this.number = value !== undefined && value !== null && ['gt', 'gte', 'lt', 'lte'].includes(this.op)
      ? numberValue(value)
      : null
  }

  matches(properties: Readonly<Record<string, string>>): boolean {
    if (this.op === 'in_cohort') return false
    if (this.op === 'not_in_cohort') return true
    const found = Object.prototype.hasOwnProperty.call(properties, this.property)
    const actual = properties[this.property]
    switch (this.op) {
      case 'is_set': return found
      case 'is_not_set': return !found
      case 'eq':
      case 'in': return found && this.values.some((value) => equal(actual, value))
      case 'neq':
      case 'not_in': return !found || !this.values.some((value) => equal(actual, value))
      case 'contains': return found && this.values.length > 0 && actual.toLowerCase().includes(this.values[0]!.toLowerCase())
      case 'not_contains': return !found || this.values.length === 0 || !actual.toLowerCase().includes(this.values[0]!.toLowerCase())
      default: return found && this.compare(actual)
    }
  }

  private compare(actual: string): boolean {
    const left = numberValue(actual)
    if (left === null || this.number === null) return false
    switch (this.op) {
      case 'gt': return left > this.number
      case 'gte': return left >= this.number
      case 'lt': return left < this.number
      case 'lte': return left <= this.number
      default: return false
    }
  }
}

function equal(actual: string | undefined, expected: string): boolean {
  if (actual === undefined) return false
  if (actual.toLowerCase() === expected.toLowerCase()) return true
  const left = numberValue(actual)
  const right = numberValue(expected)
  return left !== null && right !== null && left === right
}

export class LocalFlag {
  readonly key: string
  private readonly salt: string
  private readonly rolloutBuckets: number
  private readonly variants: Array<[string, number]>
  private readonly conditions: LocalCondition[]

  constructor(key: string, salt: string, rolloutPercentage: number, variants: FlagVariant[], conditions: FlagCondition[]) {
    this.key = key
    this.salt = salt
    this.rolloutBuckets = rolloutPercentage * (BUCKETS / 100)
    let upper = 0
    this.variants = variants.map((variant) => {
      upper += variant.percentage * (BUCKETS / 100)
      return [variant.key, upper]
    })
    this.conditions = conditions.map((condition) => new LocalCondition(condition))
  }

  evaluate(identity: string, properties: Readonly<Record<string, string>>): FlagValue {
    if (this.conditions.some((condition) => !condition.matches(properties))) return OFF
    if (bucket(this.key, this.salt, 'r', identity) >= this.rolloutBuckets) return OFF
    if (this.variants.length === 0) return { enabled: true, variant: null }
    const value = bucket(this.key, this.salt, 'v', identity)
    for (const [variant, upper] of this.variants) {
      if (value < upper) return { enabled: true, variant }
    }
    return OFF
  }

  static parseDefinitions(document: FlagDefinitions): LocalFlag[] {
    return (document.flags ?? []).map((flag) => new LocalFlag(
      flag.key,
      flag.salt,
      flag.rollout_percentage,
      flag.variants ?? [],
      flag.conditions ?? [],
    ))
  }
}
