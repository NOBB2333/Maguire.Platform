<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { GraphLinkDatum, GraphNodeDatum, HeatmapValue } from '@xihan-ui/headless'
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
  XhFieldControl,
  XhFieldRoot,
  XhGraphChartRoot,
  XhHeatmapRoot,
  XhSpinner,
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
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XPageShell } from '~/components'
import { toast, toastLoadFailed } from '~/composables'
import { mgCluster, mgPackages } from '~/contracts'
import { useAuthStore } from '~/stores'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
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
import { useMaguireContext } from '../../composables/useMaguireContext'

type TopologyResp = ResponseOf<'mg-cluster.topology'>
type DrainPreviewResp = ResponseOf<'mg-cluster.drain-preview'>

interface WorkerRow {
  workerId: string
  state: string
  rssMb: number | null
  childRssMb: number | null
  gcGen2: number | null
  cpuPercent: number | null
  diskPercent: number | null
  executing: number
  leasedPending: number
  isTelemetryStale: boolean
  activeSpiders: string[]
  activeRuns: string[]
}

interface PartitionRow {
  partitionId: string
  ownerWorkerId: string
  ownerEpoch: number | null
  phase: string
}

interface MatrixVersionSummary {
  key: string
  packageId: string
  version: string
  contentHash: string
  authoritativeState: string
  isDefaultActive: boolean
  loadedWorkerCount: number
  activeWorkerCount: number
  failedWorkerCount: number
  missingWorkerCount: number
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

const { t, locale } = useI18n()
const route = useRoute()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()
const matrixGuard = createRequestGuard()
const drainPreviewGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-cluster.manage'))
const canReadPackages = computed(() => auth.can('maguire.mg-packages.read'))

const activeTopTab = ref<'topology' | 'matrix'>('topology')
const loading = ref(false)
const matrixLoading = ref(false)
const matrixCoverage = ref<string | null>(null)
const rawMatrix = ref<unknown>(null)
const topology = ref<TopologyResp | null>(null)
const workers = ref<WorkerRow[]>([])
const partitions = ref<PartitionRow[]>([])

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

/** 从卷采样计算磁盘使用率百分比 */
function volumeUsagePercent(volumeSample: JsonRecord | null): number | null {
  const direct = pickNumber(volumeSample, ['usedPercent', 'usagePercent', 'diskPercent'], null)
  if (direct !== null)
    return direct
  const totalBytes = pickNumber(volumeSample, ['totalBytes', 'capacityBytes'], null)
  const freeBytes = pickNumber(volumeSample, ['availableBytes', 'freeBytes'], null)
  if (totalBytes !== null && totalBytes > 0 && freeBytes !== null)
    return ((totalBytes - freeBytes) / totalBytes) * 100
  return null
}

/** 将分区阶段映射为热力图离散等级 */
function partitionPhaseLevel(phase: string): number {
  const normalized = phase.toLowerCase()
  if (normalized === 'active' || normalized === 'ready' || normalized === 'owned')
    return 3
  if (normalized.includes('drain') || normalized.includes('handoff') || normalized.includes('recover') || normalized.includes('rebalanc'))
    return 2
  return 1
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
      const spiders = new Set<string>()
      const runs = new Set<string>()
      for (const act of activityRows) {
        const sid = pickString(act, ['spiderId'], '')
        const rid = pickString(act, ['runId'], '')
        if (sid)
          spiders.add(sid)
        if (rid)
          runs.add(rid)
      }

      const rssMb = bytesToMb(
        pickNumber(processSample, ['workingSetBytes', 'rssBytes', 'cgroupMemoryBytes'], null)
        ?? pickNumber(activity, ['cgroupMemoryBytes'], null),
      ) ?? pickNumber(item, ['rssMb', 'memoryMb'], null)

      const childRssMb = bytesToMb(
        pickNumber(activity, ['childProcessTreeRssBytes'], null)
        ?? pickNumber(processSample, ['childProcessTreeRssBytes'], null),
      ) ?? pickNumber(item, ['childRssMb'], null)

      const cpuPercent = pickNumber(processSample, ['cpuPercent', 'cpuUtilizationPercent'], null)
        ?? pickNumber(item, ['cpuPercent'], null)
      const gcGen2 = pickNumber(processSample, ['gen2CollectionCount', 'gcGen2Count', 'gcGen2'], null)
        ?? pickNumber(item, ['gcGen2Count', 'gcGen2'], null)
      const diskPercent = volumeUsagePercent(volumeSample) ?? pickNumber(item, ['diskPercent'], null)

      return {
        workerId,
        state: pickString(activity ?? item, ['state', 'status', 'healthState'], 'Unknown'),
        rssMb,
        childRssMb,
        gcGen2,
        cpuPercent,
        diskPercent,
        executing: pickNumber(activity, ['totalExecuting'], pickNumber(item, ['activeTasks', 'executing'], 0)) ?? 0,
        leasedPending: pickNumber(activity, ['totalLeasedPending'], 0) ?? 0,
        isTelemetryStale: pickBoolean(activity, ['isTelemetryStale'], pickBoolean(item, ['isTelemetryStale'], false)),
        activeSpiders: [...spiders],
        activeRuns: [...runs],
      }
    })

    partitions.value = extractRecordList(resp.partitions, ['items', 'partitions', 'data']).map((part, idx) => ({
      partitionId: pickString(part, ['partitionId', 'shardId', 'id'], `p-${idx}`),
      ownerWorkerId: pickString(part, ['ownerWorkerId', 'workerId', 'owner'], ''),
      ownerEpoch: pickNumber(part, ['ownerEpoch', 'epoch'], null),
      phase: pickString(part, ['phase', 'state'], 'Unknown'),
    }))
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

