import type {
  AlertIncident,
  AlertRule,
  ApiApplicationRecord,
  ApiCallLogEntry,
  ApiCallSummaryResponse,
  ApiClientRecord,
  ApiGrantRecord,
  ApiKeyRecord,
  AuthorizedDataSource,
  BatchReplayRequest,
  BatchReplayResult,
  ClusterTopologyResponse,
  CreatedApiKeyResult,
  CursorPage,
  DashboardOverviewResponse,
  DashboardTrendsResponse,
  EcommercePriceHistory,
  EcommerceProductSnapshot,
  FailureMode,
  FailuresResponse,
  IssuedTokenResult,
  LaunchRunPayload,
  ManagedRunSummary,
  MonitoringSettingsDto,
  OpenApiEndpointDescriptor,
  OperationAuditEntry,
  OperationReceipt,
  PackagePreviewResult,
  PackageRegistryItem,
  PackageUploadResult,
  PagedResult,
  PatchResourcePolicyRequest,
  PlanExecutionDecision,
  PlanFilterParams,
  PlanSummary,
  PlatformRoleRecord,
  PlatformUserSummary,
  RequestOptions,
  ResourcesSnapshotResponse,
  RunAssetsResponse,
  RunDetailResponse,
  RunFilterParams,
  RunResultsResponse,
  RunWorkersResponse,
  RuntimeConnectionTestResult,
  RuntimeMonitoringOverview,
  RuntimeRunProgress,
  RuntimeSettingsRecord,
  RuntimeSpiderOperationsResponse,
  RuntimeSpiderVersion,
  RuntimeTaskAttempt,
  RuntimeTaskItem,
  SpiderCatalogResponse,
  UpdateUserRequest,
  WorkerActivityResponse,
  WorkerDrainPreview,
} from '../types/platform'

const TOKEN_STORAGE_KEY = 'maguire_platform_token'
const DEFAULT_MUTATION_TIMEOUT_MS = 15_000

export interface WorkspaceRequestContext {
  runtimeId: string
  tenantId: string
  createScopedSignal?: (external?: AbortSignal) => { signal: AbortSignal; release: () => void }
}

let workspaceContextProvider: (() => WorkspaceRequestContext) | null = null

export function setWorkspaceRequestContextProvider(
  provider: (() => WorkspaceRequestContext) | null,
): void {
  workspaceContextProvider = provider
}

export class PlatformApiError extends Error {
  readonly status: number | null
  readonly isTimeout: boolean
  readonly isAborted: boolean
  readonly isUnauthorized: boolean

  constructor(
    message: string,
    options?: {
      status?: number | null
      isTimeout?: boolean
      isAborted?: boolean
    },
  ) {
    super(message)
    this.name = 'PlatformApiError'
    this.status = options?.status ?? null
    this.isTimeout = options?.isTimeout ?? false
    this.isAborted = options?.isAborted ?? false
    this.isUnauthorized = this.status === 401 || this.status === 403
  }
}

export function isAbortLikeError(error: unknown): boolean {
  if (error instanceof PlatformApiError) {
    return error.isAborted
  }
  return error instanceof DOMException && error.name === 'AbortError'
}

export function isEndpointUnavailableError(error: unknown): boolean {
  return (
    error instanceof PlatformApiError &&
    (error.status === 404 || error.status === 405 || error.status === 501)
  )
}

function buildQuery(params: Record<string, string | number | boolean | null | undefined>): string {
  const q = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) {
    if (v === undefined || v === null || v === '') continue
    q.set(k, String(v))
  }
  const str = q.toString()
  return str ? `?${str}` : ''
}

export function getStoredToken(): string | null {
  return localStorage.getItem(TOKEN_STORAGE_KEY)
}

export function setStoredToken(token: string | null): void {
  if (token) {
    localStorage.setItem(TOKEN_STORAGE_KEY, token)
  } else {
    localStorage.removeItem(TOKEN_STORAGE_KEY)
  }
}

function buildHeaders(initHeaders?: HeadersInit, body?: BodyInit | null, options?: RequestOptions): Headers {
  const token = getStoredToken()
  const headers = new Headers(initHeaders)
  const isFormData = typeof FormData !== 'undefined' && body instanceof FormData
  if (!headers.has('Content-Type') && body && !isFormData) {
    headers.set('Content-Type', 'application/json')
  }
  if (token) {
    headers.set('Authorization', `Bearer ${token}`)
  }

  const ctx = workspaceContextProvider?.()
  const runtimeId = options?.runtimeId ?? ctx?.runtimeId
  const tenantId = options?.tenantId ?? ctx?.tenantId
  if (runtimeId && !headers.has('X-Maguire-Runtime-Id')) {
    headers.set('X-Maguire-Runtime-Id', runtimeId)
  }
  if (tenantId && !headers.has('X-Maguire-Tenant-Id')) {
    headers.set('X-Maguire-Tenant-Id', tenantId)
  }
  return headers
}

