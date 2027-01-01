<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { JsonRecord, NormalizedResourceScope, NormalizedRunItem } from '../composables/maguire-helpers'
import type { HostActivitySlice } from './HostSlotStack.vue'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { formatFileSize } from '~/utils'
import {
  extractRecordList,
  formatCount,
  healthTone,
  isActionableId,
  isRecord,
  pickBoolean,
  pickNumber,
  pickRecord,
  pickString,
  statusTone,
} from '../composables/maguire-helpers'
import { resolveSpiderPalette } from '../composables/spider-palette'
import { useSpiderDisplayNames } from '../composables/useSpiderDisplayNames'
import HostSlotStack from './HostSlotStack.vue'

type TopologyResp = ResponseOf<'mg-cluster.topology'>

export interface QuotaTenantMeta {
  tenantId: string
  displayName: string
  billingPlan?: string | null
  spiderIds?: string[]
  isActive?: boolean
}

interface FlowScopeNode extends NormalizedResourceScope {
  grantedConcurrency: number | null
  maxRequestsPerSecond: number | null
  availableRateTokens: number | null
  isSynthetic: boolean
}

interface TenantGraphNode {
  id: string
  scope: FlowScopeNode
  displayName: string
  subtitle: string
  isOversubscribed: boolean
  isDashed: boolean
  x: number
  y: number
  w: number
  h: number
}

interface SpiderGraphNode {
  id: string
  parentTenantId: string | null
  scope: FlowScopeNode
  x: number
  y: number
  w: number
  h: number
}

interface RunGraphNode {
  id: string
  parentSpiderId: string
  scope: FlowScopeNode
  state: string
  isActive: boolean
  routingLabel: string | null
  executing: number
  total: number
  succeeded: number
  x: number
  y: number
  w: number
  h: number
}

interface WorkerGraphNode {
  id: string
  workerId: string
  hostRole: string | null
  workerConcurrency: number | null
  zone: string | null
  state: string
  partitions: number[]
  executing: number
  leasedPending: number
  httpInUse: number | null
  httpWaiters: number
  browserSlots: number
  bufferedBytes: number | null
  maxBufferedBytes: number | null
  rssMb: number | null
  cpuPercent: number | null
  processorCount: number | null
  loadedPluginCount: number
  isTelemetryStale: boolean
  activeSpiders: string[]
  activeRuns: string[]
  activitySlices: HostActivitySlice[]
  primaryWaitCondition: string
  isOverflowSummary?: boolean
  overflowCount?: number
  overflowZoneCount?: number
  overflowShardCount?: number
  overflowTotalCount?: number
  x: number
  y: number
  w: number
  h: number
}

interface GraphEdge {
  id: string
  fromId: string
  toId: string
  d: string
  tone: 'hierarchy' | 'governor' | 'constraint' | 'grant'
  dashed: boolean
  label?: string
  labelX?: number
  labelY?: number
}

interface FlowStagePill {
  key: string
  label: string
  value: string
  waiting: number
}

/**
 * 02-quota 全景并发、商户配额与节点运行架构图：
 * 1:1 对应 Maguire 分层配额架构（全局上限 → 商户/租户配额 → 爬虫配额 → 运行批次 →
 * [外部目标与主机硬限制 ──同时满足──▶ DRR 公平调度 + ResourceGovernor] → 各服务器 Worker 实时运行态），
 * 全部节点与连线基于真实快照/拓扑动态布局，支持缩放、悬停链路高亮与点击直改限额。
 */
defineOptions({ name: 'QuotaFlowTree' })

const props = withDefaults(defineProps<{
  snapshot: unknown
  topology: TopologyResp | null
  runs: NormalizedRunItem[]
  tenants?: QuotaTenantMeta[]
  loading?: boolean
  canManage?: boolean
  hasExplicitRuntime?: boolean
}>(), {
  tenants: () => [],
  loading: false,
  canManage: false,
  hasExplicitRuntime: false,
})

const emit = defineEmits<{
  /** 点击任一配额作用域节点（Global / Tenant / Spider / Run / Domain / Source / IP） */
  editScope: [scope: NormalizedResourceScope]
  /** 点击「新增租户/商户配额」按钮 */
  createTenantScope: []
  /** 点击任一运行批次节点跳转详情 */
  inspectRun: [runId: string]
  /** 点击任一服务器/Worker 节点跳转集群管理 */
  inspectWorker: [workerId: string]
}>()

const { t } = useI18n()
const spiderNames = useSpiderDisplayNames()

const BYTES_PER_MB = 1024 * 1024
const HIERARCHY_PARENTS = new Set(['tenant', 'solution'])
const CROSS_CUT_SCOPES = new Set([
  'domain',
  'source',
  'ip',
  'account',
  'endpoint',
  'host',
  'proxy',
])
const ACTIVE_RUN_STATES = new Set([
  'running',
  'paused',
  'pausing',
  'draining',
])

const zoomPercent = ref(100)
const hoveredNodeId = ref<string | null>(null)

/** 调整架构图缩放比例（65%–140%） */
function adjustZoom(delta: number): void {
  zoomPercent.value = Math.min(140, Math.max(65, zoomPercent.value + delta))
}

/** 重置架构图缩放比例为自适应 100% */
function resetZoom(): void {
  zoomPercent.value = 100
}

/** 将原始 scope 对象规整为带限速与授权字段的流图节点 */
function parseFlowScope(item: JsonRecord, idx: number): FlowScopeNode {
  const scope = pickString(item, ['scope', 'scopeKind'], 'Unknown')
  const scopeId = pickString(item, ['scopeId'], '')
  const waiters = pickRecord(item, ['waiters'])
  return {
    rowKey: `${scope}:${scopeId || idx}`,
    scope,
    scopeId,
    maxConcurrency: pickNumber(item, ['maxConcurrency'], null),
    grantedConcurrency: pickNumber(item, ['grantedConcurrency'], null),
    inUseConcurrency: pickNumber(item, ['inUseConcurrency'], null),
    availableConcurrency: pickNumber(item, ['availableConcurrency'], null),
    frozenConcurrency: pickNumber(item, ['frozenConcurrency'], null),
    policyRevision: pickNumber(item, ['policyRevision'], null),
    maxRequestsPerSecond: pickNumber(item, ['maxRequestsPerSecond'], null),
    availableRateTokens: pickNumber(item, ['availableRateTokens'], null),
    enforcementState: pickString(item, ['enforcementState'], 'Unknown'),
    primaryWaitCondition: pickString(item, ['primaryWaitCondition'], 'None'),
    currentWaiting: pickNumber(waiters, ['currentWaiting'], 0) ?? 0,
    totalWaitCount: pickNumber(waiters, ['totalWaitCount'], 0) ?? 0,
    cumulativeWaitMs: pickNumber(waiters, ['cumulativeWaitMs'], 0) ?? 0,
    isSynthetic: false,
  }
}

/** 构造未配置策略时的可编辑占位作用域 */
function makeSyntheticScope(scope: string, scopeId: string): FlowScopeNode {
  return {
    rowKey: `${scope}:${scopeId || 'default'}:synthetic`,
    scope,
    scopeId,
    maxConcurrency: null,
    grantedConcurrency: null,
    inUseConcurrency: null,
    availableConcurrency: null,
    frozenConcurrency: null,
    policyRevision: null,
    maxRequestsPerSecond: null,
    availableRateTokens: null,
    enforcementState: 'Unconfigured',
    primaryWaitCondition: 'None',
    currentWaiting: 0,
    totalWaitCount: 0,
    cumulativeWaitMs: 0,
    isSynthetic: true,
  }
}

/** 字节换算 MB */
function bytesToMb(bytes: number | null): number | null {
  if (bytes === null || !Number.isFinite(bytes))
    return null
  return bytes / BYTES_PER_MB
}

/** 计算占用百分比（0–100） */
function occupancyPercent(inUse: number | null, limit: number | null): number {
  if (inUse === null || limit === null || limit <= 0)
    return 0
  return Math.min(100, Math.max(0, Math.round((inUse / limit) * 100)))
}

/** 格式化并发占用比值 */
function formatUsage(inUse: number | null, limit: number | null): string {
  const left = inUse !== null
    ? formatCount(inUse)
    : '0'
  const right = limit !== null
    ? formatCount(limit)
    : '∞'
  return `${left} / ${right}`
}

/** 格式化限速文本 */
function formatRps(rps: number | null): string | null {
  if (rps === null || !Number.isFinite(rps) || rps <= 0)
    return null
  return `${Number.isInteger(rps)
    ? rps
    : rps.toFixed(1)} req/s`
}

/** 格式化内存 RSS（MB） */
function formatRss(mb: number | null): string {
  if (mb === null || !Number.isFinite(mb))
    return '-'
  return `${Math.round(mb)} MB`
}

/** 格式化 CPU 百分比 */
function formatCpu(pct: number | null): string {
  if (pct === null || !Number.isFinite(pct))
    return '-'
  return `${pct.toFixed(1)}%`
}

/** 缩短过长的 Run ID 便于节点展示 */
function shortRunId(runId: string): string {
  return runId.length > 12
    ? `${runId.slice(0, 10)}…`
    : runId
}

/** 构造平滑的垂直三次贝塞尔连线路径 */
function buildVerticalBezier(x1: number, y1: number, x2: number, y2: number): string {
  const midY = y1 + (y2 - y1) * 0.52
  return `M ${x1.toFixed(1)} ${y1.toFixed(1)} C ${x1.toFixed(1)} ${midY.toFixed(1)}, ${x2.toFixed(1)} ${midY.toFixed(1)}, ${x2.toFixed(1)} ${y2.toFixed(1)}`
}

/** 提取快照中全部真实作用域 */
const allScopes = computed<FlowScopeNode[]>(() =>
  extractRecordList(props.snapshot, ['scopes']).map(parseFlowScope),
)

/** 顶层 Global 硬上限作用域 */
const globalNode = computed<FlowScopeNode>(() => {
  const found = allScopes.value.find(item => item.scope.toLowerCase() === 'global')
  return found ?? makeSyntheticScope('Global', 'global')
})