/** HRW 真实分区矩阵（Worker × PartitionId，颜色编码 phase 阶段，无伪造 load 或 spiderId） */
const partitionMatrix = computed(() => {
  const workerSet = new Set<string>(workers.value.map(w => w.workerId))
  const partSet = new Set<string>()
  const cells: HeatmapValue[] = []

  for (const part of partitions.value) {
    if (!part.ownerWorkerId || !part.partitionId)
      continue
    workerSet.add(part.ownerWorkerId)
    partSet.add(part.partitionId)
    cells.push({
      row: part.ownerWorkerId,
      column: part.partitionId,
      value: partitionPhaseLevel(part.phase),
    })
  }

  return {
    rows: [...workerSet],
    columns: [...partSet],
    cells,
  }
})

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

const uncollectedLabel = computed(() => t('maguire.common.uncollected'))

const workerColumns = computed<XDataTableColumn<WorkerRow>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('span', { class: 'mg-mono' }, row.workerId),
      ...(row.isTelemetryStale
        ? [
            renderTag(t('maguire.cluster.telemetry_stale'), 'warning'),
          ]
        : []),
    ]),
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 108,
    render: row => renderTag(row.state, healthTone(row.state)),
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
    width: 164,
    render: (row) => {
      const main = row.rssMb !== null
        ? `${row.rssMb.toFixed(0)} MB`
        : uncollectedLabel.value
      const child = row.childRssMb !== null
        ? ` (+${row.childRssMb.toFixed(0)} MB)`
        : ''
      return `${main}${child}`
    },
  },
  {
    key: 'gcGen2',
    title: t('maguire.cluster.gc_gen2'),
    width: 88,
    align: 'right',
    render: row => row.gcGen2 !== null
      ? String(row.gcGen2)
      : '-',
  },
  {
    key: 'cpuPercent',
    title: t('maguire.cluster.cpu'),
    width: 88,
    render: row => row.cpuPercent !== null
      ? formatPercent(row.cpuPercent)
      : '-',
  },
  {
    key: 'diskPercent',
    title: t('maguire.cluster.disk'),
    width: 88,
    render: row => row.diskPercent !== null
      ? formatPercent(row.diskPercent)
      : '-',
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 124,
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
    render: row => h('span', { class: 'mg-mono' }, row.ownerWorkerId || '-'),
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

/** 节点插件状态映射为热力图离散等级 */
function stateToHeatLevel(pluginState: string, isStale: boolean, isTelemetryStale: boolean): number {
  const normalized = pluginState.toLowerCase()
  if ([
    'unloadfailed',
    'loadfailed',
    'validationfailed',
    'error',
    'failed',
  ].includes(normalized)) {
    return 4
  }
  if (isStale || isTelemetryStale || normalized === 'drift' || normalized === 'mismatch')
    return 3
  if (normalized === 'draining')
    return 2
  if (['loaded', 'active', 'ready'].includes(normalized))
    return 1
  return 0
}

/** 拉取 Worker × 制品版本 2D 矩阵与漂移告警 */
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
  const artifactSet = new Set<string>()
  const cells: HeatmapValue[] = []
  const versionSummaries: MatrixVersionSummary[] = []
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
    const artifact = `${packageId} (${version})`
    artifactSet.add(artifact)
    versionSummaries.push({
      key: artifact,
      packageId,
      version,
      contentHash,
      authoritativeState,
      isDefaultActive,
      loadedWorkerCount,
      activeWorkerCount,
      failedWorkerCount,
      missingWorkerCount,
    })

    const workerStates = extractRecordList(ver, ['workerStates'])
    for (const cell of workerStates) {
      const workerId = pickString(cell, ['workerId'], 'worker')
      const pluginState = pickString(cell, ['pluginState', 'state'], 'Unknown')
      const isStale = pickBoolean(cell, ['isStale'], false)
      const isTelemetryStale = pickBoolean(cell, ['isTelemetryStale'], false)
      const sanitizedError = pickString(cell, ['sanitizedError', 'errorMessage', 'error'], '')
      const confirmedAtUtc = pickString(cell, ['confirmedAtUtc'], '')
      workerSet.add(workerId)
      cells.push({
        row: workerId,
        column: artifact,
        value: stateToHeatLevel(pluginState, isStale, isTelemetryStale),
      })

      const isFailed = [
        'unloadfailed',
        'loadfailed',
        'validationfailed',
        'error',
        'failed',
        'missing',
        'unknown',
      ].includes(pluginState.toLowerCase())
      if (isFailed || isStale || isTelemetryStale || sanitizedError) {
        drifts.push({
          key: `${workerId}:${artifact}`,
          workerId,
          packageVersion: artifact,
          authoritativeState,
          pluginState,
          isStale,
          isTelemetryStale,
          sanitizedError,
          confirmedAtUtc,
        })
      }
    }
  }

  return {
    workers: [...workerSet],
    artifacts: [...artifactSet],
    cells,
    versionSummaries,
    drifts,
  }
})

