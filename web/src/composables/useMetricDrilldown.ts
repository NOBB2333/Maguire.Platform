import type { RouteLocationNormalizedLoaded, Router } from 'vue-router'
import type {
  DrilldownPayload,
  PlatformRouteName,
  PlatformViewState,
  UtcTimeRange,
} from '../types/platform'
import { useWorkspaceContext } from './useWorkspaceContext'

const VIEW_STATE_PREFIX = 'maguire:viewstate:'
const MAX_STORED_VIEW_STATES = 30
const VIEW_STATE_INDEX_KEY = 'maguire:viewstate:index'
const MAX_PARAM_LENGTH = 512

const FORBIDDEN_KEYS = new Set(['__proto__', 'constructor', 'prototype'])

export const ALLOWED_DRILLDOWN_ROUTES: ReadonlySet<PlatformRouteName> = new Set<PlatformRouteName>([
  'overview',
  'spiders',
  'spider-detail',
  'packages',
  'runs',
  'run-detail',
  'plans',
  'plan-detail',
  'failures',
  'cluster',
  'worker-detail',
  'datasources',
  'activity',
  'results',
  'open-api',
  'open-api-app-detail',
  'alerts',
  'settings',
  'ecommerce',
])

const UNSAFE_URL_SCHEME_RE = /^(?:javascript|data|vbscript|file):/i
const ABSOLUTE_OR_PROTOCOL_REL_URL_RE = /^(?:[a-z][a-z0-9+.-]*:|\/\/)/i

function isSafeStringValue(value: unknown): value is string {
  if (typeof value !== 'string') return false
  if (value.length > MAX_PARAM_LENGTH) return false
  if (UNSAFE_URL_SCHEME_RE.test(value.trim())) return false
  return true
}

function isSafeRouteParamValue(value: unknown): value is string {
  if (!isSafeStringValue(value)) return false
  const trimmed = value.trim()
  if (!trimmed) return false
  // Disallow embedding arbitrary URLs inside dynamic route params or query redirect targets.
  if (ABSOLUTE_OR_PROTOCOL_REL_URL_RE.test(trimmed)) return false
  return true
}

function isValidIsoUtc(value: unknown): value is string {
  if (typeof value !== 'string') return false
  const parsed = Date.parse(value)
  return Number.isFinite(parsed)
}

function sanitizeStringRecord(
  input: unknown,
  validator: (value: unknown) => value is string,
): Record<string, string> | undefined {
  if (!input || typeof input !== 'object' || Array.isArray(input)) return undefined
  const out: Record<string, string> = {}
  let count = 0
  for (const [key, value] of Object.entries(input)) {
    if (FORBIDDEN_KEYS.has(key) || count >= 32) continue
    if (!key || key.length > 64) continue
    if (!validator(value)) continue
    out[key] = value
    count += 1
  }
  return count > 0 ? out : undefined
}

function sanitizeLegendState(input: unknown): Record<string, boolean> | undefined {
  if (!input || typeof input !== 'object' || Array.isArray(input)) return undefined
  const out: Record<string, boolean> = {}
  let count = 0
  for (const [key, value] of Object.entries(input)) {
    if (FORBIDDEN_KEYS.has(key) || count >= 64) continue
    if (typeof value === 'boolean') {
      out[key] = value
      count += 1
    }
  }
  return count > 0 ? out : undefined
}

/**
 * Validates and sanitizes structured chart/card drilldown payloads.
 * Strictly forbids arbitrary URL strings embedded in chart points; only allowlisted
 * internal Vue Router route names and typed UTC timestamps/filters are accepted.
 */