/** 按 runId 建立运行元数据索引 */
const runMetaById = computed(() => {
  const map = new Map<string, NormalizedRunItem>()
  for (const run of props.runs) {
    if (isActionableId(run.runId))
      map.set(run.runId, run)
  }
  return map
})

/** 活跃运行列表（Running / Paused / Draining） */
const activeRuns = computed(() =>
  props.runs.filter(run => ACTIVE_RUN_STATES.has(run.state.trim().toLowerCase())),
)

/** 外部目标与域名限制（Domain / Source / IP 等） */
const externalLimitNodes = computed(() =>
  allScopes.value.filter(item => CROSS_CUT_SCOPES.has(item.scope.toLowerCase())),
)

/** 租户/商户元信息索引（关联真实商户中文名与绑定的爬虫） */
const tenantMetaMap = computed(() => {
  const map = new Map<string, QuotaTenantMeta>()
  for (const meta of props.tenants) {
    if (meta.tenantId.trim())
      map.set(meta.tenantId.trim().toLowerCase(), meta)
  }
  return map
})

/** 汇总所有要在第 2 层展示的商户/租户条目 */
const rawTenantEntries = computed(() => {
  const byKey = new Map<string, {
    tenantId: string
    scope: FlowScopeNode
    displayName: string
    subtitle: string
    spiderIds: string[]
    isDashed: boolean
  }>()

  // 1. 载入快照中真实上报的所有 Tenant / Solution 作用域
  for (const scope of allScopes.value) {
    if (!HIERARCHY_PARENTS.has(scope.scope.toLowerCase()))
      continue
    const tid = scope.scopeId.trim() || 'default'
    const key = tid.toLowerCase()
    const meta = tenantMetaMap.value.get(key)
    byKey.set(key, {
      tenantId: tid,
      scope,
      displayName: meta?.displayName
        || (key === 'default'
          ? t('maguire.resources.arch_default_tenant')
          : tid),
      subtitle: `${scope.scope}: ${tid}`,
      spiderIds: meta?.spiderIds ?? [],
      isDashed: false,
    })
  }

  // 2. 补充平台已登记但尚未配置并发配额的商户，用虚线框标出（对齐 02-quota 可选商家 D）
  for (const meta of props.tenants) {
    const tid = meta.tenantId.trim()
    if (!tid)
      continue
    const key = tid.toLowerCase()
    if (byKey.has(key))
      continue
    byKey.set(key, {
      tenantId: tid,
      scope: makeSyntheticScope('Tenant', tid),
      displayName: meta.displayName || tid,
      subtitle: `${t('maguire.resources.arch_unconfigured_quota')} · ${tid}`,
      spiderIds: meta.spiderIds ?? [],
      isDashed: true,
    })
  }

  return [
    ...byKey.values(),
  ]
})

/** 汇总所有要在第 3 层展示的 Spider 及归属租户 */
const rawSpiderEntries = computed(() => {
  const byId = new Map<string, FlowScopeNode>()
  for (const scope of allScopes.value) {
    if (scope.scope.toLowerCase() !== 'spider')
      continue
    if (scope.scopeId.trim())
      byId.set(scope.scopeId.trim(), scope)
  }

  // 补入活跃运行关联但未单独设限的 Spider
  for (const run of activeRuns.value) {
    const sid = run.spiderId.trim()
    if (sid && !byId.has(sid))
      byId.set(sid, makeSyntheticScope('Spider', sid))
  }

  // 建立 spiderId -> 所属租户 ID 的归属映射（优先商户绑定，次选运行记录，最后归入唯一/默认租户）
  const spiderToTenant = new Map<string, string>()
  for (const tenant of rawTenantEntries.value) {
    for (const sid of tenant.spiderIds) {
      if (!spiderToTenant.has(sid))
        spiderToTenant.set(sid, tenant.tenantId)
    }
  }
  for (const run of props.runs) {
    const sid = run.spiderId.trim()
    const runObj = pickRecord(run.raw, ['run']) ?? run.raw
    const tid = pickString(runObj, ['tenantId'], '').trim()
    if (sid && tid && !spiderToTenant.has(sid)) {
      const matched = rawTenantEntries.value.find(item => item.tenantId.toLowerCase() === tid.toLowerCase())
      if (matched)
        spiderToTenant.set(sid, matched.tenantId)
    }
  }

  const defaultTenantId = rawTenantEntries.value.find(item => item.tenantId.toLowerCase() === 'default')?.tenantId
    ?? (rawTenantEntries.value.length === 1
      ? rawTenantEntries.value[0]?.tenantId ?? null
      : rawTenantEntries.value[0]?.tenantId ?? null)

  // 按所属租户顺序排列 Spider，尽量消除连线交叉
  const tenantOrder = new Map<string, number>()
  rawTenantEntries.value.forEach((item, idx) => tenantOrder.set(item.tenantId, idx))

  return [
    ...byId.entries(),
  ]
    .map(([spiderId, scope]) => ({
      spiderId,
      scope,
      parentTenantId: spiderToTenant.get(spiderId) ?? defaultTenantId,
    }))
    .sort((a, b) => {
      const oa = a.parentTenantId !== null
        ? (tenantOrder.get(a.parentTenantId) ?? 999)
        : 999
      const ob = b.parentTenantId !== null
        ? (tenantOrder.get(b.parentTenantId) ?? 999)
        : 999
      return oa !== ob
        ? oa - ob
        : a.spiderId.localeCompare(b.spiderId)
    })
})

/** 将 Run 原始对象中的分布式路由策略格式化为紧凑标签 */
function formatRunRoutingBadge(rawRun: unknown): string | null {
  const runNode = pickRecord(rawRun, ['run']) ?? (isRecord(rawRun)
    ? rawRun
    : null)
  const policy = pickRecord(runNode, ['routingPolicy'])
  if (!policy)
    return null
  const strategy = pickString(policy, ['strategy'], 'AutoBalanced').trim()
  if (strategy.toLowerCase() === 'zone') {
    const zones = Array.isArray(policy.targetZones)
      ? policy.targetZones.filter((z): z is string => typeof z === 'string' && z.trim().length > 0)
      : []
    return zones.length > 0
      ? t('maguire.resources.arch_run_routing_zone', {
          targets: zones.slice(0, 2).join(','),
        })
      : null
  }
  if (strategy.toLowerCase() === 'pinnedworkers') {
    const targets = Array.isArray(policy.targetWorkerIds)
      ? policy.targetWorkerIds.filter((w): w is string => typeof w === 'string' && w.trim().length > 0)
      : []
    return targets.length > 0
      ? t('maguire.resources.arch_run_routing_pinned', { count: targets.length })
      : null
  }
  return t('maguire.resources.arch_run_routing_auto')
}

/** 汇总要在第 4 层展示的运行批次（仅展示真正执行中/暂停/排空的活跃批次，上限 6 批；空闲时不渲染历史已完成批次，避免虚线造成“中断/无限堆积”误解） */
const rawRunEntries = computed(() => {
  const list: Array<{
    runId: string
    parentSpiderId: string
    scope: FlowScopeNode
    state: string
    isActive: boolean
    routingLabel: string | null
    executing: number
    total: number
    succeeded: number
  }> = []
  const seen = new Set<string>()

  // 1. 快照中显式配置了 Run 级策略且处于活跃状态的运行
  for (const scope of allScopes.value) {
    if (scope.scope.toLowerCase() !== 'run' || !scope.scopeId.trim())
      continue
    const meta = runMetaById.value.get(scope.scopeId)
    const state = meta?.state ?? scope.enforcementState
    if (!ACTIVE_RUN_STATES.has(state.trim().toLowerCase()))
      continue
    const parentSpiderId = meta?.spiderId || rawSpiderEntries.value[0]?.spiderId || ''
    if (!parentSpiderId)
      continue
    seen.add(scope.scopeId)
    list.push({
      runId: scope.scopeId,
      parentSpiderId,
      scope,
      state,
      isActive: true,
      routingLabel: formatRunRoutingBadge(meta?.raw),
      executing: meta?.activeTaskCount ?? (scope.inUseConcurrency ?? 0),
      total: meta?.totalMaterializedTaskCount ?? 0,
      succeeded: meta?.succeededCount ?? 0,
    })
  }

  // 2. 所有当前活跃运行批次（Running / Paused / Draining）
  for (const run of activeRuns.value) {
    if (!isActionableId(run.runId) || seen.has(run.runId))
      continue
    const parentSpiderId = run.spiderId.trim()
    if (!parentSpiderId)
      continue
    seen.add(run.runId)
    list.push({
      runId: run.runId,
      parentSpiderId,
      scope: makeSyntheticScope('Run', run.runId),
      state: run.state,
      isActive: true,
      routingLabel: formatRunRoutingBadge(run.raw),
      executing: run.activeTaskCount,
      total: Math.max(run.totalMaterializedTaskCount, run.discoveredCount),
      succeeded: run.succeededCount,
    })
  }

  return list.slice(0, 6)
})

