<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { HeatmapValue } from '@xihan-ui/headless'
import type { JsonRecord, NormalizedRunItem } from '../../composables/maguire-helpers'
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
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerRoot,
  XhDrawerTitle,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhFunnelChartRoot,
  XhHeatmapRoot,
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
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XJsonInput, XNumberInput, XPageShell, XSegmented, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgRuns, mgSpiders } from '~/contracts'
import { useAuthStore } from '~/stores'
import { copyToClipboard, formatDate, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  extractRecordList,
  formatOptionalDurationMs,
  isActionableId,
  normalizeRunItem,
  normalizeRunProgress,
  pickNumber,
  pickString,
  pickStringArray,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type RunDetailResp = ResponseOf<'mg-runs.get'>
type WaitAgeResp = ResponseOf<'mg-runs.wait-age'>

interface SpiderOptionEntry {
  spiderId: string
  versions: string[]
}

interface OperationOption {
  operationId: string
  description: string
}

const { t, locale } = useI18n()
const route = useRoute()
const ctx = useMaguireContext()
const auth = useAuthStore()

const listGuard = createRequestGuard()
const detailGuard = createRequestGuard()
const spiderGuard = createRequestGuard()
const opGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-runs.manage'))
const canMutate = computed(() => canManage.value && ctx.hasExplicitRuntime)

const loading = ref(false)
const coverage = ref<string | null>(null)
const spiderFilter = ref('')
const stateFilter = ref<string>('all')
const runs = ref<NormalizedRunItem[]>([])

const detailOpen = ref(false)
const detailLoading = ref(false)
const detailTab = ref<'overview' | 'tasks' | 'workers'>('overview')
const activeRunId = ref<string | null>(null)
const detail = ref<RunDetailResp | null>(null)
const waitAge = ref<WaitAgeResp | null>(null)
const expectedRevision = ref<number | null>(null)
const pauseMode = ref<'Drain' | 'HardPause'>('Drain')
const idempotencyKey = ref('')
const drainPendingInfo = ref<{ rev: number | null, mode: string } | null>(null)

const createOpen = ref(false)
const createSubmitting = ref(false)
const createFormId = 'mg-create-run-form'
const createMode = ref<'single' | 'batch'>('single')
const spiderCatalog = ref<SpiderOptionEntry[]>([])
const operationOptions = ref<OperationOption[]>([])
const opsLoading = ref(false)

const createForm = reactive({
  spiderId: '',
  spiderVersion: '',
  targetName: '',
  sourceId: '',
  sealInput: true,
  payloadJson: '{}',
  batchJsonl: '{}\n{}',
})

const createErrors = useFieldErrors({
  validate: () => ({
    spiderId: createForm.spiderId.trim()
      ? ''
      : t('maguire.validation.required'),
    targetName: createForm.targetName.trim()
      ? ''
      : t('maguire.plans.operation_required'),
    payloadJson: createMode.value === 'single'
      ? jsonTextProblem(t, createForm.payloadJson)
      : (createForm.batchJsonl.trim()
          ? ''
          : t('maguire.validation.required')),
  }),
})

const appendOpen = ref(false)
const appendSubmitting = ref(false)
const appendFormId = 'mg-append-tasks-form'
const appendPayloadJson = ref('{\n  "tasks": [\n    {\n      "kind": "Operation",\n      "targetName": "",\n      "input": {}\n    }\n  ],\n  "seal": false\n}')
const appendErrors = useFieldErrors({
  validate: () => ({
    payloadJson: jsonTextProblem(t, appendPayloadJson.value),
  }),
})

const stateOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  { label: 'Running', value: 'Running' },
  { label: 'Paused', value: 'Paused' },
  { label: 'Succeeded', value: 'Succeeded' },
  { label: 'CompletedWithErrors', value: 'CompletedWithErrors' },
  { label: 'Failed', value: 'Failed' },
  { label: 'Cancelled', value: 'Cancelled' },
])

const pauseModeOptions = computed(() => [
  {
    label: t('maguire.runs.pause_drain'),
    value: 'Drain' as const,
  },
  {
    label: t('maguire.runs.pause_hard'),
    value: 'HardPause' as const,
  },
])

const createModeOptions = computed(() => [
  {
    label: t('maguire.runs.mode_single'),
    value: 'single' as const,
  },
  {
    label: t('maguire.runs.mode_batch_jsonl'),
    value: 'batch' as const,
  },
])

