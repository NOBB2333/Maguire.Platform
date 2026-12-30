<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries, HeatmapValue } from '@xihan-ui/headless'
import type { JsonRecord, NormalizedAttemptItem, NormalizedFailureItem, NormalizedRunItem } from '../../composables/maguire-helpers'
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource, XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonIndicator,
  XhButtonLabel,
  XhButtonPrefix,
  XhCartesianChartRoot,
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDialogBody,
  XhDialogContent,
  XhDialogFooter,
  XhDialogHeader,
  XhDialogRoot,
  XhDialogTitle,
  XhDrawerBody,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerHeader,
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
import { useRoute, useRouter } from 'vue-router'
import { renderTag, SchemaPage, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XJsonInput, XNumberInput, XSegmented, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgFailures, mgRuns, mgSpiders, toSchemaPageResult } from '~/contracts'
import { useAuthStore } from '~/stores'
import { copyToClipboard, formatDate, formatFileSize, jsonTextProblem } from '~/utils'
import HttpTraceInspector from '../../components/HttpTraceInspector.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  extractRecordList,
  formatOptionalDurationMs,
  isActionableId,
  normalizeAttemptItem,
  normalizeFailureItem,
  normalizeRunItem,
  normalizeRunProgress,
  pickNumber,
  pickString,
  pickStringArray,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'
import { buildAttemptWaterfall } from '../../composables/waterfall'

type RunDetailResp = ResponseOf<'mg-runs.get'>
type WaitAgeResp = ResponseOf<'mg-runs.wait-age'>
type PreviewResp = ResponseOf<'mg-failures.preview-replay'>
type ExecuteResp = ResponseOf<'mg-failures.execute-replay'>

interface SpiderOptionEntry {
  spiderId: string
  versions: string[]
}

interface OperationOption {
  operationId: string
  description: string
}

/**
 * 运行与失败双页签 SchemaPage：Tab 1 采集运行工作台；Tab 2 失败任务、受控重放与真实累加偏移瀑布图
 */
defineOptions({ name: 'MaguireRunsView' })

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const auth = useAuthStore()

const detailGuard = createRequestGuard()
const spiderGuard = createRequestGuard()
const opGuard = createRequestGuard()
const previewGuard = createRequestGuard()
const attemptGuard = createRequestGuard()

const canManageRuns = computed(() => auth.can('maguire.mg-runs.manage'))
const canMutateRuns = computed(() => canManageRuns.value && ctx.hasExplicitRuntime)
const canReadFailures = computed(() => auth.can('maguire.mg-failures.read'))
const canManageFailures = computed(() => auth.can('maguire.mg-failures.manage'))

const runsPageRef = ref<SchemaPageInstance | null>(null)
const failuresPageRef = ref<SchemaPageInstance | null>(null)

const activeTopTab = ref<'runs' | 'failures'>('runs')
const runsLoading = ref(false)
const failuresLoading = ref(false)
const runsCoverage = ref<string | null>(null)
const failuresCoverage = ref<string | null>(null)

const asRun = (row: object) => row as NormalizedRunItem
const asFailure = (row: object) => row as NormalizedFailureItem

// ── 运行详情工作台状态 ─────────────────────────────────────────
const detailOpen = ref(false)
const detailLoading = ref(false)
const detailTab = ref<'overview' | 'tasks' | 'traces' | 'workers'>('overview')
const activeRunId = ref<string | null>(null)
const detail = ref<RunDetailResp | null>(null)
const waitAge = ref<WaitAgeResp | null>(null)
const traceTaskFilter = ref<string | null>(null)
const tasksPage = ref(1)
const tasksPageSize = ref(10)

const showAdvancedControls = ref(false)
const expectedRevision = ref<number | null>(null)
const pauseMode = ref<'Drain' | 'HardPause'>('Drain')
const idempotencyKey = ref('')
const drainPendingInfo = ref<{ rev: number | null, mode: string } | null>(null)

// ── 新建运行与追加任务状态 ─────────────────────────────────────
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

// ── 失败排查与受控重放状态 ─────────────────────────────────────
const lastFailureFilters = ref<{
  mode: 'current' | 'history'
  runId: string | null
  spiderId: string | null
  businessKey: string | null
}>({
  mode: 'current',
  runId: null,
  spiderId: null,
  businessKey: null,
})

const replayModalOpen = ref(false)
const previewLoading = ref(false)
const previewResult = ref<PreviewResp | null>(null)
const previewTaskIds = ref<string[]>([])
const replayReason = ref('')
const executeLoading = ref(false)
const executeResult = ref<ExecuteResp | null>(null)

const attemptDrawerOpen = ref(false)
const attemptTab = ref<'waterfall' | 'trace'>('waterfall')
const attemptLoading = ref(false)
const activeFailure = ref<NormalizedFailureItem | null>(null)
const attempts = ref<NormalizedAttemptItem[]>([])
const selectedAttemptIndex = ref(0)

const stateOptions = computed(() => [
  { label: 'Running', value: 'Running' },
  { label: 'Paused', value: 'Paused' },
  { label: 'Succeeded', value: 'Succeeded' },
  { label: 'CompletedWithErrors', value: 'CompletedWithErrors' },
  { label: 'Failed', value: 'Failed' },
  { label: 'Cancelled', value: 'Cancelled' },
])

