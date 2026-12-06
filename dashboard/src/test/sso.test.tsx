import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { Project, SsoResponse } from '../api/types'
import { Login } from '../features/auth/Login'
import { SsoSettingsCard } from '../features/settings/Settings'

const originalLocation = window.location

beforeEach(() => {
  Object.defineProperty(window, 'location', {
    configurable: true,
    writable: true,
    value: { hash: '', href: 'http://localhost:3000/' },
  })
})

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  Object.defineProperty(window, 'location', { configurable: true, writable: true, value: originalLocation })
})

const owner: Project = { id: 1, name: 'Store', organization_id: 1, organization_name: 'Org', role: 'owner', timezone: 'Europe/Istanbul', data_region: 'eu' }
const viewer: Project = { ...owner, role: 'viewer' }

const settings: SsoResponse = {
  oidc: {
    enabled: true,
    issuer: 'https://idp.example.com',
    client_id: 'client',
    has_client_secret: true,
    default_role: 'viewer',
    callback_url: 'http://localhost:3000/api/v1/auth/sso/oidc/callback',
  },
  domains: ['example.com'],
  enforced: false,
  scim_base_url: 'http://localhost:3000/scim/v2',
}

describe('SSO sign-in', () => {
  it('starts the flow and navigates to the identity provider', async () => {
    const start = vi.spyOn(api, 'ssoStart').mockResolvedValue({ redirect_url: 'https://idp.example.com/auth?x=1' })
    render(<Login onLogin={() => {}} />)

    fireEvent.click(screen.getByTestId('sso-button'))
    fireEvent.change(screen.getByLabelText('Work email'), { target: { value: 'sso.alice@sso.example.com' } })
    fireEvent.click(screen.getByTestId('sso-continue'))

    await waitFor(() => expect(start).toHaveBeenCalledWith('sso.alice@sso.example.com'))
    await waitFor(() => expect(window.location.href).toBe('https://idp.example.com/auth?x=1'))
  })

  it('renders the catalog message for sso_error on the login route', () => {
    window.location.hash = '#/login?sso_error=email_not_allowed'
    render(<Login onLogin={() => {}} />)
    expect(screen.getByTestId('sso-error').textContent).toContain('does not allow this email address')
  })

  it('points at the SSO button when the password login requires SSO', async () => {
    const start = vi.spyOn(api, 'ssoStart').mockResolvedValue({ redirect_url: 'https://idp.example.com/auth?x=1' })
    vi.spyOn(api, 'login').mockRejectedValue(new ApiError(403, 'Sign in with SSO for your organization', 'auth.sso_required'))
    render(<Login onLogin={() => {}} />)

    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret-password' } })
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByText(/requires SSO/)).toBeTruthy()
    expect(screen.getByLabelText('Work email')).toBeTruthy()
    expect(start).not.toHaveBeenCalled()
  })
})

describe('SSO settings', () => {
  beforeEach(() => {
    vi.spyOn(api, 'scimTokens').mockResolvedValue({ tokens: [] })
  })

  it('is hidden from non-owners', () => {
    const query = vi.spyOn(api, 'ssoSettings')
    render(<SsoSettingsCard project={viewer} />)
    expect(screen.queryByTestId('sso-settings')).toBeNull()
    expect(query).not.toHaveBeenCalled()
  })

  it('saves OIDC without sending an untouched secret', async () => {
    vi.spyOn(api, 'ssoSettings').mockResolvedValue(settings)
    const save = vi.spyOn(api, 'saveSsoOidc').mockResolvedValue(settings)
    render(<SsoSettingsCard project={owner} />)

    expect(await screen.findByTestId('sso-settings')).toBeTruthy()
    expect(screen.getByLabelText('Callback URL')).toHaveProperty('value', settings.oidc!.callback_url)
    fireEvent.click(screen.getByRole('button', { name: 'Save OIDC' }))

    await waitFor(() => expect(save).toHaveBeenCalledWith({
      issuer: 'https://idp.example.com',
      client_id: 'client',
      default_role: 'viewer',
      enabled: true,
    }))
    expect(save.mock.calls[0][0]).not.toHaveProperty('client_secret')
  })

  it('shows the saved values when fresh settings arrive', async () => {
    const updated: SsoResponse = {
      ...settings,
      oidc: { ...settings.oidc!, issuer: 'https://new.example.com' },
      domains: ['new.example.com'],
    }
    vi.spyOn(api, 'ssoSettings').mockResolvedValueOnce(settings).mockResolvedValueOnce(updated)
    vi.spyOn(api, 'saveSsoOidc').mockResolvedValue(updated)
    render(<SsoSettingsCard project={owner} />)

    expect(await screen.findByTestId('sso-settings')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Save OIDC' }))

    await waitFor(() => expect((screen.getByLabelText('Issuer') as HTMLInputElement).value).toBe('https://new.example.com'))
    expect((screen.getByLabelText('Email domains') as HTMLInputElement).value).toBe('new.example.com')
  })
})

describe('SCIM provisioning', () => {
  const token = { id: 7, name: 'Okta', prefix: 'scim_abcdef0', created_at: '2026-01-01T00:00:00Z', last_used_at: null, revoked_at: null }

  beforeEach(() => {
    vi.spyOn(api, 'ssoSettings').mockResolvedValue(settings)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
  })

  it('shows a new token secret once and never renders it in the token list', async () => {
    vi.spyOn(api, 'scimTokens').mockResolvedValueOnce({ tokens: [] }).mockResolvedValue({ tokens: [token] })
    const create = vi.spyOn(api, 'createScimToken').mockResolvedValue({ token, secret: 'scim_once_only_secret' })
    render(<SsoSettingsCard project={owner} />)

    fireEvent.change(await screen.findByLabelText('New token name'), { target: { value: 'Okta' } })
    fireEvent.click(screen.getByRole('button', { name: 'New token' }))

    await waitFor(() => expect(create).toHaveBeenCalledWith('Okta'))
    expect((await screen.findByTestId('scim-secret')).textContent).toContain('scim_once_only_secret')
    expect(screen.getByText(/shown only once/)).toBeTruthy()
    await waitFor(() => expect(screen.getByTestId('scim-token-list').textContent).toContain('Okta'))
    expect(screen.getByTestId('scim-token-list').textContent).not.toContain('scim_once_only_secret')
  })

  it('revokes a token through the API', async () => {
    vi.spyOn(api, 'scimTokens').mockResolvedValue({ tokens: [token] })
    const revoke = vi.spyOn(api, 'revokeScimToken').mockResolvedValue(undefined)
    render(<SsoSettingsCard project={owner} />)

    fireEvent.click(await screen.findByRole('button', { name: 'Revoke Okta' }))
    await waitFor(() => expect(revoke).toHaveBeenCalledWith(token.id))
  })
})
