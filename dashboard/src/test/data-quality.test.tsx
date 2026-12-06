import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ActionsContext } from '../components/editors'
import type { SchemaReport, SchemaSuggestions } from '../api/types'
import { AiFeaturesContext } from '../features/ai/AiAccess'
import { CanEditContext } from '../lib/access'
import { DataQuality } from '../features/events/DataQuality'

const mocks = vi.hoisted(() => ({
  schemaReport: vi.fn(),
  saveEventDescription: vi.fn(),
  savePropertyDescription: vi.fn(),
  schemaSuggestions: vi.fn(),
  createAction: vi.fn(),
  sensitiveFindings: vi.fn(),
  dismissSensitiveFinding: vi.fn(),
}))

vi.mock('../api/client', () => ({
  api: {
    schemaReport: mocks.schemaReport,
    saveEventDescription: mocks.saveEventDescription,
    savePropertyDescription: mocks.savePropertyDescription,
    schemaSuggestions: mocks.schemaSuggestions,
    createAction: mocks.createAction,
    sensitiveFindings: mocks.sensitiveFindings,
    dismissSensitiveFinding: mocks.dismissSensitiveFinding,
  },
  errorMessage: (err: unknown) => (err instanceof Error ? err.message : String(err)),
}))

const report: SchemaReport = {
  similar_events: [{ a: 'sign_up', b: 'signup', reason: 'same_normalized_name' }],
  type_conflicts: [{ scope: 'event', name: 'qa_amount', types: ['number', 'string'], property_type: 'number' }],
  missing_descriptions: { events: ['sign_up'], properties: [{ scope: 'person', name: 'qa_email' }], events_total: 1, properties_total: 1 },
}

const suggestions: SchemaSuggestions = {
  descriptions: [
    { kind: 'event', name: 'sign_up', description: 'Tracks sign up' },
    { kind: 'property', scope: 'person', name: 'qa_email', description: 'Tracks qa email' },
  ],
  merge_notes: [{ a: 'sign_up', b: 'signup', note: 'Consider one event' }],
  sensitive_names: [{ scope: 'person', name: 'qa_email', reason: 'Name suggests personal data' }],
  model: 'fake model (tests)',
  cached: false,
}

function renderQuality(reload = vi.fn()) {
  return render(
    <CanEditContext.Provider value>
      <AiFeaturesContext.Provider value={{ features: ['insight_explain'], reload: () => {} }}>
        <ActionsContext.Provider value={{ actions: [], reload }}>
          <DataQuality />
        </ActionsContext.Provider>
      </AiFeaturesContext.Provider>
    </CanEditContext.Provider>,
  )
}

beforeEach(() => {
  mocks.schemaReport.mockReset().mockResolvedValue(report)
  mocks.saveEventDescription.mockReset().mockResolvedValue(undefined)
  mocks.savePropertyDescription.mockReset().mockResolvedValue(undefined)
  mocks.schemaSuggestions.mockReset().mockResolvedValue(suggestions)
  mocks.createAction.mockReset().mockResolvedValue({})
  mocks.sensitiveFindings.mockReset().mockResolvedValue({
    findings: [{
      id: 9, scope: 'person', property: 'qa_phone', kind: 'phone', example_event: 'sign_up',
      hits: 2, first_seen_at: '2026-12-06T10:00:00Z', last_seen_at: '2026-12-06T11:00:00Z',
    }],
  })
  mocks.dismissSensitiveFinding.mockReset().mockResolvedValue(undefined)
})

afterEach(cleanup)

describe('data quality section', () => {
  it('renders similar events, type conflicts and missing descriptions', async () => {
    renderQuality()

    expect(await screen.findByText('Similar events')).toBeTruthy()
    expect(screen.getByText('Type conflicts')).toBeTruthy()
    expect(screen.getByText('Missing descriptions')).toBeTruthy()
    expect(screen.getByText('1 events and 1 properties without a description.')).toBeTruthy()
    expect(document.querySelector('[data-dq-pair="sign_up|signup"]')?.getAttribute('data-dq-reason')).toBe('same_normalized_name')
    expect(document.querySelector('[data-dq-conflict="event:qa_amount"]')).toBeTruthy()
  })

  it('saves a description and applies an AI suggestion', async () => {
    renderQuality()
    await screen.findByText('Missing descriptions')

    const row = document.querySelector('[data-dq-definition="event:sign_up"]') as HTMLElement
    const input = row.querySelector('input') as HTMLInputElement
    fireEvent.change(input, { target: { value: 'A new account was created' } })
    fireEvent.click(within(row).getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(mocks.saveEventDescription).toHaveBeenCalledWith('sign_up', 'A new account was created'))

    fireEvent.click(screen.getByRole('button', { name: 'Suggest with AI' }))
    await screen.findByRole('button', { name: /Apply AI: Tracks sign up/ })
    fireEvent.click(screen.getByRole('button', { name: /Apply AI: Tracks sign up/ }))
    await waitFor(() => expect(mocks.saveEventDescription).toHaveBeenCalledWith('sign_up', 'Tracks sign up'))
  })

  it('creates an action from a similar pair', async () => {
    vi.spyOn(window, 'prompt').mockReturnValue('sign_up (merged)')
    const reload = vi.fn()
    renderQuality(reload)
    await screen.findByText('Missing descriptions')

    fireEvent.click(screen.getByRole('button', { name: 'Create action' }))
    await waitFor(() => expect(mocks.createAction).toHaveBeenCalledWith({ name: 'sign_up (merged)', events: ['sign_up', 'signup'] }))
    expect(reload).toHaveBeenCalled()
  })

  it('shows sensitive findings, dismisses one and lists AI names', async () => {
    renderQuality()
    await screen.findByText('Missing descriptions')
    expect(document.querySelector('[data-dq-finding="person:qa_phone:phone"]')).toBeTruthy()

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }))
    await waitFor(() => expect(mocks.dismissSensitiveFinding).toHaveBeenCalledWith(9))

    fireEvent.click(screen.getByRole('button', { name: 'Suggest with AI' }))
    await screen.findByText('AI: names that look personal')
    expect(document.querySelector('[data-dq-sensitive-name="person:qa_email"]')).toBeTruthy()
  })

  it('hides the AI suggest button when insight explanations are off', async () => {
    render(
      <CanEditContext.Provider value>
        <AiFeaturesContext.Provider value={{ features: [], reload: () => {} }}>
          <ActionsContext.Provider value={{ actions: [], reload: () => {} }}>
            <DataQuality />
          </ActionsContext.Provider>
        </AiFeaturesContext.Provider>
      </CanEditContext.Provider>,
    )
    await screen.findByText('Missing descriptions')
    expect(screen.queryByRole('button', { name: 'Suggest with AI' })).toBeNull()
  })
})
