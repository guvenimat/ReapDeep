import { useState, type FormEvent } from 'react'
import { api, errorMessage } from '../../api/client'
import type { DestinationRow, DestinationType } from '../../api/types'
import { SuggestInput } from '../../components/editors'
import { Badge, Card, FormMessage, IconButton, Status } from '../../components/ui'
import { useQuery } from '../../lib/hooks'
import { exportDayText, isBatchType, secretPatch, statusLabel, validateDestinationForm, type DestinationFormType } from './destinationModel'

const STATUS: Record<DestinationRow['status'], { tone: 'good' | 'danger' | 'muted'; label: string }> = {
  active: { tone: 'good', label: 'Active' },
  paused: { tone: 'muted', label: 'Paused' },
  failing: { tone: 'danger', label: 'Failing' },
}

const TYPE_LABEL: Record<DestinationType, string> = { webhook: 'Webhook', kafka: 'Kafka', s3: 'S3 export', clickhouse: 'ClickHouse', bigquery: 'BigQuery' }

function str(config: Record<string, unknown>, key: string): string {
  const value = config[key]
  return typeof value === 'string' ? value : ''
}

function number(config: Record<string, unknown>, key: string): number {
  const value = config[key]
  return typeof value === 'number' ? value : 0
}

function bool(config: Record<string, unknown>, key: string): boolean {
  return config[key] === true
}

async function testDestination(destination: DestinationRow): Promise<string> {
  const before = destination.last_test_at
  const result = await api.testDestination(destination.id)
  if (result.error !== 'Test queued') {
    if (!result.delivered) throw new Error(result.error ?? 'Test failed')
    return `${destination.name}: test delivered${result.response_status ? ` (HTTP ${result.response_status})` : ''}`
  }
  for (let attempt = 0; attempt < 15; attempt++) {
    await new Promise((resolve) => setTimeout(resolve, 1000))
    const current = await api.destination(destination.id)
    if (current.last_test_at && current.last_test_at !== before && current.last_test_result) {
      const parsed = JSON.parse(current.last_test_result) as { delivered: boolean; error: string | null }
      if (!parsed.delivered) throw new Error(parsed.error ?? 'Test failed')
      return `${destination.name}: test delivered`
    }
  }
  throw new Error('The Kafka test did not finish in time')
}