/** 解析每个服务器 / Worker 的实时运行状态、分片归属与主机遥测 */
const rawWorkerEntries = computed(() => {
  const topo = props.topology
  if (!topo)
    return []
  const activityMap = isRecord(topo.workerActivities)
    ? topo.workerActivities
    : {}
  const partitionMap = new Map<string, number[]>()
  for (const part of extractRecordList(topo.partitions, ['items', 'partitions', 'data'])) {
    const owner = pickString(part, ['ownerWorkerId', 'workerId'], '')
    const pid = pickNumber(part, ['partitionId', 'id'], null)
    if (owner && pid !== null) {
      const arr = partitionMap.get(owner) ?? []
      arr.push(pid)
      partitionMap.set(owner, arr)
    }
  }

  const rawWorkers = extractRecordList(topo.workers, ['items', 'workers', 'nodes', 'data'])
  return rawWorkers.map((item, idx) => {
    const workerId = pickString(item, ['workerId', 'id', 'name'], `worker-${idx + 1}`)
    const activity = isRecord(activityMap[workerId])
      ? activityMap[workerId] as JsonRecord
      : null
    const processSample = pickRecord(activity, ['processSample'])
    const httpWaitersObj = pickRecord(activity, ['httpWaiters'])
    const rows = extractRecordList(activity, ['activities'])
    const plugins = extractRecordList(activity, ['plugins'])
    const spiders = new Set<string>()
    const runs = new Set<string>()
    const activitySlices: HostActivitySlice[] = []
    for (const act of rows) {
      const sid = pickString(act, ['spiderId'], '')
      const rid = pickString(act, ['runId'], '')
      const executing = pickNumber(act, ['executing'], 0) ?? 0
      const leasedPending = pickNumber(act, ['leasedPending'], 0) ?? 0
      if (sid)
        spiders.add(sid)
      if (rid)
        runs.add(rid)
      if (sid && (executing > 0 || leasedPending > 0)) {
        activitySlices.push({
          runId: rid,
          spiderId: sid,
          spiderVersion: pickString(act, ['spiderVersion'], ''),
          stage: pickString(act, ['stage'], ''),
          executing,
          leasedPending,
        })
      }
    }

    const rssMb = bytesToMb(
      pickNumber(processSample, ['workingSetBytes', 'rssBytes', 'cgroupMemoryBytes'], null)
      ?? pickNumber(activity, ['cgroupMemoryBytes'], null),
    ) ?? pickNumber(item, ['rssMb', 'memoryMb'], null)

    const cpuPercent = pickNumber(processSample, ['processCpuPercent', 'cpuPercent', 'cpuUtilizationPercent'], null)
      ?? pickNumber(item, ['cpuPercent'], null)

    const partitions = (partitionMap.get(workerId) ?? []).sort((a, b) => a - b)
    const zoneRaw = pickString(item, ['zone'], '') || pickString(activity, ['zone'], '')
    const hostRole = pickString(activity, ['hostRole'], '') || pickString(item, ['hostRole'], '') || null
    const workerConcurrency = pickNumber(activity, ['workerConcurrency'], null) ?? pickNumber(item, ['workerConcurrency'], null)

    return {
      workerId,
      hostRole,
      workerConcurrency,
      zone: zoneRaw.trim() || null,
      state: pickString(activity ?? item, ['state', 'status', 'healthState'], 'Unknown'),
      partitions,
      executing: pickNumber(activity, ['totalExecuting'], pickNumber(item, ['activeTasks', 'executing'], 0)) ?? 0,
      leasedPending: pickNumber(activity, ['totalLeasedPending'], 0) ?? 0,
      httpInUse: pickNumber(activity, ['httpInUse'], null),
      httpWaiters: pickNumber(httpWaitersObj, ['currentWaiting'], 0) ?? 0,
      browserSlots: pickNumber(activity, ['browserSlotsInUse', 'activeBrowserSessions'], 0) ?? 0,
      bufferedBytes: pickNumber(activity, ['currentWorkerBufferedBytes'], null),
      maxBufferedBytes: pickNumber(activity, ['maxBufferedBytesPerWorker'], null),
      rssMb,
      cpuPercent,
      processorCount: pickNumber(processSample, ['processorCount'], null),
      loadedPluginCount: plugins.length,
      isTelemetryStale: pickBoolean(activity, ['isTelemetryStale', 'isStale'], pickBoolean(item, ['isTelemetryStale'], false)),
      activeSpiders: [...spiders],
      activeRuns: [...runs],
      activitySlices,
      primaryWaitCondition: pickString(activity, ['primaryWaitCondition'], 'None'),
    }
  })
})

/** 解析中央 DRR + ResourceGovernor 展示的阶段槽位与主机指标 */
const stagePills = computed<FlowStagePill[]>(() => {
  const root = isRecord(props.snapshot)
    ? props.snapshot
    : null
  const pills: FlowStagePill[] = []
  for (const item of extractRecordList(root, ['stages'])) {
    const stage = pickString(item, ['stage', 'name'], '')
    if (!stage)
      continue
    const inUse = pickNumber(item, ['inUse'], 0) ?? 0
    const limit = pickNumber(item, ['limit'], null)
    const waiters = pickRecord(item, ['waiters'])
    pills.push({
      key: `stage:${stage}`,
      label: stage,
      value: formatUsage(inUse, limit),
      waiting: pickNumber(waiters, ['currentWaiting'], 0) ?? 0,
    })
  }
  const browserSessions = pickRecord(root, ['browserSessions'])
  const activeSessions = pickNumber(browserSessions, ['activeSessionCount'], 0) ?? 0
  const browserProcs = pickNumber(root, ['totalBrowserProcessCount'], 0) ?? 0
  pills.push({
    key: 'browser',
    label: t('maguire.resources.stage_playwright'),
    value: `${activeSessions} / ${browserProcs}`,
    waiting: 0,
  })
  const buffered = pickNumber(root, ['currentWorkerBufferedBytes'], null)
  const maxBuffered = pickNumber(root, ['maxBufferedBytesPerWorker'], null)
  if (buffered !== null || maxBuffered !== null) {
    pills.push({
      key: 'buffer',
      label: t('maguire.resources.stage_byte_buffer'),
      value: `${buffered !== null
        ? formatFileSize(buffered)
        : '0 B'} / ${maxBuffered !== null
        ? formatFileSize(maxBuffered)
        : '-'}`,
      waiting: 0,
    })
  }
  return pills
})

/** 提取当前集群存储后端与全局汇总数字（用于 Governor 与底部规则校验条） */
const globalSummary = computed(() => {
  const root = isRecord(props.snapshot)
    ? props.snapshot
    : null
  const caps = isRecord(props.topology?.capabilities)
    ? props.topology.capabilities as JsonRecord
    : null
  const storageRaw = pickString(caps, ['storageProvider'], 'postgres')
  const storageLabel = storageRaw.toLowerCase().includes('postgres')
    ? 'PostgreSQL'
    : storageRaw.toUpperCase()
  const totalHttpInUse = pickNumber(root, ['totalHttpInUse'], globalNode.value.inUseConcurrency) ?? 0
  const totalHttpWaiters = pickNumber(root, ['totalHttpWaiters'], null)
    ?? allScopes.value.reduce((sum, item) => sum + item.currentWaiting, 0)
  const globalCap = globalNode.value.maxConcurrency
  const tenantNominalSum = rawTenantEntries.value.reduce((sum, item) => sum + (item.scope.maxConcurrency ?? 0), 0)
  const spiderNominalSum = rawSpiderEntries.value.reduce((sum, item) => sum + (item.scope.maxConcurrency ?? 0), 0)
  const isTenantOversubscribed = globalCap !== null && tenantNominalSum > globalCap
  return {
    storageLabel,
    totalHttpInUse,
    totalHttpWaiters,
    globalCap,
    globalPct: occupancyPercent(totalHttpInUse, globalCap),
    globalRps: formatRps(globalNode.value.maxRequestsPerSecond),
    tenantNominalSum,
    spiderNominalSum,
    isTenantOversubscribed,
    workerCount: rawWorkerEntries.value.length,
  }
})

/**
 * 动态计算 6 层 02-quota SVG 拓扑坐标与全部连线：
 * 保证不同租户数、爬虫数、运行数与 Worker 数量下均完全对齐、无重叠、无截断。
 */