const spiderSelectOptions = computed(() => {
  const list = spiderCatalog.value.map(item => ({
    label: item.spiderId,
    value: item.spiderId,
  }))
  if (createForm.spiderId && !list.some(item => item.value === createForm.spiderId))
    list.unshift({ label: createForm.spiderId, value: createForm.spiderId })
  return list
})

const opSelectOptions = computed(() => operationOptions.value.map(op => ({
  label: op.description
    ? `${op.operationId} · ${op.description}`
    : op.operationId,
  value: op.operationId,
})))

/** 生成一次性幂等键，避免并发重复下发控制命令 */
function nextIdempotencyKey(action: string, runId: string): string {
  const custom = idempotencyKey.value.trim()
  if (custom)
    return custom
  const rand = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID()
    : `${Date.now()}-${Math.random().toString(16).slice(2)}`
  return `${action}-${runId}-${rand}`.slice(0, 128)
}

/** 复制 Run ID 到剪贴板 */
async function copyRunId(runId: string): Promise<void> {
  if (!isActionableId(runId))
    return
  const ok = await copyToClipboard(runId)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 拉取运行列表（适配宿主嵌套 { run, taskCounts } 结构） */
async function fetchRuns(): Promise<void> {
  const seq = listGuard.next()
  loading.value = true
  try {
    const resp = await mgRuns.list({
      ...ctx.queryContext(),
      spiderId: spiderFilter.value.trim() || null,
      state: stateFilter.value === 'all'
        ? null
        : stateFilter.value,
      limit: 50,
    })
    if (!listGuard.isLatest(seq))
      return
    coverage.value = resp.coverage
    runs.value = extractRecordList(resp.data, ['items', 'runs', 'data'])
      .map(normalizeRunItem)
      .filter((item): item is NormalizedRunItem => item !== null)
  }
  catch (error) {
    if (!listGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (listGuard.isLatest(seq))
      loading.value = false
  }
}

/** 打开运行详情工作台并拉取进度与等待时长直方图 */
async function openDetail(runId: string): Promise<void> {
  if (!isActionableId(runId))
    return
  const seq = detailGuard.next()
  activeRunId.value = runId
  detailTab.value = 'overview'
  detailOpen.value = true
  detailLoading.value = true
  drainPendingInfo.value = null
  try {
    const [runResp, ageResp] = await Promise.all([
      mgRuns.get({
        ...ctx.queryContext(),
        runId,
      }),
      mgRuns.waitAge({
        ...ctx.queryContext(),
        runId,
      }),
    ])
    if (!detailGuard.isLatest(seq))
      return
    detail.value = runResp
    waitAge.value = ageResp
    const normalized = normalizeRunItem(runResp.run)
    expectedRevision.value = normalized?.commandRevision ?? null
  }
  catch (error) {
    if (!detailGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (detailGuard.isLatest(seq))
      detailLoading.value = false
  }
}

/** 当前选中运行的元数据与真实进度模型 */
const runMeta = computed(() => {
  const normalized = normalizeRunItem(detail.value?.run)
  const progress = normalizeRunProgress(detail.value?.progress)
  return {
    runId: activeRunId.value ?? '',
    spiderId: normalized?.spiderId ?? '-',
    spiderVersion: normalized?.spiderVersion ?? '',
    sourceKind: normalized?.sourceKind ?? '',
    state: normalized?.state ?? 'Unknown',
    pauseMode: normalized?.pauseMode ?? '',
    commandRevision: normalized?.commandRevision ?? 0,
    isInputSealed: progress.isInputSealed || (normalized?.isInputSealed ?? false),
    startedAt: normalized?.startedAtUtc || normalized?.createdAtUtc || '',
    progress,
  }
})

/** Frontier 真实阶段漏斗图数据 */
const funnelData = computed(() => {
  const p = runMeta.value.progress
  return [
    {
      stage: t('maguire.runs.stage_discovered'),
      count: p.discovered,
    },
    {
      stage: t('maguire.runs.stage_ready'),
      count: p.ready,
    },
    {
      stage: t('maguire.runs.stage_running'),
      count: p.leased + p.running,
    },
    {
      stage: t('maguire.runs.stage_retry_wait'),
      count: p.retryWait,
    },
    {
      stage: t('maguire.runs.stage_unexpanded'),
      count: p.unexpanded,
    },
    {
      stage: t('maguire.runs.stage_transfer_pending'),
      count: p.transferPending,
    },
    {
      stage: t('maguire.runs.stage_completed'),
      count: p.succeeded,
    },
    {
      stage: t('maguire.runs.stage_failed'),
      count: p.dead,
    },
    {
      stage: t('maguire.runs.stage_cancelled'),
      count: p.cancelled,
    },
  ].filter(item => item.count > 0)
})

/** 可视化 #2：任务等待时长热力图（严格读取宿主 label / readyCount / retryWaitCount） */
const waitAgeModel = computed(() => {
  const raw = waitAge.value?.histogram
  const oldestWaitingMs = pickNumber(raw, ['oldestWaitingMs'], null)
  const bucketItems = extractRecordList(raw, ['buckets', 'items'])
  const columns: string[] = []
  const cells: HeatmapValue[] = []
  const readyLabel = t('maguire.runs.wait_stage_ready')
  const retryLabel = t('maguire.runs.wait_stage_retry')

  for (const item of bucketItems) {
    const label = pickString(item, ['label', 'bucket', 'range'], '')
    if (!label)
      continue
    if (!columns.includes(label))
      columns.push(label)
    const readyCount = pickNumber(item, ['readyCount'], 0) ?? 0
    const retryWaitCount = pickNumber(item, ['retryWaitCount'], 0) ?? 0
    cells.push({ row: readyLabel, column: label, value: readyCount })
    cells.push({ row: retryLabel, column: label, value: retryWaitCount })
  }

  return {
    oldestWaitingMs,
    rows: [readyLabel, retryLabel],
    columns,
    cells,
  }
})

const taskRows = computed<Array<JsonRecord & { _rowKey: string }>>(() =>
  extractRecordList(detail.value?.tasks, ['items', 'tasks', 'data']).map((row, idx) => ({
    ...row,
    _rowKey: pickString(row, ['taskId', 'id'], `task-${idx}`),
  })),
)

const workerRows = computed<Array<JsonRecord & { _rowKey: string }>>(() =>
  extractRecordList(detail.value?.workers, ['workers', 'items', 'data']).map((row, idx) => ({
    ...row,
    _rowKey: pickString(row, ['workerId', 'id'], `worker-${idx}`),
  })),
)

/** 加载 Spider 目录供创建 Run 弹窗选择 */
async function loadSpiderOptions(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    spiderCatalog.value = []
    return
  }
  const seq = spiderGuard.next()
  try {
    const resp = await mgSpiders.list({
      ...ctx.queryContext(),
    })
    if (!spiderGuard.isLatest(seq))
      return
    const bySpider = new Map<string, Set<string>>()
    for (const entry of extractRecordList(resp.data, ['items', 'spiders', 'data'])) {
      const ver = pickString(entry, ['version', 'defaultVersion'], '')
      const ids = pickStringArray(entry, ['spiderIds'])
      const targetIds = ids.length > 0
        ? ids
        : [
            pickString(entry, ['spiderId', 'id'], ''),
          ].filter(Boolean)
      for (const id of targetIds) {
        const set = bySpider.get(id) ?? new Set<string>()
        if (ver)
          set.add(ver)
        bySpider.set(id, set)
      }
    }
    spiderCatalog.value = [
      ...bySpider.entries(),
    ]
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([spiderId, versions]) => ({
        spiderId,
        versions: [...versions],
      }))
  }
  catch {
    if (!spiderGuard.isLatest(seq))
      return
    spiderCatalog.value = []
  }
}

/** 按所选 Spider 拉取真实 Operation 列表（绝不填充虚假 'crawl'） */
async function loadOperationOptions(spiderId: string, version?: string | null, preferredOp?: string): Promise<void> {
  const trimmed = spiderId.trim()
  if (!trimmed || !ctx.hasExplicitRuntime) {
    opGuard.invalidate()
    operationOptions.value = []
    return
  }
  const seq = opGuard.next()
  opsLoading.value = true
  try {
    const resp = await mgSpiders.operations({
      ...ctx.queryContext(),
      spiderId: trimmed,
      version: version || null,
    })
    if (!opGuard.isLatest(seq))
      return
    const list = extractRecordList(resp.data, ['operations', 'items', 'data'])
      .map(op => ({
        operationId: pickString(op, ['operationId', 'name', 'id'], ''),
        description: pickString(op, ['description', 'summary'], ''),
      }))
      .filter(op => op.operationId !== '')
    operationOptions.value = list
    if (preferredOp && list.some(item => item.operationId === preferredOp))
      createForm.targetName = preferredOp
    else if (!createForm.targetName && list.length > 0)
      createForm.targetName = list[0]!.operationId
  }
  catch {
    if (!opGuard.isLatest(seq))
      return
    operationOptions.value = []
  }
  finally {
    if (opGuard.isLatest(seq))
      opsLoading.value = false
  }
}

/** 弹窗内切换 Spider 时联动刷新 Operation 下拉 */
function onCreateSpiderChange(val: string | number | Array<string | number> | null): void {
  createForm.spiderId = typeof val === 'string'
    ? val
    : ''
  createForm.targetName = ''
  void loadOperationOptions(createForm.spiderId, createForm.spiderVersion || null)
}

/** 打开新建 Run 弹窗 */
function openCreate(presetSpiderId?: string, presetOperationId?: string): void {
  if (!canMutate.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  createForm.spiderId = presetSpiderId ?? spiderFilter.value
  createForm.spiderVersion = ''
  createForm.targetName = presetOperationId ?? ''
  createForm.sourceId = ''
  createForm.sealInput = true
  createForm.payloadJson = '{}'
  createForm.batchJsonl = '{}\n{}'
  createMode.value = 'single'
  createErrors.clear()
  createOpen.value = true
  void loadSpiderOptions()
  if (createForm.spiderId)
    void loadOperationOptions(createForm.spiderId, null, presetOperationId)
}

/** 构造精确对齐宿主 `CreateRunHttpRequest` 的创建载荷 */
function buildCreatePayload(): string {
  const targetName = createForm.targetName.trim()
  const sourceId = createForm.sourceId.trim()
  const rawInputs: unknown[] = createMode.value === 'single'
    ? [
        JSON.parse(createForm.payloadJson) as unknown,
      ]
    : createForm.batchJsonl.split('\n').map(line => line.trim()).filter(Boolean).map(line => JSON.parse(line) as unknown)

  const tasks = rawInputs.map(input => ({
    kind: 'Operation',
    targetName,
    input,
    ...(sourceId
      ? { sourceId }
      : {}),
  }))

  const body: Record<string, unknown> = {
    spiderId: createForm.spiderId.trim(),
    sealInput: createForm.sealInput,
    tasks,
  }
  if (createForm.spiderVersion.trim())
    body.spiderVersion = createForm.spiderVersion.trim()
  return JSON.stringify(body)
}

/** 提交创建新 Run */
async function onCreateSubmit(): Promise<void> {
  if (!canMutate.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  if (!createErrors.check())
    return
  createSubmitting.value = true
  try {
    let payloadJson: string
    try {
      payloadJson = buildCreatePayload()
    }
    catch (error) {
      toast.danger(error instanceof Error
        ? error.message
        : t('maguire.validation.invalid_json'))
      return
    }
    await runWithToast('save', () => mgRuns.create({
      ...ctx.queryContext(),
      payloadJson,
    }), () => {
      createOpen.value = false
      void fetchRuns()
    })
  }
  finally {
    createSubmitting.value = false
  }
}

/** 提交追加任务到当前运行 */
async function onAppendSubmit(): Promise<void> {
  if (!canMutate.value || !activeRunId.value || !appendErrors.check())
    return
  appendSubmitting.value = true
  try {
    await runWithToast('save', () => mgRuns.append({
      ...ctx.queryContext(),
      runId: activeRunId.value!,
      payloadJson: appendPayloadJson.value,
    }), () => {
      appendOpen.value = false
      if (activeRunId.value)
        void openDetail(activeRunId.value)
    })
  }
  finally {
    appendSubmitting.value = false
  }
}

/** 携带顶层 mode / expectedRevision / idempotencyKey 执行运行控制并诚实展示 Pending 排空态 */
async function controlRun(action: 'pause' | 'resume' | 'cancel' | 'rerun'): Promise<void> {
  if (!canMutate.value || !activeRunId.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const runId = activeRunId.value
  const title = t(`maguire.runs.confirm_${action}_title`)
  const description = t(`maguire.runs.confirm_${action}_desc`, { runId })
  const confirmed = action === 'cancel'
    ? await confirmDanger({ title, content: description })
    : await dialog.confirm({
        title,
        content: description,
        tone: action === 'pause'
          ? 'warning'
          : 'brand',
      })
  if (!confirmed)
    return

  try {
    const req = {
      ...ctx.queryContext(),
      runId,
      mode: action === 'pause'
        ? pauseMode.value
        : null,
      expectedRevision: expectedRevision.value != null && expectedRevision.value > 0
        ? expectedRevision.value
        : null,
      idempotencyKey: nextIdempotencyKey(action, runId),
    }
    const resp = action === 'pause'
      ? await mgRuns.pause(req)
      : action === 'resume'
        ? await mgRuns.resume(req)
        : action === 'cancel'
          ? await mgRuns.cancel(req)
          : await mgRuns.rerun(req)

    if (action === 'pause' && resp.isBarrierCompleted === false) {
      drainPendingInfo.value = {
        rev: resp.commandRevision ?? expectedRevision.value,
        mode: resp.pauseMode ?? pauseMode.value,
      }
      toast.warning(t('maguire.runs.drain_pending_banner', { rev: resp.commandRevision ?? '-' }))
    }
    else {
      drainPendingInfo.value = null
      toast.success(t('maguire.runs.control_success', { action }))
    }

    await Promise.all([
      fetchRuns(),
      openDetail(runId),
    ])
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

const runColumns = computed<XDataTableColumn<NormalizedRunItem>[]>(() => [
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    minWidth: 190,
    ellipsis: true,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('button', {
        type: 'button',
        class: 'mg-link-btn',
        onClick: () => openDetail(row.runId),
      }, row.runId),
      h(XhButton, {
        'size': 'sm',
        'variant': 'ghost',
        'aria-label': t('maguire.runs.copy_run_id'),
        'onClick': () => copyRunId(row.runId),
      }, () => h(Icon, { icon: 'lucide:copy', width: 13, height: 13 })),
    ]),
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 136,
    render: row => renderTag(row.state, statusTone(row.state)),
  },
  {
    key: 'commandRevision',
    title: t('maguire.runs.revision'),
    width: 84,
    align: 'right',
  },
  {
    key: 'progress',
    title: t('maguire.runs.progress'),
    width: 180,
    render: row => `${row.succeededCount}/${row.totalMaterializedTaskCount} · A:${row.activeTaskCount} · D:${row.deadCount}`,
  },
  {
    key: 'startedAtUtc',
    title: t('maguire.runs.started_at'),
    width: 156,
    render: row => formatDate(row.startedAtUtc || row.createdAtUtc),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 108,
    fixed: 'right',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'subtle',
      onClick: () => openDetail(row.runId),
    }, () => t('maguire.common.inspect')),
  },
])

const taskColumns = computed<XDataTableColumn<JsonRecord>[]>(() => [
  {
    key: 'taskId',
    title: t('maguire.failures.task_id'),
    minWidth: 140,
    render: row => pickString(row, ['taskId', 'id'], '-'),
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 110,
    render: row => renderTag(pickString(row, ['state', 'status'], '-'), statusTone(pickString(row, ['state', 'status']))),
  },
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 120,
    render: row => pickString(row, ['workerId', 'assignedWorker'], '-'),
  },
  {
    key: 'attemptEpoch',
    title: t('maguire.failures.attempt_epoch'),
    width: 110,
    render: row => String(pickNumber(row, ['attemptEpoch', 'attempt', 'attempts'], 0) ?? 0),
  },
])