async function fetchWithLifecycle(
  path: string,
  init: RequestInit,
  options?: RequestOptions,
): Promise<{ response: Response; release: () => void }> {
  const ctx = workspaceContextProvider?.()
  const externalSignal = options?.signal ?? init.signal ?? undefined
  const scoped = ctx?.createScopedSignal
    ? ctx.createScopedSignal(externalSignal)
    : (() => {
        const controller = new AbortController()
        const onAbort = () => controller.abort(externalSignal?.reason)
        if (externalSignal) {
          if (externalSignal.aborted) {
            controller.abort(externalSignal.reason)
          } else {
            externalSignal.addEventListener('abort', onAbort, { once: true })
          }
        }
        return {
          signal: controller.signal,
          release: () => {
            if (externalSignal) {
              externalSignal.removeEventListener('abort', onAbort)
            }
          },
        }
      })()

  const timeoutMs = options?.timeoutMs
  let timedOut = false
  const timeoutController = timeoutMs && timeoutMs > 0 ? new AbortController() : null
  const timerId =
    timeoutController && timeoutMs
      ? window.setTimeout(() => {
          timedOut = true
          timeoutController.abort(new DOMException('Request timeout', 'TimeoutError'))
        }, timeoutMs)
      : undefined

  let combinedSignal = scoped.signal
  let cleanupCombine: (() => void) | undefined
  if (timeoutController) {
    const merged = new AbortController()
    const abortMerged = (source: AbortSignal) => {
      if (!merged.signal.aborted) {
        merged.abort(source.reason)
      }
    }
    const onScoped = () => abortMerged(scoped.signal)
    const onTimeout = () => abortMerged(timeoutController.signal)
    if (scoped.signal.aborted) abortMerged(scoped.signal)
    else if (timeoutController.signal.aborted) abortMerged(timeoutController.signal)
    else {
      scoped.signal.addEventListener('abort', onScoped, { once: true })
      timeoutController.signal.addEventListener('abort', onTimeout, { once: true })
    }
    combinedSignal = merged.signal
    cleanupCombine = () => {
      scoped.signal.removeEventListener('abort', onScoped)
      timeoutController.signal.removeEventListener('abort', onTimeout)
    }
  }

  const releaseAll = () => {
    if (timerId !== undefined) window.clearTimeout(timerId)
    cleanupCombine?.()
    scoped.release()
  }

  try {
    const response = await fetch(path, {
      ...init,
      headers: buildHeaders(init.headers, init.body, options),
      signal: combinedSignal,
    })
    return { response, release: releaseAll }
  } catch (err) {
    releaseAll()
    if (timedOut && !scoped.signal.aborted) {
      throw new PlatformApiError('请求超时，操作结果待确认，请先刷新状态核对。', {
        isTimeout: true,
        isAborted: false,
      })
    }
    if (combinedSignal.aborted || (err instanceof DOMException && err.name === 'AbortError')) {
      throw new PlatformApiError('请求已取消。', { isAborted: true })
    }
    throw err instanceof Error ? new PlatformApiError(err.message) : new PlatformApiError('网络请求失败')
  }
}

async function parseErrorResponse(resp: Response): Promise<PlatformApiError> {
  let message = `HTTP ${resp.status}`
  try {
    const problem = (await resp.json()) as { title?: string; detail?: string }
    message = problem.detail || problem.title || message
  } catch {
    // ignore non-json error body
  }
  return new PlatformApiError(message, { status: resp.status })
}

async function requestJson<T>(path: string, init: RequestInit = {}, options?: RequestOptions): Promise<T> {
  const { response, release } = await fetchWithLifecycle(path, init, options)
  try {
    if (!response.ok) {
      throw await parseErrorResponse(response)
    }
    return (await response.json()) as T
  } finally {
    release()
  }
}

/**
 * Executes a state-changing request and returns an explicit OperationReceipt.
 * Timeouts never masquerade as success; they surface as `pending_confirmation` ("待确认").
 */
export async function executeWithReceipt<T = unknown>(
  path: string,
  init: RequestInit,
  options?: RequestOptions,
): Promise<OperationReceipt<T>> {
  const timeoutMs = options?.timeoutMs ?? DEFAULT_MUTATION_TIMEOUT_MS
  try {
    const { response, release } = await fetchWithLifecycle(path, init, { ...options, timeoutMs })
    try {
      if (!response.ok) {
        throw await parseErrorResponse(response)
      }
      const data = response.status === 204 ? (undefined as T) : ((await response.json()) as T)
      const state = response.status === 202 ? 'accepted' : 'completed'
      return {
        state,
        data,
        message: state === 'accepted' ? '操作已受理，请稍后刷新核对最终状态。' : '操作已完成。',
        observedAtUtc: new Date().toISOString(),
      }
    } finally {
      release()
    }
  } catch (err) {
    if (err instanceof PlatformApiError && err.isTimeout) {
      return {
        state: 'pending_confirmation',
        timedOut: true,
        message: '请求超时（待确认）：服务端可能已受理，请先回查实际状态再决定是否重试。',
        observedAtUtc: new Date().toISOString(),
      }
    }
    throw err
  }
}

