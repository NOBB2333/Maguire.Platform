import type {
  AlertIncident,
  AlertRule,
  AuthorizedDataSource,
  EcommercePriceHistory,
  EcommerceProductSnapshot,
  IssuedTokenResult,
  ManagedRunSummary,
  OperationAuditEntry,
  PagedResult,
  PlatformUserSummary,
  RuntimeMonitoringOverview,
  RuntimeRunProgress,
  RuntimeSpiderOperationsResponse,
  RuntimeSpiderVersion,
  RuntimeTaskAttempt,
  RuntimeTaskItem,
} from '../types/platform'

const TOKEN_STORAGE_KEY = 'maguire_platform_token'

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

async function requestJson<T>(path: string, init: RequestInit = {}): Promise<T> {
  const token = getStoredToken()
  const headers = new Headers(init.headers)
  if (!headers.has('Content-Type') && init.body) {
    headers.set('Content-Type', 'application/json')
  }
  if (token) {
    headers.set('Authorization', `Bearer ${token}`)
  }

  const resp = await fetch(path, { ...init, headers })
  if (!resp.ok) {
    let message = `HTTP ${resp.status}`
    try {
      const problem = (await resp.json()) as { title?: string; detail?: string }
      message = problem.detail || problem.title || message
    } catch {
      // ignore non-json error body
    }
    throw new Error(message)
  }
  return (await resp.json()) as T
}

