import { useState, type FormEvent } from 'react'
import { api, ApiError } from '../../api/client'
import type { CurrencyRate, CurrencySettings, KeyScope, Me, Member, Project, Role, MemberLink, SsoResponse } from '../../api/types'
import { Icon } from '../../components/icons'
import { Badge, Card, FormMessage, IconButton, Status } from '../../components/ui'
import { creatorLabel, dateTime, initials, num } from '../../lib/format'
import { useAction, useQuery } from '../../lib/hooks'
import { AiSettingsCard } from '../ai/AiAccess'
import { AutocaptureCard } from './Autocapture'
import { ReplayCard } from './Replay'

const ROLES: Role[] = ['owner', 'admin', 'editor', 'viewer']

export function Settings({ me, project, onAccessChanged }: { me: Me; project: Project; onAccessChanged: () => void }) {
  const canManage = project.role === 'owner' || project.role === 'admin'
  return (
    <div className="settings">
      <ProjectInfo project={project} currentRegion={me.current_region} onAccessChanged={onAccessChanged} />
      <SsoSettingsCard project={project} />
      <AutocaptureCard project={project} canManage={canManage} />
      <ReplayCard project={project} canManage={canManage} />
      <CurrencyCard canManage={canManage} />
      <AiSettingsCard canManage={project.role === 'owner' || project.role === 'admin'} />
      <Members me={me} project={project} canManage={canManage} onAccessChanged={onAccessChanged} />
      {canManage && <ApiKeys />}
      <Account />
      <DeleteAccountCard onDeleted={onAccessChanged} />
    </div>
  )
}

export function ProjectInfo({ project, currentRegion, onAccessChanged }: { project: Project; currentRegion: string; onAccessChanged: () => void }) {
  const [version, setVersion] = useState(0)
  const detail = useQuery((signal) => api.project(signal), [project.id, version])
  const action = useAction()
  const [name, setName] = useState('')
  const [timezone, setTimezone] = useState('Europe/Istanbul')
  const [dataRegion, setDataRegion] = useState(currentRegion)
  const [created, setCreated] = useState<string>()
  const [copied, setCopied] = useState(false)
  const [secretCopied, setSecretCopied] = useState(false)
  const secretAction = useAction()
  const privacyAction = useAction()
  const deleteAction = useAction()
  const isOwner = project.role === 'owner'
  const canManage = isOwner || project.role === 'admin'

  const create = async (e: FormEvent) => {
    e.preventDefault()
    await action.run(async () => {
      const res = await api.createProject(name, timezone, dataRegion)
      setCreated(res.name)
      setName('')
      onAccessChanged()
    })
  }
  const copy = (key: string) => navigator.clipboard?.writeText(key).then(() => setCopied(true))
  const secret = detail.data?.recommendation_secret
  const rotateSecret = async () => {
    if (secret && !window.confirm('Rotate the recommendation secret? Signatures made with the current secret stop working at once.')) return
    if (await secretAction.run(() => api.rotateRecommendationSecret())) {
      setSecretCopied(false)
      setVersion((v) => v + 1)
    }
  }
  const setAnonymizeIp = async (anonymize: boolean) => {
    if (await privacyAction.run(() => api.updateProject({ anonymize_ip: anonymize }))) setVersion((v) => v + 1)
  }
  const setSensitiveDataScan = async (enabled: boolean) => {
    if (await privacyAction.run(() => api.updateProject({ sensitive_data_scan: enabled }))) setVersion((v) => v + 1)
  }
  const removeProject = async () => {
    const typed = window.prompt(`Delete "${project.name}" with all of its events, persons, insights, flags and keys? This cannot be undone. Type the project name to confirm.`)
    if (typed === null) return
    if (await deleteAction.run(() => api.deleteProject(typed))) window.location.reload()
  }
  const limit = detail.data?.ingest_events_per_second
  const limitText = limit === 0 ? 'Unlimited' : limit ? `${num(limit)} events/s` : 'Server default'

  return (
    <Card title={<><Icon name="settings" />Project</>} meta="The public key goes into the JS SDK and the ingestion API; it is safe to ship in web pages. The recommendation secret stays on your server: it signs personalized recommendation requests">
      <Status state={detail}>
        {detail.data && (
          <dl className="project-facts" data-testid="project-info">
            <div><dt>Name</dt><dd className="strong">{detail.data.name}</dd></div>
            <div><dt>Project ID</dt><dd className="mono">{detail.data.id}</dd></div>
            <div><dt>Timezone</dt><dd>{detail.data.timezone}</dd></div>
            <div>
              <dt>Public key</dt>
              <dd className="row">
                <code className="mono">{detail.data.public_key}</code>
                <button type="button" onClick={() => copy(detail.data!.public_key)}><Icon name="copy" />{copied ? 'Copied' : 'Copy'}</button>
              </dd>
            </div>
            <div className="full" data-field="ip-privacy">
              <dt>Ingestion</dt>
              <dd className="ingestion-facts">
                <span>Limit: <span className="strong" data-field="ingestion-limit">{limitText}</span></span>
                {canManage
                  ? <label className="switch">
                      <input type="checkbox" checked={detail.data.anonymize_ip} disabled={privacyAction.busy}
                        onChange={(e) => void setAnonymizeIp(e.target.checked)} />
                      <span className="switch-track" aria-hidden />
                      Anonymize visitor IP addresses before storing (IPv4 keeps the first three parts, IPv6 the first 48 bits)
                    </label>
                  : <span>Visitor IP addresses: {detail.data.anonymize_ip ? 'anonymized before storing' : 'stored in full'}</span>}
              </dd>
            </div>
            <div className="full" data-testid="sensitive-data-scan">
              <dt>Sensitive data check</dt>
              <dd className="ingestion-facts">
                {canManage
                  ? <label className="switch">
                      <input type="checkbox" checked={detail.data.sensitive_data_scan} disabled={privacyAction.busy}
                        onChange={(e) => void setSensitiveDataScan(e.target.checked)} />
                      <span className="switch-track" aria-hidden />
                      Warn when incoming event or person property values look like e-mail addresses, phone numbers, national ids or card numbers
                    </label>
                  : <span>Sensitive data check: {detail.data.sensitive_data_scan ? 'on' : 'off'}</span>}
              </dd>
            </div>
            <div className="full" data-testid="data-region">
              <dt>Data region</dt>
              <dd>{detail.data.data_region.toUpperCase()} — fixed when the project was created</dd>
            </div>
            <div className="full" data-testid="data-retention">
              <dt>Data retention</dt>
              <dd><DataRetentionSetting key={detail.data.retention_days} project={project} current={detail.data.retention_days} onSaved={() => setVersion((v) => v + 1)} /></dd>
            </div>
            {canManage && (
              <div className="full" data-testid="recommendation-secret">
                <dt>Recommendation secret</dt>
                <dd className="row">
                  {secret
                    ? <><code className="mono">{`${secret.slice(0, 4)}…${secret.slice(-4)}`}</code>
                        <button type="button" onClick={() => navigator.clipboard?.writeText(secret).then(() => setSecretCopied(true))}><Icon name="copy" />{secretCopied ? 'Copied' : 'Copy'}</button></>
                    : <span className="muted">Not set</span>}
                  <button type="button" onClick={() => void rotateSecret()} disabled={secretAction.busy}>{secret ? 'Rotate' : 'Generate'}</button>
                </dd>
              </div>
            )}
          </dl>
        )}
        <FormMessage error={secretAction.error ?? privacyAction.error} />
      </Status>
      {isOwner && (
        <form className="inline-form" onSubmit={create} data-testid="create-project">
          <div className="editor-title">New project in {project.organization_name}</div>
          <div className="row">
            <input required maxLength={100} placeholder="Project name, e.g. Mobile app" value={name} onChange={(e) => setName(e.target.value)} aria-label="Project name" />
            <input required maxLength={64} placeholder="Timezone" value={timezone} onChange={(e) => setTimezone(e.target.value)} aria-label="Timezone" />
            <label className="field" htmlFor="project-data-region">
              <span>Data region</span>
              <select id="project-data-region" value={dataRegion} onChange={(e) => setDataRegion(e.target.value)}>
                <option value="eu">EU</option>
                <option value="us">US</option>
              </select>
            </label>
            <button type="submit" className="primary" disabled={action.busy}><Icon name="plus" />Create project</button>
          </div>
          <FormMessage error={action.error} success={created ? `Project "${created}" created. Switch to it from the project menu.` : undefined} />
        </form>
      )}
      {isOwner && (
        <div className="danger-row">
          <div className="danger-text">
            <span className="strong">Delete this project</span>
            <span className="muted small">Removes its settings, keys, insights, flags and catalog at once, and its events and persons from StarRocks a few minutes later. The last project of an organization cannot be deleted.</span>
          </div>
          <button type="button" className="danger" onClick={removeProject} disabled={deleteAction.busy}><Icon name="trash" />Delete project</button>
          <FormMessage error={deleteAction.error} />
        </div>
      )}
    </Card>
  )
}