const diagram = computed(() => {
  const padX = 28
  const tenantGap = 20
  const spiderGap = 16
  const runGap = 16
  const workerGap = 20

  const tenantW = rawTenantEntries.value.length > 4
    ? 220
    : 292
  const spiderW = rawSpiderEntries.value.length > 5
    ? 188
    : 218
  const runW = 256
  // 第 6 层：服务器 / Worker 节点实时运行态（超过 6 台节点时保留前 5 台最活跃节点 + 第 6 张汇总卡，确保 10–50 台规模下全景图依然清晰可读）
  const MAX_DIRECT_WORKERS = 6
  const visibleWorkerSpecs: Array<Omit<WorkerGraphNode, 'id' | 'x' | 'y' | 'w' | 'h'> & { id: string }> = []
  if (rawWorkerEntries.value.length <= MAX_DIRECT_WORKERS) {
    rawWorkerEntries.value.forEach((entry) => {
      visibleWorkerSpecs.push({
        id: `worker:${entry.workerId}`,
        ...entry,
      })
    })
  }
  else {
    const sorted = [...rawWorkerEntries.value].sort((a, b) =>
      (b.executing - a.executing)
      || (b.partitions.length - a.partitions.length)
      || a.workerId.localeCompare(b.workerId))
    const head = sorted.slice(0, 5)
    const rest = sorted.slice(5)
    head.forEach((entry) => {
      visibleWorkerSpecs.push({
        id: `worker:${entry.workerId}`,
        ...entry,
      })
    })
    const zoneSet = new Set(rest.map(w => w.zone).filter((z): z is string => Boolean(z)))
    const restShards = rest.reduce((sum, w) => sum + w.partitions.length, 0)
    const restExecuting = rest.reduce((sum, w) => sum + w.executing, 0)
    const restPending = rest.reduce((sum, w) => sum + w.leasedPending, 0)
    const restHttp = rest.reduce((sum, w) => sum + (w.httpInUse ?? 0), 0)
    const restBrowser = rest.reduce((sum, w) => sum + w.browserSlots, 0)
    const restCpuList = rest.map(w => w.cpuPercent).filter((c): c is number => c !== null)
    const restRss = rest.reduce((sum, w) => sum + (w.rssMb ?? 0), 0)
    visibleWorkerSpecs.push({
      id: 'worker:__overflow__',
      workerId: '',
      hostRole: null,
      workerConcurrency: null,
      zone: null,
      state: 'Active',
      partitions: [],
      executing: restExecuting,
      leasedPending: restPending,
      httpInUse: restHttp,
      httpWaiters: 0,
      browserSlots: restBrowser,
      bufferedBytes: null,
      maxBufferedBytes: null,
      rssMb: restRss > 0
        ? restRss
        : null,
      cpuPercent: restCpuList.length > 0
        ? restCpuList.reduce((a, b) => a + b, 0) / restCpuList.length
        : null,
      processorCount: null,
      loadedPluginCount: 0,
      isTelemetryStale: false,
      activeSpiders: [],
      activeRuns: [],
      activitySlices: [],
      primaryWaitCondition: 'None',
      isOverflowSummary: true,
      overflowCount: rest.length,
      overflowZoneCount: Math.max(1, zoneSet.size),
      overflowShardCount: restShards,
      overflowTotalCount: rawWorkerEntries.value.length,
    })
  }

  const workerDisplayCount = visibleWorkerSpecs.length
  const workerW = workerDisplayCount > 3
    ? 256
    : 360

  const rowTenantNeed = rawTenantEntries.value.length > 0
    ? rawTenantEntries.value.length * tenantW + (rawTenantEntries.value.length - 1) * tenantGap + padX * 2
    : 0
  const rowSpiderNeed = rawSpiderEntries.value.length > 0
    ? rawSpiderEntries.value.length * spiderW + (rawSpiderEntries.value.length - 1) * spiderGap + padX * 2
    : 0
  const rowRunNeed = rawRunEntries.value.length > 0
    ? rawRunEntries.value.length * runW + (rawRunEntries.value.length - 1) * runGap + padX * 2
    : 0
  const rowWorkerNeed = workerDisplayCount > 0
    ? workerDisplayCount * workerW + (workerDisplayCount - 1) * workerGap + padX * 2
    : 0

  const width = Math.max(1220, rowTenantNeed, rowSpiderNeed, rowRunNeed, rowWorkerNeed)

  // 第 1 层：Global 硬上限
  const globalW = 440
  const globalH = 84
  const globalBox = {
    id: 'global',
    x: (width - globalW) / 2,
    y: 18,
    w: globalW,
    h: globalH,
  }

  let cursorY = globalBox.y + globalBox.h

  // 第 2 层：商户 / 租户配额
  const tenantNodes: TenantGraphNode[] = []
  if (rawTenantEntries.value.length > 0) {
    const tenantY = cursorY + 46
    const tenantH = 90
    const totalRowW = rawTenantEntries.value.length * tenantW + (rawTenantEntries.value.length - 1) * tenantGap
    const startX = (width - totalRowW) / 2
    rawTenantEntries.value.forEach((entry, idx) => {
      tenantNodes.push({
        id: `tenant:${entry.tenantId}`,
        scope: entry.scope,
        displayName: entry.displayName,
        subtitle: entry.subtitle,
        isOversubscribed: globalSummary.value.isTenantOversubscribed,
        isDashed: entry.isDashed,
        x: startX + idx * (tenantW + tenantGap),
        y: tenantY,
        w: tenantW,
        h: tenantH,
      })
    })
    cursorY = tenantY + tenantH
  }

  // 第 3 层：爬虫 Spider 配额
  const spiderNodes: SpiderGraphNode[] = []
  if (rawSpiderEntries.value.length > 0) {
    const spiderY = cursorY + 46
    const spiderH = 78
    const totalRowW = rawSpiderEntries.value.length * spiderW + (rawSpiderEntries.value.length - 1) * spiderGap
    const startX = (width - totalRowW) / 2
    rawSpiderEntries.value.forEach((entry, idx) => {
      spiderNodes.push({
        id: `spider:${entry.spiderId}`,
        parentTenantId: entry.parentTenantId,
        scope: entry.scope,
        x: startX + idx * (spiderW + spiderGap),
        y: spiderY,
        w: spiderW,
        h: spiderH,
      })
    })
    cursorY = spiderY + spiderH
  }

  // 第 4 层：活跃 / 最近运行批次
  const runNodes: RunGraphNode[] = []
  if (rawRunEntries.value.length > 0) {
    const runY = cursorY + 42
    const runH = 66
    const totalRowW = rawRunEntries.value.length * runW + (rawRunEntries.value.length - 1) * runGap
    const startX = (width - totalRowW) / 2
    rawRunEntries.value.forEach((entry, idx) => {
      runNodes.push({
        id: `run:${entry.runId}`,
        parentSpiderId: entry.parentSpiderId,
        scope: entry.scope,
        state: entry.state,
        isActive: entry.isActive,
        routingLabel: entry.routingLabel,
        executing: entry.executing,
        total: entry.total,
        succeeded: entry.succeeded,
        x: startX + idx * (runW + runGap),
        y: runY,
        w: runW,
        h: runH,
      })
    })
    cursorY = runY + runH
  }

  // 第 5 层：左侧「外部目标与主机硬限制」 ──同时满足──▶ 中右「DRR 公平调度 + ResourceGovernor」
  const govY = cursorY + 56
  const govH = 186
  const arrowGap = 96
  const constraintsW = Math.round((width - padX * 2 - arrowGap) * 0.43)
  const governorW = width - padX * 2 - arrowGap - constraintsW

  const constraintsBox = {
    id: 'constraints',
    x: padX,
    y: govY,
    w: constraintsW,
    h: govH,
  }
  const governorBox = {
    id: 'governor',
    x: constraintsBox.x + constraintsBox.w + arrowGap,
    y: govY,
    w: governorW,
    h: govH,
  }
  cursorY = govY + govH

  // 第 6 层：服务器 / Worker 节点实时运行态
  const workerNodes: WorkerGraphNode[] = []
  const workerY = cursorY + 58
  const workerH = 224
  if (visibleWorkerSpecs.length > 0) {
    const totalRowW = visibleWorkerSpecs.length * workerW + (visibleWorkerSpecs.length - 1) * workerGap
    const startX = (width - totalRowW) / 2
    visibleWorkerSpecs.forEach((entry, idx) => {
      workerNodes.push({
        ...entry,
        x: startX + idx * (workerW + workerGap),
        y: workerY,
        w: workerW,
        h: workerH,
      })
    })
    cursorY = workerY + workerH + 18
  }
  else {
    cursorY += 24
  }

  // 构建全部有向连线（与 02-quota 拓扑严格一致）
  const edges: GraphEdge[] = []
  const tenantById = new Map(tenantNodes.map(node => [node.scope.scopeId, node]))
  const spiderById = new Map(spiderNodes.map(node => [node.scope.scopeId, node]))
  const tenantsWithSpiders = new Set<string>()
  const spidersWithRuns = new Set<string>()

  // 1. Global → Tenants
  for (const tenant of tenantNodes) {
    edges.push({
      id: `global->${tenant.id}`,
      fromId: globalBox.id,
      toId: tenant.id,
      d: buildVerticalBezier(
        globalBox.x + globalBox.w / 2,
        globalBox.y + globalBox.h,
        tenant.x + tenant.w / 2,
        tenant.y,
      ),
      tone: 'hierarchy',
      dashed: tenant.isDashed,
    })
  }

  // 2. Tenants (or Global) → Spiders
  for (const spider of spiderNodes) {
    const parent = spider.parentTenantId
      ? tenantById.get(spider.parentTenantId)
      : undefined
    if (parent) {
      tenantsWithSpiders.add(parent.id)
      edges.push({
        id: `${parent.id}->${spider.id}`,
        fromId: parent.id,
        toId: spider.id,
        d: buildVerticalBezier(
          parent.x + parent.w / 2,
          parent.y + parent.h,
          spider.x + spider.w / 2,
          spider.y,
        ),
        tone: 'hierarchy',
        dashed: false,
      })
    }
    else {
      edges.push({
        id: `global->${spider.id}`,
        fromId: globalBox.id,
        toId: spider.id,
        d: buildVerticalBezier(
          globalBox.x + globalBox.w / 2,
          globalBox.y + globalBox.h,
          spider.x + spider.w / 2,
          spider.y,
        ),
        tone: 'hierarchy',
        dashed: false,
      })
    }
  }

  // 3. Spiders → Runs
  for (const run of runNodes) {
    const parent = spiderById.get(run.parentSpiderId)
    if (!parent)
      continue
    spidersWithRuns.add(parent.id)
    edges.push({
      id: `${parent.id}->${run.id}`,
      fromId: parent.id,
      toId: run.id,
      d: buildVerticalBezier(
        parent.x + parent.w / 2,
        parent.y + parent.h,
        run.x + run.w / 2,
        run.y,
      ),
      tone: 'hierarchy',
      dashed: !run.isActive,
    })
  }

  // 4. 汇聚至 DRR + ResourceGovernor（无下级节点的叶子统一入槽，均匀锚定在 Governor 顶边）
  const govInputs: Array<{ id: string, x: number, y: number, dashed: boolean }> = []
  for (const run of runNodes) {
    govInputs.push({
      id: run.id,
      x: run.x + run.w / 2,
      y: run.y + run.h,
      dashed: !run.isActive,
    })
  }
  for (const spider of spiderNodes) {
    if (!spidersWithRuns.has(spider.id)) {
      govInputs.push({
        id: spider.id,
        x: spider.x + spider.w / 2,
        y: spider.y + spider.h,
        dashed: false,
      })
    }
  }
  for (const tenant of tenantNodes) {
    if (!tenantsWithSpiders.has(tenant.id)) {
      govInputs.push({
        id: tenant.id,
        x: tenant.x + tenant.w / 2,
        y: tenant.y + tenant.h,
        dashed: tenant.isDashed,
      })
    }
  }
  if (govInputs.length === 0) {
    govInputs.push({
      id: globalBox.id,
      x: globalBox.x + globalBox.w / 2,
      y: globalBox.y + globalBox.h,
      dashed: false,
    })
  }
  govInputs.sort((a, b) => a.x - b.x)
  govInputs.forEach((src, idx) => {
    const ratio = (idx + 1) / (govInputs.length + 1)
    const targetX = governorBox.x + 28 + ratio * (governorBox.w - 56)
    edges.push({
      id: `${src.id}->governor`,
      fromId: src.id,
      toId: governorBox.id,
      d: buildVerticalBezier(src.x, src.y, targetX, governorBox.y),
      tone: 'governor',
      dashed: src.dashed,
    })
  })

  // 5. 外部目标与主机硬限制 ──同时满足──▶ DRR + ResourceGovernor
  const cy = constraintsBox.y + constraintsBox.h / 2
  const cx1 = constraintsBox.x + constraintsBox.w
  const cx2 = governorBox.x
  edges.push({
    id: 'constraints->governor',
    fromId: constraintsBox.id,
    toId: governorBox.id,
    d: `M ${cx1.toFixed(1)} ${cy.toFixed(1)} L ${(cx2 - 2).toFixed(1)} ${cy.toFixed(1)}`,
    tone: 'constraint',
    dashed: false,
    label: t('maguire.resources.arch_edge_must_satisfy'),
    labelX: (cx1 + cx2) / 2,
    labelY: cy - 16,
  })

  // 6. DRR + ResourceGovernor ──授权额度──▶ Workers
  workerNodes.forEach((worker, idx) => {
    const ratio = (idx + 1) / (workerNodes.length + 1)
    const startX = governorBox.x + 48 + ratio * (governorBox.w - 96)
    const startY = governorBox.y + governorBox.h
    const endX = worker.x + worker.w / 2
    const endY = worker.y
    edges.push({
      id: `governor->${worker.id}`,
      fromId: governorBox.id,
      toId: worker.id,
      d: buildVerticalBezier(startX, startY, endX, endY),
      tone: 'grant',
      dashed: false,
      label: t('maguire.resources.arch_edge_grant'),
      labelX: (startX + endX) / 2,
      labelY: (startY + endY) / 2 - 4,
    })
  })

  return {
    width,
    height: cursorY,
    globalBox,
    tenantNodes,
    spiderNodes,
    runNodes,
    constraintsBox,
    governorBox,
    workerNodes,
    edges,
  }
})

