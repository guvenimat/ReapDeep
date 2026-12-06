import { useState, type FormEvent } from 'react'
import { api, errorMessage } from '../../api/client'
import type { AiAnswer, Alert, AlertChannel, AlertCondition, AlertEvent, AlertWindow, RootCauseDimension, RootCauseResponse, RfmSegmentKey } from '../../api/types'
import { SuggestInput, propList } from '../../components/editors'
import { Badge, Card, FormMessage, IconButton, Status } from '../../components/ui'
import { ago, dateTime, num, pct, signedPct } from '../../lib/format'
import { useAction, useQuery } from '../../lib/hooks'
import { useCanEdit } from '../../lib/access'
import { AiAnswerView } from '../ai/AiAnswer'
import { useAiFeature } from '../ai/AiAccess'
import { RFM_SEGMENT_KEYS, RFM_SEGMENT_NAMES } from '../rfm/segments'

const CONDITIONS: { id: AlertCondition; label: string; unit: string }[] = [
  { id: 'above', label: 'is above', unit: '' },
  { id: 'below', label: 'is below', unit: '' },
  { id: 'increase', label: 'grows by at least', unit: '%' },
  { id: 'decrease', label: 'drops by at least', unit: '%' },
]
const WINDOWS: { id: AlertWindow; label: string }[] = [
  { id: 'hour', label: 'last hour' }, { id: 'day', label: 'last day' }, { id: 'week', label: 'last week' },
]
const WEB_METRICS = [
  { id: 'web:visitors', label: 'Visitors' },
  { id: 'web:pageviews', label: 'Pageviews' },
  { id: 'web:sessions', label: 'Sessions' },
  { id: 'web:bounce_rate', label: 'Bounce rate' },
  { id: 'web:avg_session_seconds', label: 'Avg. session duration' },
]
const DEFAULT_ROOT_CAUSE_DIMENSIONS = '$device_type, $browser, $os, $referring_domain, utm_source, utm_medium, utm_campaign, $country_code'
const MAX_ROOT_CAUSE_DIMENSIONS = 5

const metricLabel = (metric: string | null) => {
  if (!metric || metric === 'trend') return ''
  if (metric === 'funnel_conversion') return 'conversion'
  const web = WEB_METRICS.find((m) => m.id === metric)
  if (web) return web.label.toLowerCase()
  const [kind, key] = metric.split(':')
  return `${RFM_SEGMENT_NAMES[key as RfmSegmentKey] ?? key} ${kind === 'rfm_revenue' ? 'revenue' : 'customers'}`
}

export function describeAlert(a: Pick<Alert, 'condition' | 'threshold' | 'window' | 'metric'>) {
  const c = CONDITIONS.find((x) => x.id === a.condition)!
  if (a.metric?.startsWith('rfm_')) return `${c.label.replace('is ', '')} ${num(a.threshold)}`
  const span = WINDOWS.find((w) => w.id === a.window)!.label
  return c.unit ? `${span} ${c.label} ${num(a.threshold)}% vs the window before` : `${span} ${c.label} ${num(a.threshold)}`
}

const STATE: Record<Alert['state'], { label: string; tone: 'good' | 'danger' | 'muted' | 'accent' }> = {
  pending: { label: 'Not checked yet', tone: 'muted' },
  ok: { label: 'OK', tone: 'good' },
  firing: { label: 'Firing', tone: 'danger' },
  error: { label: 'Error', tone: 'danger' },
}

