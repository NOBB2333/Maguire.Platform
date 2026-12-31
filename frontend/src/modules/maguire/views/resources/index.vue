<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianAxis, CartesianSeries } from '@xihan-ui/headless'
import type { QuotaTenantMeta } from '../../components/QuotaFlowTree.vue'
import type { JsonRecord, NormalizedResourceScope, NormalizedRunItem } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
  XhCartesianChartRoot,
  XhCollapsibleContent,
  XhCollapsibleRoot,
  XhCollapsibleTrigger,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonInput, XNumberInput } from '~/components'
import { runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgClients, mgCluster, mgResources, mgRuns, mgServices } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatFileSize, jsonTextProblem } from '~/utils'
import DomainPolicyPanel from '../../components/DomainPolicyPanel.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import QuotaFlowTree from '../../components/QuotaFlowTree.vue'
import {
  createRequestGuard,
  extractRecordList,
  formatCount,
  formatOptionalDurationMs,
  isActionableId,
  isRecord,
  normalizeBlockingEntries,
  normalizeResourceScopes,
  normalizeRunItem,
  normalizeRunProgress,
  pickNumber,
  pickRecord,
  pickString,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type SnapshotResp = ResponseOf<'mg-resources.snapshot'>
type BlockingResp = ResponseOf<'mg-resources.blocking'>
type TopologyResp = ResponseOf<'mg-cluster.topology'>

interface LiveBatchRow {
  runId: string
  spiderId: string
  state: string
  totalTasks: number
  succeededTasks: number
  executingTasks: number
  queuedTasks: number
  failedTasks: number
  progressPct: number
  rps: number | null
}

const ACTIVE_RUN_STATES = new Set([
  'running',
  'paused',
  'pausing',
  'draining',
])
const BYTES_PER_MB = 1024 * 1024

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-resources.manage'))
const canReadPolicies = computed(() => auth.can('maguire.mg-datasources.read'))
const canReadClients = computed(() => auth.can('maguire.mg-clients.read'))
const canReadServices = computed(() => auth.can('maguire.mg-services.read'))

const activeTopTab = ref<'quotas' | 'policies'>('quotas')
const policiesLoading = ref(false)
const loading = ref(false)
const runIdFilter = ref('')
const snapshot = ref<SnapshotResp | null>(null)
const blocking = ref<BlockingResp | null>(null)
const topology = ref<TopologyResp | null>(null)
const activeRuns = ref<NormalizedRunItem[]>([])
const tenantMetaList = ref<QuotaTenantMeta[]>([])

const patchOpen = ref(false)
const patchSubmitting = ref(false)
const patchAdvancedOpen = ref(false)
const patchManualOverride = ref(false)
const patchFormId = 'mg-patch-policy-form'
const patchForm = reactive({
  scope: '',
  scopeId: '',
  maxConcurrency: null as number | null,
  maxRequestsPerSecond: null as number | null,
  maxBufferedMb: null as number | null,
  expectedRevision: null as number | null,
  policyPatchJson: '',
})

/** 根据可视化表单字段组装真实的策略补丁对象，避免提交裸 {} */
function buildPatchObjectFromForm(): Record<string, unknown> {
  const payload: Record<string, unknown> = {}
  if (patchForm.maxConcurrency !== null && Number.isFinite(patchForm.maxConcurrency))
    payload.maxConcurrency = Math.max(1, Math.trunc(patchForm.maxConcurrency))
  if (patchForm.maxRequestsPerSecond !== null && Number.isFinite(patchForm.maxRequestsPerSecond) && patchForm.maxRequestsPerSecond > 0)
    payload.maxRequestsPerSecond = Number(patchForm.maxRequestsPerSecond)
  if (patchForm.maxBufferedMb !== null && Number.isFinite(patchForm.maxBufferedMb) && patchForm.maxBufferedMb > 0)
    payload.maxBufferedBytes = Math.trunc(patchForm.maxBufferedMb * BYTES_PER_MB)
  if (patchForm.expectedRevision !== null && Number.isFinite(patchForm.expectedRevision) && patchForm.expectedRevision > 0)
    payload.expectedRevision = Math.trunc(patchForm.expectedRevision)
  return payload
}

/** 仅当表单处于同步模式时刷新高级 JSON 预览内容 */
function syncPatchJsonFromForm(): void {
  if (patchManualOverride.value)
    return
  patchForm.policyPatchJson = toPrettyJson(buildPatchObjectFromForm()) || '{}'
}

const patchErrors = useFieldErrors({
  validate: () => {
    const jsonError = jsonTextProblem(t, patchForm.policyPatchJson, 'object')
    let patchError = jsonError
    // 若语法合法但没有任何可生效字段，提示用户至少填写一项策略参数
    if (!patchError) {
      try {
        const parsed = JSON.parse(patchForm.policyPatchJson) as Record<string, unknown>
        const editableKeys = Object.keys(parsed).filter(key => key !== 'expectedRevision')
        if (editableKeys.length === 0)
          patchError = t('maguire.resources.patch_at_least_one_field')
      }
      catch {
        patchError = t('maguire.validation.invalid_json')
      }
    }
    return {
      scope: patchForm.scope.trim()
        ? ''
        : t('maguire.validation.required'),
      scopeId: patchForm.scopeId.trim()
        ? ''
        : t('maguire.validation.required'),
      policyPatchJson: patchError,
    }
  },
})

/** 拉取商户/租户元信息与已授权爬虫映射，用于在 02-quota 架构图中展示每个商家的中文名与名下爬虫 */
async function fetchTenantMetas(): Promise<QuotaTenantMeta[]> {
  if (!canReadClients.value || typeof mgClients?.list !== 'function')
    return []
  try {
    const clientsRes = await mgClients.list({
      page: { index: 1, size: 50 },
      filters: [],
      sorts: [],
    })
    const clients = clientsRes?.items ?? []
    if (clients.length === 0)
      return []

    const [appsRes, servicesRes] = await Promise.allSettled([
      typeof mgClients.apps === 'function'
        ? mgClients.apps({ clientId: null, runtimeCode: ctx.runtimeCode || null })
        : Promise.resolve({ items: [] }),
      canReadServices.value && typeof mgServices?.list === 'function'
        ? mgServices.list({
            page: { index: 1, size: 100 },
            filters: [],
            sorts: [],
          })
        : Promise.resolve({ items: [] }),
    ])

    const apps = appsRes.status === 'fulfilled'
      ? (appsRes.value?.items ?? [])
      : []
    const services = servicesRes.status === 'fulfilled'
      ? (servicesRes.value?.items ?? [])
      : []
    const spiderByServiceId = new Map<string, string>()
    for (const svc of services) {
      if (svc.id && svc.spiderId)
        spiderByServiceId.set(svc.id, svc.spiderId)
    }

    // 拉取每个商户下应用的授权服务，反推出商户名下绑定的爬虫列表
    const spiderIdsByClientId = new Map<string, Set<string>>()
    if (apps.length > 0 && typeof mgClients.grants === 'function') {
      const grantResults = await Promise.allSettled(
        apps.map(app => mgClients.grants({ appId: app.id, serviceBindingId: null })),
      )
      grantResults.forEach((res, idx) => {
        const app = apps[idx]
        if (!app || res.status !== 'fulfilled')
          return
        const set = spiderIdsByClientId.get(app.clientId) ?? new Set<string>()
        for (const grant of res.value?.items ?? []) {
          const sid = spiderByServiceId.get(grant.serviceBindingId)
          if (sid)
            set.add(sid)
        }
        spiderIdsByClientId.set(app.clientId, set)
      })
    }

    return clients.map(client => ({
      tenantId: client.clientCode,
      displayName: client.name || client.clientCode,
      billingPlan: client.billingPlan,
      spiderIds: [
        ...(spiderIdsByClientId.get(client.id) ?? []),
      ],
      isActive: client.isActive,
    }))
  }
  catch {
    return []
  }
}

/** 拉取资源快照、结构化阻塞诊断、集群拓扑、运行列表及商户映射 */
async function fetchResources(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const query = {
      ...ctx.queryContext(),
      runId: runIdFilter.value.trim() || null,
    }
    const [snapRes, blkRes, topoRes, runsRes, tenantsRes] = await Promise.allSettled([
      mgResources.snapshot(query),
      mgResources.blocking(query),
      mgCluster.topology({ runtimeCode: ctx.runtimeCode }),
      mgRuns.list({
        ...ctx.queryContext(),
        spiderId: null,
        state: null,
        limit: 50,
      }),
      fetchTenantMetas(),
    ])
    if (!reqGuard.isLatest(seq))
      return
    // 核心快照与阻塞分析优先失败提示；拓扑、运行与商户列表仅作架构图增强，不阻断主视图
    if (snapRes.status === 'fulfilled')
      snapshot.value = snapRes.value
    else
      toastLoadFailed(snapRes.reason)
    if (blkRes.status === 'fulfilled')
      blocking.value = blkRes.value
    else if (snapRes.status === 'fulfilled')
      toastLoadFailed(blkRes.reason)
    topology.value = topoRes.status === 'fulfilled'
      ? topoRes.value
      : null
    activeRuns.value = runsRes.status === 'fulfilled'
      ? extractRecordList(runsRes.value.data, ['items', 'runs', 'data'])
          .map(normalizeRunItem)
          .filter((item): item is NormalizedRunItem => item !== null)
      : []
    tenantMetaList.value = tenantsRes.status === 'fulfilled'
      ? tenantsRes.value
      : []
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

/** 对齐宿主 `ResourcesSnapshotDto` 的真实汇总与作用域列表 */
const normalizedSnapshot = computed(() => normalizeResourceScopes(snapshot.value?.snapshot))

/** 真实资源作用域表（无虚假 9 行默认配额占位） */
const scopeRows = computed<NormalizedResourceScope[]>(() => normalizedSnapshot.value.scopes)

/** 提取全局作用域策略用于 KPI 上限与实时速率兜底显示 */
const globalRawScope = computed<JsonRecord | null>(() => {
  const scopes = extractRecordList(snapshot.value?.snapshot, ['scopes'])
  return scopes.find(item => pickString(item, ['scope'], '').toLowerCase() === 'global') ?? null
})

/** 将单条运行记录拆解为实时执行实况指标（兼容嵌套 taskCounts / progress / 扁平计数） */
function extractLiveBatchRow(run: NormalizedRunItem): LiveBatchRow {
  const runNode = pickRecord(run.raw, ['run']) ?? run.raw
  const countsNode = pickRecord(run.raw, ['taskCounts'])
  const progressNode = pickRecord(run.raw, ['progress']) ?? run.raw
  const progress = normalizeRunProgress(progressNode)

  const succeededTasks = Math.max(
    run.succeededCount,
    pickNumber(runNode, ['succeededTaskCount'], 0) ?? 0,
    progress.succeeded,
  )
  const failedTasks = Math.max(
    run.deadCount,
    pickNumber(runNode, ['failedTaskCount'], 0) ?? 0,
    progress.dead,
  )
  const rawRunning = progress.running + progress.leased
  const rawQueued = progress.ready + progress.retryWait + progress.unexpanded + progress.transferPending
  const executingTasks = rawRunning > 0
    ? rawRunning
    : (pickNumber(countsNode, ['runningCount', 'executingCount', 'inFlightCount'], null)
      ?? pickNumber(runNode, ['activeTaskCount'], run.activeTaskCount)
      ?? 0)
  const reportedTotal = Math.max(
    run.totalMaterializedTaskCount,
    run.discoveredCount,
    pickNumber(runNode, ['totalTaskCount'], 0) ?? 0,
    pickNumber(countsNode, ['totalTaskCount', 'totalCount'], 0) ?? 0,
    progress.discovered,
  )
  const totalTasks = Math.max(reportedTotal, succeededTasks + failedTasks + executingTasks + rawQueued)
  const queuedTasks = rawQueued > 0
    ? rawQueued
    : Math.max(0, totalTasks - succeededTasks - failedTasks - executingTasks)
  const progressPct = totalTasks > 0
    ? Math.min(100, Math.round((succeededTasks / totalTasks) * 100))
    : 0
  const rps = pickNumber(run.raw, ['throughputPerSecond'], null)
    ?? pickNumber(runNode, ['throughputPerSecond'], null)

  return {
    runId: run.runId,
    spiderId: run.spiderId || '-',
    state: run.state,
    totalTasks,
    succeededTasks,
    executingTasks,
    queuedTasks,
    failedTasks,
    progressPct,
    rps,
  }
}

/** 当前正在运行、暂停或排空中的实时批次列表 */
const runningBatches = computed<LiveBatchRow[]>(() =>
  activeRuns.value
    .filter(run => ACTIVE_RUN_STATES.has(run.state.trim().toLowerCase()))
    .map(extractLiveBatchRow),
)

/** 最近已结束的运行批次数（用于空闲态友好提示） */
const recentFinishedCount = computed(() =>
  activeRuns.value.filter(run => !ACTIVE_RUN_STATES.has(run.state.trim().toLowerCase())).length,
)

/** 汇总「当前实时执行实况」顶部 5 个核心 KPI */
const liveSummary = computed(() => {
  const totalTasks = runningBatches.value.reduce((sum, item) => sum + item.totalTasks, 0)
  const executingTasks = runningBatches.value.reduce((sum, item) => sum + item.executingTasks, 0)
  const queuedTasks = runningBatches.value.reduce((sum, item) => sum + item.queuedTasks, 0)
  const measuredRps = runningBatches.value.reduce((sum, item) => (item.rps !== null && item.rps > 0
    ? sum + item.rps
    : sum), 0)

  // HTTP 槽位优先使用快照总计；快照缺失时回退累加拓扑节点遥测
  let httpInUse = normalizedSnapshot.value.totalHttpInUse
  if (httpInUse === null && isRecord(topology.value?.workerActivities)) {
    let sum = 0
    let seen = false
    for (const act of Object.values(topology.value.workerActivities)) {
      if (!isRecord(act))
        continue
      const val = pickNumber(act, ['httpInUse'], null)
      if (val !== null) {
        sum += val
        seen = true
      }
    }
    if (seen)
      httpInUse = sum
  }

  const globalCap = pickNumber(globalRawScope.value, ['maxConcurrency'], null)
  const globalRpsCap = pickNumber(globalRawScope.value, ['maxRequestsPerSecond'], null)

  let rateText = '-'
  let isRateCap = false
  if (measuredRps > 0) {
    rateText = `${measuredRps.toFixed(1)} req/s`
  }
  else if (globalRpsCap !== null && globalRpsCap > 0) {
    rateText = `${Number.isInteger(globalRpsCap)
      ? globalRpsCap
      : globalRpsCap.toFixed(1)} req/s`
    isRateCap = true
  }

  return {
    activeBatchCount: runningBatches.value.length,
    totalTasks,
    executingTasks,
    queuedTasks,
    httpInUse,
    globalCap,
    rateText,
    isRateCap,
  }
})

/** 跳转到运行详情工作台 */
function goRunDetail(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

/** 跳转到运行记录页并自动打开发起运行抽屉 */
function goCreateRun(): void {
  const query: Record<string, string> = { action: 'create' }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

/** 点击架构图中的服务器 / Worker 节点跳转至集群节点页排查或排空 */
function goClusterWorker(workerId: string): void {
  const query: Record<string, string> = {}
  if (workerId.trim())
    query.workerId = workerId.trim()
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  void router.push({ path: '/maguire/cluster', query })
}

/** 打开「新增商户/租户配额」可视化表单，预填合理默认并发与限速 */
function openCreateTenantModal(): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  patchForm.scope = 'Tenant'
  patchForm.scopeId = ''
  patchForm.maxConcurrency = 20
  patchForm.maxRequestsPerSecond = 10
  patchForm.maxBufferedMb = null
  patchForm.expectedRevision = null
  patchManualOverride.value = false
  patchAdvancedOpen.value = false
  syncPatchJsonFromForm()
  patchErrors.clear()
  patchOpen.value = true
}

/** 缩短过长的运行 ID 以便在进度行中紧凑呈现 */
function shortRunId(runId: string): string {
  const trimmed = runId.trim()
  if (trimmed.length <= 16)
    return trimmed
  return `${trimmed.slice(0, 8)}…${trimmed.slice(-4)}`
}

/** Viz #8：严格读取平台结构化 `blocking.entries[]`（缺省回退至真实快照 scopes） */
const blockingRows = computed(() =>
  normalizeBlockingEntries(blocking.value?.entries, blocking.value?.rawSnapshot).slice(0, 12),
)

/** 当前所有阻塞条目中的最大等待数（0 表示集群健康无阻塞） */
const maxBlockingWaiting = computed(() =>
  blockingRows.value.reduce((max, item) => Math.max(max, item.currentWaiting), 0),
)

/** 仅保留等待数 > 0 的条目用于阻塞排行柱状图，避免渲染全零噪声 */
const activeBlockingRows = computed(() =>
  blockingRows.value.filter(item => item.currentWaiting > 0),
)

/** 强制使用整数刻度轴，杜绝 0.00 / 0.05 等小数等待任务数 */
const blockingValueAxis = computed<CartesianAxis>(() => {
  const max = Math.ceil(maxBlockingWaiting.value)
  if (max <= 0) {
    return {
      min: 0,
      max: 1,
      ticks: [0, 1],
      format: value => String(Math.round(Number(value))),
    }
  }
  if (max <= 6) {
    return {
      min: 0,
      max,
      ticks: Array.from({ length: max + 1 }, (_, i) => i),
      format: value => String(Math.round(Number(value))),
    }
  }
  const step = Math.ceil(max / 5)
  const top = Math.ceil(max / step) * step
  const ticks: number[] = []
  for (let v = 0; v <= top; v += step)
    ticks.push(v)
  return {
    min: 0,
    max: top,
    ticks,
    format: value => String(Math.round(Number(value))),
  }
})

/** 格式化作用域占用比值 pill 文案 */
function formatScopeOccupancy(inUse: number | null, limit: number | null): string {
  const left = formatCount(inUse)
  const right = limit !== null
    ? formatCount(limit)
    : '∞'
  return `${left} / ${right}`
}

const blockingSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'currentWaiting',
    mark: 'bar',
    x: 'target',
    y: 'currentWaiting',
    name: t('maguire.resources.waiting_tasks'),
    tone: 'warning',
    labels: 'end',
  },
])

