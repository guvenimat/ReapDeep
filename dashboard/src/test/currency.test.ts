import { describe, expect, it } from 'vitest'
import { rfmCurrencyNotice, rfmMoney } from '../features/rfm/display'

describe('RFM currency display', () => {
  it('adds the base currency to money values', () => {
    expect(rfmMoney(12.5, 'EUR')).toBe('12.5 EUR')
    expect(rfmMoney(12.5, null)).toBe('12.5')
  })

  it('reports currencies without a rate first', () => {
    expect(rfmCurrencyNotice('EUR', ['EUR', 'GBP'], ['GBP']))
      .toBe('No rate for GBP: those purchases count as 0 revenue. Add rates in Settings.')
  })

  it('only warns about mixed currencies when conversion is off', () => {
    expect(rfmCurrencyNotice(null, ['EUR', 'GBP'], []))
      .toBe('Purchases use 2 currencies (EUR, GBP); monetary values are summed without conversion.')
    expect(rfmCurrencyNotice('EUR', ['EUR', 'GBP'], [])).toBeUndefined()
    expect(rfmCurrencyNotice(null, ['EUR'], [])).toBeUndefined()
  })
})
