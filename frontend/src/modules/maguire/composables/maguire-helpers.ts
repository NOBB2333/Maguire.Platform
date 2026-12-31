/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { Tone } from '@xihan-ui/core'

export type JsonRecord = Record<string, unknown>

/** 判断未知值是否为普通对象记录 */
export function isRecord(value: unknown): value is JsonRecord {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

/** 将远端未知载荷安全规整为对象数组，按候选键依次拆箱 */
export function extractRecordList(payload: unknown, keys: readonly string[] = ['items', 'data', 'rows', 'list']): JsonRecord[] {
  if (Array.isArray(payload))
    return payload.filter(isRecord)
  if (!isRecord(payload))
    return []
  for (const key of keys) {
    const candidate = payload[key]
    if (Array.isArray(candidate))
      return candidate.filter(isRecord)
  }
  return []
}

/** 按候选键从对象读取首个非空字符串 */
export function pickString(source: unknown, keys: readonly string[], fallback = ''): string {
  if (!isRecord(source))
    return fallback
  for (const key of keys) {
    const raw = source[key]
    if (typeof raw === 'string' && raw.trim() !== '')
      return raw
    if (typeof raw === 'number' && Number.isFinite(raw))
      return String(raw)
  }
  return fallback
}

/** 按候选键从对象读取首个有限数值，没有则返回回退值 */
export function pickNumber(source: unknown, keys: readonly string[], fallback: number | null = null): number | null {
  if (!isRecord(source))
    return fallback
  for (const key of keys) {
    const raw = source[key]
    if (typeof raw === 'number' && Number.isFinite(raw))
      return raw
    if (typeof raw === 'string' && raw.trim() !== '') {
      const parsed = Number(raw)
      if (Number.isFinite(parsed))
        return parsed
    }
  }
  return fallback
}

/** 按候选键从对象读取布尔值 */
export function pickBoolean(source: unknown, keys: readonly string[], fallback = false): boolean {
  if (!isRecord(source))
    return fallback
  for (const key of keys) {
    const raw = source[key]
    if (typeof raw === 'boolean')
      return raw
    if (raw === 'true')
      return true
    if (raw === 'false')
      return false
  }
  return fallback
}

/** 按候选键读取子对象 */
export function pickRecord(source: unknown, keys: readonly string[]): JsonRecord | null {
  if (!isRecord(source))
    return null
  for (const key of keys) {
    const raw = source[key]
    if (isRecord(raw))
      return raw
  }
  return null
}

/** 按候选键读取字符串数组 */
export function pickStringArray(source: unknown, keys: readonly string[]): string[] {
  if (!isRecord(source))
    return []
  for (const key of keys) {
    const raw = source[key]
    if (Array.isArray(raw))
      return raw.map(item => String(item)).filter(Boolean)
  }
  return []
}

/** 安全解析 JSON 文本，非法或为空时返回回退值 */
export function safeParseJson<T>(raw: string | null | undefined, fallback: T): T {
  if (!raw || raw.trim() === '')
    return fallback
  try {
    return JSON.parse(raw) as T
  }
  catch {
    return fallback
  }
}

/** 序列化未知对象为格式化 JSON 文本 */
export function toPrettyJson(value: unknown): string {
  if (value === null || value === undefined)
    return ''
  if (typeof value === 'string') {
    try {
      return JSON.stringify(JSON.parse(value), null, 2)
    }
    catch {
      return value
    }
  }
  try {
    return JSON.stringify(value, null, 2)
  }
  catch {
    return String(value)
  }
}

/** 格式化毫秒耗时，自动切换 ms / s / m */
export function formatDurationMs(ms: number | null | undefined): string {
  if (ms === null || ms === undefined || !Number.isFinite(ms))
    return '-'
  if (ms < 1000)
    return `${Math.round(ms)} ms`
  if (ms < 60_000) {
    return `${(ms / 1000).toFixed(ms < 10_000
      ? 2
      : 1)} s`
  }
  const minutes = Math.floor(ms / 60_000)
  const seconds = Math.round((ms % 60_000) / 1000)
  return `${minutes}m ${seconds}s`
}

/** 紧凑格式化整数计数 */
export function formatCount(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value))
    return '-'
  return new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 }).format(value)
}

