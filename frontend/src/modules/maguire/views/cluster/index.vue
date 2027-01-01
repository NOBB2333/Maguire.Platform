<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { GraphLinkDatum, GraphNodeDatum } from '@xihan-ui/headless'
import type { HostActivitySlice } from '../../components/HostSlotStack.vue'
import type { JsonRecord } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhCollapsibleContent,
  XhCollapsibleRoot,
  XhCollapsibleTrigger,
  XhDialogBody,
  XhDialogContent,
  XhDialogFooter,
  XhDialogHeader,
  XhDialogRoot,
  XhDialogTitle,
  XhFieldControl,
  XhFieldRoot,
  XhGraphChartRoot,
  XhSpinner,
  XhSwitch,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import {
  renderTag,
  XDataTable,
  XEditModal,
  XFieldLabel,
  XInput,
  XJsonBlock,
  XNumberInput,
  XPageShell,
  XSegmented,
  XSelect,
} from '~/components'
import { toast, toastLoadFailed } from '~/composables'
import { mgCluster, mgPackages } from '~/contracts'
import { useAuthStore } from '~/stores'
import { copyToClipboard } from '~/utils'
import HostSlotStack from '../../components/HostSlotStack.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import RuntimesPanel from '../../components/RuntimesPanel.vue'
import {
  createRequestGuard,
  extractRecordList,
  formatPercent,
  healthTone,
  isRecord,
  pickBoolean,
  pickNumber,
  pickRecord,
  pickString,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { resolveSpiderPalette } from '../../composables/spider-palette'
import { useMaguireContext } from '../../composables/useMaguireContext'

type TopologyResp = ResponseOf<'mg-cluster.topology'>
type DrainPreviewResp = ResponseOf<'mg-cluster.drain-preview'>

interface WorkerRow {
  workerId: string
  hostRole: string | null
  workerConcurrency: number | null
  zone: string | null
  state: string
  isStale: boolean
  isTelemetryStale: boolean
  lastSeenUtc: string
  telemetryUpdatedAtUtc: string
  processSampledAtUtc: string
  rssMb: number | null
  childRssMb: number | null
  gcHeapMb: number | null
  gcGen2: number | null
  cpuPercent: number | null
  diskPercent: number | null
  executing: number
  leasedPending: number
  httpInUse: number | null
  browserSlotsInUse: number | null
  loadedPluginCount: number
  activeSpiders: string[]
  activeRuns: string[]
  activitySlices: HostActivitySlice[]
}

interface ShardBalanceRow {
  workerId: string
  zone: string | null
  count: number
  pct: number
}

interface PartitionRow {
  partitionId: string
  ownerWorkerId: string
  ownerEpoch: number | null
  phase: string
}

interface MatrixCellDetail {
  workerId: string
  pluginState: string
  isStale: boolean
  isTelemetryStale: boolean
  incarnation: string
  sanitizedError: string
  confirmedAtUtc: string
  kind: 'loaded' | 'draining' | 'drift' | 'unload_failed' | 'unloaded'
}

interface MatrixTableRow {
  key: string
  packageId: string
  version: string
  label: string
  contentHash: string
  authoritativeState: string
  isDefaultActive: boolean
  isHistorical: boolean
  loadedWorkerCount: number
  activeWorkerCount: number
  failedWorkerCount: number
  missingWorkerCount: number
  workerCells: Record<string, MatrixCellDetail>
}

interface DriftRow {
  key: string
  workerId: string
  packageVersion: string
  authoritativeState: string
  pluginState: string
  isStale: boolean
  isTelemetryStale: boolean
  sanitizedError: string
  confirmedAtUtc: string
}

const BYTES_PER_MB = 1024 * 1024
const ALL_FILTER = '__all__'
const AUTO_TABLE_NODE_THRESHOLD = 8
const DEFAULT_COORDINATOR_GRPC_URL = 'http://127.0.0.1:5203'
const DEFAULT_PG_CONN = 'Host=<主控IP>;Port=5432;Database=maguire_runtime;Username=postgres;Password=<PASSWORD>'
const FAILED_PLUGIN_STATES = new Set([
  'unloadfailed',
  'loadfailed',
  'validationfailed',
  'error',
  'failed',
])
const ACTIVE_PLUGIN_STATES = new Set(['loaded', 'active', 'ready'])
const HEALTHY_NODE_STATES = new Set([
  'online',
  'healthy',
  'ok',
  'ready',
  'active',
])
const HEALTHY_SHARD_PHASES = new Set(['active', 'ready', 'owned'])

const { t, locale } = useI18n()
const route = useRoute()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()
const matrixGuard = createRequestGuard()
const drainPreviewGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-cluster.manage'))
const canReadPackages = computed(() => auth.can('maguire.mg-packages.read'))
const canReadRuntimes = computed(() => auth.can('maguire.mg-runtimes.read'))

const activeTopTab = ref<'topology' | 'matrix' | 'runtimes'>('topology')
const loading = ref(false)
const matrixLoading = ref(false)
const runtimesLoading = ref(false)
const showHistoryVersions = ref(false)
const telemetryTableOpen = ref(false)
const shardTableOpen = ref(false)
const selectedPartitionId = ref<string | null>(null)
const workerSearch = ref('')
const workerZoneFilter = ref(ALL_FILTER)
const workerStateFilter = ref(ALL_FILTER)
const workerViewMode = ref<'cards' | 'table'>('cards')
const workerViewModeTouched = ref(false)
const rebalanceSubmitting = ref(false)
const onboardModalOpen = ref(false)
const onboardWorkerId = ref('worker-node-03')
const onboardZone = ref('cn-east')
const onboardConcurrency = ref<number | null>(8)
const onboardGrpcUrl = ref(DEFAULT_COORDINATOR_GRPC_URL)
const onboardPgConn = ref(DEFAULT_PG_CONN)
const onboardMode = ref<'native' | 'docker'>('native')
const matrixCoverage = ref<string | null>(null)
const rawMatrix = ref<unknown>(null)
const topology = ref<TopologyResp | null>(null)
const workers = ref<WorkerRow[]>([])
const partitions = ref<PartitionRow[]>([])
const lastRefreshedAt = ref('')

const drainModalOpen = ref(false)
const drainPreviewLoading = ref(false)
const drainSubmitting = ref(false)
const drainTargetWorker = ref<WorkerRow | null>(null)
const drainPreview = ref<DrainPreviewResp | null>(null)
const drainPreviewRuntime = ref<string | null>(null)
const typedWorkerName = ref('')
const drainReason = ref('')

/** 将字节数转为 MB，保持 null 表示未采集 */
function bytesToMb(bytes: number | null): number | null {
  if (bytes === null || !Number.isFinite(bytes))
    return null
  return bytes / BYTES_PER_MB
}

/** 从卷采样计算磁盘使用率百分比（兼容 totalSizeBytes/availableFreeBytes 与历史字段） */
function volumeUsagePercent(volumeSample: JsonRecord | null): number | null {
  const direct = pickNumber(volumeSample, ['usedPercent', 'usagePercent', 'diskPercent'], null)
  if (direct !== null)
    return direct
  const totalBytes = pickNumber(volumeSample, ['totalSizeBytes', 'totalBytes', 'capacityBytes'], null)
  const freeBytes = pickNumber(volumeSample, ['availableFreeBytes', 'availableBytes', 'freeBytes'], null)
  if (totalBytes !== null && totalBytes > 0 && freeBytes !== null)
    return Math.max(0, Math.min(100, ((totalBytes - freeBytes) / totalBytes) * 100))
  return null
}

/** 判断节点是否处于排空态 */
function isWorkerDraining(worker: WorkerRow): boolean {
  return worker.state.toLowerCase().includes('drain')
}

/** 判断节点是否失联或遥测心跳异常 */
function isWorkerOfflineOrStale(worker: WorkerRow): boolean {
  if (worker.isStale)
    return true
  const normalized = worker.state.toLowerCase()
  return normalized === 'stale'
    || normalized === 'offline'
    || normalized === 'dead'
    || normalized === 'unhealthy'
    || normalized === 'unreachable'
}

/** 判断节点是否在线且健康 */
function isWorkerHealthy(worker: WorkerRow): boolean {
  if (isWorkerOfflineOrStale(worker) || isWorkerDraining(worker))
    return false
  return HEALTHY_NODE_STATES.has(worker.state.toLowerCase())
}

/** 判断分片是否已有主节点且处于健康阶段 */
function isShardHealthy(part: PartitionRow): boolean {
  return part.ownerWorkerId.trim().length > 0 && HEALTHY_SHARD_PHASES.has(part.phase.toLowerCase())
}

/** 格式化分片短编号（保留原始 ID 在副标题中以便运维检索） */
function formatShardShortId(partitionId: string): string {
  const match = /(\d+)$/.exec(partitionId.trim())
  if (match)
    return `#${match[1]}`
  return partitionId
}

const uncollectedLabel = computed(() => t('maguire.common.uncollected'))

/** 格式化节点内存 RSS 与子进程树内存文本 */
function formatMemorySummary(worker: WorkerRow): string {
  const main = worker.rssMb !== null
    ? `${worker.rssMb.toFixed(0)} MB`
    : uncollectedLabel.value
  const child = worker.childRssMb !== null
    ? ` (+${worker.childRssMb.toFixed(0)} MB)`
    : ''
  return `${main}${child}`
}

/** 将真实宿主进程角色映射为清晰标签（不再按是否持有分片错误推断为主节点） */
function formatHostRoleLabel(role: string | null): string {
  const norm = (role ?? '').trim().toLowerCase()
  if (norm === 'all')
    return t('maguire.cluster.host_role_all')
  if (norm === 'coordinator')
    return t('maguire.cluster.host_role_coordinator')
  if (norm === 'worker')
    return t('maguire.cluster.host_role_worker')
  return t('maguire.cluster.host_role_unknown')
}

/** 将节点健康态与当前执行态拆分表达，避免空闲节点仅显示 Active 造成误解 */
function formatHostActivityLabel(worker: WorkerRow): string {
  if (worker.isStale || worker.isTelemetryStale)
    return t('maguire.cluster.slot_state_stale')
  if (worker.executing > 0)
    return t('maguire.cluster.slot_state_executing')
  return t('maguire.cluster.slot_state_idle')
}

/** 计算节点健康与活动综合色调 */
function hostStatusTone(worker: WorkerRow): ReturnType<typeof healthTone> {
  if (worker.isStale || worker.isTelemetryStale)
    return 'warning'
  if (isWorkerDraining(worker))
    return 'warning'
  if (worker.executing > 0)
    return 'success'
  return healthTone(worker.state)
}

/** 格式化本地 HH:mm:ss 时间戳，用于区分心跳/遥测/CPU 采样三类口径 */
function formatClockTime(iso: string): string {
  if (!iso)
    return '-'
  const dt = new Date(iso)
  if (Number.isNaN(dt.getTime()))
    return '-'
  return dt.toLocaleTimeString('zh-CN', { hour12: false })
}

/** 构造三类独立时间戳悬浮提示 */
function buildWorkerTimestampTitle(worker: WorkerRow): string {
  return [
    `${t('maguire.cluster.host_ts_heartbeat')}: ${formatClockTime(worker.lastSeenUtc)}`,
    `${t('maguire.cluster.host_ts_telemetry')}: ${formatClockTime(worker.telemetryUpdatedAtUtc)}`,
    `${t('maguire.cluster.host_ts_process')}: ${formatClockTime(worker.processSampledAtUtc)}`,
  ].join(' · ')
}

/** 格式化节点心跳时间差或回退为本地时分秒 */
function formatHeartbeatAge(iso: string): string {
  if (!iso)
    return t('maguire.cluster.heartbeat_unknown')
  const timestamp = Date.parse(iso)
  if (Number.isNaN(timestamp))
    return iso
  const diffSeconds = Math.floor((Date.now() - timestamp) / 1000)
  // 若采样时钟略微超前于浏览器，则按“刚刚”展示
  if (diffSeconds < 1)
    return t('maguire.cluster.heartbeat_just_now')
  if (diffSeconds < 60)
    return t('maguire.cluster.heartbeat_seconds_ago', { n: diffSeconds })
  const diffMinutes = Math.floor(diffSeconds / 60)
  if (diffMinutes < 60)
    return t('maguire.cluster.heartbeat_minutes_ago', { n: diffMinutes })
  const diffHours = Math.floor(diffMinutes / 60)
  if (diffHours < 24)
    return t('maguire.cluster.heartbeat_hours_ago', { n: diffHours })
  return new Date(timestamp).toLocaleTimeString(locale.value, { hour12: false })
}

/** 按自然顺序比较分片 ID（p-0, p-1, p-2, p-10） */
function comparePartitionId(a: string, b: string): number {
  return a.localeCompare(b, undefined, { numeric: true, sensitivity: 'base' })
}

/** 限制进度条百分比在 0-100 范围内 */
function clampPercent(value: number | null): number {
  if (value === null || !Number.isFinite(value))
    return 0
  return Math.max(0, Math.min(100, value))
}

/** 按 CPU 占用率返回视觉警示级别 */
function cpuBarTone(cpu: number | null): 'normal' | 'warning' | 'danger' {
  if (cpu === null)
    return 'normal'
  if (cpu >= 85)
    return 'danger'
  if (cpu >= 65)
    return 'warning'
  return 'normal'
}

/** 将单个 Worker 节点上的插件状态归一化为清晰语义类别 */
function classifyMatrixCell(
  pluginState: string,
  isStale: boolean,
  isTelemetryStale: boolean,
  sanitizedError: string,
): MatrixCellDetail['kind'] {
  const normalized = pluginState.toLowerCase()
  // 卸载/加载失败或带显式错误信息的节点优先标为异常
  if (FAILED_PLUGIN_STATES.has(normalized) || sanitizedError.trim().length > 0)
    return 'unload_failed'
  if (isStale || isTelemetryStale || normalized === 'drift' || normalized === 'mismatch')
    return 'drift'
  if (normalized === 'draining')
    return 'draining'
  if (ACTIVE_PLUGIN_STATES.has(normalized))
    return 'loaded'
  return 'unloaded'
}

/** 将矩阵单元格类别映射为标签文案与语义色调 */
function matrixCellDisplay(cell?: MatrixCellDetail): { label: string, tone: 'success' | 'warning' | 'danger' | 'neutral', tooltip: string } {
  if (!cell) {
    return {
      label: t('maguire.cluster.matrix_cell_unloaded'),
      tone: 'neutral',
      tooltip: t('maguire.cluster.matrix_cell_unloaded'),
    }
  }
  const map: Record<MatrixCellDetail['kind'], { label: string, tone: 'success' | 'warning' | 'danger' | 'neutral' }> = {
    loaded: {
      label: t('maguire.cluster.matrix_cell_loaded'),
      tone: 'success',
    },
    draining: {
      label: t('maguire.cluster.matrix_cell_draining'),
      tone: 'warning',
    },
    drift: {
      label: t('maguire.cluster.matrix_cell_drift'),
      tone: 'danger',
    },
    unload_failed: {
      label: t('maguire.cluster.matrix_cell_unload_failed'),
      tone: 'danger',
    },
    unloaded: {
      label: t('maguire.cluster.matrix_cell_unloaded'),
      tone: 'neutral',
    },
  }
  const display = map[cell.kind]
  const details = [`${t('maguire.common.status')}: ${cell.pluginState}`]
  if (cell.incarnation)
    details.push(`incarnation: ${cell.incarnation}`)
  if (cell.isStale)
    details.push(t('maguire.packages.worker_stale'))
  if (cell.isTelemetryStale)
    details.push(t('maguire.packages.telemetry_stale'))
  if (cell.confirmedAtUtc)
    details.push(cell.confirmedAtUtc)
  if (cell.sanitizedError)
    details.push(cell.sanitizedError)
  return {
    label: display.label,
    tone: display.tone,
    tooltip: details.join(' | '),
  }
}

/** 根据当前运行域的 HTTP 基址推断建议的 Coordinator gRPC 地址（将 :5202 替换为 :5203） */
function inferCoordinatorGrpcUrl(baseUrl?: string | null): string {
  const trimmed = baseUrl?.trim().replace(/\/+$/, '') ?? ''
  if (!trimmed)
    return DEFAULT_COORDINATOR_GRPC_URL
  if (trimmed.includes(':5202'))
    return trimmed.replace(':5202', ':5203')
  return DEFAULT_COORDINATOR_GRPC_URL
}

/** 打开新采集节点横向扩容向导弹窗，并按当前运行域预填建议 gRPC 地址 */
function openOnboardModal(): void {
  onboardGrpcUrl.value = inferCoordinatorGrpcUrl(ctx.selectedRuntime?.baseUrl)
  onboardModalOpen.value = true
}

/** 切换节点视图模式（卡片 / 高密度列表），并标记为用户手动选择以免被自动阈值覆盖 */
function onWorkerViewModeChange(mode: string): void {
  workerViewModeTouched.value = true
  workerViewMode.value = mode === 'table'
    ? 'table'
    : 'cards'
}

/** 判断节点是否匹配状态筛选下拉选项（将 Online/Healthy/Ready 统一归为 Active） */
function workerMatchesStateFilter(worker: WorkerRow, stateFilter: string): boolean {
  if (stateFilter === ALL_FILTER)
    return true
  if (stateFilter === 'Active')
    return isWorkerHealthy(worker)
  if (stateFilter === 'Draining')
    return isWorkerDraining(worker)
  if (stateFilter === 'Offline')
    return isWorkerOfflineOrStale(worker)
  return worker.state.toLowerCase() === stateFilter.toLowerCase()
}

/** 切换当前高亮选中的分片卡片 */
function togglePartitionSelection(partitionId: string): void {
  selectedPartitionId.value = selectedPartitionId.value === partitionId
    ? null
    : partitionId
}

/** 拉取集群拓扑、真实 `workerActivities` 遥测与 HRW 分区归属 */
async function fetchCluster(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const resp = await mgCluster.topology({ runtimeCode: ctx.runtimeCode })
    if (!reqGuard.isLatest(seq))
      return
    topology.value = resp

    const activityMap = isRecord(resp.workerActivities)
      ? resp.workerActivities
      : {}
    const rawWorkers = extractRecordList(resp.workers, ['items', 'workers', 'nodes', 'data'])
    workers.value = rawWorkers.map((item: JsonRecord, idx: number): WorkerRow => {
      const workerId = pickString(item, ['workerId', 'id', 'name'], `worker-${idx}`)
      const activity = isRecord(activityMap[workerId])
        ? activityMap[workerId] as JsonRecord
        : null
      const processSample = pickRecord(activity, ['processSample'])
      const volumeSample = pickRecord(activity, ['volumeSample'])
      const activityRows = extractRecordList(activity, ['activities'])
      const pluginRows = extractRecordList(activity, ['plugins'])

      // 汇总当前节点正在执行的 Spider 与 Run 集合，并组装舱片栈切片数据
      const spiders = new Set<string>()
      const runs = new Set<string>()
      const activitySlices: HostActivitySlice[] = []
      for (const act of activityRows) {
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

      // 统计节点上已处于加载/活跃状态的爬虫包数量
      const loadedPluginCount = pluginRows.filter((plugin) => {
        const pState = pickString(plugin, ['state', 'pluginState'], '').toLowerCase()
        return pState === '' || ACTIVE_PLUGIN_STATES.has(pState)
      }).length

      // 解析主进程 RSS 与子进程树 RSS
      const rssMb = bytesToMb(
        pickNumber(processSample, ['workingSetBytes', 'rssBytes', 'cgroupMemoryBytes'], null)
        ?? pickNumber(activity, ['cgroupMemoryBytes'], null),
      ) ?? pickNumber(item, ['rssMb', 'memoryMb'], null)

      const childRssMb = bytesToMb(
        pickNumber(activity, ['childProcessTreeRssBytes'], null)
        ?? pickNumber(processSample, ['childProcessTreeRssBytes'], null),
      ) ?? pickNumber(item, ['childRssMb'], null)

      const gcHeapMb = bytesToMb(
        pickNumber(processSample, ['gcHeapSizeBytes', 'managedHeapBytes'], null)
        ?? pickNumber(item, ['gcHeapSizeBytes'], null),
      )

      // 修复真实字段名：后端返回 processCpuPercent 与 gcGen2Delta，同时兼容历史键名
      const cpuPercent = pickNumber(processSample, ['processCpuPercent', 'cpuPercent', 'cpuUtilizationPercent'], null)
        ?? pickNumber(item, ['processCpuPercent', 'cpuPercent'], null)
      const gcGen2 = pickNumber(processSample, [
        'gcGen2Delta',
        'gen2CollectionCount',
        'gcGen2Count',
        'gcGen2',
      ], null)
      ?? pickNumber(item, [
        'gcGen2Delta',
        'gen2CollectionCount',
        'gcGen2Count',
        'gcGen2',
      ], null)
      const diskPercent = volumeUsagePercent(volumeSample) ?? pickNumber(item, ['diskPercent'], null)

      // 优先读取实时活动快照中的状态、心跳与槽位数据
      const state = pickString(activity, ['state', 'status', 'healthState'], '')
        || pickString(item, ['state', 'status', 'healthState'], 'Unknown')
      const isStale = pickBoolean(activity, ['isStale'], pickBoolean(item, ['isStale'], false))
      const isTelemetryStale = pickBoolean(activity, ['isTelemetryStale'], pickBoolean(item, ['isTelemetryStale'], false))
      const lastSeenUtc = pickString(activity, ['lastSeenUtc', 'telemetryUpdatedAtUtc'], '')
        || pickString(item, ['lastSeenUtc', 'telemetryUpdatedAtUtc'], '')
      const telemetryUpdatedAtUtc = pickString(activity, ['telemetryUpdatedAtUtc'], '')
      const processSampledAtUtc = pickString(processSample, ['sampledAtUtc'], '')
      const hostRole = pickString(activity, ['hostRole'], '') || pickString(item, ['hostRole'], '') || null
      const workerConcurrency = pickNumber(activity, ['workerConcurrency'], null) ?? pickNumber(item, ['workerConcurrency'], null)
      // 优先从节点主记录解析真实 zone 标签，缺失时回退读取实时活动快照
      const zoneRaw = pickString(item, ['zone'], '') || pickString(activity, ['zone'], '')
      const zone = zoneRaw.trim() || null

      return {
        workerId,
        hostRole,
        workerConcurrency,
        zone,
        state,
        isStale,
        isTelemetryStale,
        lastSeenUtc,
        telemetryUpdatedAtUtc,
        processSampledAtUtc,
        rssMb,
        childRssMb,
        gcHeapMb,
        gcGen2,
        cpuPercent,
        diskPercent,
        executing: pickNumber(activity, ['totalExecuting'], pickNumber(item, ['activeTasks', 'executing'], 0)) ?? 0,
        leasedPending: pickNumber(activity, ['totalLeasedPending'], 0) ?? 0,
        httpInUse: pickNumber(activity, ['httpInUse'], pickNumber(item, ['httpInUse'], null)),
        browserSlotsInUse: pickNumber(activity, ['browserSlotsInUse', 'activeBrowserSessions'], pickNumber(item, ['browserSlotsInUse', 'activeBrowserSessions'], null)),
        loadedPluginCount,
        activeSpiders: [...spiders],
        activeRuns: [...runs],
        activitySlices,
      }
    })
    lastRefreshedAt.value = new Date().toLocaleTimeString('zh-CN', { hour12: false })

    // 解析 HRW 分片列表并按编号自然排序
    partitions.value = extractRecordList(resp.partitions, ['items', 'partitions', 'data'])
      .map((part, idx) => ({
        partitionId: pickString(part, ['partitionId', 'shardId', 'id'], `p-${idx}`),
        ownerWorkerId: pickString(part, ['ownerWorkerId', 'workerId', 'owner'], ''),
        ownerEpoch: pickNumber(part, ['ownerEpoch', 'epoch'], null),
        phase: pickString(part, ['phase', 'state'], 'Unknown'),
      }))
      .sort((a, b) => comparePartitionId(a.partitionId, b.partitionId))

    // 刷新后若此前选中的分片已不存在，自动清除高亮
    if (selectedPartitionId.value && !partitions.value.some(p => p.partitionId === selectedPartitionId.value))
      selectedPartitionId.value = null

    // 刷新后若此前筛选的区域已不在节点清单中，自动重置为全部区域
    if (workerZoneFilter.value !== ALL_FILTER && !workers.value.some(w => w.zone === workerZoneFilter.value))
      workerZoneFilter.value = ALL_FILTER

    // 用户未手动切换视图时，超过阈值（8 台）自动切至高密度列表以便 10–50+ 节点一屏总览
    if (!workerViewModeTouched.value) {
      workerViewMode.value = workers.value.length > AUTO_TABLE_NODE_THRESHOLD
        ? 'table'
        : 'cards'
    }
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

/** 按所属 Worker 聚合已分配的分片列表 */
const partitionsByWorker = computed<Record<string, PartitionRow[]>>(() => {
  const map: Record<string, PartitionRow[]> = {}
  for (const part of partitions.value) {
    if (!part.ownerWorkerId)
      continue
    const existing = map[part.ownerWorkerId]
    if (existing) {
      existing.push(part)
    }
    else {
      map[part.ownerWorkerId] = [part]
    }
  }
  return map
})

/** 采集集群中所有存在的区域标签（去重并自然排序） */
const availableZones = computed<string[]>(() => {
  const set = new Set<string>()
  for (const w of workers.value) {
    if (w.zone)
      set.add(w.zone)
  }
  return [...set].sort((a, b) => a.localeCompare(b, undefined, { numeric: true, sensitivity: 'base' }))
})

const zoneFilterOptions = computed<Array<{ label: string, value: string }>>(() => [
  {
    label: t('maguire.cluster.filter_zone_all'),
    value: ALL_FILTER,
  },
  ...availableZones.value.map(zone => ({ label: zone, value: zone })),
])

const stateFilterOptions = computed<Array<{ label: string, value: string }>>(() => [
  {
    label: t('maguire.cluster.filter_state_all'),
    value: ALL_FILTER,
  },
  { label: 'Active', value: 'Active' },
  { label: 'Draining', value: 'Draining' },
  { label: 'Offline', value: 'Offline' },
])

const workerViewModeOptions = computed<Array<{ label: string, value: 'cards' | 'table' }>>(() => [
  {
    label: t('maguire.cluster.view_mode_cards'),
    value: 'cards',
  },
  {
    label: t('maguire.cluster.view_mode_table'),
    value: 'table',
  },
])

const onboardModeOptions = computed<Array<{ label: string, value: 'native' | 'docker' }>>(() => [
  {
    label: t('maguire.cluster.onboard_mode_native'),
    value: 'native',
  },
  {
    label: t('maguire.cluster.onboard_mode_docker'),
    value: 'docker',
  },
])

/** 实时生成可一键复制的新 Worker 节点启动命令（兼容 Native 与 Docker 模式） */
const onboardCommand = computed<string>(() => {
  const workerId = onboardWorkerId.value.trim() || 'worker-node-03'
  const zone = onboardZone.value.trim() || 'cn-east'
  const concurrency = Math.max(1, Math.round(onboardConcurrency.value ?? 8))
  const grpcUrl = onboardGrpcUrl.value.trim() || DEFAULT_COORDINATOR_GRPC_URL
  const pgConn = onboardPgConn.value.trim() || DEFAULT_PG_CONN

  // 根据所选部署模式拼接无 Platform 依赖的纯 Worker 启动命令
  if (onboardMode.value === 'docker') {
    return [
      `docker run -d --name maguire-${workerId} --restart unless-stopped \\`,
      '  -e MAGUIRE_ROLE=Worker \\',
      `  -e MAGUIRE_WORKER_ID=${workerId} \\`,
      `  -e MAGUIRE_WORKER_ZONE=${zone} \\`,
      `  -e MAGUIRE_WORKER_CONCURRENCY=${concurrency} \\`,
      `  -e MAGUIRE_COORDINATOR_GRPC_URL=${grpcUrl} \\`,
      '  -e MAGUIRE_COORDINATOR_TOKEN="<COORDINATOR_TOKEN>" \\',
      '  -e MAGUIRE_STORAGE=Postgres \\',
      `  -e MAGUIRE_CONNECTION_STRING="${pgConn}" \\`,
      '  ghcr.io/maguire/maguire-host:latest',
    ].join('\n')
  }

  return [
    './Maguire.Host --role Worker \\',
    `  --worker-id ${workerId} \\`,
    `  --zone ${zone} \\`,
    `  --concurrency ${concurrency} \\`,
    `  --coordinator-grpc ${grpcUrl} \\`,
    '  --coordinator-token "<COORDINATOR_TOKEN>" \\',
    '  --storage Postgres \\',
    `  --connection "${pgConn}"`,
  ].join('\n')
})

/** 按关键词（workerId / zone）、区域和状态过滤后的 Worker 列表 */
const filteredWorkers = computed<WorkerRow[]>(() => {
  const keyword = workerSearch.value.trim().toLowerCase()
  return workers.value.filter((worker) => {
    if (workerZoneFilter.value !== ALL_FILTER && worker.zone !== workerZoneFilter.value)
      return false
    if (!workerMatchesStateFilter(worker, workerStateFilter.value))
      return false
    if (!keyword)
      return true
    const idMatch = worker.workerId.toLowerCase().includes(keyword)
    const zoneMatch = (worker.zone ?? '').toLowerCase().includes(keyword)
    return idMatch || zoneMatch
  })
})

/** 各在线节点（及仍持有分片的节点）的分片承接数量与占比 */
const shardBalanceRows = computed<ShardBalanceRow[]>(() => {
  const totalShards = partitions.value.length
  const workerMap = new Map<string, WorkerRow>()
  for (const w of workers.value)
    workerMap.set(w.workerId, w)

  // 汇总全部在线节点，并兼容尚未出现在 workers 清单但仍持有分片的 ownerWorkerId
  const ids = new Set<string>()
  for (const w of workers.value) {
    if (isWorkerHealthy(w) || (partitionsByWorker.value[w.workerId]?.length ?? 0) > 0)
      ids.add(w.workerId)
  }
  for (const ownerId of Object.keys(partitionsByWorker.value))
    ids.add(ownerId)

  return [...ids]
    .sort((a, b) => a.localeCompare(b, undefined, { numeric: true, sensitivity: 'base' }))
    .map((workerId): ShardBalanceRow => {
      const count = partitionsByWorker.value[workerId]?.length ?? 0
      const pct = totalShards > 0
        ? Math.round((count / totalShards) * 100)
        : 0
      return {
        workerId,
        zone: workerMap.get(workerId)?.zone ?? null,
        count,
        pct,
      }
    })
})

/** 当前被选中分片的主节点 ID，用于卡片联动高亮 */
const highlightedWorkerId = computed(() => {
  if (!selectedPartitionId.value)
    return null
  const match = partitions.value.find(p => p.partitionId === selectedPartitionId.value)
  return match?.ownerWorkerId || null
})

const clusterCapabilities = computed(() => {
  const caps = isRecord(topology.value?.capabilities)
    ? topology.value.capabilities as JsonRecord
    : null
  if (!caps)
    return null
  const js = isRecord(caps.jsSandbox)
    ? caps.jsSandbox as JsonRecord
    : null
  const pw = isRecord(caps.playwright)
    ? caps.playwright as JsonRecord
    : null
  return {
    jsEnabled: Boolean(js?.enabled),
    jsActive: typeof js?.activeProcesses === 'number'
      ? js.activeProcesses
      : 0,
    jsMax: typeof js?.maxProcesses === 'number'
      ? js.maxProcesses
      : 0,
    jsTimeoutMs: typeof js?.maxTimeoutMs === 'number'
      ? js.maxTimeoutMs
      : 0,
    jsMemoryMb: typeof js?.maxMemoryMb === 'number'
      ? js.maxMemoryMb
      : 0,
    jsPermission: js?.permissionFlag !== false,
    pwAvailable: Boolean(pw?.available),
    pwDetail: typeof pw?.detail === 'string'
      ? pw.detail
      : '',
  }
})

/** 4 个核心集群状态 KPI 汇总指标 */
const clusterSummary = computed(() => {
  const totalNodes = workers.value.length
  let onlineNodes = 0
  let drainingNodes = 0
  let staleNodes = 0
  let totalExecuting = 0
  let totalPending = 0
  let totalRssMb = 0
  let hasRss = false
  let totalChildRssMb = 0
  let hasChildRss = false
  let cpuSum = 0
  let cpuCount = 0
  const activeSpiderSet = new Set<string>()

  for (const w of workers.value) {
    if (isWorkerDraining(w))
      drainingNodes += 1
    if (isWorkerOfflineOrStale(w) || w.isTelemetryStale)
      staleNodes += 1
    if (isWorkerHealthy(w))
      onlineNodes += 1
    totalExecuting += w.executing
    totalPending += w.leasedPending
    if (w.rssMb !== null) {
      totalRssMb += w.rssMb
      hasRss = true
    }
    if (w.childRssMb !== null) {
      totalChildRssMb += w.childRssMb
      hasChildRss = true
    }
    if (w.cpuPercent !== null) {
      cpuSum += w.cpuPercent
      cpuCount += 1
    }
    for (const spiderId of w.activeSpiders)
      activeSpiderSet.add(spiderId)
  }

  const totalShards = partitions.value.length
  const healthyShards = partitions.value.filter(isShardHealthy).length
  const issueShards = Math.max(0, totalShards - healthyShards)

  return {
    totalNodes,
    onlineNodes,
    drainingNodes,
    staleNodes,
    totalShards,
    healthyShards,
    issueShards,
    totalExecuting,
    totalPending,
    activeSpiderCount: activeSpiderSet.size,
    avgCpuPercent: cpuCount > 0
      ? cpuSum / cpuCount
      : null,
    totalRssMb: hasRss ? totalRssMb : null,
    totalChildRssMb: hasChildRss ? totalChildRssMb : null,
  }
})

/** 获取某节点持有的分片摘要文案 */
function workerOwnedShardsText(workerId: string): string {
  const list = partitionsByWorker.value[workerId] ?? []
  if (!list.length)
    return t('maguire.cluster.shards_unassigned')
  const ids = list.map(p => formatShardShortId(p.partitionId)).join(', ')
  return t('maguire.cluster.shards_assigned', { list: ids })
}

/** 力导向拓扑图：连接真实活动 Spider ↔ Run ↔ Worker */
const graphModel = computed<{ nodes: GraphNodeDatum[], links: GraphLinkDatum[] }>(() => {
  const nodeMap = new Map<string, GraphNodeDatum>()
  const links: GraphLinkDatum[] = []

  for (const w of workers.value) {
    nodeMap.set(`worker:${w.workerId}`, {
      id: `worker:${w.workerId}`,
      name: w.workerId,
      group: 'Worker',
      value: Math.max(10, w.executing + w.leasedPending + 10),
    })
    for (const runId of w.activeRuns) {
      const rid = `run:${runId}`
      if (!nodeMap.has(rid)) {
        nodeMap.set(rid, {
          id: rid,
          name: runId,
          group: 'Run',
          value: 14,
        })
      }
      links.push({ source: rid, target: `worker:${w.workerId}`, label: 'exec' })
    }
    for (const spiderId of w.activeSpiders) {
      const sid = `spider:${spiderId}`
      if (!nodeMap.has(sid)) {
        nodeMap.set(sid, {
          id: sid,
          name: spiderId,
          group: 'Spider',
          value: 18,
        })
      }
      if (w.activeRuns.length > 0)
        links.push({ source: sid, target: `run:${w.activeRuns[0]}`, label: 'run' })
      else
        links.push({ source: sid, target: `worker:${w.workerId}`, label: 'active' })
    }
  }

  for (const part of partitions.value) {
    if (part.ownerWorkerId && !nodeMap.has(`worker:${part.ownerWorkerId}`)) {
      nodeMap.set(`worker:${part.ownerWorkerId}`, {
        id: `worker:${part.ownerWorkerId}`,
        name: part.ownerWorkerId,
        group: 'Worker',
        value: 12,
      })
    }
  }

  return {
    nodes: [
      ...nodeMap.values(),
    ],
    links,
  }
})

/** 复制扩容向导生成的 Worker 启动命令并弹出结果提示 */
async function copyOnboardCommand(): Promise<void> {
  const ok = await copyToClipboard(onboardCommand.value)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 触发立即 HRW 分片均衡，成功后提示迁移摘要并刷新拓扑 */
async function executeRebalance(): Promise<void> {
  if (!canManage.value || !ctx.hasExplicitRuntime || !ctx.runtimeCode || rebalanceSubmitting.value)
    return
  rebalanceSubmitting.value = true
  try {
    const resp = await mgCluster.rebalance({ runtimeCode: ctx.runtimeCode })
    // 兼容远端结果 JSON 的 camelCase 与 PascalCase 字段名
    const payload = isRecord(resp.data)
      ? resp.data
      : {}
    const rebalanced = pickNumber(payload, ['rebalancedCount', 'RebalancedCount'], 0) ?? 0
    const activeWorkers = pickNumber(payload, ['activeWorkerCount', 'ActiveWorkerCount'], clusterSummary.value.onlineNodes) ?? 0
    const partitionCount = pickNumber(payload, ['partitionCount', 'PartitionCount'], partitions.value.length) ?? 0
    toast.success(t('maguire.cluster.rebalance_done', {
      rebalanced,
      workers: activeWorkers,
      partitions: partitionCount,
    }))
    await fetchCluster()
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    rebalanceSubmitting.value = false
  }
}

/** 第一步：打开安全排空弹窗并先拉取排空影响预览 */
async function openDrainModal(worker: WorkerRow): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const seq = drainPreviewGuard.next()
  const activeRuntime = ctx.runtimeCode
  drainTargetWorker.value = worker
  typedWorkerName.value = ''
  drainReason.value = ''
  drainPreview.value = null
  drainPreviewRuntime.value = activeRuntime
  drainModalOpen.value = true
  drainPreviewLoading.value = true
  try {
    const resp = await mgCluster.drainPreview({
      runtimeCode: activeRuntime,
      workerId: worker.workerId,
      reason: 'pre-drain impact inspection',
    })
    if (!drainPreviewGuard.isLatest(seq))
      return
    drainPreview.value = resp
  }
  catch (error) {
    if (!drainPreviewGuard.isLatest(seq))
      return
    drainPreview.value = null
    toastLoadFailed(error)
  }
  finally {
    if (drainPreviewGuard.isLatest(seq))
      drainPreviewLoading.value = false
  }
}

/** 预览是否成功返回且严格匹配当前节点与运行域 */
const isDrainPreviewValid = computed(() => {
  const preview = drainPreview.value
  const target = drainTargetWorker.value
  if (!preview || !target || !ctx.hasExplicitRuntime)
    return false
  if (preview.errorMessage || preview.coverage === 'unreachable')
    return false
  return preview.workerId === target.workerId
    && preview.runtimeCode === ctx.runtimeCode
    && drainPreviewRuntime.value === ctx.runtimeCode
})

const drainNameMatched = computed(() =>
  drainTargetWorker.value !== null
  && typedWorkerName.value.trim() === drainTargetWorker.value.workerId,
)

const canConfirmDrain = computed(() =>
  !drainPreviewLoading.value
  && isDrainPreviewValid.value
  && drainNameMatched.value,
)

/** 第二步：仅在预览成功且节点名精确匹配后执行安全排空 */
async function executeDrain(): Promise<void> {
  if (!canConfirmDrain.value || !drainTargetWorker.value)
    return
  drainSubmitting.value = true
  try {
    await mgCluster.drain({
      runtimeCode: ctx.runtimeCode,
      workerId: drainTargetWorker.value.workerId,
      reason: drainReason.value.trim() || null,
    })
    toast.success(t('maguire.cluster.drain_success', { workerId: drainTargetWorker.value.workerId }))
    drainModalOpen.value = false
    await fetchCluster()
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    drainSubmitting.value = false
  }
}

const workerColumns = computed<XDataTableColumn<WorkerRow>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('span', { class: 'mg-mono' }, row.workerId),
      ...(row.isStale
        ? [
            renderTag(t('maguire.cluster.worker_stale_badge'), 'danger'),
          ]
        : []),
      ...(row.isTelemetryStale
        ? [
            renderTag(t('maguire.cluster.telemetry_stale'), 'warning'),
          ]
        : []),
    ]),
  },
  {
    key: 'zone',
    title: t('maguire.cluster.zone_badge'),
    width: 120,
    render: row => row.zone
      ? renderTag(row.zone, 'info')
      : '-',
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 108,
    render: row => renderTag(row.state, healthTone(row.state)),
  },
  {
    key: 'shards',
    title: t('maguire.cluster.partitions_count'),
    minWidth: 132,
    ellipsis: true,
    render: (row) => {
      const owned = partitionsByWorker.value[row.workerId] ?? []
      return h('span', {
        class: owned.length > 0
          ? 'mg-mono'
          : 'mg-muted-text',
      }, owned.length > 0
        ? owned.map(p => formatShardShortId(p.partitionId)).join(', ')
        : t('maguire.cluster.shard_unassigned'))
    },
  },
  {
    key: 'executing',
    title: t('maguire.runs.active_tasks'),
    width: 96,
    align: 'right',
  },
  {
    key: 'leasedPending',
    title: t('maguire.cluster.leased_pending'),
    width: 96,
    align: 'right',
  },
  {
    key: 'rssMb',
    title: t('maguire.cluster.rss_mb'),
    width: 172,
    render: row => formatMemorySummary(row),
  },
  {
    key: 'gcGen2',
    title: t('maguire.cluster.gc_gen2'),
    width: 92,
    align: 'right',
    render: row => row.gcGen2 !== null
      ? String(row.gcGen2)
      : '-',
  },
  {
    key: 'cpuPercent',
    title: t('maguire.cluster.cpu'),
    width: 92,
    render: row => row.cpuPercent !== null
      ? formatPercent(row.cpuPercent)
      : '-',
  },
  {
    key: 'diskPercent',
    title: t('maguire.cluster.disk'),
    width: 92,
    render: row => row.diskPercent !== null
      ? formatPercent(row.diskPercent)
      : '-',
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 120,
    fixed: 'right',
    render: row => canManage.value
      ? h(XhButton, {
          size: 'sm',
          variant: 'outline',
          tone: 'danger',
          disabled: !ctx.hasExplicitRuntime,
          onClick: () => openDrainModal(row),
        }, () => t('maguire.cluster.drain_btn'))
      : '-',
  },
])

