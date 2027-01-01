<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { Tone } from '@xihan-ui/core'
import type { CartesianSeries, ChartDatumDetails, ChartRow } from '@xihan-ui/headless'
import type { JsonRecord, NormalizedRunItem } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhAlertTitle,
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
  XhCartesianChartEmpty,
  XhCartesianChartLegend,
  XhCartesianChartPlot,
  XhCartesianChartRoot,
  XhCartesianChartTooltip,
  XhCartesianChartViewport,
  XhCartesianChartZoomSlider,
  XhEmptyStateDescription,
  XhEmptyStateIndicator,
  XhEmptyStateRoot,
  XhEmptyStateTitle,
  XhHierarchyChartEmpty,
  XhHierarchyChartPlot,
  XhHierarchyChartRoot,
  XhHierarchyChartTooltip,
  XhHierarchyChartViewport,
  XhPieChartRoot,
  XhProgress,
  XhSparkline,
  XhStatisticLabel,
  XhStatisticRoot,
  XhStatisticValue,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { renderTag, XChartInView, XDataTable, XPageShell, XSegmented } from '~/components'
import { toastLoadFailed } from '~/composables'
import {
  mgAlerts,
  mgCalls,
  mgCluster,
  mgDashboard,
  mgPackages,
  mgPlans,
  mgResources,
  mgResults,
  mgRuns,
  mgServices,
  mgSpiders,
  mgTraces,
} from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate, formatFileSize } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  coverageTone,
  createRequestGuard,
  extractRecordList,
  formatCount,
  formatDurationMs,
  formatPercent,
  healthTone,
  isActionableId,
  isRecord,
  normalizeBlockingEntries,
  normalizeResourceScopes,
  normalizeRunItem,
  pickBoolean,
  pickNumber,
  pickRecord,
  pickString,
  severityTone,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'
import { useSpiderDisplayNames } from '../../composables/useSpiderDisplayNames'

type OverviewResp = ResponseOf<'mg-dashboard.overview'>
type TrendsResp = ResponseOf<'mg-dashboard.trends'>
type OutputStatsResp = ResponseOf<'mg-dashboard.output-stats'>
type CoverageResp = ResponseOf<'mg-dashboard.coverage'>
type CallsSummaryResp = ResponseOf<'mg-calls.summary'>
type DatasetsResp = ResponseOf<'mg-results.datasets'>
type TopologyResp = ResponseOf<'mg-cluster.topology'>
type BlockingResp = ResponseOf<'mg-resources.blocking'>
type AlertIncidentRow = ResponseOf<'mg-alerts.incidents'>['items'][number]
type AlertRuleRow = ResponseOf<'mg-alerts.rules'>['items'][number]
type PackageRow = ResponseOf<'mg-packages.list'>['items'][number]
type ServiceRow = ResponseOf<'mg-services.list'>['items'][number]
type DatasetItem = DatasetsResp['items'][number]

type TrendViewMode = 'runs_browser' | 'failures' | 'queue_wait'
type CatalogTabMode = 'spiders' | 'plans'

interface OverviewWorkerRow {
  workerId: string
  hostRole: string | null
  workerConcurrency: number | null
  zone: string | null
  state: string
  isStale: boolean
  isTelemetryStale: boolean
  cpuPercent: number | null
  rssMb: number | null
  childRssMb: number | null
  executing: number
  shardCount: number
}

interface OverviewSpiderRow {
  spiderId: string
  defaultVersion: string
  operationCount: number
  packageId: string
}

interface OverviewPlanRow {
  planId: string
  spiderId: string
  cronExpression: string
  enabled: boolean
  nextFireAtUtc: string
}

interface QuickJumpItem {
  key: string
  label: string
  icon: string
  path: string
  query?: Record<string, string>
  visible: boolean
}

const ACTIVE_PLUGIN_STATES = new Set([
  'loaded',
  'active',
  'ready',
  'running',
  'enabled',
])
const CALL_CHART_Y_AXIS = { minSize: 48, grid: true, zero: true }
const COMPACT_CHART_Y_AXIS = { minSize: 40, grid: true, zero: true }

const { t, locale } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const spiderNames = useSpiderDisplayNames()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canReadDashboard = computed(() => auth.can('maguire.mg-dashboard.read'))
const canReadCalls = computed(() => auth.can('maguire.mg-calls.read'))
const canReadResults = computed(() => auth.can('maguire.mg-results.read'))
const canReadCluster = computed(() => auth.can('maguire.mg-cluster.read'))
const canReadResources = computed(() => auth.can('maguire.mg-resources.read'))
const canReadAlerts = computed(() => auth.can('maguire.mg-alerts.read'))
const canReadRuns = computed(() => auth.can('maguire.mg-runs.read'))
const canManageRuns = computed(() => auth.can('maguire.mg-runs.manage'))
const canReadSpiders = computed(() => auth.can('maguire.mg-spiders.read'))
const canReadPlans = computed(() => auth.can('maguire.mg-plans.read'))
const canReadPackages = computed(() => auth.can('maguire.mg-packages.read'))
const canReadServices = computed(() => auth.can('maguire.mg-services.read'))
const canReadTraces = computed(() => auth.can('maguire.mg-traces.read'))
const canReadRuntimes = computed(() => auth.can('maguire.mg-runtimes.read'))

const loading = ref(false)
const trendMode = ref<TrendViewMode>('runs_browser')
const catalogMode = ref<CatalogTabMode>('spiders')

const overview = ref<OverviewResp | null>(null)
const trends = ref<TrendsResp | null>(null)
const outputStats = ref<OutputStatsResp | null>(null)
const coverage = ref<CoverageResp | null>(null)
const callsSummary = ref<CallsSummaryResp | null>(null)
const datasets = ref<DatasetsResp | null>(null)
const topology = ref<TopologyResp | null>(null)
const blocking = ref<BlockingResp | null>(null)
const allIncidents = ref<AlertIncidentRow[]>([])
const alertRules = ref<AlertRuleRow[]>([])
const recentRuns = ref<NormalizedRunItem[]>([])
const spiderRows = ref<OverviewSpiderRow[]>([])
const planRows = ref<OverviewPlanRow[]>([])
const packageRows = ref<PackageRow[]>([])
const serviceRows = ref<ServiceRow[]>([])
const latestRunTraceCount = ref<number | null>(null)
const lastRefreshedAtUtc = ref<string | null>(null)

/** 把字节值安全换算为 MB，无效输入保持 null */
function bytesToMb(bytes: number | null | undefined): number | null {
  if (bytes === null || bytes === undefined || !Number.isFinite(bytes) || bytes < 0)
    return null
  return bytes / (1024 * 1024)
}

/** 限制百分比进度条数值到 0-100 区间 */
function clampPercent(value: number | null | undefined): number {
  if (value === null || value === undefined || !Number.isFinite(value))
    return 0
  return Math.max(0, Math.min(100, value))
}

/** 将 UTC 时间字符串格式化为短时钟标签（HH:mm 或 MM-DD HH:mm） */
function formatShortTime(iso: string | null | undefined, includeDate = false): string {
  if (!iso)
    return '-'
  const dt = new Date(iso)
  if (Number.isNaN(dt.getTime()))
    return iso
  if (includeDate) {
    return dt.toLocaleString(locale.value, {
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hour12: false,
    })
  }
  return dt.toLocaleTimeString(locale.value, {
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  })
}

/** 解析真实 Worker 遥测列表，口径与集群拓扑页保持一致 */
function parseTopologyWorkers(resp: TopologyResp | null): OverviewWorkerRow[] {
  if (!resp)
    return []
  const activityMap = isRecord(resp.workerActivities)
    ? resp.workerActivities
    : {}
  const rawWorkers = extractRecordList(resp.workers, ['items', 'workers', 'nodes', 'data'])
  const rawPartitions = extractRecordList(resp.partitions, [
    'items',
    'partitions',
    'shards',
    'data',
  ])

  // 统计每个节点当前持有的分片数
  const shardCounter = new Map<string, number>()
  for (const part of rawPartitions) {
    const ownerId = pickString(part, ['ownerWorkerId', 'workerId', 'owner'], '')
    if (ownerId)
      shardCounter.set(ownerId, (shardCounter.get(ownerId) ?? 0) + 1)
  }

  return rawWorkers.map((item: JsonRecord, idx: number): OverviewWorkerRow => {
    const workerId = pickString(item, ['workerId', 'id', 'name'], `worker-${idx}`)
    const activity = isRecord(activityMap[workerId])
      ? activityMap[workerId] as JsonRecord
      : null
    const processSample = pickRecord(activity, ['processSample'])
    const activityRows = extractRecordList(activity, ['activities'])

    // 累加该节点当前所有活跃执行槽位
    let executing = 0
    for (const act of activityRows) {
      executing += pickNumber(act, ['executing'], 0) ?? 0
    }

    const cpuPercent = pickNumber(processSample, ['processCpuPercent', 'cpuPercent', 'cpuUtilizationPercent'], null)
      ?? pickNumber(item, ['processCpuPercent', 'cpuPercent'], null)
    const rssMb = bytesToMb(
      pickNumber(processSample, ['workingSetBytes', 'rssBytes', 'cgroupMemoryBytes'], null)
      ?? pickNumber(activity, ['cgroupMemoryBytes'], null),
    ) ?? pickNumber(item, ['rssMb', 'memoryMb'], null)
    const childRssMb = bytesToMb(
      pickNumber(activity, ['childProcessTreeRssBytes'], null)
      ?? pickNumber(processSample, ['childProcessTreeRssBytes'], null),
    ) ?? pickNumber(item, ['childRssMb'], null)

    const state = pickString(activity, ['state', 'status', 'healthState'], '')
      || pickString(item, ['state', 'status', 'healthState'], 'Unknown')
    const isStale = pickBoolean(activity, ['isStale'], pickBoolean(item, ['isStale'], false))
    const isTelemetryStale = pickBoolean(activity, ['isTelemetryStale'], pickBoolean(item, ['isTelemetryStale'], false))
    const hostRole = pickString(activity, ['hostRole'], '') || pickString(item, ['hostRole'], '') || null
    const workerConcurrency = pickNumber(activity, ['workerConcurrency'], null) ?? pickNumber(item, ['workerConcurrency'], null)
    const zoneRaw = pickString(item, ['zone'], '') || pickString(activity, ['zone'], '')

    return {
      workerId,
      hostRole,
      workerConcurrency,
      zone: zoneRaw.trim() || null,
      state,
      isStale,
      isTelemetryStale,
      cpuPercent,
      rssMb,
      childRssMb,
      executing,
      shardCount: shardCounter.get(workerId) ?? 0,
    }
  })
}

/** 按 spiderId 去重解析默认激活逻辑 Spider 目录，避免历史版本重复计数 */
function parseSpiderRows(rawData: unknown): OverviewSpiderRow[] {
  const byId = new Map<string, { row: OverviewSpiderRow, active: boolean }>()
  for (const item of extractRecordList(rawData, ['items', 'spiders', 'data'])) {
    const spiderIds = Array.isArray(item.spiderIds)
      ? item.spiderIds.map(v => String(v)).filter(Boolean)
      : []
    const singleId = pickString(item, ['spiderId', 'id'], '')
    const targets = spiderIds.length > 0
      ? spiderIds
      : (singleId
          ? [singleId]
          : [])
    const defaultVersion = pickString(item, ['defaultVersion', 'activeVersion', 'version'], '-')
    const packageId = pickString(item, ['packageId', 'packageCode'], '-')
    const isActive = pickBoolean(item, ['isDefaultActive'], false)
      || pickString(item, ['state'], '').toLowerCase() === 'active'
    const operations = Array.isArray(item.operations)
      ? item.operations.length
      : (pickNumber(item, ['operationCount'], 0) ?? 0)
    for (const tid of targets) {
      const candidate = {
        spiderId: tid,
        defaultVersion,
        operationCount: operations,
        packageId,
      }
      const prev = byId.get(tid)
      // 优先保留默认激活版本；同激活态时保留更高版本号
      if (!prev) {
        byId.set(tid, { row: candidate, active: isActive })
      }
      else if (isActive && !prev.active) {
        byId.set(tid, { row: candidate, active: isActive })
      }
      else if (isActive === prev.active && defaultVersion.localeCompare(prev.row.defaultVersion, undefined, { numeric: true }) > 0) {
        byId.set(tid, { row: candidate, active: isActive })
      }
    }
  }
  return [
    ...byId.values(),
  ].map(entry => entry.row)
}

