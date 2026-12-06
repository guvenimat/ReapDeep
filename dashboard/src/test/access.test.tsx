import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { Actions } from '../features/events/Actions'
import { AnnotationNotes } from '../features/insights/Annotations'
import { CanEditContext } from '../lib/access'
import { creatorLabel } from '../lib/format'

afterEach(cleanup)

const notes = [{ id: 1, day: '2026-12-01', content: 'Campaign launched', created_by: null, created_at: '2026-12-01T00:00:00Z', index: 0 }]

describe('viewer edit access', () => {
  it('hides annotation creation and shows the deleted creator', () => {
    render(<CanEditContext.Provider value={false}><AnnotationNotes notes={notes} from="2026-12-01" to="2026-12-02" onChange={() => {}} /></CanEditContext.Provider>)
    expect(screen.queryByRole('button', { name: /Add note/ })).toBeNull()
    expect(screen.queryByRole('button', { name: /Delete note/ })).toBeNull()
    expect(screen.getByText('Deleted user')).toBeTruthy()
  })

  it('shows annotation controls to editors', () => {
    render(<CanEditContext.Provider value><AnnotationNotes notes={[]} from="2026-12-01" to="2026-12-02" onChange={() => {}} /></CanEditContext.Provider>)
    expect(screen.getByRole('button', { name: /Add note/ })).toBeTruthy()
  })

  it('hides the action form from viewers and shows it to editors', () => {
    const { rerender } = render(<CanEditContext.Provider value={false}><Actions /></CanEditContext.Provider>)
    expect(screen.queryByPlaceholderText('Action name, e.g. Checkout')).toBeNull()
    rerender(<CanEditContext.Provider value><Actions /></CanEditContext.Provider>)
    expect(screen.getByPlaceholderText('Action name, e.g. Checkout')).toBeTruthy()
  })

  it('labels a null creator as a deleted user', () => {
    expect(creatorLabel(null)).toBe('Deleted user')
    expect(creatorLabel('owner@example.com')).toBe('owner@example.com')
  })
})
