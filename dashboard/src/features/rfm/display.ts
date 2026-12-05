import { compact } from '../../lib/format'

export function rfmMoney(value: number, baseCurrency: string | null | undefined): string {
  const text = value >= 10_000 ? compact(value) : value.toLocaleString('en-US', { maximumFractionDigits: 2 })
  return baseCurrency ? `${text} ${baseCurrency}` : text
}

export function rfmCurrencyNotice(baseCurrency: string | null | undefined, currencies: string[], unconverted: string[]): string | undefined {
  if (unconverted.length > 0)
    return `No rate for ${unconverted.join(', ')}: those purchases count as 0 revenue. Add rates in Settings.`
  if (!baseCurrency && currencies.length > 1)
    return `Purchases use ${currencies.length > 10 ? 'more than 10' : currencies.length} currencies (${currencies.slice(0, 10).join(', ')}); monetary values are summed without conversion.`
  return undefined
}