/** 格式化百分比（入参为 0-100 区间或 0-1 小数时按 autoScale 换算） */
export function formatPercent(value: number | null | undefined, isRatio = false): string {
  if (value === null || value === undefined || !Number.isFinite(value))
    return '-'
  const pct = isRatio
    ? value * 100
    : value
  return `${pct.toFixed(1)}%`
}

/** 运行时健康状态映射为语气 */
export function healthTone(state: string | null | undefined): Tone {
  const normalized = (state ?? '').toLowerCase()
  if (normalized === 'healthy' || normalized === 'ok' || normalized === 'online' || normalized === 'ready')
    return 'success'
  if (normalized === 'degraded' || normalized === 'draining' || normalized === 'warning' || normalized === 'partial')
    return 'warning'
  if (normalized === 'unhealthy' || normalized === 'offline' || normalized === 'error' || normalized === 'failed' || normalized === 'dead' || normalized === 'unreachable')
    return 'danger'
  return 'neutral'
}

/** 数据覆盖度状态映射为语气 */
export function coverageTone(coverage: string | null | undefined): Tone {
  const normalized = (coverage ?? '').toLowerCase()
  if (normalized === 'complete' || normalized === 'full')
    return 'success'
  if (normalized === 'partial' || normalized === 'degraded')
    return 'warning'
  if (normalized === 'unavailable' || normalized === 'empty' || normalized === 'none')
    return 'danger'
  return 'info'
}

/** 通用任务/运行/告警状态映射为语气 */
export function statusTone(status: string | null | undefined): Tone {
  const normalized = (status ?? '').toLowerCase()
  if ([
    'running',
    'active',
    'ok',
    'succeeded',
    'completed',
    'delivered',
    'fired',
    'resolved',
    'balanced',
    'available',
    'loaded',
    'enabled',
    'healthy',
    'completedwitherrors',
  ].includes(normalized)) {
    return normalized === 'completedwitherrors'
      ? 'warning'
      : 'success'
  }
  if ([
    'paused',
    'draining',
    'pending',
    'queued',
    'waiting',
    'retrywait',
    'inflight',
    'acked',
    'warning',
    'misfireskipped',
    'overlapactiverun',
    'partial',
    'stale',
    'degraded',
    'dry_run',
    'skipped',
    'replacecancelactive',
  ].includes(normalized)) {
    return 'warning'
  }
  if ([
    'failed',
    'dead',
    'deadletter',
    'cancelled',
    'canceled',
    'rejected',
    'error',
    'critical',
    'open',
    'unloadfailed',
    'loadfailed',
    'validationfailed',
    'revoked',
    'missing',
    'unbalanced',
    'unavailable',
    'drift',
  ].includes(normalized)) {
    return 'danger'
  }
  if ([
    'info',
    'scheduled',
    'registered',
    'async',
    'storedquery',
    'realtimeinvoke',
    'asyncjob',
  ].includes(normalized)) {
    return 'info'
  }
  return 'neutral'
}

/** 告警严重度映射为语气 */
export function severityTone(severity: string | null | undefined): Tone {
  const normalized = (severity ?? '').toLowerCase()
  if (normalized === 'critical' || normalized === 'error' || normalized === 'high' || normalized === 'p1')
    return 'danger'
  if (normalized === 'warning' || normalized === 'warn' || normalized === 'medium' || normalized === 'p2')
    return 'warning'
  if (normalized === 'info' || normalized === 'low')
    return 'info'
  return 'neutral'
}

/** 单调递增请求序号守卫，防止过期响应覆盖新状态或误弹错误提示 */
export interface RequestGuard {
  /** 签发并返回新的请求序号 */
  next: () => number
  /** 判断传入序号是否仍为最新请求 */
  isLatest: (ticket: number) => boolean
  /** 作废当前所有在途请求 */
  invalidate: () => void
}

/** 创建一个单调递增的请求序号守卫实例 */
export function createRequestGuard(): RequestGuard {
  let seq = 0
  return {
    next: () => ++seq,
    isLatest: (ticket: number) => ticket === seq,
    invalidate: () => {
      seq += 1
    },
  }
}

