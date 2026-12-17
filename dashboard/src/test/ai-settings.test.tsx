import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { AiAccess, AiUsageResponse, PlatformOrganization } from '../api/types'
import { AiFeaturesContext, AiSettingsCard, PlatformPage } from '../features/ai/AiAccess'

const mocks = vi.hoisted(() => ({
  aiAccess: vi.fn(),
  aiUsage: vi.fn(),
  setAiAccess: vi.fn(),
  platformOrganizations: vi.fn(),
  platformAudit: vi.fn(),
}))

vi.mock('../api/client', () => ({
  api: {
    aiAccess: mocks.aiAccess,
    aiUsage: mocks.aiUsage,
    setAiAccess: mocks.setAiAccess,
    platformOrganizations: mocks.platformOrganizations,
    platformAudit: mocks.platformAudit,
  },
  errorMessage: (err: unknown) => (err instanceof Error ? err.message : String(err)),
}))

const access: AiAccess = {
  platform_enabled: true, allowed: ['query'], enabled: true, features: ['query'], effective: ['query'], model: 'deepseek-flash',
  provider: 'deepseek', provider_choice: null,
  providers: [
    { name: 'deepseek', label: 'DeepSeek Flash', model: 'deepseek-flash' },
    { name: 'claude', label: 'Claude Opus 5.5', model: 'claude-opus-5-5' },
  ],
}

const usage: AiUsageResponse = {
  days: 30,
  totals: { calls: 3, failed_calls: 1, cache_hits: 2, input_tokens: 100, cached_input_tokens: 20, output_tokens: 50, cost_usd: 0.0012 },
  by_task: [{ task: 'query', calls: 3, failed_calls: 1, cache_hits: 0, input_tokens: 80, cached_input_tokens: 10, output_tokens: 40, cost_usd: 0.001 }],
  by_provider: [],
  by_day: [],
}

const emptyUsage: AiUsageResponse = {
  days: 30,
  totals: { calls: 0, failed_calls: 0, cache_hits: 0, input_tokens: 0, cached_input_tokens: 0, output_tokens: 0, cost_usd: 0 },
  by_task: [], by_provider: [], by_day: [],
}

function renderCard(canManage: boolean) {
  return render(
    <AiFeaturesContext.Provider value={{ features: ['query'], reload: () => {} }}>
      <AiSettingsCard canManage={canManage} />
    </AiFeaturesContext.Provider>,
  )
}

beforeEach(() => {
  mocks.aiAccess.mockReset().mockResolvedValue(access)
  mocks.aiUsage.mockReset().mockResolvedValue(usage)
  mocks.setAiAccess.mockReset().mockResolvedValue(access)
  mocks.platformOrganizations.mockReset().mockResolvedValue({ organizations: [], model: 'deepseek-flash' })
  mocks.platformAudit.mockReset().mockResolvedValue({ entries: [] })
})

afterEach(cleanup)

describe('AI settings', () => {
  it('lets managers choose an AI provider profile', async () => {
    renderCard(true)
    const select = await screen.findByLabelText('AI provider') as HTMLSelectElement
    expect(select.value).toBe('')
    expect(screen.getByRole('option', { name: 'Platform default' })).toBeTruthy()
    expect(screen.getByRole('option', { name: 'DeepSeek Flash' })).toBeTruthy()
    expect(screen.getByRole('option', { name: 'Claude Opus 5.5' })).toBeTruthy()

    fireEvent.change(select, { target: { value: 'claude' } })
    await waitFor(() => expect(mocks.setAiAccess).toHaveBeenCalledWith({ provider: 'claude' }))
  })

  it('does not show the provider selector to non managers', async () => {
    renderCard(false)
    await screen.findByText(/Model: deepseek-flash/)
    expect(screen.queryByLabelText('AI provider')).toBeNull()
  })

  it('renders usage totals by task and the estimate note', async () => {
    const { container } = renderCard(true)
    await screen.findByText('Usage (last 30 days)')
    const row = container.querySelector('[data-usage-task="query"]')!
    expect(row.textContent).toContain('query')
    expect(row.textContent).toContain('3')
    expect(row.textContent).toContain('$0.0010')
    const totals = container.querySelector('[data-usage-totals]')!
    expect(totals.textContent).toContain('$0.0012')
    expect(totals.textContent).toContain('100')
    expect(totals.textContent).toContain('50')
    expect(screen.getByText('Estimated from list prices; not a bill.')).toBeTruthy()
    expect(screen.queryByText('No AI usage yet')).toBeNull()
  })

  it('shows an empty usage message when there are no calls', async () => {
    mocks.aiUsage.mockResolvedValueOnce(emptyUsage)
    renderCard(true)
    expect(await screen.findByText('No AI usage yet')).toBeTruthy()
    expect(screen.getByText('Estimated from list prices; not a bill.')).toBeTruthy()
  })

  it('shows the provider column in the platform organization list', async () => {
    const org: PlatformOrganization = {
      id: 1, name: 'Local Org', projects: 1, members: 1, ai_enabled: true, ai_features: ['query'], customer_enabled: true,
      customer_features: ['query'], effective: ['query'], provider: 'deepseek',
    }
    mocks.platformOrganizations.mockResolvedValueOnce({ organizations: [org], model: 'deepseek-flash' })
    const { container } = render(<PlatformPage canEdit={false} />)
    await screen.findByText('Local Org')
    expect(container.querySelector('[data-organization-provider]')?.textContent).toBe('deepseek')
  })
})