const workerColumns = computed<XDataTableColumn<JsonRecord>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 150,
    render: row => pickString(row, ['workerId', 'id', 'name'], '-'),
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 110,
    render: row => renderTag(pickString(row, ['state', 'status'], 'Online'), statusTone(pickString(row, ['state', 'status'], 'Online'))),
  },
  {
    key: 'executing',
    title: t('maguire.runs.active_tasks'),
    width: 110,
    render: row => String(pickNumber(row, ['executing', 'activeTasks', 'inFlight'], 0) ?? 0),
  },
])

watch(() => ctx.runtimeCode, () => {
  // 切换运行域时清空详情与弹窗，避免跨运行域误写
  detailGuard.invalidate()
  detailOpen.value = false
  activeRunId.value = null
  detail.value = null
  waitAge.value = null
  drainPendingInfo.value = null
  createOpen.value = false
  appendOpen.value = false
  void fetchRuns()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchRuns()
})

onMounted(() => {
  const qRuntime = typeof route.query.runtimeCode === 'string'
    ? route.query.runtimeCode
    : null
  if (qRuntime && qRuntime !== ctx.runtimeCode)
    ctx.setRuntimeCode(qRuntime)
  const qTenant = typeof route.query.targetTenantId === 'string'
    ? route.query.targetTenantId
    : null
  if (qTenant)
    ctx.setTargetTenantId(qTenant)

  void fetchRuns()
  const qRunId = typeof route.query.runId === 'string'
    ? route.query.runId
    : null
  const qSpiderId = typeof route.query.spiderId === 'string'
    ? route.query.spiderId
    : undefined
  const qOperationId = typeof route.query.operationId === 'string'
    ? route.query.operationId
    : undefined
  if (isActionableId(qRunId))
    void openDetail(qRunId)
  else if (route.query.action === 'create' && canManage.value && ctx.hasExplicitRuntime)
    openCreate(qSpiderId, qOperationId)
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.runs.title')"
        :coverage="coverage"
        :show-range="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton
            v-if="canManage"
            size="sm"
            variant="solid"
            :disabled="!ctx.hasExplicitRuntime"
            @click="openCreate()"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.runs.create_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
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

      <MaguirePageCard
        icon="lucide:play-circle"
        :title="t('maguire.runs.list_title')"
        :subtitle="t('maguire.runs.list_desc')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="spiderFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.runs.spider_filter_placeholder')"
              @enter="fetchRuns"
            />
            <XSelect
              v-model:value="stateFilter"
              :options="stateOptions"
              class="mg-state-select"
              :aria-label="t('maguire.common.status')"
            />
            <XhButton size="sm" variant="outline" @click="fetchRuns">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XDataTable
          :columns="runColumns"
          :data="runs"
          row-key="runId"
          :loading="loading"
        />
      </MaguirePageCard>
    </div>

    <!-- 运行详情工作台抽屉 -->
    <XhDrawerRoot v-model:open="detailOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>
          <div class="mg-drawer-title-row">
            <span>{{ t('maguire.runs.detail_title') }} · {{ runMeta.runId }}</span>
            <XhButton
              v-if="isActionableId(runMeta.runId)"
              size="sm"
              variant="ghost"
              @click="copyRunId(runMeta.runId)"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:copy" width="13" height="13" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
            </XhButton>
          </div>
        </XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div class="xh-loading-stage" :class="{ 'is-loading': detailLoading }">
          <div class="xh-loading-stage__veil">
            <XhSpinner />
          </div>

          <div class="mg-drawer-stack">
            <XhAlertRoot v-if="drainPendingInfo" tone="warning" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:hourglass" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>
                  {{ t('maguire.runs.drain_pending_banner', { rev: drainPendingInfo.rev ?? '-' }) }} ({{ drainPendingInfo.mode }})
                </XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <XhDescriptionsRoot :columns="3" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.spiders.spider_id') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ runMeta.spiderId }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.common.status') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>
                  <XhTagRoot variant="subtle" size="sm" :tone="statusTone(runMeta.state)">
                    <XhTagLabel>{{ runMeta.state }}</XhTagLabel>
                  </XhTagRoot>
                </XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runs.revision') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ runMeta.commandRevision }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runs.source_kind') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ runMeta.sourceKind || '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.packages.version') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ runMeta.spiderVersion || '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runs.input_sealed') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>
                  <XhTagRoot variant="subtle" size="sm" :tone="runMeta.isInputSealed ? 'success' : 'warning'">
                    <XhTagLabel>{{ runMeta.isInputSealed ? t('maguire.runs.input_sealed') : t('maguire.runs.input_open') }}</XhTagLabel>
                  </XhTagRoot>
                </XhDescriptionsValue>
              </XhDescriptionsItem>
            </XhDescriptionsRoot>

            <!-- 乐观并发控制栏 -->
            <div v-if="canManage" class="mg-control-bar">
              <div class="mg-control-inputs">
                <XNumberInput
                  v-model:value="expectedRevision"
                  :min="0"
                  :precision="0"
                  class="mg-rev-input"
                  :placeholder="t('maguire.runs.expected_revision')"
                />
                <XSegmented v-model:value="pauseMode" :options="pauseModeOptions" />
                <XInput
                  v-model:value="idempotencyKey"
                  clearable
                  class="mg-reason-input"
                  :placeholder="t('maguire.runs.idempotency_key')"
                />
              </div>
              <div class="mg-control-buttons">
                <XhButton size="sm" variant="outline" tone="warning" :disabled="!ctx.hasExplicitRuntime" @click="controlRun('pause')">
                  <XhButtonLabel>{{ t('maguire.runs.action_pause') }}</XhButtonLabel>
                </XhButton>
                <XhButton size="sm" variant="subtle" tone="success" :disabled="!ctx.hasExplicitRuntime" @click="controlRun('resume')">
                  <XhButtonLabel>{{ t('maguire.runs.action_resume') }}</XhButtonLabel>
                </XhButton>
                <XhButton size="sm" variant="outline" tone="danger" :disabled="!ctx.hasExplicitRuntime" @click="controlRun('cancel')">
                  <XhButtonLabel>{{ t('maguire.runs.action_cancel') }}</XhButtonLabel>
                </XhButton>
                <XhButton size="sm" variant="outline" :disabled="!ctx.hasExplicitRuntime" @click="appendOpen = true">
                  <XhButtonLabel>{{ t('maguire.runs.action_append') }}</XhButtonLabel>
                </XhButton>
                <XhButton size="sm" variant="subtle" :disabled="!ctx.hasExplicitRuntime" @click="controlRun('rerun')">
                  <XhButtonLabel>{{ t('maguire.runs.action_rerun_scrubbed') }}</XhButtonLabel>
                </XhButton>
              </div>
            </div>

            <XhTabsRoot v-model:value="detailTab" variant="line">
              <XhTabsList>
                <XhTabsTrigger value="overview">
                  {{ t('maguire.runs.tab_funnel_waitage') }}
                </XhTabsTrigger>
                <XhTabsTrigger value="tasks">
                  {{ t('maguire.runs.tab_tasks') }} ({{ taskRows.length }})
                </XhTabsTrigger>
                <XhTabsTrigger value="workers">
                  {{ t('maguire.runs.tab_workers') }} ({{ workerRows.length }})
                </XhTabsTrigger>
                <XhTabsIndicator />
              </XhTabsList>

              <XhTabsContent value="overview" class="mg-tab-body">
                <MaguirePageCard
                  icon="lucide:filter"
                  :title="t('maguire.runs.viz_funnel_title')"
                  :empty="!funnelData.length"
                >
                  <XhFunnelChartRoot
                    :data="funnelData"
                    name-field="stage"
                    value-field="count"
                    :locale="locale"
                    :aria-label="t('maguire.runs.viz_funnel_title')"
                  />
                </MaguirePageCard>

                <MaguirePageCard
                  icon="lucide:hourglass"
                  :title="t('maguire.runs.viz_wait_age_title')"
                  :subtitle="t('maguire.runs.viz_wait_age_desc')"
                  :empty="!waitAgeModel.cells.length"
                >
                  <template #extra>
                    <XhTagRoot variant="subtle" size="sm" tone="warning">
                      <XhTagLabel>{{ t('maguire.runs.oldest_waiting') }}: {{ formatOptionalDurationMs(waitAgeModel.oldestWaitingMs, t('maguire.common.uncollected')) }}</XhTagLabel>
                    </XhTagRoot>
                  </template>
                  <div class="mg-heatmap-scroll">
                    <XhHeatmapRoot
                      variant="matrix"
                      :rows="waitAgeModel.rows"
                      :columns="waitAgeModel.columns"
                      :value="waitAgeModel.cells"
                      continuous
                      palette="orange"
                      :locale="locale"
                      :aria-label="t('maguire.runs.viz_wait_age_title')"
                    />
                  </div>
                </MaguirePageCard>

                <XJsonBlock v-if="detail?.run" :raw="toPrettyJson(detail.run)" :default-expanded-depth="1" max-height="14rem" />
              </XhTabsContent>

              <XhTabsContent value="tasks" class="mg-tab-body">
                <XDataTable
                  :columns="taskColumns"
                  :data="taskRows"
                  row-key="_rowKey"
                  size="sm"
                />
              </XhTabsContent>

              <XhTabsContent value="workers" class="mg-tab-body">
                <XDataTable
                  :columns="workerColumns"
                  :data="workerRows"
                  row-key="_rowKey"
                  size="sm"
                />
              </XhTabsContent>
            </XhTabsRoot>
          </div>
        </div>
      </XhDrawerContent>
    </XhDrawerRoot>

    <!-- 新建 Run 弹窗 -->
    <XEditModal
      v-model:show="createOpen"
      :title="t('maguire.runs.create_title')"
      :loading="createSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="createFormId"
      :width="680"
    >
      <XhFormRoot :id="createFormId" class="xh-edit-form-grid" novalidate @submit="onCreateSubmit">
        <XhFieldRoot :invalid="createErrors.invalid('spiderId')" required @focusout="createErrors.reveal('spiderId')">
          <XFieldLabel>{{ t('maguire.spiders.spider_id') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect
              v-if="spiderSelectOptions.length > 0"
              :value="createForm.spiderId"
              :options="spiderSelectOptions"
              @update:value="onCreateSpiderChange"
            />
            <XInput
              v-else
              v-model:value="createForm.spiderId"
              clearable
              @blur="() => loadOperationOptions(createForm.spiderId, createForm.spiderVersion || null)"
            />
          </XhFieldControl>
          <XhFieldErrorText>{{ createErrors.error('spiderId') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="createErrors.invalid('targetName')" required @focusout="createErrors.reveal('targetName')">
          <XFieldLabel>{{ t('maguire.runs.operation_name') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect
              v-if="opSelectOptions.length > 0"
              v-model:value="createForm.targetName"
              :options="opSelectOptions"
              :loading="opsLoading"
              :placeholder="t('maguire.runs.operation_placeholder')"
            />
            <XInput
              v-else
              v-model:value="createForm.targetName"
              clearable
              :placeholder="t('maguire.runs.operations_empty')"
            />
          </XhFieldControl>
          <XhFieldErrorText>{{ createErrors.error('targetName') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.runs.spider_version') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="createForm.spiderVersion" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.runs.source_id') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="createForm.sourceId" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.runs.input_mode') }}</XFieldLabel>
          <XhFieldControl>
            <XSegmented v-model:value="createMode" :options="createModeOptions" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.runs.seal_input') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="createForm.sealInput" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot v-if="createMode === 'single'" class="xh-span-2" :invalid="createErrors.invalid('payloadJson')" required @focusout="createErrors.reveal('payloadJson')">
          <XFieldLabel>{{ t('maguire.runs.payload_json') }}</XFieldLabel>
          <XhFieldControl>
            <XJsonInput v-model:value="createForm.payloadJson" />
          </XhFieldControl>
          <XhFieldErrorText>{{ createErrors.error('payloadJson') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot v-else class="xh-span-2" :invalid="createErrors.invalid('payloadJson')" required @focusout="createErrors.reveal('payloadJson')">
          <XFieldLabel :help="t('maguire.runs.batch_jsonl_help')">
            {{ t('maguire.runs.batch_jsonl') }}
          </XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="createForm.batchJsonl" type="textarea" :rows="6" />
          </XhFieldControl>
          <XhFieldErrorText>{{ createErrors.error('payloadJson') }}</XhFieldErrorText>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- 追加任务弹窗 -->
    <XEditModal
      v-model:show="appendOpen"
      :title="t('maguire.runs.append_title')"
      :loading="appendSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="appendFormId"
      :width="620"
    >
      <XhFormRoot :id="appendFormId" class="xh-edit-form-grid" novalidate @submit="onAppendSubmit">
        <XhFieldRoot class="xh-span-2" :invalid="appendErrors.invalid('payloadJson')" required @focusout="appendErrors.reveal('payloadJson')">
          <XFieldLabel>{{ t('maguire.runs.append_payload') }}</XFieldLabel>
          <XhFieldControl>
            <XJsonInput v-model:value="appendPayloadJson" />
          </XhFieldControl>
          <XhFieldErrorText>{{ appendErrors.error('payloadJson') }}</XhFieldErrorText>
        </XhFieldRoot>
      </XhFormRoot>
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

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 13rem;
}

.mg-state-select {
  inline-size: 12rem;
}

.mg-drawer-title-row {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-drawer-stack,
.mg-tab-body {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding-block-start: var(--xh-space-2);
}

.mg-control-bar {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-control-inputs,
.mg-control-buttons {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-rev-input {
  inline-size: 8rem;
}

.mg-reason-input {
  flex: 1;
  min-inline-size: 12rem;
}

.mg-heatmap-scroll {
  overflow-x: auto;
}

:deep(.mg-cell-inline) {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
}

:deep(.mg-link-btn) {
  padding: 0;
  font-family: var(--xh-font-family-mono);
  color: var(--xh-fg-brand);
  cursor: pointer;
  background-color: transparent;
  border: 0;
}

:deep(.mg-link-btn:hover) {
  text-decoration: underline;
}
</style>