const DATA_RETENTION_DAYS = [30, 90, 180, 365]

export function DataRetentionSetting({ project, current, onSaved }: { project: Project; current: number; onSaved?: () => void }) {
  const [days, setDays] = useState(current)
  const action = useAction()
  const canChange = project.role === 'owner'

  const save = async () => {
    if (!canChange) return
    let confirm: string | undefined
    if (days < current) {
      const typed = window.prompt(`Shorten data retention to ${days} days for "${project.name}"? Events older than ${days} days are permanently deleted. Type the project name to confirm.`)
      if (typed === null) return
      if (typed.trim() !== project.name) {
        action.setError('Type the project name to confirm shortening the data retention period.')
        return
      }
      confirm = typed
    }
    if (await action.run(() => api.setDataRetention(days, confirm))) onSaved?.()
  }

  return (
    <div className="settings-form">
      <label className="field" htmlFor="data-retention-days">
        <span>Data retention</span>
        <select id="data-retention-days" value={days} disabled={!canChange} onChange={(e) => setDays(Number(e.target.value))}>
          {DATA_RETENTION_DAYS.map((d) => <option key={d} value={d}>{d} days</option>)}
        </select>
      </label>
      {canChange && <div><button type="button" className="primary" onClick={() => void save()} disabled={action.busy}>Save</button></div>}
      <span className="editor-hint">Events older than this are deleted once a day. Shortening the period permanently deletes older data.</span>
      <FormMessage error={action.error} />
    </div>
  )
}

function CurrencyCard({ canManage }: { canManage: boolean }) {
  const [version, setVersion] = useState(0)
  const currency = useQuery((signal) => api.currency(signal), [version])

  return (
    <Card title={<><Icon name="settings" />Currency</>} meta="RFM monetary values and experiment revenue convert to the project base currency">
      <Status state={currency}>
        {currency.data && <CurrencyForm initial={currency.data} canManage={canManage} onSaved={() => setVersion((v) => v + 1)} />}
      </Status>
    </Card>
  )
}

