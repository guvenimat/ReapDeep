import { useState } from 'react'
import { api } from '../../api/client'
import type { Project } from '../../api/types'
import { Card, FormMessage, Status } from '../../components/ui'
import { useAction, useQuery } from '../../lib/hooks'

export function AutocaptureCard({ project, canManage }: { project: Project; canManage: boolean }) {
  const [version, setVersion] = useState(0)
  const detail = useQuery((signal) => api.project(signal), [project.id])
  const setting = useQuery((signal) => api.autocapture(signal), [project.id, version])
  const action = useAction()
  const publicKey = detail.data?.public_key ?? 'pk_...'
  const ingestUrl = detail.data?.ingest_url ?? 'https://ingest.example.com'

  const setEnabled = async (enabled: boolean) => {
    if (await action.run(() => api.setAutocapture(enabled))) setVersion((value) => value + 1)
  }

  const snippet = `<script src="/reapdeep.min.js"></script>
<script src="/reapdeep-autocapture.min.js"></script>
<script>
  const rd = reapdeep.init('${publicKey}', { apiHost: '${ingestUrl}' })
  ReapDeepAutocapture.enable(rd)
</script>`

  return (
    <Card testId="autocapture-settings" title="Autocapture"
      meta="Records clicks, form submits and changes from pages that load the autocapture script. Input values are never captured.">
      <Status state={setting}>
        {setting.data && (canManage
          ? <label className="switch">
              <input type="checkbox" checked={setting.data.enabled} disabled={action.busy} onChange={(event) => void setEnabled(event.target.checked)} />
              <span className="switch-track" aria-hidden />
              Collect autocapture events for this project
            </label>
          : <span>Autocapture is {setting.data.enabled ? 'enabled' : 'disabled'} for this project.</span>)}
      </Status>
      <pre className="code-block"><code>{snippet}</code></pre>
      <FormMessage error={action.error} />
    </Card>
  )
}