/** 判断标识是否可作为有效业务主键进行跳转或查询（过滤空串与占位符 '-'） */
export function isActionableId(id: string | null | undefined): id is string {
  if (typeof id !== 'string')
    return false
  const trimmed = id.trim()
  return trimmed !== '' && trimmed !== '-'
}

/** 规范化后的运行列表项（适配宿主嵌套 { run, taskCounts } 载荷与直出对象） */
export interface NormalizedRunItem {
  runId: string
  spiderId: string
  spiderVersion: string
  state: string
  pauseMode: string
  commandRevision: number
  discoveredCount: number
  duplicateCount: number
  isInputSealed: boolean
  sourceKind: string
  planId: string
  startedAtUtc: string
  createdAtUtc: string
  succeededCount: number
  deadCount: number
  activeTaskCount: number
  totalMaterializedTaskCount: number
  raw: JsonRecord
}

/** 将宿主 `/v1/runs` 单条载荷规范化为扁平运行模型；缺失有效 runId 时返回 null */
export function normalizeRunItem(raw: unknown): NormalizedRunItem | null {
  if (!isRecord(raw))
    return null
  const runNode = pickRecord(raw, ['run']) ?? raw
  const countsNode = pickRecord(raw, ['taskCounts'])
  const runId = pickString(runNode, ['runId', 'id'], '')
  if (!isActionableId(runId))
    return null

  const discoveredCount = pickNumber(runNode, ['discoveredCount', 'discoveredTasks', 'totalTasks'], 0) ?? 0
  const succeededCount = pickNumber(countsNode, ['succeededCount'], pickNumber(runNode, ['succeededCount', 'completedTasks', 'succeededTasks'], 0)) ?? 0
  const deadCount = pickNumber(countsNode, ['deadCount'], pickNumber(runNode, ['deadCount', 'failedTasks', 'deadTasks'], 0)) ?? 0
  const activeTaskCount = pickNumber(countsNode, ['activeTaskCount'], pickNumber(runNode, ['activeTaskCount', 'runningTasks', 'inFlightTasks'], 0)) ?? 0
  const totalMaterializedTaskCount = pickNumber(countsNode, ['totalMaterializedTaskCount'], succeededCount + deadCount + activeTaskCount) ?? 0

  return {
    runId,
    spiderId: pickString(runNode, ['spiderId', 'spider'], ''),
    spiderVersion: pickString(runNode, ['spiderVersion'], ''),
    state: pickString(runNode, ['state', 'status'], 'Unknown'),
    pauseMode: pickString(runNode, ['pauseMode'], ''),
    commandRevision: pickNumber(runNode, ['commandRevision', 'revision', 'version'], 0) ?? 0,
    discoveredCount,
    duplicateCount: pickNumber(runNode, ['duplicateCount'], 0) ?? 0,
    isInputSealed: pickBoolean(runNode, ['isInputSealed'], false),
    sourceKind: pickString(runNode, ['sourceKind'], ''),
    planId: pickString(runNode, ['planId'], ''),
    startedAtUtc: pickString(runNode, ['startedAtUtc'], ''),
    createdAtUtc: pickString(runNode, ['createdAtUtc', 'createdAt'], ''),
    succeededCount,
    deadCount,
    activeTaskCount,
    totalMaterializedTaskCount,
    raw,
  }
}

/** 规范化后的运行进度快照（适配宿主 RunProgressDto） */
export interface NormalizedRunProgress {
  discovered: number
  admitted: number
  duplicate: number
  ready: number
  leased: number
  running: number
  retryWait: number
  unexpanded: number
  transferPending: number
  succeeded: number
  dead: number
  cancelled: number
  oldestWaitingMs: number | null
  isInputSealed: boolean
  completionPercentage: number | null
  throughputPerSecond: number | null
}

