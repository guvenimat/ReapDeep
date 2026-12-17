import type { FunnelCorrelationResponse, FunnelPropertyResponse, SampleSize, StickinessResponse, NotificationItem, NotificationPreference, MemberLink, PlatformAuditEntry, AiNote, DigestSchedule, DigestFrequency, AiAccess, AiFeature, AiUsageResponse, PlatformOrganization, AiAnswer, AiCohortAnswer, ExperimentDesignAnswer, AiQueryAnswer, AiQueryContext, ActionDef, Annotation,
  Alert, AlertEvent, AlertInput, AlertTestInput, AlertTestResult, RootCauseResponse, DestinationRow, DestinationBody, DestinationCreateResponse, DestinationSecretResponse, DestinationTestResponse, DestinationExportsResponse, DestinationExportAcceptedResponse, DestinationsResponse, AccountDeletionResponse, AuthTokenInfo, Experiment, ExperimentInput, ExperimentResults, FeatureFlag, FlagInput,
  ApiKey, CatalogItem, CatalogItemDetail, CatalogItemInput, Cohort, CohortDefinition, CohortKind, CohortPerson, Dashboard, DashboardDraftResponse, DashboardFromDraftInput, DashboardSummary, DateRange, DeletionRequest, EventRow, FunnelPersonsResponse, FunnelRequest, FunnelResponse, Insight, InsightKind,
  HitRate, KeyScope, Me, Member, Metadata, ModelRun, LifecycleResponse, PathsResponse, WebAnalyticsResponse, HeatmapRequest, HeatmapResponse, AutocaptureSettings, ReplayChunksResponse, ReplaySessionDetail, ReplaySessionsResponse, ReplaySettings, Person, PersonCohortsResponse, RecommendationPerformanceResponse, RetentionResponse, RfmMigrationResponse, RfmPerson, RfmResponse, Role, TrendRequest, TrendResponse, ProjectDetail, CurrencySettings, GroupDetail, GroupTypesResponse, GroupsResponse,
  SsoResponse, SsoStartResponse, ScimTokensResponse, CreatedScimToken, SchemaReport, SchemaSuggestions, SensitiveFindingsResponse,
} from './types'

const PROJECT_STORAGE = 'reapdeep.projectId'
let currentProject: number | undefined
let onUnauthorized: () => void = () => {}

export function storedProjectId(): number | undefined {
  try {
    const v = Number(localStorage.getItem(PROJECT_STORAGE))
    return Number.isInteger(v) && v > 0 ? v : undefined
  } catch {
    return undefined
  }
}

export function setProject(id: number) {
  currentProject = id
  try {
    localStorage.setItem(PROJECT_STORAGE, String(id))
  } catch {
  }
}

export function setUnauthorizedHandler(handler: () => void) {
  onUnauthorized = handler
}

export class ApiError extends Error {
  constructor(public status: number, message: string, public code?: string, public field?: string, public region?: string, public dashboardUrl?: string) {
    super(message)
  }
}

export const errorMessage = (err: unknown) => (err instanceof Error ? err.message : String(err))

async function request<T>(method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE', path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const res = await fetch(path, {
    method,
    signal,
    credentials: 'same-origin',
    headers: {
      ...(currentProject !== undefined ? { 'X-Project-Id': String(currentProject) } : {}),
      ...(body ? { 'Content-Type': 'application/json' } : {}),
    },
    ...(body ? { body: JSON.stringify(body) } : {}),
  })
  if (res.status === 401 && !path.startsWith('/api/v1/auth/')) onUnauthorized()
  if (!res.ok) {
    let body: { error?: string | { code?: string; message?: string }; code?: string; field?: string; region?: string; dashboard_url?: string } = {}
    try {
      body = (await res.json()) as typeof body
    } catch {
    }
    const nested = typeof body.error === 'object' && body.error !== null ? body.error : undefined
    throw new ApiError(res.status, typeof body.error === 'string' ? body.error : nested?.message ?? `HTTP ${res.status}`,
      nested?.code ?? body.code, body.field, body.region, body.dashboard_url)
  }
  if (res.status === 204) return undefined as T
  const text = await res.text()
  return (text ? JSON.parse(text) : undefined) as T
}