const failureModeOptions = computed(() => [
  {
    label: t('maguire.failures.mode_current_dead'),
    value: 'current',
  },
  {
    label: t('maguire.failures.mode_history'),
    value: 'history',
  },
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

function nextIdempotencyKey(action: string, runId: string): string {
  const custom = idempotencyKey.value.trim()
  if (custom)
    return custom
  const rand = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID()
    : `${Date.now()}-${Math.random().toString(16).slice(2)}`
  return `${action}-${runId}-${rand}`.slice(0, 128)
}

function reloadRuns(): void {
  void runsPageRef.value?.reload()
}

function reloadFailures(): void {
  void failuresPageRef.value?.reload()
}

async function copyRunId(runId: string): Promise<void> {
  if (!isActionableId(runId))
    return
  const ok = await copyToClipboard(runId)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 从 Run 列表跳转到采集数据集页面 */
function viewRunData(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/results', query })
}

function openTaskTraces(taskId: string): void {
  traceTaskFilter.value = taskId
  detailTab.value = 'traces'
}

// ── SchemaPage 资源适配器：Runs & Failures ────────────────────
const runsResource: SchemaResource<NormalizedRunItem> = {
  page: async (params: SchemaQueryParams) => {
    runsLoading.value = true
    try {
      const spiderId = typeof params.filters.spiderId === 'string'
        ? params.filters.spiderId.trim() || null
        : null
      const state = typeof params.filters.state === 'string' && params.filters.state.trim()
        ? params.filters.state.trim()
        : null
      const resp = await mgRuns.list({
        ...ctx.queryContext(),
        spiderId,
        state,
        limit: 100,
      })
      runsCoverage.value = resp.coverage
      const mapped = extractRecordList(resp.data, ['items', 'runs', 'data'])
        .map(normalizeRunItem)
        .filter((item): item is NormalizedRunItem => item !== null)
      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: mapped.slice(start, start + params.pageSize),
        total: mapped.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      runsLoading.value = false
    }
  },
}

const failuresResource: SchemaResource<NormalizedFailureItem> = {
  page: async (params: SchemaQueryParams) => {
    failuresLoading.value = true
    try {
      const mode = params.filters.viewMode === 'history'
        ? 'history'
        : 'current'
      const spiderId = typeof params.filters.spiderId === 'string'
        ? params.filters.spiderId.trim() || null
        : null
      const runId = typeof params.filters.runId === 'string'
        ? params.filters.runId.trim() || null
        : null
      const businessKey = typeof params.filters.businessKey === 'string'
        ? params.filters.businessKey.trim() || null
        : null
      lastFailureFilters.value = { mode, runId, spiderId, businessKey }
      const resp = await mgFailures.list({
        ...ctx.queryContext(),
        mode,
        runId,
        spiderId,
        businessKey,
        limit: 100,
      })
      failuresCoverage.value = resp.coverage
      const mapped = extractRecordList(resp.data, ['items', 'failures', 'tasks', 'data'])
        .map((item, idx) => normalizeFailureItem(item, idx))
      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: mapped.slice(start, start + params.pageSize),
        total: mapped.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      failuresLoading.value = false
    }
  },
}

const runFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    dataType: 'string',
    minWidth: 210,
    ellipsis: true,
    order: 1,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('button', {
        type: 'button',
        class: 'mg-link-btn',
        onClick: () => openDetail(asRun(row).runId),
      }, asRun(row).runId),
      h(XhButton, {
        'size': 'sm',
        'variant': 'ghost',
        'aria-label': t('maguire.runs.copy_run_id'),
        'onClick': () => copyRunId(asRun(row).runId),
      }, () => h(Icon, { icon: 'lucide:copy', width: 13, height: 13 })),
    ]),
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.runs.spider_filter_placeholder'),
    minWidth: 160,
    ellipsis: true,
    order: 2,
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: stateOptions.value,
    width: 148,
    order: 3,
    render: row => renderTag(asRun(row).state, statusTone(asRun(row).state)),
  },
  {
    key: 'totalMaterializedTaskCount',
    title: t('maguire.runs.progress'),
    dataType: 'number',
    minWidth: 220,
    order: 4,
    render: (raw) => {
      const row = asRun(raw)
      const pct = row.totalMaterializedTaskCount > 0
        ? Math.min(100, Math.round((row.succeededCount / row.totalMaterializedTaskCount) * 100))
        : 0
      return h('div', { class: 'mg-progress-cell' }, [
        h('div', { class: 'mg-progress-text' }, [
          h('span', null, t('maguire.runs.progress_summary', {
            ok: row.succeededCount,
            total: row.totalMaterializedTaskCount,
          })),
          ...(row.activeTaskCount > 0
            ? [
                renderTag(t('maguire.runs.progress_active_tag', { count: row.activeTaskCount }), 'info'),
              ]
            : []),
          ...(row.deadCount > 0
            ? [
                renderTag(t('maguire.runs.progress_dead_tag', { count: row.deadCount }), 'danger'),
              ]
            : []),
        ]),
        h('div', { class: 'mg-progress-track' }, [
          h('div', {
            class: row.deadCount > 0
              ? 'mg-progress-fill mg-progress-fill--warn'
              : 'mg-progress-fill',
            style: { inlineSize: `${pct}%` },
          }),
        ]),
      ])
    },
  },
  {
    key: 'startedAtUtc',
    title: t('maguire.runs.started_at'),
    dataType: 'datetime',
    minWidth: 164,
    order: 5,
    render: row => formatDate(asRun(row).startedAtUtc || asRun(row).createdAtUtc),
  },
  {
    key: 'spiderVersion',
    title: t('maguire.packages.version'),
    dataType: 'string',
    visible: false,
    width: 112,
    order: 6,
  },
  {
    key: 'sourceKind',
    title: t('maguire.runs.source_kind'),
    dataType: 'string',
    visible: false,
    width: 120,
    order: 7,
  },
  {
    key: 'commandRevision',
    title: t('maguire.runs.revision'),
    dataType: 'number',
    visible: false,
    width: 96,
    order: 8,
  },
])

const runsSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.runs.list',
  pageName: t('maguire.runs.list_title'),
  rowKey: 'runId',
  fields: runFields.value,
  resource: runsResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.runs.create_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-runs.manage',
    },
    {
      key: 'inspect',
      title: t('maguire.runs.detail_title'),
      scope: 'row',
      icon: 'lucide:layout-dashboard',
    },
    {
      key: 'traces',
      title: t('maguire.runs.tab_traces'),
      scope: 'row',
      icon: 'lucide:radar',
    },
    {
      key: 'viewData',
      title: t('maguire.runs.view_data'),
      scope: 'row',
      icon: 'lucide:database',
    },
    {
      key: 'rerun',
      title: t('maguire.runs.action_rerun_scrubbed'),
      scope: 'row',
      icon: 'lucide:rotate-ccw',
      confirm: true,
      confirmText: row => t('maguire.runs.confirm_rerun_desc', { runId: asRun(row).runId }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-runs.manage',
    },
  ],
}))

const failureFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'viewMode',
    title: t('maguire.common.status'),
    dataType: 'enum',
    visible: false,
    searchable: true,
    options: failureModeOptions.value,
    order: 0,
  },
  {
    key: 'taskId',
    title: t('maguire.failures.task_id'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asFailure(row).taskId),
  },
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.failures.run_id_placeholder'),
    minWidth: 148,
    ellipsis: true,
    order: 2,
    render: row => isActionableId(asFailure(row).runId)
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn',
          onClick: () => jumpToRunWorkbench(asFailure(row).runId),
        }, asFailure(row).runId)
      : '-',
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.failures.spider_id_placeholder'),
    minWidth: 132,
    ellipsis: true,
    order: 3,
  },
  {
    key: 'businessKey',
    title: t('maguire.failures.business_key'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.failures.business_key_placeholder'),
    minWidth: 128,
    ellipsis: true,
    order: 4,
  },
  {
    key: 'currentTaskState',
    title: t('maguire.common.status'),
    dataType: 'enum',
    width: 112,
    order: 5,
    render: row => renderTag(asFailure(row).currentTaskState, statusTone(asFailure(row).currentTaskState)),
  },
  {
    key: 'errorCategory',
    title: t('maguire.failures.error_category'),
    dataType: 'enum',
    width: 132,
    order: 6,
    render: row => renderTag(asFailure(row).errorCategory, 'danger'),
  },
  {
    key: 'attemptEpoch',
    title: t('maguire.failures.attempt_epoch'),
    dataType: 'number',
    visible: false,
    width: 96,
    order: 7,
  },
  {
    key: 'errorMessage',
    title: t('maguire.failures.error_message'),
    dataType: 'string',
    minWidth: 190,
    ellipsis: true,
    order: 8,
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.failures.failed_at'),
    dataType: 'datetime',
    minWidth: 158,
    order: 9,
    render: row => formatDate(asFailure(row).occurredAtUtc),
  },
])

const failuresSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.runs.failures',
  pageName: t('maguire.failures.list_title'),
  rowKey: 'rowKey',
  fields: failureFields.value,
  resource: failuresResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'batchReplay',
      title: t('maguire.failures.replay_barrier_title'),
      scope: 'page',
      tone: 'warning',
      icon: 'lucide:rotate-ccw',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-failures.manage',
    },
    {
      key: 'replay',
      title: t('maguire.failures.replay_barrier_title'),
      scope: 'batch',
      tone: 'warning',
      icon: 'lucide:rotate-ccw',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-failures.manage',
    },
    {
      key: 'inspectWaterfall',
      title: t('maguire.failures.inspect_waterfall'),
      scope: 'row',
      icon: 'lucide:bar-chart-horizontal',
    },
    {
      key: 'inspectTrace',
      title: t('maguire.runs.tab_traces'),
      scope: 'row',
      icon: 'lucide:radar',
    },
    {
      key: 'jumpRun',
      title: t('maguire.runs.detail_title'),
      scope: 'row',
      icon: 'lucide:arrow-up-right',
      visible: row => isActionableId(asFailure(row).runId),
    },
  ],
}))