/** 将宿主 `/v1/runs/{id}/progress` 载荷规范化为强类型进度对象 */
export function normalizeRunProgress(raw: unknown): NormalizedRunProgress {
  const isInputSealed = pickBoolean(raw, ['isInputSealed'], false)
  const completionPct = isInputSealed
    ? pickNumber(raw, ['completionPercentage'], null)
    : null
  return {
    discovered: pickNumber(raw, ['discovered', 'discoveredCount', 'discoveredTasks'], 0) ?? 0,
    admitted: pickNumber(raw, ['admitted'], 0) ?? 0,
    duplicate: pickNumber(raw, ['duplicate', 'duplicateCount'], 0) ?? 0,
    ready: pickNumber(raw, ['ready'], 0) ?? 0,
    leased: pickNumber(raw, ['leased'], 0) ?? 0,
    running: pickNumber(raw, ['running', 'runningTasks'], 0) ?? 0,
    retryWait: pickNumber(raw, ['retryWait'], 0) ?? 0,
    unexpanded: pickNumber(raw, ['unexpanded'], 0) ?? 0,
    transferPending: pickNumber(raw, ['transferPending'], 0) ?? 0,
    succeeded: pickNumber(raw, ['succeeded', 'succeededCount', 'completedTasks'], 0) ?? 0,
    dead: pickNumber(raw, ['dead', 'deadCount', 'failedTasks'], 0) ?? 0,
    cancelled: pickNumber(raw, ['cancelled'], 0) ?? 0,
    oldestWaitingMs: pickNumber(raw, ['oldestWaitingMs', 'maxWaitAgeMs'], null),
    isInputSealed,
    completionPercentage: completionPct,
    throughputPerSecond: pickNumber(raw, ['throughputPerSecond'], null),
  }
}

/** 规范化后的失败目录条目（适配宿主 FailureCatalogEntryDto） */
export interface NormalizedFailureItem {
  rowKey: string
  failureEventId: number | null
  eventKind: string
  taskId: string
  runId: string
  spiderId: string
  spiderVersion: string
  businessKey: string
  currentTaskState: string
  attemptEpoch: number
  errorCategory: string
  errorMessage: string
  occurredAtUtc: string
  workerId: string
  raw: JsonRecord
}

/** 将宿主 `/v1/failures` 单条记录规范化为强类型失败模型 */
export function normalizeFailureItem(raw: unknown, fallbackIndex = 0): NormalizedFailureItem {
  const source = isRecord(raw)
    ? raw
    : {}
  const taskId = pickString(source, ['taskId', 'id'], `task-${fallbackIndex}`)
  const attemptEpoch = pickNumber(source, ['attemptEpoch', 'attempt', 'attemptCount'], 0) ?? 0
  const failureEventId = pickNumber(source, ['failureEventId'], null)
  const occurredAtUtc = pickString(source, [
    'occurredAtUtc',
    'failedAtUtc',
    'deadAtUtc',
    'updatedAtUtc',
  ], '')
  const rowKey = failureEventId !== null
    ? `ev-${failureEventId}`
    : `${taskId}:${attemptEpoch}:${occurredAtUtc || fallbackIndex}`
  return {
    rowKey,
    failureEventId,
    eventKind: pickString(source, ['eventKind'], ''),
    taskId,
    runId: pickString(source, ['runId'], ''),
    spiderId: pickString(source, ['spiderId', 'spider'], ''),
    spiderVersion: pickString(source, ['spiderVersion'], ''),
    businessKey: pickString(source, ['businessKey'], ''),
    currentTaskState: pickString(source, ['currentTaskState', 'state', 'status'], 'Unknown'),
    attemptEpoch,
    errorCategory: pickString(source, ['errorCategory', 'category', 'errorCode'], 'Unknown'),
    errorMessage: pickString(source, ['errorMessage', 'message', 'lastError'], ''),
    occurredAtUtc,
    workerId: pickString(source, ['workerId'], ''),
    raw: source,
  }
}

/** 规范化后的任务尝试记录（保留 null 耗时与真实 0ms 的区别） */
export interface NormalizedAttemptItem {
  rowKey: string
  attemptEpoch: number
  workerId: string
  outcome: string
  errorCategory: string
  errorMessage: string
  claimedAtUtc: string
  completedAtUtc: string
  queueWaitMs: number | null
  quotaWaitMs: number | null
  httpMs: number | null
  playwrightMs: number | null
  downloadMs: number | null
  parseMs: number | null
  commitMs: number | null
  httpStatusCode: number | null
  responseBytes: number | null
  raw: JsonRecord
}