const qs = (params: object) => {
  const p = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== '') p.set(k, String(v))
  return p.toString()
}

export const api = {
  me: () => request<Me>('GET', '/api/v1/auth/me'),
  login: (email: string, password: string) => request<Me>('POST', '/api/v1/auth/login', { email, password }),
  logout: () => request<void>('POST', '/api/v1/auth/logout'),
  forgotPassword: (email: string) => request<void>('POST', '/api/v1/auth/password/forgot', { email }),
  authToken: (token: string) => request<AuthTokenInfo>('POST', '/api/v1/auth/token', { token }),
  resetPassword: (token: string, new_password: string) => request<Me>('POST', '/api/v1/auth/password/reset', { token, new_password }),
  deleteAccount: (body: { password: string; confirm_email: string; delete_organizations?: boolean }) =>
    request<AccountDeletionResponse>('POST', '/api/v1/auth/account/delete', body),
  changePassword: (current_password: string, new_password: string) =>
    request<void>('POST', '/api/v1/auth/password', { current_password, new_password }),

  metadata: (signal?: AbortSignal) => request<Metadata>('GET', '/api/v1/metadata', undefined, signal),
  schemaReport: (signal?: AbortSignal) => request<SchemaReport>('GET', '/api/v1/data-quality/schema', undefined, signal),
  saveEventDescription: (name: string, description: string) =>
    request<void>('PUT', `/api/v1/definitions/events/${encodeURIComponent(name)}/description`, { description }),
  savePropertyDescription: (scope: 'event' | 'person', name: string, description: string) =>
    request<void>('PUT', `/api/v1/definitions/properties/${scope}/${encodeURIComponent(name)}/description`, { description }),
  schemaSuggestions: (signal?: AbortSignal) => request<SchemaSuggestions>('POST', '/api/v1/ai/schema-suggestions', {}, signal),
  sensitiveFindings: (signal?: AbortSignal) => request<SensitiveFindingsResponse>('GET', '/api/v1/data-quality/sensitive', undefined, signal),
  dismissSensitiveFinding: (id: number) => request<void>('DELETE', `/api/v1/data-quality/sensitive/${id}`),

  trends: (body: TrendRequest, signal?: AbortSignal) => request<TrendResponse>('POST', '/api/v1/query/trends', body, signal),
  funnels: (body: FunnelRequest, signal?: AbortSignal) => request<FunnelResponse>('POST', '/api/v1/query/funnels', body, signal),
  funnelPersons: (body: object, signal?: AbortSignal) => request<FunnelPersonsResponse>('POST', '/api/v1/query/funnels/persons', body, signal),
  retention: (body: object, signal?: AbortSignal) => request<RetentionResponse>('POST', '/api/v1/query/retention', body, signal),
  paths: (body: object, signal?: AbortSignal) => request<PathsResponse>('POST', '/api/v1/query/paths', body, signal),
  rfm: (body: object, signal?: AbortSignal) => request<RfmResponse>('POST', '/api/v1/query/rfm', body, signal),
  rfmMigration: (body: object, signal?: AbortSignal) => request<RfmMigrationResponse>('POST', '/api/v1/query/rfm/migration', body, signal),
  personRfm: (id: string, signal?: AbortSignal) => request<RfmPerson>('GET', `/api/v1/persons/${encodeURIComponent(id)}/rfm`, undefined, signal),
  personCohorts: (id: string, signal?: AbortSignal) => request<PersonCohortsResponse>('GET', `/api/v1/persons/${encodeURIComponent(id)}/cohorts`, undefined, signal),
  lifecycle: (body: object, signal?: AbortSignal) => request<LifecycleResponse>('POST', '/api/v1/query/lifecycle', body, signal),
  web: (body: object, signal?: AbortSignal) => request<WebAnalyticsResponse>('POST', '/api/v1/query/web', body, signal),
  heatmap: (body: HeatmapRequest, signal?: AbortSignal) => request<HeatmapResponse>('POST', '/api/v1/query/heatmap', body, signal),

  events: (params: { event?: string; distinct_id?: string; person_id?: string; limit?: number } & DateRange, signal?: AbortSignal) =>
    request<{ events: EventRow[]; took_ms: number }>('GET', `/api/v1/events?${qs(params)}`, undefined, signal),
  persons: (params: { search?: string; cursor?: string; limit?: number; identified?: boolean }, signal?: AbortSignal) =>
    request<{ persons: Person[]; next_cursor: string | null }>('GET', `/api/v1/persons?${qs(params)}`, undefined, signal),
  person: (id: string, signal?: AbortSignal) => request<Person>('GET', `/api/v1/persons/${encodeURIComponent(id)}`, undefined, signal),
  groups: (params: { type: string; search?: string; cursor?: string }, signal?: AbortSignal) =>
    request<GroupsResponse>('GET', `/api/v1/groups?${qs(params)}`, undefined, signal),
  group: (type: string, key: string, signal?: AbortSignal) =>
    request<GroupDetail>('GET', `/api/v1/groups/detail?${qs({ type, key })}`, undefined, signal),
  deleteGroup: (type: string, key: string) => request<void>('DELETE', `/api/v1/groups?${qs({ type, key })}`),
  groupTypes: (signal?: AbortSignal) => request<GroupTypesResponse>('GET', '/api/v1/group-types', undefined, signal),
  deleteGroupType: (name: string) => request<void>('DELETE', `/api/v1/group-types/${encodeURIComponent(name)}`),
  restoreGroupType: (name: string) => request<void>('POST', `/api/v1/group-types/${encodeURIComponent(name)}/restore`),

  members: (signal?: AbortSignal) => request<{ members: Member[] }>('GET', '/api/v1/members', undefined, signal),
  addMember: (body: { email: string; name?: string; password?: string; role: Role }) => request<Member>('POST', '/api/v1/members', body),
  updateMember: (userId: number, body: { role?: Role; all_projects?: boolean; project_ids?: number[] }) => request<Member>('PATCH', `/api/v1/members/${userId}`, body),
  removeMember: (userId: number) => request<void>('DELETE', `/api/v1/members/${userId}`),
  resendInvite: (userId: number) => request<void>('POST', `/api/v1/members/${userId}/invite`),
  memberLink: (userId: number) => request<MemberLink>('POST', `/api/v1/members/${userId}/link`),
  ssoSettings: (signal?: AbortSignal) => request<SsoResponse>('GET', '/api/v1/sso', undefined, signal),
  saveSsoOidc: (body: { issuer: string; client_id: string; client_secret?: string; default_role: 'editor' | 'viewer'; enabled: boolean }) =>
    request<SsoResponse>('PUT', '/api/v1/sso/oidc', body),
  deleteSsoOidc: () => request<void>('DELETE', '/api/v1/sso/oidc'),
  saveSsoSaml: (body: { idp_entity_id: string; idp_sso_url: string; idp_certificate: string; default_role: 'editor' | 'viewer'; enabled: boolean }) =>
    request<SsoResponse>('PUT', '/api/v1/sso/saml', body),
  deleteSsoSaml: () => request<void>('DELETE', '/api/v1/sso/saml'),
  saveSsoDomains: (domains: string[]) => request<SsoResponse>('PUT', '/api/v1/sso/domains', { domains }),
  setSsoEnforcement: (enforced: boolean) => request<SsoResponse>('PUT', '/api/v1/sso/enforcement', { enforced }),
  scimTokens: (signal?: AbortSignal) => request<ScimTokensResponse>('GET', '/api/v1/sso/scim-tokens', undefined, signal),
  createScimToken: (name: string) => request<CreatedScimToken>('POST', '/api/v1/sso/scim-tokens', { name }),
  revokeScimToken: (id: number) => request<void>('DELETE', `/api/v1/sso/scim-tokens/${id}`),
  ssoStart: (email: string, return_to?: string) => request<SsoStartResponse>('POST', '/api/v1/auth/sso/start', { email, ...(return_to ? { return_to } : {}) }),
  apiKeys: (signal?: AbortSignal) => request<{ api_keys: ApiKey[] }>('GET', '/api/v1/api-keys', undefined, signal),
  createApiKey: (name: string, scope: KeyScope) => request<{ api_key: ApiKey; key: string }>('POST', '/api/v1/api-keys', { name, scope }),
  revokeApiKey: (id: number) => request<void>('DELETE', `/api/v1/api-keys/${id}`),
  project: (signal?: AbortSignal) => request<ProjectDetail>('GET', '/api/v1/project', undefined, signal),
  updateProject: (settings: { anonymize_ip?: boolean; sensitive_data_scan?: boolean }) => request<ProjectDetail>('PATCH', '/api/v1/project', settings),
  setDataRetention: (retention_days: number, confirm?: string) => request<ProjectDetail>('PUT', '/api/v1/project/retention', { retention_days, confirm }),
  autocapture: (signal?: AbortSignal) => request<AutocaptureSettings>('GET', '/api/v1/project/autocapture', undefined, signal),
  setAutocapture: (enabled: boolean) => request<AutocaptureSettings>('PUT', '/api/v1/project/autocapture', { enabled }),
  replaySettings: (signal?: AbortSignal) => request<ReplaySettings>('GET', '/api/v1/project/replay', undefined, signal),
  setReplaySettings: (body: { enabled: boolean; sample_rate: number }) => request<ReplaySettings>('PUT', '/api/v1/project/replay', body),
  recordings: (params: { from?: string; to?: string; distinct_id?: string; person_id?: string; cursor?: string }, signal?: AbortSignal) =>
    request<ReplaySessionsResponse>('GET', `/api/v1/recordings?${qs(params)}`, undefined, signal),
  recording: (sessionId: string, signal?: AbortSignal) =>
    request<ReplaySessionDetail>('GET', `/api/v1/recordings/${encodeURIComponent(sessionId)}`, undefined, signal),
  recordingChunks: (sessionId: string, windowId: string, fromSeq = 0, maxBytes?: number, signal?: AbortSignal) =>
    request<ReplayChunksResponse>('GET', `/api/v1/recordings/${encodeURIComponent(sessionId)}/chunks?${qs({ window_id: windowId, from_seq: fromSeq, max_bytes: maxBytes })}`, undefined, signal),
  recordingEvents: (sessionId: string, signal?: AbortSignal) =>
    request<{ events: EventRow[]; took_ms: number }>('GET', `/api/v1/recordings/${encodeURIComponent(sessionId)}/events`, undefined, signal),
  deleteRecording: (sessionId: string) => request<void>('DELETE', `/api/v1/recordings/${encodeURIComponent(sessionId)}`),
  currency: (signal?: AbortSignal) => request<CurrencySettings>('GET', '/api/v1/project/currency', undefined, signal),
  updateCurrency: (settings: CurrencySettings) => request<CurrencySettings>('PUT', '/api/v1/project/currency', settings),
  aiAccess: (signal?: AbortSignal) => request<AiAccess>('GET', '/api/v1/organization/ai', undefined, signal),
  setAiAccess: (body: { enabled?: boolean; features?: AiFeature[]; provider?: string | null }) => request<AiAccess>('PUT', '/api/v1/organization/ai', body),
  aiUsage: (days = 30, signal?: AbortSignal) =>
    request<AiUsageResponse>('GET', `/api/v1/organization/ai/usage?${qs({ days })}`, undefined, signal),
  platformOrganizations: (signal?: AbortSignal) =>
    request<{ organizations: PlatformOrganization[]; model: string | null }>('GET', '/api/v1/platform/organizations', undefined, signal),
  setPlatformAi: (id: number, body: { enabled?: boolean; features?: AiFeature[]; provider?: string | null }) => request<unknown>('PUT', `/api/v1/platform/organizations/${id}/ai`, body),
  platformAudit: (signal?: AbortSignal) => request<{ entries: PlatformAuditEntry[] }>('GET', '/api/v1/platform/audit?limit=50', undefined, signal),
  explainExperiment: (id: number) => request<AiAnswer>('POST', `/api/v1/experiments/${id}/explain`),
  explainInsight: (kind: 'trends' | 'funnels' | 'retention', query: object) => request<AiAnswer>('POST', '/api/v1/ai/explain', { kind, query }),
  aiQuery: (question: string, context?: AiQueryContext) =>
    request<AiQueryAnswer>('POST', '/api/v1/ai/query', context ? { question, context } : { question }),
  aiCohort: (sentence: string) => request<AiCohortAnswer>('POST', '/api/v1/ai/cohort', { sentence }),
  aiExperimentDesign: (hypothesis: string, minimumEffect: number, variants: number) =>
    request<ExperimentDesignAnswer>('POST', '/api/v1/ai/experiment-design', { hypothesis, minimum_effect: minimumEffect, variants }),
  aiDigest: () => request<AiAnswer>('POST', '/api/v1/ai/digest'),
  funnelCorrelation: (body: object, signal?: AbortSignal) => request<FunnelCorrelationResponse>('POST', '/api/v1/query/funnels/correlation', body, signal),
  funnelPropertyCorrelation: (body: object, signal?: AbortSignal) =>
    request<FunnelPropertyResponse>('POST', '/api/v1/query/funnels/correlation/property', body, signal),
  stickiness: (body: object, signal?: AbortSignal) => request<StickinessResponse>('POST', '/api/v1/query/stickiness', body, signal),
  notifications: () => request<{ notifications: NotificationItem[]; unread: number }>('GET', '/api/v1/notifications?limit=30'),
  markNotificationsRead: () => request<void>('POST', '/api/v1/notifications/read'),
  notificationPreferences: () => request<{ preferences: NotificationPreference[] }>('GET', '/api/v1/notifications/preferences'),
  setNotificationPreference: (kind: string, enabled: boolean) =>
    request<void>('PUT', '/api/v1/notifications/preferences', { kind, enabled }),
  aiNotes: (signal?: AbortSignal) => request<{ notes: AiNote[] }>('GET', '/api/v1/ai/notes', undefined, signal),
  aiDashboardDraft: (requestText: string) => request<DashboardDraftResponse>('POST', '/api/v1/ai/dashboard', { request: requestText }),
  aiSchedule: (signal?: AbortSignal) => request<DigestSchedule>('GET', '/api/v1/ai/schedule', undefined, signal),
  setAiSchedule: (body: { frequency: DigestFrequency; weekday?: number; month_day?: number; hour?: number; email_to?: string[] }) =>
    request<DigestSchedule>('PUT', '/api/v1/ai/schedule', body),
  rotateRecommendationSecret: () => request<{ recommendation_secret: string }>('POST', '/api/v1/project/recommendation-secret'),
  createProject: (name: string, timezone: string, data_region: string) => request<ProjectDetail>('POST', '/api/v1/projects', { name, timezone, data_region }),
  deleteProject: (confirm: string) => request<void>('DELETE', '/api/v1/project', { confirm }),

  insights: (signal?: AbortSignal) => request<{ insights: Insight[] }>('GET', '/api/v1/insights', undefined, signal),
  createInsight: (body: { name: string; kind: InsightKind; query: object }) => request<Insight>('POST', '/api/v1/insights', body),
  updateInsight: (id: number, body: { name?: string; query?: object }) => request<Insight>('PUT', `/api/v1/insights/${id}`, body),
  deleteInsight: (id: number) => request<void>('DELETE', `/api/v1/insights/${id}`),
  actions: (signal?: AbortSignal) => request<{ actions: ActionDef[] }>('GET', '/api/v1/actions', undefined, signal),
  createAction: (body: { name: string; description?: string; events: string[] }) => request<ActionDef>('POST', '/api/v1/actions', body),
  updateAction: (id: number, body: { name: string; description?: string; events: string[] }) => request<ActionDef>('PUT', `/api/v1/actions/${id}`, body),
  deleteAction: (id: number) => request<void>('DELETE', `/api/v1/actions/${id}`),
  annotations: (from: string, to: string, signal?: AbortSignal) =>
    request<{ annotations: Annotation[] }>('GET', `/api/v1/annotations?from=${from}&to=${to}`, undefined, signal),
  createAnnotation: (body: { day: string; content: string }) => request<Annotation>('POST', '/api/v1/annotations', body),
  deleteAnnotation: (id: number) => request<void>('DELETE', `/api/v1/annotations/${id}`),
  dashboards: (signal?: AbortSignal) => request<{ dashboards: DashboardSummary[] }>('GET', '/api/v1/dashboards', undefined, signal),
  dashboard: (id: number, signal?: AbortSignal) => request<Dashboard>('GET', `/api/v1/dashboards/${id}`, undefined, signal),
  createDashboard: (body: { name: string; description?: string; insight_ids?: number[] }) => request<Dashboard>('POST', '/api/v1/dashboards', body),
  createDashboardFromDraft: (body: DashboardFromDraftInput) => request<Dashboard>('POST', '/api/v1/dashboards/from-draft', body),
  updateDashboard: (id: number, body: { name?: string; description?: string; insight_ids?: number[] }) =>
    request<Dashboard>('PUT', `/api/v1/dashboards/${id}`, body),
  deleteDashboard: (id: number) => request<void>('DELETE', `/api/v1/dashboards/${id}`),

  cohorts: (signal?: AbortSignal) => request<{ cohorts: Cohort[] }>('GET', '/api/v1/cohorts', undefined, signal),
  cohort: (id: number, signal?: AbortSignal) => request<Cohort>('GET', `/api/v1/cohorts/${id}`, undefined, signal),
  createCohort: (body: { name: string; description?: string; kind: CohortKind; definition?: CohortDefinition; members?: string[] }) =>
    request<Cohort>('POST', '/api/v1/cohorts', body),
  updateCohort: (id: number, body: { name?: string; description?: string; definition?: CohortDefinition }) =>
    request<Cohort>('PUT', `/api/v1/cohorts/${id}`, body),
  replaceCohortMembers: (id: number, members: string[]) => request<Cohort>('PUT', `/api/v1/cohorts/${id}/members`, { members }),
  recalculateCohort: (id: number) => request<Cohort>('POST', `/api/v1/cohorts/${id}/recalculate`),
  deleteCohort: (id: number) => request<void>('DELETE', `/api/v1/cohorts/${id}`),
  cohortUsage: (id: number, signal?: AbortSignal) =>
    request<{ insights: { id: number; name: string; kind: string }[]; flags: string[] }>('GET', `/api/v1/cohorts/${id}/usage`, undefined, signal),
  cohortPersons: (id: number, cursor?: string, signal?: AbortSignal) =>
    request<{ persons: CohortPerson[]; next_cursor: string | null }>('GET', `/api/v1/cohorts/${id}/persons?${qs({ cursor, limit: 50 })}`, undefined, signal),
  previewCohort: (definition: CohortDefinition, signal?: AbortSignal) =>
    request<{ persons: number; took_ms: number }>('POST', '/api/v1/cohorts/preview', { definition }, signal),

  items: (params: { search?: string; category?: string; cursor?: string; limit?: number }, signal?: AbortSignal) =>
    request<{ items: CatalogItem[]; next_cursor: string | null; total: number; in_stock: number; categories: string[] }>(
      'GET', `/api/v1/items?${qs(params)}`, undefined, signal),
  item: (itemId: string, signal?: AbortSignal) => request<CatalogItemDetail>('GET', `/api/v1/items/${encodeURIComponent(itemId)}`, undefined, signal),
  upsertItems: (items: CatalogItemInput[]) => request<{ upserted: number }>('PUT', '/api/v1/items', { items }),
  recommendationModels: (signal?: AbortSignal) => request<{ models: ModelRun[] }>('GET', '/api/v1/recommendations/models', undefined, signal),
  recommendationPerformance: (days = 30, signal?: AbortSignal) => request<RecommendationPerformanceResponse>('GET', `/api/v1/recommendations/performance?days=${days}`, undefined, signal),
  evaluateRecommendations: (k = 10) => request<HitRate>('POST', `/api/v1/recommendations/evaluate?k=${k}`),

  alerts: (signal?: AbortSignal) => request<{ alerts: Alert[] }>('GET', '/api/v1/alerts', undefined, signal),
  createAlert: (body: AlertInput) => request<Alert>('POST', '/api/v1/alerts', body),
  updateAlert: (id: number, body: Partial<AlertInput>) => request<Alert>('PUT', `/api/v1/alerts/${id}`, body),
  deleteAlert: (id: number) => request<void>('DELETE', `/api/v1/alerts/${id}`),
  checkAlert: (id: number) =>
    request<{ state: Alert['state']; value: number | null; previous_value: number | null; message: string; event: AlertEvent | null }>('POST', `/api/v1/alerts/${id}/check`),
  alertEvents: (id: number, signal?: AbortSignal) => request<{ events: AlertEvent[] }>('GET', `/api/v1/alerts/${id}/events`, undefined, signal),
  alertRootCause: (id: number, eventId: number, signal?: AbortSignal) =>
    request<RootCauseResponse>('GET', `/api/v1/alerts/${id}/events/${eventId}/root-cause`, undefined, signal),
  explainAlertRootCause: (id: number, eventId: number) =>
    request<AiAnswer>('POST', `/api/v1/alerts/${id}/events/${eventId}/root-cause/explain`),
  retryAlertEvent: (id: number, eventId: number) => request<AlertEvent>('POST', `/api/v1/alerts/${id}/events/${eventId}/retry`),
  testAlert: (body: AlertTestInput) => request<AlertTestResult>('POST', '/api/v1/alerts/test', body),
  destinations: (signal?: AbortSignal) => request<DestinationsResponse>('GET', '/api/v1/destinations', undefined, signal),
  destination: (id: number, signal?: AbortSignal) => request<DestinationRow>('GET', `/api/v1/destinations/${id}`, undefined, signal),
  createDestination: (body: DestinationBody) => request<DestinationCreateResponse>('POST', '/api/v1/destinations', body),
  updateDestination: (id: number, body: DestinationBody) => request<DestinationRow>('PATCH', `/api/v1/destinations/${id}`, body),
  deleteDestination: (id: number) => request<void>('DELETE', `/api/v1/destinations/${id}`),
  pauseDestination: (id: number) => request<DestinationRow>('POST', `/api/v1/destinations/${id}/pause`),
  resumeDestination: (id: number) => request<DestinationRow>('POST', `/api/v1/destinations/${id}/resume`),
  testDestination: (id: number) => request<DestinationTestResponse>('POST', `/api/v1/destinations/${id}/test`),
  rotateDestinationSecret: (id: number) => request<DestinationSecretResponse>('POST', `/api/v1/destinations/${id}/rotate-secret`),
  destinationExports: (id: number, signal?: AbortSignal) => request<DestinationExportsResponse>('GET', `/api/v1/destinations/${id}/exports`, undefined, signal),
  enqueueDestinationExport: (id: number, day: string) => request<DestinationExportAcceptedResponse>('POST', `/api/v1/destinations/${id}/exports/${day}`),

  flags: (signal?: AbortSignal) => request<{ flags: FeatureFlag[] }>('GET', '/api/v1/flags', undefined, signal),
  createFlag: (body: FlagInput) => request<FeatureFlag>('POST', '/api/v1/flags', body),
  updateFlag: (id: number, body: Partial<FlagInput>) => request<FeatureFlag>('PUT', `/api/v1/flags/${id}`, body),
  deleteFlag: (id: number) => request<void>('DELETE', `/api/v1/flags/${id}`),

  experiments: (signal?: AbortSignal) => request<{ experiments: Experiment[] }>('GET', '/api/v1/experiments', undefined, signal),
  experiment: (id: number, signal?: AbortSignal) => request<Experiment>('GET', `/api/v1/experiments/${id}`, undefined, signal),
  experimentResults: (id: number, signal?: AbortSignal) => request<ExperimentResults>('GET', `/api/v1/experiments/${id}/results`, undefined, signal),
  sampleSize: (body: object) => request<SampleSize>('POST', '/api/v1/experiments/sample-size', body),
  createExperiment: (body: ExperimentInput) => request<Experiment>('POST', '/api/v1/experiments', body),
  updateExperiment: (id: number, body: Partial<ExperimentInput>) => request<Experiment>('PUT', `/api/v1/experiments/${id}`, body),
  startExperiment: (id: number) => request<Experiment>('POST', `/api/v1/experiments/${id}/start`),
  stopExperiment: (id: number) => request<Experiment>('POST', `/api/v1/experiments/${id}/stop`),
  deleteExperiment: (id: number) => request<void>('DELETE', `/api/v1/experiments/${id}`),

  deletionRequests: (signal?: AbortSignal) => request<{ deletion_requests: DeletionRequest[] }>('GET', '/api/v1/deletion-requests', undefined, signal),
  requestDeletion: (target_type: DeletionRequest['target_type'], target_id: string) =>
    request<DeletionRequest>('POST', '/api/v1/deletion-requests', { target_type, target_id }),
}