function jumpToRunWorkbench(runId: string): void {
  if (!isActionableId(runId))
    return
  activeTopTab.value = 'runs'
  void openDetail(runId, 'overview')
}

function onRunsAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRun(payload.row)
    : undefined
  switch (payload.key) {
    case 'create':
      openCreate()
      break
    case 'inspect':
      if (row)
        void openDetail(row.runId, 'overview')
      break
    case 'traces':
      if (row)
        void openDetail(row.runId, 'traces')
      break
    case 'viewData':
      if (row)
        viewRunData(row.runId)
      break
    case 'rerun':
      if (row)
        void rerunDirectly(row.runId)
      break
  }
}

function onFailuresAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asFailure(payload.row)
    : undefined
  switch (payload.key) {
    case 'batchReplay':
      void openReplayModal([])
      break
    case 'replay':
      void openReplayModal((payload.rows ?? []).map(item => asFailure(item).taskId))
      break
    case 'inspectWaterfall':
      if (row)
        void openAttempts(row, 'waterfall')
      break
    case 'inspectTrace':
      if (row)
        void openAttempts(row, 'trace')
      break
    case 'jumpRun':
      if (row)
        jumpToRunWorkbench(row.runId)
      break
  }
}

// ── 运行详情与控制 ─────────────────────────────────────────────
async function openDetail(runId: string, initialTab: 'overview' | 'tasks' | 'traces' | 'workers' = 'overview'): Promise<void> {
  if (!isActionableId(runId))
    return
  const seq = detailGuard.next()
  activeRunId.value = runId
  traceTaskFilter.value = null
  detailTab.value = initialTab
  tasksPage.value = 1
  detailOpen.value = true
  detailLoading.value = true
  drainPendingInfo.value = null
  showAdvancedControls.value = false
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

async function rerunDirectly(runId: string): Promise<void> {
  if (!canMutateRuns.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  try {
    await mgRuns.rerun({
      ...ctx.queryContext(),
      runId,
      mode: null,
      expectedRevision: null,
      idempotencyKey: nextIdempotencyKey('rerun', runId),
    })
    toast.success(t('maguire.runs.control_success', { action: 'rerun' }))
    reloadRuns()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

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

const pagedTaskRows = computed(() => {
  if (taskRows.value.length <= 10)
    return taskRows.value
  const start = (tasksPage.value - 1) * tasksPageSize.value
  return taskRows.value.slice(start, start + tasksPageSize.value)
})

const workerRows = computed<Array<JsonRecord & { _rowKey: string }>>(() =>
  extractRecordList(detail.value?.workers, ['workers', 'items', 'data']).map((row, idx) => ({
    ...row,
    _rowKey: pickString(row, ['workerId', 'id'], `worker-${idx}`),
  })),
)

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

function onCreateSpiderChange(val: string | number | Array<string | number> | null): void {
  createForm.spiderId = typeof val === 'string'
    ? val
    : ''
  createForm.targetName = ''
  void loadOperationOptions(createForm.spiderId, createForm.spiderVersion || null)
}

function openCreate(presetSpiderId?: string, presetOperationId?: string): void {
  if (!canMutateRuns.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  createForm.spiderId = presetSpiderId ?? ''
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

async function onCreateSubmit(): Promise<void> {
  if (!canMutateRuns.value) {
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
      reloadRuns()
    })
  }
  finally {
    createSubmitting.value = false
  }
}

async function onAppendSubmit(): Promise<void> {
  if (!canMutateRuns.value || !activeRunId.value || !appendErrors.check())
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

async function controlRun(action: 'pause' | 'resume' | 'cancel' | 'rerun'): Promise<void> {
  if (!canMutateRuns.value || !activeRunId.value) {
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

    reloadRuns()
    await openDetail(runId)
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

// ── 失败受控重放（Dry-Run 预览 → 审计原因 → 执行） ─────────────
const lockedBatchTaskIds = ref<string[]>([])

async function openReplayModal(explicitTaskIds: string[]): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  lockedBatchTaskIds.value = [
    ...new Set(explicitTaskIds.filter(isActionableId)),
  ]
  previewResult.value = null
  previewTaskIds.value = []
  replayReason.value = ''
  executeResult.value = null
  replayModalOpen.value = true
  await runDryRunPreview()
}

async function runDryRunPreview(): Promise<void> {
  const seq = previewGuard.next()
  previewLoading.value = true
  try {
    const resp = await mgFailures.previewReplay({
      ...ctx.queryContext(),
      ...lastFailureFilters.value,
      maxTasks: Math.max(lockedBatchTaskIds.value.length, 50),
    })
    if (!previewGuard.isLatest(seq))
      return
    previewResult.value = resp
    previewTaskIds.value = lockedBatchTaskIds.value.length > 0
      ? [...lockedBatchTaskIds.value]
      : [
          ...new Set(resp.sampleTaskIds),
        ]
  }
  catch (error) {
    if (!previewGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (previewGuard.isLatest(seq))
      previewLoading.value = false
  }
}

const canExecuteReplay = computed(() =>
  canManageFailures.value
  && ctx.hasExplicitRuntime
  && previewResult.value !== null
  && previewTaskIds.value.length > 0
  && replayReason.value.trim().length > 0,
)

async function executeControlledReplay(): Promise<void> {
  if (!canExecuteReplay.value)
    return
  executeLoading.value = true
  try {
    const resp = await mgFailures.executeReplay({
      ...ctx.queryContext(),
      taskIds: [...previewTaskIds.value],
      reason: replayReason.value.trim(),
    })
    executeResult.value = resp
    toast.success(t('maguire.failures.replay_done', { ok: resp.succeededCount, fail: resp.failedCount }))
    failuresPageRef.value?.clearSelection()
    replayModalOpen.value = false
    reloadFailures()
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    executeLoading.value = false
  }
}

// ── 单任务尝试瀑布图（真实累加偏移 [startMs, endMs]） ───────────
async function openAttempts(row: NormalizedFailureItem, tab: 'waterfall' | 'trace' = 'waterfall'): Promise<void> {
  const seq = attemptGuard.next()
  activeFailure.value = row
  attemptTab.value = tab
  selectedAttemptIndex.value = 0
  attemptDrawerOpen.value = true
  attemptLoading.value = true
  attempts.value = []
  try {
    const resp = await mgFailures.attempts({
      ...ctx.queryContext(),
      taskId: row.taskId,
    })
    if (!attemptGuard.isLatest(seq))
      return
    attempts.value = extractRecordList(resp.data, ['attempts', 'items', 'data'])
      .map((item, idx) => normalizeAttemptItem(item, idx))
  }
  catch (error) {
    if (!attemptGuard.isLatest(seq))
      return
    toastLoadFailed(error)
    attempts.value = []
  }
  finally {
    if (attemptGuard.isLatest(seq))
      attemptLoading.value = false
  }
}

const activeAttempt = computed(() => attempts.value[selectedAttemptIndex.value] ?? attempts.value[0] ?? null)
const waterfallInfo = computed(() => buildAttemptWaterfall(activeAttempt.value))

/** DevTools 式浮动区间柱系列：y 为 [startMs, endMs]，每阶段从上一阶段结束处向右错落展开 */
const waterfallSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'rangeMs',
    mark: 'bar',
    x: 'phase',
    y: ['startMs', 'endMs'] as const,
    name: t('maguire.failures.phase_duration_ms'),
    tone: 'info',
    labels: 'end',
  },
])

function sumCollectedMs(row: NormalizedAttemptItem): number | null {
  return buildAttemptWaterfall(row).totalMs
}

const uncollectedLabel = computed(() => t('maguire.common.uncollected'))

const taskColumns = computed<XDataTableColumn<JsonRecord>[]>(() => [
  {
    key: 'taskId',
    title: t('maguire.failures.task_id'),
    minWidth: 160,
    ellipsis: true,
    render: (row) => {
      const id = pickString(row, ['taskId', 'id'], '-')
      return isActionableId(id)
        ? h('button', {
            type: 'button',
            class: 'mg-link-btn',
            onClick: () => openTaskTraces(id),
          }, id)
        : id
    },
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 120,
    render: row => renderTag(pickString(row, ['state', 'status'], '-'), statusTone(pickString(row, ['state', 'status']))),
  },
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, pickString(row, ['workerId', 'assignedWorker'], '-')),
  },
  {
    key: 'attemptEpoch',
    title: t('maguire.failures.attempt_epoch'),
    width: 100,
    align: 'right',
    render: row => String(pickNumber(row, ['attemptEpoch', 'attempt', 'attempts'], 0) ?? 0),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 120,
    fixed: 'right',
    render: (row) => {
      const id = pickString(row, ['taskId', 'id'], '')
      return isActionableId(id)
        ? h(XhButton, {
            size: 'sm',
            variant: 'subtle',
            onClick: () => openTaskTraces(id),
          }, () => t('maguire.runs.view_task_traces'))
        : '-'
    },
  },
])

const workerColumns = computed<XDataTableColumn<JsonRecord>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, pickString(row, ['workerId', 'id', 'name'], '-')),
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 120,
    render: row => renderTag(pickString(row, ['state', 'status'], 'Online'), statusTone(pickString(row, ['state', 'status'], 'Online'))),
  },
  {
    key: 'executing',
    title: t('maguire.runs.active_tasks'),
    width: 110,
    align: 'right',
    render: row => String(pickNumber(row, ['executing', 'activeTasks', 'inFlight'], 0) ?? 0),
  },
])

