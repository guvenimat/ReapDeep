import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { DashboardDraft } from '../features/dashboards/DashboardDraft'
import type { DashboardDraftResponse, FunnelResponse, TrendResponse } from '../api/types'

const mocks = vi.hoisted(() => ({
  aiDashboardDraft: vi.fn(),
  createDashboardFromDraft: vi.fn(),
  trends: vi.fn(),
  funnels: vi.fn(),
  annotations: vi.fn(),
}))

vi.mock('../api/client', () => ({
  api: {
    aiDashboardDraft: mocks.aiDashboardDraft,
    createDashboardFromDraft: mocks.createDashboardFromDraft,
    trends: mocks.trends,
    funnels: mocks.funnels,
    annotations: mocks.annotations,
  },
  errorMessage: (err: unknown) => (err instanceof Error ? err.message : String(err)),
}))

const draft: DashboardDraftResponse = {
  name: 'AI draft: e-commerce conversion',
  model: 'fake model (tests)',
  cached: false,
  warnings: [{ name: 'Missing events', reason: 'The model used names this project does not have: fake_missing_event' }],
  insights: [
    {
      name: 'Daily visitors', kind: 'trends',
      query: { series: [{ event: '$pageview', metric: 'unique_users' }], filters: [], deduplicate: false, chart: 'line' },
    },
    {
      name: 'Purchase funnel', kind: 'funnels',
      query: { steps: ['$pageview', 'purchase'], window_seconds: 86400, filters: [], sampling: 1 },
    },
  ],
}

const trend: TrendResponse = {
  interval: 'day', timezone: 'UTC', took_ms: 1,
  results: [{
    event: '$pageview', metric: 'unique_users', breakdown_value: null, total: 3,
    data: [{ bucket: '2026-01-01T00:00:00', count: 3 }], property: null, compare: null, series: 'A',
  }],
}

const funnel: FunnelResponse = {
  window_seconds: 86400, sampling: 1, took_ms: 1, times: null,
  results: [{
    breakdown_value: null,
    steps: [
      { step: 1, event: '$pageview', count: 3, conversion_from_first: 1, conversion_from_previous: 1 },
      { step: 2, event: 'purchase', count: 1, conversion_from_first: 0.33, conversion_from_previous: 0.33 },
    ],
  }],
}

function renderDraft(onCreated = vi.fn()) {
  render(<DashboardDraft range={{ preset: '7d' }} onCreated={onCreated} />)
  return onCreated
}

async function generate() {
  fireEvent.change(screen.getByLabelText('What should the dashboard show?'), { target: { value: 'set up an e-commerce conversion dashboard' } })
  fireEvent.click(screen.getByRole('button', { name: 'Generate' }))
  await screen.findByDisplayValue(draft.name)
}

beforeEach(() => {
  mocks.aiDashboardDraft.mockReset().mockResolvedValue(draft)
  mocks.createDashboardFromDraft.mockReset().mockResolvedValue({ id: 7, name: draft.name, description: '', updated_at: '', items: [] })
  mocks.trends.mockReset().mockResolvedValue(trend)
  mocks.funnels.mockReset().mockResolvedValue(funnel)
  mocks.annotations.mockReset().mockResolvedValue({ annotations: [] })
  vi.stubGlobal('ResizeObserver', class {
    observe() {}
    disconnect() {}
  })
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('Dashboard draft', () => {
  it('renders the proposed tiles and the skipped suggestions', async () => {
    renderDraft()
    await generate()

    expect(await screen.findByText('Daily visitors')).toBeTruthy()
    expect(screen.getByText('Purchase funnel')).toBeTruthy()
    expect(screen.getByText(/fake_missing_event/)).toBeTruthy()
    expect(document.querySelectorAll('[data-ai-draft-insight]')).toHaveLength(2)
  })

  it('creates a dashboard with the included tiles and navigates to it', async () => {
    const onCreated = renderDraft()
    await generate()

    fireEvent.click(screen.getByLabelText('Include Purchase funnel'))
    fireEvent.click(screen.getByRole('button', { name: 'Create dashboard' }))

    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(7))
    expect(mocks.createDashboardFromDraft).toHaveBeenCalledWith({ name: draft.name, insights: [draft.insights[0]] })
  })
})