export function Alerts({ canManage }: { canManage: boolean }) {
  const [version, setVersion] = useState(0)
  const [editing, setEditing] = useState<Alert | 'new'>()
  const [selected, setSelected] = useState<number>()
  const [secret, setSecret] = useState<{ name: string; value: string }>()
  const [message, setMessage] = useState<{ text: string; error?: boolean }>()
  const list = useQuery((signal) => api.alerts(signal), [version])
  const refresh = () => setVersion((v) => v + 1)

  const run = async (fn: () => Promise<string>) => {
    setMessage(undefined)
    try {
      setMessage({ text: await fn() })
      refresh()
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    }
  }

  const alerts = list.data?.alerts ?? []
  const current = alerts.find((a) => a.id === selected)

  return (
    <div className="stack">
      {secret && (
        <div className="notice warn" role="status" data-testid="alert-secret">
          <span>Signing secret of "{secret.name}": <code className="chip">{secret.value}</code> · verify the
            <code className="chip">X-ReapDeep-Signature</code> header as <code className="chip">sha256=HMAC-SHA256(secret, body)</code>.</span>
          <IconButton icon="close" label="Hide secret" onClick={() => setSecret(undefined)} />
        </div>
      )}
      {editing && (
        <AlertEditor alert={editing === 'new' ? undefined : editing} onCancel={() => setEditing(undefined)}
          onSaved={(a, created) => {
            setEditing(undefined)
            if (created && a.secret) setSecret({ name: a.name, value: a.secret })
            refresh()
          }} />
      )}
      <Card testId="alerts-card" title="Alerts" meta="Checked automatically; a webhook, Slack or email notification goes out when an alert starts or stops firing"
        actions={canManage && !editing ? <button type="button" className="primary" onClick={() => setEditing('new')} data-testid="new-alert">New alert</button> : undefined}>
        <FormMessage error={message?.error ? message.text : undefined} success={message?.error ? undefined : message?.text} />
        <Status state={list} empty={alerts.length === 0} emptyTitle="No alerts yet"
          emptyText="Save a trend, funnel, RFM or web analytics insight, then create an alert to be notified when it crosses a threshold or changes sharply.">
          <div className="table-wrap">
            <table data-testid="alerts-table">
              <thead>
                <tr><th>Alert</th><th>State</th><th className="num">Last value</th><th>Checked</th>{canManage && <th><span className="sr-only">Actions</span></th>}</tr>
              </thead>
              <tbody>
                {alerts.map((a) => (
                  <tr key={a.id} className={`clickable${selected === a.id ? ' active' : ''}`} onClick={() => setSelected(selected === a.id ? undefined : a.id)}>
                    <td>
                      <span className="strong">{a.name}</span>{!a.enabled && <span className="muted small"> · paused</span>}
                      <span className="cell-sub">{a.insight_name}{a.metric && a.metric !== 'trend' ? ` · ${metricLabel(a.metric)}` : ''}: {describeAlert(a)} · {CHANNELS.find((c) => c.id === a.channel)?.label ?? a.channel}</span>
                    </td>
                    <td><Badge tone={STATE[a.state].tone}>{STATE[a.state].label}</Badge></td>
                    <td className="num">{a.last_value === null ? '—' : num(a.last_value)}</td>
                    <td className="nowrap muted" title={a.last_error ?? undefined}>{a.last_checked_at ? ago(a.last_checked_at) : '—'}</td>
                    {canManage && (
                      <td className="actions" onClick={(e) => e.stopPropagation()}>
                        <IconButton icon="refresh" label="Check now" onClick={() => run(async () => {
                          const r = await api.checkAlert(a.id)
                          setSelected(a.id)
                          return `${a.name}: ${STATE[r.state].label.toLowerCase()} · ${r.message}`
                        })} />
                        <IconButton icon="edit" label="Edit alert" onClick={() => setEditing(a)} />
                        <IconButton icon="trash" label="Delete alert" tone="danger" onClick={() => {
                          if (window.confirm(`Delete the alert "${a.name}"?`)) void run(async () => { await api.deleteAlert(a.id); return `Deleted "${a.name}"` })
                        }} />
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Status>
      </Card>
      {current && <AlertHistory key={`${current.id}-${version}`} alert={current} canManage={canManage} />}
    </div>
  )
}

function Delivery({ e }: { e: AlertEvent }) {
  const tries = e.attempts > 1 ? ` · ${e.attempts} attempts` : ''
  if (e.delivery_status === 'none') return <>—</>
  if (e.delivery_status === 'delivered') return <>{e.response_status ? `HTTP ${e.response_status}` : 'Delivered'}<span className="muted small">{tries}</span></>
  const error = <span className="form-message error">{e.delivery_error ?? 'Not delivered'}</span>
  if (e.delivery_status === 'failed') return <>{error}<span className="muted small"> · gave up{tries}</span></>
  return <>{error}<span className="muted small"> · retrying{e.next_attempt_at ? ` at ${dateTime(e.next_attempt_at)}` : ''}{tries}</span></>
}

const CHANNELS: { id: AlertChannel; label: string }[] = [
  { id: 'webhook', label: 'Webhook' },
  { id: 'slack', label: 'Slack' },
  { id: 'email', label: 'Email' },
]

function destination(a: Alert) {
  return a.channel === 'email' ? (a.email_to ?? []).join(', ') : a.webhook_url ?? ''
}

function AlertHistory({ alert, canManage }: { alert: Alert; canManage: boolean }) {
  const canEdit = useCanEdit()
  const [version, setVersion] = useState(0)
  const [selected, setSelected] = useState<number>()
  const [rootCause, setRootCause] = useState<RootCauseResponse>()
  const [answer, setAnswer] = useState<AiAnswer>()
  const [rootCauseBusy, setRootCauseBusy] = useState(false)
  const [explainBusy, setExplainBusy] = useState(false)
  const [rootCauseError, setRootCauseError] = useState<string>()
  const events = useQuery((signal) => api.alertEvents(alert.id, signal), [alert.id, version])
  const action = useAction()
  const aiAvailable = useAiFeature('insight_explain')
  const retry = (e: AlertEvent) => action.run(() => api.retryAlertEvent(alert.id, e.id).then(() => setVersion((v) => v + 1)))
  const openRootCause = async (eventId: number) => {
    if (selected === eventId) {
      setSelected(undefined)
      return
    }
    setSelected(eventId)
    setRootCause(undefined)
    setAnswer(undefined)
    setRootCauseError(undefined)
    setRootCauseBusy(true)
    try {
      setRootCause(await api.alertRootCause(alert.id, eventId))
    } catch (err) {
      setRootCauseError(errorMessage(err))
    } finally {
      setRootCauseBusy(false)
    }
  }
  const explain = async () => {
    if (!selected) return
    setExplainBusy(true)
    setRootCauseError(undefined)
    try {
      setAnswer(await api.explainAlertRootCause(alert.id, selected))
    } catch (err) {
      setRootCauseError(errorMessage(err))
    } finally {
      setExplainBusy(false)
    }
  }
  return (
    <Card testId="alert-history" title={`History of ${alert.name}`} meta={destination(alert)}>
      <FormMessage error={action.error} />
      <Status state={events} empty={events.data?.events.length === 0} emptyTitle="Nothing happened yet" emptyText="Events appear when the alert fires, resolves or fails.">
        <div className="table-wrap">
          <table>
            <thead><tr><th>When</th><th>Event</th><th>Details</th><th>Delivery</th>{canManage && <th><span className="sr-only">Actions</span></th>}</tr></thead>
            <tbody>
              {events.data?.events.map((e) => (
                <tr key={e.id}>
                  <td className="nowrap muted">{dateTime(e.created_at)}</td>
                  <td><Badge tone={e.kind === 'resolved' ? 'good' : 'danger'}>{e.kind}</Badge></td>
                  <td>
                    {e.message}
                    {e.root_cause_status && (
                      <button type="button" className="link root-cause" data-event={e.id}
                        onClick={() => void openRootCause(e.id)}>{selected === e.id ? 'Hide root cause' : 'Root cause'}</button>
                    )}
                  </td>
                  <td className="nowrap"><Delivery e={e} /></td>
                  {canManage && (
                    <td className="num">
                      {e.delivery_status === 'failed' && (
                        <button type="button" className="link retry-delivery" data-event={e.id} onClick={() => retry(e)} disabled={action.busy}>Retry</button>
                      )}
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Status>
      {selected && (
        <div className="stack" data-testid="alert-root-cause">
          {rootCauseBusy && <p className="muted small">Loading root cause…</p>}
          {rootCauseError && <p className="form-message error" role="alert">{rootCauseError}</p>}
          {rootCause && rootCause.status !== 'ready' && (
            <p className="editor-hint">{rootCause.status === 'unsupported' ? `Root cause is not available: ${rootCause.error ?? 'unsupported metric'}.` : `Root cause failed: ${rootCause.error ?? 'unknown error'}.`}</p>
          )}
          {rootCause?.status === 'ready' && rootCause.result && (
            <>
              <p className="muted small">
                {rootCause.result.window} window · {num(rootCause.result.current_total)} now vs {num(rootCause.result.baseline_total)} before ·
                {' '}{num(rootCause.result.delta)} delta · {rootCause.result.change_pct === null ? 'no baseline' : signedPct(rootCause.result.change_pct)}
              </p>
              {rootCause.result.top_segments.length > 0 && (
                <div className="table-wrap">
                  <table>
                    <thead><tr><th>Dimension</th><th>Value</th><th className="num">Current</th><th className="num">Baseline</th><th className="num">Delta</th><th className="num">Contribution</th><th>Significant</th></tr></thead>
                    <tbody>
                      {rootCause.result.top_segments.map((s) => (
                        <tr key={`${s.scope}-${s.property}-${s.value}`}>
                          <td>{s.scope}.{s.property}</td>
                          <td>{s.value}</td>
                          <td className="num">{num(s.current)}</td>
                          <td className="num">{num(s.baseline)}</td>
                          <td className="num">{num(s.delta)}</td>
                          <td className="num">{s.contribution === null ? '—' : pct(s.contribution)}</td>
                          <td>{s.significant ? 'Yes' : 'No'}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
              {rootCause.result.dimensions.map((d) => (
                <details key={`${d.scope}-${d.property}`}>
                  <summary>{d.scope}.{d.property} · explains {pct(d.explained)}</summary>
                  {d.segments.length === 0
                    ? <p className="editor-hint">No segments in this window.</p>
                    : (
                      <div className="table-wrap">
                        <table>
                          <thead><tr><th>Value</th><th className="num">Current</th><th className="num">Baseline</th><th className="num">Delta</th><th className="num">Contribution</th><th className="num">p</th></tr></thead>
                          <tbody>
                            {d.segments.map((s) => (
                              <tr key={`${d.scope}-${d.property}-${s.value}`}>
                                <td>{s.value}</td>
                                <td className="num">{num(s.current)}</td>
                                <td className="num">{num(s.baseline)}</td>
                                <td className="num">{num(s.delta)}</td>
                                <td className="num">{s.contribution === null ? '—' : pct(s.contribution)}</td>
                                <td className="num">{s.p_value === null ? '—' : s.p_value.toFixed(4)}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}
                </details>
              ))}
              {aiAvailable && canEdit && (
                <div>
                  <button type="button" onClick={() => void explain()} disabled={explainBusy}>{explainBusy ? 'Thinking…' : 'Explain'}</button>
                  {answer && <AiAnswerView answer={answer} />}
                </div>
              )}
            </>
          )}
        </div>
      )}
    </Card>
  )
}

function AlertEditor({ alert, onSaved, onCancel }: { alert?: Alert; onSaved: (a: Alert, created: boolean) => void; onCancel: () => void }) {
  const insights = useQuery((signal) => api.insights(signal), [])
  const candidates = (insights.data?.insights ?? []).filter((i) => i.kind === 'trends' || i.kind === 'funnels' || i.kind === 'rfm' || i.kind === 'web')
  const [name, setName] = useState(alert?.name ?? '')
  const [insightId, setInsightId] = useState<number | ''>(alert?.insight_id ?? '')
  const [metric, setMetric] = useState(alert?.metric ?? '')
  const [condition, setCondition] = useState<AlertCondition>(alert?.condition ?? 'above')
  const [threshold, setThreshold] = useState(String(alert?.threshold ?? ''))
  const [span, setSpan] = useState<AlertWindow>(alert?.window ?? 'day')
  const [url, setUrl] = useState(alert?.webhook_url ?? '')
  const [channel, setChannel] = useState<AlertChannel>(alert?.channel ?? 'webhook')
  const [emails, setEmails] = useState((alert?.email_to ?? []).join(', '))
  const [rootCause, setRootCause] = useState<RootCauseDimension[]>(alert?.root_cause_dimensions ?? [])
  const recipients = emails.split(/[\s,;]+/).map((e) => e.trim()).filter(Boolean)
  const target = channel === 'email' ? recipients.length > 0 : url.trim() !== ''
  const [enabled, setEnabled] = useState(alert?.enabled ?? true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [testResult, setTestResult] = useState<string>()
  const selected = candidates.find((i) => i.id === insightId)
  const rfm = selected?.kind === 'rfm'
  const funnel = selected?.kind === 'funnels'
  const web = selected?.kind === 'web'
  const effectiveMetric = metric || (rfm ? 'rfm_persons:champions' : funnel ? 'funnel_conversion' : web ? 'web:visitors' : 'trend')
  const conditions = rfm ? CONDITIONS.filter((c) => c.id === 'above' || c.id === 'below') : CONDITIONS
  const unit = funnel ? '%' : web ? '' : CONDITIONS.find((c) => c.id === condition)!.unit
  const chooseInsight = (id: number) => {
    const chosen = candidates.find((i) => i.id === id)
    setInsightId(id)
    setMetric(chosen?.kind === 'rfm' ? 'rfm_persons:champions' : chosen?.kind === 'funnels' ? 'funnel_conversion' : chosen?.kind === 'web' ? 'web:visitors' : 'trend')
    if (chosen?.kind === 'rfm') {
      setSpan('day')
      if (condition === 'increase' || condition === 'decrease') setCondition('above')
    }
  }

  const updateDimension = (index: number, patch: Partial<RootCauseDimension>) =>
    setRootCause((rows) => rows.map((row, i) => i === index ? { ...row, ...patch } : row))
  const changeDimensionScope = (index: number, scope: RootCauseDimension['scope']) =>
    updateDimension(index, { scope, property: '' })

  const sendTest = async () => {
    setBusy(true)
    setError(undefined)
    setTestResult(undefined)
    try {
      const r = await api.testAlert({
        alert_id: alert?.id, name: name.trim() || undefined, channel,
        ...(channel === 'email' ? { email_to: recipients } : { webhook_url: url.trim() }),
      })
      if (r.delivered) setTestResult(`Test notification sent${r.response_status && channel !== 'email' ? ` (HTTP ${r.response_status})` : ''}`)
      else setError(`Test notification failed: ${r.error ?? 'unknown error'}`)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(undefined)
    try {
      const body = {
        name: name.trim(), insight_id: Number(insightId), metric: effectiveMetric, condition, threshold: Number(threshold), window: span, enabled, channel,
        ...(channel === 'email' ? { email_to: recipients } : { webhook_url: url.trim() }),
        root_cause_dimensions: rootCause.filter((d) => d.property.trim() !== ''),
      }
      onSaved(alert ? await api.updateAlert(alert.id, body) : await api.createAlert(body), !alert)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={submit} data-testid="alert-editor">
      <Card title={alert ? `Edit ${alert.name}` : 'New alert'} actions={<>
        <button type="button" onClick={onCancel}>Cancel</button>
        <button type="button" onClick={sendTest} disabled={busy || !target} data-testid="alert-send-test">Send test</button>
        <button type="submit" className="primary" disabled={busy || !name.trim() || insightId === '' || threshold === '' || !target}>
          {busy ? 'Saving…' : alert ? 'Save changes' : 'Create alert'}
        </button>
      </>}>
        <div className="field-pair">
          <label className="field"><span>Name</span>
            <input value={name} onChange={(e) => setName(e.target.value)} maxLength={200} placeholder="e.g. Revenue dropped" aria-label="Alert name" />
          </label>
          <label className="field"><span>Saved analysis</span>
            <select value={insightId} onChange={(e) => e.target.value ? chooseInsight(Number(e.target.value)) : setInsightId('')} aria-label="Saved analysis">
              <option value="">{candidates.length ? 'Choose a saved analysis' : 'Save a trend, funnel, RFM or web insight first'}</option>
              {candidates.map((i) => <option key={i.id} value={i.id}>{i.name} ({i.kind})</option>)}
            </select>
          </label>
        </div>
        {rfm && (
          <div className="field-pair">
            <label className="field"><span>Measure</span>
              <select value={effectiveMetric} onChange={(e) => setMetric(e.target.value)} aria-label="RFM metric">
                {RFM_SEGMENT_KEYS.flatMap((k) => [
                  <option key={`p-${k}`} value={`rfm_persons:${k}`}>{RFM_SEGMENT_NAMES[k]} customers</option>,
                  <option key={`r-${k}`} value={`rfm_revenue:${k}`}>{RFM_SEGMENT_NAMES[k]} revenue</option>,
                ])}
              </select>
            </label>
            <span className="editor-hint">RFM alerts are checked daily and support above and below conditions.</span>
          </div>
        )}
        {funnel && <p className="editor-hint">A funnel alert watches the funnel's overall conversion: the last step divided by the first.</p>}
        {web && (
          <div className="field-pair">
            <label className="field" htmlFor="alert-web-metric"><span>Measure</span>
              <select id="alert-web-metric" value={effectiveMetric} onChange={(e) => setMetric(e.target.value)} aria-label="Web metric">
                {WEB_METRICS.map((m) => <option key={m.id} value={m.id}>{m.label}</option>)}
              </select>
            </label>
            <span className="editor-hint">Web alerts use the saved view's filters and the alert window.</span>
          </div>
        )}
        <div className="row sentence alert-rule">
          <span>Notify when the</span>
          {rfm ? <span>metric</span> : (
            <select value={span} onChange={(e) => setSpan(e.target.value as AlertWindow)} aria-label="Window" className="op">
              {WINDOWS.map((w) => <option key={w.id} value={w.id}>{w.label}</option>)}
            </select>
          )}
          <select value={condition} onChange={(e) => setCondition(e.target.value as AlertCondition)} aria-label="Condition">
            {conditions.map((c) => <option key={c.id} value={c.id}>{c.label}</option>)}
          </select>
          <input type="number" step="any" className="narrow" value={threshold} onChange={(e) => setThreshold(e.target.value)} aria-label="Threshold" />
          {unit && <span>{unit === '%' ? 'percent' : '% compared with the window before'}</span>}
        </div>
        <div className="field-pair">
          <div className="field">
            <span>Root cause dimensions</span>
            <span className="muted small">Always scanned: {DEFAULT_ROOT_CAUSE_DIMENSIONS}</span>
          </div>
        </div>
        {rootCause.map((dimension, index) => (
          <div className="row" data-root-cause-dimension="" key={`${index}-${dimension.scope}`}>
            <label className="inline" htmlFor={`root-cause-scope-${index}`}>Scope
              <select id={`root-cause-scope-${index}`} value={dimension.scope} aria-label="Root cause scope"
                onChange={(e) => changeDimensionScope(index, e.target.value as RootCauseDimension['scope'])}>
                <option value="event">Event</option>
                <option value="person">Person</option>
              </select>
            </label>
            <SuggestInput id={`root-cause-property-${index}`} list={propList(dimension.scope)} placeholder="property"
              value={dimension.property} onChange={(property) => updateDimension(index, { property })} aria-label="Root cause property" />
            <IconButton icon="close" label="Remove root cause dimension"
              onClick={() => setRootCause((rows) => rows.filter((_, i) => i !== index))} />
          </div>
        ))}
        <div className="row">
          <button type="button" onClick={() => setRootCause((rows) => [...rows, { scope: 'event', property: '' }])}
            disabled={rootCause.length >= MAX_ROOT_CAUSE_DIMENSIONS}>Add dimension</button>
          <span className="editor-hint">Up to {MAX_ROOT_CAUSE_DIMENSIONS} extra event or person properties. Saved for the next fired event.</span>
        </div>
        <div className="field-pair">
          <label className="field"><span>Send to</span>
            <select value={channel} onChange={(e) => setChannel(e.target.value as AlertChannel)} aria-label="Channel">
              {CHANNELS.map((c) => <option key={c.id} value={c.id}>{c.label}</option>)}
            </select>
          </label>
          {channel === 'email' ? (
            <label className="field"><span>Email addresses</span>
              <input value={emails} onChange={(e) => setEmails(e.target.value)} placeholder="ops@example.com, team@example.com" aria-label="Email addresses" />
            </label>
          ) : (
            <label className="field"><span>{channel === 'slack' ? 'Slack incoming webhook URL' : 'Webhook URL'}</span>
              <input value={url} onChange={(e) => setUrl(e.target.value)} aria-label="Webhook URL"
                placeholder={channel === 'slack' ? 'https://hooks.slack.com/services/…' : 'https://hooks.example.com/reapdeep'} />
            </label>
          )}
        </div>
        <label className="switch">
          <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
          <span className="switch-track" aria-hidden />
          Check automatically
        </label>
        <p className="footnote">The alert follows a trend's first series or formula, a funnel's overall conversion, one RFM segment, or a web analytics metric. Breakdowns are ignored. It is checked every 10 minutes for an hourly window, hourly for a day and every 6 hours for a week; RFM alerts are checked daily.</p>
        <div data-testid="alert-editor-message"><FormMessage error={error} success={error ? undefined : testResult} /></div>
      </Card>
    </form>
  )
}