/** 提取当前悬停节点对应的 Spider / Run，联动高亮 Host 内部同色 Worker 舱片 */
const hoveredSpiderId = computed<string | null>(() => {
  const hovered = hoveredNodeId.value
  if (!hovered)
    return null
  if (hovered.startsWith('spider:'))
    return hovered.slice('spider:'.length)
  if (hovered.startsWith('run:')) {
    const rid = hovered.slice('run:'.length)
    return diagram.value.runNodes.find(r => r.scope.scopeId === rid)?.parentSpiderId ?? null
  }
  return null
})

const hoveredRunId = computed<string | null>(() => {
  const hovered = hoveredNodeId.value
  return hovered?.startsWith('run:')
    ? hovered.slice('run:'.length)
    : null
})

/** 将 Host 在线状态与实际任务执行态拆分表达 */
function formatArchHostStatus(worker: WorkerGraphNode): string {
  if (worker.isTelemetryStale)
    return t('maguire.resources.arch_worker_status_stale')
  if (worker.executing > 0)
    return t('maguire.resources.arch_worker_status_executing')
  return t('maguire.resources.arch_worker_status_idle')
}

function archHostStatusTone(worker: WorkerGraphNode): ReturnType<typeof healthTone> {
  if (worker.isTelemetryStale)
    return 'warning'
  if (worker.executing > 0)
    return 'success'
  return healthTone(worker.state)
}

/** 计算悬停某节点时的关联边集合，用于高亮上下游调度路径 */
const highlightedEdgeIds = computed(() => {
  const hovered = hoveredNodeId.value
  if (!hovered)
    return null
  const matched = new Set<string>()
  for (const edge of diagram.value.edges) {
    if (edge.fromId === hovered || edge.toId === hovered)
      matched.add(edge.id)
  }
  return matched
})

/** 判断节点是否允许点击编辑配额 */
const isInteractive = computed(() => props.canManage && props.hasExplicitRuntime)

/** 点击任一配额节点打开可视化编辑弹窗 */
function onSelectScope(scope: FlowScopeNode): void {
  if (!isInteractive.value)
    return
  emit('editScope', scope)
}

/** 构造 Worker 的分区展示文案 */
function formatWorkerPartitions(partitions: number[]): string {
  if (partitions.length === 0)
    return t('maguire.resources.arch_worker_role_worker')
  return `${t('maguire.resources.arch_worker_partitions')} ${partitions.join(',')}`
}
</script>

