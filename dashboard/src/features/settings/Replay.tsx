import { useState } from 'react'
import { api } from '../../api/client'
import type { Project } from '../../api/types'
import { Card, FormMessage, Status } from '../../components/ui'
import { useAction, useQuery } from '../../lib/hooks'

export function ReplayCard({ project, canManage }: { project: Project; canManage: boolean }) {
  const [version, setVersion] = useState(0)
  const [rate, setRate] = useState<number | undefined>(undefined)
  const setting = useQuery((signal) => api.replaySettings(signal), [project.id, version])
  const action = useAction()
  const value = setting.data
  const sampleRate = rate ?? value?.sample_rate ?? 100

  const save = async (enabled: boolean, rateValue: number) => {
    if (await action.run(() => api.setReplaySettings({ enabled, sample_rate: rateValue }))) {
      setRate(undefined)
      setVersion((current) => current + 1)
    }
  }

  return (
    <Card testId="replay-settings" title="Session replay"
      meta="Records DOM snapshots and interactions with rrweb. Input values are always masked; .rd-mask text and .rd-no-capture elements are hidden.">
      <Status state={setting}>
        {value && (canManage
          ? <div className="settings-form">
              <label className="switch">
                <input type="checkbox" checked={value.enabled} disabled={action.busy} onChange={(event) => void save(event.target.checked, value.sample_rate)} />
                <span className="switch-track" aria-hidden />
                Collect session replays for this project
              </label>
              <label className="field" htmlFor="replay-sample-rate">
                <span>Sample rate (%)</span>
                <input id="replay-sample-rate" type="number" min={0} max={100} value={sampleRate}
                  disabled={action.busy} onChange={(event) => setRate(Number(event.target.value))} />
              </label>
              <button type="button" className="primary" disabled={action.busy} onClick={() => void save(value.enabled, sampleRate)}>Save replay settings</button>
              <p className="editor-hint">Retention: {value.retention_days} days. Recordings are deleted with their person and project.</p>
            </div>
          : <span>Session replay is {value.enabled ? `enabled at ${value.sample_rate}%` : 'disabled'} for this project. Retention is {value.retention_days} days.</span>)}
      </Status>
      <p className="footnote">Input values are masked. Add <code className="mono">rd-mask</code> to text or <code className="mono">rd-no-capture</code> to elements that must not be recorded. Canvas, cross-origin iframes, network and console activity are not captured.</p>
      <FormMessage error={action.error} />
    </Card>
  )
}