/** 将宿主 `/v1/tasks/{id}/attempts` 单条记录规范化为强类型尝试模型，未采集阶段保持 null */
export function normalizeAttemptItem(raw: unknown, fallbackIndex = 0): NormalizedAttemptItem {
  const source = isRecord(raw)
    ? raw
    : {}
  const attemptEpoch = pickNumber(source, ['attemptEpoch', 'attemptNumber', 'attempt'], fallbackIndex + 1) ?? (fallbackIndex + 1)
  return {
    rowKey: pickString(source, ['attemptId', 'id'], `epoch-${attemptEpoch}-${fallbackIndex}`),
    attemptEpoch,
    workerId: pickString(source, ['workerId', 'nodeId'], ''),
    outcome: pickString(source, ['outcome', 'status', 'state'], 'Unknown'),
    errorCategory: pickString(source, ['errorCategory'], ''),
    errorMessage: pickString(source, ['errorMessage', 'message', 'exception'], ''),
    claimedAtUtc: pickString(source, ['claimedAtUtc'], ''),
    completedAtUtc: pickString(source, ['completedAtUtc'], ''),
    queueWaitMs: pickNumber(source, ['queueWaitMs'], null),
    quotaWaitMs: pickNumber(source, ['quotaWaitMs'], null),
    httpMs: pickNumber(source, ['httpMs'], null),
    playwrightMs: pickNumber(source, ['playwrightMs'], null),
    downloadMs: pickNumber(source, ['downloadMs'], null),
    parseMs: pickNumber(source, ['parseMs'], null),
    commitMs: pickNumber(source, ['commitMs'], null),
    httpStatusCode: pickNumber(source, ['httpStatusCode'], null),
    responseBytes: pickNumber(source, ['responseBytes'], null),
    raw: source,
  }
}

/** 规范化后的资源作用域配额与等待状态 */
export interface NormalizedResourceScope {
  rowKey: string
  scope: string
  scopeId: string
  maxConcurrency: number | null
  inUseConcurrency: number | null
  availableConcurrency: number | null
  frozenConcurrency: number | null
  policyRevision: number | null
  enforcementState: string
  primaryWaitCondition: string
  currentWaiting: number
  totalWaitCount: number
  cumulativeWaitMs: number
}

/** 规范化后的资源快照汇总 */
export interface NormalizedResourceSnapshot {
  totalHttpInUse: number | null
  totalHttpWaiters: number | null
  totalBrowserProcessCount: number | null
  activeBrowserSessionCount: number | null
  totalDownloadsInUse: number | null
  currentWorkerBufferedBytes: number | null
  maxBufferedBytesPerWorker: number | null
  scopes: NormalizedResourceScope[]
}

/** 规范化后的阻塞分析条目 */
export interface NormalizedBlockingEntry {
  [key: string]: unknown
  target: string
  scope: string
  scopeId: string
  enforcementState: string
  primaryWaitCondition: string
  currentWaiting: number
  totalWaitCount: number
  cumulativeWaitMs: number
  maxConcurrency: number | null
  inUseConcurrency: number | null
  availableConcurrency: number | null
}