/** 解析 Cronos 调度计划列表 */
function parsePlanRows(rawData: unknown): OverviewPlanRow[] {
  return extractRecordList(rawData, ['items', 'plans', 'data']).map((item, idx) => ({
    planId: pickString(item, ['planId', 'id'], `plan-${idx}`),
    spiderId: pickString(item, ['spiderId', 'spider'], ''),
    cronExpression: pickString(item, ['cronExpression', 'schedule', 'cron'], '-'),
    enabled: pickBoolean(item, ['enabled', 'isEnabled'], true),
    nextFireAtUtc: pickString(item, ['nextFireAtUtc', 'nextRunAtUtc'], ''),
  }))
}

/** 按权限与独立容错分层并行拉取总览页全部真实数据源 */
async function fetchAll(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const query = ctx.queryContext()
    const hours = ctx.hoursNumber
    const pageReq = (size: number) => ({
      page: { index: 1, size },
      filters: [],
      sorts: [],
      keyword: null,
    })

    const [
      ovRes,
      trRes,
      outRes,
      covRes,
      callsRes,
      dsRes,
      topoRes,
      blockRes,
      incRes,
      ruleRes,
      runsRes,
      spidersRes,
      plansRes,
      pkgsRes,
      svcRes,
    ] = await Promise.allSettled([
      canReadDashboard.value
        ? mgDashboard.overview(query)
        : Promise.resolve(null),
      canReadDashboard.value
        ? mgDashboard.trends({ ...query, hours })
        : Promise.resolve(null),
      canReadDashboard.value
        ? mgDashboard.outputStats(query)
        : Promise.resolve(null),
      canReadDashboard.value
        ? mgDashboard.coverage(query)
        : Promise.resolve(null),
      canReadCalls.value
        ? mgCalls.summary({ hours })
        : Promise.resolve(null),
      canReadResults.value
        ? mgResults.datasets({ runtimeCode: query.runtimeCode, targetTenantId: query.targetTenantId })
        : Promise.resolve(null),
      canReadCluster.value
        ? mgCluster.topology({ runtimeCode: query.runtimeCode })
        : Promise.resolve(null),
      canReadResources.value
        ? mgResources.blocking({ runtimeCode: query.runtimeCode, targetTenantId: query.targetTenantId })
        : Promise.resolve(null),
      // 不再在请求层只过滤 status=open，保留 open+acked 与 overview.openIncidents 口径一致
      canReadAlerts.value
        ? mgAlerts.incidents(pageReq(50))
        : Promise.resolve(null),
      canReadAlerts.value
        ? mgAlerts.rules(pageReq(50))
        : Promise.resolve(null),
      canReadRuns.value
        ? mgRuns.list({ ...query, limit: 6 })
        : Promise.resolve(null),
      canReadSpiders.value
        ? mgSpiders.list(query)
        : Promise.resolve(null),
      canReadPlans.value
        ? mgPlans.list({ ...query, limit: 100 })
        : Promise.resolve(null),
      canReadPackages.value
        ? mgPackages.list(pageReq(100))
        : Promise.resolve(null),
      canReadServices.value
        ? mgServices.list(pageReq(100))
        : Promise.resolve(null),
    ])

    // 丢弃过期竞态响应，避免切运行域后旧数据覆盖新状态
    if (!reqGuard.isLatest(seq))
      return

    overview.value = ovRes.status === 'fulfilled'
      ? ovRes.value
      : null
    trends.value = trRes.status === 'fulfilled'
      ? trRes.value
      : null
    outputStats.value = outRes.status === 'fulfilled'
      ? outRes.value
      : null
    coverage.value = covRes.status === 'fulfilled'
      ? covRes.value
      : null
    callsSummary.value = callsRes.status === 'fulfilled'
      ? callsRes.value
      : null
    datasets.value = dsRes.status === 'fulfilled'
      ? dsRes.value
      : null
    topology.value = topoRes.status === 'fulfilled'
      ? topoRes.value
      : null
    blocking.value = blockRes.status === 'fulfilled'
      ? blockRes.value
      : null
    allIncidents.value = incRes.status === 'fulfilled'
      ? (incRes.value?.items ?? [])
      : []
    alertRules.value = ruleRes.status === 'fulfilled'
      ? (ruleRes.value?.items ?? [])
      : []
    planRows.value = plansRes.status === 'fulfilled' && plansRes.value
      ? parsePlanRows(plansRes.value.data)
      : []
    packageRows.value = pkgsRes.status === 'fulfilled'
      ? (pkgsRes.value?.items ?? [])
      : []
    serviceRows.value = svcRes.status === 'fulfilled'
      ? (svcRes.value?.items ?? [])
      : []

    if (spidersRes.status === 'fulfilled' && spidersRes.value) {
      spiderNames.registerFromResponse(spidersRes.value, spiderNames.currentCacheKey.value, spidersRes.value.coverage === 'complete')
      spiderRows.value = parseSpiderRows(spidersRes.value.data)
    }
    else {
      spiderRows.value = []
    }

    if (runsRes.status === 'fulfilled' && runsRes.value) {
      recentRuns.value = extractRecordList(runsRes.value.data, ['items', 'runs', 'data'])
        .map(normalizeRunItem)
        .filter((item): item is NormalizedRunItem => item !== null)
    }
    else {
      recentRuns.value = []
    }

    lastRefreshedAtUtc.value = overview.value?.sampledAtUtc
      ?? coverage.value?.sampledAtUtc
      ?? new Date().toISOString()

    // 若存在最近运行且有抓包查看权限，补充拉取该次运行真实 HTTP 抓包总数
    const topRunId = recentRuns.value[0]?.runId
    if (canReadTraces.value && topRunId && isActionableId(topRunId)) {
      try {
        const traceResp = await mgTraces.byRun({
          runId: topRunId,
          runtimeCode: query.runtimeCode,
          targetTenantId: query.targetTenantId,
          limit: 1,
        })
        if (reqGuard.isLatest(seq))
          latestRunTraceCount.value = traceResp.totalCount
      }
      catch {
        if (reqGuard.isLatest(seq))
          latestRunTraceCount.value = null
      }
    }
    else {
      latestRunTraceCount.value = null
    }

    // 仅当主总览接口本身失败时弹错提示，避免子数据源缺失引发通知风暴
    if (ovRes.status === 'rejected')
      toastLoadFailed(ovRes.reason)
  }
  catch (error) {
    if (!reqGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (reqGuard.isLatest(seq))
      loading.value = false
  }
}

/** 跳转到目标业务页面 */
function drillTo(path: string, query?: Record<string, string>): void {
  void router.push({ path, query })
}

/** 跳转到指定 Run 工作台并透传运行域上下文 */
function jumpToRun(runId: string, tab?: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (tab)
    query.tab = tab
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  drillTo('/maguire/runs', query)
}

/** 重新探测运行域清单并刷新总览 */
async function retryProbe(): Promise<void> {
  await ctx.loadRuntimes(true)
  ctx.triggerRefresh()
}

/** 切换到指定运行域过滤范围（点击已选运行域可恢复全部聚合） */
function toggleRuntimeFilter(runtimeCode: string): void {
  ctx.setRuntimeCode(ctx.runtimeCode === runtimeCode
    ? null
    : runtimeCode)
}

/** 把运行状态码翻译为中文语义标签与语气 */
function renderRunStateTag(state: string) {
  const norm = state.trim().toLowerCase()
  const labelMap: Record<string, string> = {
    running: t('maguire.overview.run_state_running'),
    succeeded: t('maguire.overview.run_state_succeeded'),
    completed: t('maguire.overview.run_state_succeeded'),
    completedwitherrors: t('maguire.overview.run_state_completed_with_errors'),
    paused: t('maguire.overview.run_state_paused'),
    draining: t('maguire.overview.run_state_draining'),
    failed: t('maguire.overview.run_state_failed'),
    cancelled: t('maguire.overview.run_state_cancelled'),
    canceled: t('maguire.overview.run_state_cancelled'),
  }
  return renderTag(labelMap[norm] ?? state, statusTone(state))
}

/** 把告警级别映射为中文语义标签 */
function severityLabel(severity: string): string {
  const norm = severity.trim().toLowerCase()
  if (norm === 'critical')
    return t('maguire.overview.sev_critical')
  if (norm === 'warning' || norm === 'warn')
    return t('maguire.overview.sev_warning')
  if (norm === 'info')
    return t('maguire.overview.sev_info')
  return severity
}

/** 把运行时健康状态映射为中文标签 */
function runtimeStatusLabel(state: string | null | undefined, isEnabled = true): string {
  if (!isEnabled)
    return t('maguire.overview.status_disabled')
  const norm = (state ?? '').trim().toLowerCase()
  if (norm === 'healthy' || norm === 'ok' || norm === 'ready' || norm === 'online')
    return t('maguire.overview.status_healthy')
  if (norm === 'degraded' || norm === 'partial' || norm === 'warning')
    return t('maguire.overview.status_degraded')
  if (norm === 'unreachable' || norm === 'unhealthy' || norm === 'offline' || norm === 'error')
    return t('maguire.overview.status_unreachable')
  return state || t('maguire.common.unknown')
}

/** 把覆盖度枚举映射为中文标签 */
function coverageLabel(cov: string | null | undefined): string {
  const norm = (cov ?? '').trim().toLowerCase()
  if (norm === 'complete')
    return t('maguire.overview.cov_complete')
  if (norm === 'partial')
    return t('maguire.overview.cov_partial')
  if (norm === 'unreachable' || norm === 'unavailable')
    return t('maguire.overview.cov_unreachable')
  return cov || t('maguire.common.unknown')
}

/** 把 Host 进程角色映射为中文标签 */
function hostRoleLabel(role: string | null): string {
  const norm = (role ?? '').trim().toLowerCase()
  if (norm === 'all')
    return t('maguire.overview.role_all')
  if (norm === 'worker')
    return t('maguire.overview.role_worker')
  if (norm === 'coordinator')
    return t('maguire.overview.role_coordinator')
  return t('maguire.common.unknown')
}

/** 未解决告警列表（排除 resolved，包含 open 与 acked，对齐顶部计数口径） */
const unresolvedIncidents = computed<AlertIncidentRow[]>(() =>
  allIncidents.value.filter(item => item.status.trim().toLowerCase() !== 'resolved'),
)

/** 严重级别未解决告警计数 */
const criticalIncidentsCount = computed<number>(() =>
  unresolvedIncidents.value.filter(item => item.severity.trim().toLowerCase() === 'critical').length,
)

/** 已启用告警规则计数 */
const enabledRulesCount = computed<number>(() =>
  alertRules.value.filter(rule => rule.isEnabled).length,
)

/** 覆盖度条目列表 */
const coverageItems = computed(() => coverage.value?.items ?? [])

/** 异常或不可达运行域列表 */
const unhealthyCoverageItems = computed(() =>
  coverageItems.value.filter(item =>
    item.isEnabled && (item.coverage !== 'complete' || Boolean(item.errorMessage)),
  ),
)

/** 平均或首个可达运行域探测延迟 */
const primaryProbeLatencyMs = computed<number | null>(() => {
  const latencies = coverageItems.value
    .filter(item => item.isEnabled && item.coverage !== 'unreachable' && Number.isFinite(item.latencyMs))
    .map(item => item.latencyMs)
  if (latencies.length === 0)
    return null
  return Math.round(latencies.reduce((acc, v) => acc + v, 0) / latencies.length)
})

/** 真实 Worker 节点列表 */
const workerRows = computed<OverviewWorkerRow[]>(() => parseTopologyWorkers(topology.value))

/** 解析后的物理数据集列表（按占用字节数降序） */
const datasetItems = computed<DatasetItem[]>(() =>
  [
    ...(datasets.value?.items ?? []),
  ].sort((a, b) => ((b.totalSizeBytes ?? 0) - (a.totalSizeBytes ?? 0)) || (b.rowCount - a.rowCount)),
)

/** 产出统计汇总对象 */
const outputSummary = computed(() => {
  const raw = isRecord(outputStats.value?.summary)
    ? outputStats.value!.summary
    : null
  return {
    validRecordCount: pickNumber(raw, ['validRecordCount', 'jsonRecordCount', 'recordCount'], null),
    totalJsonBytes: pickNumber(raw, ['totalJsonBytes', 'jsonBytes'], null),
    fileReferenceCount: pickNumber(raw, ['fileReferenceCount', 'assetFileCount'], null),
    distinctObjectCount: pickNumber(raw, ['distinctObjectCount'], null),
    totalLogicalBytes: pickNumber(raw, ['totalLogicalBytes'], null),
    deduplicatedPhysicalBytes: pickNumber(raw, ['deduplicatedPhysicalBytes', 'physicalBytes'], null),
    dedupSavingsBytes: pickNumber(raw, ['dedupSavingsBytes', 'savedBytes'], null),
  }
})