<template>
  <section class="mg-arch" :aria-label="t('maguire.resources.quota_tree_title')">
    <!-- 顶部标题栏 + 图例 + 缩放与快捷操作 -->
    <header class="mg-arch__header">
      <div class="mg-arch__titles">
        <div class="mg-arch__title-line">
          <Icon icon="lucide:workflow" width="17" height="17" class="mg-arch__accent-icon" />
          <h3 class="mg-arch__title">
            {{ t('maguire.resources.arch_title') }}
          </h3>
        </div>
        <p class="mg-arch__subtitle">
          {{ t('maguire.resources.arch_subtitle') }}
        </p>
      </div>

      <div class="mg-arch__toolbar">
        <div class="mg-arch__zoom" role="group" :aria-label="t('maguire.resources.arch_zoom_label')">
          <XhButton size="sm" variant="ghost" @click="adjustZoom(-15)">
            <XhButtonLabel>−</XhButtonLabel>
          </XhButton>
          <button type="button" class="mg-arch__zoom-readout mg-mono" @click="resetZoom">
            {{ zoomPercent }}%
          </button>
          <XhButton size="sm" variant="ghost" @click="adjustZoom(15)">
            <XhButtonLabel>+</XhButtonLabel>
          </XhButton>
        </div>

        <XhButton
          v-if="canManage"
          size="sm"
          variant="outline"
          :disabled="!hasExplicitRuntime"
          @click="emit('createTenantScope')"
        >
          <XhButtonPrefix>
            <Icon icon="lucide:building-2" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ t('maguire.resources.arch_add_tenant_quota') }}</XhButtonLabel>
        </XhButton>

        <XhButton
          v-if="canManage"
          size="sm"
          variant="outline"
          :disabled="!hasExplicitRuntime"
          @click="onSelectScope(globalNode)"
        >
          <XhButtonPrefix>
            <Icon icon="lucide:sliders-horizontal" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ t('maguire.resources.quota_tree_edit_global') }}</XhButtonLabel>
        </XhButton>
      </div>
    </header>

    <!-- 颜色层级图例条 -->
    <div class="mg-arch__legend">
      <span class="mg-arch__legend-item">
        <i class="mg-arch__dot mg-arch__dot--global" />
        <span>{{ t('maguire.resources.arch_legend_global') }}</span>
      </span>
      <span class="mg-arch__legend-item">
        <i class="mg-arch__dot mg-arch__dot--tenant" />
        <span>{{ t('maguire.resources.arch_legend_tenant') }}</span>
      </span>
      <span class="mg-arch__legend-item">
        <i class="mg-arch__dot mg-arch__dot--spider" />
        <span>{{ t('maguire.resources.arch_legend_spider') }}</span>
      </span>
      <span class="mg-arch__legend-item">
        <i class="mg-arch__dot mg-arch__dot--governor" />
        <span>{{ t('maguire.resources.arch_legend_governor') }}</span>
      </span>
      <span class="mg-arch__legend-item">
        <i class="mg-arch__dot mg-arch__dot--worker" />
        <span>{{ t('maguire.resources.arch_legend_worker') }}</span>
      </span>
      <span v-if="isInteractive" class="mg-arch__legend-tip">
        <Icon icon="lucide:mouse-pointer-click" width="13" height="13" />
        <span>{{ t('maguire.resources.arch_click_node_tip') }}</span>
      </span>
    </div>

    <!-- 主 SVG 分层架构画布（1:1 复刻 02-quota.png 实时拓扑） -->
    <div class="mg-arch__viewport">
      <div class="mg-arch__canvas-wrap" :style="{ inlineSize: `${zoomPercent}%` }">
        <svg
          class="mg-arch__svg"
          :viewBox="`0 0 ${diagram.width} ${diagram.height}`"
          role="img"
          :aria-label="t('maguire.resources.arch_title')"
        >
          <defs>
            <marker
              id="mg-arrow-hierarchy"
              viewBox="0 0 10 10"
              refX="8.5"
              refY="5"
              markerWidth="7"
              markerHeight="7"
              orient="auto-start-reverse"
            >
              <path d="M 0 1.5 L 9 5 L 0 8.5 z" class="mg-arch__marker--hierarchy" />
            </marker>
            <marker
              id="mg-arrow-gold"
              viewBox="0 0 10 10"
              refX="8.5"
              refY="5"
              markerWidth="7.5"
              markerHeight="7.5"
              orient="auto-start-reverse"
            >
              <path d="M 0 1.5 L 9 5 L 0 8.5 z" class="mg-arch__marker--gold" />
            </marker>
          </defs>

          <!-- 有向连线层 -->
          <g class="mg-arch__edges">
            <g
              v-for="edge in diagram.edges"
              :key="edge.id"
              :class="{
                'is-dimmed': highlightedEdgeIds !== null && !highlightedEdgeIds.has(edge.id),
                'is-highlighted': highlightedEdgeIds !== null && highlightedEdgeIds.has(edge.id),
              }"
            >
              <path
                :d="edge.d"
                fill="none"
                class="mg-arch__edge" :class="[
                  `mg-arch__edge--${edge.tone}`,
                  { 'is-dashed': edge.dashed },
                ]"
                :marker-end="edge.tone === 'constraint' || edge.tone === 'grant'
                  ? 'url(#mg-arrow-gold)'
                  : 'url(#mg-arrow-hierarchy)'"
              />
              <g v-if="edge.label && edge.labelX !== undefined && edge.labelY !== undefined">
                <rect
                  :x="edge.labelX - 32"
                  :y="edge.labelY - 10"
                  width="64"
                  height="20"
                  rx="10"
                  class="mg-arch__edge-pill"
                />
                <text
                  :x="edge.labelX"
                  :y="edge.labelY + 4"
                  text-anchor="middle"
                  class="mg-arch__edge-label"
                >
                  {{ edge.label }}
                </text>
              </g>
            </g>
          </g>

          <!-- 第 1 层：Global 硬上限节点 -->
          <foreignObject
            :x="diagram.globalBox.x"
            :y="diagram.globalBox.y"
            :width="diagram.globalBox.w"
            :height="diagram.globalBox.h"
            overflow="visible"
          >
            <div xmlns="http://www.w3.org/1999/xhtml" class="mg-fo-fill">
              <button
                type="button"
                class="mg-node mg-node--global"
                :disabled="!isInteractive"
                @mouseenter="hoveredNodeId = diagram.globalBox.id"
                @mouseleave="hoveredNodeId = null"
                @click="onSelectScope(globalNode)"
              >
                <div class="mg-node__top">
                  <span class="mg-node__title">
                    <Icon icon="lucide:shield-check" width="14" height="14" />
                    <span>{{ t('maguire.resources.arch_global_node_title') }}</span>
                    <strong class="mg-mono">{{ globalSummary.globalCap !== null ? `≤ ${formatCount(globalSummary.globalCap)}` : '∞' }}</strong>
                  </span>
                  <span class="mg-node__badge mg-node__badge--brand mg-mono">
                    {{ formatUsage(globalSummary.totalHttpInUse, globalSummary.globalCap) }}
                  </span>
                </div>
                <div class="mg-node__sub">
                  <span>{{ t('maguire.resources.arch_global_authority_note') }}</span>
                  <span v-if="globalSummary.globalRps" class="mg-mono">· {{ globalSummary.globalRps }}</span>
                </div>
                <div class="mg-node__bar">
                  <div class="mg-node__bar-fill mg-node__bar-fill--brand" :style="{ inlineSize: `${globalSummary.globalPct}%` }" />
                </div>
              </button>
            </div>
          </foreignObject>

          <!-- 第 2 层：商户 / 租户配额节点 -->
          <foreignObject
            v-for="tenant in diagram.tenantNodes"
            :key="tenant.id"
            :x="tenant.x"
            :y="tenant.y"
            :width="tenant.w"
            :height="tenant.h"
            overflow="visible"
          >
            <div xmlns="http://www.w3.org/1999/xhtml" class="mg-fo-fill">
              <button
                type="button"
                class="mg-node mg-node--tenant"
                :class="{ 'is-dashed': tenant.isDashed }"
                :disabled="!isInteractive"
                @mouseenter="hoveredNodeId = tenant.id"
                @mouseleave="hoveredNodeId = null"
                @click="onSelectScope(tenant.scope)"
              >
                <div class="mg-node__top">
                  <span class="mg-node__name" :title="tenant.displayName">{{ tenant.displayName }}</span>
                  <span class="mg-node__badge mg-node__badge--success mg-mono">
                    {{ tenant.scope.maxConcurrency !== null ? `≤ ${formatCount(tenant.scope.maxConcurrency)}` : t('maguire.resources.arch_unlimited') }}
                  </span>
                </div>
                <div class="mg-node__sub mg-mono">
                  <span>{{ tenant.subtitle }}</span>
                </div>
                <div class="mg-node__meta mg-mono">
                  <span>{{ t('maguire.resources.arch_used_short') }} {{ formatUsage(tenant.scope.inUseConcurrency, tenant.scope.maxConcurrency) }}</span>
                  <span v-if="formatRps(tenant.scope.maxRequestsPerSecond)">{{ formatRps(tenant.scope.maxRequestsPerSecond) }}</span>
                </div>
                <div class="mg-node__bar">
                  <div
                    class="mg-node__bar-fill mg-node__bar-fill--success"
                    :style="{ inlineSize: `${occupancyPercent(tenant.scope.inUseConcurrency, tenant.scope.maxConcurrency)}%` }"
                  />
                </div>
              </button>
            </div>
          </foreignObject>

          <!-- 第 3 层：爬虫 Spider 配额节点 -->
          <foreignObject
            v-for="spider in diagram.spiderNodes"
            :key="spider.id"
            :x="spider.x"
            :y="spider.y"
            :width="spider.w"
            :height="spider.h"
            overflow="visible"
          >
            <div xmlns="http://www.w3.org/1999/xhtml" class="mg-fo-fill">
              <button
                type="button"
                class="mg-node mg-node--spider"
                :disabled="!isInteractive"
                @mouseenter="hoveredNodeId = spider.id"
                @mouseleave="hoveredNodeId = null"
                @click="onSelectScope(spider.scope)"
              >
                <div class="mg-node__top">
                  <span class="mg-node__name mg-node__name--dot" :title="spiderNames.formatSpiderLabel(spider.scope.scopeId)">
                    <i class="mg-spider-dot" :style="{ backgroundColor: resolveSpiderPalette(spider.scope.scopeId).color }" />
                    <span>{{ spiderNames.displayNameOf(spider.scope.scopeId) || spider.scope.scopeId }}</span>
                  </span>
                  <span class="mg-node__badge mg-node__badge--info mg-mono">
                    {{ spider.scope.maxConcurrency !== null ? `≤ ${formatCount(spider.scope.maxConcurrency)}` : '∞' }}
                  </span>
                </div>
                <div class="mg-node__meta mg-mono">
                  <span>{{ formatUsage(spider.scope.inUseConcurrency, spider.scope.maxConcurrency) }}</span>
                  <span v-if="formatRps(spider.scope.maxRequestsPerSecond)">{{ formatRps(spider.scope.maxRequestsPerSecond) }}</span>
                  <span v-if="spider.scope.currentWaiting > 0" class="mg-node__wait">
                    {{ t('maguire.resources.arch_wait_short', { count: spider.scope.currentWaiting }) }}
                  </span>
                </div>
                <div class="mg-node__bar">
                  <div
                    class="mg-node__bar-fill mg-node__bar-fill--info"
                    :style="{ inlineSize: `${occupancyPercent(spider.scope.inUseConcurrency, spider.scope.maxConcurrency)}%` }"
                  />
                </div>
              </button>
            </div>
          </foreignObject>

          <!-- 第 4 层：活跃 / 最近运行批次节点 -->
          <foreignObject
            v-for="run in diagram.runNodes"
            :key="run.id"
            :x="run.x"
            :y="run.y"
            :width="run.w"
            :height="run.h"
            overflow="visible"
          >
            <div xmlns="http://www.w3.org/1999/xhtml" class="mg-fo-fill">
              <button
                type="button"
                class="mg-node mg-node--run"
                :class="{ 'is-idle': !run.isActive }"
                @mouseenter="hoveredNodeId = run.id"
                @mouseleave="hoveredNodeId = null"
                @click="emit('inspectRun', run.scope.scopeId)"
              >
                <div class="mg-node__top">
                  <span class="mg-node__name mg-mono">Run #{{ shortRunId(run.scope.scopeId) }}</span>
                  <XhTagRoot size="sm" variant="subtle" :tone="statusTone(run.state)">
                    <XhTagLabel>{{ run.state }}</XhTagLabel>
                  </XhTagRoot>
                </div>
                <div class="mg-node__meta mg-mono">
                  <span class="mg-node__name--dot" :title="spiderNames.formatSpiderLabel(run.parentSpiderId)">
                    <i class="mg-spider-dot" :style="{ backgroundColor: resolveSpiderPalette(run.parentSpiderId).color }" />
                    <span>{{ spiderNames.displayNameOf(run.parentSpiderId) || run.parentSpiderId }}</span>
                  </span>
                  <span>{{ run.routingLabel || (run.isActive ? `${t('maguire.resources.live_executing')} ${run.executing}` : `${run.succeeded}/${run.total}`) }}</span>
                </div>
              </button>
            </div>
          </foreignObject>

          <!-- 第 5 层左：外部目标与主机硬限制（Domain / Source / IP / RPS / 主机上限） -->
          <foreignObject
            :x="diagram.constraintsBox.x"
            :y="diagram.constraintsBox.y"
            :width="diagram.constraintsBox.w"
            :height="diagram.constraintsBox.h"
            overflow="visible"
          >
            <div
              xmlns="http://www.w3.org/1999/xhtml"
              class="mg-fo-fill"
              @mouseenter="hoveredNodeId = diagram.constraintsBox.id"
              @mouseleave="hoveredNodeId = null"
            >
              <div class="mg-panel mg-panel--constraint">
                <div class="mg-panel__head">
                  <span class="mg-panel__title">
                    <Icon icon="lucide:shield-alert" width="14" height="14" />
                    <span>{{ t('maguire.resources.arch_external_limits_title') }}</span>
                  </span>
                  <span class="mg-panel__tag">{{ t('maguire.resources.arch_external_limits_sub') }}</span>
                </div>

                <div class="mg-panel__chips">
                  <button
                    v-for="node in externalLimitNodes.slice(0, 6)"
                    :key="node.rowKey"
                    type="button"
                    class="mg-limit-chip"
                    :class="{ 'is-waiting': node.currentWaiting > 0 }"
                    :disabled="!isInteractive"
                    @click="onSelectScope(node)"
                  >
                    <span class="mg-limit-chip__kind">{{ node.scope }}</span>
                    <span class="mg-limit-chip__id mg-mono">{{ node.scopeId }}</span>
                    <span class="mg-limit-chip__val mg-mono">{{ formatUsage(node.inUseConcurrency, node.maxConcurrency) }}</span>
                    <span v-if="formatRps(node.maxRequestsPerSecond)" class="mg-limit-chip__rps mg-mono">
                      {{ formatRps(node.maxRequestsPerSecond) }}
                    </span>
                  </button>
                  <span v-if="externalLimitNodes.length === 0" class="mg-panel__empty">
                    {{ t('maguire.resources.arch_no_external_limits') }}
                  </span>
                </div>

                <div class="mg-panel__foot">
                  {{ t('maguire.resources.arch_host_budget_line') }}
                </div>
              </div>
            </div>
          </foreignObject>

          <!-- 第 5 层右：中央 DRR 公平调度 + ResourceGovernor -->
          <foreignObject
            :x="diagram.governorBox.x"
            :y="diagram.governorBox.y"
            :width="diagram.governorBox.w"
            :height="diagram.governorBox.h"
            overflow="visible"
          >
            <div
              xmlns="http://www.w3.org/1999/xhtml"
              class="mg-fo-fill"
              @mouseenter="hoveredNodeId = diagram.governorBox.id"
              @mouseleave="hoveredNodeId = null"
            >
              <div class="mg-panel mg-panel--governor">
                <div class="mg-panel__head">
                  <span class="mg-panel__title">
                    <Icon icon="lucide:cpu" width="15" height="15" />
                    <span>{{ t('maguire.resources.quota_tree_governor') }}</span>
                  </span>
                  <span class="mg-panel__tag mg-mono">
                    {{ t('maguire.resources.arch_authority_backend', { backend: globalSummary.storageLabel }) }}
                  </span>
                </div>

                <p class="mg-panel__desc">
                  {{ t('maguire.resources.arch_governor_desc') }}
                </p>

                <div class="mg-panel__stages">
                  <div class="mg-stage-chip">
                    <span class="mg-stage-chip__k">HTTP</span>
                    <strong class="mg-stage-chip__v mg-mono">{{ formatUsage(globalSummary.totalHttpInUse, globalSummary.globalCap) }}</strong>
                  </div>
                  <div class="mg-stage-chip" :class="{ 'is-warn': globalSummary.totalHttpWaiters > 0 }">
                    <span class="mg-stage-chip__k">{{ t('maguire.resources.waiting_tasks') }}</span>
                    <strong class="mg-stage-chip__v mg-mono">{{ formatCount(globalSummary.totalHttpWaiters) }}</strong>
                  </div>
                  <div
                    v-for="pill in stagePills.slice(0, 4)"
                    :key="pill.key"
                    class="mg-stage-chip"
                    :class="{ 'is-warn': pill.waiting > 0 }"
                  >
                    <span class="mg-stage-chip__k">{{ pill.label }}</span>
                    <strong class="mg-stage-chip__v mg-mono">{{ pill.value }}</strong>
                  </div>
                </div>
              </div>
            </div>
          </foreignObject>

          <!-- 第 6 层：服务器 / Worker 节点实时运行态卡片 -->
          <foreignObject
            v-for="worker in diagram.workerNodes"
            :key="worker.id"
            :x="worker.x"
            :y="worker.y"
            :width="worker.w"
            :height="worker.h"
            overflow="visible"
          >
            <div xmlns="http://www.w3.org/1999/xhtml" class="mg-fo-fill">
              <button
                type="button"
                class="mg-worker"
                :class="{ 'is-overflow': worker.isOverflowSummary }"
                @mouseenter="hoveredNodeId = worker.id"
                @mouseleave="hoveredNodeId = null"
                @click="emit('inspectWorker', worker.workerId)"
              >
                <template v-if="worker.isOverflowSummary">
                  <div class="mg-worker__head">
                    <span class="mg-worker__id">
                      <Icon icon="lucide:layers" width="13" height="13" />
                      <span>{{ t('maguire.resources.arch_worker_overflow_title', { count: worker.overflowCount ?? 0 }) }}</span>
                    </span>
                  </div>
                  <div class="mg-worker__role">
                    <span>{{ t('maguire.resources.arch_worker_overflow_zones', { zones: worker.overflowZoneCount ?? 1, shards: worker.overflowShardCount ?? 0 }) }}</span>
                  </div>
                  <div class="mg-worker__grid">
                    <div class="mg-worker__cell">
                      <span class="mg-worker__k">{{ t('maguire.resources.arch_worker_exec_pending') }}</span>
                      <strong class="mg-mono">{{ worker.executing }} / {{ worker.leasedPending }}</strong>
                    </div>
                    <div class="mg-worker__cell">
                      <span class="mg-worker__k">HTTP / {{ t('maguire.resources.browser_sessions') }}</span>
                      <strong class="mg-mono">{{ formatCount(worker.httpInUse) }} / {{ worker.browserSlots }}</strong>
                    </div>
                    <div class="mg-worker__cell">
                      <span class="mg-worker__k">CPU</span>
                      <strong class="mg-mono">{{ formatCpu(worker.cpuPercent) }}</strong>
                    </div>
                    <div class="mg-worker__cell">
                      <span class="mg-worker__k">{{ t('maguire.resources.arch_worker_mem') }}</span>
                      <strong class="mg-mono">{{ formatRss(worker.rssMb) }}</strong>
                    </div>
                  </div>
                  <div class="mg-worker__foot">
                    <span class="mg-worker__cta">{{ t('maguire.resources.arch_worker_overflow_cta', { total: worker.overflowTotalCount ?? 0 }) }}</span>
                  </div>
                </template>
                <template v-else>
                  <div class="mg-worker__head">
                    <span class="mg-worker__id mg-mono">
                      <Icon icon="lucide:server" width="13" height="13" />
                      <span>{{ worker.workerId }}</span>
                    </span>
                    <div class="mg-worker__badges">
                      <XhTagRoot v-if="worker.zone" size="sm" variant="outline" tone="info">
                        <XhTagLabel>{{ worker.zone }}</XhTagLabel>
                      </XhTagRoot>
                      <XhTagRoot size="sm" variant="subtle" :tone="archHostStatusTone(worker)">
                        <XhTagLabel>{{ formatArchHostStatus(worker) }}</XhTagLabel>
                      </XhTagRoot>
                    </div>
                  </div>

                  <div class="mg-worker__role mg-mono">
                    <span>{{ formatWorkerPartitions(worker.partitions) }}</span>
                    <span v-if="worker.processorCount">{{ worker.processorCount }} vCPU</span>
                  </div>

                  <HostSlotStack
                    :concurrency="worker.workerConcurrency"
                    :leased-pending="worker.leasedPending"
                    :executing="worker.executing"
                    :activities="worker.activitySlices"
                    :is-stale="worker.isTelemetryStale"
                    :highlight-spider-id="hoveredSpiderId"
                    :highlight-run-id="hoveredRunId"
                    compact
                  />

                  <div class="mg-worker__grid">
                    <div class="mg-worker__cell">
                      <span class="mg-worker__k">CPU</span>
                      <strong class="mg-mono">{{ formatCpu(worker.cpuPercent) }}</strong>
                    </div>
                    <div class="mg-worker__cell">
                      <span class="mg-worker__k">{{ t('maguire.resources.arch_worker_mem') }}</span>
                      <strong class="mg-mono">{{ formatRss(worker.rssMb) }}</strong>
                    </div>
                  </div>

                  <div class="mg-worker__foot">
                    <template v-if="worker.activeSpiders.length > 0">
                      <span
                        v-for="sid in worker.activeSpiders.slice(0, 2)"
                        :key="sid"
                        class="mg-worker__pill mg-mono"
                        :style="{
                          backgroundColor: resolveSpiderPalette(sid).bg,
                          borderColor: resolveSpiderPalette(sid).border,
                          color: resolveSpiderPalette(sid).color,
                        }"
                      >
                        {{ sid }}
                      </span>
                    </template>
                    <span v-else class="mg-worker__idle">
                      {{ t('maguire.resources.arch_worker_standby', { plugins: worker.loadedPluginCount }) }}
                    </span>
                    <span v-if="worker.maxBufferedBytes !== null" class="mg-worker__buf mg-mono">
                      {{ formatFileSize(worker.bufferedBytes ?? 0) }} / {{ formatFileSize(worker.maxBufferedBytes) }}
                    </span>
                  </div>
                </template>
              </button>
            </div>
          </foreignObject>
        </svg>
      </div>
    </div>

    <!-- 底部动态配额生效规则与防超卖实时验算条（对应 02-quota 底部规则便签） -->
    <footer class="mg-arch__note">
      <Icon icon="lucide:file-check-2" width="16" height="16" class="mg-arch__note-icon" />
      <div class="mg-arch__note-lines">
        <p class="mg-arch__note-line">
          <template v-if="globalSummary.globalCap !== null">
            {{ globalSummary.isTenantOversubscribed
              ? t('maguire.resources.arch_rule_oversubscribed', {
                tenantSum: formatCount(globalSummary.tenantNominalSum),
                globalCap: formatCount(globalSummary.globalCap),
              })
              : t('maguire.resources.arch_rule_within_cap', {
                tenantSum: formatCount(globalSummary.tenantNominalSum),
                globalCap: formatCount(globalSummary.globalCap),
              }) }}
          </template>
          <template v-else>
            {{ t('maguire.resources.arch_rule_no_global_cap', {
              tenantSum: formatCount(globalSummary.tenantNominalSum),
            }) }}
          </template>
        </p>
        <p class="mg-arch__note-line mg-arch__note-line--muted">
          {{ t('maguire.resources.arch_rule_lease_semantics', {
            spiderSum: formatCount(globalSummary.spiderNominalSum),
          }) }}
        </p>
      </div>
    </footer>
  </section>