/** 将宿主 `/v1/resources/snapshot` 载荷规范化为汇总指标与真实作用域列表 */
export function normalizeResourceScopes(raw: unknown): NormalizedResourceSnapshot {
  const root = isRecord(raw)
    ? raw
    : null
  const browserSessions = pickRecord(root, ['browserSessions'])
  const rawScopes = extractRecordList(root, ['scopes'])
  const scopes: NormalizedResourceScope[] = rawScopes.map((item, idx) => {
    const scope = pickString(item, ['scope'], 'Unknown')
    const scopeId = pickString(item, ['scopeId'], '')
    const waiters = pickRecord(item, ['waiters'])
    return {
      rowKey: `${scope}:${scopeId || idx}`,
      scope,
      scopeId,
      maxConcurrency: pickNumber(item, ['maxConcurrency'], null),
      inUseConcurrency: pickNumber(item, ['inUseConcurrency'], null),
      availableConcurrency: pickNumber(item, ['availableConcurrency'], null),
      frozenConcurrency: pickNumber(item, ['frozenConcurrency'], null),
      policyRevision: pickNumber(item, ['policyRevision'], null),
      enforcementState: pickString(item, ['enforcementState'], 'Unknown'),
      primaryWaitCondition: pickString(item, ['primaryWaitCondition'], 'None'),
      currentWaiting: pickNumber(waiters, ['currentWaiting'], 0) ?? 0,
      totalWaitCount: pickNumber(waiters, ['totalWaitCount'], 0) ?? 0,
      cumulativeWaitMs: pickNumber(waiters, ['cumulativeWaitMs'], 0) ?? 0,
    }
  })

  return {
    totalHttpInUse: pickNumber(root, ['totalHttpInUse'], null),
    totalHttpWaiters: pickNumber(root, ['totalHttpWaiters'], null),
    totalBrowserProcessCount: pickNumber(root, ['totalBrowserProcessCount'], null),
    activeBrowserSessionCount: pickNumber(browserSessions, ['activeSessionCount'], null),
    totalDownloadsInUse: pickNumber(root, ['totalDownloadsInUse'], null),
    currentWorkerBufferedBytes: pickNumber(root, ['currentWorkerBufferedBytes'], null),
    maxBufferedBytesPerWorker: pickNumber(root, ['maxBufferedBytesPerWorker'], null),
    scopes,
  }
}

/** 将平台 `mg-resources.blocking` 返回的结构化阻塞条目规范化（缺失时回退读取原始快照 scopes） */
export function normalizeBlockingEntries(entries: unknown, fallbackSnapshot?: unknown): NormalizedBlockingEntry[] {
  const fromStructured = extractRecordList(entries, ['entries', 'items'])
  const source = fromStructured.length > 0
    ? fromStructured
    : normalizeResourceScopes(fallbackSnapshot).scopes.map(s => ({
        scope: s.scope,
        scopeId: s.scopeId,
        enforcementState: s.enforcementState,
        primaryWaitCondition: s.primaryWaitCondition,
        currentWaiting: s.currentWaiting,
        totalWaitCount: s.totalWaitCount,
        cumulativeWaitMs: s.cumulativeWaitMs,
        maxConcurrency: s.maxConcurrency,
        inUseConcurrency: s.inUseConcurrency,
        availableConcurrency: s.availableConcurrency,
      }))

  return source
    .map((item, idx) => {
      const scope = pickString(item, ['scope'], 'Unknown')
      const scopeId = pickString(item, ['scopeId'], `scope-${idx}`)
      return {
        target: scopeId
          ? `${scope}: ${scopeId}`
          : scope,
        scope,
        scopeId,
        enforcementState: pickString(item, ['enforcementState'], 'Unknown'),
        primaryWaitCondition: pickString(item, ['primaryWaitCondition'], 'None'),
        currentWaiting: pickNumber(item, ['currentWaiting'], 0) ?? 0,
        totalWaitCount: pickNumber(item, ['totalWaitCount'], 0) ?? 0,
        cumulativeWaitMs: pickNumber(item, ['cumulativeWaitMs'], 0) ?? 0,
        maxConcurrency: pickNumber(item, ['maxConcurrency'], null),
        inUseConcurrency: pickNumber(item, ['inUseConcurrency'], null),
        availableConcurrency: pickNumber(item, ['availableConcurrency'], null),
      }
    })
    .sort((a, b) => (b.currentWaiting - a.currentWaiting) || (b.totalWaitCount - a.totalWaitCount))
}

/** 格式化可能未采集的毫秒指标：null 时返回未采集文案，0 则诚实显示 0 ms */
export function formatOptionalDurationMs(ms: number | null | undefined, uncollectedText: string): string {
  if (ms === null || ms === undefined || !Number.isFinite(ms))
    return uncollectedText
  return formatDurationMs(ms)
}

