import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../api/client'
import type { Project, SsoResponse, SsoSamlConfig } from '../api/types'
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

const samlServiceProvider = {
  entity_id: 'http://localhost:3000/api/v1/auth/sso/saml/metadata',
  acs_url: 'http://localhost:3000/api/v1/auth/sso/saml/acs',
  metadata_url: 'http://localhost:3000/api/v1/auth/sso/saml/metadata',
}

const settings: SsoResponse = {
  oidc: {
    enabled: true,
    issuer: 'https://idp.example.com',
    client_id: 'client',
    has_client_secret: true,
    default_role: 'viewer',
    callback_url: 'http://localhost:3000/api/v1/auth/sso/oidc/callback',
  },
  saml: null,
  saml_service_provider: samlServiceProvider,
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

  it('switches between the OIDC and SAML forms', async () => {
    vi.spyOn(api, 'ssoSettings').mockResolvedValue(settings)
    render(<SsoSettingsCard project={owner} />)

    expect(await screen.findByLabelText('Issuer')).toBeTruthy()
    expect(screen.queryByLabelText('IdP entity ID')).toBeNull()
    fireEvent.click(screen.getByTestId('sso-protocol-saml'))
    expect(screen.getByLabelText('IdP entity ID')).toBeTruthy()
    expect((screen.getByTestId('sso-saml-sp-entity-id') as HTMLInputElement).value).toBe(samlServiceProvider.entity_id)
    expect((screen.getByTestId('sso-saml-acs-url') as HTMLInputElement).value).toBe(samlServiceProvider.acs_url)
    expect((screen.getByTestId('sso-saml-metadata-url') as HTMLInputElement).value).toBe(samlServiceProvider.metadata_url)
    expect(screen.queryByLabelText('Issuer')).toBeNull()
    fireEvent.click(screen.getByTestId('sso-protocol-oidc'))
    expect(screen.getByLabelText('Issuer')).toBeTruthy()
  })

  it('sends the SAML form body and renders the read-only SP values', async () => {
    const saml: SsoSamlConfig = {
      enabled: true,
      idp_entity_id: 'https://idp.example.com/saml',
      idp_sso_url: 'https://idp.example.com/sso',
      certificate_subject: 'CN=idp.example.com',
      certificate_not_after: '2027-01-01T00:00:00Z',
      default_role: 'viewer',
      sp_entity_id: 'http://localhost:3000/api/v1/auth/sso/saml/metadata',
      acs_url: 'http://localhost:3000/api/v1/auth/sso/saml/acs',
      metadata_url: 'http://localhost:3000/api/v1/auth/sso/saml/metadata',
    }
    const samlSettings: SsoResponse = { ...settings, oidc: null, saml }
    vi.spyOn(api, 'ssoSettings').mockResolvedValue(samlSettings)
    const save = vi.spyOn(api, 'saveSsoSaml').mockResolvedValue(samlSettings)
    render(<SsoSettingsCard project={owner} />)

    expect((await screen.findByTestId('sso-saml-sp-entity-id') as HTMLInputElement).value).toBe(saml.sp_entity_id)
    expect((screen.getByTestId('sso-saml-acs-url') as HTMLInputElement).value).toBe(saml.acs_url)
    expect((screen.getByTestId('sso-saml-metadata-url') as HTMLInputElement).value).toBe(saml.metadata_url)
    expect(screen.getByTestId('sso-saml-certificate').textContent).toContain('CN=idp.example.com')
    const certificate = '-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----'
    fireEvent.change(screen.getByLabelText('IdP certificate'), { target: { value: certificate } })
    fireEvent.click(screen.getByRole('button', { name: 'Save SAML' }))

    await waitFor(() => expect(save).toHaveBeenCalledWith({
      idp_entity_id: saml.idp_entity_id,
      idp_sso_url: saml.idp_sso_url,
      idp_certificate: certificate,
      default_role: 'viewer',
      enabled: true,
    }))
  })

  it('shows the other-protocol conflict from the API', async () => {
    const saml: SsoSamlConfig = {
      enabled: false,
      idp_entity_id: 'https://idp.example.com/saml',
      idp_sso_url: 'https://idp.example.com/sso',
      certificate_subject: null,
      certificate_not_after: null,
      default_role: 'viewer',
      sp_entity_id: 'http://localhost:3000/api/v1/auth/sso/saml/metadata',
      acs_url: 'http://localhost:3000/api/v1/auth/sso/saml/acs',
      metadata_url: 'http://localhost:3000/api/v1/auth/sso/saml/metadata',
    }
    vi.spyOn(api, 'ssoSettings').mockResolvedValue({ ...settings, saml })
    vi.spyOn(api, 'saveSsoSaml').mockRejectedValue(new ApiError(409, 'The other SSO protocol is already enabled; disable it before enabling this one', 'sso.other_protocol_enabled'))
    render(<SsoSettingsCard project={owner} />)

    fireEvent.click(await screen.findByTestId('sso-protocol-saml'))
    fireEvent.click(screen.getByRole('button', { name: 'Save SAML' }))
    expect(await screen.findByText(/other SSO protocol is already enabled/)).toBeTruthy()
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