export const platformApi = {
  login(username: string, password: string, options?: RequestOptions): Promise<IssuedTokenResult> {
    return requestJson<IssuedTokenResult>(
      '/api/platform/v1/auth/login',
      {
        method: 'POST',
        body: JSON.stringify({ username, password }),
      },
      options,
    )
  },

  me(options?: RequestOptions): Promise<PlatformUserSummary> {
    return requestJson<PlatformUserSummary>('/api/platform/v1/auth/me', {}, options)
  },

  // --- P01 Dashboard ---
  getDashboardOverview(options?: RequestOptions): Promise<DashboardOverviewResponse> {
    return requestJson<DashboardOverviewResponse>('/api/platform/v1/dashboard/overview', {}, options)
  },

  getDashboardTrends(
    fromUtc: string,
    toUtc: string,
    options?: RequestOptions,
  ): Promise<DashboardTrendsResponse> {
    const qs = buildQuery({ fromUtc, toUtc })
    return requestJson<DashboardTrendsResponse>(`/api/platform/v1/dashboard/trends${qs}`, {}, options)
  },

  getMonitoringOverview(options?: RequestOptions): Promise<RuntimeMonitoringOverview> {
    return requestJson<RuntimeMonitoringOverview>('/api/platform/v1/monitoring/overview', {}, options)
  },

  // --- P02 Spider Catalog & P03 Packages ---
  getSpiderCatalog(spiderId?: string, options?: RequestOptions): Promise<SpiderCatalogResponse> {
    const qs = buildQuery({ spiderId })
    return requestJson<SpiderCatalogResponse>(`/api/platform/v1/spiders/catalog${qs}`, {}, options)
  },

  listPackages(options?: RequestOptions): Promise<{ items: PackageRegistryItem[] }> {
    return requestJson('/api/platform/v1/packages', {}, options)
  },

  previewPackageUpload(file: File, options?: RequestOptions): Promise<PackagePreviewResult> {
    const form = new FormData()
    form.append('file', file)
    return requestJson<PackagePreviewResult>(
      '/api/platform/v1/packages/preview',
      { method: 'POST', body: form },
      options,
    )
  },

  uploadPackageWithReceipt(
    file: File,
    params?: { activate?: boolean; tenantId?: string },
    options?: RequestOptions,
  ): Promise<OperationReceipt<PackageUploadResult>> {
    const form = new FormData()
    form.append('file', file)
    const qs = buildQuery({
      activate: params?.activate ?? false,
      tenantId: params?.tenantId,
    })
    return executeWithReceipt<PackageUploadResult>(
      `/api/platform/v1/packages/upload${qs}`,
      { method: 'POST', body: form },
      { ...options, timeoutMs: options?.timeoutMs ?? 60_000 },
    )
  },

  // --- P07 Cluster & Topology ---
  getClusterTopology(
    params?: { runId?: string; spiderId?: string },
    options?: RequestOptions,
  ): Promise<ClusterTopologyResponse> {
    const qs = buildQuery({ runId: params?.runId, spiderId: params?.spiderId })
    return requestJson<ClusterTopologyResponse>(`/api/platform/v1/cluster/topology${qs}`, {}, options)
  },

  getWorkerActivity(
    workerId: string,
    params?: { stage?: string; spiderId?: string },
    options?: RequestOptions,
  ): Promise<WorkerActivityResponse> {
    const qs = buildQuery({ stage: params?.stage, spiderId: params?.spiderId })
    return requestJson<WorkerActivityResponse>(
      `/api/platform/v1/workers/${encodeURIComponent(workerId)}/activity${qs}`,
      {},
      options,
    )
  },

  getRunWorkers(
    runId: string,
    params?: { stage?: string; spiderId?: string },
    options?: RequestOptions,
  ): Promise<RunWorkersResponse> {
    const qs = buildQuery({ stage: params?.stage, spiderId: params?.spiderId })
    return requestJson<RunWorkersResponse>(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/workers${qs}`,
      {},
      options,
    )
  },

  getWorkerDrainPreview(workerId: string, options?: RequestOptions): Promise<WorkerDrainPreview> {
    return requestJson<WorkerDrainPreview>(
      `/api/platform/v1/workers/${encodeURIComponent(workerId)}/drain-preview`,
      {},
      options,
    )
  },

  drainWorker(workerId: string, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/workers/${encodeURIComponent(workerId)}/drain`,
      {
        method: 'POST',
      },
      options,
    )
  },

  drainWorkerWithReceipt(workerId: string, options?: RequestOptions): Promise<OperationReceipt<unknown>> {
    return executeWithReceipt(
      `/api/platform/v1/workers/${encodeURIComponent(workerId)}/drain`,
      { method: 'POST' },
      options,
    )
  },

  // --- P08 DataSources & Quota Governance + P09 Activity ---
  getResourcesSnapshot(
    params?: {
      scope?: string
      scopeId?: string
      tenantId?: string
      workerId?: string
      runId?: string
      spiderId?: string
      stage?: string
    },
    options?: RequestOptions,
  ): Promise<ResourcesSnapshotResponse> {
    const qs = buildQuery(params ?? {})
    return requestJson<ResourcesSnapshotResponse>(`/api/platform/v1/resources/snapshot${qs}`, {}, options)
  },

  patchResourcePolicyWithReceipt(
    scope: string,
    scopeId: string,
    payload: PatchResourcePolicyRequest,
    options?: RequestOptions,
  ): Promise<OperationReceipt<unknown>> {
    return executeWithReceipt(
      `/api/platform/v1/resource-policies/${encodeURIComponent(scope)}/${encodeURIComponent(scopeId)}`,
      {
        method: 'PATCH',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  listDataSources(options?: RequestOptions): Promise<{ items: AuthorizedDataSource[] }> {
    return requestJson('/api/platform/v1/data-sources', {}, options)
  },

  upsertDataSource(
    payload: {
      dataSourceId: string
      tenantId: string
      name: string
      allowedDomains: string[]
      maxConcurrency: number
      maxRequestsPerSecond: number
      protocolAuthorizationNote: string
      secretRef?: string
      signingSecret?: string
    },
    options?: RequestOptions,
  ): Promise<AuthorizedDataSource> {
    return requestJson(
      '/api/platform/v1/data-sources',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  listSpiders(options?: RequestOptions): Promise<{ items: RuntimeSpiderVersion[] }> {
    return requestJson('/api/platform/v1/spiders', {}, options)
  },

  deploySpider(
    payload: { sourcePath: string; activate: boolean; tenantId?: string },
    options?: RequestOptions,
  ): Promise<unknown> {
    return requestJson(
      '/api/platform/v1/spiders',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  getSpiderOperations(
    spiderId: string,
    version?: string | RequestOptions,
    maybeOptions?: RequestOptions,
  ): Promise<RuntimeSpiderOperationsResponse> {
    const versionStr = typeof version === 'string' ? version : undefined
    const opts = typeof version === 'string' ? maybeOptions : version
    const qs = buildQuery({ version: versionStr })
    return requestJson(
      `/api/platform/v1/spiders/${encodeURIComponent(spiderId)}/operations${qs}`,
      {},
      opts,
    )
  },

  controlSpiderVersion(
    spiderId: string,
    version: string,
    action: 'activate' | 'drain' | 'unload',
    options?: RequestOptions,
  ): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/spiders/${encodeURIComponent(spiderId)}/versions/${encodeURIComponent(version)}/${action}`,
      { method: 'POST', body: JSON.stringify({}) },
      options,
    )
  },

  controlSpiderVersionWithReceipt(
    spiderId: string,
    version: string,
    action: 'activate' | 'drain' | 'unload',
    reason?: string,
    options?: RequestOptions,
  ): Promise<OperationReceipt<unknown>> {
    return executeWithReceipt(
      `/api/platform/v1/spiders/${encodeURIComponent(spiderId)}/versions/${encodeURIComponent(version)}/${action}`,
      { method: 'POST', body: JSON.stringify(reason ? { reason } : {}) },
      options,
    )
  },

  // --- P04 Runs ---
  listRuns(options?: RequestOptions): Promise<{ items: ManagedRunSummary[] }> {
    return requestJson('/api/platform/v1/runs', {}, options)
  },

  listRunsPaged(
    params?: RunFilterParams,
    options?: RequestOptions,
  ): Promise<CursorPage<ManagedRunSummary>> {
    const qs = buildQuery({
      tenantId: params?.tenantId,
      spiderId: params?.spiderId,
      spiderVersion: params?.spiderVersion,
      state: params?.state,
      sourceKind: params?.sourceKind,
      planId: params?.planId,
      timeField: params?.timeField,
      fromUtc: params?.fromUtc,
      toUtc: params?.toUtc,
      createdFromUtc: params?.fromUtc,
      createdToUtc: params?.toUtc,
      cursor: params?.cursor,
      limit: params?.limit,
    })
    return requestJson<CursorPage<ManagedRunSummary>>(`/api/platform/v1/runs${qs}`, {}, options)
  },

  getRunDetail(runId: string, options?: RequestOptions): Promise<RunDetailResponse> {
    return requestJson<RunDetailResponse>(`/api/platform/v1/runs/${encodeURIComponent(runId)}`, {}, options)
  },

  launchRun(payload: LaunchRunPayload, options?: RequestOptions): Promise<ManagedRunSummary> {
    return requestJson(
      '/api/platform/v1/runs',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  launchRunWithReceipt(
    payload: LaunchRunPayload,
    options?: RequestOptions,
  ): Promise<OperationReceipt<ManagedRunSummary>> {
    return executeWithReceipt<ManagedRunSummary>(
      '/api/platform/v1/runs',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  appendRunTasksWithReceipt(
    runId: string,
    payload: { tasks: Array<Record<string, unknown>>; seal: boolean },
    options?: RequestOptions,
  ): Promise<OperationReceipt<unknown>> {
    return executeWithReceipt(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/tasks`,
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  rerunRunWithReceipt(
    runId: string,
    payload?: { sealInput?: boolean; overrideTasks?: Array<Record<string, unknown>> },
    options?: RequestOptions,
  ): Promise<OperationReceipt<ManagedRunSummary>> {
    return executeWithReceipt<ManagedRunSummary>(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/rerun`,
      {
        method: 'POST',
        body: JSON.stringify(payload ?? {}),
      },
      options,
    )
  },

  controlRun(
    runId: string,
    action: 'pause' | 'resume' | 'cancel',
    options?: RequestOptions,
  ): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/${action}`,
      {
        method: 'POST',
        body: JSON.stringify({}),
      },
      options,
    )
  },

  controlRunWithReceipt(
    runId: string,
    action: 'pause' | 'resume' | 'cancel',
    options?: RequestOptions,
  ): Promise<OperationReceipt<unknown>> {
    return executeWithReceipt(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/${action}`,
      {
        method: 'POST',
        body: JSON.stringify({}),
      },
      options,
    )
  },

  getRunProgress(runId: string, options?: RequestOptions): Promise<RuntimeRunProgress> {
    return requestJson(`/api/platform/v1/runs/${encodeURIComponent(runId)}/progress`, {}, options)
  },

  // --- P06 Tasks, Failures & Batch Replay ---
  getRunTasks(
    runId: string,
    state?: string,
    options?: RequestOptions,
    extra?: { cursor?: string; limit?: number; businessKey?: string },
  ): Promise<{ items: RuntimeTaskItem[]; nextCursor?: string | null; hasMore?: boolean }> {
    const qs = buildQuery({
      state,
      cursor: extra?.cursor,
      limit: extra?.limit,
      businessKey: extra?.businessKey,
    })
    return requestJson(`/api/platform/v1/runs/${encodeURIComponent(runId)}/tasks${qs}`, {}, options)
  },

  listFailures(
    params: {
      mode: FailureMode
      tenantId?: string
      runId?: string
      spiderId?: string
      businessKey?: string
      eventKind?: string
      fromUtc?: string
      toUtc?: string
      cursor?: string
      limit?: number
      includeSummary?: boolean
    },
    options?: RequestOptions,
  ): Promise<FailuresResponse> {
    const qs = buildQuery({
      mode: params.mode,
      tenantId: params.tenantId,
      runId: params.runId,
      spiderId: params.spiderId,
      businessKey: params.businessKey,
      eventKind: params.eventKind,
      fromUtc: params.fromUtc,
      toUtc: params.toUtc,
      cursor: params.cursor,
      limit: params.limit,
      includeSummary: params.includeSummary ?? true,
    })
    return requestJson<FailuresResponse>(`/api/platform/v1/failures${qs}`, {}, options)
  },

  batchReplayTasks(
    payload: BatchReplayRequest,
    options?: RequestOptions,
  ): Promise<BatchReplayResult> {
    return requestJson<BatchReplayResult>(
      '/api/platform/v1/failures/batch-replay',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  getTaskAttempts(
    taskId: string,
    options?: RequestOptions,
  ): Promise<{ items: RuntimeTaskAttempt[] }> {
    return requestJson(`/api/platform/v1/tasks/${encodeURIComponent(taskId)}/attempts`, {}, options)
  },

  replayTask(taskId: string, reason: string, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/tasks/${encodeURIComponent(taskId)}/replay`,
      {
        method: 'POST',
        body: JSON.stringify({ reason }),
      },
      options,
    )
  },

  // --- P05 Plans ---
  listPlans(params?: PlanFilterParams, options?: RequestOptions): Promise<CursorPage<PlanSummary>> {
    const qs = buildQuery({
      tenantId: params?.tenantId,
      spiderId: params?.spiderId,
      enabled: params?.enabled,
      cursor: params?.cursor,
      limit: params?.limit,
    })
    return requestJson<CursorPage<PlanSummary>>(`/api/platform/v1/plans${qs}`, {}, options)
  },

  getPlan(planId: string, options?: RequestOptions): Promise<PlanSummary> {
    return requestJson<PlanSummary>(`/api/platform/v1/plans/${encodeURIComponent(planId)}`, {}, options)
  },

  createPlan(payload: Record<string, unknown>, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      '/api/platform/v1/plans',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  patchPlan(planId: string, payload: Record<string, unknown>, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/plans/${encodeURIComponent(planId)}`,
      {
        method: 'PATCH',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  listPlanExecutions(
    planId: string,
    params?: { fromUtc?: string; toUtc?: string; cursor?: string; limit?: number },
    options?: RequestOptions,
  ): Promise<CursorPage<PlanExecutionDecision>> {
    const qs = buildQuery(params ?? {})
    return requestJson<CursorPage<PlanExecutionDecision>>(
      `/api/platform/v1/plans/${encodeURIComponent(planId)}/executions${qs}`,
      {},
      options,
    )
  },

  triggerPlanNowWithReceipt(
    planId: string,
    options?: RequestOptions,
  ): Promise<OperationReceipt<ManagedRunSummary>> {
    return executeWithReceipt<ManagedRunSummary>(
      `/api/platform/v1/plans/${encodeURIComponent(planId)}/trigger`,
      { method: 'POST', body: JSON.stringify({}) },
      options,
    )
  },

  // --- P10 Generic Run Results & F05 Assets ---
  getRunResults(
    runId: string,
    params?: { cursor?: string; limit?: number; businessKey?: string },
    options?: RequestOptions,
  ): Promise<RunResultsResponse> {
    const qs = buildQuery(params ?? {})
    return requestJson<RunResultsResponse>(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/results${qs}`,
      {},
      options,
    )
  },

  getRunAssets(
    runId: string,
    params?: { cursor?: string; limit?: number },
    options?: RequestOptions,
  ): Promise<RunAssetsResponse> {
    const qs = buildQuery(params ?? {})
    return requestJson<RunAssetsResponse>(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/assets${qs}`,
      {},
      options,
    )
  },

  async downloadRunAssetContent(
    runId: string,
    referenceId: string,
    fallbackFileName?: string,
    options?: RequestOptions,
  ): Promise<void> {
    const { response, release } = await fetchWithLifecycle(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/assets/${encodeURIComponent(referenceId)}/content`,
      { method: 'GET' },
      options,
    )
    try {
      if (!response.ok) {
        throw await parseErrorResponse(response)
      }
      const disposition = response.headers.get('Content-Disposition') ?? ''
      const match = /filename="?([^";]+)"?/i.exec(disposition)
      const fileName = match?.[1] || fallbackFileName || `asset-${referenceId}`
      const blob = await response.blob()
      const url = URL.createObjectURL(blob)
      const a = document.createElement('a')
      a.href = url
      a.download = fileName
      a.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } finally {
      release()
    }
  },

  // --- P11 Customer & Open Data API ---
  listOpenApiEndpoints(options?: RequestOptions): Promise<{ items: OpenApiEndpointDescriptor[] }> {
    return requestJson('/api/platform/v1/open-api/endpoints', {}, options)
  },

  listApiClients(options?: RequestOptions): Promise<{ items: ApiClientRecord[] }> {
    return requestJson('/api/platform/v1/clients', {}, options)
  },

  createApiClient(
    payload: { clientId?: string; name: string; contactEmail?: string; tenantId?: string; notes?: string },
    options?: RequestOptions,
  ): Promise<ApiClientRecord> {
    return requestJson(
      '/api/platform/v1/clients',
      { method: 'POST', body: JSON.stringify(payload) },
      options,
    )
  },

  listApiApps(clientId?: string, options?: RequestOptions): Promise<{ items: ApiApplicationRecord[] }> {
    const qs = buildQuery({ clientId })
    return requestJson(`/api/platform/v1/apps${qs}`, {}, options)
  },

  createApiApp(
    payload: { appId?: string; clientId: string; name: string; description?: string; tenantId?: string },
    options?: RequestOptions,
  ): Promise<ApiApplicationRecord> {
    return requestJson(
      '/api/platform/v1/apps',
      { method: 'POST', body: JSON.stringify(payload) },
      options,
    )
  },

  getApiApp(appId: string, options?: RequestOptions): Promise<ApiApplicationRecord> {
    return requestJson(`/api/platform/v1/apps/${encodeURIComponent(appId)}`, {}, options)
  },

  listApiKeys(appId: string, options?: RequestOptions): Promise<{ items: ApiKeyRecord[] }> {
    return requestJson(`/api/platform/v1/apps/${encodeURIComponent(appId)}/keys`, {}, options)
  },

  createApiKey(
    appId: string,
    payload: { label: string; expiresAtUtc?: string },
    options?: RequestOptions,
  ): Promise<CreatedApiKeyResult> {
    return requestJson<CreatedApiKeyResult>(
      `/api/platform/v1/apps/${encodeURIComponent(appId)}/keys`,
      { method: 'POST', body: JSON.stringify(payload) },
      options,
    )
  },

  revokeApiKey(appId: string, keyId: string, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/apps/${encodeURIComponent(appId)}/keys/${encodeURIComponent(keyId)}/revoke`,
      { method: 'POST', body: JSON.stringify({}) },
      options,
    )
  },

  getApiAppGrants(appId: string, options?: RequestOptions): Promise<{ items: ApiGrantRecord[] }> {
    return requestJson(`/api/platform/v1/apps/${encodeURIComponent(appId)}/grants`, {}, options)
  },

  putApiAppGrants(
    appId: string,
    grants: ApiGrantRecord[],
    options?: RequestOptions,
  ): Promise<{ items: ApiGrantRecord[] }> {
    return requestJson(
      `/api/platform/v1/apps/${encodeURIComponent(appId)}/grants`,
      { method: 'PUT', body: JSON.stringify({ grants }) },
      options,
    )
  },

  listApiCalls(
    params?: {
      clientId?: string
      appId?: string
      endpointId?: string
      httpStatus?: number
      fromUtc?: string
      toUtc?: string
      cursor?: string
      limit?: number
    },
    options?: RequestOptions,
  ): Promise<CursorPage<ApiCallLogEntry>> {
    const qs = buildQuery(params ?? {})
    return requestJson<CursorPage<ApiCallLogEntry>>(`/api/platform/v1/calls${qs}`, {}, options)
  },

  getApiCallsSummary(
    params?: {
      clientId?: string
      appId?: string
      endpointId?: string
      fromUtc?: string
      toUtc?: string
    },
    options?: RequestOptions,
  ): Promise<ApiCallSummaryResponse> {
    const qs = buildQuery(params ?? {})
    return requestJson<ApiCallSummaryResponse>(`/api/platform/v1/calls/summary${qs}`, {}, options)
  },

  queryProducts(
    params: {
      category?: string
      sku?: string
      minPrice?: number
      maxPrice?: number
      inStock?: boolean
      page?: number
      pageSize?: number
    },
    options?: RequestOptions,
  ): Promise<PagedResult<EcommerceProductSnapshot>> {
    const q = new URLSearchParams()
    if (params.category) q.set('category', params.category)
    if (params.sku) q.set('sku', params.sku)
    if (params.minPrice !== undefined) q.set('minPrice', String(params.minPrice))
    if (params.maxPrice !== undefined) q.set('maxPrice', String(params.maxPrice))
    if (params.inStock !== undefined) q.set('inStock', String(params.inStock))
    q.set('page', String(params.page ?? 1))
    q.set('pageSize', String(params.pageSize ?? 50))
    return requestJson(`/api/platform/v1/ecommerce/products?${q.toString()}`, {}, options)
  },

  getPriceHistory(sku: string, options?: RequestOptions): Promise<{ items: EcommercePriceHistory[] }> {
    return requestJson(
      `/api/platform/v1/ecommerce/products/${encodeURIComponent(sku)}/history`,
      {},
      options,
    )
  },

  async exportProducts(
    format: 'csv' | 'ndjson',
    category?: string,
    options?: RequestOptions,
  ): Promise<void> {
    const q = new URLSearchParams({ format })
    if (category) q.set('category', category)
    const { response, release } = await fetchWithLifecycle(
      `/api/platform/v1/ecommerce/products/export?${q.toString()}`,
      { method: 'GET' },
      options,
    )
    try {
      if (!response.ok) {
        throw await parseErrorResponse(response)
      }
      const blob = await response.blob()
      const url = URL.createObjectURL(blob)
      const a = document.createElement('a')
      a.href = url
      a.download = `ecommerce-products.${format}`
      a.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } finally {
      release()
    }
  },

  listAlertRules(options?: RequestOptions): Promise<{ items: AlertRule[] }> {
    return requestJson('/api/platform/v1/alerts/rules', {}, options)
  },

  createAlertRule(payload: Record<string, unknown>, options?: RequestOptions): Promise<AlertRule> {
    return requestJson(
      '/api/platform/v1/alerts/rules',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  listAlertIncidents(
    params?: { status?: string; fromUtc?: string; toUtc?: string; limit?: number },
    options?: RequestOptions,
  ): Promise<{ items: AlertIncident[] }> {
    const qs = buildQuery({
      status: params?.status,
      fromUtc: params?.fromUtc,
      toUtc: params?.toUtc,
      limit: params?.limit,
    })
    return requestJson(`/api/platform/v1/alerts/incidents${qs}`, {}, options)
  },

  ackAlertIncident(incidentId: string, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/alerts/incidents/${encodeURIComponent(incidentId)}/ack`,
      { method: 'POST', body: JSON.stringify({}) },
      options,
    )
  },

  resolveAlertIncident(incidentId: string, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/alerts/incidents/${encodeURIComponent(incidentId)}/resolve`,
      { method: 'POST', body: JSON.stringify({}) },
      options,
    )
  },

  registerSubscription(payload: Record<string, unknown>, options?: RequestOptions): Promise<unknown> {
    return requestJson(
      '/api/platform/v1/subscriptions',
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
      options,
    )
  },

  listAuditLogs(limit = 100, options?: RequestOptions): Promise<{ items: OperationAuditEntry[] }> {
    return requestJson(`/api/platform/v1/audit-logs?limit=${limit}`, {}, options)
  },

  // --- P13 Settings ---
  listRuntimeSettings(options?: RequestOptions): Promise<{ items: RuntimeSettingsRecord[] }> {
    return requestJson('/api/platform/v1/settings/runtimes', {}, options)
  },

  createRuntimeSetting(
    payload: {
      runtimeId: string
      name: string
      baseUrl: string
      credentialRef?: string
      isEnabled: boolean
      isDefault?: boolean
    },
    options?: RequestOptions,
  ): Promise<RuntimeSettingsRecord> {
    return requestJson(
      '/api/platform/v1/settings/runtimes',
      { method: 'POST', body: JSON.stringify(payload) },
      options,
    )
  },

  patchRuntimeSetting(
    runtimeId: string,
    payload: Partial<{
      name: string
      baseUrl: string
      credentialRef: string
      isEnabled: boolean
      isDefault: boolean
    }>,
    options?: RequestOptions,
  ): Promise<RuntimeSettingsRecord> {
    return requestJson(
      `/api/platform/v1/settings/runtimes/${encodeURIComponent(runtimeId)}`,
      { method: 'PATCH', body: JSON.stringify(payload) },
      options,
    )
  },

  testRuntimeConnection(
    runtimeId: string,
    options?: RequestOptions,
  ): Promise<RuntimeConnectionTestResult> {
    return requestJson<RuntimeConnectionTestResult>(
      `/api/platform/v1/settings/runtimes/${encodeURIComponent(runtimeId)}/test`,
      { method: 'POST', body: JSON.stringify({}) },
      options,
    )
  },

  listRoles(options?: RequestOptions): Promise<{ items: PlatformRoleRecord[] }> {
    return requestJson('/api/platform/v1/settings/roles', {}, options)
  },

  listUsers(tenantId?: string, options?: RequestOptions): Promise<{ items: PlatformUserSummary[] }> {
    const qs = buildQuery({ tenantId })
    return requestJson(`/api/platform/v1/users${qs}`, {}, options)
  },

  createUser(
    payload: {
      username: string
      displayName: string
      password: string
      role: string
      tenantId: string
    },
    options?: RequestOptions,
  ): Promise<PlatformUserSummary> {
    return requestJson(
      '/api/platform/v1/users',
      { method: 'POST', body: JSON.stringify(payload) },
      options,
    )
  },

  updateUser(
    userId: string,
    payload: UpdateUserRequest,
    options?: RequestOptions,
  ): Promise<PlatformUserSummary> {
    return requestJson(
      `/api/platform/v1/users/${encodeURIComponent(userId)}`,
      { method: 'PATCH', body: JSON.stringify(payload) },
      options,
    )
  },

  getMonitoringSettings(options?: RequestOptions): Promise<MonitoringSettingsDto> {
    return requestJson('/api/platform/v1/settings/monitoring', {}, options)
  },

  patchMonitoringSettings(
    payload: Partial<{
      metricSamplingEnabled: boolean
      samplingIntervalSeconds: number
      metricRetentionDays: number
      shortCacheTtlSeconds: number
    }>,
    options?: RequestOptions,
  ): Promise<MonitoringSettingsDto> {
    return requestJson(
      '/api/platform/v1/settings/monitoring',
      { method: 'PATCH', body: JSON.stringify(payload) },
      options,
    )
  },

  async streamRunEvents(
    runId: string,
    onEvent: (ev: { id?: string; event: string; data: string }) => void,
    signal: AbortSignal,
    options?: { lastEventId?: string },
  ): Promise<void> {
    const extraHeaders: Record<string, string> = {
      Accept: 'text/event-stream',
    }
    if (options?.lastEventId) {
      extraHeaders['Last-Event-ID'] = options.lastEventId
    }
    const { response, release } = await fetchWithLifecycle(
      `/api/platform/v1/runs/${encodeURIComponent(runId)}/events`,
      { headers: extraHeaders },
      { signal },
    )
    try {
      if (!response.ok || !response.body) {
        throw new PlatformApiError(`SSE stream failed: HTTP ${response.status}`, {
          status: response.status,
        })
      }
      const reader = response.body.getReader()
      const decoder = new TextDecoder()
      let buffer = ''
      let id: string | undefined
      let event = 'message'
      let dataLines: string[] = []

      const dispatchEvent = () => {
        if (dataLines.length > 0) {
          onEvent({ id, event, data: dataLines.join('\n') })
        }
        id = undefined
        event = 'message'
        dataLines = []
      }

      const drainLines = (flushRemainder: boolean) => {
        let trailingCr = false
        if (!flushRemainder && buffer.endsWith('\r')) {
          trailingCr = true
          buffer = buffer.slice(0, -1)
        }
        buffer = buffer.replace(/\r\n/g, '\n').replace(/\r/g, '\n')
        const lines = buffer.split('\n')
        buffer = flushRemainder ? '' : (lines.pop() ?? '')
        if (trailingCr) {
          buffer += '\r'
        }
        for (const line of lines) {
          if (line === '') {
            dispatchEvent()
            continue
          }
          if (line.startsWith(':')) continue
          if (line.startsWith('id:')) id = line.slice(3).trim()
          else if (line.startsWith('event:')) event = line.slice(6).trim()
          else if (line.startsWith('data:')) {
            const val = line.slice(5)
            dataLines.push(val.startsWith(' ') ? val.slice(1) : val)
          }
        }
        if (flushRemainder) {
          dispatchEvent()
        }
      }

      while (!signal.aborted) {
        const { value, done } = await reader.read()
        if (done) {
          buffer += decoder.decode()
          drainLines(true)
          break
        }
        buffer += decoder.decode(value, { stream: true })
        drainLines(false)
      }
    } finally {
      release()
    }
  },
}