export function validateDrilldownPayload(raw: unknown): DrilldownPayload | null {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    return null
  }
  const candidate = raw as Record<string, unknown>

  // Reject payloads trying to pass raw external/arbitrary redirect URLs directly.
  if (typeof candidate.url === 'string' || typeof candidate.href === 'string') {
    return null
  }

  const targetRouteName = candidate.targetRouteName
  if (typeof targetRouteName !== 'string' || !ALLOWED_DRILLDOWN_ROUTES.has(targetRouteName as PlatformRouteName)) {
    return null
  }

  const fromUtc = isValidIsoUtc(candidate.fromUtc) ? new Date(Date.parse(candidate.fromUtc)).toISOString() : undefined
  const toUtc = isValidIsoUtc(candidate.toUtc) ? new Date(Date.parse(candidate.toUtc)).toISOString() : undefined
  if ((fromUtc && !toUtc) || (!fromUtc && toUtc)) {
    return null
  }
  if (fromUtc && toUtc && Date.parse(fromUtc) >= Date.parse(toUtc)) {
    return null
  }

  const asOfUtc = isValidIsoUtc(candidate.asOfUtc) ? new Date(Date.parse(candidate.asOfUtc)).toISOString() : undefined

  const params = sanitizeStringRecord(candidate.params, isSafeRouteParamValue)
  const query = sanitizeStringRecord(candidate.query, (val): val is string => {
    if (!isSafeStringValue(val)) return false
    const trimmed = val.trim()
    if (trimmed.startsWith('//') || UNSAFE_URL_SCHEME_RE.test(trimmed)) return false
    // Prevent redirect-like query fields carrying external URLs.
    if (/^https?:\/\//i.test(trimmed)) return false
    return true
  })

  const legendState = sanitizeLegendState(candidate.legendState)
  const sourceCard = isSafeRouteParamValue(candidate.sourceCard) ? candidate.sourceCard : undefined
  const label = isSafeStringValue(candidate.label) ? candidate.label : undefined

  return {
    targetRouteName: targetRouteName as PlatformRouteName,
    params,
    query,
    fromUtc,
    toUtc,
    asOfUtc,
    legendState,
    sourceCard,
    label,
  }
}

function readIndex(): string[] {
  try {
    const raw = sessionStorage.getItem(VIEW_STATE_INDEX_KEY)
    if (!raw) return []
    const parsed = JSON.parse(raw)
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === 'string') : []
  } catch {
    return []
  }
}

function writeIndex(keys: string[]): void {
  try {
    sessionStorage.setItem(VIEW_STATE_INDEX_KEY, JSON.stringify(keys))
  } catch {
    // ignore storage quota errors
  }
}

export function saveViewState(scopedKey: string, snapshot: Partial<PlatformViewState>): void {
  try {
    const storageKey = `${VIEW_STATE_PREFIX}${scopedKey}`
    const existing = restoreViewState(scopedKey)
    const merged: PlatformViewState = {
      ...existing,
      ...snapshot,
      savedAtUtc: new Date().toISOString(),
    }
    sessionStorage.setItem(storageKey, JSON.stringify(merged))

    const index = readIndex().filter((k) => k !== scopedKey)
    index.push(scopedKey)
    while (index.length > MAX_STORED_VIEW_STATES) {
      const evicted = index.shift()
      if (evicted) {
        sessionStorage.removeItem(`${VIEW_STATE_PREFIX}${evicted}`)
      }
    }
    writeIndex(index)
  } catch {
    // ignore storage errors
  }
}

export function restoreViewState(scopedKey: string): PlatformViewState | null {
  try {
    const raw = sessionStorage.getItem(`${VIEW_STATE_PREFIX}${scopedKey}`)
    if (!raw) return null
    const parsed = JSON.parse(raw) as PlatformViewState
    return parsed && typeof parsed === 'object' ? parsed : null
  } catch {
    return null
  }
}

export function clearViewState(scopedKey: string): void {
  try {
    sessionStorage.removeItem(`${VIEW_STATE_PREFIX}${scopedKey}`)
    writeIndex(readIndex().filter((k) => k !== scopedKey))
  } catch {
    // ignore storage errors
  }
}

export function formatUtcHalfOpen(fromUtc?: string, toUtc?: string): string {
  if (!fromUtc || !toUtc) return ''
  const fmt = (iso: string) => iso.replace('T', ' ').replace(/\.\d+Z$/, 'Z')
  return `[${fmt(fromUtc)}, ${fmt(toUtc)})`
}

export interface ParsedDrilldownContext {
  fromUtc?: string
  toUtc?: string
  asOfUtc?: string
  fromCard?: string
  filters: Record<string, string>
  hasHistoricalWindow: boolean
  hasRealtimeObservation: boolean
  windowLabel: string
}

