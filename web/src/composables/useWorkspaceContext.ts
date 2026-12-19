import { computed, readonly, ref } from 'vue'
import { setWorkspaceRequestContextProvider } from '../api/client'
import type {
  PlatformUserSummary,
  RuntimeCapabilityFlags,
  RuntimeEnvironmentDescriptor,
  RuntimeMonitoringOverview,
  TimeRangePreset,
  UtcTimeRange,
} from '../types/platform'

const DEFAULT_RUNTIME_ID = 'default'
const RUNTIME_STORAGE_KEY = 'maguire_platform_runtime_id'
const TENANT_STORAGE_KEY = 'maguire_platform_tenant_id'

const PRESET_DURATIONS_MS: Record<Exclude<TimeRangePreset, 'custom'>, number> = {
  '15m': 15 * 60 * 1000,
  '1h': 60 * 60 * 1000,
  '6h': 6 * 60 * 60 * 1000,
  '24h': 24 * 60 * 60 * 1000,
  '7d': 7 * 24 * 60 * 60 * 1000,
}

function buildPresetRange(preset: Exclude<TimeRangePreset, 'custom'>, nowMs = Date.now()): UtcTimeRange {
  const durationMs = PRESET_DURATIONS_MS[preset]
  return {
    preset,
    fromUtc: new Date(nowMs - durationMs).toISOString(),
    toUtc: new Date(nowMs).toISOString(),
  }
}

function createEmptyCapabilities(): RuntimeCapabilityFlags {
  return {
    raw: {},
    product: 'Maguire',
    storageProvider: 'unknown',
    schemaVersion: null,
    supportsRunCatalog: false,
    supportsFailuresCatalog: false,
    supportsPlanExecutions: false,
    supportsResourcesSnapshot: false,
    supportsWorkerRunActivity: false,
    supportsRunAssets: false,
    supportsPackageUpload: false,
    ecommerceEnabled: false,
    coverage: 'legacy-id-only',
    discoveredAtUtc: null,
  }
}

function readStoredString(key: string): string | null {
  try {
    const val = sessionStorage.getItem(key)
    return val && val.trim().length > 0 ? val.trim() : null
  } catch {
    return null
  }
}

function writeStoredString(key: string, value: string | null): void {
  try {
    if (value && value.trim().length > 0) {
      sessionStorage.setItem(key, value.trim())
    } else {
      sessionStorage.removeItem(key)
    }
  } catch {
    // ignore storage quota errors
  }
}

function parseBoolFlag(obj: Record<string, unknown>, ...keys: string[]): boolean | undefined {
  for (const key of keys) {
    const val = obj[key]
    if (typeof val === 'boolean') return val
  }
  return undefined
}

function hasFeatureFlag(obj: Record<string, unknown>, ...featureNames: string[]): boolean {
  const features = obj.features
  if (!Array.isArray(features)) return false
  const lower = new Set(
    features
      .filter((f): f is string => typeof f === 'string')
      .map((f) => f.trim().toLowerCase()),
  )
  return featureNames.some((n) => lower.has(n.toLowerCase()))
}

function parseCapabilitiesFromOverview(overview: RuntimeMonitoringOverview): RuntimeCapabilityFlags {
  const raw = overview.capabilities ?? {}
  const product = typeof raw.product === 'string' && raw.product.trim() ? raw.product : 'Maguire'
  const storageProvider =
    typeof raw.storageProvider === 'string' && raw.storageProvider.trim() ? raw.storageProvider : 'unknown'
  const schemaVersion = typeof raw.schemaVersion === 'number' && Number.isFinite(raw.schemaVersion)
    ? raw.schemaVersion
    : null

  const supportsRunCatalog =
    parseBoolFlag(raw, 'supportsRunCatalog', 'runCatalog', 'f01') ??
    hasFeatureFlag(raw, 'runs-catalog', 'run-catalog')
  const supportsFailuresCatalog =
    parseBoolFlag(raw, 'supportsFailuresCatalog', 'failuresCatalog', 'f01') ??
    hasFeatureFlag(raw, 'failures-catalog')
  const supportsPlanExecutions =
    parseBoolFlag(raw, 'supportsPlanExecutions', 'planExecutions', 'f02') ??
    hasFeatureFlag(raw, 'plan-executions', 'plans-catalog')
  const supportsResourcesSnapshot =
    parseBoolFlag(raw, 'supportsResourcesSnapshot', 'resourcesSnapshot', 'f03') ??
    hasFeatureFlag(raw, 'resources-snapshot')
  const supportsWorkerRunActivity =
    parseBoolFlag(raw, 'supportsWorkerRunActivity', 'supportsWorkerActivity', 'workerRunActivity', 'f04') ??
    (hasFeatureFlag(raw, 'worker-activity', 'run-workers') ||
      (parseBoolFlag(raw, 'supportsWorkerActivity') === true && parseBoolFlag(raw, 'supportsRunWorkers') !== false))
  const supportsRunAssets =
    parseBoolFlag(raw, 'supportsRunAssets', 'runAssets', 'f05') ??
    hasFeatureFlag(raw, 'run-assets')
  const supportsPackageUpload =
    parseBoolFlag(raw, 'supportsPackageUpload', 'packageUpload', 'f06') ??
    hasFeatureFlag(raw, 'package-uploads', 'package-upload')

  let ecommerceEnabled = parseBoolFlag(raw, 'ecommerceEnabled')
  if (ecommerceEnabled === undefined && raw.solutions && typeof raw.solutions === 'object') {
    const solutions = raw.solutions as Record<string, unknown>
    if (solutions.ecommerce && typeof solutions.ecommerce === 'object') {
      const ecommerce = solutions.ecommerce as Record<string, unknown>
      ecommerceEnabled = parseBoolFlag(ecommerce, 'enabled')
    }
  }

  const supportedCount = [
    supportsRunCatalog,
    supportsFailuresCatalog,
    supportsPlanExecutions,
    supportsResourcesSnapshot,
    supportsWorkerRunActivity,
    supportsRunAssets,
    supportsPackageUpload,
  ].filter(Boolean).length

  const coverage =
    supportedCount === 7 ? 'complete' : supportedCount > 0 ? 'partial' : 'legacy-id-only'

  return {
    raw,
    product,
    storageProvider,
    schemaVersion,
    supportsRunCatalog,
    supportsFailuresCatalog,
    supportsPlanExecutions,
    supportsResourcesSnapshot,
    supportsWorkerRunActivity,
    supportsRunAssets,
    supportsPackageUpload,
    ecommerceEnabled: ecommerceEnabled ?? false,
    coverage,
    discoveredAtUtc: new Date().toISOString(),
  }
}