/** 从原始快照中读取指定作用域的额外真实字段（限速、缓冲上限等） */
function findRawScopeRecord(scope: string, scopeId: string): JsonRecord | null {
  const scopes = extractRecordList(snapshot.value?.snapshot, ['scopes'])
  const targetScope = scope.trim().toLowerCase()
  const targetId = scopeId.trim().toLowerCase()
  return scopes.find((item) => {
    const itemScope = pickString(item, ['scope', 'scopeKind'], '').toLowerCase()
    const itemId = pickString(item, ['scopeId'], '').toLowerCase()
    return itemScope === targetScope && itemId === targetId
  }) ?? null
}

/** 是否在弹窗中展示单节点缓冲上限字段（Global / Worker 或服务端已上报时显示） */
const showBufferField = computed(() => {
  const s = patchForm.scope.trim().toLowerCase()
  return s === 'global' || s === 'worker' || patchForm.maxBufferedMb !== null
})

/** 按作用域给出推荐最大并发占位提示 */
const recommendedConcurrencyPlaceholder = computed(() => {
  const s = patchForm.scope.trim().toLowerCase()
  const suggested = s === 'global'
    ? 8
    : 4
  return t('maguire.resources.patch_scope_concurrency_placeholder', { value: suggested })
})

/** 打开可视化策略调整弹窗，自动预填当前作用域的真实并发/限速/缓冲/版本值 */
function openPatchModal(row: NormalizedResourceScope): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const raw = findRawScopeRecord(row.scope, row.scopeId)
  const rawMaxBytes = pickNumber(raw, ['maxBufferedBytes', 'maxBufferedBytesPerWorker'], null)
  const rawRps = pickNumber(raw, ['maxRequestsPerSecond'], null)

  patchForm.scope = row.scope
  patchForm.scopeId = row.scopeId
  patchForm.maxConcurrency = row.maxConcurrency
  patchForm.maxRequestsPerSecond = rawRps
  patchForm.maxBufferedMb = rawMaxBytes !== null && rawMaxBytes > 0
    ? Math.max(1, Math.round(rawMaxBytes / BYTES_PER_MB))
    : (row.scope.toLowerCase() === 'global' && normalizedSnapshot.value.maxBufferedBytesPerWorker !== null
        ? Math.max(1, Math.round(normalizedSnapshot.value.maxBufferedBytesPerWorker / BYTES_PER_MB))
        : null)
  patchForm.expectedRevision = row.policyRevision !== null && row.policyRevision > 0
    ? row.policyRevision
    : null
  patchManualOverride.value = false
  patchAdvancedOpen.value = false
  syncPatchJsonFromForm()
  patchErrors.clear()
  patchOpen.value = true
}

