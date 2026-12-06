import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AiFeaturesContext } from '../features/ai/AiAccess'
import { Experiments } from '../features/experiments/Experiments'
import type { ExperimentDesignAnswer } from '../api/types'

const mocks = vi.hoisted(() => ({
  flags: vi.fn(),
  aiExperimentDesign: vi.fn(),
}))

vi.mock('../api/client', () => ({
  api: { flags: mocks.flags, aiExperimentDesign: mocks.aiExperimentDesign },
  errorMessage: (err: unknown) => (err instanceof Error ? err.message : String(err)),
}))

const design: ExperimentDesignAnswer = {
  name: 'Checkout funnel',
  entry_event: 'product_viewed',
  goal_event: 'purchase',
  secondary_events: ['add_to_cart'],
  rationale: 'Fewer steps should raise purchases.',
  baseline_rate: 0.1,
  daily_traffic: 100,
  sample_size_per_variant: 3841,
  total_sample: 7682,
  estimated_days: 77,
  warnings: ['Longer than 90 days; consider a larger minimum effect'],
  assumptions: { alpha: 0.05, power: 0.8, minimum_effect: 0.1, variants: 2, window_days: 28 },
  primary_metric: { kind: 'funnel', steps: ['product_viewed', 'purchase'], window_seconds: 604800 },
  secondary_metrics: [{ kind: 'conversion', event: 'add_to_cart' }],
  model: 'fake model (tests)',
  cached: false,
}

function renderDesign(features: ('query' | 'digest' | 'experiment_explain' | 'insight_explain')[] = ['experiment_explain']) {
  return render(
    <AiFeaturesContext.Provider value={{ features, reload: () => {} }}>
      <Experiments id="new" canManage navigate={() => {}} />
    </AiFeaturesContext.Provider>,
  )
}

beforeEach(() => {
  mocks.flags.mockReset().mockResolvedValue({ flags: [] })
  mocks.aiExperimentDesign.mockReset()
})

afterEach(cleanup)

describe('AI experiment design', () => {
  it('renders the computed numbers and warnings', async () => {
    mocks.aiExperimentDesign.mockResolvedValueOnce(design)
    const { container } = renderDesign()

    fireEvent.change(container.querySelector('[data-ai-design-input]')!, { target: { value: 'Checkout should convert more' } })
    fireEvent.click(screen.getByRole('button', { name: 'Generate' }))

    await screen.findByText('Checkout funnel')
    const result = container.querySelector('[data-ai-design-result]')!
    expect(result.textContent).toContain('10%')
    expect(result.textContent).toContain('3,841')
    expect(result.textContent).toContain('77')
    expect((container.querySelector('[data-ai-design-warnings]') as HTMLElement).textContent).toContain('Longer than 90 days')
    expect(mocks.aiExperimentDesign).toHaveBeenCalledWith('Checkout should convert more', 0.1, 2)
  })

  it('use this design fills the experiment fields', async () => {
    mocks.aiExperimentDesign.mockResolvedValueOnce(design)
    const { container } = renderDesign()

    fireEvent.change(container.querySelector('[data-ai-design-input]')!, { target: { value: 'Checkout should convert more' } })
    fireEvent.click(screen.getByRole('button', { name: 'Generate' }))
    await screen.findByText('Checkout funnel')
    fireEvent.click(screen.getByRole('button', { name: 'Use this design' }))

    expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe('Checkout funnel')
    expect((screen.getByLabelText('Step 1 event') as HTMLInputElement).value).toBe('product_viewed')
    expect((screen.getByLabelText('Step 2 event') as HTMLInputElement).value).toBe('purchase')
    expect((screen.getByLabelText('Secondary 1 event') as HTMLInputElement).value).toBe('add_to_cart')
  })

  it('shows an error from the design request', async () => {
    mocks.aiExperimentDesign.mockRejectedValueOnce(new Error('The model returned an invalid experiment design'))
    const { container } = renderDesign()

    fireEvent.change(container.querySelector('[data-ai-design-input]')!, { target: { value: 'bad hypothesis' } })
    fireEvent.click(screen.getByRole('button', { name: 'Generate' }))

    expect((await screen.findByRole('alert')).textContent).toContain('The model returned an invalid experiment design')
  })

  it('hides the card when experiment interpretation AI is off', () => {
    const { container } = renderDesign([])
    expect(container.querySelector('[data-ai-design]')).toBeNull()
  })
})