/** 根据动态发现与完成斜率估算剩余 ETA（毫秒）；无法收敛时返回 null */
export function estimateEtaMs(remainingTasks: number, netCompletionPerMin: number): number | null {
  if (!Number.isFinite(remainingTasks) || remainingTasks <= 0)
    return 0
  if (!Number.isFinite(netCompletionPerMin) || netCompletionPerMin <= 0)
    return null
  return Math.round((remainingTasks / netCompletionPerMin) * 60_000)
}

/** 将 HTTP 响应状态码映射为语义语气 */
export function statusCodeTone(statusCode: number | null | undefined): Tone {
  if (statusCode === null || statusCode === undefined || statusCode <= 0)
    return 'danger'
  if (statusCode >= 200 && statusCode < 300)
    return 'success'
  if (statusCode >= 300 && statusCode < 400)
    return 'info'
  if (statusCode >= 400 && statusCode < 500)
    return 'warning'
  return 'danger'
}

/** 构造可供 DBA 或开发者复制的 PostgreSQL 查询示例 SQL */
export function buildSqlPreview(tableName: string | null | undefined, columns: readonly string[] = []): string {
  const safeTable = tableName && tableName.trim() !== ''
    ? tableName.trim()
    : 'datasets.tbl_unknown'
  const selectedCols = columns.length > 0
    ? columns.slice(0, 12).map(col => `"${col.replaceAll('"', '""')}"`).join(', ')
    : '*'
  return `SELECT ${selectedCols}\nFROM ${safeTable}\nORDER BY collected_at_utc DESC\nLIMIT 100;`
}

/** 触发浏览器下载导出的 CSV / JSONL 文本文件 */
export function triggerTextDownload(fileName: string, content: string, contentType = 'text/plain;charset=utf-8'): void {
  const blob = new Blob([content], { type: contentType })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  document.body.appendChild(link)
  link.click()
  document.body.removeChild(link)
  URL.revokeObjectURL(url)
}

/** 将浏览器选择的文件读取为纯 Base64 字符串（去除 DataURL 前缀） */
export function fileToBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => {
      const result = typeof reader.result === 'string'
        ? reader.result
        : ''
      const commaIndex = result.indexOf(',')
      resolve(commaIndex >= 0
        ? result.slice(commaIndex + 1)
        : result)
    }
    reader.onerror = () => reject(reader.error ?? new Error('Failed to read file'))
    reader.readAsDataURL(file)
  })
}

/** 判断文本是否为合法 JSON 对象或数组，用于决定展示 JSON 树还是纯文本 */
export function isJsonPayload(text: string | null | undefined): boolean {
  if (!text)
    return false
  const trimmed = text.trim()
  if (!trimmed.startsWith('{') && !trimmed.startsWith('['))
    return false
  try {
    JSON.parse(trimmed)
    return true
  }
  catch {
    return false
  }
}

/** 从完整 URL 提取紧凑路径显示，悬停保留完整地址 */
export function shortenUrl(rawUrl: string | null | undefined): string {
  if (!rawUrl)
    return '-'
  try {
    const parsed = new URL(rawUrl)
    const path = `${parsed.pathname}${parsed.search}`
    return path.length > 0
      ? `${parsed.host}${path}`
      : parsed.host
  }
  catch {
    return rawUrl
  }
}

/** 构造可复制的开放网关 cURL 调用示例 */
export function buildOpenGatewayCurl(endpointCode: string, mode: string, samplePayloadJson = '{}', apiKeyPlaceholder = '<YOUR_API_KEY>'): string {
  const safeCode = endpointCode.trim() || 'your.endpoint'
  const method = mode === 'StoredQuery'
    ? 'GET'
    : 'POST'
  if (method === 'GET') {
    return `curl -X GET "/api/open/v1/${safeCode}" \\\n  -H "X-Maguire-Api-Key: ${apiKeyPlaceholder}"`
  }
  const compact = samplePayloadJson.trim() || '{}'
  const base = `curl -X POST "/api/open/v1/${safeCode}" \\\n  -H "Content-Type: application/json" \\\n  -H "X-Maguire-Api-Key: ${apiKeyPlaceholder}" \\\n  -H "Idempotency-Key: $(uuidgen)" \\\n  -d '${compact.replace(/'/g, '\'\\\'\'')}'`
  if (mode === 'AsyncJob') {
    return `${base}\n\n# 轮询异步作业结果\ncurl -X GET "/api/open/v1/jobs/<REQUEST_ID>" \\\n  -H "X-Maguire-Api-Key: ${apiKeyPlaceholder}"`
  }
  return base
}