function CurrencyForm({ initial, canManage, onSaved }: { initial: CurrencySettings; canManage: boolean; onSaved: () => void }) {
  const [base, setBase] = useState(initial.base_currency ?? '')
  const [rates, setRates] = useState<CurrencyRate[]>(initial.rates)
  const action = useAction()

  const update = (index: number, patch: Partial<CurrencyRate>) =>
    setRates((current) => current.map((r, i) => (i === index ? { ...r, ...patch } : r)))
  const remove = (index: number) => setRates((current) => current.filter((_, i) => i !== index))
  const save = async () => {
    await action.run(async () => {
      const saved = await api.updateCurrency({
        base_currency: base.trim() ? base.trim().toUpperCase() : null,
        rates: rates.map((r) => ({ currency: r.currency.trim().toUpperCase(), rate: r.rate })),
      })
      setBase(saved.base_currency ?? '')
      setRates(saved.rates)
      onSaved()
    })
  }

  return (
    <div className="settings-form" data-testid="currency-settings">
      <label className="field" htmlFor="currency-base">
        <span>Base currency</span>
        <input id="currency-base" maxLength={3} placeholder="EUR (empty = no conversion)" value={base} disabled={!canManage}
          onChange={(e) => setBase(e.target.value)} aria-label="Base currency" />
      </label>
      <div className="editor-title">Rates</div>
      {rates.map((r, i) => (
        <div className="row" key={i}>
          <label className="field" htmlFor={`currency-code-${i}`}>
            <span>Currency</span>
            <input id={`currency-code-${i}`} maxLength={3} placeholder="USD" value={r.currency} disabled={!canManage}
              onChange={(e) => update(i, { currency: e.target.value })} aria-label={`Rate ${i + 1} currency`} />
          </label>
          <label className="field" htmlFor={`currency-rate-${i}`}>
            <span>Rate</span>
            <input id={`currency-rate-${i}`} type="number" min={0} step="any" placeholder="0.9" value={r.rate} disabled={!canManage}
              onChange={(e) => update(i, { rate: Number(e.target.value) })} aria-label={`Rate ${i + 1} value`} />
          </label>
          {canManage && <IconButton icon="close" label={`Remove rate ${i + 1}`} onClick={() => remove(i)} />}
        </div>
      ))}
      {rates.length === 0 && <span className="muted small">No rates yet.</span>}
      {canManage && (
        <div className="row">
          <button type="button" onClick={() => setRates((current) => [...current, { currency: '', rate: 1 }])}><Icon name="plus" />Add rate</button>
          <button type="button" className="primary" onClick={() => void save()} disabled={action.busy}>Save currency</button>
        </div>
      )}
      <p className="editor-hint">1 unit of the currency = rate × base currency. Purchases in currencies without a rate count as 0 revenue.</p>
      <FormMessage error={action.error} />
    </div>
  )
}

function Account() {
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [confirm, setConfirm] = useState('')
  const [done, setDone] = useState(false)
  const action = useAction()

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setDone(false)
    if (next !== confirm) {
      action.setError('The new passwords do not match')
      return
    }
    if (await action.run(() => api.changePassword(current, next))) {
      setCurrent('')
      setNext('')
      setConfirm('')
      setDone(true)
    }
  }

  return (
    <Card title={<><Icon name="lock" />Change password</>} meta="Signs out your other sessions">
      <form className="settings-form" onSubmit={submit} data-testid="settings-account">
        <label className="field"><span>Current password</span>
          <input type="password" autoComplete="current-password" required value={current} onChange={(e) => setCurrent(e.target.value)} name="current" />
        </label>
        <div className="field-pair">
          <label className="field"><span>New password</span>
            <input type="password" autoComplete="new-password" required minLength={8} value={next} onChange={(e) => setNext(e.target.value)} name="next" placeholder="At least 8 characters" />
          </label>
          <label className="field"><span>Repeat new password</span>
            <input type="password" autoComplete="new-password" required minLength={8} value={confirm} onChange={(e) => setConfirm(e.target.value)} name="confirm" />
          </label>
        </div>
        <FormMessage error={action.error} success={done ? 'Password changed.' : undefined} />
        <div><button type="submit" className="primary" disabled={action.busy}>Change password</button></div>
      </form>
    </Card>
  )
}

function DeleteAccountCard({ onDeleted }: { onDeleted: () => void }) {
  const [password, setPassword] = useState('')
  const [email, setEmail] = useState('')
  const [deleteOrganizations, setDeleteOrganizations] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [errorCode, setErrorCode] = useState<string>()
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!window.confirm('Delete your account permanently? This cannot be undone.')) return
    setBusy(true)
    setError(undefined)
    setErrorCode(undefined)
    try {
      const result = await api.deleteAccount({ password, confirm_email: email, delete_organizations: deleteOrganizations })
      if (result.api_keys_created > 0)
        window.alert(`${result.api_keys_created} API key${result.api_keys_created === 1 ? '' : 's'} you created remain active; revoke them separately.`)
      onDeleted()
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
      setErrorCode(err instanceof ApiError ? err.code : undefined)
    } finally {
      setBusy(false)
    }
  }
  return (
    <Card testId="delete-account" title={<><Icon name="trash" />Delete account</>} meta="Permanently deletes your account, sessions and memberships">
      <form className="settings-form" onSubmit={submit}>
        <p className="editor-hint">Content created in projects stays and shows “Deleted user”. API keys you created stay valid; revoke them separately.</p>
        <label className="field" htmlFor="delete-account-email"><span>Email</span>
          <input id="delete-account-email" type="email" required value={email} onChange={(e) => setEmail(e.target.value)} autoComplete="username" />
        </label>
        <label className="field" htmlFor="delete-account-password"><span>Current password</span>
          <input id="delete-account-password" type="password" required value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" />
        </label>
        {errorCode === 'account.sole_member_organizations' && (
          <label className="inline">
            <input type="checkbox" checked={deleteOrganizations} onChange={(e) => setDeleteOrganizations(e.target.checked)} />
            Delete the organizations where you are the only member
          </label>
        )}
        <FormMessage error={error} />
        <div><button type="submit" className="danger" disabled={busy} data-testid="delete-account-submit"><Icon name="trash" />Delete account</button></div>
      </form>
    </Card>
  )
}

