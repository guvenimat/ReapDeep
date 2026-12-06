import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import type { Project, ProjectDetail } from '../api/types'
import { DataRetentionSetting } from '../features/settings/Settings'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

const project: Project = { id: 1, name: 'Store', organization_id: 1, organization_name: 'Org', role: 'owner', timezone: 'Europe/Istanbul', data_region: 'eu' }

describe('data retention', () => {
  it('shows the current retention value', () => {
    render(<DataRetentionSetting project={project} current={90} />)
    expect((screen.getByLabelText('Data retention') as HTMLSelectElement).value).toBe('90')
    expect(screen.getByText('Events older than this are deleted once a day. Shortening the period permanently deletes older data.')).toBeTruthy()
  })

  it('shows no save button and a read-only value to non-owners', () => {
    render(<DataRetentionSetting project={{ ...project, role: 'editor' }} current={365} />)
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull()
    expect((screen.getByLabelText('Data retention') as HTMLSelectElement).disabled).toBe(true)
  })

  it('asks for the project name before shortening the period', async () => {
    const setDataRetention = vi.spyOn(api, 'setDataRetention').mockResolvedValue({} as ProjectDetail)
    const prompt = vi.spyOn(window, 'prompt').mockReturnValue('wrong name')
    render(<DataRetentionSetting project={project} current={365} />)

    fireEvent.change(screen.getByLabelText('Data retention'), { target: { value: '30' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(prompt).toHaveBeenCalled()
    expect(setDataRetention).not.toHaveBeenCalled()

    prompt.mockReturnValue('Store')
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(setDataRetention).toHaveBeenCalledWith(30, 'Store'))
  })
})