/** 清除乐观锁版本号（允许用户在明确需要覆盖冲突时清空 expectedRevision） */
function clearPatchRevision(): void {
  patchForm.expectedRevision = null
  syncPatchJsonFromForm()
}

/** 当用户在折叠的高级 JSON 区直接编辑时切换为手动模式 */
function onManualPatchJsonChange(val: string): void {
  patchManualOverride.value = true
  patchForm.policyPatchJson = val
}

/** 从上方可视化表单重新覆盖生成 JSON，并退出手动模式 */
function resetPatchJsonFromForm(): void {
  patchManualOverride.value = false
  syncPatchJsonFromForm()
}

/** 监听可视化表单字段变化并实时同步到高级 JSON 预览 */
watch([
  () => patchForm.maxConcurrency,
  () => patchForm.maxRequestsPerSecond,
  () => patchForm.maxBufferedMb,
  () => patchForm.expectedRevision,
], () => {
  if (patchOpen.value && !patchManualOverride.value)
    syncPatchJsonFromForm()
})

/** 提交策略补丁（自然排空收敛） */
async function onPatchSubmit(): Promise<void> {
  if (!patchManualOverride.value)
    syncPatchJsonFromForm()
  if (!ctx.hasExplicitRuntime || !patchErrors.check())
    return
  patchSubmitting.value = true
  try {
    await runWithToast('save', () => mgResources.patchPolicy({
      ...ctx.queryContext(),
      scope: patchForm.scope.trim(),
      scopeId: patchForm.scopeId.trim(),
      policyPatchJson: patchForm.policyPatchJson.trim(),
    }), () => {
      patchOpen.value = false
      void fetchResources()
    })
  }
  finally {
    patchSubmitting.value = false
  }
}