export function Destinations({ canManage }: { canManage: boolean }) {
  const [version, setVersion] = useState(0)
  const [editing, setEditing] = useState<DestinationRow | 'new'>()
  const [secret, setSecret] = useState<{ name: string; value: string }>()
  const [message, setMessage] = useState<{ text: string; error?: boolean }>()
  const [selected, setSelected] = useState<number>()
  const list = useQuery((signal) => api.destinations(signal), [version])
  const refresh = () => setVersion((value) => value + 1)

  const run = async (fn: () => Promise<string>) => {
    setMessage(undefined)
    try {
      setMessage({ text: await fn() })
      refresh()
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    }
  }



  const destinations = list.data?.destinations ?? []
  const current = destinations.find((destination) => destination.id === selected)

  return (
    <div className="stack">
      {secret && (
        <div className="notice warn" role="status" data-testid="destination-secret">
          <span>Signing secret of "{secret.name}": <code className="chip">{secret.value}</code> · verify the
            <code className="chip">X-ReapDeep-Signature</code> header as <code className="chip">sha256=HMAC-SHA256(secret, body)</code>.</span>
          <IconButton icon="close" label="Hide secret" onClick={() => setSecret(undefined)} />
        </div>
      )}
      {editing && (
        <DestinationEditor destination={editing === 'new' ? undefined : editing}
          onCancel={() => setEditing(undefined)}
          onSaved={(destination, webhookSecret) => {
            setEditing(undefined)
            if (webhookSecret) setSecret({ name: destination.name, value: webhookSecret })
            refresh()
          }} />
      )}
      <Card testId="destinations-card" title="Destinations"
        meta="Send this project's events to a webhook, a customer Kafka topic or a daily S3 export"
        actions={canManage && !editing ? <button type="button" className="primary" onClick={() => setEditing('new')} data-testid="new-destination">New destination</button> : undefined}>
        <FormMessage error={message?.error ? message.text : undefined} success={message?.error ? undefined : message?.text} />
        <Status state={list} empty={destinations.length === 0} emptyTitle="No destinations yet"
          emptyText="Create a webhook, a customer Kafka destination or a daily S3 export.">
          <div className="table-wrap">
            <table data-testid="destinations-table">
              <thead>
                <tr><th>Name</th><th>Type</th><th>Status</th><th>Last delivered</th><th className="num">Events</th><th>Last error</th>{canManage && <th><span className="sr-only">Actions</span></th>}</tr>
              </thead>
              <tbody>
                {destinations.map((destination) => (
                  <tr key={destination.id} data-destination-id={destination.id}
                    className={`clickable${selected === destination.id ? ' active' : ''}`}
                    onClick={() => setSelected(selected === destination.id ? undefined : destination.id)}>
                    <td><span className="strong">{destination.name}</span><span className="cell-sub">{destination.event_names?.join(', ') || 'all events'}</span></td>
                    <td>{TYPE_LABEL[destination.type]}</td>
                    <td><Badge tone={STATUS[destination.status].tone}>{statusLabel(destination.status)}</Badge></td>
                    <td className="nowrap muted">{destination.last_delivered_at ? new Date(destination.last_delivered_at).toLocaleString() : '—'}</td>
                    <td className="num">{destination.delivered_events.toLocaleString()}</td>
                    <td className="muted">{destination.last_error ?? '—'}</td>
                    {canManage && (
                      <td className="actions" onClick={(event) => event.stopPropagation()}>
                        <IconButton icon="refresh" label="Test destination"
                          onClick={() => void run(() => testDestination(destination))} />
                        {destination.status === 'active'
                          ? <IconButton icon="lock" label="Pause destination" onClick={() => void run(async () => {
                            await api.pauseDestination(destination.id)
                            return `Paused "${destination.name}"`
                          })} />
                          : <IconButton icon="refresh" label="Resume destination" onClick={() => void run(async () => {
                            await api.resumeDestination(destination.id)
                            return `Resumed "${destination.name}"`
                          })} />}
                        <IconButton icon="edit" label="Edit destination" onClick={() => setEditing(destination)} />
                        <IconButton icon="download" label="Exports" onClick={() => setSelected(destination.id)} />
                        <IconButton icon="trash" label="Delete destination" tone="danger" onClick={() => {
                          if (window.confirm(`Delete the destination "${destination.name}"?`))
                            void run(async () => {
                              await api.deleteDestination(destination.id)
                              return `Deleted "${destination.name}"`
                            })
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
      {current && isBatchType(current.type) && <DestinationExports destination={current} canManage={canManage} />}
    </div>
  )
}

function DestinationEditor({ destination, onCancel, onSaved }: {
  destination?: DestinationRow
  onCancel: () => void
  onSaved: (destination: DestinationRow, webhookSecret?: string) => void
}) {
  const config = destination?.config ?? {}
  const [type, setType] = useState<DestinationFormType>(destination?.type ?? 'webhook')
  const [name, setName] = useState(destination?.name ?? '')
  const [eventNames, setEventNames] = useState<string[]>(destination?.event_names ?? [])
  const [eventInput, setEventInput] = useState('')
  const [url, setUrl] = useState(str(config, 'url'))
  const [bootstrapServers, setBootstrapServers] = useState(str(config, 'bootstrap_servers'))
  const [topic, setTopic] = useState(str(config, 'topic'))
  const [protocol, setProtocol] = useState(str(config, 'security_protocol') || 'PLAINTEXT')
  const [mechanism, setMechanism] = useState(str(config, 'sasl_mechanism') || 'PLAIN')
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [caPem, setCaPem] = useState('')
  const [endpoint, setEndpoint] = useState(str(config, 'endpoint'))
  const [region, setRegion] = useState(str(config, 'region') || 'us-east-1')
  const [bucket, setBucket] = useState(str(config, 'bucket'))
  const [prefix, setPrefix] = useState(str(config, 'prefix'))
  const [forcePathStyle, setForcePathStyle] = useState(bool(config, 'force_path_style'))
  const [backfillDays, setBackfillDays] = useState(number(config, 'backfill_days'))
  const [accessKey, setAccessKey] = useState('')
  const [secretKey, setSecretKey] = useState('')
  const [clickhouseUrl, setClickhouseUrl] = useState(str(config, 'url'))
  const [clickhouseDatabase, setClickhouseDatabase] = useState(str(config, 'database'))
  const [clickhousePrefix, setClickhousePrefix] = useState(str(config, 'table_prefix') || 'reapdeep_')
  const [clickhouseUsername, setClickhouseUsername] = useState('')
  const [clickhousePassword, setClickhousePassword] = useState('')
  const [bigqueryProjectId, setBigqueryProjectId] = useState(str(config, 'project_id'))
  const [bigqueryDataset, setBigqueryDataset] = useState(str(config, 'dataset'))
  const [bigqueryLocation, setBigqueryLocation] = useState(str(config, 'location'))
  const [bigqueryPrefix, setBigqueryPrefix] = useState(str(config, 'table_prefix') || 'reapdeep_')
  const [bigqueryEndpoint, setBigqueryEndpoint] = useState(str(config, 'endpoint'))
  const [serviceAccount, setServiceAccount] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [testResult, setTestResult] = useState<string>()

  const addEvent = () => {
    const value = eventInput.trim()
    if (!value || eventNames.includes(value)) return
    setEventNames([...eventNames, value])
    setEventInput('')
  }

  const alive = destination?.has_webhook_secret || destination?.has_sasl_username || destination?.has_sasl_password || destination?.has_ca_pem ||
    destination?.has_access_key || destination?.has_secret_key || destination?.has_clickhouse_username ||
    destination?.has_clickhouse_password || destination?.has_service_account_json

  const body = () => {
    const errors = validateDestinationForm({
      type, url, bootstrapServers, topic, protocol, saslMechanism: mechanism, username, password, bucket, region, backfillDays, eventNames,
      allowPrivateTargets: false, clickhouseUrl, clickhouseDatabase, clickhouseTablePrefix: clickhousePrefix,
      bigqueryProjectId, bigqueryDataset, bigqueryTablePrefix: bigqueryPrefix, bigqueryEndpoint,
    })
    if (errors.length > 0) throw new Error(errors[0])
    const secrets = type === 'kafka'
      ? secretPatch({ sasl_username: username, sasl_password: password, ca_pem: caPem })
      : type === 's3' ? secretPatch({ access_key: accessKey, secret_key: secretKey })
        : type === 'clickhouse' ? secretPatch({ clickhouse_username: clickhouseUsername, clickhouse_password: clickhousePassword })
          : type === 'bigquery' ? secretPatch({ service_account_json: serviceAccount }) : undefined
    const cfg = type === 'webhook'
      ? { url: url.trim() }
      : type === 'kafka'
        ? { bootstrap_servers: bootstrapServers.trim(), topic: topic.trim(), security_protocol: protocol, sasl_mechanism: mechanism }
        : type === 's3'
          ? { endpoint: endpoint.trim() || null, region: region.trim(), bucket: bucket.trim(), prefix: prefix.trim(), force_path_style: forcePathStyle, backfill_days: backfillDays }
          : type === 'clickhouse'
            ? { url: clickhouseUrl.trim(), database: clickhouseDatabase.trim(), table_prefix: clickhousePrefix.trim(), backfill_days: backfillDays }
            : { project_id: bigqueryProjectId.trim(), dataset: bigqueryDataset.trim(), location: bigqueryLocation.trim() || null, endpoint: bigqueryEndpoint.trim() || null, table_prefix: bigqueryPrefix.trim(), backfill_days: backfillDays }
    return { name: name.trim(), type, event_names: eventNames, config: cfg, secrets }
  }

  const sendTest = async () => {
    if (!destination) return
    setBusy(true)
    setError(undefined)
    setTestResult(undefined)
    try {
      const result = await api.testDestination(destination.id)
      if (result.error === 'Test queued') {
        const before = destination.last_test_at
        for (let attempt = 0; attempt < 15; attempt++) {
          await new Promise((resolve) => setTimeout(resolve, 1000))
          const current = await api.destination(destination.id)
          if (current.last_test_at && current.last_test_at !== before && current.last_test_result) {
            const parsed = JSON.parse(current.last_test_result) as { delivered: boolean; error: string | null }
            if (parsed.delivered) setTestResult('Test delivered')
            else setError(parsed.error ?? 'Test failed')
            return
          }
        }
        setError('The Kafka test did not finish in time')
      } else if (result.delivered) setTestResult(`Test delivered${result.response_status ? ` (HTTP ${result.response_status})` : ''}`)
      else setError(result.error ?? 'Test failed')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    setError(undefined)
    try {
      const payload = body()
      const result = destination ? { destination: await api.updateDestination(destination.id, payload) } : await api.createDestination(payload)
      onSaved(result.destination, 'webhook_secret' in result ? result.webhook_secret ?? undefined : undefined)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={submit} data-testid="destination-editor">
      <Card title={destination ? `Edit ${destination.name}` : 'New destination'} actions={<>
        <button type="button" onClick={onCancel}>Cancel</button>
        {destination && <button type="button" onClick={() => void sendTest()} disabled={busy} data-testid="destination-send-test">Send test</button>}
        <button type="submit" className="primary" disabled={busy || !name.trim()}>{busy ? 'Saving…' : destination ? 'Save changes' : 'Create destination'}</button>
      </>}>
        <FormMessage error={error} success={testResult} />
        <div className="field-pair">
          <label className="field" htmlFor="destination-name"><span>Name</span>
            <input id="destination-name" value={name} onChange={(event) => setName(event.target.value)} maxLength={200} placeholder="e.g. Customer webhook" />
          </label>
          <label className="field" htmlFor="destination-type"><span>Type</span>
            <select id="destination-type" value={type} disabled={!!destination} onChange={(event) => setType(event.target.value as DestinationType)}>
              <option value="webhook">Webhook</option>
              <option value="kafka">Kafka</option>
              <option value="s3">S3 export</option>
              <option value="clickhouse">ClickHouse</option>
              <option value="bigquery">BigQuery</option>
            </select>
          </label>
        </div>
        <div className="field">
          <span>Event names</span>
          <div className="chips">
            {eventNames.map((eventName) => (
              <span className="chip" key={eventName}>{eventName}
                <button type="button" className="link" onClick={() => setEventNames(eventNames.filter((value) => value !== eventName))}>×</button>
              </span>
            ))}
          </div>
          <div className="row">
            <SuggestInput id="destination-event" list="events" value={eventInput} onChange={setEventInput} placeholder="event name (empty = all events)" />
            <button type="button" onClick={addEvent} disabled={eventNames.length >= 50}>Add event</button>
          </div>
        </div>
        {type === 'webhook' && (
          <label className="field" htmlFor="destination-url"><span>Webhook URL</span>
            <input id="destination-url" value={url} onChange={(event) => setUrl(event.target.value)} placeholder="https://example.com/hooks/reapdeep" />
          </label>
        )}
        {type === 'kafka' && (
          <>
            <div className="field-pair">
              <label className="field" htmlFor="destination-bootstrap"><span>Bootstrap servers</span>
                <input id="destination-bootstrap" value={bootstrapServers} onChange={(event) => setBootstrapServers(event.target.value)} placeholder="broker-1.example.com:9093" />
              </label>
              <label className="field" htmlFor="destination-topic"><span>Topic</span>
                <input id="destination-topic" value={topic} onChange={(event) => setTopic(event.target.value)} placeholder="reapdeep.events" />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-protocol"><span>Security protocol</span>
                <select id="destination-protocol" value={protocol} onChange={(event) => setProtocol(event.target.value)}>
                  <option value="PLAINTEXT">PLAINTEXT</option><option value="SSL">SSL</option>
                  <option value="SASL_PLAINTEXT">SASL_PLAINTEXT</option><option value="SASL_SSL">SASL_SSL</option>
                </select>
              </label>
              <label className="field" htmlFor="destination-mechanism"><span>SASL mechanism</span>
                <select id="destination-mechanism" value={mechanism} onChange={(event) => setMechanism(event.target.value)}>
                  <option value="PLAIN">PLAIN</option><option value="SCRAM-SHA-256">SCRAM-SHA-256</option><option value="SCRAM-SHA-512">SCRAM-SHA-512</option>
                </select>
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-username"><span>SASL username</span>
                <input id="destination-username" type="password" value={username} onChange={(event) => setUsername(event.target.value)} placeholder={destination?.has_sasl_username ? 'leave empty to keep' : ''} />
              </label>
              <label className="field" htmlFor="destination-password"><span>SASL password</span>
                <input id="destination-password" type="password" value={password} onChange={(event) => setPassword(event.target.value)} placeholder={destination?.has_sasl_password ? 'leave empty to keep' : ''} />
              </label>
            </div>
            <label className="field" htmlFor="destination-ca"><span>CA PEM</span>
              <textarea id="destination-ca" value={caPem} onChange={(event) => setCaPem(event.target.value)} placeholder={destination?.has_ca_pem ? 'leave empty to keep' : 'optional PEM certificate'} rows={4} />
            </label>
          </>
        )}
        {type === 's3' && (
          <>
            <div className="field-pair">
              <label className="field" htmlFor="destination-endpoint"><span>Endpoint (optional)</span>
                <input id="destination-endpoint" value={endpoint} onChange={(event) => setEndpoint(event.target.value)} placeholder="https://s3.example.com" />
              </label>
              <label className="field" htmlFor="destination-region"><span>Region</span>
                <input id="destination-region" value={region} onChange={(event) => setRegion(event.target.value)} />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-bucket"><span>Bucket</span>
                <input id="destination-bucket" value={bucket} onChange={(event) => setBucket(event.target.value)} />
              </label>
              <label className="field" htmlFor="destination-prefix"><span>Prefix</span>
                <input id="destination-prefix" value={prefix} onChange={(event) => setPrefix(event.target.value)} placeholder="reapdeep" />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-backfill"><span>Backfill days</span>
                <input id="destination-backfill" type="number" min={0} max={30} value={backfillDays} onChange={(event) => setBackfillDays(Number(event.target.value))} />
              </label>
              <label className="switch" htmlFor="destination-path-style">
                <input id="destination-path-style" type="checkbox" checked={forcePathStyle} onChange={(event) => setForcePathStyle(event.target.checked)} />
                <span className="switch-track" aria-hidden /> Force path style
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-access"><span>Access key</span>
                <input id="destination-access" type="password" value={accessKey} onChange={(event) => setAccessKey(event.target.value)} placeholder={destination?.has_access_key ? 'leave empty to keep' : ''} />
              </label>
              <label className="field" htmlFor="destination-secret"><span>Secret key</span>
                <input id="destination-secret" type="password" value={secretKey} onChange={(event) => setSecretKey(event.target.value)} placeholder={destination?.has_secret_key ? 'leave empty to keep' : ''} />
              </label>
            </div>
          </>
        )}
        {type === 'clickhouse' && (
          <>
            <div className="field-pair">
              <label className="field" htmlFor="destination-clickhouse-url"><span>URL</span>
                <input id="destination-clickhouse-url" value={clickhouseUrl} onChange={(event) => setClickhouseUrl(event.target.value)} placeholder="https://clickhouse.example.com:8443" />
              </label>
              <label className="field" htmlFor="destination-clickhouse-database"><span>Database</span>
                <input id="destination-clickhouse-database" value={clickhouseDatabase} onChange={(event) => setClickhouseDatabase(event.target.value)} placeholder="analytics_sink" />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-clickhouse-prefix"><span>Table prefix</span>
                <input id="destination-clickhouse-prefix" value={clickhousePrefix} onChange={(event) => setClickhousePrefix(event.target.value)} />
              </label>
              <label className="field" htmlFor="destination-clickhouse-backfill"><span>Backfill days</span>
                <input id="destination-clickhouse-backfill" type="number" min={0} max={30} value={backfillDays} onChange={(event) => setBackfillDays(Number(event.target.value))} />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-clickhouse-username"><span>Username</span>
                <input id="destination-clickhouse-username" type="password" value={clickhouseUsername} onChange={(event) => setClickhouseUsername(event.target.value)} placeholder={destination?.has_clickhouse_username ? 'leave empty to keep' : ''} />
              </label>
              <label className="field" htmlFor="destination-clickhouse-password"><span>Password</span>
                <input id="destination-clickhouse-password" type="password" value={clickhousePassword} onChange={(event) => setClickhousePassword(event.target.value)} placeholder={destination?.has_clickhouse_password ? 'leave empty to keep' : ''} />
              </label>
            </div>
          </>
        )}
        {type === 'bigquery' && (
          <>
            <div className="field-pair">
              <label className="field" htmlFor="destination-bigquery-project"><span>Project ID</span>
                <input id="destination-bigquery-project" value={bigqueryProjectId} onChange={(event) => setBigqueryProjectId(event.target.value)} placeholder="customer-project" />
              </label>
              <label className="field" htmlFor="destination-bigquery-dataset"><span>Dataset</span>
                <input id="destination-bigquery-dataset" value={bigqueryDataset} onChange={(event) => setBigqueryDataset(event.target.value)} placeholder="analytics_sink" />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-bigquery-location"><span>Location</span>
                <input id="destination-bigquery-location" value={bigqueryLocation} onChange={(event) => setBigqueryLocation(event.target.value)} placeholder="EU" />
              </label>
              <label className="field" htmlFor="destination-bigquery-prefix"><span>Table prefix</span>
                <input id="destination-bigquery-prefix" value={bigqueryPrefix} onChange={(event) => setBigqueryPrefix(event.target.value)} />
              </label>
            </div>
            <div className="field-pair">
              <label className="field" htmlFor="destination-bigquery-endpoint"><span>Endpoint (optional)</span>
                <input id="destination-bigquery-endpoint" value={bigqueryEndpoint} onChange={(event) => setBigqueryEndpoint(event.target.value)} placeholder="https://bigquery.googleapis.com" />
              </label>
              <label className="field" htmlFor="destination-bigquery-backfill"><span>Backfill days</span>
                <input id="destination-bigquery-backfill" type="number" min={0} max={30} value={backfillDays} onChange={(event) => setBackfillDays(Number(event.target.value))} />
              </label>
            </div>
            <label className="field" htmlFor="destination-bigquery-service-account"><span>Service account JSON</span>
              <textarea id="destination-bigquery-service-account" value={serviceAccount} onChange={(event) => setServiceAccount(event.target.value)} placeholder={destination?.has_service_account_json ? 'leave empty to keep' : '{"type":"service_account",...}'} rows={5} />
            </label>
          </>
        )}
        {type === 'webhook' && destination && (
          <p className="editor-hint">The signing secret is rotated from the destination actions in the API. {alive ? 'A secret is stored.' : ''}</p>
        )}
      </Card>
    </form>
  )
}

function DestinationExports({ destination, canManage }: { destination: DestinationRow; canManage: boolean }) {
  const [version, setVersion] = useState(0)
  const [message, setMessage] = useState<{ text: string; error?: boolean }>()
  const list = useQuery((signal) => api.destinationExports(destination.id, signal), [destination.id, version])
  const run = async (fn: () => Promise<string>) => {
    setMessage(undefined)
    try {
      setMessage({ text: await fn() })
      setVersion((value) => value + 1)
    } catch (err) {
      setMessage({ text: errorMessage(err), error: true })
    }
  }
  return (
    <Card testId="destination-export-history" title={`Exports of ${destination.name}`} meta="Daily files are written after the UTC day ends">
      <FormMessage error={message?.error ? message.text : undefined} success={message?.error ? undefined : message?.text} />
      {canManage && <button type="button" className="primary" data-testid="destination-export-today"
        onClick={() => void run(async () => {
          const day = new Date().toISOString().slice(0, 10)
          const result = await api.enqueueDestinationExport(destination.id, day)
          return `Queued export for ${result.day}`
        })}>Export today</button>}
      <Status state={list} empty={(list.data?.exports ?? []).length === 0} emptyTitle="No exports yet" emptyText="The daily export appears here after the first UTC day ends.">
        <div className="table-wrap">
          <table>
            <thead><tr><th>Day</th><th>Status</th><th className="num">Rows</th><th className="num">Bytes</th><th>Object</th><th>Attempts</th><th>Error</th></tr></thead>
            <tbody>
              {(list.data?.exports ?? []).map((row) => (
                <tr key={row.day} data-export-day={row.day}>
                  <td>{exportDayText(row.day)}</td><td>{row.status}</td><td className="num">{row.rows.toLocaleString()}</td>
                  <td className="num">{row.bytes.toLocaleString()}</td><td className="mono">{row.object_key ?? '—'}</td><td>{row.attempts}</td>
                  <td className="muted">{row.error ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Status>
    </Card>
  )
}