</template>

<style scoped>
.mg-arch {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding: var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-default);
  border-radius: var(--xh-shape-surface);
}

.mg-arch__header {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-3);
  align-items: flex-start;
  justify-content: space-between;
}

.mg-arch__titles {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-arch__title-line {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-arch__accent-icon {
  flex-shrink: 0;
  color: var(--xh-fg-brand);
}

.mg-arch__title {
  margin: 0;
  font-size: var(--xh-font-size-md);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-arch__subtitle {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-arch__toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-arch__zoom {
  display: inline-flex;
  align-items: center;
  padding: 0 var(--xh-space-1);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-arch__zoom-readout {
  min-inline-size: 3rem;
  padding: 0 var(--xh-space-1);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
  cursor: pointer;
  background: transparent;
  border: 0;
}

.mg-arch__legend {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-3);
  align-items: center;
  padding: var(--xh-space-2) var(--xh-space-3);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-arch__legend-item {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-arch__legend-tip {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  margin-inline-start: auto;
  color: var(--xh-fg-brand);
}

.mg-arch__dot {
  display: inline-block;
  inline-size: 0.625rem;
  block-size: 0.625rem;
  border-radius: var(--xh-shape-pill);
}

.mg-arch__dot--global {
  background-color: var(--xh-fg-brand);
}

.mg-arch__dot--tenant {
  background-color: var(--xh-fg-success);
}

.mg-arch__dot--spider {
  background-color: var(--xh-fg-info);
}

.mg-arch__dot--governor {
  background-color: var(--xh-fg-warning);
}

.mg-arch__dot--worker {
  background-color: color-mix(in srgb, var(--xh-fg-success) 70%, var(--xh-fg-brand));
}

.mg-arch__viewport {
  inline-size: 100%;
  overflow-x: auto;
  background-color: var(--xh-bg-subtle);
  background-image: radial-gradient(color-mix(in srgb, var(--xh-border-default) 70%, transparent) 1px, transparent 1px);
  background-size: 1.25rem 1.25rem;
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-arch__canvas-wrap {
  min-inline-size: 100%;
  margin: 0 auto;
  padding: var(--xh-space-2);
}

.mg-arch__svg {
  display: block;
  inline-size: 100%;
  block-size: auto;
  overflow: visible;
}

.mg-arch__marker--hierarchy {
  fill: var(--xh-fg-muted);
}

.mg-arch__marker--gold {
  fill: var(--xh-fg-warning);
}

.mg-arch__edge {
  stroke-width: 1.5;
  transition:
    opacity 0.16s ease,
    stroke-width 0.16s ease;
}

.mg-arch__edge--hierarchy,
.mg-arch__edge--governor {
  stroke: color-mix(in srgb, var(--xh-fg-muted) 72%, var(--xh-border-default));
}

.mg-arch__edge--constraint,
.mg-arch__edge--grant {
  stroke: var(--xh-fg-warning);
  stroke-width: 2;
}

.mg-arch__edge.is-dashed {
  stroke-dasharray: 5 4;
}

.mg-arch__edges .is-dimmed {
  opacity: 0.28;
}

.mg-arch__edges .is-highlighted .mg-arch__edge {
  stroke: var(--xh-fg-brand);
  stroke-width: 2.4;
}

.mg-arch__edge-pill {
  fill: var(--xh-bg-surface);
  stroke: color-mix(in srgb, var(--xh-fg-warning) 55%, var(--xh-border-default));
  stroke-width: 1;
}

.mg-arch__edge-label {
  font-size: var(--xh-font-size-xs);
  font-weight: var(--xh-font-weight-semibold);
  fill: var(--xh-fg-warning);
}

.mg-fo-fill {
  inline-size: 100%;
  block-size: 100%;
}

/* 通用可点击架构图节点 */
.mg-node {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  inline-size: 100%;
  block-size: 100%;
  padding: var(--xh-space-2) var(--xh-space-3);
  font: inherit;
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  border-radius: var(--xh-shape-surface);
  transition:
    border-color 0.15s ease,
    transform 0.15s ease,
    box-shadow 0.15s ease;
}

.mg-node:disabled {
  cursor: default;
}

.mg-node:not(:disabled):hover {
  border-color: var(--xh-fg-brand);
  transform: translateY(-0.0625rem);
}

.mg-node--global {
  background-color: color-mix(in srgb, var(--xh-fg-brand) 12%, var(--xh-bg-surface));
  border: 2px solid color-mix(in srgb, var(--xh-fg-brand) 65%, var(--xh-border-default));
}

.mg-node--tenant {
  background-color: color-mix(in srgb, var(--xh-fg-success) 11%, var(--xh-bg-surface));
  border: 1.5px solid color-mix(in srgb, var(--xh-fg-success) 52%, var(--xh-border-default));
}

.mg-node--tenant.is-dashed {
  background-color: var(--xh-bg-surface);
  border-color: var(--xh-border-default);
  border-style: dashed;
}

.mg-node--spider {
  background-color: color-mix(in srgb, var(--xh-fg-info) 9%, var(--xh-bg-surface));
  border: 1.5px solid color-mix(in srgb, var(--xh-fg-info) 45%, var(--xh-border-default));
}

.mg-node--run {
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-default);
}

.mg-node--run .mg-node__meta span {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-node--run.is-idle {
  border-style: dashed;
  opacity: 0.85;
}

.mg-node__top {
  display: flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
}

.mg-node__title {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-node__name {
  overflow: hidden;
  text-overflow: ellipsis;
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
  white-space: nowrap;
}

.mg-node__badge {
  flex-shrink: 0;
  padding: var(--xh-space-0_5) var(--xh-space-2);
  font-size: var(--xh-font-size-xs);
  font-weight: var(--xh-font-weight-semibold);
  border-radius: var(--xh-shape-pill);
}

.mg-node__badge--brand {
  color: var(--xh-fg-brand);
  background-color: var(--xh-bg-surface);
  border: 1px solid color-mix(in srgb, var(--xh-fg-brand) 40%, transparent);
}

.mg-node__badge--success {
  color: var(--xh-fg-success);
  background-color: var(--xh-bg-surface);
  border: 1px solid color-mix(in srgb, var(--xh-fg-success) 40%, transparent);
}

.mg-node__badge--info {
  color: var(--xh-fg-info);
  background-color: var(--xh-bg-surface);
  border: 1px solid color-mix(in srgb, var(--xh-fg-info) 40%, transparent);
}

.mg-node__sub {
  overflow: hidden;
  text-overflow: ellipsis;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-node__meta {
  display: flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  justify-content: space-between;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
}

.mg-node__wait {
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-warning);
}

.mg-node__bar {
  inline-size: 100%;
  block-size: 0.25rem;
  overflow: hidden;
  background-color: color-mix(in srgb, var(--xh-fg-muted) 18%, transparent);
  border-radius: var(--xh-shape-pill);
}

.mg-node__bar-fill {
  block-size: 100%;
  border-radius: var(--xh-shape-pill);
  transition: inline-size 0.25s ease;
}

.mg-node__bar-fill--brand {
  background-color: var(--xh-fg-brand);
}

.mg-node__bar-fill--success {
  background-color: var(--xh-fg-success);
}

.mg-node__bar-fill--info {
  background-color: var(--xh-fg-info);
}

/* 第 5 层：外部约束面板与中央 DRR 调度面板 */
.mg-panel {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  inline-size: 100%;
  block-size: 100%;
  padding: var(--xh-space-2_5) var(--xh-space-3);
  background-color: color-mix(in srgb, var(--xh-fg-warning) 13%, var(--xh-bg-surface));
  border: 1.5px solid color-mix(in srgb, var(--xh-fg-warning) 60%, var(--xh-border-default));
  border-radius: var(--xh-shape-surface);
}

.mg-panel--governor {
  border-width: 2px;
}

.mg-panel__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-panel__title {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-panel__tag {
  flex-shrink: 0;
  padding: var(--xh-space-0_5) var(--xh-space-2);
  font-size: var(--xh-font-size-xs);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-warning);
  background-color: var(--xh-bg-surface);
  border: 1px solid color-mix(in srgb, var(--xh-fg-warning) 45%, transparent);
  border-radius: var(--xh-shape-pill);
}

.mg-panel__desc {
  margin: 0;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
}

.mg-panel__chips {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
  max-block-size: 6.5rem;
  overflow-y: auto;
}

.mg-limit-chip {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  padding: var(--xh-space-0_5) var(--xh-space-2);
  font: inherit;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-default);
  cursor: pointer;
  background-color: var(--xh-bg-surface);
  border: 1px solid color-mix(in srgb, var(--xh-fg-warning) 42%, var(--xh-border-subtle));
  border-radius: var(--xh-shape-control);
  transition: border-color 0.15s ease;
}

.mg-limit-chip__val,
.mg-limit-chip__rps {
  padding-inline-start: var(--xh-space-2);
  border-inline-start: 1px solid var(--xh-border-subtle);
}

.mg-limit-chip:not(:disabled):hover {
  border-color: var(--xh-fg-brand);
}

.mg-limit-chip.is-waiting {
  border-color: var(--xh-fg-danger);
}

.mg-limit-chip__kind {
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-warning);
}

.mg-limit-chip__id {
  max-inline-size: 11rem;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-limit-chip__val {
  font-weight: var(--xh-font-weight-semibold);
}

.mg-limit-chip__rps {
  color: var(--xh-fg-muted);
}

.mg-panel__empty {
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
}

.mg-panel__foot {
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
}

.mg-panel__stages {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
}

.mg-stage-chip {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: baseline;
  padding: var(--xh-space-0_5) var(--xh-space-2);
  font-size: var(--xh-font-size-xs);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-control);
}

.mg-stage-chip.is-warn {
  border-color: var(--xh-fg-warning);
}

.mg-stage-chip__k {
  color: var(--xh-fg-muted);
}

.mg-stage-chip__v {
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

/* 第 6 层：服务器 / Worker 节点实时卡片 */
.mg-worker {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  inline-size: 100%;
  block-size: 100%;
  padding: var(--xh-space-2_5) var(--xh-space-3);
  font: inherit;
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  background-color: color-mix(in srgb, var(--xh-fg-success) 8%, var(--xh-bg-surface));
  border: 1.5px solid color-mix(in srgb, var(--xh-fg-success) 48%, var(--xh-border-default));
  border-radius: var(--xh-shape-surface);
  transition:
    border-color 0.15s ease,
    transform 0.15s ease;
}

.mg-worker:hover {
  border-color: var(--xh-fg-brand);
  transform: translateY(-0.0625rem);
}

.mg-worker.is-overflow {
  background-color: var(--xh-bg-surface);
  border-style: dashed;
}

.mg-worker__head {
  display: flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  justify-content: space-between;
}

.mg-worker__badges {
  display: inline-flex;
  flex-shrink: 0;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-worker__cta {
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-brand);
}

.mg-worker__id {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  overflow: hidden;
  text-overflow: ellipsis;
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  white-space: nowrap;
}

.mg-worker__role {
  display: flex;
  gap: var(--xh-space-1_5);
  justify-content: space-between;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
}

.mg-worker__grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-1) var(--xh-space-2);
  padding: var(--xh-space-1_5) var(--xh-space-2);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-control);
}

.mg-worker__cell {
  display: flex;
  gap: var(--xh-space-1);
  align-items: baseline;
  justify-content: space-between;
  font-size: var(--xh-font-size-xs);
}

.mg-worker__k {
  color: var(--xh-fg-muted);
}

.mg-worker__foot {
  display: flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  justify-content: space-between;
  font-size: var(--xh-font-size-xs);
}

.mg-node__name--dot {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  min-inline-size: 0;
}

.mg-spider-dot {
  display: block;
  flex-shrink: 0;
  inline-size: 0.4375rem;
  block-size: 0.4375rem;
  border-radius: var(--xh-shape-pill);
}

.mg-worker__pill {
  padding: var(--xh-space-0_5) var(--xh-space-1_5);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-brand);
  background-color: var(--xh-bg-brand-subtle);
  border-radius: var(--xh-shape-pill);
}

.mg-worker__idle {
  overflow: hidden;
  text-overflow: ellipsis;
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-worker__buf {
  flex-shrink: 0;
  color: var(--xh-fg-muted);
}

/* 底部动态配额规则验算条 */
.mg-arch__note {
  display: flex;
  gap: var(--xh-space-2);
  align-items: flex-start;
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-arch__note-icon {
  flex-shrink: 0;
  margin-block-start: var(--xh-space-0_5);
  color: var(--xh-fg-brand);
}

.mg-arch__note-lines {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0_5);
}

.mg-arch__note-line {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
}

.mg-arch__note-line--muted {
  color: var(--xh-fg-muted);
}
</style>
