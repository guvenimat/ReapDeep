import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { api } from '../api/client'
import type { Me, Project, ProjectDetail } from '../api/types'
import { Sidebar } from '../app/Sidebar'
import { Status } from '../components/ui'
import { ProjectInfo } from '../features/settings/Settings'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

const euProject: Project = { id: 1, name: 'Store', organization_id: 1, organization_name: 'Org', role: 'owner', timezone: 'Europe/Istanbul', data_region: 'eu' }
const usProject: Project = { ...euProject, id: 2, name: 'Store', data_region: 'us' }
const me: Me = { user: { id: 1, email: 'owner@example.com', name: 'Owner' }, projects: [euProject, usProject], current_region: 'eu' }

const detail: ProjectDetail = {
  id: 1, name: 'Store', organization_id: 1, organization_name: 'Org', timezone: 'Europe/Istanbul', public_key: 'pk_test', created_at: '2026-01-01T00:00:00Z',
  anonymize_ip: true, sensitive_data_scan: true, ingest_events_per_second: null, retention_days: 365, data_region: 'eu', ingest_url: 'http://localhost:8000',
}

describe('data regions', () => {
  it('marks a project from another region in the project switcher', () => {
    render(<Sidebar me={me} project={euProject} active="trends" status="ok" onNavigate={() => {}} onProjectChange={() => {}} onLogout={() => {}} />)
    expect(screen.getByRole('option', { name: 'Store' })?.textContent).toBe('Store')
    expect(screen.getByRole('option', { name: 'Store (US)' })).toBeTruthy()
  })

  it('replaces a generic error with the regional dashboard link', () => {
    render(
      <Status state={{ loading: false, error: 'wrong region', errorStatus: 421, region: 'us', dashboardUrl: 'https://us.app.reapdeep.test' }}>
        <p>chart</p>
      </Status>,
    )
    const alert = screen.getByRole('alert')
    expect(alert.textContent).toContain('This project\'s data is stored in the US region.')
    expect(screen.getByRole('link', { name: 'https://us.app.reapdeep.test' }).getAttribute('href')).toBe('https://us.app.reapdeep.test')
  })

  it('toggles the sensitive data check from the project settings', async () => {
    vi.spyOn(api, 'project').mockResolvedValue(detail)
    const update = vi.spyOn(api, 'updateProject').mockResolvedValue({ ...detail, sensitive_data_scan: false })
    render(<ProjectInfo project={euProject} currentRegion="eu" onAccessChanged={() => {}} />)

    fireEvent.click(await screen.findByLabelText(/Warn when incoming event or person property values/))
    await waitFor(() => expect(update).toHaveBeenCalledWith({ sensitive_data_scan: false }))
  })

  it('shows the fixed region and sends the chosen region when creating a project', async () => {
    vi.spyOn(api, 'project').mockResolvedValue(detail)
    const createProject = vi.spyOn(api, 'createProject').mockResolvedValue({ ...detail, id: 2, data_region: 'us' })
    render(<ProjectInfo project={euProject} currentRegion="eu" onAccessChanged={() => {}} />)

    expect((await screen.findByTestId('data-region')).textContent).toContain('EU — fixed when the project was created')

    fireEvent.change(screen.getByLabelText('Project name'), { target: { value: 'Warehouse' } })
    fireEvent.change(screen.getByLabelText('Data region'), { target: { value: 'us' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create project' }))

    await waitFor(() => expect(createProject).toHaveBeenCalledWith('Warehouse', 'Europe/Istanbul', 'us'))
  })
})