const versionSummaryColumns = computed<XDataTableColumn<MatrixVersionSummary>[]>(() => [
  {
    key: 'packageId',
    title: t('maguire.packages.package_code'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.packageId),
  },
  {
    key: 'version',
    title: t('maguire.packages.version'),
    width: 150,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('span', { class: 'mg-mono' }, row.version),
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
    width: 130,
    render: row => renderTag(row.authoritativeState, statusTone(row.authoritativeState)),
  },
  {
    key: 'contentHash',
    title: t('maguire.packages.content_hash'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.contentHash || '-'),
  },
  {
    key: 'missingWorkerCount',
    title: t('maguire.packages.missing_workers'),
    width: 100,
    align: 'right',
    render: row => row.missingWorkerCount > 0
      ? renderTag(String(row.missingWorkerCount), 'danger')
      : String(row.missingWorkerCount),
  },
  {
    key: 'failedWorkerCount',
    title: t('maguire.runs.stage_failed'),
    width: 96,
    align: 'right',
    render: row => row.failedWorkerCount > 0
      ? renderTag(String(row.failedWorkerCount), 'danger')
      : String(row.failedWorkerCount),
  },
])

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

watch(() => ctx.runtimeCode, () => {
  drainPreviewGuard.invalidate()
  drainModalOpen.value = false
  drainTargetWorker.value = null
  drainPreview.value = null
  drainPreviewRuntime.value = null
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
        :coverage="activeTopTab === 'matrix' ? matrixCoverage : (topology?.coverage ?? null)"
        :show-range="false"
        :show-tenant="false"
        :loading="activeTopTab === 'matrix' ? matrixLoading : loading"
      />
    </template>

    <div class="mg-page">
      <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle">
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
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="topology" class="mg-tab-body">
          <!-- Spider <-> Run <-> Worker 交互力导向拓扑图 -->
          <MaguirePageCard
            icon="lucide:network"
            :title="t('maguire.cluster.viz_topology_title')"
            :subtitle="t('maguire.cluster.viz_topology_desc')"
            :loading="loading"
            :empty="!graphModel.nodes.length"
          >
            <template #extra>
              <div class="mg-pills">
                <XhTagRoot variant="subtle" size="sm" tone="info">
                  <XhTagLabel>{{ t('maguire.cluster.workers_count') }}: {{ topology?.workerCount ?? workers.length }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="brand">
                  <XhTagLabel>{{ t('maguire.cluster.partitions_count') }}: {{ topology?.partitionCount ?? partitions.length }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </template>
            <div class="mg-graph-box">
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
          </MaguirePageCard>

          <!-- HRW 真实分区矩阵与明细表 -->
          <MaguirePageCard
            icon="lucide:grid-2x2"
            :title="t('maguire.cluster.viz_partition_title')"
            :subtitle="t('maguire.cluster.viz_partition_desc')"
            :loading="loading"
            :empty="!partitionMatrix.cells.length"
          >
            <div class="mg-heatmap-scroll">
              <XhHeatmapRoot
                variant="matrix"
                :rows="partitionMatrix.rows"
                :columns="partitionMatrix.columns"
                :value="partitionMatrix.cells"
                :levels="4"
                palette="cyan"
                :locale="locale"
                :aria-label="t('maguire.cluster.viz_partition_title')"
              />
            </div>
            <XDataTable
              v-if="partitions.length"
              :columns="partitionColumns"
              :data="partitions"
              row-key="partitionId"
            />
          </MaguirePageCard>

          <!-- 工作节点真实遥测表 -->
          <MaguirePageCard
            icon="lucide:cpu"
            :title="t('maguire.cluster.workers_table_title')"
            :loading="loading"
          >
            <XDataTable
              :columns="workerColumns"
              :data="workers"
              row-key="workerId"
              :loading="loading"
            />
          </MaguirePageCard>
        </XhTabsContent>

        <XhTabsContent v-if="canReadPackages" value="matrix" class="mg-tab-body">
          <MaguirePageCard
            icon="lucide:grid-3x3"
            :title="t('maguire.packages.viz_matrix_title')"
            :subtitle="t('maguire.packages.viz_matrix_desc')"
            :loading="matrixLoading"
            :empty="!matrixModel.cells.length"
          >
            <template #extra>
              <div class="mg-toolbar">
                <XhTagRoot variant="subtle" size="sm" tone="success">
                  <XhTagLabel>1: {{ t('maguire.packages.state_loaded') }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="warning">
                  <XhTagLabel>2: {{ t('maguire.packages.state_draining') }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="danger">
                  <XhTagLabel>3-4: {{ t('maguire.packages.state_drift_error') }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </template>
            <div class="mg-heatmap-scroll">
              <XhHeatmapRoot
                variant="matrix"
                :rows="matrixModel.workers"
                :columns="matrixModel.artifacts"
                :value="matrixModel.cells"
                :levels="5"
                palette="amber"
                :locale="locale"
                :aria-label="t('maguire.packages.viz_matrix_title')"
              />
            </div>
            <XDataTable
              v-if="matrixModel.versionSummaries.length"
              :columns="versionSummaryColumns"
              :data="matrixModel.versionSummaries"
              row-key="key"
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
  </XPageShell>
</template>

<style scoped>
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}

.mg-pills {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
}

.mg-graph-box {
  min-block-size: 22rem;
}

.mg-heatmap-scroll {
  overflow-x: auto;
}

.mg-drain-stack,
.mg-preview-box {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
}

.mg-section-label {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

:deep(.mg-cell-inline) {
  display: inline-flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}
</style>
