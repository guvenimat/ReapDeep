import { useContext, useMemo, useState } from 'react'
import { api, errorMessage } from '../../api/client'
import type { PropertyRef, SchemaSuggestionDescription, SchemaSuggestionSensitiveName } from '../../api/types'
import { ActionsContext } from '../../components/editors'
import { Card, FormMessage } from '../../components/ui'
import { useQuery } from '../../lib/hooks'
import { CanEditContext } from '../../lib/access'
import { dateTime } from '../../lib/format'
import { useAiFeature } from '../ai/AiAccess'

type EditKey = string
const eventKey = (name: string) => `event:${name}`
const propertyKey = (scope: string, name: string) => `property:${scope}:${name}`

export function DataQuality({ onSensitiveNames }: { onSensitiveNames?: (names: SchemaSuggestionSensitiveName[]) => void }) {
  const canEdit = useContext(CanEditContext)
  const { reload: reloadActions } = useContext(ActionsContext)
  const aiAvailable = useAiFeature('insight_explain')
  const [version, setVersion] = useState(0)
  const [edits, setEdits] = useState<Record<EditKey, string>>({})
  const [busy, setBusy] = useState<string>()
  const [error, setError] = useState<string>()
  const [success, setSuccess] = useState<string>()
  const [suggestions, setSuggestions] = useState<SchemaSuggestionDescription[]>([])
  const [mergeNotes, setMergeNotes] = useState<{ a: string; b: string; note: string }[]>([])
  const [sensitiveNames, setSensitiveNames] = useState<SchemaSuggestionSensitiveName[]>([])
  const report = useQuery((signal) => api.schemaReport(signal), [version])

  const missing = report.data?.missing_descriptions
  const editValue = (key: EditKey, current = '') => edits[key] ?? current

  const run = async (key: string, action: () => Promise<unknown>, message: string) => {
    setBusy(key)
    setError(undefined)
    setSuccess(undefined)
    try {
      await action()
      setSuccess(message)
      setVersion((v) => v + 1)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(undefined)
    }
  }

  const saveEvent = (name: string) => run(eventKey(name), () => api.saveEventDescription(name, editValue(eventKey(name))), 'Event description saved')
  const saveProperty = (p: PropertyRef) =>
    run(propertyKey(p.scope, p.name), () => api.savePropertyDescription(p.scope, p.name, editValue(propertyKey(p.scope, p.name))),
      'Property description saved')

  const suggest = async () => {
    setBusy('suggest')
    setError(undefined)
    setSuccess(undefined)
    try {
      const result = await api.schemaSuggestions()
      setSuggestions(result.descriptions)
      setMergeNotes(result.merge_notes)
      setSensitiveNames(result.sensitive_names)
      onSensitiveNames?.(result.sensitive_names)
      setSuccess(result.cached ? 'Suggestions loaded from the cache' : 'Suggestions generated')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(undefined)
    }
  }

  const apply = (s: SchemaSuggestionDescription) => {
    if (s.kind === 'event')
      return run(`suggest:${s.name}`, () => api.saveEventDescription(s.name, s.description), 'Suggestion applied')
    const scope = s.scope
    if (scope !== 'event' && scope !== 'person') return
    return run(`suggest:${scope}:${s.name}`, () => api.savePropertyDescription(scope, s.name, s.description), 'Suggestion applied')
  }

  const createAction = (a: string, b: string) => {
    const name = window.prompt('Action name', `${a} (merged)`)?.trim()
    if (!name) return
    void run(`action:${a}:${b}`, async () => {
      await api.createAction({ name, events: [a, b] })
      reloadActions()
    }, 'Action created')
  }

  const suggestionsFor = useMemo(() => {
    const map = new Map<string, SchemaSuggestionDescription>()
    for (const s of suggestions) map.set(s.kind === 'event' ? eventKey(s.name) : propertyKey(s.scope ?? '', s.name), s)
    return map
  }, [suggestions])

  return (
    <div className="stack" data-dq-section="schema">
      <FormMessage error={error} success={success} />
      <Card title="Data quality" meta="Names and types seen in the last 90 days; no property values are read">
        {report.error && <div className="notice error" role="alert">{report.error}</div>}
        {!report.data && !report.error && <div className="skeleton" aria-busy="true" aria-label="Loading"><span /><span /></div>}
        {report.data && (
          <div className="dq-grid">
            <section data-dq-card="similar">
              <h3>Similar events</h3>
              {report.data.similar_events.length === 0
                ? <p className="muted small">No similar event names found.</p>
                : (
                  <ul className="dq-list">
                    {report.data.similar_events.map((p) => (
                      <li key={`${p.a}\n${p.b}`} data-dq-pair={`${p.a}|${p.b}`} data-dq-reason={p.reason}>
                        <span><strong>{p.a}</strong> / <strong>{p.b}</strong></span>
                        <span className="muted small">{reasonText(p.reason)}</span>
                        {canEdit && (
                          <button type="button" className="link small" disabled={busy === `action:${p.a}:${p.b}`}
                            onClick={() => createAction(p.a, p.b)}>Create action</button>
                        )}
                      </li>
                    ))}
                  </ul>
                )}
            </section>

            <section data-dq-card="types">
              <h3>Type conflicts</h3>
              {report.data.type_conflicts.length === 0
                ? <p className="muted small">No property was seen with more than one type.</p>
                : (
                  <ul className="dq-list">
                    {report.data.type_conflicts.map((c) => (
                      <li key={`${c.scope}:${c.name}`} data-dq-conflict={`${c.scope}:${c.name}`}>
                        <span><strong>{c.name}</strong> <span className="muted small">({c.scope})</span></span>
                        <span className="muted small">{c.types.join(', ')}{c.property_type ? ` · stored as ${c.property_type}` : ''}</span>
                      </li>
                    ))}
                  </ul>
                )}
            </section>

            <section data-dq-card="descriptions">
              <div className="row">
                <h3>Missing descriptions</h3>
                {canEdit && aiAvailable && (
                  <button type="button" className="link small" data-dq-suggest disabled={busy === 'suggest'} onClick={() => void suggest()}>
                    {busy === 'suggest' ? 'Suggesting…' : 'Suggest with AI'}
                  </button>
                )}
              </div>
              <p className="muted small">
                {missing?.events_total ?? 0} events and {missing?.properties_total ?? 0} properties without a description.
              </p>
              {missing && missing.events.length > 0 && (
                <div className="dq-edit-list">
                  {missing.events.map((name) => (
                    <DescriptionRow key={eventKey(name)} scope="event" name={name} value={editValue(eventKey(name))}
                      suggestion={suggestionsFor.get(eventKey(name))} canEdit={canEdit} busy={busy === eventKey(name)}
                      onChange={(v) => setEdits((current) => ({ ...current, [eventKey(name)]: v }))}
                      onSave={() => void saveEvent(name)} onApply={() => suggestionsFor.get(eventKey(name)) && void apply(suggestionsFor.get(eventKey(name))!)} />
                  ))}
                </div>
              )}
              {missing && missing.properties.length > 0 && (
                <div className="dq-edit-list">
                  {missing.properties.map((p) => (
                    <DescriptionRow key={propertyKey(p.scope, p.name)} scope={p.scope} name={p.name}
                      value={editValue(propertyKey(p.scope, p.name))}
                      suggestion={suggestionsFor.get(propertyKey(p.scope, p.name))} canEdit={canEdit}
                      busy={busy === propertyKey(p.scope, p.name)}
                      onChange={(v) => setEdits((current) => ({ ...current, [propertyKey(p.scope, p.name)]: v }))}
                      onSave={() => void saveProperty(p)}
                      onApply={() => suggestionsFor.get(propertyKey(p.scope, p.name)) && void apply(suggestionsFor.get(propertyKey(p.scope, p.name))!)} />
                  ))}
                </div>
              )}
            </section>

            {mergeNotes.length > 0 && (
              <section data-dq-card="merge-notes">
                <h3>AI merge notes</h3>
                <ul className="dq-list">
                  {mergeNotes.map((m) => (
                    <li key={`${m.a}\n${m.b}`} data-dq-merge-note={`${m.a}|${m.b}`}>
                      <span><strong>{m.a}</strong> / <strong>{m.b}</strong></span>
                      <span className="muted small">{m.note}</span>
                    </li>
                  ))}
                </ul>
              </section>
            )}
          </div>
        )}
      </Card>
      <SensitiveDataCard canEdit={canEdit} sensitiveNames={sensitiveNames} />
    </div>
  )
}