/** 有效调用汇总（优先 mgCalls.summary，缺失权限时回退 overview 24h 字段） */
const effectiveCalls = computed(() => {
  if (callsSummary.value) {
    return {
      total: callsSummary.value.totalCalls,
      succeeded: callsSummary.value.succeededCalls,
      failed: callsSummary.value.failedCalls,
      rejected: callsSummary.value.rejectedCalls,
      asyncJobs: callsSummary.value.asyncJobs,
      successRate: callsSummary.value.successRate,
      avgDurationMs: callsSummary.value.avgDurationMs,
      p95DurationMs: callsSummary.value.p95DurationMs,
      buckets: callsSummary.value.buckets ?? [],
    }
  }
  const ov = overview.value
  return {
    total: ov?.apiCalls24h ?? 0,
    succeeded: 0,
    failed: 0,
    rejected: 0,
    asyncJobs: 0,
    // 后端 MaguireCallMetrics.Summarize 返回 0-100 百分比；无调用时绝不渲染假 100.0%
    successRate: ov?.apiSuccessRate24h ?? 0,
    avgDurationMs: 0,
    p95DurationMs: 0,
    buckets: [],
  }
})

/** 诚实的 API 成功率文本：仅在真实存在调用时显示百分比 */
const honestSuccessRateText = computed<string>(() => {
  if (effectiveCalls.value.total <= 0)
    return t('maguire.overview.sub_no_calls')
  return formatPercent(effectiveCalls.value.successRate, false)
})

/** 双平面快捷导航胶囊 */
const controlQuickJumps = computed<QuickJumpItem[]>(() => [
  {
    key: 'runs',
    label: t('maguire.runs.title'),
    icon: 'lucide:play-circle',
    path: '/maguire/runs',
    visible: canReadRuns.value,
  },
  {
    key: 'spiders',
    label: t('maguire.spiders.title'),
    icon: 'lucide:bug',
    path: '/maguire/spiders',
    visible: canReadSpiders.value,
  },
  {
    key: 'cluster',
    label: t('maguire.cluster.title'),
    icon: 'lucide:network',
    path: '/maguire/cluster',
    visible: canReadCluster.value,
  },
  {
    key: 'resources',
    label: t('maguire.resources.title'),
    icon: 'lucide:sliders-horizontal',
    path: '/maguire/resources',
    visible: canReadResources.value,
  },
  {
    key: 'results',
    label: t('maguire.results.title'),
    icon: 'lucide:database',
    path: '/maguire/results',
    visible: canReadResults.value,
  },
  {
    key: 'plans',
    label: t('maguire.plans.title'),
    icon: 'lucide:calendar-clock',
    path: '/maguire/plans',
    visible: canReadPlans.value,
  },
].filter(item => item.visible))

const deliveryQuickJumps = computed<QuickJumpItem[]>(() => [
  {
    key: 'alerts',
    label: t('maguire.alerts.title'),
    icon: 'lucide:bell-ring',
    path: '/maguire/alerts',
    visible: canReadAlerts.value,
  },
  {
    key: 'services',
    label: t('maguire.services.title'),
    icon: 'lucide:webhook',
    path: '/maguire/services',
    visible: canReadServices.value,
  },
  {
    key: 'calls',
    label: t('maguire.calls.title'),
    icon: 'lucide:activity',
    path: '/maguire/calls',
    visible: canReadCalls.value,
  },
  {
    key: 'runtimes',
    label: t('maguire.runtimes.title'),
    icon: 'lucide:server',
    path: '/maguire/cluster',
    query: { tab: 'runtimes' },
    visible: canReadRuntimes.value,
  },
].filter(item => item.visible))

/** 按时间桶聚合分钟采样器真实指标（active_runs / browser_active_sessions / failures / queue_wait_ms） */
const trendRows = computed<Array<ChartRow>>(() => {
  const points = trends.value?.points ?? []
  const byBucket = new Map<string, {
    bucketUtc: string
    bucket: string
    active_runs: number
    browser_active_sessions: number
    failures: number
    queue_wait_ms: number
  }>()
  const includeDate = ctx.hoursNumber > 24

  for (const pt of points) {
    const key = pt.bucketUtc
    let row = byBucket.get(key)
    if (!row) {
      row = {
        bucketUtc: key,
        bucket: formatShortTime(key, includeDate),
        active_runs: 0,
        browser_active_sessions: 0,
        failures: 0,
        queue_wait_ms: 0,
      }
      byBucket.set(key, row)
    }
    const metric = pt.metricName.toLowerCase()
    if (metric === 'active_runs')
      row.active_runs += pt.latestValue
    else if (metric === 'browser_active_sessions')
      row.browser_active_sessions += pt.latestValue
    else if (metric === 'failures')
      row.failures += pt.deltaValue || pt.latestValue
    else if (metric === 'queue_wait_ms')
      row.queue_wait_ms = Math.max(row.queue_wait_ms, pt.maxValue || pt.latestValue)
  }

  return [
    ...byBucket.values(),
  ].sort((a, b) => a.bucketUtc.localeCompare(b.bucketUtc))
})

/** 运行时指标趋势最新采样桶时间 */
const latestTrendBucketLabel = computed<string>(() => {
  const rows = trendRows.value
  if (rows.length === 0)
    return '-'
  return rows[rows.length - 1]!.bucket as string
})

/** Hero 卡片 #2：active_runs 真实迷你面积图数据 */
const activeRunsSparkData = computed(() =>
  trendRows.value.map(row => ({
    x: row.bucket,
    y: Number(row.active_runs ?? 0),
  })),
)

/** Hero 卡片 #4：OpenAPI 调用桶真实迷你柱状图数据 */
const apiCallsSparkData = computed(() =>
  effectiveCalls.value.buckets.map(b => ({
    x: formatShortTime(b.bucketUtc, ctx.hoursNumber > 24),
    y: b.totalCalls,
  })),
)

/** 趋势图切换器选项 */
const trendModeOptions = computed<Array<{ label: string, value: TrendViewMode }>>(() => [
  {
    label: t('maguire.overview.tab_runs_browser'),
    value: 'runs_browser',
  },
  {
    label: t('maguire.overview.tab_failures'),
    value: 'failures',
  },
  {
    label: t('maguire.overview.tab_queue_wait'),
    value: 'queue_wait',
  },
])

/** 当前趋势视图系列定义（严格禁止同一张图混用 slot 与 tone） */
const activeTrendSeries = computed<CartesianSeries[]>(() => {
  if (trendMode.value === 'failures') {
    return [
      {
        id: 'failures',
        name: t('maguire.overview.series_failures'),
        mark: 'bar',
        x: 'bucket',
        y: 'failures',
        tone: 'danger',
      },
    ]
  }
  if (trendMode.value === 'queue_wait') {
    return [
      {
        id: 'queue_wait_ms',
        name: t('maguire.overview.series_queue_wait'),
        mark: 'line',
        x: 'bucket',
        y: 'queue_wait_ms',
        area: true,
        curve: 'monotone',
        symbols: 'none',
        tone: 'warning',
      },
    ]
  }
  return [
    {
      id: 'active_runs',
      name: t('maguire.overview.series_active_runs'),
      mark: 'line',
      x: 'bucket',
      y: 'active_runs',
      area: true,
      curve: 'monotone',
      symbols: 'none',
      slot: 1,
    },
    {
      id: 'browser_active_sessions',
      name: t('maguire.overview.series_browser_sessions'),
      mark: 'line',
      x: 'bucket',
      y: 'browser_active_sessions',
      curve: 'monotone',
      symbols: 'none',
      slot: 2,
    },
  ]
})

/** 多运行域健康分布环形图统计 */
const coverageSummary = computed(() => {
  let healthy = 0
  let degraded = 0
  let unreachable = 0
  let disabled = 0
  for (const item of coverageItems.value) {
    if (!item.isEnabled) {
      disabled += 1
    }
    else if (item.coverage === 'complete') {
      healthy += 1
    }
    else if (item.coverage === 'partial') {
      degraded += 1
    }
    else {
      unreachable += 1
    }
  }
  const total = coverageItems.value.length
  const enabledTotal = healthy + degraded + unreachable
  const rate = enabledTotal > 0
    ? (healthy / enabledTotal) * 100
    : 0
  const slices = [
    {
      name: t('maguire.overview.status_healthy'),
      value: healthy,
    },
    {
      name: t('maguire.overview.status_degraded'),
      value: degraded,
    },
    {
      name: t('maguire.overview.status_unreachable'),
      value: unreachable,
    },
    {
      name: t('maguire.overview.status_disabled'),
      value: disabled,
    },
  ].filter(slice => slice.value > 0)
  return {
    total,
    healthy,
    degraded,
    unreachable,
    disabled,
    rate,
    slices,
    coverageMode: coverage.value?.coverageMode || 'runtime-health',
  }
})

/** 资源池快照解析与九维配额阻塞结论 */
const resourceMeters = computed(() => {
  const snap = normalizeResourceScopes(blocking.value?.rawSnapshot)
  const rawSnap = isRecord(blocking.value?.rawSnapshot)
    ? blocking.value!.rawSnapshot
    : null
  const totalHttpCapacity = pickNumber(rawSnap, ['maxHttpInUse', 'totalHttpCapacity', 'httpCapacity'], null)
    ?? workerRows.value.reduce((acc, w) => acc + (w.workerConcurrency ?? 0), 0)
    ?? null
  const browserSessions = blocking.value?.browserActiveSessions
    ?? snap.activeBrowserSessionCount
    ?? overview.value?.browserActiveSessions
    ?? 0
  const downloadsInUse = snap.totalDownloadsInUse ?? 0
  const bufferedBytes = snap.currentWorkerBufferedBytes ?? 0
  const maxBufferedBytes = snap.maxBufferedBytesPerWorker ?? null
  const blockingEntries = normalizeBlockingEntries(blocking.value?.entries, blocking.value?.rawSnapshot)
  const topBlocker = blockingEntries.find(item => item.currentWaiting > 0) ?? null

  return {
    httpInUse: snap.totalHttpInUse ?? 0,
    httpCap: totalHttpCapacity && totalHttpCapacity > 0
      ? totalHttpCapacity
      : null,
    browserSessions,
    browserProcs: snap.totalBrowserProcessCount ?? 0,
    downloadsInUse,
    bufferedBytes,
    maxBufferedBytes,
    waiterCount: blocking.value?.waiterCount ?? snap.totalHttpWaiters ?? 0,
    topBlocker,
    sourceRuntimeCode: blocking.value?.runtimeCode || topology.value?.runtimeCode || null,
  }
})

/** 物理数据集矩形树数据结构（按 spiderId 分组 -> 物理表叶子） */
const datasetTreemapData = computed<ChartRow>(() => {
  const groups = new Map<string, ChartRow[]>()
  for (const ds of datasetItems.value) {
    const groupName = spiderNames.displayNameOf(ds.spiderId) || ds.spiderId || t('maguire.overview.ds_all_label')
    const weight = (ds.totalSizeBytes ?? 0) > 0
      ? (ds.totalSizeBytes ?? 0)
      : Math.max(1, ds.rowCount)
    const leaf: ChartRow = {
      name: ds.displayName || ds.tableName,
      value: weight,
      schemaId: ds.schemaId,
      spiderId: ds.spiderId ?? '',
      rowCount: ds.rowCount,
    }
    const list = groups.get(groupName) ?? []
    list.push(leaf)
    groups.set(groupName, list)
  }

  const children: ChartRow[] = [
    ...groups.entries(),
  ].map(([name, groupChildren]) => ({
    name,
    children: groupChildren,
  }))
  return {
    name: t('maguire.overview.ds_all_label'),
    children,
  }
})

/** 矩形树点击下钻到物理数据集浏览页 */
function onDatasetTreemapPress(details: ChartDatumDetails): void {
  const schemaId = pickString(details.datum, ['schemaId'], '')
  const spiderId = pickString(details.datum, ['spiderId'], '')
  if (!schemaId && !spiderId)
    return
  const query: Record<string, string> = {}
  if (schemaId)
    query.schemaId = schemaId
  if (spiderId)
    query.spiderId = spiderId
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  drillTo('/maguire/results', query)
}