export const platformApi = {
  login(username: string, password: string): Promise<IssuedTokenResult> {
    return requestJson<IssuedTokenResult>('/api/platform/v1/auth/login', {
      method: 'POST',
      body: JSON.stringify({ username, password }),
    })
  },

  me(): Promise<PlatformUserSummary> {
    return requestJson<PlatformUserSummary>('/api/platform/v1/auth/me')
  },

  getMonitoringOverview(): Promise<RuntimeMonitoringOverview> {
    return requestJson<RuntimeMonitoringOverview>('/api/platform/v1/monitoring/overview')
  },

  drainWorker(workerId: string): Promise<unknown> {
    return requestJson(`/api/platform/v1/workers/${encodeURIComponent(workerId)}/drain`, {
      method: 'POST',
    })
  },

  listDataSources(): Promise<{ items: AuthorizedDataSource[] }> {
    return requestJson('/api/platform/v1/data-sources')
  },

  upsertDataSource(payload: {
    dataSourceId: string
    tenantId: string
    name: string
    allowedDomains: string[]
    maxConcurrency: number
    maxRequestsPerSecond: number
    protocolAuthorizationNote: string
    secretRef?: string
    signingSecret?: string
  }): Promise<AuthorizedDataSource> {
    return requestJson('/api/platform/v1/data-sources', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  listSpiders(): Promise<{ items: RuntimeSpiderVersion[] }> {
    return requestJson('/api/platform/v1/spiders')
  },

  deploySpider(payload: { sourcePath: string; activate: boolean }): Promise<unknown> {
    return requestJson('/api/platform/v1/spiders', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  getSpiderOperations(spiderId: string): Promise<RuntimeSpiderOperationsResponse> {
    return requestJson(`/api/platform/v1/spiders/${encodeURIComponent(spiderId)}/operations`)
  },

  controlSpiderVersion(spiderId: string, version: string, action: 'activate' | 'drain' | 'unload'): Promise<unknown> {
    return requestJson(
      `/api/platform/v1/spiders/${encodeURIComponent(spiderId)}/versions/${encodeURIComponent(version)}/${action}`,
      { method: 'POST', body: JSON.stringify({}) },
    )
  },

  listRuns(): Promise<{ items: ManagedRunSummary[] }> {
    return requestJson('/api/platform/v1/runs')
  },

  launchRun(payload: {
    spiderId: string
    solutionId: string
    dataSourceId?: string
    sealInput: boolean
    tasks: Array<Record<string, unknown>>
  }): Promise<ManagedRunSummary> {
    return requestJson('/api/platform/v1/runs', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  controlRun(runId: string, action: 'pause' | 'resume' | 'cancel'): Promise<unknown> {
    return requestJson(`/api/platform/v1/runs/${encodeURIComponent(runId)}/${action}`, {
      method: 'POST',
      body: JSON.stringify({}),
    })
  },

  getRunProgress(runId: string): Promise<RuntimeRunProgress> {
    return requestJson(`/api/platform/v1/runs/${encodeURIComponent(runId)}/progress`)
  },

  getRunTasks(runId: string, state?: string): Promise<{ items: RuntimeTaskItem[] }> {
    const query = state ? `?state=${encodeURIComponent(state)}` : ''
    return requestJson(`/api/platform/v1/runs/${encodeURIComponent(runId)}/tasks${query}`)
  },

  getTaskAttempts(taskId: string): Promise<{ items: RuntimeTaskAttempt[] }> {
    return requestJson(`/api/platform/v1/tasks/${encodeURIComponent(taskId)}/attempts`)
  },

  replayTask(taskId: string, reason: string): Promise<unknown> {
    return requestJson(`/api/platform/v1/tasks/${encodeURIComponent(taskId)}/replay`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
    })
  },

  createPlan(payload: Record<string, unknown>): Promise<unknown> {
    return requestJson('/api/platform/v1/plans', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  patchPlan(planId: string, payload: Record<string, unknown>): Promise<unknown> {
    return requestJson(`/api/platform/v1/plans/${encodeURIComponent(planId)}`, {
      method: 'PATCH',
      body: JSON.stringify(payload),
    })
  },

  queryProducts(params: {
    category?: string
    sku?: string
    minPrice?: number
    maxPrice?: number
    inStock?: boolean
    page?: number
    pageSize?: number
  }): Promise<PagedResult<EcommerceProductSnapshot>> {
    const q = new URLSearchParams()
    if (params.category) q.set('category', params.category)
    if (params.sku) q.set('sku', params.sku)
    if (params.minPrice !== undefined) q.set('minPrice', String(params.minPrice))
    if (params.maxPrice !== undefined) q.set('maxPrice', String(params.maxPrice))
    if (params.inStock !== undefined) q.set('inStock', String(params.inStock))
    q.set('page', String(params.page ?? 1))
    q.set('pageSize', String(params.pageSize ?? 50))
    return requestJson(`/api/platform/v1/ecommerce/products?${q.toString()}`)
  },

  getPriceHistory(sku: string): Promise<{ items: EcommercePriceHistory[] }> {
    return requestJson(`/api/platform/v1/ecommerce/products/${encodeURIComponent(sku)}/history`)
  },

  async exportProducts(format: 'csv' | 'ndjson', category?: string): Promise<void> {
    const token = getStoredToken()
    const q = new URLSearchParams({ format })
    if (category) q.set('category', category)
    const resp = await fetch(`/api/platform/v1/ecommerce/products/export?${q.toString()}`, {
      headers: token ? { Authorization: `Bearer ${token}` } : {},
    })
    if (!resp.ok) {
      throw new Error(`Export failed: HTTP ${resp.status}`)
    }
    const blob = await resp.blob()
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = `ecommerce-products.${format}`
    a.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
  },

  listAlertRules(): Promise<{ items: AlertRule[] }> {
    return requestJson('/api/platform/v1/alerts/rules')
  },

  createAlertRule(payload: Record<string, unknown>): Promise<AlertRule> {
    return requestJson('/api/platform/v1/alerts/rules', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  listAlertIncidents(): Promise<{ items: AlertIncident[] }> {
    return requestJson('/api/platform/v1/alerts/incidents')
  },

  registerSubscription(payload: Record<string, unknown>): Promise<unknown> {
    return requestJson('/api/platform/v1/subscriptions', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  },

  listAuditLogs(limit = 100): Promise<{ items: OperationAuditEntry[] }> {
    return requestJson(`/api/platform/v1/audit-logs?limit=${limit}`)
  },

  async streamRunEvents(
    runId: string,
    onEvent: (ev: { id?: string; event: string; data: string }) => void,
    signal: AbortSignal,
  ): Promise<void> {
    const token = getStoredToken()
    const resp = await fetch(`/api/platform/v1/runs/${encodeURIComponent(runId)}/events`, {
      headers: {
        Accept: 'text/event-stream',
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      },
      signal,
    })
    if (!resp.ok || !resp.body) {
      throw new Error(`SSE stream failed: HTTP ${resp.status}`)
    }
    const reader = resp.body.getReader()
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
  },
}
