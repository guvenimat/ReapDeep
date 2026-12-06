import { useState, type FormEvent } from 'react'
import { api, errorMessage } from '../../api/client'
import type { DashboardDraftResponse, Insight } from '../../api/types'
import type { Range } from '../../app/route'
import { Icon } from '../../components/icons'
import { Badge, Card } from '../../components/ui'
import { InsightTile } from '../insights/InsightTile'

export function DashboardDraft({ range, onCreated }: { range: Range; onCreated: (id: number) => void }) {
  const [requestText, setRequestText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [draft, setDraft] = useState<DashboardDraftResponse>()
  const [name, setName] = useState('')
  const [included, setIncluded] = useState<boolean[]>([])

  const generate = async (e: FormEvent) => {
    e.preventDefault()
    const text = requestText.trim()
    if (!text) return
    setBusy(true)
    setError(undefined)
    try {
      const result = await api.aiDashboardDraft(text)
      setDraft(result)
      setName(result.name)
      setIncluded(result.insights.map(() => true))
    } catch (err) {
      setError(errorMessage(err))
      setDraft(undefined)
    } finally {
      setBusy(false)
    }
  }

  const create = async () => {
    if (!draft) return
    const insights = draft.insights.filter((_, i) => included[i])
    if (!name.trim() || insights.length === 0) return
    setBusy(true)
    setError(undefined)
    try {
      const created = await api.createDashboardFromDraft({ name: name.trim(), insights })
      onCreated(created.id)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card className="dashboard-draft" title={<><Icon name="sparkles" />Draft with AI</>}
      meta="Describe the dashboard; the model proposes saved insights, and ReapDeep validates them before anything is created.">
      <div className="stack" data-ai-draft="">
        <form className="save-form" onSubmit={generate}>
          <label className="field" htmlFor="dashboard-draft-request">
            <span>What should the dashboard show?</span>
            <textarea id="dashboard-draft-request" rows={2} maxLength={500} value={requestText}
              placeholder="e.g. set up an e-commerce conversion dashboard"
              onChange={(e) => setRequestText(e.target.value)} />
          </label>
          <button type="submit" className="primary" disabled={busy || !requestText.trim()} data-ai-draft-generate="">
            {busy ? 'Generating…' : 'Generate'}
          </button>
        </form>
        {error && <p className="form-message error" role="alert">{error}</p>}
        {draft && (
          <div className="stack">
            <div className="row">
              <label className="field" htmlFor="dashboard-draft-name">
                <span>Dashboard name</span>
                <input id="dashboard-draft-name" maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
              </label>
              <button type="button" className="primary" disabled={busy || !name.trim() || !included.some(Boolean)}
                onClick={create} data-ai-draft-create="">
                {busy ? 'Creating…' : 'Create dashboard'}
              </button>
            </div>
            {draft.warnings.length > 0 && (
              <div className="notice" data-ai-draft-warnings="">
                <strong>Skipped suggestions</strong>
                <ul>
                  {draft.warnings.map((warning, i) => (
                    <li key={`${warning.name}-${i}`} data-ai-draft-warning="">{warning.name}: {warning.reason}</li>
                  ))}
                </ul>
              </div>
            )}
            <div className="tiles" data-ai-draft-insights="">
              {draft.insights.map((insight, i) => {
                const preview: Insight = {
                  id: -1 - i, name: insight.name, kind: insight.kind, query: insight.query,
                  created_by: null, created_at: '', updated_at: '',
                }
                return (
                  <section className={`card tile${included[i] ? '' : ' draft-excluded'}`} key={`${insight.name}-${i}`}
                    data-ai-draft-insight="">
                    <header className="card-head">
                      <label className="draft-include" htmlFor={`dashboard-draft-${i}`}>
                        <input id={`dashboard-draft-${i}`} type="checkbox" checked={included[i]}
                          aria-label={`Include ${insight.name}`}
                          onChange={(e) => setIncluded((current) => current.map((v, k) => (k === i ? e.target.checked : v)))} />
                        <span className="strong">{insight.name}</span>
                        <Badge>{insight.kind}</Badge>
                      </label>
                    </header>
                    <InsightTile insight={preview} range={range} />
                  </section>
                )
              })}
            </div>
            <p className="footnote">Preview uses the current date range. Dates are not saved; the dashboard range applies to every tile.</p>
          </div>
        )}
      </div>
    </Card>
  )
}