const partitionColumns = computed<XDataTableColumn<PartitionRow>[]>(() => [
  {
    key: 'partitionId',
    title: 'Partition',
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.partitionId),
  },
  {
    key: 'ownerWorkerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.ownerWorkerId || t('maguire.cluster.shard_unassigned')),
  },
  {
    key: 'ownerEpoch',
    title: t('maguire.cluster.owner_epoch'),
    width: 112,
    align: 'right',
    render: row => row.ownerEpoch !== null
      ? String(row.ownerEpoch)
      : '-',
  },
  {
    key: 'phase',
    title: t('maguire.cluster.phase'),
    width: 128,
    render: row => renderTag(row.phase, statusTone(row.phase)),
  },
])

/** 拉取制品版本 × Worker 节点二维矩阵与漂移告警 */
async function fetchMatrix(): Promise<void> {
  if (!canReadPackages.value) {
    rawMatrix.value = null
    return
  }
  const seq = matrixGuard.next()
  matrixLoading.value = true
  try {
    const resp = await mgPackages.matrix({ runtimeCode: ctx.runtimeCode })
    if (!matrixGuard.isLatest(seq))
      return
    matrixCoverage.value = resp.coverage
    rawMatrix.value = resp.matrix ?? null
  }
  catch (error) {
    if (!matrixGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (matrixGuard.isLatest(seq))
      matrixLoading.value = false
  }
}

const matrixModel = computed(() => {
  const workerSet = new Set<string>()
  const rows: MatrixTableRow[] = []
  const drifts: DriftRow[] = []

  const versionRows = extractRecordList(rawMatrix.value, ['versions'])
  for (const ver of versionRows) {
    const packageId = pickString(ver, ['packageId', 'packageCode'], 'pkg')
    const version = pickString(ver, ['version'], 'unknown')
    const contentHash = pickString(ver, ['contentHash'], '')
    const authoritativeState = pickString(ver, ['authoritativeState', 'state'], 'Unknown')
    const isDefaultActive = pickBoolean(ver, ['isDefaultActive'], false)
    const loadedWorkerCount = pickNumber(ver, ['loadedWorkerCount'], 0) ?? 0
    const activeWorkerCount = pickNumber(ver, ['activeWorkerCount'], 0) ?? 0
    const failedWorkerCount = pickNumber(ver, ['failedWorkerCount'], 0) ?? 0
    const missingWorkerCount = pickNumber(ver, ['missingWorkerCount'], 0) ?? 0
    const label = `${packageId} - ${version}`

    const workerCells: Record<string, MatrixCellDetail> = {}

    const workerStates = extractRecordList(ver, ['workerStates'])
    for (const cell of workerStates) {
      const workerId = pickString(cell, ['workerId'], 'worker')
      const pluginState = pickString(cell, ['pluginState', 'state'], 'Unknown')
      const isStale = pickBoolean(cell, ['isStale'], false)
      const isTelemetryStale = pickBoolean(cell, ['isTelemetryStale'], false)
      const incarnation = pickString(cell, ['incarnation', 'loadIncarnation', 'alcIncarnation'], '')
      const sanitizedError = pickString(cell, ['sanitizedError', 'errorMessage', 'error'], '')
      const confirmedAtUtc = pickString(cell, ['confirmedAtUtc'], '')
      const kind = classifyMatrixCell(pluginState, isStale, isTelemetryStale, sanitizedError)
      workerSet.add(workerId)

      workerCells[workerId] = {
        workerId,
        pluginState,
        isStale,
        isTelemetryStale,
        incarnation,
        sanitizedError,
        confirmedAtUtc,
        kind,
      }

      const isFailed = FAILED_PLUGIN_STATES.has(pluginState.toLowerCase()) || pluginState.toLowerCase() === 'missing'
      if (isFailed || isStale || isTelemetryStale || sanitizedError) {
        drifts.push({
          key: `${workerId}:${label}`,
          workerId,
          packageVersion: label,
          authoritativeState,
          pluginState,
          isStale,
          isTelemetryStale,
          sanitizedError,
          confirmedAtUtc,
        })
      }
    }

    // 仅当默认激活、当前 Active 或存在活动任务 / 漂移 / 卸载报错时展示在主视图，其余历史/已排空旧版本收纳进历史开关
    const stateLower = authoritativeState.toLowerCase()
    const hasDriftOrError = Object.values(workerCells).some(
      cell => cell.kind === 'drift' || cell.kind === 'unload_failed',
    )
    const isHistorical = !isDefaultActive
      && stateLower !== 'active'
      && failedWorkerCount === 0
      && activeWorkerCount === 0
      && !hasDriftOrError

    rows.push({
      key: `${packageId}:${version}`,
      packageId,
      version,
      label,
      contentHash,
      authoritativeState,
      isDefaultActive,
      isHistorical,
      loadedWorkerCount,
      activeWorkerCount,
      failedWorkerCount,
      missingWorkerCount,
      workerCells,
    })
  }

  return {
    workers: [...workerSet],
    rows,
    drifts,
  }
})

/** 根据开关过滤历史已卸载版本，默认仅聚焦活跃 / 排空 / 异常 / 漂移版本 */
const visibleMatrixRows = computed(() =>
  showHistoryVersions.value
    ? matrixModel.value.rows
    : matrixModel.value.rows.filter(row => !row.isHistorical),
)

const hiddenHistoryCount = computed(() =>
  matrixModel.value.rows.filter(row => row.isHistorical).length,
)

/** 2D 矩阵表格列定义：行 = 制品包 + 版本 + 权威状态，列 = 各 Worker 节点 */
const matrixTableColumns = computed<XDataTableColumn<MatrixTableRow>[]>(() => {
  const base: XDataTableColumn<MatrixTableRow>[] = [
    {
      key: 'label',
      title: t('maguire.cluster.matrix_col_package_version'),
      minWidth: 240,
      fixed: 'left',
      render: row => h('div', { class: 'mg-cell-inline' }, [
        h('span', { class: 'mg-mono' }, row.label),
        ...(row.isDefaultActive
          ? [
              renderTag(t('maguire.packages.default_active'), 'success'),
            ]
          : []),
      ]),
    },
    {
      key: 'authoritativeState',
      title: t('maguire.packages.authoritative_state'),
      width: 128,
      render: row => renderTag(row.authoritativeState, statusTone(row.authoritativeState)),
    },
  ]

  const workerCols: XDataTableColumn<MatrixTableRow>[] = matrixModel.value.workers.map(workerId => ({
    key: `worker:${workerId}`,
    title: workerId,
    minWidth: 156,
    align: 'center' as const,
    render: (row) => {
      const display = matrixCellDisplay(row.workerCells[workerId])
      return h('div', {
        class: 'mg-matrix-cell',
        title: display.tooltip,
      }, [
        renderTag(display.label, display.tone),
      ])
    },
  }))

  return [
    ...base,
    ...workerCols,
  ]
})

const driftColumns = computed<XDataTableColumn<DriftRow>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'packageVersion',
    title: t('maguire.packages.deployed_version'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'authoritativeState',
    title: t('maguire.packages.authoritative_state'),
    width: 124,
    render: row => renderTag(row.authoritativeState, statusTone(row.authoritativeState)),
  },
  {
    key: 'pluginState',
    title: t('maguire.common.status'),
    width: 180,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      renderTag(row.pluginState, statusTone(row.pluginState)),
      ...(row.isStale
        ? [
            renderTag(t('maguire.packages.worker_stale'), 'warning'),
          ]
        : []),
      ...(row.isTelemetryStale
        ? [
            renderTag(t('maguire.packages.telemetry_stale'), 'warning'),
          ]
        : []),
    ]),
  },
  {
    key: 'sanitizedError',
    title: t('maguire.common.detail'),
    minWidth: 180,
    ellipsis: true,
  },
])