const attemptColumns = computed<XDataTableColumn<NormalizedAttemptItem>[]>(() => [
  {
    key: 'attemptEpoch',
    title: t('maguire.failures.attempt_epoch'),
    width: 96,
    align: 'right',
  },
  {
    key: 'outcome',
    title: t('maguire.common.status'),
    width: 104,
    render: row => renderTag(row.outcome, statusTone(row.outcome)),
  },
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 120,
    ellipsis: true,
  },
  {
    key: 'httpMs',
    title: 'HTTP',
    width: 92,
    render: row => formatOptionalDurationMs(row.httpMs, uncollectedLabel.value),
  },
  {
    key: 'httpStatusCode',
    title: t('maguire.failures.http_status'),
    width: 88,
    render: row => row.httpStatusCode !== null
      ? String(row.httpStatusCode)
      : uncollectedLabel.value,
  },
  {
    key: 'responseBytes',
    title: t('maguire.failures.response_bytes'),
    width: 100,
    render: row => row.responseBytes !== null
      ? formatFileSize(row.responseBytes)
      : uncollectedLabel.value,
  },
  {
    key: 'totalMs',
    title: t('maguire.failures.total_ms'),
    width: 100,
    render: row => formatOptionalDurationMs(sumCollectedMs(row), uncollectedLabel.value),
  },
  {
    key: 'select',
    title: t('maguire.common.actions'),
    width: 92,
    render: (_row, index) => h(XhButton, {
      size: 'sm',
      variant: 'ghost',
      onClick: () => { selectedAttemptIndex.value = index },
    }, () => t('maguire.failures.view_phase')),
  },
])