// Singleton workspace state so router guards, charts, API client, and views stay strictly consistent.
const runtimeId = ref<string>(readStoredString(RUNTIME_STORAGE_KEY) ?? DEFAULT_RUNTIME_ID)
const runtimes = ref<RuntimeEnvironmentDescriptor[]>([
  {
    runtimeId: DEFAULT_RUNTIME_ID,
    name: 'Default Runtime',
    baseUrl: null,
    enabled: true,
    isDefault: true,
    healthState: 'configured',
  },
])

const tenantId = ref<string>(readStoredString(TENANT_STORAGE_KEY) ?? '')
const availableTenants = ref<string[]>([])
const user = ref<PlatformUserSummary | null>(null)
const capabilities = ref<RuntimeCapabilityFlags>(createEmptyCapabilities())
const timeRange = ref<UtcTimeRange>(buildPresetRange('1h'))
const refreshTick = ref(0)
const contextEpoch = ref(0)
const lastContextSwitchReason = ref<string | null>(null)

const activeAbortControllers = new Set<AbortController>()
const activeStreamDisposers = new Set<() => void>()

function createScopedAbortSignal(externalSignal?: AbortSignal): {
  signal: AbortSignal
  release: () => void
} {
  const controller = new AbortController()
  activeAbortControllers.add(controller)

  const onExternalAbort = () => {
    if (!controller.signal.aborted) {
      controller.abort(externalSignal?.reason)
    }
  }

  if (externalSignal) {
    if (externalSignal.aborted) {
      controller.abort(externalSignal.reason)
    } else {
      externalSignal.addEventListener('abort', onExternalAbort, { once: true })
    }
  }

  let released = false
  const release = () => {
    if (released) return
    released = true
    activeAbortControllers.delete(controller)
    if (externalSignal) {
      externalSignal.removeEventListener('abort', onExternalAbort)
    }
  }

  controller.signal.addEventListener('abort', release, { once: true })
  return { signal: controller.signal, release }
}

function registerScopedStream(closeFn: () => void): () => void {
  activeStreamDisposers.add(closeFn)
  let disposed = false
  return () => {
    if (disposed) return
    disposed = true
    activeStreamDisposers.delete(closeFn)
  }
}

function abortAllScopedActivity(reason: string): void {
  lastContextSwitchReason.value = reason

  const controllers = Array.from(activeAbortControllers)
  activeAbortControllers.clear()
  for (const controller of controllers) {
    if (!controller.signal.aborted) {
      controller.abort(new DOMException(`Aborted due to ${reason}`, 'AbortError'))
    }
  }

  const disposers = Array.from(activeStreamDisposers)
  activeStreamDisposers.clear()
  for (const dispose of disposers) {
    try {
      dispose()
    } catch {
      // keep closing remaining SSE streams even if one disposer throws
    }
  }
}

setWorkspaceRequestContextProvider(() => ({
  runtimeId: runtimeId.value,
  tenantId: tenantId.value,
  createScopedSignal: createScopedAbortSignal,
}))

const ecommerceEnabled = computed(() => capabilities.value.ecommerceEnabled)

function isCurrentEpoch(capturedEpoch: number): boolean {
  return contextEpoch.value === capturedEpoch
}