/** 单次运行任务游标分页解析结果 */
export interface RunTasksPageResult {
  items: Array<JsonRecord & { _rowKey: string }>
  nextCursor: string | null
  hasMore: boolean
}

/** 解析 `mg-runs.tasks` 远端分页载荷，提取行集合、下一页游标与是否还有更多 */
export function parseRunTasksPage(payload: unknown): RunTasksPageResult {
  const items = extractRecordList(payload, ['items', 'tasks', 'data']).map((row, idx) => ({
    ...row,
    _rowKey: pickString(row, ['taskId', 'id'], `task-${idx}`),
  }))
  // 兼容空载荷或非对象响应：无有效游标时禁止继续翻页
  if (!isRecord(payload)) {
    return {
      items,
      nextCursor: null,
      hasMore: false,
    }
  }
  const rawNext = pickString(payload, ['nextCursor'], '').trim()
  const nextCursor = rawNext !== ''
    ? rawNext
    : null
  // 仅当存在可用游标时才允许翻到下一页，避免出现空游标死循环
  const explicitHasMore = typeof payload.hasMore === 'boolean'
    ? payload.hasMore
    : null
  const hasMore = explicitHasMore !== null
    ? (explicitHasMore && nextCursor !== null)
    : nextCursor !== null
  return {
    items,
    nextCursor,
    hasMore,
  }
}

/** 运行控制按钮互斥状态机结果 */
export interface RunControlState {
  isTerminalRun: boolean
  canPauseRun: boolean
  canResumeRun: boolean
  canCancelRun: boolean
  canAppendTask: boolean
  canRerun: boolean
  canShowAdvanced: boolean
}

const TERMINAL_RUN_STATES = new Set([
  'succeeded',
  'failed',
  'cancelled',
  'completedwitherrors',
])

/** 根据运行状态、输入封口状态与是否选定运行域计算控制按钮可用性 */
export function computeRunControlState(
  state: string | null | undefined,
  isInputSealed: boolean,
  hasExplicitRuntime: boolean,
): RunControlState {
  const stateLower = (state ?? '').trim().toLowerCase()
  const isTerminalRun = TERMINAL_RUN_STATES.has(stateLower)
  return {
    isTerminalRun,
    canPauseRun: hasExplicitRuntime && stateLower === 'running',
    canResumeRun: hasExplicitRuntime && (stateLower === 'paused' || stateLower === 'pausing' || stateLower === 'draining'),
    canCancelRun: hasExplicitRuntime && !isTerminalRun,
    canAppendTask: hasExplicitRuntime && !isTerminalRun && !isInputSealed,
    canRerun: hasExplicitRuntime,
    canShowAdvanced: !isTerminalRun,
  }
}

/** 手动触发调度计划结果分类 */
export interface PlanTriggerOutcome {
  kind: 'fired' | 'skipped' | 'unknown'
  status: string
  reason: string
  runId: string
}

/** 解析 `mg-plans.trigger` 远端返回载荷，区分实际生成运行与各类跳过结果 */
export function parsePlanTriggerOutcome(data: unknown): PlanTriggerOutcome {
  const runId = pickString(data, ['runId', 'createdRunId'], '').trim()
  const status = pickString(data, ['status', 'decision', 'outcome'], '').trim()
  const reason = pickString(data, ['reason', 'detail', 'message'], '').trim()

  // 只要返回了有效 runId 即视为成功触发并生成运行
  if (isActionableId(runId)) {
    return {
      kind: 'fired',
      status: status || 'Fired',
      reason,
      runId,
    }
  }
  // 未生成 runId 但包含状态或原因时按跳过处理，提醒排查插件激活或重叠策略
  if (status || reason) {
    return {
      kind: 'skipped',
      status: status || 'Skipped',
      reason,
      runId: '',
    }
  }
  return {
    kind: 'unknown',
    status: '',
    reason: '',
    runId: '',
  }
}