watch(() => ctx.runtimeCode, () => {
  detailGuard.invalidate()
  attemptGuard.invalidate()
  detailOpen.value = false
  attemptDrawerOpen.value = false
  replayModalOpen.value = false
  activeRunId.value = null
  activeFailure.value = null
  attempts.value = []
  detail.value = null
  waitAge.value = null
  drainPendingInfo.value = null
  createOpen.value = false
  appendOpen.value = false
  reloadRuns()
  reloadFailures()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  reloadRuns()
  reloadFailures()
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

  if (route.query.tab === 'failures' && canReadFailures.value)
    activeTopTab.value = 'failures'

  const qRunId = typeof route.query.runId === 'string'
    ? route.query.runId
    : null
  const qSpiderId = typeof route.query.spiderId === 'string'
    ? route.query.spiderId
    : undefined
  const qOperationId = typeof route.query.operationId === 'string'
    ? route.query.operationId
    : undefined
  if (isActionableId(qRunId)) {
    activeTopTab.value = 'runs'
    void openDetail(qRunId)
  }
  else if (route.query.action === 'create' && canManageRuns.value && ctx.hasExplicitRuntime) {
    openCreate(qSpiderId, qOperationId)
  }
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.runs.title')"
      :coverage="activeTopTab === 'failures' ? failuresCoverage : runsCoverage"
      :show-range="false"
      :loading="activeTopTab === 'failures' ? failuresLoading : runsLoading"
    />

    <div class="mg-schema-body">
      <XhTabsRoot v-model:value="activeTopTab" variant="line" class="mg-schema-tabs">
        <XhTabsList class="shrink-0">
          <XhTabsTrigger value="runs">
            {{ t('maguire.runs.tab_runs_list') }}
          </XhTabsTrigger>
          <XhTabsTrigger v-if="canReadFailures" value="failures">
            {{ t('maguire.runs.tab_failures_replay') }}
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="runs" class="mg-schema-tab-panel">
          <SchemaPage ref="runsPageRef" :schema="runsSchema" @action="onRunsAction" />
        </XhTabsContent>

        <XhTabsContent v-if="canReadFailures" value="failures" class="mg-schema-tab-panel">
          <SchemaPage ref="failuresPageRef" :schema="failuresSchema" @action="onFailuresAction" />
        </XhTabsContent>
      </XhTabsRoot>
    </div>

    <!-- 运行详情与抓包宽幅工作台抽屉 -->
    <XhDrawerRoot v-model:open="detailOpen" placement="right">
      <XhDrawerContent class="mg-drawer-wide">
        <XhDrawerHeader>
          <XhDrawerTitle>
            <div class="mg-drawer-title-row">
              <span class="mg-drawer-title-text">{{ t('maguire.runs.detail_title') }} · {{ runMeta.runId }}</span>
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
              <XhButton
                v-if="isActionableId(runMeta.runId)"
                size="sm"
                variant="outline"
                @click="viewRunData(runMeta.runId)"
              >
                <XhButtonLabel>{{ t('maguire.runs.view_data') }}</XhButtonLabel>
              </XhButton>
            </div>
          </XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div class="mg-drawer-stack xh-loading-stage" :class="{ 'is-loading': detailLoading }">
            <div class="xh-loading-stage__veil">
              <XhSpinner />
            </div>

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
                <XhDescriptionsLabel>{{ t('maguire.runs.input_sealed') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>
                  <XhTagRoot variant="subtle" size="sm" :tone="runMeta.isInputSealed ? 'success' : 'warning'">
                    <XhTagLabel>{{ runMeta.isInputSealed ? t('maguire.runs.input_sealed') : t('maguire.runs.input_open') }}</XhTagLabel>
                  </XhTagRoot>
                </XhDescriptionsValue>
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
                <XhDescriptionsLabel>{{ t('maguire.runs.revision') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ runMeta.commandRevision }}</XhDescriptionsValue>
              </XhDescriptionsItem>
            </XhDescriptionsRoot>

            <div v-if="canManageRuns" class="mg-control-bar">
              <div class="mg-toolbar">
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
                <XhButton size="sm" variant="ghost" @click="showAdvancedControls = !showAdvancedControls">
                  <XhButtonLabel>{{ t('maguire.runs.advanced_options') }}</XhButtonLabel>
                </XhButton>
              </div>
              <div v-if="showAdvancedControls" class="mg-toolbar">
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
            </div>

            <XhTabsRoot v-model:value="detailTab" variant="line">
              <XhTabsList>
                <XhTabsTrigger value="overview">
                  {{ t('maguire.runs.tab_overview') }}
                </XhTabsTrigger>
                <XhTabsTrigger value="tasks">
                  {{ t('maguire.runs.tab_tasks') }} ({{ taskRows.length }})
                </XhTabsTrigger>
                <XhTabsTrigger value="traces">
                  {{ t('maguire.runs.tab_traces') }}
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

                <XJsonBlock v-if="detail?.run" :raw="toPrettyJson(detail.run)" :default-expanded-depth="1" max-height="16rem" />
              </XhTabsContent>

              <XhTabsContent value="tasks" class="mg-tab-body">
                <XDataTable
                  :columns="taskColumns"
                  :data="pagedTaskRows"
                  row-key="_rowKey"
                  :pagination="taskRows.length > 10
                    ? {
                      page: tasksPage,
                      pageSize: tasksPageSize,
                      itemCount: taskRows.length,
                      pageSizes: [10, 20, 50],
                      compact: true,
                      onUpdatePage: (next: number) => { tasksPage = next },
                      onUpdatePageSize: (next: number) => { tasksPageSize = next; tasksPage = 1 },
                    }
                    : undefined"
                />
              </XhTabsContent>

              <XhTabsContent value="traces" class="mg-tab-body">
                <HttpTraceInspector
                  v-if="isActionableId(activeRunId)"
                  :run-id="activeRunId"
                  :task-id="traceTaskFilter"
                  @clear-task-filter="traceTaskFilter = null"
                />
              </XhTabsContent>

              <XhTabsContent value="workers" class="mg-tab-body">
                <XDataTable
                  :columns="workerColumns"
                  :data="workerRows"
                  row-key="_rowKey"
                />
              </XhTabsContent>
            </XhTabsRoot>
          </div>
        </XhDrawerBody>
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

    <!-- 批量重放弹窗（Step 1 Dry-Run → Step 2 Execute） -->
    <XhDialogRoot v-model:open="replayModalOpen">
      <XhDialogContent class="mg-replay-dialog">
        <XhDialogHeader>
          <XhDialogTitle>{{ t('maguire.failures.replay_barrier_title') }}</XhDialogTitle>
        </XhDialogHeader>
        <XhDialogBody class="mg-drawer-stack">
          <div v-if="previewLoading" class="mg-empty-hint">
            <XhSpinner />
          </div>
          <template v-else-if="previewResult">
            <XhAlertRoot tone="info" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:info" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>
                  <div class="mg-toolbar">
                    <XhTagRoot variant="subtle" size="sm" tone="info">
                      <XhTagLabel>{{ t('maguire.failures.estimated_count') }}: {{ previewResult.estimatedCount }}</XhTagLabel>
                    </XhTagRoot>
                    <XhTagRoot variant="subtle" size="sm" tone="warning">
                      <XhTagLabel>{{ t('maguire.failures.preview_snapshot_locked', { count: previewTaskIds.length }) }}</XhTagLabel>
                    </XhTagRoot>
                    <XhTagRoot variant="outline" size="sm" tone="neutral">
                      <XhTagLabel>{{ t('maguire.context.coverage') }}: {{ previewResult.coverage }}</XhTagLabel>
                    </XhTagRoot>
                  </div>
                </XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <XhFieldRoot required>
              <XFieldLabel>{{ t('maguire.failures.audit_reason_label') }}</XFieldLabel>
              <XhFieldControl>
                <XInput
                  v-model:value="replayReason"
                  clearable
                  :placeholder="t('maguire.failures.audit_reason_placeholder')"
                />
              </XhFieldControl>
            </XhFieldRoot>
          </template>
          <XhAlertRoot v-if="executeResult" :tone="executeResult.failedCount > 0 ? 'warning' : 'success'" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:check-circle" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>
                {{ t('maguire.failures.replay_done', { ok: executeResult.succeededCount, fail: executeResult.failedCount }) }}
              </XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton size="sm" variant="outline" @click="runDryRunPreview">
            <XhButtonLabel>{{ t('maguire.failures.preview_replay_btn') }}</XhButtonLabel>
          </XhButton>
          <XhButton size="sm" variant="ghost" @click="replayModalOpen = false">
            <XhButtonLabel>{{ t('maguire.results.close') }}</XhButtonLabel>
          </XhButton>
          <XhButton
            size="sm"
            variant="solid"
            tone="warning"
            :loading="executeLoading"
            :disabled="!canExecuteReplay"
            @click="executeControlledReplay"
          >
            <XhButtonIndicator />
            <XhButtonLabel>{{ t('maguire.failures.execute_replay_btn') }} ({{ previewTaskIds.length }})</XhButtonLabel>
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>

    <!-- 单任务尝试真实累加偏移瀑布图与 HTTP 抓包抽屉 -->
    <XhDrawerRoot v-model:open="attemptDrawerOpen" placement="right">
      <XhDrawerContent class="mg-drawer-wide">
        <XhDrawerHeader>
          <XhDrawerTitle>{{ t('maguire.failures.waterfall_drawer_title') }} · {{ activeFailure?.taskId }}</XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div class="mg-drawer-stack xh-loading-stage" :class="{ 'is-loading': attemptLoading }">
            <div class="xh-loading-stage__veil">
              <XhSpinner />
            </div>

            <XhTabsRoot v-model:value="attemptTab" variant="line">
              <XhTabsList>
                <XhTabsTrigger value="waterfall">
                  {{ t('maguire.failures.inspect_waterfall') }}
                </XhTabsTrigger>
                <XhTabsTrigger value="trace">
                  {{ t('maguire.runs.tab_traces') }}
                </XhTabsTrigger>
                <XhTabsIndicator />
              </XhTabsList>

              <XhTabsContent value="waterfall" class="mg-tab-body">
                <MaguirePageCard
                  icon="lucide:bar-chart-horizontal"
                  :title="t('maguire.failures.viz_waterfall_title')"
                  :subtitle="t('maguire.failures.viz_waterfall_desc')"
                  :empty="!waterfallInfo.rows.length"
                >
                  <template #extra>
                    <XhTagRoot v-if="waterfallInfo.totalMs !== null" variant="subtle" size="sm" tone="info">
                      <XhTagLabel>{{ t('maguire.failures.total_ms') }}: {{ formatOptionalDurationMs(waterfallInfo.totalMs, uncollectedLabel) }}</XhTagLabel>
                    </XhTagRoot>
                  </template>
                  <XhAlertRoot v-if="waterfallInfo.hasUncollected" tone="info" variant="subtle">
                    <XhAlertIndicator>
                      <Icon icon="lucide:info" width="16" height="16" />
                    </XhAlertIndicator>
                    <XhAlertContent>
                      <XhAlertDescription>{{ t('maguire.failures.phase_uncollected_hint') }}</XhAlertDescription>
                    </XhAlertContent>
                  </XhAlertRoot>
                  <div class="mg-chart-box">
                    <XhCartesianChartRoot
                      :data="waterfallInfo.rows"
                      :series="waterfallSeries"
                      orientation="horizontal"
                      :y-axis="{ min: 0, title: 'ms' }"
                      :locale="locale"
                      :aria-label="t('maguire.failures.viz_waterfall_title')"
                    />
                  </div>
                  <div v-if="waterfallInfo.rows.length" class="mg-waterfall-summary">
                    <div
                      v-for="phase in waterfallInfo.rows"
                      :key="phase.phase"
                      class="mg-waterfall-row"
                    >
                      <span class="mg-waterfall-phase mg-mono">{{ phase.phase }}</span>
                      <span class="mg-waterfall-offset mg-mono">
                        {{ t('maguire.failures.waterfall_offset_summary', { start: phase.startMs, end: phase.endMs, duration: phase.durationMs }) }}
                      </span>
                    </div>
                  </div>
                </MaguirePageCard>

                <XDataTable
                  :columns="attemptColumns"
                  :data="attempts"
                  row-key="rowKey"
                />

                <XJsonBlock v-if="activeAttempt" :raw="toPrettyJson(activeAttempt.raw)" :default-expanded-depth="2" max-height="18rem" />
              </XhTabsContent>

              <XhTabsContent value="trace" class="mg-tab-body">
                <HttpTraceInspector
                  v-if="isActionableId(activeFailure?.taskId)"
                  task-only
                  :task-id="activeFailure!.taskId"
                />
              </XhTabsContent>
            </XhTabsRoot>
          </div>
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>

<style scoped>
.mg-drawer-title-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
  padding-inline-end: var(--xh-space-8);
}

.mg-drawer-title-text {
  min-inline-size: 0;
  overflow-wrap: anywhere;
}

.mg-control-bar {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-rev-input {
  inline-size: 8rem;
}

.mg-reason-input {
  flex: 1;
  min-inline-size: 12rem;
}

.mg-replay-dialog {
  max-inline-size: 40rem;
}

.mg-chart-box {
  min-block-size: 18rem;
}

.mg-heatmap-scroll {
  overflow-x: auto;
}

.mg-waterfall-summary {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(15rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-waterfall-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--xh-space-2);
  padding: var(--xh-space-1_5) var(--xh-space-2);
  font-size: var(--xh-text-caption-size);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-waterfall-phase {
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-waterfall-offset {
  color: var(--xh-fg-muted);
}

:deep(.mg-progress-cell) {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}

:deep(.mg-progress-text) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
}

:deep(.mg-progress-track) {
  block-size: var(--xh-space-1);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
  overflow: hidden;
}

:deep(.mg-progress-fill) {
  block-size: 100%;
  background-color: var(--xh-fg-success);
}

:deep(.mg-progress-fill--warn) {
  background-color: var(--xh-fg-warning);
}
</style>