export function parseDrilldownContextFromRoute(route: RouteLocationNormalizedLoaded): ParsedDrilldownContext {
  const filters: Record<string, string> = {}
  let fromUtc: string | undefined
  let toUtc: string | undefined
  let asOfUtc: string | undefined
  let fromCard: string | undefined

  for (const [key, rawVal] of Object.entries(route.query)) {
    const val = Array.isArray(rawVal) ? rawVal[0] : rawVal
    if (typeof val !== 'string' || !val.trim()) continue
    if (key === 'fromUtc' && isValidIsoUtc(val)) {
      fromUtc = new Date(Date.parse(val)).toISOString()
    } else if (key === 'toUtc' && isValidIsoUtc(val)) {
      toUtc = new Date(Date.parse(val)).toISOString()
    } else if (key === 'asOfUtc' && isValidIsoUtc(val)) {
      asOfUtc = new Date(Date.parse(val)).toISOString()
    } else if (key === 'fromCard' && isSafeRouteParamValue(val)) {
      fromCard = val
    } else if (isSafeStringValue(val)) {
      filters[key] = val
    }
  }

  const hasHistoricalWindow = Boolean(fromUtc && toUtc && Date.parse(fromUtc) < Date.parse(toUtc))
  if (!hasHistoricalWindow) {
    fromUtc = undefined
    toUtc = undefined
  }

  return {
    fromUtc,
    toUtc,
    asOfUtc,
    fromCard,
    filters,
    hasHistoricalWindow,
    hasRealtimeObservation: Boolean(asOfUtc),
    windowLabel: hasHistoricalWindow ? formatUtcHalfOpen(fromUtc, toUtc) : '',
  }
}

export interface DrilldownResult {
  ok: boolean
  reason?: string
}

export function useMetricDrilldown(routerInstance?: Router) {
  const workspace = useWorkspaceContext()

  function getSnapshotKey(route: RouteLocationNormalizedLoaded): string {
    return workspace.createViewStorageKey(route.fullPath)
  }

  async function drilldown(
    rawPayload: unknown,
    options?: {
      router?: Router
      sourceRoute?: RouteLocationNormalizedLoaded
      currentLegendState?: Record<string, boolean>
      currentFilters?: Record<string, string>
      currentCursor?: string | null
      currentTimeRange?: UtcTimeRange
    },
  ): Promise<DrilldownResult> {
    const validated = validateDrilldownPayload(rawPayload)
    if (!validated) {
      return { ok: false, reason: '非法跳转目标：仅允许内部受控路由与结构化参数。' }
    }

    if (validated.targetRouteName === 'ecommerce' && !workspace.ecommerceEnabled.value) {
      return { ok: false, reason: '电商示例模块已关闭，无法跳转至电商视图。' }
    }

    const activeRouter = options?.router ?? routerInstance
    if (!activeRouter) {
      return { ok: false, reason: '路由实例不可用。' }
    }

    // Save current view snapshot so browser Back restores legend, time range, filters, cursor, and scrollY.
    const sourceRoute = options?.sourceRoute ?? activeRouter.currentRoute.value
    const legendToSave = options?.currentLegendState ?? validated.legendState
    saveViewState(getSnapshotKey(sourceRoute), {
      legendState: legendToSave,
      timeRange: options?.currentTimeRange ?? { ...workspace.timeRange.value },
      filters: options?.currentFilters,
      cursor: options?.currentCursor ?? null,
      scrollY: typeof window !== 'undefined' ? window.scrollY : 0,
    })

    const query: Record<string, string> = { ...(validated.query ?? {}) }
    if (validated.fromUtc && validated.toUtc) {
      query.fromUtc = validated.fromUtc
      query.toUtc = validated.toUtc
    }
    if (validated.asOfUtc) {
      query.asOfUtc = validated.asOfUtc
    }
    if (validated.sourceCard) {
      query.fromCard = validated.sourceCard
    }

    await activeRouter.push({
      name: validated.targetRouteName,
      params: validated.params,
      query,
    })
    return { ok: true }
  }

  function restoreCurrentViewState(route: RouteLocationNormalizedLoaded): PlatformViewState | null {
    return restoreViewState(getSnapshotKey(route))
  }

  return {
    validateDrilldownPayload,
    drilldown,
    saveViewState,
    restoreViewState,
    restoreCurrentViewState,
    clearViewState,
    parseDrilldownContextFromRoute,
    formatUtcHalfOpen,
  }
}