function SensitiveDataCard({ canEdit, sensitiveNames }: { canEdit: boolean; sensitiveNames: SchemaSuggestionSensitiveName[] }) {
  const [version, setVersion] = useState(0)
  const findings = useQuery((signal) => api.sensitiveFindings(signal), [version])
  const [busy, setBusy] = useState<number>()
  const [error, setError] = useState<string>()

  const dismiss = async (id: number) => {
    setBusy(id)
    setError(undefined)
    try {
      await api.dismissSensitiveFinding(id)
      setVersion((v) => v + 1)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(undefined)
    }
  }

  return (
    <Card title="Possible personal data" meta="Property values are not stored; only the property name, the kind and counts are shown">
      <FormMessage error={error} />
      {findings.error && <div className="notice error" role="alert">{findings.error}</div>}
      {findings.data && findings.data.findings.length === 0 && sensitiveNames.length === 0 && (
        <p className="muted small">No sensitive-looking values were found.</p>
      )}
      {findings.data && findings.data.findings.length > 0 && (
        <ul className="dq-list" data-dq-card="sensitive">
          {findings.data.findings.map((f) => (
            <li key={f.id} data-dq-finding={`${f.scope}:${f.property}:${f.kind}`}>
              <span>
                <strong>{f.property}</strong> <span className="muted small">({f.scope})</span> · <span className="strong">{f.kind}</span>
              </span>
              <span className="muted small">
                {f.hits} hit{f.hits === 1 ? '' : 's'} · example event {f.example_event} · {dateTime(f.first_seen_at)} to {dateTime(f.last_seen_at)}
              </span>
              {canEdit && <button type="button" className="link small" disabled={busy === f.id} onClick={() => void dismiss(f.id)}>Dismiss</button>}
            </li>
          ))}
        </ul>
      )}
      {sensitiveNames.length > 0 && (
        <div data-dq-card="sensitive-names">
          <h3>AI: names that look personal</h3>
          <ul className="dq-list">
            {sensitiveNames.map((s) => (
              <li key={`${s.scope}:${s.name}`} data-dq-sensitive-name={`${s.scope}:${s.name}`}>
                <span><strong>{s.name}</strong> <span className="muted small">({s.scope})</span></span>
                <span className="muted small">{s.reason}</span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </Card>
  )
}

function DescriptionRow({ scope, name, value, suggestion, canEdit, busy, onChange, onSave, onApply }: {
  scope: string; name: string; value: string; suggestion?: SchemaSuggestionDescription; canEdit: boolean; busy: boolean
  onChange: (value: string) => void; onSave: () => void; onApply: () => void
}) {
  return (
    <div className="dq-edit-row" data-dq-definition={`${scope}:${name}`}>
      <label>
        <span>{name} <span className="muted small">({scope})</span></span>
        <input value={value} maxLength={500} disabled={!canEdit} placeholder="Description"
          onChange={(e) => onChange(e.target.value)} />
      </label>
      {canEdit && <button type="button" className="small" disabled={busy} onClick={onSave}>Save</button>}
      {canEdit && suggestion && (
        <button type="button" className="link small" data-dq-apply={suggestion.name} disabled={busy} onClick={onApply}>
          Apply AI: {suggestion.description}
        </button>
      )}
    </div>
  )
}

function reasonText(reason: string) {
  if (reason === 'same_normalized_name') return 'same name after normalization'
  if (reason === 'similar_spelling') return 'similar spelling'
  if (reason === 'synonym') return 'known synonyms'
  return reason
}