const uncollectedLabel = computed(() => t('maguire.common.uncollected'))

const scopeColumns = computed<XDataTableColumn<NormalizedResourceScope>[]>(() => [
  {
    key: 'scope',
    title: t('maguire.resources.dimension'),
    width: 120,
    render: row => renderTag(row.scope, 'info'),
  },
  {
    key: 'scopeId',
    title: t('maguire.resources.scope_id'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'inUseConcurrency',
    title: t('maguire.resources.in_flight'),
    width: 96,
    align: 'right',
    render: row => formatCount(row.inUseConcurrency),
  },
  {
    key: 'maxConcurrency',
    title: t('maguire.resources.limit'),
    width: 96,
    align: 'right',
    render: row => formatCount(row.maxConcurrency),
  },
  {
    key: 'availableConcurrency',
    title: t('maguire.resources.available_concurrency'),
    width: 96,
    align: 'right',
    render: row => formatCount(row.availableConcurrency),
  },
  {
    key: 'currentWaiting',
    title: t('maguire.resources.waiting_tasks'),
    width: 96,
    align: 'right',
  },
  {
    key: 'policyRevision',
    title: t('maguire.runs.revision'),
    width: 84,
    align: 'right',
    render: row => formatCount(row.policyRevision),
  },
  {
    key: 'primaryWaitCondition',
    title: t('maguire.resources.primary_wait_condition'),
    width: 140,
    ellipsis: true,
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 124,
    fixed: 'right',
    render: row => canManage.value
      ? h(XhButton, {
          size: 'sm',
          variant: 'subtle',
          disabled: !ctx.hasExplicitRuntime,
          onClick: () => openPatchModal(row),
        }, () => t('maguire.resources.patch_btn'))
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  patchOpen.value = false
  void fetchResources()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchResources()
})

onMounted(() => {
  if (route.query.tab === 'policies' && canReadPolicies.value)
    activeTopTab.value = 'policies'
  void fetchResources()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.resources.title')"
      :coverage="snapshot?.coverage ?? blocking?.coverage ?? null"
      :show-range="false"
      :loading="activeTopTab === 'policies' ? policiesLoading : loading"
    >
      <template #actions>
        <XInput
          v-if="activeTopTab === 'quotas'"
          v-model:value="runIdFilter"
          clearable
          class="mg-run-input"
          :placeholder="t('maguire.failures.run_id_placeholder')"
          @enter="fetchResources"
        />
      </template>
    </MaguireContextBar>

    <div class="mg-schema-body">
      <XhTabsRoot v-model:value="activeTopTab" variant="line" class="mg-schema-tabs">
        <XhTabsList class="shrink-0">
          <XhTabsTrigger value="quotas">
            {{ t('maguire.resources.tab_quotas') }}
          </XhTabsTrigger>
          <XhTabsTrigger v-if="canReadPolicies" value="policies">
            {{ t('maguire.resources.tab_domain_policies') }}
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="quotas" class="mg-schema-tab-panel mg-scroll-panel">
          <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:triangle-alert" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <!-- 当前实时执行实况看板（直接透视全局运行批次、任务进度与 HTTP 槽位/速率） -->
          <section class="mg-live-board" :aria-label="t('maguire.resources.live_overview_title')">
            <header class="mg-live-board__head">
              <div class="mg-live-board__titles">
                <div class="mg-live-board__title-row">
                  <Icon icon="lucide:activity" width="16" height="16" class="mg-live-board__icon" />
                  <h3 class="mg-live-board__title">
                    {{ t('maguire.resources.live_overview_title') }}
                  </h3>
                </div>
                <p class="mg-live-board__subtitle">
                  {{ t('maguire.resources.live_overview_subtitle') }}
                </p>
              </div>
              <XhTagRoot
                size="sm"
                variant="subtle"
                :tone="liveSummary.activeBatchCount > 0 ? 'success' : 'neutral'"
              >
                <XhTagLabel>{{ liveSummary.activeBatchCount }}</XhTagLabel>
              </XhTagRoot>
            </header>

            <div class="mg-live-kpis">
              <div class="mg-live-kpi">
                <span class="mg-live-kpi__label">{{ t('maguire.resources.live_active_runs') }}</span>
                <strong class="mg-live-kpi__value mg-mono">{{ formatCount(liveSummary.activeBatchCount) }}</strong>
              </div>
              <div class="mg-live-kpi">
                <span class="mg-live-kpi__label">{{ t('maguire.resources.live_total_tasks') }}</span>
                <strong class="mg-live-kpi__value mg-mono">{{ formatCount(liveSummary.totalTasks) }}</strong>
              </div>
              <div class="mg-live-kpi">
                <span class="mg-live-kpi__label">{{ t('maguire.resources.live_executing') }}</span>
                <strong class="mg-live-kpi__value mg-mono">{{ formatCount(liveSummary.executingTasks) }}</strong>
              </div>
              <div class="mg-live-kpi">
                <span class="mg-live-kpi__label">{{ t('maguire.resources.live_queued_remaining') }}</span>
                <strong class="mg-live-kpi__value mg-mono">{{ formatCount(liveSummary.queuedTasks) }}</strong>
              </div>
              <div class="mg-live-kpi">
                <span class="mg-live-kpi__label">{{ t('maguire.resources.live_http_slots_rate') }}</span>
                <strong class="mg-live-kpi__value mg-mono">{{ formatScopeOccupancy(liveSummary.httpInUse, liveSummary.globalCap) }}</strong>
                <span class="mg-live-kpi__meta mg-mono">
                  {{ liveSummary.isRateCap ? `${t('maguire.resources.live_rate_cap_hint')}: ${liveSummary.rateText}` : liveSummary.rateText }}
                </span>
              </div>
            </div>

            <!-- 正在运行的批次紧凑进度条 -->
            <div v-if="runningBatches.length > 0" class="mg-live-batches">
              <span class="mg-live-batches__label">{{ t('maguire.resources.live_running_batches') }}</span>
              <div class="mg-live-batch-list">
                <article
                  v-for="batch in runningBatches"
                  :key="batch.runId"
                  class="mg-live-batch"
                >
                  <div class="mg-live-batch__head">
                    <div class="mg-live-batch__id">
                      <span class="mg-live-batch__spider mg-mono">{{ batch.spiderId }}</span>
                      <span class="mg-live-batch__run mg-mono">#{{ shortRunId(batch.runId) }}</span>
                      <XhTagRoot size="sm" variant="subtle" :tone="statusTone(batch.state)">
                        <XhTagLabel>{{ batch.state }}</XhTagLabel>
                      </XhTagRoot>
                    </div>
                    <XhButton size="sm" variant="ghost" @click="goRunDetail(batch.runId)">
                      <XhButtonLabel>{{ t('maguire.resources.live_view_detail') }}</XhButtonLabel>
                    </XhButton>
                  </div>
                  <div class="mg-live-batch__stats mg-mono">
                    <span>{{ t('maguire.resources.live_progress_done_total', { done: batch.succeededTasks, total: batch.totalTasks }) }}</span>
                    <span class="mg-live-batch__muted">{{ t('maguire.resources.live_progress_exec_rem', { exec: batch.executingTasks, rem: batch.queuedTasks }) }}</span>
                  </div>
                  <div
                    class="mg-live-progress"
                    role="progressbar"
                    :aria-valuenow="batch.progressPct"
                    aria-valuemin="0"
                    aria-valuemax="100"
                  >
                    <div
                      class="mg-live-progress__fill"
                      :class="{ 'is-warn': batch.failedTasks > 0 }"
                      :style="{ inlineSize: `${batch.progressPct}%` }"
                    />
                  </div>
                </article>
              </div>
            </div>

            <!-- 无活跃运行时的空闲提示与快捷入口 -->
            <div v-else class="mg-live-idle">
              <div class="mg-live-idle__text">
                <Icon icon="lucide:check-circle-2" width="15" height="15" class="mg-live-idle__icon" />
                <span>{{ t('maguire.resources.live_idle_summary', { count: recentFinishedCount }) }}</span>
              </div>
              <XhButton size="sm" variant="outline" @click="goCreateRun">
                <XhButtonPrefix>
                  <Icon icon="lucide:play" width="13" height="13" />
                </XhButtonPrefix>
                <XhButtonLabel>{{ t('maguire.resources.live_go_create_run') }}</XhButtonLabel>
              </XhButton>
            </div>
          </section>

          <!-- 02-quota 全景并发、商户配额与节点运行架构图 -->
          <QuotaFlowTree
            :snapshot="snapshot?.snapshot ?? null"
            :topology="topology"
            :runs="activeRuns"
            :tenants="tenantMetaList"
            :loading="loading"
            :can-manage="canManage"
            :has-explicit-runtime="ctx.hasExplicitRuntime"
            @edit-scope="openPatchModal"
            @create-tenant-scope="openCreateTenantModal"
            @inspect-run="goRunDetail"
            @inspect-worker="goClusterWorker"
          />

          <!-- 精简合并：阶段资源水位 + 多维资源阻塞诊断 -->
          <MaguirePageCard
            icon="lucide:bar-chart-3"
            :title="t('maguire.resources.viz_blocking_title')"
            :subtitle="t('maguire.resources.viz_blocking_desc')"
            :loading="loading"
            :empty="!blockingRows.length"
          >
            <template #actions>
              <div class="mg-stage-inline-pills">
                <XhTagRoot size="sm" variant="outline" tone="neutral">
                  <XhTagLabel>{{ t('maguire.resources.stage_playwright') }}: {{ formatCount(normalizedSnapshot.activeBrowserSessionCount ?? blocking?.browserActiveSessions) }} / {{ formatCount(normalizedSnapshot.totalBrowserProcessCount) }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot size="sm" variant="outline" tone="neutral">
                  <XhTagLabel>{{ t('maguire.resources.stage_downloads') }}: {{ formatCount(normalizedSnapshot.totalDownloadsInUse) }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot size="sm" variant="outline" tone="neutral">
                  <XhTagLabel>{{ t('maguire.resources.stage_byte_buffer') }}: {{ normalizedSnapshot.currentWorkerBufferedBytes !== null ? formatFileSize(normalizedSnapshot.currentWorkerBufferedBytes) : '0 B' }} / {{ normalizedSnapshot.maxBufferedBytesPerWorker !== null ? formatFileSize(normalizedSnapshot.maxBufferedBytesPerWorker) : '-' }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot size="sm" variant="outline" :tone="(blocking?.waiterCount ?? 0) > 0 ? 'warning' : 'neutral'">
                  <XhTagLabel>{{ t('maguire.resources.queue_wait') }}: {{ formatOptionalDurationMs(blocking?.queueWaitMs, uncollectedLabel) }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </template>
            <!-- 无阻塞健康状态：避免渲染 0.00 / 0.05 空柱状图 -->
            <template v-if="maxBlockingWaiting === 0">
              <XhAlertRoot tone="success" variant="subtle">
                <XhAlertIndicator>
                  <Icon icon="lucide:shield-check" width="16" height="16" />
                </XhAlertIndicator>
                <XhAlertContent>
                  <XhAlertDescription>{{ t('maguire.resources.blocking_all_clear') }}</XhAlertDescription>
                </XhAlertContent>
              </XhAlertRoot>
              <div class="mg-blocking-tags mg-blocking-tags--spaced">
                <XhTagRoot
                  v-for="item in blockingRows"
                  :key="item.target"
                  variant="outline"
                  size="sm"
                  tone="neutral"
                >
                  <XhTagLabel>{{ item.target }} · {{ formatScopeOccupancy(item.inUseConcurrency, item.maxConcurrency) }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </template>

            <!-- 存在真实排队等待时渲染整数刻度排行图 -->
            <template v-else>
              <div class="mg-blocking-tags">
                <XhTagRoot
                  v-for="item in activeBlockingRows.slice(0, 6)"
                  :key="item.target"
                  variant="subtle"
                  size="sm"
                  tone="warning"
                >
                  <XhTagLabel>{{ item.target }} · {{ item.primaryWaitCondition }} ({{ item.currentWaiting }})</XhTagLabel>
                </XhTagRoot>
              </div>
              <div class="mg-chart-box">
                <XhCartesianChartRoot
                  :data="activeBlockingRows"
                  :series="blockingSeries"
                  orientation="horizontal"
                  :y-axis="blockingValueAxis"
                  :locale="locale"
                  :aria-label="t('maguire.resources.viz_blocking_title')"
                />
              </div>
            </template>
          </MaguirePageCard>

          <!-- 真实作用域配额表（无伪造 9 行占位） -->
          <MaguirePageCard
            icon="lucide:gauge"
            :title="t('maguire.resources.quotas_title')"
            :loading="loading"
            :empty="!scopeRows.length"
            :empty-text="t('maguire.resources.empty_policies')"
          >
            <XhAlertRoot tone="warning" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:triangle-alert" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>
                  {{ t('maguire.resources.non_additive_warning') }}
                </XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <XDataTable
              :columns="scopeColumns"
              :data="scopeRows"
              row-key="rowKey"
              :loading="loading"
            />
          </MaguirePageCard>
        </XhTabsContent>

        <XhTabsContent v-if="canReadPolicies" value="policies" class="mg-schema-tab-panel">
          <DomainPolicyPanel @update:loading="val => policiesLoading = val" />
        </XhTabsContent>
      </XhTabsRoot>
    </div>

    <!-- 结构化可视化策略编辑弹窗（含折叠高级 JSON 预览/手改） -->
    <XEditModal
      v-model:show="patchOpen"
      :title="t('maguire.resources.patch_modal_title')"
      :loading="patchSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="patchFormId"
      :width="640"
    >
      <XhAlertRoot tone="info" variant="subtle" class="mg-patch-hint">
        <XhAlertIndicator>
          <Icon icon="lucide:info" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.resources.patch_hint_no_defaults') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhFormRoot :id="patchFormId" class="xh-edit-form-grid" novalidate @submit="onPatchSubmit">
        <XhFieldRoot :invalid="patchErrors.invalid('scope')" required @focusout="patchErrors.reveal('scope')">
          <XFieldLabel>{{ t('maguire.resources.dimension') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="patchForm.scope" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ patchErrors.error('scope') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="patchErrors.invalid('scopeId')" required @focusout="patchErrors.reveal('scopeId')">
          <XFieldLabel>{{ t('maguire.resources.scope_id') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="patchForm.scopeId" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ patchErrors.error('scopeId') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel :help="t('maguire.resources.patch_max_concurrency_help')">
            {{ t('maguire.resources.max_concurrency') }}
          </XFieldLabel>
          <XhFieldControl>
            <XNumberInput
              v-model:value="patchForm.maxConcurrency"
              :min="1"
              :precision="0"
              :placeholder="recommendedConcurrencyPlaceholder"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel :help="t('maguire.resources.patch_max_rps_help')">
            {{ t('maguire.resources.max_rps') }}
          </XFieldLabel>
          <XhFieldControl>
            <XNumberInput
              v-model:value="patchForm.maxRequestsPerSecond"
              :min="0"
              :step="0.5"
              :precision="2"
              placeholder="2"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot v-if="showBufferField">
          <XFieldLabel :help="t('maguire.resources.patch_buffer_mb_help')">
            {{ t('maguire.resources.patch_buffer_mb') }}
          </XFieldLabel>
          <XhFieldControl>
            <XNumberInput
              v-model:value="patchForm.maxBufferedMb"
              :min="1"
              :precision="0"
              placeholder="256"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel :help="t('maguire.resources.patch_expected_revision_help')">
            {{ t('maguire.resources.patch_expected_revision') }}
          </XFieldLabel>
          <div class="mg-revision-row">
            <XhFieldControl class="mg-revision-input">
              <XNumberInput
                :value="patchForm.expectedRevision"
                :min="1"
                :precision="0"
                disabled
              />
            </XhFieldControl>
            <XhButton
              v-if="patchForm.expectedRevision !== null"
              size="sm"
              variant="ghost"
              type="button"
              @click="clearPatchRevision"
            >
              <XhButtonLabel>{{ t('maguire.resources.patch_clear_revision') }}</XhButtonLabel>
            </XhButton>
          </div>
        </XhFieldRoot>

        <!-- 错误汇总提示：即使折叠了高级 JSON 区也能看到“至少填一项”或 JSON 错误 -->
        <p v-if="patchErrors.error('policyPatchJson')" class="xh-span-2 mg-patch-err">
          {{ patchErrors.error('policyPatchJson') }}
        </p>

        <!-- 折叠的高级 JSON 预览 / 手动编辑区 -->
        <XhCollapsibleRoot v-model:open="patchAdvancedOpen" class="xh-span-2 mg-patch-advanced">
          <XhCollapsibleTrigger as-child>
            <button type="button" class="mg-patch-advanced__toggle">
              <span class="mg-patch-advanced__title">
                <Icon :icon="patchAdvancedOpen ? 'lucide:chevron-down' : 'lucide:chevron-right'" width="14" height="14" />
                <span>{{ t('maguire.resources.patch_advanced_json_toggle') }}</span>
              </span>
              <XhTagRoot v-if="patchManualOverride" size="sm" variant="subtle" tone="warning">
                <XhTagLabel>{{ t('maguire.resources.patch_manual_mode_active') }}</XhTagLabel>
              </XhTagRoot>
            </button>
          </XhCollapsibleTrigger>
          <XhCollapsibleContent class="mg-patch-advanced__body">
            <div class="mg-patch-advanced__toolbar">
              <span class="mg-patch-advanced__hint">{{ t('maguire.resources.patch_advanced_json_manual_hint') }}</span>
              <XhButton
                v-if="patchManualOverride"
                size="sm"
                variant="outline"
                type="button"
                @click="resetPatchJsonFromForm"
              >
                <XhButtonLabel>{{ t('maguire.resources.patch_reset_from_form') }}</XhButtonLabel>
              </XhButton>
            </div>
            <XhFieldRoot :invalid="patchErrors.invalid('policyPatchJson')" @focusout="patchErrors.reveal('policyPatchJson')">
              <XhFieldControl>
                <XJsonInput
                  :value="patchForm.policyPatchJson"
                  @update:value="onManualPatchJsonChange"
                />
              </XhFieldControl>
            </XhFieldRoot>
          </XhCollapsibleContent>
        </XhCollapsibleRoot>
      </XhFormRoot>
    </XEditModal>
  </div>
</template>

<style scoped>
.mg-scroll-panel:not([hidden]) {
  overflow-y: auto;
}

.mg-run-input {
  inline-size: 13rem;
}

.mg-live-board {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding: var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-default);
  border-radius: var(--xh-shape-surface);
}

.mg-live-board__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: flex-start;
  justify-content: space-between;
}

.mg-live-board__titles {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-live-board__title-row {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-live-board__icon {
  flex-shrink: 0;
  color: var(--xh-fg-success);
}

.mg-live-board__title {
  margin: 0;
  font-size: var(--xh-font-size-md);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-live-board__subtitle {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-live-kpis {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(11rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-live-kpi {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-live-kpi__label {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-live-kpi__value {
  font-size: var(--xh-font-size-lg);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-live-kpi__meta {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-live-batches {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
}

.mg-live-batches__label {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-live-batch-list {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(22rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-live-batch {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-live-batch__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-live-batch__id {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
  min-inline-size: 0;
}

.mg-live-batch__spider {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-live-batch__run {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-live-batch__stats {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  justify-content: space-between;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
}

.mg-live-batch__muted {
  color: var(--xh-fg-muted);
}

.mg-live-progress {
  block-size: 0.375rem;
  overflow: hidden;
  background-color: var(--xh-bg-surface);
  border-radius: var(--xh-shape-pill);
}

.mg-live-progress__fill {
  block-size: 100%;
  background-color: var(--xh-fg-brand);
  border-radius: var(--xh-shape-pill);
  transition: inline-size 0.2s ease;
}

.mg-live-progress__fill.is-warn {
  background-color: var(--xh-fg-warning);
}

.mg-live-idle {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-live-idle__text {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-live-idle__icon {
  color: var(--xh-fg-success);
}

.mg-stage-inline-pills {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-blocking-tags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
}

.mg-blocking-tags--spaced {
  margin-block-start: var(--xh-space-3);
}

.mg-chart-box {
  min-block-size: 16rem;
}

.mg-patch-hint {
  margin-block-end: var(--xh-space-3);
}

.mg-revision-row {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-revision-input {
  flex: 1 1 auto;
  min-inline-size: 0;
}

.mg-patch-err {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-danger);
}

.mg-patch-advanced {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-patch-advanced__toggle {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  inline-size: 100%;
  padding: var(--xh-space-1) 0;
  font: inherit;
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
  cursor: pointer;
  background: transparent;
  border: 0;
}

.mg-patch-advanced__title {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-patch-advanced__body {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
}

.mg-patch-advanced__toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-patch-advanced__hint {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}
</style>