/** 开放服务调用量与平均耗时双图数据 */
const callTrendRows = computed<Array<ChartRow>>(() => {
  const includeDate = ctx.hoursNumber > 72
  return effectiveCalls.value.buckets.map(b => ({
    bucket: formatShortTime(b.bucketUtc, includeDate),
    succeededCalls: b.succeededCalls,
    failedCalls: b.failedCalls,
    rejectedCalls: b.rejectedCalls,
    avgDurationMs: Math.round(b.avgDurationMs),
  }))
})

const callVolumeSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'succeededCalls',
    name: t('maguire.overview.del_succeeded'),
    mark: 'bar',
    x: 'bucket',
    y: 'succeededCalls',
    stack: 'calls',
    tone: 'success',
  },
  {
    id: 'failedCalls',
    name: t('maguire.overview.del_failed'),
    mark: 'bar',
    x: 'bucket',
    y: 'failedCalls',
    stack: 'calls',
    tone: 'danger',
  },
  {
    id: 'rejectedCalls',
    name: t('maguire.overview.del_rejected'),
    mark: 'bar',
    x: 'bucket',
    y: 'rejectedCalls',
    stack: 'calls',
    tone: 'warning',
  },
])

const callLatencySeries = computed<CartesianSeries[]>(() => [
  {
    id: 'avgDurationMs',
    name: t('maguire.overview.del_avg_latency'),
    mark: 'line',
    x: 'bucket',
    y: 'avgDurationMs',
    area: true,
    curve: 'monotone',
    symbols: 'none',
    slot: 1,
  },
])

/** 二级单行摘要指标条（6 项高频实体计数） */
const secondaryStripItems = computed(() => {
  const enabledPlans = planRows.value.filter(p => p.enabled).length
  const loadedPkgs = packageRows.value.filter(p =>
    ACTIVE_PLUGIN_STATES.has((p.lifecycleState ?? '').trim().toLowerCase()),
  ).length
  const enabledServices = serviceRows.value.filter(s => s.isEnabled).length
  const topRunId = recentRuns.value[0]?.runId ?? null
  return [
    {
      key: 'spiders',
      label: t('maguire.overview.strip_spiders'),
      value: canReadSpiders.value
        ? formatCount(spiderRows.value.length)
        : '-',
      onClick: () => drillTo('/maguire/spiders'),
    },
    {
      key: 'packages',
      label: t('maguire.overview.strip_packages'),
      value: canReadPackages.value
        ? formatCount(loadedPkgs || packageRows.value.length)
        : '-',
      onClick: () => drillTo('/maguire/spiders', { tab: 'packages' }),
    },
    {
      key: 'plans',
      label: t('maguire.overview.strip_plans'),
      value: canReadPlans.value
        ? `${enabledPlans} / ${planRows.value.length}`
        : '-',
      onClick: () => drillTo('/maguire/plans'),
    },
    {
      key: 'services',
      label: t('maguire.overview.strip_services'),
      value: canReadServices.value
        ? `${enabledServices} / ${serviceRows.value.length}`
        : '-',
      onClick: () => drillTo('/maguire/services'),
    },
    {
      key: 'queueWait',
      label: t('maguire.overview.strip_queue_wait'),
      value: blocking.value?.queueWaitMs !== null && blocking.value?.queueWaitMs !== undefined
        ? formatDurationMs(blocking.value.queueWaitMs)
        : '-',
      onClick: () => drillTo('/maguire/resources'),
    },
    {
      key: 'traces',
      label: t('maguire.overview.strip_latest_traces'),
      value: latestRunTraceCount.value !== null
        ? formatCount(latestRunTraceCount.value)
        : '-',
      onClick: () => {
        if (topRunId)
          jumpToRun(topRunId, 'traces')
        else
          drillTo('/maguire/runs')
      },
    },
  ]
})

/** 数据集明细排行表（全宽展示避免左右不对称） */
const topDatasets = computed(() => datasetItems.value.slice(0, 8))

const datasetColumns = computed<XDataTableColumn<DatasetItem>[]>(() => [
  {
    key: 'tableName',
    title: t('maguire.overview.ds_table_size'),
    render: (row) => {
      const shortTable = row.tableName.replace(/^datasets\./i, '')
      return h('div', { class: 'mg-cell-stack', title: `${row.displayName || shortTable} (${row.tableName})` }, [
        h('span', { class: 'mg-cell-primary mg-cell-ellipsis-wide' }, row.displayName || shortTable),
        h('span', { class: 'mg-cell-sub mg-mono mg-cell-ellipsis-wide' }, shortTable),
      ])
    },
  },
  {
    key: 'spiderId',
    title: t('maguire.overview.col_spider'),
    render: row => spiderNames.renderSpiderCell(row.spiderId),
  },
  {
    key: 'rowCount',
    title: t('maguire.overview.ds_rows'),
    width: '5.5rem',
    align: 'right',
    render: row => h('span', { class: 'mg-mono' }, formatCount(row.rowCount)),
  },
  {
    key: 'totalSizeBytes',
    title: t('maguire.overview.sub_size'),
    width: '6rem',
    align: 'right',
    render: row => h('span', { class: 'mg-mono' }, formatFileSize(row.totalSizeBytes ?? 0)),
  },
  {
    key: 'latestRunId',
    title: t('maguire.overview.col_run_id'),
    width: '5.25rem',
    render: row => row.latestRunId && isActionableId(row.latestRunId)
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn mg-mono',
          onClick: () => jumpToRun(row.latestRunId!),
        }, `#${row.latestRunId}`)
      : '-',
  },
  {
    key: 'latestCollectedAtUtc',
    title: t('maguire.overview.col_time'),
    width: '7rem',
    render: row => formatShortTime(row.latestCollectedAtUtc, true),
  },
  {
    key: 'actions',
    title: t('maguire.overview.col_actions'),
    width: '4.5rem',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'ghost',
      class: 'mg-nowrap',
      onClick: () => drillTo('/maguire/results', {
        schemaId: row.schemaId,
        ...(ctx.runtimeCode
          ? { runtimeCode: ctx.runtimeCode }
          : {}),
      }),
    }, {
      default: () => h(XhButtonLabel, null, () => t('maguire.overview.action_view_data')),
    }),
  },
])

/** 最近采集运行表格列定义 */
const recentRunColumns = computed<XDataTableColumn<NormalizedRunItem>[]>(() => [
  {
    key: 'runId',
    title: t('maguire.overview.col_run_id'),
    width: '4.25rem',
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn mg-mono',
      onClick: () => jumpToRun(row.runId),
    }, `#${row.runId}`),
  },
  {
    key: 'spiderId',
    title: t('maguire.overview.col_spider'),
    minWidth: 120,
    ellipsis: true,
    render: row => spiderNames.renderSpiderCell(row.spiderId, () => jumpToRun(row.runId)),
  },
  {
    key: 'state',
    title: t('maguire.overview.col_state'),
    width: '4.5rem',
    render: row => renderRunStateTag(row.state),
  },
  {
    key: 'progress',
    title: t('maguire.overview.col_progress'),
    width: '7rem',
    render: (row) => {
      const denom = Math.max(row.discoveredCount, row.totalMaterializedTaskCount, 0)
      const pct = denom > 0
        ? clampPercent((row.succeededCount / denom) * 100)
        : 0
      const tone: Tone = row.deadCount > 0
        ? 'warning'
        : 'success'
      return h('div', { class: 'mg-run-progress' }, [
        h(XhProgress, {
          value: pct,
          max: 100,
          variant: 'line',
          semantics: 'meter',
          size: 'sm',
          tone,
        }),
        h('span', { class: 'mg-cell-sub mg-mono' }, `${formatCount(row.succeededCount)} / ${formatCount(denom)}`),
      ])
    },
  },
  {
    key: 'startedAtUtc',
    title: t('maguire.overview.col_started'),
    width: '5.5rem',
    render: row => formatShortTime(row.startedAtUtc || row.createdAtUtc, true),
  },
  {
    key: 'actions',
    title: t('maguire.overview.col_actions'),
    width: '4.75rem',
    render: row => h('div', { class: 'mg-inline-links' }, [
      h('button', {
        type: 'button',
        class: 'mg-link-btn mg-nowrap',
        onClick: () => drillTo('/maguire/results', {
          runId: row.runId,
          ...(ctx.runtimeCode
            ? { runtimeCode: ctx.runtimeCode }
            : {}),
        }),
      }, t('maguire.overview.action_view_data')),
      h('button', {
        type: 'button',
        class: 'mg-link-btn mg-nowrap',
        onClick: () => jumpToRun(row.runId, 'traces'),
      }, t('maguire.overview.action_view_traces')),
    ]),
  },
])

/** 待处置告警表格列定义 */
const incidentColumns = computed<XDataTableColumn<AlertIncidentRow>[]>(() => [
  {
    key: 'severity',
    title: t('maguire.overview.col_severity'),
    width: '4rem',
    render: row => renderTag(severityLabel(row.severity), severityTone(row.severity)),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.overview.col_runtime'),
    width: '7rem',
    ellipsis: true,
    render: row => h('span', { class: 'mg-cell-ellipsis', title: row.runtimeCode }, row.runtimeCode),
  },
  {
    key: 'targetKey',
    title: t('maguire.overview.col_target'),
    minWidth: 110,
    ellipsis: true,
    render: row => h('span', { class: 'mg-cell-ellipsis', title: row.targetKey }, row.targetKey),
  },
  {
    key: 'occurrenceCount',
    title: t('maguire.overview.col_count'),
    width: '3.25rem',
    align: 'right',
    render: row => h('span', { class: 'mg-mono' }, formatCount(row.occurrenceCount)),
  },
  {
    key: 'lastOccurredAtUtc',
    title: t('maguire.overview.col_time'),
    width: '5.75rem',
    render: row => formatShortTime(row.lastOccurredAtUtc, true),
  },
])

/** 集群 Worker 遥测紧凑表列定义 */
const workerColumns = computed<XDataTableColumn<OverviewWorkerRow>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.overview.col_node'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('div', { class: 'mg-cell-stack', title: row.workerId }, [
      h('span', { class: 'mg-cell-primary mg-mono mg-cell-ellipsis-node' }, row.workerId),
      h('span', { class: 'mg-cell-sub' }, hostRoleLabel(row.hostRole)),
    ]),
  },
  {
    key: 'zone',
    title: t('maguire.overview.col_zone'),
    width: '4.25rem',
    render: row => row.zone || '-',
  },
  {
    key: 'cpuPercent',
    title: t('maguire.overview.col_cpu'),
    width: '4.5rem',
    render: (row) => {
      if (row.cpuPercent === null)
        return h('span', { class: 'mg-cell-sub' }, '-')
      const cpuTone: Tone = row.cpuPercent >= 85
        ? 'danger'
        : (row.cpuPercent >= 65
            ? 'warning'
            : 'info')
      return h('div', { class: 'mg-run-progress' }, [
        h(XhProgress, {
          value: clampPercent(row.cpuPercent),
          max: 100,
          variant: 'line',
          semantics: 'meter',
          size: 'sm',
          tone: cpuTone,
        }),
        h('span', { class: 'mg-cell-sub mg-mono' }, `${row.cpuPercent.toFixed(1)}%`),
      ])
    },
  },
  {
    key: 'rssMb',
    title: t('maguire.overview.col_rss'),
    width: '4.25rem',
    render: (row) => {
      if (row.rssMb === null)
        return '-'
      const extra = row.childRssMb && row.childRssMb > 0
        ? ` (+${row.childRssMb.toFixed(0)})`
        : ''
      return h('span', { class: 'mg-mono mg-cell-sub' }, `${row.rssMb.toFixed(0)} MB${extra}`)
    },
  },
  {
    key: 'shardCount',
    title: t('maguire.overview.col_shards'),
    width: '2.75rem',
    align: 'right',
    render: row => h('span', { class: 'mg-mono' }, formatCount(row.shardCount)),
  },
  {
    key: 'state',
    title: t('maguire.overview.col_heartbeat'),
    width: '5rem',
    render: (row) => {
      if (row.isStale || row.isTelemetryStale)
        return renderTag(t('maguire.overview.state_stale'), 'warning')
      if (row.executing > 0)
        return renderTag(t('maguire.overview.state_running_busy'), 'success')
      return renderTag(t('maguire.overview.state_idle'), healthTone(row.state))
    },
  },
])

/** 右下角爬虫 / 计划切换器 */
const catalogModeOptions = computed<Array<{ label: string, value: CatalogTabMode }>>(() => [
  {
    label: t('maguire.overview.tab_catalog_spiders'),
    value: 'spiders',
  },
  {
    label: t('maguire.overview.tab_catalog_plans'),
    value: 'plans',
  },
])

