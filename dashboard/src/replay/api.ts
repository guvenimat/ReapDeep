import type { EventRow, ReplayChunksResponse, ReplaySessionDetail } from '../api/types'

const projectKey = 'reapdeep.projectId'

function projectId(): number {
  const fromQuery = Number(new URLSearchParams(location.search).get('project'))
  if (Number.isInteger(fromQuery) && fromQuery > 0) return fromQuery
  const stored = Number(localStorage.getItem(projectKey))
  return Number.isInteger(stored) && stored > 0 ? stored : 0
}

async function request<T>(path: string): Promise<T> {
  const response = await fetch(path, {
    credentials: 'same-origin',
    headers: { 'X-Project-Id': String(projectId()) },
  })
  if (!response.ok) throw new Error(`HTTP ${response.status}`)
  return (await response.json()) as T
}

export const replayApi = {
  recording: (sessionId: string) => request<ReplaySessionDetail>(`/api/v1/recordings/${encodeURIComponent(sessionId)}`),
  chunks: (sessionId: string, windowId: string, fromSeq: number) =>
    request<ReplayChunksResponse>(`/api/v1/recordings/${encodeURIComponent(sessionId)}/chunks?${new URLSearchParams({ window_id: windowId, from_seq: String(fromSeq) })}`),
  events: (sessionId: string) => request<{ events: EventRow[]; took_ms: number }>(`/api/v1/recordings/${encodeURIComponent(sessionId)}/events`),
}
