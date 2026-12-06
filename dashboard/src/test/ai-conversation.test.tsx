import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AiFeaturesContext } from '../features/ai/AiAccess'
import { AiPage, conversationHistory } from '../features/ai/Ai'
import type { AiQueryAnswer, TrendResponse } from '../api/types'

const mocks = vi.hoisted(() => ({
  aiQuery: vi.fn(),
  trends: vi.fn(),
  funnels: vi.fn(),
}))

vi.mock('../api/client', () => ({
  api: { aiQuery: mocks.aiQuery, trends: mocks.trends, funnels: mocks.funnels },
  errorMessage: (err: unknown) => (err instanceof Error ? err.message : String(err)),
}))

const first: AiQueryAnswer = {
  kind: 'trends',
  query: { series: [{ event: '$pageview' }], date_from: '2026-01-01', date_to: '2026-01-02' },
  explanation: 'first answer',
  model: 'fake model (tests)',
  cached: false,
}

const trend: TrendResponse = {
  interval: 'day', timezone: 'UTC', took_ms: 1,
  results: [{ event: '$pageview', metric: 'total', breakdown_value: null, total: 1, data: [{ bucket: '2026-01-01T00:00:00', count: 1 }], property: null, compare: null, series: 'A' }],
}

function renderAi() {
  return render(
    <AiFeaturesContext.Provider value={{ features: ['query'], reload: () => {} }}>
      <AiPage canManage={false} />
    </AiFeaturesContext.Provider>,
  )
}

beforeEach(() => {
  mocks.aiQuery.mockReset()
  mocks.trends.mockReset().mockResolvedValue(trend)
  mocks.funnels.mockReset()
  vi.stubGlobal('ResizeObserver', class {
    observe() {}
    disconnect() {}
  })
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('AI conversation', () => {
  it('sends the first question without context and then a follow-up with the previous definition and history', async () => {
    mocks.aiQuery.mockResolvedValueOnce(first).mockResolvedValueOnce({ ...first, explanation: 'second answer' })
    renderAi()

    fireEvent.change(screen.getByLabelText('Ask a question'), { target: { value: 'How many pageviews?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    await screen.findByText('first answer')
    expect(mocks.aiQuery.mock.calls[0]).toEqual(['How many pageviews?', undefined])
    expect(document.querySelectorAll('[data-ai-turn]')).toHaveLength(1)

    fireEvent.change(screen.getByLabelText('Ask a follow-up'), { target: { value: 'show it weekly' } })
    fireEvent.click(screen.getByRole('button', { name: 'Follow up' }))
    await screen.findByText('second answer')
    expect(mocks.aiQuery.mock.calls[1]).toEqual([
      'show it weekly',
      { kind: 'trends', query: first.query, history: ['How many pageviews?'] },
    ])
  })

  it('keeps only the newest five questions in history', () => {
    expect(conversationHistory(['1', '2', '3', '4', '5', '6'])).toEqual(['2', '3', '4', '5', '6'])
  })

  it('clears the transcript with New conversation', async () => {
    mocks.aiQuery.mockResolvedValueOnce(first)
    renderAi()

    fireEvent.change(screen.getByLabelText('Ask a question'), { target: { value: 'How many pageviews?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    await screen.findByText('first answer')
    fireEvent.click(screen.getByText('New conversation'))

    expect(document.querySelectorAll('[data-ai-turn]')).toHaveLength(0)
    expect(screen.getByLabelText('Ask a question')).toBeTruthy()
  })

  it('shows an error on the failed turn and keeps the input usable', async () => {
    mocks.aiQuery.mockRejectedValueOnce(new Error('This AI feature is turned off for your organization'))
    renderAi()

    fireEvent.change(screen.getByLabelText('Ask a question'), { target: { value: 'How many pageviews?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect((await screen.findByRole('alert')).textContent).toContain('This AI feature is turned off for your organization')
    await waitFor(() => expect((screen.getByLabelText('Ask a question') as HTMLTextAreaElement).disabled).toBe(false))
  })
})