function Members({ me, project, canManage, onAccessChanged }: { me: Me; project: Project; canManage: boolean; onAccessChanged: () => void }) {
  const [version, setVersion] = useState(0)
  const list = useQuery((signal) => api.members(signal), [version])
  const action = useAction()
  const [form, setForm] = useState({ email: '', name: '', password: '', role: 'editor' as Role })
  const isOwner = project.role === 'owner'
  const assignable = ROLES.filter((r) => isOwner || r !== 'owner')
  const orgProjects = me.projects.filter((p) => p.organization_id === project.organization_id)
  const refresh = (self: boolean) => {
    setVersion((v) => v + 1)
    if (self) onAccessChanged()
  }

  const add = async (e: FormEvent) => {
    e.preventDefault()
    setNotice(undefined)
    let added: Member | undefined
    if (await action.run(async () => { added = await api.addMember({ ...form, name: form.name || undefined, password: form.password || undefined }) }) && added) {
      setNotice(added.invite_link ? `${added.email} was added; share the invite link below` : added.pending ? `Invitation sent to ${added.email}` : `${added.email} was added`)
      if (added.invite_link) setShared({ email: added.email, purpose: 'invite', link: added.invite_link })
      setForm({ email: '', name: '', password: '', role: 'editor' })
    }
    refresh(false)
  }
  const [notice, setNotice] = useState<string>()
  const [shared, setShared] = useState<Omit<MemberLink, 'expires_at'> & { email: string; expires_at?: string }>()
  const [copied, setCopied] = useState(false)
  const makeLink = (m: Member) => action.run(() => api.memberLink(m.user_id).then((l) => { setCopied(false); setShared({ ...l, email: m.email }) }))
  const resend = (m: Member) => action.run(() => api.resendInvite(m.user_id).then(() => setNotice(`Invitation sent again to ${m.email}`)))
  const changeRole = (userId: number, role: Role) => action.run(() => api.updateMember(userId, { role }).then(() => refresh(userId === me.user.id)))
  const changeAccess = (userId: number, allProjects: boolean, projectIds?: number[]) =>
    action.run(() => api.updateMember(userId, { all_projects: allProjects, ...(allProjects ? {} : { project_ids: projectIds }) }).then(() => refresh(userId === me.user.id)))
  const remove = (userId: number, email: string) => {
    const self = userId === me.user.id
    if (!window.confirm(self ? `Leave ${project.organization_name}?` : `Remove ${email} from ${project.organization_name}?`)) return
    void action.run(() => api.removeMember(userId).then(() => refresh(self)))
  }

  return (
    <Card title={<><Icon name="users" />Members of {project.organization_name}</>} meta="Owners and admins see every project; editors and viewers see the projects they are given">
      <Status state={list}>
        <div className="table-wrap">
          <table data-testid="members-table">
            <thead><tr><th>Member</th><th>Role</th><th>Added</th><th><span className="sr-only">Actions</span></th></tr></thead>
            <tbody>
              {list.data?.members.map((m) => {
                const editable = canManage && (isOwner || m.role !== 'owner')
                const self = m.user_id === me.user.id
                return (
                  <tr key={m.user_id}>
                    <td>
                      <div className="person-cell">
                        <span className="avatar sm" aria-hidden>{initials(m.name || m.email)}</span>
                        <div>
                          <div className="strong">{m.name || m.email.split('@')[0]}{self && <span className="muted small"> (you)</span>}</div>
                          <div className="muted small">{m.email}{m.pending && <> · <Badge tone="accent">Invited</Badge></>}</div>
                        </div>
                      </div>
                    </td>
                    <td>
                      {editable ? (
                        <select value={m.role} onChange={(e) => changeRole(m.user_id, e.target.value as Role)} aria-label={`Role of ${m.email}`} disabled={action.busy}>
                          {assignable.map((r) => <option key={r} value={r}>{r}</option>)}
                        </select>
                      ) : <Badge tone={m.role === 'owner' ? 'accent' : undefined}>{m.role}</Badge>}
                      {m.role !== 'owner' && m.role !== 'admin' && (editable ? (
                        <div className="access-control">
                          <label className="inline">
                            <input type="checkbox" checked={m.all_projects} disabled={action.busy}
                              onChange={(e) => void changeAccess(m.user_id, e.target.checked, e.target.checked ? undefined : (m.project_ids.length ? m.project_ids : [project.id]))} />
                            All projects
                          </label>
                          {!m.all_projects && (
                            <select multiple size={Math.min(4, Math.max(1, orgProjects.length))} value={m.project_ids.map(String)} disabled={action.busy}
                              onChange={(e) => void changeAccess(m.user_id, false, [...e.target.selectedOptions].map((o) => Number(o.value)))} aria-label={`Projects of ${m.email}`}>
                              {orgProjects.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                            </select>
                          )}
                        </div>
                      ) : <div className="muted small">{m.all_projects ? 'All projects' : `${m.project_ids.length} project${m.project_ids.length === 1 ? '' : 's'}`}</div>)}
                    </td>
                    <td className="nowrap tabular muted">{dateTime(m.created_at)}</td>
                    <td className="num">
                      {canManage && m.pending && (
                        <button className="link resend-invite" data-email={m.email} onClick={() => resend(m)} disabled={action.busy}>Resend invitation</button>
                      )}
                      {editable && !self && (
                        <button className="link member-link" data-email={m.email} onClick={() => makeLink(m)} disabled={action.busy}>
                          {m.pending ? 'Invite link' : 'Reset link'}
                        </button>
                      )}
                      {(editable || self) && (
                        <button className="link danger-link" onClick={() => remove(m.user_id, m.email)} disabled={action.busy}>
                          {self ? 'Leave' : 'Remove'}
                        </button>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </Status>
      <div data-testid="members-message"><FormMessage error={action.error} success={action.error ? undefined : notice} /></div>
      {shared && (
        <div className="share-link" data-share-purpose={shared.purpose}>
          <div className="muted small">
            {shared.purpose === 'invite' ? `Invite link for ${shared.email}` : `Password reset link for ${shared.email}`}: single use, {shared.expires_at ? `valid until ${dateTime(shared.expires_at)}` : 'valid for 7 days'}.
            Send it over a channel you trust; anyone with the link can {shared.purpose === 'invite' ? 'join as this member' : "set this member's password"}.
          </div>
          <div className="row">
            <input readOnly value={shared.link} aria-label="Share link" onFocus={(e) => e.target.select()} />
            <button type="button" onClick={() => void navigator.clipboard?.writeText(shared.link).then(() => setCopied(true))}><Icon name="copy" />{copied ? 'Copied' : 'Copy'}</button>
            <button type="button" className="icon-button" aria-label="Close" onClick={() => setShared(undefined)}><Icon name="close" /></button>
          </div>
        </div>
      )}
      {canManage && (
        <form className="inline-form" onSubmit={add} data-testid="add-member">
          <div className="editor-title">Invite a member</div>
          <div className="row">
            <input type="email" required placeholder="Email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} aria-label="Email" />
            <input placeholder="Name (optional)" value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} aria-label="Name" />
            <input type="password" autoComplete="new-password" placeholder="Password (optional, else an invite)" value={form.password}
              onChange={(e) => setForm({ ...form, password: e.target.value })} aria-label="Temporary password" />
            <select value={form.role} onChange={(e) => setForm({ ...form, role: e.target.value as Role })} aria-label="Role">
              {assignable.map((r) => <option key={r} value={r}>{r}</option>)}
            </select>
            <button type="submit" className="primary" disabled={action.busy}><Icon name="plus" />Add member</button>
          </div>
        </form>
      )}
    </Card>
  )
}

function ApiKeys() {
  const [version, setVersion] = useState(0)
  const list = useQuery((signal) => api.apiKeys(signal), [version])
  const action = useAction()
  const [name, setName] = useState('')
  const [scope, setScope] = useState<KeyScope>('read')
  const [created, setCreated] = useState<{ name: string; key: string }>()
  const [copied, setCopied] = useState(false)

  const create = async (e: FormEvent) => {
    e.preventDefault()
    await action.run(async () => {
      const res = await api.createApiKey(name, scope)
      setCreated({ name: res.api_key.name, key: res.key })
      setCopied(false)
      setName('')
      setVersion((v) => v + 1)
    })
  }
  const revoke = (id: number, keyName: string) => {
    if (!window.confirm(`Revoke "${keyName}"? Scripts using it stop working immediately.`)) return
    void action.run(() => api.revokeApiKey(id).then(() => setVersion((v) => v + 1)))
  }
  const copy = (key: string) => navigator.clipboard?.writeText(key).then(() => setCopied(true))

  return (
    <Card title={<><Icon name="key" />API keys</>} meta={<>Read keys query analytics; catalog keys only sync products · <span className="mono">Authorization: Bearer …</span></>}>
      {created && (
        <div className="new-key" role="status" data-testid="new-api-key">
          <div className="small">New key <span className="strong">{created.name}</span>. Copy it now; it is not shown again.</div>
          <div className="row">
            <code className="mono">{created.key}</code>
            <button type="button" onClick={() => copy(created.key)}><Icon name="copy" />{copied ? 'Copied' : 'Copy'}</button>
            <button type="button" className="icon-button" onClick={() => setCreated(undefined)} aria-label="Dismiss"><Icon name="close" /></button>
          </div>
        </div>
      )}
      <Status state={list} empty={list.data?.api_keys.length === 0} emptyTitle="No API keys yet" emptyText="Create a read-only key for scripts and reporting tools.">
        <div className="table-wrap">
          <table data-testid="api-keys-table">
            <thead><tr><th>Name</th><th>Key</th><th>Scope</th><th>Created</th><th>By</th><th>Status</th><th><span className="sr-only">Actions</span></th></tr></thead>
            <tbody>
              {list.data?.api_keys.map((k) => (
                <tr key={k.id} className={k.revoked_at ? 'revoked' : undefined}>
                  <td className="strong">{k.name}</td>
                  <td className="mono">{k.prefix}…</td>
                  <td>{k.scope === 'catalog_write' ? <Badge tone="accent">Catalog write</Badge> : k.scope === 'server' ? <Badge tone="accent">Server</Badge> : <Badge>Read</Badge>}</td>
                  <td className="nowrap tabular muted">{dateTime(k.created_at)}</td>
                  <td className="muted">{creatorLabel(k.created_by)}</td>
                  <td className="nowrap">{k.revoked_at ? <Badge tone="muted">Revoked {dateTime(k.revoked_at)}</Badge> : <Badge tone="good">Active</Badge>}</td>
                  <td className="num">
                    {!k.revoked_at && <button className="link danger-link" onClick={() => revoke(k.id, k.name)} disabled={action.busy}>Revoke</button>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Status>
      <FormMessage error={action.error} />
      <form className="inline-form" onSubmit={create} data-testid="create-api-key">
        <div className="row">
          <input required maxLength={100} placeholder="Key name, e.g. reporting script" value={name} onChange={(e) => setName(e.target.value)} aria-label="Key name" />
          <select value={scope} onChange={(e) => setScope(e.target.value as KeyScope)} aria-label="Key scope">
            <option value="read">Read analytics</option>
            <option value="catalog_write">Write catalog</option>
            <option value="server">Server (import events, evaluate flags)</option>
          </select>
          <button type="submit" className="primary" disabled={action.busy}><Icon name="plus" />Create key</button>
        </div>
      </form>
    </Card>
  )
}

export function SsoSettingsCard({ project }: { project: Project }) {
  if (project.role !== 'owner') return null
  return <OwnerSsoCard project={project} />
}

function OwnerSsoCard({ project }: { project: Project }) {
  const [version, setVersion] = useState(0)
  const settings = useQuery((signal) => api.ssoSettings(signal), [project.id, version])
  const formKey = settings.data
    ? `${settings.data.oidc?.issuer}|${settings.data.oidc?.client_id}|${settings.data.oidc?.enabled}|${settings.data.oidc?.has_client_secret}|${settings.data.oidc?.default_role}|${settings.data.saml?.idp_entity_id}|${settings.data.saml?.idp_sso_url}|${settings.data.saml?.enabled}|${settings.data.saml?.default_role}|${settings.data.saml?.certificate_not_after}|${settings.data.domains.join(',')}|${settings.data.enforced}`
    : ''

  return (
    <Card testId="sso-settings" title={<><Icon name="lock" />SSO</>} meta="OIDC or SAML sign-in for this organization. Domains are declared by owners; ownership is not verified by DNS.">
      <Status state={settings}>
        {settings.data && (
          <>
            <SsoForm key={formKey} initial={settings.data} onSaved={() => setVersion((v) => v + 1)} />
            <ScimSettings baseUrl={settings.data.scim_base_url} />
          </>
        )}
      </Status>
    </Card>
  )
}

function ScimSettings({ baseUrl }: { baseUrl: string }) {
  const [version, setVersion] = useState(0)
  const tokens = useQuery((signal) => api.scimTokens(signal), [version])
  const [name, setName] = useState('')
  const [secret, setSecret] = useState<string>()
  const [copied, setCopied] = useState(false)
  const createAction = useAction()
  const revokeAction = useAction()

  const create = async (e: FormEvent) => {
    e.preventDefault()
    await createAction.run(async () => {
      const created = await api.createScimToken(name.trim())
      setSecret(created.secret)
      setName('')
      setCopied(false)
      setVersion((v) => v + 1)
    })
  }
  const revoke = async (id: number) => {
    if (!window.confirm('Revoke this SCIM token? The identity provider stops provisioning immediately.')) return
    if (await revokeAction.run(() => api.revokeScimToken(id))) {
      setSecret(undefined)
      setVersion((v) => v + 1)
    }
  }

  return (
    <div className="settings-form" data-testid="scim-settings">
      <h3>SCIM provisioning</h3>
      <label className="field" htmlFor="scim-base-url">
        <span>SCIM base URL</span>
        <input id="scim-base-url" readOnly value={baseUrl} onFocus={(e) => e.target.select()} />
      </label>
      <form className="row" onSubmit={create}>
        <label className="field" htmlFor="scim-token-name">
          <span>New token name</span>
          <input id="scim-token-name" placeholder="Okta" value={name} onChange={(e) => setName(e.target.value)} />
        </label>
        <button type="submit" className="primary" disabled={createAction.busy}><Icon name="plus" />New token</button>
      </form>
      {secret && (
        <div className="new-key" data-testid="scim-secret">
          <span>Copy this token now. It is shown only once and cannot be recovered.</span>
          <div className="row">
            <code>{secret}</code>
            <button type="button" onClick={() => void navigator.clipboard?.writeText(secret).then(() => setCopied(true))}><Icon name="copy" />{copied ? 'Copied' : 'Copy'}</button>
          </div>
        </div>
      )}
      <FormMessage error={createAction.error ?? revokeAction.error} />
      <Status state={tokens} empty={tokens.data?.tokens.length === 0} emptyTitle="No SCIM tokens">
        <div className="check-list" data-testid="scim-token-list">
          {tokens.data?.tokens.map((token) => (
            <div key={token.id} className="row">
              <span className="truncate">
                {token.name} <span className="muted">{token.prefix}…</span>{' '}
                <span className="muted">created {dateTime(token.created_at)}</span>{' '}
                <span className="muted">last used {token.last_used_at ? dateTime(token.last_used_at) : 'never'}</span>{' '}
                {token.revoked_at && <Badge tone="muted">Revoked</Badge>}
              </span>
              {!token.revoked_at && (
                <button type="button" onClick={() => void revoke(token.id)} disabled={revokeAction.busy} aria-label={`Revoke ${token.name}`}>Revoke</button>
              )}
            </div>
          ))}
        </div>
      </Status>
    </div>
  )
}

function SsoForm({ initial, onSaved }: { initial: SsoResponse; onSaved: () => void }) {
  const oidc = initial.oidc
  const saml = initial.saml
  const [protocol, setProtocol] = useState<'oidc' | 'saml'>(saml?.enabled ? 'saml' : 'oidc')
  const [issuer, setIssuer] = useState(oidc?.issuer ?? '')
  const [clientId, setClientId] = useState(oidc?.client_id ?? '')
  const [secret, setSecret] = useState('')
  const [role, setRole] = useState<'editor' | 'viewer'>(oidc?.default_role ?? 'viewer')
  const [enabled, setEnabled] = useState(oidc?.enabled ?? false)
  const [samlEntityId, setSamlEntityId] = useState(saml?.idp_entity_id ?? '')
  const [samlSsoUrl, setSamlSsoUrl] = useState(saml?.idp_sso_url ?? '')
  const [samlCertificate, setSamlCertificate] = useState('')
  const [samlRole, setSamlRole] = useState<'editor' | 'viewer'>(saml?.default_role ?? 'viewer')
  const [samlEnabled, setSamlEnabled] = useState(saml?.enabled ?? false)
  const [domains, setDomains] = useState(initial.domains.join(', '))
  const [enforced, setEnforced] = useState(initial.enforced)
  const [copied, setCopied] = useState('')
  const oidcAction = useAction()
  const samlAction = useAction()
  const domainsAction = useAction()
  const enforcementAction = useAction()
  const deleteAction = useAction()
  const callbackUrl = oidc?.callback_url ?? ''
  const spEntityId = initial.saml_service_provider.entity_id
  const acsUrl = initial.saml_service_provider.acs_url
  const metadataUrl = initial.saml_service_provider.metadata_url
  const copy = (key: string, value: string) => void navigator.clipboard?.writeText(value).then(() => setCopied(key))

  const saveOidc = async () => {
    await oidcAction.run(async () => {
      const saved = await api.saveSsoOidc({
        issuer: issuer.trim(),
        client_id: clientId.trim(),
        ...(secret ? { client_secret: secret } : {}),
        default_role: role,
        enabled,
      })
      setSecret('')
      setEnabled(saved.oidc?.enabled ?? false)
      onSaved()
    })
  }
  const saveSaml = async () => {
    await samlAction.run(async () => {
      const saved = await api.saveSsoSaml({
        idp_entity_id: samlEntityId.trim(),
        idp_sso_url: samlSsoUrl.trim(),
        idp_certificate: samlCertificate.trim(),
        default_role: samlRole,
        enabled: samlEnabled,
      })
      setSamlEntityId(saved.saml?.idp_entity_id ?? '')
      setSamlSsoUrl(saved.saml?.idp_sso_url ?? '')
      setSamlCertificate('')
      setSamlRole(saved.saml?.default_role ?? 'viewer')
      setSamlEnabled(saved.saml?.enabled ?? false)
      onSaved()
    })
  }
  const saveDomains = async () => {
    await domainsAction.run(async () => {
      const saved = await api.saveSsoDomains(domains.split(',').map((d) => d.trim()).filter(Boolean))
      setDomains(saved.domains.join(', '))
      onSaved()
    })
  }
  const toggleEnforcement = async (next: boolean) => {
    if (next && !window.confirm('Members except owners must sign in with SSO; their password sessions end now. Continue?')) return
    await enforcementAction.run(async () => {
      const saved = await api.setSsoEnforcement(next)
      setEnforced(saved.enforced)
      onSaved()
    })
  }
  const removeConfig = async (kind: 'oidc' | 'saml') => {
    const label = kind === 'oidc' ? 'OIDC' : 'SAML'
    if (!window.confirm(`Remove the ${label} configuration? Linked identities stay but cannot be used until ${label} is back on.`)) return
    await deleteAction.run(async () => {
      await (kind === 'oidc' ? api.deleteSsoOidc() : api.deleteSsoSaml())
      onSaved()
    })
  }

  return (
    <div className="settings-form">
      <div className="row" data-testid="sso-protocol">
        <button type="button" className={protocol === 'oidc' ? 'primary' : undefined} aria-pressed={protocol === 'oidc'}
          data-testid="sso-protocol-oidc" onClick={() => setProtocol('oidc')}>OIDC</button>
        <button type="button" className={protocol === 'saml' ? 'primary' : undefined} aria-pressed={protocol === 'saml'}
          data-testid="sso-protocol-saml" onClick={() => setProtocol('saml')}>SAML</button>
      </div>
      {protocol === 'oidc' ? (
        <>
          <label className="field" htmlFor="sso-issuer">
            <span>Issuer</span>
            <input id="sso-issuer" placeholder="https://idp.example.com" value={issuer} onChange={(e) => setIssuer(e.target.value)} />
          </label>
          <label className="field" htmlFor="sso-client-id">
            <span>Client ID</span>
            <input id="sso-client-id" placeholder="reapdeep" value={clientId} onChange={(e) => setClientId(e.target.value)} />
          </label>
          <label className="field" htmlFor="sso-client-secret">
            <span>Client secret</span>
            <input id="sso-client-secret" type="password" autoComplete="new-password" value={secret} placeholder={oidc?.has_client_secret ? 'stored' : 'Client secret'} onChange={(e) => setSecret(e.target.value)} />
          </label>
          <label className="field" htmlFor="sso-default-role">
            <span>Default role</span>
            <select id="sso-default-role" value={role} onChange={(e) => setRole(e.target.value as 'editor' | 'viewer')}>
              <option value="viewer">Viewer</option>
              <option value="editor">Editor</option>
            </select>
          </label>
          <label className="switch">
            <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
            <span className="switch-track" aria-hidden />
            OIDC sign-in is enabled
          </label>
          <label className="field" htmlFor="sso-callback-url">
            <span>Callback URL</span>
            <div className="row">
              <input id="sso-callback-url" readOnly value={callbackUrl} onFocus={(e) => e.target.select()} />
              <button type="button" onClick={() => copy('callback', callbackUrl)}><Icon name="copy" />{copied === 'callback' ? 'Copied' : 'Copy'}</button>
            </div>
          </label>
          <div className="row">
            <button type="button" className="primary" onClick={() => void saveOidc()} disabled={oidcAction.busy}>Save OIDC</button>
            {oidc && <button type="button" onClick={() => void removeConfig('oidc')} disabled={deleteAction.busy}>Remove configuration</button>}
          </div>
          <FormMessage error={oidcAction.error ?? deleteAction.error} />
        </>
      ) : (
        <div data-testid="sso-saml-form">
          <label className="field" htmlFor="sso-saml-entity-id">
            <span>IdP entity ID</span>
            <input id="sso-saml-entity-id" placeholder="https://idp.example.com/saml" value={samlEntityId} onChange={(e) => setSamlEntityId(e.target.value)} />
          </label>
          <label className="field" htmlFor="sso-saml-sso-url">
            <span>IdP SSO URL</span>
            <input id="sso-saml-sso-url" placeholder="https://idp.example.com/saml/sso" value={samlSsoUrl} onChange={(e) => setSamlSsoUrl(e.target.value)} />
          </label>
          <label className="field" htmlFor="sso-saml-certificate">
            <span>IdP certificate</span>
            <textarea id="sso-saml-certificate" rows={6} placeholder="-----BEGIN CERTIFICATE-----" value={samlCertificate} onChange={(e) => setSamlCertificate(e.target.value)} />
          </label>
          <label className="field" htmlFor="sso-saml-role">
            <span>Default role</span>
            <select id="sso-saml-role" value={samlRole} onChange={(e) => setSamlRole(e.target.value as 'editor' | 'viewer')}>
              <option value="viewer">Viewer</option>
              <option value="editor">Editor</option>
            </select>
          </label>
          <label className="switch">
            <input type="checkbox" checked={samlEnabled} onChange={(e) => setSamlEnabled(e.target.checked)} />
            <span className="switch-track" aria-hidden />
            SAML sign-in is enabled
          </label>
          <label className="field" htmlFor="sso-saml-sp-entity-id">
            <span>SP entity ID</span>
            <div className="row">
              <input id="sso-saml-sp-entity-id" data-testid="sso-saml-sp-entity-id" readOnly value={spEntityId} onFocus={(e) => e.target.select()} />
              <button type="button" onClick={() => copy('sp', spEntityId)}><Icon name="copy" />{copied === 'sp' ? 'Copied' : 'Copy'}</button>
            </div>
          </label>
          <label className="field" htmlFor="sso-saml-acs-url">
            <span>ACS URL</span>
            <div className="row">
              <input id="sso-saml-acs-url" data-testid="sso-saml-acs-url" readOnly value={acsUrl} onFocus={(e) => e.target.select()} />
              <button type="button" onClick={() => copy('acs', acsUrl)}><Icon name="copy" />{copied === 'acs' ? 'Copied' : 'Copy'}</button>
            </div>
          </label>
          <label className="field" htmlFor="sso-saml-metadata-url">
            <span>Metadata URL</span>
            <div className="row">
              <input id="sso-saml-metadata-url" data-testid="sso-saml-metadata-url" readOnly value={metadataUrl} onFocus={(e) => e.target.select()} />
              <button type="button" onClick={() => copy('metadata', metadataUrl)}><Icon name="copy" />{copied === 'metadata' ? 'Copied' : 'Copy'}</button>
            </div>
          </label>
          {saml && (
            <p className="editor-hint" data-testid="sso-saml-certificate">
              {saml.certificate_subject ? `Certificate: ${saml.certificate_subject}` : 'Certificate: not parsed'}
              {saml.certificate_not_after ? ` · expires ${dateTime(saml.certificate_not_after)}` : ''}
            </p>
          )}
          <div className="row">
            <button type="button" className="primary" onClick={() => void saveSaml()} disabled={samlAction.busy}>Save SAML</button>
            {saml && <button type="button" onClick={() => void removeConfig('saml')} disabled={deleteAction.busy}>Remove configuration</button>}
          </div>
          <FormMessage error={samlAction.error ?? deleteAction.error} />
        </div>
      )}
      <label className="field" htmlFor="sso-domains">
        <span>Email domains</span>
        <input id="sso-domains" placeholder="example.com, example.org" value={domains} onChange={(e) => setDomains(e.target.value)} />
      </label>
      <div className="row">
        <button type="button" onClick={() => void saveDomains()} disabled={domainsAction.busy}>Save domains</button>
      </div>
      <FormMessage error={domainsAction.error} />
      <label className="switch">
        <input type="checkbox" checked={enforced} disabled={enforcementAction.busy} onChange={(e) => void toggleEnforcement(e.target.checked)} />
        <span className="switch-track" aria-hidden />
        Enforce SSO
      </label>
      <p className="editor-hint">Members except owners must sign in with SSO; their password sessions end now. Owners keep password sign-in as a break-glass.</p>
      <FormMessage error={enforcementAction.error} />
    </div>
  )
}
