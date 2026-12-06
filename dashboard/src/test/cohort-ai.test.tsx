import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AiFeaturesContext } from '../features/ai/AiAccess'
import { CohortEditor } from '../features/cohorts/CohortEditor'
import type { AiCohortAnswer } from '../api/types'

const mocks = vi.hoisted(() => ({
  aiCohort: vi.fn(),
  previewCohort: vi.fn(),
}))

vi.mock('../api/client', () => ({
  api: { aiCohort: mocks.aiCohort, previewCohort: mocks.previewCohort },
  errorMessage: (err: unknown) => (err instanceof Error ? err.message : String(err)),
}))

const generated: AiCohortAnswer = {
  name: 'Repeat buyers',
  definition: {
    groups: [{
      conditions: [
        { type: 'performed_event', event: 'purchase', count_op: 'gte', count: 2, within_days: 30 },
        { type: 'not_performed_event', event: '$pageview', within_days: 30 },
      ],
    }],
  },
  explanation: 'People who purchased twice and did not open the app.',
  model: 'fake model (tests)',
  cached: false,
}

function renderEditor(features: ('query' | 'digest' | 'experiment_explain' | 'insight_explain')[] = ['query']) {
  return render(
    <AiFeaturesContext.Provider value={{ features, reload: () => {} }}>
      <CohortEditor onSaved={() => {}} onCancel={() => {}} />
    </AiFeaturesContext.Provider>,
  )
}

beforeEach(() => {
  mocks.aiCohort.mockReset()
  mocks.previewCohort.mockReset().mockResolvedValue({ persons: 1, took_ms: 1 })
})

afterEach(() => {
  cleanup()
})

describe('AI cohort editor', () => {
  it('fills the name and definition from the generated answer', async () => {
    mocks.aiCohort.mockResolvedValueOnce(generated)
    renderEditor()

    fireEvent.change(screen.getByLabelText('Describe with AI'), { target: { value: 'people who purchased twice' } })
    fireEvent.click(screen.getByRole('button', { name: 'Generate' }))

    await waitFor(() => expect((screen.getByLabelText('Cohort name') as HTMLInputElement).value).toBe('Repeat buyers'))
    expect((screen.getAllByLabelText('Event or action')[0] as HTMLInputElement).value).toBe('purchase')
    expect(screen.getByText(generated.explanation)).toBeTruthy()
    expect(mocks.aiCohort).toHaveBeenCalledWith('people who purchased twice')
  })

  it('shows an error from the AI request under the box', async () => {
    mocks.aiCohort.mockRejectedValueOnce(new Error('The model returned an invalid cohort definition'))
    renderEditor()

    fireEvent.change(screen.getByLabelText('Describe with AI'), { target: { value: 'bad sentence' } })
    fireEvent.click(screen.getByRole('button', { name: 'Generate' }))

    expect((await screen.findByRole('alert')).textContent).toContain('The model returned an invalid cohort definition')
  })

  it('hides the box when the query AI feature is off', () => {
    renderEditor([])
    expect(screen.queryByLabelText('Describe with AI')).toBeNull()
  })
})