const spiderColumns = computed<XDataTableColumn<OverviewSpiderRow>[]>(() => [
  {
    key: 'spiderId',
    title: t('maguire.overview.col_spider'),
    render: row => spiderNames.renderSpiderCell(row.spiderId),
  },
  {
    key: 'defaultVersion',
    title: t('maguire.overview.col_version'),
    width: '5rem',
    render: row => h('span', { class: 'mg-mono' }, row.defaultVersion),
  },
  {
    key: 'operationCount',
    title: t('maguire.overview.col_ops'),
    width: '4.5rem',
    render: row => formatCount(row.operationCount),
  },
  {
    key: 'actions',
    title: t('maguire.overview.col_actions'),
    width: '4.5rem',
    render: row => canManageRuns.value
      ? h(XhButton, {
          size: 'sm',
          variant: 'ghost',
          class: 'mg-nowrap',
          onClick: () => drillTo('/maguire/runs', {
            action: 'launch',
            spiderId: row.spiderId,
            ...(ctx.runtimeCode
              ? { runtimeCode: ctx.runtimeCode }
              : {}),
          }),
        }, {
          default: () => h(XhButtonLabel, null, () => t('maguire.overview.action_launch_short')),
        })
      : '-',
  },
])

const planColumns = computed<XDataTableColumn<OverviewPlanRow>[]>(() => [
  {
    key: 'planId',
    title: t('maguire.overview.col_plan'),
    render: row => h('span', { class: 'mg-mono mg-cell-ellipsis', title: row.planId }, row.planId),
  },
  {
    key: 'spiderId',
    title: t('maguire.overview.col_spider'),
    render: row => spiderNames.renderSpiderCell(row.spiderId),
  },
  {
    key: 'cronExpression',
    title: t('maguire.overview.col_schedule'),
    width: '6.5rem',
    render: row => h('span', { class: 'mg-mono mg-cell-sub' }, row.cronExpression),
  },
  {
    key: 'enabled',
    title: t('maguire.overview.col_enabled'),
    width: '5rem',
    render: row => renderTag(
      row.enabled
        ? t('maguire.overview.enabled_on')
        : t('maguire.overview.enabled_off'),
      row.enabled
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'nextFireAtUtc',
    title: t('maguire.overview.col_next_fire'),
    width: '6.5rem',
    render: row => formatShortTime(row.nextFireAtUtc, true),
  },
])

/** 卡片 3 主数值：优先采用产出统计 validRecordCount，缺失时回退物理表总行数 */
const assetHeroValue = computed<number | null>(() =>
  outputSummary.value.validRecordCount
  ?? datasets.value?.database?.totalRowCount
  ?? null,
)

/** 卡片 3 表空间占库空间比例（仅在两者皆有效时计算） */
const dbSizeRatioPct = computed<number | null>(() => {
  const db = datasets.value?.database
  if (!db || db.databaseSizeBytes <= 0 || db.datasetsTotalSizeBytes < 0)
    return null
  return clampPercent((db.datasetsTotalSizeBytes / db.databaseSizeBytes) * 100)
})

/** 监听上下文变化并统一触发一次加载波次 */
watch(
  [
    () => ctx.runtimeCode,
    () => ctx.normalizedTenantId,
    () => ctx.rangeHours,
    () => ctx.refreshTick,
  ],
  () => {
    void fetchAll()
  },
)

onMounted(() => {
  void fetchAll()
})
</script>

<template>
  <XPageShell>
    <MaguireContextBar
      :title="t('maguire.overview.title')"
      :coverage="overview?.coverage ?? null"
      :loading="loading"
    >
      <template #actions>
        <XhButton
          v-if="canManageRuns"
          size="sm"
          tone="brand"
          class="mg-nowrap"
          @click="drillTo('/maguire/runs', { action: 'launch' })"
        >
          <XhButtonPrefix>
            <Icon icon="lucide:play" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ t('maguire.overview.action_launch_run') }}</XhButtonLabel>
        </XhButton>
      </template>
    </MaguireContextBar>

    <div class="mg-overview">
      <!-- 顶部条件诊断横幅：无运行域 / 全部不可达 / 部分异常 / 严重未解决告警 -->
      <div
        v-if="(overview && overview.configuredRuntimes === 0)
          || (overview && overview.configuredRuntimes > 0 && overview.reachableRuntimes === 0)
          || unhealthyCoverageItems.length > 0
          || criticalIncidentsCount > 0"
        class="mg-banner-stack"
      >
        <XhAlertRoot v-if="overview && overview.configuredRuntimes === 0" tone="warning" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:plug-zap" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertTitle>{{ t('maguire.overview.banner_no_runtime_title') }}</XhAlertTitle>
            <XhAlertDescription>
              {{ t('maguire.overview.banner_no_runtime_desc') }}
              <XhButton size="sm" variant="link" class="mg-banner-link" @click="drillTo('/maguire/cluster', { tab: 'runtimes' })">
                <XhButtonLabel>{{ t('maguire.overview.action_check_runtimes') }}</XhButtonLabel>
              </XhButton>
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhAlertRoot
          v-else-if="overview && overview.configuredRuntimes > 0 && overview.reachableRuntimes === 0"
          tone="danger"
          variant="subtle"
        >
          <XhAlertIndicator>
            <Icon icon="lucide:server-off" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertTitle>{{ t('maguire.overview.banner_unreachable_title') }}</XhAlertTitle>
            <XhAlertDescription>
              {{ t('maguire.overview.banner_unreachable_desc') }}
              <span class="mg-inline-actions">
                <XhButton size="sm" variant="link" class="mg-banner-link" @click="drillTo('/maguire/cluster', { tab: 'runtimes' })">
                  <XhButtonLabel>{{ t('maguire.overview.action_check_runtimes') }}</XhButtonLabel>
                </XhButton>
                <XhButton size="sm" variant="link" class="mg-banner-link" @click="retryProbe">
                  <XhButtonLabel>{{ t('maguire.overview.action_retry') }}</XhButtonLabel>
                </XhButton>
              </span>
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhAlertRoot v-else-if="unhealthyCoverageItems.length > 0" tone="warning" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:triangle-alert" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertTitle>{{ t('maguire.overview.banner_partial_title') }}</XhAlertTitle>
            <XhAlertDescription>
              {{ t('maguire.overview.banner_partial_desc', {
                names: unhealthyCoverageItems.map(i => `${i.runtimeCode}${i.errorMessage ? ` (${i.errorMessage})` : ''}`).join(' · '),
              }) }}
              <XhButton size="sm" variant="link" class="mg-banner-link" @click="drillTo('/maguire/cluster', { tab: 'runtimes' })">
                <XhButtonLabel>{{ t('maguire.overview.action_check_runtimes') }}</XhButtonLabel>
              </XhButton>
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhAlertRoot v-if="criticalIncidentsCount > 0" tone="danger" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:siren" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>
              {{ t('maguire.overview.banner_critical_alert', { count: criticalIncidentsCount }) }}
              <XhButton size="sm" variant="link" class="mg-banner-link" @click="drillTo('/maguire/alerts')">
                <XhButtonLabel>{{ t('maguire.overview.action_view_all') }}</XhButtonLabel>
              </XhButton>
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>
      </div>

      <!-- 双平面快捷导航条 -->
      <nav class="mg-quick-bar" :aria-label="t('maguire.overview.title')">
        <div v-if="controlQuickJumps.length > 0" class="mg-quick-group">
          <span class="mg-quick-group__label">{{ t('maguire.overview.quick_plane_control') }}</span>
          <div class="mg-quick-group__pills">
            <button
              v-for="item in controlQuickJumps"
              :key="item.key"
              type="button"
              class="mg-quick-pill"
              @click="drillTo(item.path, item.query)"
            >
              <Icon :icon="item.icon" width="13" height="13" />
              <span>{{ item.label }}</span>
            </button>
          </div>
        </div>
        <div v-if="deliveryQuickJumps.length > 0" class="mg-quick-group">
          <span class="mg-quick-group__label">{{ t('maguire.overview.quick_plane_delivery') }}</span>
          <div class="mg-quick-group__pills">
            <button
              v-for="item in deliveryQuickJumps"
              :key="item.key"
              type="button"
              class="mg-quick-pill"
              @click="drillTo(item.path, item.query)"
            >
              <Icon :icon="item.icon" width="13" height="13" />
              <span>{{ item.label }}</span>
            </button>
          </div>
        </div>
        <span v-if="lastRefreshedAtUtc" class="mg-quick-updated">
          {{ t('maguire.overview.updated_at', { time: formatShortTime(lastRefreshedAtUtc) }) }}
        </span>
      </nav>

      <!-- Row 1：4 张等宽核心 SLI Hero 卡 -->
      <section class="mg-hero-grid" :aria-label="t('maguire.overview.kpi_section')">
        <!-- #1 运行域与节点 -->
        <button type="button" class="mg-hero-card" @click="drillTo('/maguire/cluster')">
          <div class="mg-hero-card__head">
            <span class="mg-hero-card__title">{{ t('maguire.overview.card_runtimes_title') }}</span>
            <Icon icon="lucide:server" width="16" height="16" class="mg-hero-card__icon" />
          </div>
          <div class="mg-hero-card__body">
            <XhStatisticRoot size="lg">
              <XhStatisticValue class="mg-mono">
                {{ overview ? `${overview.reachableRuntimes} / ${overview.configuredRuntimes}` : '-' }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <div class="mg-hero-card__meter">
              <XhProgress
                :value="overview?.reachableRuntimes ?? 0"
                :max="Math.max(1, overview?.configuredRuntimes ?? 1)"
                variant="line"
                semantics="meter"
                size="sm"
                :tone="overview && overview.configuredRuntimes > 0 && overview.reachableRuntimes === overview.configuredRuntimes ? 'success' : 'warning'"
              />
            </div>
          </div>
          <div class="mg-hero-card__meta">
            <span>{{ t('maguire.overview.sub_workers') }} {{ formatCount(overview?.onlineWorkers) }}</span>
            <span>·</span>
            <span>{{ t('maguire.overview.sub_partitions') }} {{ formatCount(topology?.partitionCount) }}</span>
            <span>·</span>
            <span>{{ t('maguire.overview.sub_latency') }} {{ primaryProbeLatencyMs !== null ? `${primaryProbeLatencyMs} ms` : '-' }}</span>
          </div>
        </button>

        <!-- #2 采集执行态势 -->
        <button type="button" class="mg-hero-card" @click="drillTo('/maguire/runs')">
          <div class="mg-hero-card__head">
            <span class="mg-hero-card__title">{{ t('maguire.overview.card_execution_title') }}</span>
            <Icon icon="lucide:play-circle" width="16" height="16" class="mg-hero-card__icon" />
          </div>
          <div class="mg-hero-card__body">
            <XhStatisticRoot size="lg">
              <XhStatisticValue class="mg-mono">
                {{ formatCount(overview?.activeRuns) }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <div class="mg-hero-card__spark">
              <XhSparkline
                v-if="activeRunsSparkData.length >= 2"
                :data="activeRunsSparkData"
                x="x"
                y="y"
                variant="area"
                markers="last"
                tone="brand"
                :locale="locale"
                :aria-label="t('maguire.overview.series_active_runs')"
              />
              <span v-else class="mg-cell-sub">{{ t('maguire.overview.sub_idle') }}</span>
            </div>
          </div>
          <div class="mg-hero-card__meta">
            <span>{{ t('maguire.overview.sub_failures') }} {{ formatCount(overview?.recentFailures) }}</span>
            <span>·</span>
            <span>{{ t('maguire.overview.sub_browser') }} {{ formatCount(overview?.browserActiveSessions) }}</span>
          </div>
        </button>

        <!-- #3 数据资产产出 -->
        <button type="button" class="mg-hero-card" @click="drillTo('/maguire/results')">
          <div class="mg-hero-card__head">
            <span class="mg-hero-card__title">{{ t('maguire.overview.card_datasets_title') }}</span>
            <Icon icon="lucide:database" width="16" height="16" class="mg-hero-card__icon" />
          </div>
          <div class="mg-hero-card__body">
            <XhStatisticRoot size="lg">
              <XhStatisticValue class="mg-mono">
                {{ formatCount(assetHeroValue) }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <div class="mg-hero-card__meter">
              <XhProgress
                v-if="dbSizeRatioPct !== null"
                :value="dbSizeRatioPct"
                :max="100"
                variant="line"
                semantics="meter"
                size="sm"
                tone="info"
              />
              <span v-else class="mg-cell-sub">
                {{ outputSummary.totalJsonBytes !== null ? formatFileSize(outputSummary.totalJsonBytes) : '-' }}
              </span>
            </div>
          </div>
          <div class="mg-hero-card__meta">
            <span>{{ t('maguire.overview.sub_tables') }} {{ formatCount(datasets?.database?.tableCount ?? datasetItems.length) }} {{ t('maguire.overview.unit_tables') }}</span>
            <span>·</span>
            <span>{{ t('maguire.overview.sub_size') }} {{ datasets?.database ? formatFileSize(datasets.database.datasetsTotalSizeBytes) : '-' }}</span>
            <span>·</span>
            <span>
              {{ (outputSummary.fileReferenceCount ?? 0) > 0
                ? `${t('maguire.overview.sub_assets')} ${formatCount(outputSummary.fileReferenceCount)}`
                : t('maguire.overview.sub_no_assets') }}
            </span>
          </div>
        </button>

        <!-- #4 开放服务与告警 -->
        <button type="button" class="mg-hero-card" @click="drillTo(unresolvedIncidents.length > 0 ? '/maguire/alerts' : '/maguire/calls')">
          <div class="mg-hero-card__head">
            <span class="mg-hero-card__title">{{ t('maguire.overview.card_delivery_title') }}</span>
            <Icon icon="lucide:activity" width="16" height="16" class="mg-hero-card__icon" />
          </div>
          <div class="mg-hero-card__body">
            <XhStatisticRoot size="lg">
              <XhStatisticValue class="mg-mono">
                {{ formatCount(effectiveCalls.total) }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <div class="mg-hero-card__spark">
              <XhSparkline
                v-if="apiCallsSparkData.length >= 2"
                :data="apiCallsSparkData"
                x="x"
                y="y"
                variant="bar"
                tone="info"
                :locale="locale"
                :aria-label="t('maguire.overview.del_total_calls')"
              />
              <XhTagRoot
                v-else
                variant="subtle"
                size="sm"
                :tone="unresolvedIncidents.length > 0 ? 'danger' : 'success'"
              >
                <XhTagLabel>{{ honestSuccessRateText }}</XhTagLabel>
              </XhTagRoot>
            </div>
          </div>
          <div class="mg-hero-card__meta">
            <span>{{ t('maguire.overview.sub_success_rate') }} {{ honestSuccessRateText }}</span>
            <span>·</span>
            <span>{{ t('maguire.overview.sub_p95') }} {{ effectiveCalls.total > 0 ? formatDurationMs(effectiveCalls.p95DurationMs) : '-' }}</span>
            <span>·</span>
            <span>{{ t('maguire.overview.sub_incidents') }} {{ formatCount(overview?.openIncidents ?? unresolvedIncidents.length) }}</span>
          </div>
        </button>
      </section>

      <!-- 二级单行 hairline 摘要带（6 格） -->
      <section class="mg-secondary-strip">
        <button
          v-for="item in secondaryStripItems"
          :key="item.key"
          type="button"
          class="mg-strip-cell"
          @click="item.onClick()"
        >
          <span class="mg-strip-cell__label">{{ item.label }}</span>
          <strong class="mg-strip-cell__value mg-mono">{{ item.value }}</strong>
        </button>
      </section>

      <!-- Row 2 (7:5)：运行时指标趋势 + 集群容量与配额水位（等高拉伸对齐） -->
      <div class="mg-grid-7-5">
        <MaguirePageCard
          v-if="canReadDashboard"
          icon="lucide:trending-up"
          :title="t('maguire.overview.viz_runtime_trend')"
          :subtitle="t('maguire.overview.viz_runtime_trend_desc')"
          :loading="loading"
        >
          <template #extra>
            <XSegmented v-model:value="trendMode" :options="trendModeOptions" />
          </template>

          <div v-if="trendRows.length > 0" class="mg-chart-meta-bar">
            <span class="mg-cell-sub">
              {{ t('maguire.overview.trend_bucket_status', { count: trendRows.length, time: latestTrendBucketLabel }) }}
            </span>
          </div>

          <div v-if="trendRows.length > 0" class="mg-chart-stage">
            <XChartInView placeholder-size="17rem">
              <XhCartesianChartRoot
                :data="trendRows"
                :series="activeTrendSeries"
                :y-axis="COMPACT_CHART_Y_AXIS"
                zoom="x"
                :locale="locale"
                :aria-label="t('maguire.overview.viz_runtime_trend')"
              >
                <XhCartesianChartLegend />
                <XhCartesianChartViewport>
                  <XhCartesianChartPlot />
                  <XhCartesianChartEmpty />
                </XhCartesianChartViewport>
                <XhCartesianChartZoomSlider v-if="trendRows.length > 24" />
                <XhCartesianChartTooltip />
              </XhCartesianChartRoot>
            </XChartInView>
          </div>

          <div v-else class="mg-empty-box">
            <XhEmptyStateRoot size="sm">
              <XhEmptyStateIndicator>
                <Icon icon="lucide:chart-line" width="22" height="22" />
              </XhEmptyStateIndicator>
              <XhEmptyStateTitle>{{ t('common.no_data') }}</XhEmptyStateTitle>
              <XhEmptyStateDescription>{{ t('maguire.overview.trend_empty_desc') }}</XhEmptyStateDescription>
            </XhEmptyStateRoot>
            <XhButton
              v-if="ctx.rangeHours !== '168'"
              size="sm"
              variant="outline"
              class="mg-nowrap"
              @click="ctx.setRangeHours('168')"
            >
              <XhButtonLabel>{{ t('maguire.overview.action_switch_7d') }}</XhButtonLabel>
            </XhButton>
          </div>
        </MaguirePageCard>

        <MaguirePageCard
          icon="lucide:gauge"
          :title="t('maguire.overview.viz_capacity_title')"
          :subtitle="t('maguire.overview.viz_capacity_desc')"
          :loading="loading"
        >
          <template #extra>
            <XhButton
              v-if="canReadResources"
              size="sm"
              variant="ghost"
              class="mg-nowrap"
              @click="drillTo('/maguire/resources')"
            >
              <XhButtonLabel>{{ t('maguire.overview.action_adjust_quota') }}</XhButtonLabel>
            </XhButton>
          </template>

          <div class="mg-capacity-panel">
            <!-- 多运行域：环形健康覆盖率图；单运行域：紧凑元数据摘要卡 -->
            <div v-if="coverageSummary.total > 1" class="mg-donut-wrap">
              <XhPieChartRoot
                class="mg-coverage-pie"
                :data="coverageSummary.slices"
                name-field="name"
                value-field="value"
                variant="donut"
                labels="outside"
                label-content="share"
                :locale="locale"
                :aria-label="t('maguire.overview.viz_coverage')"
              >
                <template #center>
                  <span class="mg-donut-value">{{ formatPercent(coverageSummary.rate) }}</span>
                  <span class="mg-donut-label">{{ t('maguire.overview.coverage_center') }}</span>
                </template>
              </XhPieChartRoot>
              <div class="mg-chip-row">
                <XhTagRoot variant="outline" size="sm" tone="neutral">
                  <XhTagLabel>{{ coverageSummary.coverageMode }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="success">
                  <XhTagLabel>{{ t('maguire.overview.status_healthy') }} {{ coverageSummary.healthy }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot v-if="coverageSummary.degraded > 0" variant="subtle" size="sm" tone="warning">
                  <XhTagLabel>{{ t('maguire.overview.status_degraded') }} {{ coverageSummary.degraded }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot v-if="coverageSummary.unreachable > 0" variant="subtle" size="sm" tone="danger">
                  <XhTagLabel>{{ t('maguire.overview.status_unreachable') }} {{ coverageSummary.unreachable }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </div>

            <div v-else-if="coverageItems[0]" class="mg-single-runtime-card">
              <div class="mg-single-runtime-card__head">
                <div class="mg-cell-stack">
                  <strong class="mg-cell-primary">{{ coverageItems[0].name }}</strong>
                  <span class="mg-cell-sub mg-mono">{{ coverageItems[0].runtimeCode }}</span>
                </div>
                <XhTagRoot variant="subtle" size="sm" :tone="healthTone(coverageItems[0].lastHealthState)">
                  <XhTagLabel>{{ runtimeStatusLabel(coverageItems[0].lastHealthState, coverageItems[0].isEnabled) }}</XhTagLabel>
                </XhTagRoot>
              </div>
              <div class="mg-single-runtime-card__grid">
                <span class="mg-cell-sub">{{ coverageItems[0].dbEngine || '-' }}</span>
                <span class="mg-cell-sub mg-mono">Schema v{{ coverageItems[0].schemaVersion || '-' }}</span>
                <span class="mg-cell-sub mg-mono">{{ coverageItems[0].latencyMs }} ms</span>
                <span class="mg-cell-sub">{{ coverageSummary.coverageMode }}</span>
              </div>
            </div>

            <!-- 资源池实时水位条 -->
            <div class="mg-meter-list">
              <div class="mg-meter-row">
                <div class="mg-meter-row__head">
                  <span>{{ t('maguire.overview.cap_http_slots') }}</span>
                  <span class="mg-mono">
                    {{ resourceMeters.httpInUse }} / {{ resourceMeters.httpCap ?? '-' }}
                  </span>
                </div>
                <XhProgress
                  :value="resourceMeters.httpInUse"
                  :max="Math.max(1, resourceMeters.httpCap ?? Math.max(1, resourceMeters.httpInUse))"
                  variant="line"
                  semantics="meter"
                  size="sm"
                  tone="brand"
                />
              </div>

              <div class="mg-meter-row">
                <div class="mg-meter-row__head">
                  <span>{{ t('maguire.overview.cap_browser_pool') }}</span>
                  <span class="mg-mono">
                    {{ resourceMeters.browserSessions }} ({{ resourceMeters.browserProcs }} {{ t('maguire.overview.unit_procs') }})
                  </span>
                </div>
                <XhProgress
                  :value="resourceMeters.browserSessions"
                  :max="Math.max(1, resourceMeters.browserSessions, 4)"
                  variant="line"
                  semantics="meter"
                  size="sm"
                  tone="info"
                />
              </div>

              <div class="mg-meter-row">
                <div class="mg-meter-row__head">
                  <span>{{ t('maguire.overview.cap_downloads') }}</span>
                  <span class="mg-mono">{{ resourceMeters.downloadsInUse }}</span>
                </div>
                <XhProgress
                  :value="resourceMeters.downloadsInUse"
                  :max="Math.max(1, resourceMeters.downloadsInUse, 4)"
                  variant="line"
                  semantics="meter"
                  size="sm"
                  tone="neutral"
                />
              </div>

              <div class="mg-meter-row">
                <div class="mg-meter-row__head">
                  <span>{{ t('maguire.overview.cap_worker_buffer') }}</span>
                  <span class="mg-mono">
                    {{ formatFileSize(resourceMeters.bufferedBytes) }}
                    <template v-if="resourceMeters.maxBufferedBytes">
                      / {{ formatFileSize(resourceMeters.maxBufferedBytes) }}
                    </template>
                  </span>
                </div>
                <XhProgress
                  :value="resourceMeters.bufferedBytes"
                  :max="Math.max(1, resourceMeters.maxBufferedBytes ?? Math.max(1, resourceMeters.bufferedBytes))"
                  variant="line"
                  semantics="meter"
                  size="sm"
                  tone="success"
                />
              </div>
            </div>

            <!-- 九维配额阻塞结论条 -->
            <div class="mg-blocker-note" :class="{ 'is-blocked': resourceMeters.topBlocker !== null }">
              <Icon
                :icon="resourceMeters.topBlocker ? 'lucide:hourglass' : 'lucide:check-circle-2'"
                width="14"
                height="14"
              />
              <span>
                <template v-if="resourceMeters.topBlocker">
                  {{ t('maguire.overview.cap_blocked_prefix') }}:
                  {{ resourceMeters.topBlocker.target }} ({{ resourceMeters.topBlocker.currentWaiting }} {{ t('maguire.overview.unit_waiters') }})
                </template>
                <template v-else>
                  {{ t('maguire.overview.cap_unblocked') }}
                </template>
              </span>
            </div>

            <p v-if="!ctx.runtimeCode && coverageSummary.total > 1 && resourceMeters.sourceRuntimeCode" class="mg-source-note">
              {{ t('maguire.overview.cap_all_runtimes_hint', {
                count: coverageSummary.total,
                code: resourceMeters.sourceRuntimeCode,
              }) }}
            </p>
            <p v-else-if="resourceMeters.sourceRuntimeCode" class="mg-source-note">
              {{ t('maguire.overview.cap_source_runtime', { code: resourceMeters.sourceRuntimeCode }) }}
            </p>
          </div>
        </MaguirePageCard>
      </div>

      <!-- Row 3 (6:6)：物理数据集资产矩形树 + 开放服务交付双图 -->
      <div class="mg-grid-2">
        <MaguirePageCard
          v-if="canReadResults || canReadDashboard"
          icon="lucide:database"
          :title="t('maguire.overview.viz_datasets_title')"
          :subtitle="t('maguire.overview.viz_datasets_desc')"
          :loading="loading"
        >
          <template #extra>
            <XhButton size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/results')">
              <XhButtonLabel>{{ t('maguire.overview.action_export_dict') }}</XhButtonLabel>
            </XhButton>
          </template>

          <div v-if="datasets?.database" class="mg-db-strip">
            <XhTagRoot variant="outline" size="sm" tone="neutral">
              <XhTagLabel>{{ t('maguire.overview.ds_engine') }}: {{ datasets.database.engine }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="outline" size="sm" tone="neutral">
              <XhTagLabel class="mg-mono">
                {{ datasets.database.databaseName }}
              </XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="subtle" size="sm" tone="info">
              <XhTagLabel>{{ t('maguire.overview.ds_db_size') }} {{ formatFileSize(datasets.database.databaseSizeBytes) }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="subtle" size="sm" tone="brand">
              <XhTagLabel>
                {{ t('maguire.overview.ds_table_size') }} {{ datasets.database.tableCount }} {{ t('maguire.overview.unit_tables') }}
                · {{ formatCount(datasets.database.totalRowCount) }}
              </XhTagLabel>
            </XhTagRoot>
          </div>

          <div v-if="datasetItems.length > 0" class="mg-treemap-box">
            <XChartInView placeholder-size="14rem">
              <XhHierarchyChartRoot
                :data="datasetTreemapData"
                children-field="children"
                name-field="name"
                value-field="value"
                layout="treemap"
                color-by="value"
                :format="formatFileSize"
                :locale="locale"
                :aria-label="t('maguire.overview.viz_datasets_title')"
                @datum-press="onDatasetTreemapPress"
              >
                <XhHierarchyChartViewport>
                  <XhHierarchyChartPlot />
                  <XhHierarchyChartEmpty />
                </XhHierarchyChartViewport>
                <XhHierarchyChartTooltip />
              </XhHierarchyChartRoot>
            </XChartInView>
          </div>

          <div v-else class="mg-empty-box">
            <XhEmptyStateRoot size="sm">
              <XhEmptyStateIndicator>
                <Icon icon="lucide:database" width="22" height="22" />
              </XhEmptyStateIndicator>
              <XhEmptyStateTitle>{{ t('maguire.overview.ds_empty_title') }}</XhEmptyStateTitle>
              <XhEmptyStateDescription>{{ t('maguire.overview.ds_empty_desc') }}</XhEmptyStateDescription>
            </XhEmptyStateRoot>
          </div>

          <!-- 统一产出与 CAS 去重摘要胶囊（与右侧调用结果 4 格镜像对齐） -->
          <div class="mg-output-chips">
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.output_json_records') }}</span>
              <strong class="mg-mono">{{ formatCount(outputSummary.validRecordCount) }}</strong>
            </div>
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.output_json_bytes') }}</span>
              <strong class="mg-mono">{{ outputSummary.totalJsonBytes !== null ? formatFileSize(outputSummary.totalJsonBytes) : '-' }}</strong>
            </div>
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.output_asset_files') }}</span>
              <strong class="mg-mono">{{ formatCount(outputSummary.fileReferenceCount) }}</strong>
            </div>
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.output_dedup_saved') }}</span>
              <strong class="mg-mono">{{ outputSummary.dedupSavingsBytes !== null ? formatFileSize(outputSummary.dedupSavingsBytes) : '-' }}</strong>
            </div>
          </div>
        </MaguirePageCard>

        <MaguirePageCard
          v-if="canReadCalls || canReadDashboard"
          icon="lucide:webhook"
          :title="t('maguire.overview.viz_delivery_title')"
          :subtitle="t('maguire.overview.viz_delivery_desc')"
          :loading="loading"
        >
          <template #extra>
            <div class="mg-inline-actions">
              <XhButton v-if="canReadServices" size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/services')">
                <XhButtonLabel>{{ t('maguire.overview.action_open_tryit') }}</XhButtonLabel>
              </XhButton>
              <XhButton v-if="canReadCalls" size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/calls')">
                <XhButtonLabel>{{ t('maguire.overview.action_view_calls') }}</XhButtonLabel>
              </XhButton>
            </div>
          </template>

          <div class="mg-micro-stats">
            <XhStatisticRoot size="sm">
              <XhStatisticLabel>{{ t('maguire.overview.del_total_calls') }}</XhStatisticLabel>
              <XhStatisticValue class="mg-mono">
                {{ formatCount(effectiveCalls.total) }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <XhStatisticRoot size="sm">
              <XhStatisticLabel>{{ t('maguire.overview.del_avg_latency') }}</XhStatisticLabel>
              <XhStatisticValue class="mg-mono">
                {{ effectiveCalls.total > 0 ? formatDurationMs(effectiveCalls.avgDurationMs) : '-' }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <XhStatisticRoot size="sm">
              <XhStatisticLabel>{{ t('maguire.overview.del_p95_latency') }}</XhStatisticLabel>
              <XhStatisticValue class="mg-mono">
                {{ effectiveCalls.total > 0 ? formatDurationMs(effectiveCalls.p95DurationMs) : '-' }}
              </XhStatisticValue>
            </XhStatisticRoot>
            <XhStatisticRoot size="sm">
              <XhStatisticLabel>{{ t('maguire.overview.del_async_jobs') }}</XhStatisticLabel>
              <XhStatisticValue class="mg-mono">
                {{ formatCount(effectiveCalls.asyncJobs) }}
              </XhStatisticValue>
            </XhStatisticRoot>
          </div>

          <!-- 有调用时垂直对齐展示调用分布柱图与平均耗时折线图（禁止双 Y 轴） -->
          <div v-if="callTrendRows.length > 0" class="mg-stacked-charts">
            <div class="mg-stacked-chart-item">
              <span class="mg-chart-caption">{{ t('maguire.overview.del_volume_chart') }}</span>
              <XChartInView placeholder-size="10.5rem">
                <XhCartesianChartRoot
                  :data="callTrendRows"
                  :series="callVolumeSeries"
                  :y-axis="CALL_CHART_Y_AXIS"
                  :locale="locale"
                  :aria-label="t('maguire.overview.del_volume_chart')"
                >
                  <XhCartesianChartLegend />
                  <XhCartesianChartViewport>
                    <XhCartesianChartPlot />
                    <XhCartesianChartEmpty />
                  </XhCartesianChartViewport>
                  <XhCartesianChartTooltip />
                </XhCartesianChartRoot>
              </XChartInView>
            </div>

            <div class="mg-stacked-chart-item">
              <span class="mg-chart-caption">{{ t('maguire.overview.del_latency_chart') }}</span>
              <XChartInView placeholder-size="9.5rem">
                <XhCartesianChartRoot
                  :data="callTrendRows"
                  :series="callLatencySeries"
                  :y-axis="CALL_CHART_Y_AXIS"
                  :locale="locale"
                  :aria-label="t('maguire.overview.del_latency_chart')"
                >
                  <XhCartesianChartViewport>
                    <XhCartesianChartPlot />
                    <XhCartesianChartEmpty />
                  </XhCartesianChartViewport>
                  <XhCartesianChartTooltip />
                </XhCartesianChartRoot>
              </XChartInView>
            </div>
          </div>

          <div v-else class="mg-empty-box mg-delivery-empty">
            <XhEmptyStateRoot size="sm">
              <XhEmptyStateIndicator>
                <Icon icon="lucide:radar" width="22" height="22" />
              </XhEmptyStateIndicator>
              <XhEmptyStateTitle>{{ t('maguire.overview.del_empty_title') }}</XhEmptyStateTitle>
              <XhEmptyStateDescription>
                {{ t('maguire.overview.del_empty_desc', { count: serviceRows.filter(s => s.isEnabled).length }) }}
              </XhEmptyStateDescription>
            </XhEmptyStateRoot>
            <XhButton v-if="canReadServices" size="sm" variant="outline" class="mg-nowrap" @click="drillTo('/maguire/services')">
              <XhButtonLabel>{{ t('maguire.overview.action_open_tryit') }}</XhButtonLabel>
            </XhButton>
          </div>

          <!-- 与左侧数据集产出 4 格芯片镜像对齐的调用结果分布 -->
          <div class="mg-output-chips">
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.del_succeeded') }}</span>
              <strong class="mg-mono">{{ formatCount(effectiveCalls.succeeded) }}</strong>
            </div>
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.del_failed') }}</span>
              <strong class="mg-mono">{{ formatCount(effectiveCalls.failed) }}</strong>
            </div>
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.del_rejected') }}</span>
              <strong class="mg-mono">{{ formatCount(effectiveCalls.rejected) }}</strong>
            </div>
            <div class="mg-output-chip">
              <span class="mg-cell-sub">{{ t('maguire.overview.del_async_jobs') }}</span>
              <strong class="mg-mono">{{ formatCount(effectiveCalls.asyncJobs) }}</strong>
            </div>
          </div>
        </MaguirePageCard>
      </div>

      <!-- Row 4 (6:6)：最近采集运行 + 待处置告警（对称等高） -->
      <div class="mg-grid-2">
        <MaguirePageCard
          v-if="canReadRuns"
          icon="lucide:list-checks"
          :title="t('maguire.overview.recent_runs')"
          :loading="loading"
        >
          <template #extra>
            <XhButton size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/runs')">
              <XhButtonLabel>{{ t('maguire.overview.action_view_all') }}</XhButtonLabel>
            </XhButton>
          </template>
          <XDataTable
            v-if="recentRuns.length > 0"
            :columns="recentRunColumns"
            :data="recentRuns.slice(0, 5)"
            row-key="runId"
            :loading="loading"
          />
          <div v-else class="mg-empty-box">
            <XhEmptyStateRoot size="sm">
              <XhEmptyStateIndicator>
                <Icon icon="lucide:play-circle" width="22" height="22" />
              </XhEmptyStateIndicator>
              <XhEmptyStateTitle>{{ t('maguire.overview.runs_empty_title') }}</XhEmptyStateTitle>
              <XhEmptyStateDescription>{{ t('maguire.overview.runs_empty_desc') }}</XhEmptyStateDescription>
            </XhEmptyStateRoot>
            <XhButton v-if="canManageRuns" size="sm" variant="outline" class="mg-nowrap" @click="drillTo('/maguire/runs', { action: 'launch' })">
              <XhButtonLabel>{{ t('maguire.overview.action_launch_run') }}</XhButtonLabel>
            </XhButton>
          </div>
        </MaguirePageCard>

        <MaguirePageCard
          v-if="canReadAlerts"
          icon="lucide:shield-alert"
          :title="t('maguire.overview.active_alerts')"
          :loading="loading"
        >
          <template #extra>
            <XhButton size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/alerts')">
              <XhButtonLabel>{{ t('maguire.overview.action_view_all') }}</XhButtonLabel>
            </XhButton>
          </template>
          <XDataTable
            v-if="unresolvedIncidents.length > 0"
            :columns="incidentColumns"
            :data="unresolvedIncidents.slice(0, 5)"
            row-key="id"
            :loading="loading"
          />
          <div v-else class="mg-empty-box mg-empty-box--healthy">
            <XhEmptyStateRoot size="sm">
              <XhEmptyStateIndicator>
                <Icon icon="lucide:shield-check" width="24" height="24" class="mg-icon-success" />
              </XhEmptyStateIndicator>
              <XhEmptyStateTitle>{{ t('maguire.overview.alerts_empty_title') }}</XhEmptyStateTitle>
              <XhEmptyStateDescription>
                {{ t('maguire.overview.alerts_empty_desc', { count: enabledRulesCount }) }}
              </XhEmptyStateDescription>
            </XhEmptyStateRoot>
            <div v-if="alertRules.length > 0" class="mg-chip-row">
              <XhTagRoot
                v-for="rule in alertRules.filter(r => r.isEnabled).slice(0, 4)"
                :key="rule.id"
                variant="subtle"
                size="sm"
                :tone="severityTone(rule.severity)"
              >
                <XhTagLabel>{{ rule.name }}</XhTagLabel>
              </XhTagRoot>
            </div>
            <XhButton size="sm" variant="outline" class="mg-nowrap" @click="drillTo('/maguire/alerts', { tab: 'rules' })">
              <XhButtonLabel>{{ t('maguire.overview.action_manage_rules') }}</XhButtonLabel>
            </XhButton>
          </div>
        </MaguirePageCard>
      </div>

      <!-- Row 5 (6:6)：集群节点与运行域 + 活跃爬虫与调度计划 -->
      <div class="mg-grid-2">
        <MaguirePageCard
          v-if="canReadCluster || canReadDashboard"
          icon="lucide:network"
          :title="t('maguire.overview.viz_nodes_title')"
          :subtitle="t('maguire.overview.viz_nodes_desc')"
          :loading="loading"
        >
          <template #extra>
            <div class="mg-inline-actions">
              <XhButton v-if="canReadCluster" size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/cluster')">
                <XhButtonLabel>{{ t('maguire.overview.action_view_cluster') }}</XhButtonLabel>
              </XhButton>
              <XhButton v-if="canReadCluster" size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/cluster', { tab: 'matrix' })">
                <XhButtonLabel>{{ t('maguire.overview.action_view_matrix') }}</XhButtonLabel>
              </XhButton>
            </div>
          </template>

          <div v-if="coverageItems.length > 0" class="mg-runtime-chips">
            <button
              v-for="item in coverageItems"
              :key="item.runtimeCode"
              type="button"
              class="mg-runtime-chip"
              :class="{ 'is-active': ctx.runtimeCode === item.runtimeCode }"
              @click="toggleRuntimeFilter(item.runtimeCode)"
            >
              <div class="mg-runtime-chip__top">
                <strong class="mg-cell-primary">{{ item.name }}</strong>
                <XhTagRoot variant="subtle" size="sm" :tone="healthTone(item.lastHealthState)">
                  <XhTagLabel>{{ runtimeStatusLabel(item.lastHealthState, item.isEnabled) }}</XhTagLabel>
                </XhTagRoot>
              </div>
              <div class="mg-runtime-chip__meta">
                <span class="mg-mono">{{ item.runtimeCode }}</span>
                <span v-if="item.dbEngine">· {{ item.dbEngine }}</span>
                <span>· {{ item.latencyMs }} ms</span>
                <XhTagRoot variant="outline" size="sm" :tone="coverageTone(item.coverage)">
                  <XhTagLabel>{{ coverageLabel(item.coverage) }}</XhTagLabel>
                </XhTagRoot>
                <span v-if="item.lastTestedAtUtc">· {{ formatDate(item.lastTestedAtUtc) }}</span>
              </div>
            </button>
          </div>

          <XDataTable
            v-if="workerRows.length > 0"
            :columns="workerColumns"
            :data="workerRows"
            row-key="workerId"
            :loading="loading"
          />
          <div v-else class="mg-empty-box">
            <XhEmptyStateRoot size="sm">
              <XhEmptyStateIndicator>
                <Icon icon="lucide:cpu" width="22" height="22" />
              </XhEmptyStateIndicator>
              <XhEmptyStateTitle>{{ t('maguire.overview.nodes_empty_title') }}</XhEmptyStateTitle>
            </XhEmptyStateRoot>
          </div>
        </MaguirePageCard>

        <MaguirePageCard
          v-if="canReadSpiders || canReadPlans"
          icon="lucide:boxes"
          :title="t('maguire.overview.viz_catalog_title')"
          :subtitle="t('maguire.overview.viz_catalog_desc')"
          :loading="loading"
        >
          <template #extra>
            <div class="mg-inline-actions">
              <XSegmented v-model:value="catalogMode" :options="catalogModeOptions" />
              <XhButton
                size="sm"
                variant="ghost"
                class="mg-nowrap"
                @click="drillTo(catalogMode === 'spiders' ? '/maguire/spiders' : '/maguire/plans')"
              >
                <XhButtonLabel>
                  {{ catalogMode === 'spiders' ? t('maguire.overview.action_manage_spiders') : t('maguire.overview.action_manage_plans') }}
                </XhButtonLabel>
              </XhButton>
            </div>
          </template>

          <XDataTable
            v-if="catalogMode === 'spiders'"
            :columns="spiderColumns"
            :data="spiderRows.slice(0, 5)"
            row-key="spiderId"
            :loading="loading"
          />
          <XDataTable
            v-else
            :columns="planColumns"
            :data="planRows.slice(0, 5)"
            row-key="planId"
            :loading="loading"
          />
        </MaguirePageCard>
      </div>

      <!-- Row 6（全宽）：物理数据集明细排行，避免嵌套在双栏卡内导致左右失衡 -->
      <MaguirePageCard
        v-if="(canReadResults || canReadDashboard) && topDatasets.length > 0"
        icon="lucide:table-2"
        :title="t('maguire.overview.ds_table_size')"
        :subtitle="t('maguire.overview.viz_datasets_desc')"
        :loading="loading"
      >
        <template #extra>
          <XhButton size="sm" variant="ghost" class="mg-nowrap" @click="drillTo('/maguire/results')">
            <XhButtonLabel>{{ t('maguire.overview.action_view_all') }}</XhButtonLabel>
          </XhButton>
        </template>
        <XDataTable
          :columns="datasetColumns"
          :data="topDatasets"
          row-key="schemaId"
          :loading="loading"
        />
      </MaguirePageCard>
    </div>
  </XPageShell>
</template>

<style scoped>
.mg-overview {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding: var(--xh-space-4);
}

.mg-banner-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
}

.mg-banner-link {
  margin-inline-start: var(--xh-space-2);
  vertical-align: baseline;
}

.mg-quick-bar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-3);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-quick-group {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-quick-group__label {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-quick-group__pills {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-quick-pill {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  padding: var(--xh-space-1) var(--xh-space-2);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
  white-space: nowrap;
  cursor: pointer;
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-control);
  transition:
    border-color 150ms ease,
    background-color 150ms ease,
    color 150ms ease;
}

.mg-quick-pill:hover {
  color: var(--xh-fg-brand);
  background-color: var(--xh-bg-subtle-hover);
  border-color: var(--xh-border-strong);
}

.mg-quick-pill:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-quick-updated {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-hero-grid {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: var(--xh-space-3);
}

.mg-hero-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
  padding: var(--xh-space-3) var(--xh-space-4);
  text-align: start;
  cursor: pointer;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
  transition:
    border-color 150ms ease,
    background-color 150ms ease;
}

.mg-hero-card:hover {
  background-color: var(--xh-bg-subtle-hover);
  border-color: var(--xh-border-strong);
}

.mg-hero-card:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-hero-card__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-hero-card__title {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

.mg-hero-card__icon {
  flex-shrink: 0;
  color: var(--xh-fg-brand);
}

.mg-hero-card__body {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(4.5rem, 6.5rem);
  gap: var(--xh-space-2);
  align-items: center;
  min-block-size: 2.5rem;
}

.mg-hero-card__meter {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  min-inline-size: 0;
}

.mg-hero-card__spark {
  --xh-sparkline-w: 100%;
  --xh-sparkline-h: var(--xh-control-h-md);
  display: flex;
  align-items: center;
  justify-content: flex-end;
  min-inline-size: 0;
}

.mg-hero-card__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-secondary-strip {
  display: grid;
  grid-template-columns: repeat(6, minmax(0, 1fr));
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-strip-cell {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
  padding: var(--xh-space-2) var(--xh-space-3);
  font-size: var(--xh-text-caption-size);
  cursor: pointer;
  background-color: transparent;
  border: 0;
  border-inline-end: 1px solid var(--xh-border-subtle);
  transition: background-color 150ms ease;
}

.mg-strip-cell:last-child {
  border-inline-end: 0;
}

.mg-strip-cell:hover {
  background-color: var(--xh-bg-subtle-hover);
}

.mg-strip-cell:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: -2px;
}

.mg-strip-cell__label {
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-strip-cell__value {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
  white-space: nowrap;
}

.mg-grid-8-4 {
  display: grid;
  grid-template-columns: minmax(0, 2fr) minmax(0, 1fr);
  gap: var(--xh-space-3);
  align-items: stretch;
}

.mg-grid-7-5 {
  display: grid;
  grid-template-columns: minmax(0, 7fr) minmax(0, 5fr);
  gap: var(--xh-space-3);
  align-items: stretch;
}

.mg-grid-2 {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-3);
  align-items: stretch;
}

.mg-overview :deep(.mg-card) {
  block-size: 100%;
}

.mg-overview :deep(.mg-card__body) {
  justify-content: space-between;
}

.mg-overview :deep(.mg-card__subtitle) {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-chart-meta-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.mg-chart-stage {
  display: flex;
  flex: 1;
  flex-direction: column;
  justify-content: center;
  min-block-size: 17.5rem;
}

.mg-capacity-panel {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--xh-space-3);
  justify-content: space-between;
}

.mg-donut-wrap {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-coverage-pie {
  inline-size: 100%;
  min-block-size: 11.5rem;
}

.mg-donut-value {
  font-size: var(--xh-font-size-lg);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-donut-label {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-chip-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  justify-content: center;
}

.mg-single-runtime-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-2_5) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-single-runtime-card__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-single-runtime-card__grid {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-meter-list {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2_5);
}

.mg-meter-row {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-meter-row__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-blocker-note {
  display: flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  padding: var(--xh-space-2) var(--xh-space-2_5);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-success);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-blocker-note.is-blocked {
  color: var(--xh-fg-warning);
}

.mg-source-note {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-db-strip {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-treemap-box {
  flex: 1;
  min-block-size: 15.5rem;
}

.mg-output-chips {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: var(--xh-space-2);
  margin-block-start: auto;
}

.mg-output-chip {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0_5);
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-output-chip strong {
  font-variant-numeric: tabular-nums;
}

.mg-micro-stats {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: var(--xh-space-2);
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-stacked-charts {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--xh-space-3);
  justify-content: center;
  min-block-size: 15.5rem;
}

.mg-stacked-chart-item {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-chart-caption {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

.mg-empty-box {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: center;
  min-block-size: 12rem;
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-delivery-empty {
  min-block-size: 15.5rem;
}

.mg-empty-box--healthy {
  min-block-size: 13rem;
}

.mg-icon-success {
  color: var(--xh-fg-success);
}

.mg-runtime-chips {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(15rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-runtime-chip {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
  padding: var(--xh-space-2_5) var(--xh-space-3);
  text-align: start;
  cursor: pointer;
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition:
    border-color 150ms ease,
    background-color 150ms ease;
}

.mg-runtime-chip:hover {
  border-color: var(--xh-border-strong);
}

.mg-runtime-chip.is-active {
  background-color: var(--xh-bg-subtle-hover);
  border-color: var(--xh-border-strong);
}

.mg-runtime-chip:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-runtime-chip__top {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-runtime-chip__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-inline-actions {
  display: inline-flex;
  flex-wrap: nowrap;
  gap: var(--xh-space-1);
  align-items: center;
  white-space: nowrap;
}

.mg-nowrap {
  white-space: nowrap;
}

.mg-mono {
  font-family: var(--xh-font-family-mono);
  font-variant-numeric: tabular-nums;
}

:deep(.mg-cell-stack) {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0_5);
  min-inline-size: 0;
}

:deep(.mg-cell-primary) {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

:deep(.mg-cell-sub) {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

:deep(.mg-cell-ellipsis) {
  display: block;
  max-inline-size: 100%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

:deep(.mg-cell-ellipsis-node) {
  display: block;
  max-inline-size: 100%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

:deep(.mg-cell-ellipsis-wide) {
  display: block;
  max-inline-size: 100%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

:deep(.mg-inline-links) {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  white-space: nowrap;
}

:deep(.mg-run-progress) {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 4.5rem;
}

:deep(.mg-link-btn) {
  padding: 0;
  color: var(--xh-fg-brand);
  cursor: pointer;
  background-color: transparent;
  border: 0;
}

:deep(.mg-link-btn:hover) {
  text-decoration: underline;
}

@media (max-width: 80rem) {
  .mg-hero-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .mg-secondary-strip {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }

  .mg-grid-8-4,
  .mg-grid-7-5,
  .mg-grid-2 {
    grid-template-columns: minmax(0, 1fr);
  }
}

@media (max-width: 48rem) {
  .mg-hero-grid,
  .mg-output-chips,
  .mg-micro-stats {
    grid-template-columns: minmax(0, 1fr);
  }

  .mg-secondary-strip {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
</style>