const activeLoading = computed(() => {
  if (activeTopTab.value === 'matrix')
    return matrixLoading.value
  if (activeTopTab.value === 'runtimes')
    return runtimesLoading.value
  return loading.value
})

watch(() => ctx.runtimeCode, () => {
  drainPreviewGuard.invalidate()
  drainModalOpen.value = false
  drainTargetWorker.value = null
  drainPreview.value = null
  drainPreviewRuntime.value = null
  selectedPartitionId.value = null
  rawMatrix.value = null
  void fetchCluster()
  if (activeTopTab.value === 'matrix' || canReadPackages.value)
    void fetchMatrix()
})

watch(() => ctx.refreshTick, () => {
  void fetchCluster()
  if (activeTopTab.value === 'matrix')
    void fetchMatrix()
})

watch(activeTopTab, (tab) => {
  if (tab === 'matrix' && rawMatrix.value === null && !matrixLoading.value)
    void fetchMatrix()
})

onMounted(() => {
  if (route.query.tab === 'matrix' && canReadPackages.value)
    activeTopTab.value = 'matrix'
  else if (route.query.tab === 'runtimes' && canReadRuntimes.value)
    activeTopTab.value = 'runtimes'
  void fetchCluster()
  if (canReadPackages.value && activeTopTab.value === 'matrix')
    void fetchMatrix()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.cluster.title')"
        :coverage="activeTopTab === 'matrix' ? matrixCoverage : (activeTopTab === 'runtimes' ? null : (topology?.coverage ?? null))"
        :show-range="false"
        :show-tenant="false"
        :loading="activeLoading"
      >
        <template v-if="canManage" #actions>
          <XhButton
            size="sm"
            variant="solid"
            @click="openOnboardModal"
          >
            <Icon icon="lucide:plus" width="14" height="14" />
            {{ t('maguire.cluster.onboard_btn') }}
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime && activeTopTab !== 'runtimes'" tone="warning" variant="subtle">
        <XhAlertIndicator>
          <Icon icon="lucide:triangle-alert" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhTabsRoot v-model:value="activeTopTab" variant="line">
        <XhTabsList>
          <XhTabsTrigger value="topology">
            {{ t('maguire.cluster.tab_topology') }}
          </XhTabsTrigger>
          <XhTabsTrigger v-if="canReadPackages" value="matrix">
            {{ t('maguire.cluster.tab_version_matrix') }}
          </XhTabsTrigger>
          <XhTabsTrigger v-if="canReadRuntimes" value="runtimes">
            {{ t('maguire.cluster.tab_runtimes') }}
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="topology" class="mg-tab-body">
          <!-- 页面职责定位说明 -->
          <XhAlertRoot tone="info" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:server" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.cluster.overview_banner') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <!-- 4 个核心集群状态 KPI 卡 -->
          <section class="mg-kpi-grid" :aria-label="t('maguire.cluster.tab_topology')">
            <div class="mg-tile">
              <div class="mg-tile-head">
                <span class="mg-tile__label">{{ t('maguire.cluster.kpi_online_nodes') }}</span>
                <Icon icon="lucide:server" width="15" height="15" class="mg-tile-icon" />
              </div>
              <span class="mg-tile__value">
                {{ clusterSummary.onlineNodes }} / {{ clusterSummary.totalNodes }}
                <span class="mg-tile-unit">Active</span>
              </span>
              <span
                class="mg-tile__meta"
                :class="{ 'is-warning': clusterSummary.drainingNodes > 0 || clusterSummary.staleNodes > 0 }"
              >
                {{
                  clusterSummary.drainingNodes > 0 || clusterSummary.staleNodes > 0
                    ? t('maguire.cluster.kpi_nodes_issues', { draining: clusterSummary.drainingNodes, stale: clusterSummary.staleNodes })
                    : t('maguire.cluster.kpi_nodes_all_healthy')
                }}
              </span>
            </div>

            <div class="mg-tile">
              <div class="mg-tile-head">
                <span class="mg-tile__label">{{ t('maguire.cluster.kpi_shards_health') }}</span>
                <Icon icon="lucide:layout-grid" width="15" height="15" class="mg-tile-icon" />
              </div>
              <span class="mg-tile__value">
                {{ clusterSummary.healthyShards }} / {{ clusterSummary.totalShards }}
                <span class="mg-tile-unit">Active</span>
              </span>
              <span
                class="mg-tile__meta"
                :class="{ 'is-warning': clusterSummary.issueShards > 0 }"
              >
                {{
                  clusterSummary.issueShards > 0
                    ? t('maguire.cluster.kpi_shards_issues', { count: clusterSummary.issueShards })
                    : t('maguire.cluster.kpi_shards_all_owned')
                }}
              </span>
            </div>

            <div class="mg-tile">
              <div class="mg-tile-head">
                <span class="mg-tile__label">{{ t('maguire.cluster.kpi_active_tasks') }}</span>
                <Icon icon="lucide:activity" width="15" height="15" class="mg-tile-icon" />
              </div>
              <span class="mg-tile__value">
                {{ clusterSummary.totalExecuting }}
              </span>
              <span class="mg-tile__meta">
                {{ t('maguire.cluster.kpi_active_tasks_meta', { pending: clusterSummary.totalPending, spiders: clusterSummary.activeSpiderCount }) }}
              </span>
            </div>

            <div class="mg-tile">
              <div class="mg-tile-head">
                <span class="mg-tile__label">{{ t('maguire.cluster.kpi_cluster_load') }}</span>
                <Icon icon="lucide:cpu" width="15" height="15" class="mg-tile-icon" />
              </div>
              <span class="mg-tile__value">
                {{ clusterSummary.avgCpuPercent !== null ? formatPercent(clusterSummary.avgCpuPercent) : '-' }}
                <span class="mg-tile-unit">
                  / {{ clusterSummary.totalRssMb !== null ? `${clusterSummary.totalRssMb.toFixed(0)} MB` : uncollectedLabel }}
                </span>
              </span>
              <span class="mg-tile__meta">
                {{
                  clusterSummary.totalChildRssMb !== null
                    ? t('maguire.cluster.kpi_cluster_load_child', { childRss: clusterSummary.totalChildRssMb.toFixed(0) })
                    : t('maguire.cluster.kpi_cluster_load_no_child')
                }}
              </span>
            </div>

            <div v-if="clusterCapabilities" class="mg-tile">
              <div class="mg-tile-head">
                <span class="mg-tile__label">{{ t('maguire.runtimes.js_sandbox_status') }}</span>
                <Icon icon="lucide:terminal" width="15" height="15" class="mg-tile-icon" />
              </div>
              <span class="mg-tile__value">
                <template v-if="clusterCapabilities.jsEnabled">
                  {{ clusterCapabilities.jsActive }} / {{ clusterCapabilities.jsMax }}
                  <span class="mg-tile-unit">slots (Host)</span>
                </template>
                <template v-else>
                  {{ t('maguire.common.disabled') }}
                </template>
              </span>
              <span class="mg-tile__meta">
                <template v-if="clusterCapabilities.jsEnabled">
                  {{ clusterCapabilities.jsTimeoutMs }} ms · {{ clusterCapabilities.jsMemoryMb }} MiB
                  · Playwright: {{ clusterCapabilities.pwAvailable ? 'OK' : 'Off' }}
                </template>
                <template v-else>
                  Playwright: {{ clusterCapabilities.pwAvailable ? 'OK' : 'Off' }}
                </template>
              </span>
            </div>
          </section>

          <!-- 主角 1：服务器 / Worker 节点实时运维卡片网格 -->
          <MaguirePageCard
            icon="lucide:server"
            :title="t('maguire.cluster.nodes_grid_title')"
            :subtitle="t('maguire.cluster.nodes_grid_desc')"
            :loading="loading"
            :empty="!workers.length"
            :empty-text="t('maguire.cluster.no_workers_hint')"
          >
            <template #extra>
              <div class="mg-pills">
                <XhTagRoot v-if="lastRefreshedAt" variant="outline" size="sm" tone="neutral">
                  <XhTagLabel class="mg-mono">
                    {{ t('maguire.cluster.host_last_updated', { time: lastRefreshedAt }) }}
                  </XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="outline" size="sm" tone="neutral">
                  <XhTagLabel class="mg-mono">
                    {{ t('maguire.cluster.host_sample_cycle', { sec: 10 }) }}
                  </XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="info">
                  <XhTagLabel>{{ t('maguire.cluster.workers_count') }}: {{ topology?.workerCount ?? workers.length }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="brand">
                  <XhTagLabel>{{ t('maguire.cluster.partitions_count') }}: {{ topology?.partitionCount ?? partitions.length }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </template>

            <!-- 大规模集群筛选与视图切换工具栏 -->
            <div class="mg-worker-toolbar">
              <div class="mg-worker-toolbar__filters">
                <div class="mg-worker-filter mg-worker-filter--search">
                  <XInput
                    v-model:value="workerSearch"
                    clearable
                    :placeholder="t('maguire.cluster.filter_search_placeholder')"
                  />
                </div>
                <div class="mg-worker-filter">
                  <XSelect
                    v-model:value="workerZoneFilter"
                    :options="zoneFilterOptions"
                    :aria-label="t('maguire.cluster.zone_badge')"
                  />
                </div>
                <div class="mg-worker-filter">
                  <XSelect
                    v-model:value="workerStateFilter"
                    :options="stateFilterOptions"
                    :aria-label="t('maguire.common.status')"
                  />
                </div>
              </div>
              <XSegmented
                :value="workerViewMode"
                :options="workerViewModeOptions"
                @update:value="onWorkerViewModeChange"
              />
            </div>

            <div v-if="!filteredWorkers.length" class="mg-empty-hint">
              {{ t('maguire.common.empty_hint') }}
            </div>

            <template v-else-if="workerViewMode === 'cards'">
              <div class="mg-worker-grid">
                <article
                  v-for="worker in filteredWorkers"
                  :key="worker.workerId"
                  class="mg-worker-card"
                  :class="{
                    'is-highlighted': highlightedWorkerId === worker.workerId,
                    'is-draining': isWorkerDraining(worker),
                    'is-stale': isWorkerOfflineOrStale(worker),
                  }"
                >
                  <header class="mg-worker-card__header">
                    <div class="mg-worker-card__identity">
                      <div class="mg-worker-card__title-row">
                        <Icon icon="lucide:hard-drive" width="16" height="16" class="mg-worker-card__icon" />
                        <span class="mg-worker-card__id mg-mono">{{ worker.workerId }}</span>
                      </div>
                      <div class="mg-worker-card__tags">
                        <XhTagRoot size="sm" variant="subtle" :tone="hostStatusTone(worker)">
                          <XhTagLabel>{{ formatHostActivityLabel(worker) }}</XhTagLabel>
                        </XhTagRoot>
                        <XhTagRoot
                          size="sm"
                          variant="subtle"
                          :tone="worker.hostRole?.toLowerCase() === 'all' || worker.hostRole?.toLowerCase() === 'coordinator' ? 'brand' : 'neutral'"
                        >
                          <XhTagLabel>
                            {{ formatHostRoleLabel(worker.hostRole) }}
                          </XhTagLabel>
                        </XhTagRoot>
                        <XhTagRoot v-if="worker.zone" size="sm" variant="outline" tone="info">
                          <XhTagLabel class="mg-mono">
                            {{ worker.zone }}
                          </XhTagLabel>
                        </XhTagRoot>
                        <XhTagRoot v-if="worker.isStale" size="sm" variant="subtle" tone="danger">
                          <XhTagLabel>{{ t('maguire.cluster.worker_stale_badge') }}</XhTagLabel>
                        </XhTagRoot>
                        <XhTagRoot v-if="worker.isTelemetryStale" size="sm" variant="subtle" tone="warning">
                          <XhTagLabel>{{ t('maguire.cluster.telemetry_stale') }}</XhTagLabel>
                        </XhTagRoot>
                      </div>
                    </div>

                    <XhButton
                      v-if="canManage"
                      size="sm"
                      variant="outline"
                      tone="danger"
                      :disabled="!ctx.hasExplicitRuntime"
                      @click="openDrainModal(worker)"
                    >
                      {{ t('maguire.cluster.drain_btn') }}
                    </XhButton>
                  </header>

                  <!-- 4 项核心实时指标 -->
                  <div class="mg-worker-metrics">
                    <div class="mg-worker-metric">
                      <span class="mg-worker-metric__label">{{ t('maguire.cluster.metric_cpu') }}</span>
                      <span class="mg-worker-metric__value">
                        {{ worker.cpuPercent !== null ? formatPercent(worker.cpuPercent) : '-' }}
                      </span>
                      <div v-if="worker.cpuPercent !== null" class="mg-progress-track">
                        <div
                          class="mg-progress-fill"
                          :class="`is-${cpuBarTone(worker.cpuPercent)}`"
                          :style="{ inlineSize: `${clampPercent(worker.cpuPercent)}%` }"
                        />
                      </div>
                    </div>

                    <div class="mg-worker-metric">
                      <span class="mg-worker-metric__label">{{ t('maguire.cluster.metric_rss') }}</span>
                      <span class="mg-worker-metric__value">{{ formatMemorySummary(worker) }}</span>
                      <span v-if="worker.gcHeapMb !== null" class="mg-worker-metric__sub">
                        {{ t('maguire.cluster.metric_gc_heap', { mb: worker.gcHeapMb.toFixed(0) }) }}
                      </span>
                    </div>

                    <div class="mg-worker-metric">
                      <span class="mg-worker-metric__label">{{ t('maguire.cluster.metric_tasks') }}</span>
                      <span class="mg-worker-metric__value">
                        {{ worker.executing }} / {{ worker.leasedPending }}
                      </span>
                      <span class="mg-worker-metric__sub">
                        {{
                          t('maguire.cluster.metric_slots', {
                            http: worker.httpInUse !== null ? worker.httpInUse : '-',
                            browser: worker.browserSlotsInUse !== null ? worker.browserSlotsInUse : '-',
                          })
                        }}
                      </span>
                    </div>

                    <div class="mg-worker-metric">
                      <span class="mg-worker-metric__label">{{ t('maguire.cluster.metric_shards_heartbeat') }}</span>
                      <span class="mg-worker-metric__value mg-worker-metric__value--sm">
                        {{ workerOwnedShardsText(worker.workerId) }}
                      </span>
                      <span class="mg-worker-metric__sub mg-mono" :title="buildWorkerTimestampTitle(worker)">
                        {{ t('maguire.cluster.host_ts_heartbeat') }} {{ formatHeartbeatAge(worker.lastSeenUtc) }} · {{ t('maguire.cluster.host_ts_process') }} {{ formatClockTime(worker.processSampledAtUtc) }}
                      </span>
                    </div>
                  </div>

                  <!-- Host 内部：进站队列 → 临时 Worker 舱片栈（按 Spider 同色贯通） -->
                  <HostSlotStack
                    :concurrency="worker.workerConcurrency"
                    :leased-pending="worker.leasedPending"
                    :executing="worker.executing"
                    :activities="worker.activitySlices"
                    :is-stale="worker.isStale || worker.isTelemetryStale"
                  />

                  <!-- 底部：活跃 Spider 胶囊或空闲待命提示 -->
                  <footer class="mg-worker-card__footer">
                    <template v-if="worker.activeSpiders.length > 0">
                      <span class="mg-section-label">{{ t('maguire.cluster.worker_active_spiders') }}</span>
                      <div class="mg-pills">
                        <span
                          v-for="spiderId in worker.activeSpiders"
                          :key="spiderId"
                          class="mg-spider-chip mg-mono"
                          :style="{
                            backgroundColor: resolveSpiderPalette(spiderId).bg,
                            borderColor: resolveSpiderPalette(spiderId).border,
                            color: resolveSpiderPalette(spiderId).color,
                          }"
                        >
                          <i class="mg-spider-dot" :style="{ backgroundColor: resolveSpiderPalette(spiderId).color }" />
                          {{ spiderId }}
                        </span>
                      </div>
                    </template>
                    <span v-else class="mg-worker-idle">
                      <Icon icon="lucide:check-circle-2" width="14" height="14" class="mg-worker-idle__icon" />
                      {{ t('maguire.cluster.worker_idle_loaded', { count: worker.loadedPluginCount }) }}
                    </span>
                  </footer>
                </article>
              </div>

              <!-- 紧凑可展开的节点遥测明细表 -->
              <XhCollapsibleRoot v-model:open="telemetryTableOpen" class="mg-collapsible-section">
                <XhCollapsibleTrigger as-child>
                  <XhButton size="sm" variant="ghost" type="button" class="mg-collapsible-trigger">
                    <Icon :icon="telemetryTableOpen ? 'lucide:chevron-up' : 'lucide:chevron-down'" width="15" height="15" />
                    {{
                      telemetryTableOpen
                        ? t('maguire.cluster.telemetry_table_toggle_hide')
                        : t('maguire.cluster.telemetry_table_toggle_show')
                    }}
                  </XhButton>
                </XhCollapsibleTrigger>
                <XhCollapsibleContent class="mg-collapsible-body">
                  <XDataTable
                    :columns="workerColumns"
                    :data="filteredWorkers"
                    row-key="workerId"
                    :loading="loading"
                  />
                </XhCollapsibleContent>
              </XhCollapsibleRoot>
            </template>

            <!-- 高密度节点列表视图（10–50+ 台服务器一屏尽览） -->
            <XDataTable
              v-else
              :columns="workerColumns"
              :data="filteredWorkers"
              row-key="workerId"
              :loading="loading"
            />
          </MaguirePageCard>

          <!-- 主角 2：直观的 HRW 分片归属卡片矩阵 -->
          <MaguirePageCard
            icon="lucide:layout-grid"
            :title="t('maguire.cluster.viz_partition_title')"
            :subtitle="t('maguire.cluster.viz_partition_desc')"
            :loading="loading"
            :empty="!partitions.length"
            :empty-text="t('maguire.cluster.no_shards_hint')"
          >
            <template v-if="selectedPartitionId || canManage" #extra>
              <div class="mg-pills">
                <XhButton
                  v-if="selectedPartitionId"
                  size="sm"
                  variant="outline"
                  @click="selectedPartitionId = null"
                >
                  <Icon icon="lucide:x" width="14" height="14" />
                  {{ t('maguire.cluster.filter_shard_active', { id: formatShardShortId(selectedPartitionId) }) }}
                </XhButton>
                <XhButton
                  v-if="canManage"
                  size="sm"
                  variant="outline"
                  :disabled="!ctx.hasExplicitRuntime || rebalanceSubmitting"
                  :loading="rebalanceSubmitting"
                  @click="executeRebalance"
                >
                  <Icon icon="lucide:scale" width="14" height="14" />
                  {{ t('maguire.cluster.rebalance_btn') }}
                </XhButton>
              </div>
            </template>

            <!-- 各节点分片承接占比条（直观展示跨机队列均衡度） -->
            <div v-if="shardBalanceRows.length" class="mg-shard-balance">
              <span class="mg-section-label">{{ t('maguire.cluster.shard_balance_title') }}</span>
              <div class="mg-shard-balance__grid">
                <div
                  v-for="row in shardBalanceRows"
                  :key="row.workerId"
                  class="mg-shard-balance__row"
                >
                  <div class="mg-shard-balance__head">
                    <span class="mg-shard-balance__worker mg-mono">
                      {{ row.workerId }}<template v-if="row.zone"> ({{ row.zone }})</template>
                    </span>
                    <span class="mg-shard-balance__count">
                      {{ t('maguire.cluster.shard_count_badge', { count: row.count, pct: row.pct }) }}
                    </span>
                  </div>
                  <div class="mg-progress-track">
                    <div
                      class="mg-progress-fill"
                      :style="{ inlineSize: `${clampPercent(row.pct)}%` }"
                    />
                  </div>
                </div>
              </div>
            </div>

            <div class="mg-shard-grid">
              <button
                v-for="part in partitions"
                :key="part.partitionId"
                type="button"
                class="mg-shard-card"
                :class="{
                  'is-selected': selectedPartitionId === part.partitionId,
                  'is-unassigned': !part.ownerWorkerId,
                }"
                @click="togglePartitionSelection(part.partitionId)"
              >
                <div class="mg-shard-card__head">
                  <span class="mg-shard-card__title">
                    {{ t('maguire.cluster.shard_card_label', { id: formatShardShortId(part.partitionId) }) }}
                  </span>
                  <XhTagRoot size="sm" variant="subtle" :tone="statusTone(part.phase)">
                    <XhTagLabel>{{ part.phase }}</XhTagLabel>
                  </XhTagRoot>
                </div>

                <div class="mg-shard-card__owner mg-mono">
                  {{ part.ownerWorkerId || t('maguire.cluster.shard_unassigned') }}
                </div>

                <div class="mg-shard-card__meta">
                  <span class="mg-mono">{{ part.partitionId }}</span>
                  <span>{{ part.ownerEpoch !== null ? t('maguire.cluster.shard_epoch_label', { epoch: part.ownerEpoch }) : '-' }}</span>
                </div>
              </button>
            </div>

            <XhCollapsibleRoot v-model:open="shardTableOpen" class="mg-collapsible-section">
              <XhCollapsibleTrigger as-child>
                <XhButton size="sm" variant="ghost" type="button" class="mg-collapsible-trigger">
                  <Icon :icon="shardTableOpen ? 'lucide:chevron-up' : 'lucide:chevron-down'" width="15" height="15" />
                  {{
                    shardTableOpen
                      ? t('maguire.cluster.shard_table_toggle_hide')
                      : t('maguire.cluster.shard_table_toggle_show')
                  }}
                </XhButton>
              </XhCollapsibleTrigger>
              <XhCollapsibleContent class="mg-collapsible-body">
                <XDataTable
                  :columns="partitionColumns"
                  :data="partitions"
                  row-key="partitionId"
                />
              </XhCollapsibleContent>
            </XhCollapsibleRoot>
          </MaguirePageCard>

          <!-- 条件展示：仅在有活跃采集任务连线时渲染力导向图，空闲时展示清爽单行提示 -->
          <MaguirePageCard
            icon="lucide:network"
            :title="t('maguire.cluster.viz_topology_title')"
            :subtitle="t('maguire.cluster.viz_topology_desc')"
            :loading="loading"
          >
            <div v-if="graphModel.links.length > 0" class="mg-graph-box">
              <XhGraphChartRoot
                :nodes="graphModel.nodes"
                :links="graphModel.links"
                layout="force"
                directed
                draggable-nodes
                zoom
                :locale="locale"
                :aria-label="t('maguire.cluster.viz_topology_title')"
              />
            </div>
            <div v-else class="mg-graph-idle">
              <Icon icon="lucide:git-branch" width="16" height="16" class="mg-graph-idle__icon" />
              <span>{{ t('maguire.cluster.graph_idle_hint') }}</span>
            </div>
          </MaguirePageCard>
        </XhTabsContent>

        <XhTabsContent value="matrix" class="mg-tab-body">
          <template v-if="canReadPackages">
            <!-- 单行架构说明：共享 NAS 下仍需逐节点校验 ALC 内存加载态 -->
            <XhAlertRoot tone="info" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:info" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>{{ t('maguire.cluster.matrix_hint') }}</XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <MaguirePageCard
              icon="lucide:table-2"
              :title="t('maguire.packages.viz_matrix_title')"
              :subtitle="t('maguire.packages.viz_matrix_desc')"
              :loading="matrixLoading"
              :empty="!matrixModel.rows.length"
            >
              <template #extra>
                <div class="mg-toolbar">
                  <label class="mg-history-toggle">
                    <XhSwitch v-model:checked="showHistoryVersions" />
                    <span class="mg-section-label">
                      {{ t('maguire.cluster.matrix_show_history') }}
                      ({{ hiddenHistoryCount }})
                    </span>
                  </label>
                  <XhTagRoot variant="subtle" size="sm" tone="neutral">
                    <XhTagLabel>{{ visibleMatrixRows.length }} / {{ matrixModel.rows.length }}</XhTagLabel>
                  </XhTagRoot>
                </div>
              </template>

              <div class="mg-legend-row">
                <XhTagRoot variant="subtle" size="sm" tone="success">
                  <XhTagLabel>{{ t('maguire.cluster.matrix_cell_loaded') }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="warning">
                  <XhTagLabel>{{ t('maguire.cluster.matrix_cell_draining') }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="danger">
                  <XhTagLabel>{{ t('maguire.cluster.matrix_cell_drift') }} / {{ t('maguire.cluster.matrix_cell_unload_failed') }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="neutral">
                  <XhTagLabel>{{ t('maguire.cluster.matrix_cell_unloaded') }}</XhTagLabel>
                </XhTagRoot>
              </div>

              <div v-if="!visibleMatrixRows.length && hiddenHistoryCount > 0" class="mg-empty-hint">
                {{ t('maguire.cluster.matrix_no_active_rows') }}
              </div>
              <XDataTable
                v-else
                :columns="matrixTableColumns"
                :data="visibleMatrixRows"
                row-key="key"
                :loading="matrixLoading"
              />
            </MaguirePageCard>

            <MaguirePageCard
              v-if="matrixModel.drifts.length"
              icon="lucide:alert-octagon"
              :title="t('maguire.packages.drift_title')"
              :subtitle="t('maguire.packages.drift_desc')"
              :loading="matrixLoading"
            >
              <XDataTable
                :columns="driftColumns"
                :data="matrixModel.drifts"
                row-key="key"
                :loading="matrixLoading"
              />
            </MaguirePageCard>
          </template>
        </XhTabsContent>

        <XhTabsContent value="runtimes" class="mg-tab-body mg-embedded-panel">
          <RuntimesPanel v-if="canReadRuntimes && activeTopTab === 'runtimes'" v-model:loading="runtimesLoading" />
        </XhTabsContent>
      </XhTabsRoot>
    </div>

    <!-- 安全排空预览 + 键入节点名确认护栏弹窗 -->
    <XEditModal
      v-model:show="drainModalOpen"
      :title="t('maguire.cluster.drain_modal_title')"
      :loading="drainSubmitting"
      :save-disabled="!canConfirmDrain"
      :save-text="t('maguire.cluster.confirm_drain_action')"
      save-tone="danger"
      :width="660"
      @save="executeDrain"
    >
      <div class="mg-drain-stack xh-loading-stage" :class="{ 'is-loading': drainPreviewLoading }">
        <div class="xh-loading-stage__veil">
          <XhSpinner />
        </div>

        <XhAlertRoot tone="danger" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:triangle-alert" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>
              {{ t('maguire.cluster.drain_warning', { workerId: drainTargetWorker?.workerId ?? '' }) }}
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhAlertRoot v-if="!drainPreviewLoading && !isDrainPreviewValid" tone="warning" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:shield-alert" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>{{ t('maguire.cluster.drain_preview_required') }}</XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <div v-if="drainPreview" class="mg-preview-box">
          <span class="mg-section-label">{{ t('maguire.cluster.drain_preview_heading') }} ({{ drainPreview.coverage }})</span>
          <XJsonBlock :raw="toPrettyJson({ activity: drainPreview.activity, partitions: drainPreview.partitions })" :default-expanded-depth="2" max-height="14rem" />
        </div>

        <XhFieldRoot required>
          <XFieldLabel>{{ t('maguire.cluster.type_worker_name_label') }}</XFieldLabel>
          <XhFieldControl>
            <XInput
              v-model:value="typedWorkerName"
              clearable
              :placeholder="drainTargetWorker?.workerId"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.cluster.drain_reason_label') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="drainReason" clearable :placeholder="t('maguire.cluster.drain_reason_placeholder')" />
          </XhFieldControl>
        </XhFieldRoot>
      </div>
    </XEditModal>

    <!-- 接入新采集节点（横向扩容向导）弹窗 -->
    <XhDialogRoot v-model:open="onboardModalOpen">
      <XhDialogContent class="mg-onboard-dialog">
        <XhDialogHeader>
          <XhDialogTitle>{{ t('maguire.cluster.onboard_title') }}</XhDialogTitle>
        </XhDialogHeader>
        <XhDialogBody class="mg-onboard-stack">
          <XhAlertRoot tone="info" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:server-cog" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.cluster.onboard_banner') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <div class="mg-onboard-steps">
            <XhTagRoot size="sm" variant="subtle" tone="info">
              <XhTagLabel>{{ t('maguire.cluster.onboard_step1') }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot size="sm" variant="subtle" tone="brand">
              <XhTagLabel>{{ t('maguire.cluster.onboard_step2') }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot size="sm" variant="subtle" tone="success">
              <XhTagLabel>{{ t('maguire.cluster.onboard_step3') }}</XhTagLabel>
            </XhTagRoot>
          </div>

          <div class="mg-onboard-form">
            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.cluster.onboard_worker_id') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="onboardWorkerId" clearable placeholder="worker-node-03" />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.cluster.onboard_zone') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="onboardZone" clearable placeholder="cn-east" />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.cluster.onboard_concurrency') }}</XFieldLabel>
              <XhFieldControl>
                <XNumberInput
                  v-model:value="onboardConcurrency"
                  :min="1"
                  :max="512"
                  :precision="0"
                />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.cluster.onboard_grpc_url') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="onboardGrpcUrl" clearable placeholder="http://127.0.0.1:5203" />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot class="mg-onboard-field-full">
              <XFieldLabel>{{ t('maguire.cluster.onboard_pg_conn') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="onboardPgConn" clearable />
              </XhFieldControl>
            </XhFieldRoot>
          </div>

          <div class="mg-onboard-mode-row">
            <span class="mg-section-label">{{ t('maguire.cluster.onboard_cmd_label') }}</span>
            <XSegmented v-model:value="onboardMode" :options="onboardModeOptions" />
          </div>

          <pre class="mg-onboard-pre mg-mono"><code>{{ onboardCommand }}</code></pre>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton size="sm" variant="solid" @click="copyOnboardCommand">
            <Icon icon="lucide:copy" width="14" height="14" />
            {{ t('maguire.cluster.onboard_copy_btn') }}
          </XhButton>
          <XhButton size="sm" variant="outline" @click="onboardModalOpen = false">
            {{ t('maguire.results.close') }}
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>
  </XPageShell>
</template>

<style scoped>
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}

.mg-tile-head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-tile-icon {
  flex-shrink: 0;
  color: var(--xh-fg-brand);
}

.mg-tile-unit {
  font-size: var(--xh-font-size-xs);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

.mg-tile__meta.is-warning {
  color: var(--xh-fg-warning);
}

.mg-pills,
.mg-legend-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-worker-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-worker-toolbar__filters {
  display: flex;
  flex: 1;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-worker-filter {
  inline-size: 10rem;
}

.mg-worker-filter--search {
  inline-size: 15rem;
}

.mg-empty-hint {
  padding: var(--xh-space-4);
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
  text-align: center;
  background-color: var(--xh-bg-subtle);
  border: 1px dashed var(--xh-border-default);
  border-radius: var(--xh-shape-inset);
}

.mg-shard-balance {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-shard-balance__grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(17rem, 1fr));
  gap: var(--xh-space-2) var(--xh-space-4);
  max-block-size: 14rem;
  overflow-y: auto;
}

.mg-shard-balance__row {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}

.mg-shard-balance__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  font-size: var(--xh-text-caption-size);
}

.mg-shard-balance__worker {
  overflow: hidden;
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-shard-balance__count {
  flex-shrink: 0;
  color: var(--xh-fg-muted);
}

.mg-worker-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(22rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-worker-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  min-inline-size: 0;
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.mg-worker-card:hover {
  border-color: var(--xh-border-strong);
}

.mg-worker-card.is-highlighted {
  background-color: var(--xh-bg-brand-subtle);
  border-color: var(--xh-fg-brand);
}

.mg-worker-card.is-draining {
  border-color: var(--xh-fg-warning);
}

.mg-worker-card.is-stale {
  border-color: var(--xh-fg-danger);
}

.mg-worker-card__header {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: flex-start;
  justify-content: space-between;
}

.mg-worker-card__identity {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
}

.mg-worker-card__title-row {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-worker-card__icon {
  flex-shrink: 0;
  color: var(--xh-fg-brand);
}

.mg-worker-card__id {
  overflow: hidden;
  font-size: var(--xh-font-size-md);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-worker-card__tags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-worker-metrics {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-2);
}

.mg-worker-metric {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-worker-metric__label {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-worker-metric__value {
  overflow: hidden;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-worker-metric__value--sm {
  font-size: var(--xh-font-size-xs);
  white-space: normal;
  word-break: break-word;
}

.mg-worker-metric__sub {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-progress-track {
  inline-size: 100%;
  block-size: 0.25rem;
  overflow: hidden;
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-radius-full);
}

.mg-progress-fill {
  block-size: 100%;
  background-color: var(--xh-fg-brand);
  border-radius: var(--xh-radius-full);
  transition: inline-size 0.2s ease;
}

.mg-progress-fill.is-warning {
  background-color: var(--xh-fg-warning);
}

.mg-progress-fill.is-danger {
  background-color: var(--xh-fg-danger);
}

.mg-worker-card__footer {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  padding-block-start: var(--xh-space-2);
  border-block-start: 1px solid var(--xh-border-subtle);
}

.mg-worker-idle {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-worker-idle__icon {
  flex-shrink: 0;
  color: var(--xh-fg-success);
}

.mg-shard-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(12.5rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-shard-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
  padding: var(--xh-space-3);
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.mg-shard-card:hover {
  background-color: var(--xh-bg-subtle-hover);
  border-color: var(--xh-border-strong);
}

.mg-shard-card.is-selected {
  background-color: var(--xh-bg-brand-subtle);
  border-color: var(--xh-fg-brand);
}

.mg-shard-card.is-unassigned {
  border-color: var(--xh-fg-warning);
}

.mg-shard-card__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-shard-card__title {
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-shard-card__owner {
  overflow: hidden;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-brand);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-shard-card__meta {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-collapsible-section {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding-block-start: var(--xh-space-2);
  border-block-start: 1px solid var(--xh-border-subtle);
}

.mg-collapsible-trigger {
  align-self: flex-start;
  color: var(--xh-fg-muted);
}

.mg-collapsible-body {
  min-inline-size: 0;
}

.mg-history-toggle {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  cursor: pointer;
}

.mg-graph-box {
  min-block-size: 22rem;
}

.mg-graph-idle {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  padding: var(--xh-space-2) var(--xh-space-3);
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-subtle);
  border: 1px dashed var(--xh-border-default);
  border-radius: var(--xh-shape-inset);
}

.mg-graph-idle__icon {
  flex-shrink: 0;
  color: var(--xh-fg-info);
}

.mg-embedded-panel {
  min-block-size: 46rem;
}

.mg-drain-stack,
.mg-preview-box,
.mg-onboard-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
}

.mg-onboard-dialog {
  inline-size: min(44rem, 92vw);
  max-inline-size: 46rem;
}

.mg-onboard-steps {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-onboard-form {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-3);
  align-items: end;
}

.mg-onboard-field-full {
  grid-column: 1 / -1;
}

.mg-onboard-mode-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-onboard-pre {
  padding: var(--xh-space-3);
  margin: 0;
  overflow-x: auto;
  font-size: var(--xh-font-size-xs);
  line-height: 1.55;
  color: var(--xh-fg-default);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-section-label {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

:deep(.mg-muted-text) {
  color: var(--xh-fg-muted);
}

:deep(.mg-matrix-cell) {
  display: inline-flex;
  justify-content: center;
  align-items: center;
  cursor: help;
}

:deep(.mg-cell-inline) {
  display: inline-flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-spider-chip {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  padding: 0 var(--xh-space-2);
  font-size: var(--xh-font-size-xs);
  line-height: 1.6;
  border: 1px solid;
  border-radius: var(--xh-shape-pill);
}

.mg-spider-dot {
  display: block;
  inline-size: 0.4375rem;
  block-size: 0.4375rem;
  border-radius: var(--xh-shape-pill);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}

@media (max-width: 48rem) {
  .mg-worker-metrics,
  .mg-onboard-form {
    grid-template-columns: minmax(0, 1fr);
  }

  .mg-worker-filter,
  .mg-worker-filter--search {
    inline-size: 100%;
  }
}
</style>