function setUser(nextUser: PlatformUserSummary | null): void {
  user.value = nextUser
  if (nextUser) {
    const nextTenant = tenantId.value && availableTenants.value.includes(tenantId.value)
      ? tenantId.value
      : nextUser.tenantId
    if (!availableTenants.value.includes(nextUser.tenantId)) {
      availableTenants.value = [nextUser.tenantId, ...availableTenants.value]
    }
    if (!tenantId.value || tenantId.value !== nextTenant) {
      tenantId.value = nextTenant
      writeStoredString(TENANT_STORAGE_KEY, nextTenant)
    }
  }
}

function registerAvailableTenants(tenants: string[]): void {
  const merged = new Set<string>()
  if (user.value?.tenantId) merged.add(user.value.tenantId)
  if (tenantId.value) merged.add(tenantId.value)
  for (const t of tenants) {
    const trimmed = t.trim()
    if (trimmed) merged.add(trimmed)
  }
  availableTenants.value = Array.from(merged)
}

function setRuntimes(nextRuntimes: RuntimeEnvironmentDescriptor[]): void {
  if (!nextRuntimes.length) return
  runtimes.value = nextRuntimes
  if (!nextRuntimes.some((r) => r.runtimeId === runtimeId.value && r.enabled)) {
    const fallback = nextRuntimes.find((r) => r.isDefault && r.enabled) ?? nextRuntimes.find((r) => r.enabled)
    if (fallback) {
      setRuntimeId(fallback.runtimeId)
    }
  }
}

function setRuntimeId(nextRuntimeId: string): boolean {
  const trimmed = nextRuntimeId.trim()
  if (!trimmed || trimmed === runtimeId.value) return false
  abortAllScopedActivity('runtime-switch')
  runtimeId.value = trimmed
  writeStoredString(RUNTIME_STORAGE_KEY, trimmed)
  capabilities.value = createEmptyCapabilities()
  contextEpoch.value += 1
  refreshTick.value += 1
  return true
}

function setTenantId(nextTenantId: string): boolean {
  const trimmed = nextTenantId.trim()
  if (!trimmed || trimmed === tenantId.value) return false
  abortAllScopedActivity('tenant-switch')
  tenantId.value = trimmed
  writeStoredString(TENANT_STORAGE_KEY, trimmed)
  if (!availableTenants.value.includes(trimmed)) {
    availableTenants.value = [...availableTenants.value, trimmed]
  }
  contextEpoch.value += 1
  refreshTick.value += 1
  return true
}

function setTimeRangePreset(preset: Exclude<TimeRangePreset, 'custom'>): void {
  timeRange.value = buildPresetRange(preset)
}

function setCustomUtcRange(fromUtc: string, toUtc: string): boolean {
  const fromMs = Date.parse(fromUtc)
  const toMs = Date.parse(toUtc)
  if (!Number.isFinite(fromMs) || !Number.isFinite(toMs) || fromMs >= toMs) {
    return false
  }
  timeRange.value = {
    preset: 'custom',
    fromUtc: new Date(fromMs).toISOString(),
    toUtc: new Date(toMs).toISOString(),
  }
  return true
}

function triggerManualRefresh(): void {
  if (timeRange.value.preset !== 'custom') {
    timeRange.value = buildPresetRange(timeRange.value.preset)
  }
  refreshTick.value += 1
}

function applyWorkspaceCapabilitiesFromOverview(overview: RuntimeMonitoringOverview): void {
  capabilities.value = parseCapabilitiesFromOverview(overview)
}

function clearOnLogout(): void {
  abortAllScopedActivity('logout')
  user.value = null
  tenantId.value = ''
  availableTenants.value = []
  capabilities.value = createEmptyCapabilities()
  writeStoredString(TENANT_STORAGE_KEY, null)
  contextEpoch.value += 1
}

function hasPermission(permission?: string): boolean {
  if (!permission) return true
  const current = user.value
  if (!current) return false
  const role = current.role.toLowerCase()
  if (role === 'platformadmin' || role === 'admin' || role === 'superadmin') return true
  return current.permissions.includes('*') || current.permissions.includes(permission)
}

function createViewStorageKey(routeKey: string): string {
  return `maguire:ws:${runtimeId.value}:${tenantId.value || 'none'}:${routeKey}`
}

export function useWorkspaceContext() {
  return {
    runtimeId: readonly(runtimeId),
    runtimes: readonly(runtimes),
    tenantId: readonly(tenantId),
    availableTenants: readonly(availableTenants),
    user: readonly(user),
    capabilities: readonly(capabilities),
    ecommerceEnabled,
    timeRange: readonly(timeRange),
    refreshTick: readonly(refreshTick),
    contextEpoch: readonly(contextEpoch),
    lastContextSwitchReason: readonly(lastContextSwitchReason),
    createScopedAbortSignal,
    registerScopedStream,
    abortAllScopedActivity,
    isCurrentEpoch,
    setUser,
    registerAvailableTenants,
    setRuntimes,
    setRuntimeId,
    setTenantId,
    setTimeRangePreset,
    setCustomUtcRange,
    triggerManualRefresh,
    applyWorkspaceCapabilitiesFromOverview,
    clearOnLogout,
    hasPermission,
    createViewStorageKey,
    getActiveScopedCounts: () => ({
      requests: activeAbortControllers.size,
      streams: activeStreamDisposers.size,
    }),
  }
}
