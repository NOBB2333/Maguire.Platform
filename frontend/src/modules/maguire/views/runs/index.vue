<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries, HeatmapValue } from '@xihan-ui/headless'
import type { JsonRecord, NormalizedAttemptItem, NormalizedFailureItem, NormalizedRunItem } from '../../composables/maguire-helpers'
import type { SchemaFieldSpec } from '../../composables/schema-form'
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
  XhCheckbox,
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
  XhDrawerFooter,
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
import { computed, h, nextTick, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { renderTag, SchemaPage, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XJsonInput, XNumberInput, XSegmented, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgCluster, mgFailures, mgResources, mgRuns, mgSpiders, toSchemaPageResult } from '~/contracts'
import { useAuthStore } from '~/stores'
import { copyToClipboard, formatDate, formatFileSize, jsonTextProblem } from '~/utils'
import HttpTraceInspector from '../../components/HttpTraceInspector.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  computeRunControlState,
  createRequestGuard,
  extractRecordList,
  formatOptionalDurationMs,
  isActionableId,
  isRecord,
  normalizeAttemptItem,
  normalizeFailureItem,
  normalizeRunItem,
  normalizeRunProgress,
  parseRunTasksPage,
  pickBoolean,
  pickNumber,
  pickRecord,
  pickString,
  pickStringArray,
  safeParseJson,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import {
  buildDefaultPayloadFromSchema,
  extractSchemaFields,
  formatArrayInputText,
  parseArrayInputText,
  payloadJsonToSchemaValues,
  schemaValuesToPayloadJson,
} from '../../composables/schema-form'
import { useMaguireContext } from '../../composables/useMaguireContext'
import { useSpiderDisplayNames } from '../../composables/useSpiderDisplayNames'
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

interface ResourcePolicySummary {
  policyRevision: number | null
  maxConcurrency: number | null
  maxRequestsPerSecond: number | null
}

type RoutingStrategy = 'AutoBalanced' | 'Zone' | 'PinnedWorkers'

interface ClusterWorkerOption {
  workerId: string
  zone: string | null
  state: string
  executing: number
  leasedPending: number
  cpuPercent: number | null
  rssMb: number | null
  ownedPartitions: number[]
}

interface RunRoutingPolicyState {
  strategy: RoutingStrategy
  targetZones: string[]
  targetWorkerIds: string[]
}

/**
 * 运行与失败双页签 SchemaPage：Tab 1 采集运行工作台；Tab 2 失败任务、受控重放与真实累加偏移瀑布图
 */
defineOptions({ name: 'MaguireRunsView' })
const BYTES_PER_MB = 1024 * 1024
const OFFLINE_WORKER_STATES = new Set(['offline', 'stale', 'dead', 'stopped'])

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const spiderNames = useSpiderDisplayNames()
const auth = useAuthStore()

const detailGuard = createRequestGuard()
const tasksGuard = createRequestGuard()
const policyGuard = createRequestGuard()
const createPolicyGuard = createRequestGuard()
const spiderGuard = createRequestGuard()
const opGuard = createRequestGuard()
const clusterGuard = createRequestGuard()
const previewGuard = createRequestGuard()
const attemptGuard = createRequestGuard()

const canManageRuns = computed(() => auth.can('maguire.mg-runs.manage'))
const canMutateRuns = computed(() => canManageRuns.value && ctx.hasExplicitRuntime)
const canReadFailures = computed(() => auth.can('maguire.mg-failures.read'))
const canManageFailures = computed(() => auth.can('maguire.mg-failures.manage'))
const canReadResources = computed(() => auth.can('maguire.mg-resources.read'))
const canManageResources = computed(() => auth.can('maguire.mg-resources.manage'))
const canReadCluster = computed(() => auth.can('maguire.mg-cluster.read'))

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
const runGlobalPolicy = ref<ResourcePolicySummary | null>(null)
const runSpiderPolicy = ref<ResourcePolicySummary | null>(null)
const runOwnPolicy = ref<ResourcePolicySummary | null>(null)
const policyEditOpen = ref(false)
const policyEditSaving = ref(false)
const policyEditFormId = 'mg-run-policy-edit-form'
const policyEditConcurrency = ref<number | null>(null)
const policyEditRps = ref<number | null>(null)
const routingEditOpen = ref(false)
const routingEditSaving = ref(false)
const routingEditFormId = 'mg-run-routing-edit-form'
const routingEditForm = reactive<RunRoutingPolicyState>({
  strategy: 'AutoBalanced',
  targetZones: [],
  targetWorkerIds: [],
})
const traceTaskFilter = ref<string | null>(null)
const tasksLoading = ref(false)
const taskRows = ref<Array<JsonRecord & { _rowKey: string }>>([])
const taskCursorStack = ref<Array<string | null>>([null])
const taskPageIndex = ref(0)
const taskNextCursor = ref<string | null>(null)
const taskHasMore = ref(false)
const taskPageSize = ref(50)
const taskStateFilter = ref('all')
const taskBusinessKeyFilter = ref('')

const showAdvancedControls = ref(false)
const expectedRevision = ref<number | null>(null)
const pauseMode = ref<'Drain' | 'HardPause'>('Drain')
const idempotencyKey = ref('')
const drainPendingInfo = ref<{ rev: number | null, mode: string } | null>(null)

// ── 新建运行与追加任务状态 ─────────────────────────────────────
const createOpen = ref(false)
const createSubmitting = ref(false)
const createFormId = 'mg-create-run-form'
const createMode = ref<'guided' | 'single' | 'batch'>('single')
const spiderCatalog = ref<SpiderOptionEntry[]>([])
const operationOptions = ref<OperationOption[]>([])
const opsLoading = ref(false)
const configSchema = ref<unknown>(null)
const schemaFields = computed<SchemaFieldSpec[]>(() => extractSchemaFields(configSchema.value))
const schemaFormValues = reactive<Record<string, unknown>>({})
const schemaArrayDrafts = reactive<Record<string, string>>({})
const schemaExtraPayload = ref<Record<string, unknown>>({})
const createGlobalPolicy = ref<ResourcePolicySummary | null>(null)
const createSpiderPolicy = ref<ResourcePolicySummary | null>(null)
const createPolicyLoading = ref(false)
const clusterLoading = ref(false)
const clusterWorkerOptions = ref<ClusterWorkerOption[]>([])
const clusterPartitionCount = ref(0)
const editingSpiderDefault = ref(false)
const spiderDefaultSaving = ref(false)
const spiderDefaultConcurrency = ref<number | null>(null)
const spiderDefaultRps = ref<number | null>(null)

const createForm = reactive({
  spiderId: '',
  spiderVersion: '',
  targetName: '',
  sourceId: '',
  sealInput: true,
  maxAttempts: 3 as number | null,
  dedupEnabled: true,
  overrideRunPolicy: false,
  overrideMaxConcurrency: null as number | null,
  overrideMaxRps: null as number | null,
  routingStrategy: 'AutoBalanced' as RoutingStrategy,
  targetZones: [] as string[],
  targetWorkerIds: [] as string[],
  payloadJson: '{}',
  batchJsonl: '{}\n{}',
})

const createGlobalMaxConcurrency = computed(() => createGlobalPolicy.value?.maxConcurrency ?? null)

const createErrors = useFieldErrors({
  validate: () => ({
    spiderId: createForm.spiderId.trim()
      ? ''
      : t('maguire.validation.required'),
    targetName: createForm.targetName.trim()
      ? ''
      : t('maguire.plans.operation_required'),
    payloadJson: createMode.value === 'batch'
      ? (createForm.batchJsonl.trim()
          ? ''
          : t('maguire.validation.required'))
      : jsonTextProblem(t, createForm.payloadJson),
  }),
})

const appendOpen = ref(false)
const appendSubmitting = ref(false)
const appendFormId = 'mg-append-tasks-form'
const appendPayloadJson = ref('{\n  "tasks": [\n    {\n      "kind": "Operation",\n      "targetName": "",\n      "input": {}\n    }\n  ],\n  "seal": false\n}')
const lastAutoBatchJsonl = ref('')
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

const taskStateFilterOptions = computed(() => [
  {
    label: t('maguire.runs.tasks_state_all'),
    value: 'all',
  },
  { label: 'Succeeded', value: 'Succeeded' },
  { label: 'Dead', value: 'Dead' },
  { label: 'Running', value: 'Running' },
  { label: 'Ready', value: 'Ready' },
  { label: 'RetryWait', value: 'RetryWait' },
  { label: 'Cancelled', value: 'Cancelled' },
])

const taskPageSizeOptions = [
  { label: '20', value: '20' },
  { label: '50', value: '50' },
  { label: '100', value: '100' },
]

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

const routingStrategyOptions = computed(() => [
  {
    label: t('maguire.runs.routing_strategy_auto'),
    value: 'AutoBalanced' as RoutingStrategy,
  },
  {
    label: t('maguire.runs.routing_strategy_zone'),
    value: 'Zone' as RoutingStrategy,
  },
  {
    label: t('maguire.runs.routing_strategy_pinned'),
    value: 'PinnedWorkers' as RoutingStrategy,
  },
])

/** 统计集群内各可用区的去重名称及所属在线节点数量 */
const availableZoneEntries = computed(() => {
  const counts = new Map<string, number>()
  for (const worker of clusterWorkerOptions.value) {
    if (!worker.zone)
      continue
    counts.set(worker.zone, (counts.get(worker.zone) ?? 0) + 1)
  }
  return [
    ...counts.entries(),
  ]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([zone, workerCount]) => ({ zone, workerCount }))
})

/** 去重排序后的可用区域名称列表 */
const availableZones = computed(() => availableZoneEntries.value.map(entry => entry.zone))

const createModeOptions = computed(() => {
  const options: Array<{ label: string, value: 'guided' | 'single' | 'batch' }> = []
  // 仅当当前 Spider 声明了 configurationSchema 属性时提供引导表单模式
  if (schemaFields.value.length > 0) {
    options.push({
      label: t('maguire.runs.mode_guided'),
      value: 'guided',
    })
  }
  options.push(
    {
      label: t('maguire.runs.mode_single'),
      value: 'single',
    },
    {
      label: t('maguire.runs.mode_batch_jsonl'),
      value: 'batch',
    },
  )
  return options
})

const spiderSelectOptions = computed(() => {
  const list = spiderCatalog.value.map(item => ({
    label: spiderNames.formatSpiderLabel(item.spiderId),
    value: item.spiderId,
  }))
  if (createForm.spiderId && !list.some(item => item.value === createForm.spiderId)) {
    list.unshift({
      label: spiderNames.formatSpiderLabel(createForm.spiderId),
      value: createForm.spiderId,
    })
  }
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
    minWidth: 180,
    ellipsis: true,
    order: 2,
    render: row => spiderNames.renderSpiderCell(asRun(row).spiderId),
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
      key: 'rerunRaw',
      title: t('maguire.runs.action_rerun_raw'),
      scope: 'row',
      icon: 'lucide:copy',
      confirm: true,
      confirmText: row => t('maguire.runs.confirm_rerun_raw_desc', { runId: asRun(row).runId }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-runs.manage',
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
    minWidth: 160,
    ellipsis: true,
    order: 3,
    render: row => spiderNames.renderSpiderCell(asFailure(row).spiderId),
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
    case 'rerunRaw':
      if (row)
        void rerunDirectly(row.runId, 'raw')
      break
    case 'rerun':
      if (row)
        void rerunDirectly(row.runId, 'scrubbed')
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

/** 重置详情抽屉内任务游标分页与筛选条件，并作废在途任务请求 */
function resetRunTasksState(): void {
  tasksGuard.invalidate()
  tasksLoading.value = false
  taskRows.value = []
  taskCursorStack.value = [null]
  taskPageIndex.value = 0
  taskNextCursor.value = null
  taskHasMore.value = false
  taskStateFilter.value = 'all'
  taskBusinessKeyFilter.value = ''
}

/** 按游标与筛选条件分页拉取单次运行任务清单 */
async function loadRunTasks(runId: string, cursor: string | null): Promise<void> {
  if (!isActionableId(runId))
    return
  const seq = tasksGuard.next()
  tasksLoading.value = true
  try {
    const state = taskStateFilter.value !== 'all'
      ? taskStateFilter.value
      : null
    const businessKey = taskBusinessKeyFilter.value.trim() || null
    const resp = await mgRuns.tasks({
      ...ctx.queryContext(),
      runId,
      state,
      businessKey,
      cursor,
      limit: taskPageSize.value,
    })
    if (!tasksGuard.isLatest(seq))
      return
    const parsed = parseRunTasksPage(resp.data)
    taskRows.value = parsed.items
    taskNextCursor.value = parsed.nextCursor
    taskHasMore.value = parsed.hasMore
    // 远端不可达且未返回数据时给出明确诊断提示
    if (resp.coverage.toLowerCase() === 'unreachable' && resp.errorMessage && parsed.items.length === 0)
      toast.warning(resp.errorMessage)
  }
  catch (error) {
    if (!tasksGuard.isLatest(seq))
      return
    toastLoadFailed(error)
    taskRows.value = []
    taskNextCursor.value = null
    taskHasMore.value = false
  }
  finally {
    if (tasksGuard.isLatest(seq))
      tasksLoading.value = false
  }
}

/** 应用任务状态或业务键筛选并回到第 1 页 */
function applyTaskFilters(): void {
  if (!isActionableId(activeRunId.value))
    return
  taskCursorStack.value = [null]
  taskPageIndex.value = 0
  taskNextCursor.value = null
  taskHasMore.value = false
  void loadRunTasks(activeRunId.value, null)
}

/** 切换任务分页大小并重新加载第 1 页 */
function onTaskPageSizeChange(val: string | number | Array<string | number> | null): void {
  const next = Number(val)
  if (!Number.isFinite(next) || next <= 0)
    return
  taskPageSize.value = next
  applyTaskFilters()
}

/** 跳转到任务列表首页 */
function goTaskFirstPage(): void {
  if (!isActionableId(activeRunId.value) || taskPageIndex.value === 0)
    return
  taskPageIndex.value = 0
  void loadRunTasks(activeRunId.value, null)
}

/** 跳转到任务列表上一页 */
function goTaskPrevPage(): void {
  if (!isActionableId(activeRunId.value) || taskPageIndex.value === 0)
    return
  const prevIndex = taskPageIndex.value - 1
  taskPageIndex.value = prevIndex
  void loadRunTasks(activeRunId.value, taskCursorStack.value[prevIndex] ?? null)
}

/** 跳转到任务列表下一页并压入游标历史栈 */
function goTaskNextPage(): void {
  if (!isActionableId(activeRunId.value) || !taskHasMore.value || !taskNextCursor.value)
    return
  const nextCursor = taskNextCursor.value
  const nextIndex = taskPageIndex.value + 1
  // 截断可能残留的旧游标分支后再写入当前下一页游标
  const nextStack = taskCursorStack.value.slice(0, nextIndex)
  nextStack.push(nextCursor)
  taskCursorStack.value = nextStack
  taskPageIndex.value = nextIndex
  void loadRunTasks(activeRunId.value, nextCursor)
}

/** 将字节数换算为 MB，保持 null 代表未采集 */
function bytesToMb(bytes: number | null): number | null {
  if (bytes === null || !Number.isFinite(bytes))
    return null
  return bytes / BYTES_PER_MB
}

/** 规范化后端或表单中的分布式路由策略字符串 */
function normalizeRoutingStrategy(raw: string | null | undefined): RoutingStrategy {
  const lower = (raw ?? '').trim().toLowerCase()
  if (lower === 'zone')
    return 'Zone'
  if (lower === 'pinnedworkers')
    return 'PinnedWorkers'
  return 'AutoBalanced'
}

/** 清洗并去重字符串目标列表 */
function sanitizeTargetList(raw: unknown): string[] {
  if (!Array.isArray(raw))
    return []
  const seen = new Set<string>()
  const result: string[] = []
  for (const entry of raw) {
    if (typeof entry !== 'string')
      continue
    const trimmed = entry.trim()
    if (!trimmed || seen.has(trimmed))
      continue
    seen.add(trimmed)
    result.push(trimmed)
  }
  return result
}

/** 从 Run 原始响应中解析当前生效的分布式路由策略 */
function parseRunRoutingPolicy(rawRun: unknown): RunRoutingPolicyState {
  const runNode = pickRecord(rawRun, ['run']) ?? (isRecord(rawRun)
    ? rawRun
    : null)
  // 兼容结构化 routingPolicy 对象与字符串化 routingPolicyJson 两种返回形态
  let policy = pickRecord(runNode, ['routingPolicy'])
  if (!policy) {
    const rawJson = pickString(runNode, ['routingPolicyJson'], '')
    if (rawJson) {
      const parsed = safeParseJson<unknown>(rawJson, null)
      if (isRecord(parsed))
        policy = parsed
    }
  }
  if (!policy) {
    return {
      strategy: 'AutoBalanced',
      targetZones: [],
      targetWorkerIds: [],
    }
  }
  const strategy = normalizeRoutingStrategy(pickString(policy, ['strategy'], 'AutoBalanced'))
  return {
    strategy,
    targetZones: sanitizeTargetList(policy.targetZones),
    targetWorkerIds: sanitizeTargetList(policy.targetWorkerIds),
  }
}

/** 将分布式路由策略格式化为详情页可读摘要标签 */
function formatRoutingPolicySummary(policy: RunRoutingPolicyState): string {
  if (policy.strategy === 'Zone') {
    const suffix = policy.targetZones.length > 0
      ? `: ${policy.targetZones.join(', ')}`
      : ''
    return `${t('maguire.runs.routing_strategy_zone')}${suffix}`
  }
  if (policy.strategy === 'PinnedWorkers') {
    const suffix = policy.targetWorkerIds.length > 0
      ? `: ${policy.targetWorkerIds.join(', ')}`
      : ''
    return `${t('maguire.runs.routing_strategy_pinned')}${suffix}`
  }
  return t('maguire.runs.routing_strategy_auto')
}

/** 格式化节点持有的分片摘要文本 */
function formatWorkerShards(partitions: readonly number[]): string {
  if (partitions.length === 0)
    return t('maguire.runs.routing_worker_no_shards')
  return t('maguire.runs.routing_worker_shards', {
    shards: partitions.join(','),
  })
}

/** 格式化节点 CPU 占用百分比文本 */
function formatWorkerCpu(cpuPercent: number | null): string {
  if (cpuPercent === null || !Number.isFinite(cpuPercent))
    return '-'
  return `${cpuPercent.toFixed(cpuPercent >= 10
    ? 0
    : 1)}%`
}

/** 切换多选数组中的单个目标项 */
function toggleSelectionItem(list: string[], value: string, checked: boolean): string[] {
  const next = new Set(list)
  if (checked)
    next.add(value)
  else
    next.delete(value)
  return [...next]
}

/** 校验所选路由策略的目标列表是否合法，失败时弹出提示并返回 false */
function validateRoutingSelection(strategy: RoutingStrategy, zones: readonly string[], workerIds: readonly string[]): boolean {
  if (strategy === 'Zone' && zones.length === 0) {
    toast.warning(t('maguire.runs.routing_zone_required'))
    return false
  }
  if (strategy === 'PinnedWorkers' && workerIds.length === 0) {
    toast.warning(t('maguire.runs.routing_workers_required'))
    return false
  }
  return true
}

/** 拉取当前运行域的集群拓扑与各在线节点实时压力（无权限或异常时静默降级） */
async function loadClusterTopology(): Promise<void> {
  if (!canReadCluster.value || !ctx.hasExplicitRuntime) {
    clusterGuard.invalidate()
    clusterWorkerOptions.value = []
    clusterPartitionCount.value = 0
    return
  }
  const seq = clusterGuard.next()
  clusterLoading.value = true
  try {
    const resp = await mgCluster.topology({ runtimeCode: ctx.runtimeCode })
    if (!clusterGuard.isLatest(seq))
      return

    const activityMap = isRecord(resp.workerActivities)
      ? resp.workerActivities
      : {}
    // 先按 ownerWorkerId 汇总分片归属，并记录活跃分片总数
    const partitionMap = new Map<string, number[]>()
    const allPartitionIds = new Set<number>()
    for (const part of extractRecordList(resp.partitions, ['items', 'partitions', 'data'])) {
      const owner = pickString(part, ['ownerWorkerId', 'workerId', 'owner'], '')
      const pid = pickNumber(part, ['partitionId', 'id'], null)
      if (pid !== null)
        allPartitionIds.add(pid)
      if (owner && pid !== null) {
        const list = partitionMap.get(owner) ?? []
        list.push(pid)
        partitionMap.set(owner, list)
      }
    }

    const rawWorkers = extractRecordList(resp.workers, ['items', 'workers', 'nodes', 'data'])
    const options: ClusterWorkerOption[] = []
    for (let idx = 0; idx < rawWorkers.length; idx++) {
      const item = rawWorkers[idx]!
      const workerId = pickString(item, ['workerId', 'id', 'name'], `worker-${idx}`)
      const activity = isRecord(activityMap[workerId])
        ? activityMap[workerId] as JsonRecord
        : null
      const processSample = pickRecord(activity, ['processSample'])
      const state = pickString(activity, ['state', 'status', 'healthState'], '')
        || pickString(item, ['state', 'status', 'healthState'], 'Online')
      const isStale = pickBoolean(activity, ['isStale'], pickBoolean(item, ['isStale'], false))
      // 过滤已失联或明确离线的节点，仅保留可承接任务的在线活跃节点
      if (isStale || OFFLINE_WORKER_STATES.has(state.toLowerCase()))
        continue

      const zoneRaw = pickString(item, ['zone'], '') || pickString(activity, ['zone'], '')
      const cpuPercent = pickNumber(processSample, ['processCpuPercent', 'cpuPercent', 'cpuUtilizationPercent'], null)
        ?? pickNumber(item, ['processCpuPercent', 'cpuPercent'], null)
      const rssMb = bytesToMb(
        pickNumber(processSample, ['workingSetBytes', 'rssBytes', 'cgroupMemoryBytes'], null)
        ?? pickNumber(activity, ['cgroupMemoryBytes'], null),
      ) ?? pickNumber(item, ['rssMb', 'memoryMb'], null)

      options.push({
        workerId,
        zone: zoneRaw.trim() || null,
        state,
        executing: pickNumber(activity, ['totalExecuting'], pickNumber(item, ['activeTasks', 'executing'], 0)) ?? 0,
        leasedPending: pickNumber(activity, ['totalLeasedPending'], 0) ?? 0,
        cpuPercent,
        rssMb,
        ownedPartitions: (partitionMap.get(workerId) ?? []).sort((a, b) => a - b),
      })
    }

    clusterWorkerOptions.value = options.sort((a, b) => a.workerId.localeCompare(b.workerId))
    clusterPartitionCount.value = allPartitionIds.size > 0
      ? allPartitionIds.size
      : (resp.partitionCount ?? 0)
  }
  catch {
    // 拓扑接口不可达或无权限时静默降级，不阻断发起运行或详情查看
    if (!clusterGuard.isLatest(seq))
      return
    clusterWorkerOptions.value = []
    clusterPartitionCount.value = 0
  }
  finally {
    if (clusterGuard.isLatest(seq))
      clusterLoading.value = false
  }
}

/** 更新新建运行表单的路由策略 */
function onCreateRoutingStrategyChange(next: string | number): void {
  createForm.routingStrategy = normalizeRoutingStrategy(String(next))
}

/** 勾选或取消新建运行的目标区域 */
function toggleCreateZone(zone: string, checked: boolean): void {
  createForm.targetZones = toggleSelectionItem(createForm.targetZones, zone, checked)
}

/** 勾选或取消新建运行的目标节点 */
function toggleCreateWorker(workerId: string, checked: boolean): void {
  createForm.targetWorkerIds = toggleSelectionItem(createForm.targetWorkerIds, workerId, checked)
}

/** 更新实时调整弹窗中的路由策略 */
function onRoutingEditStrategyChange(next: string | number): void {
  routingEditForm.strategy = normalizeRoutingStrategy(String(next))
}

/** 勾选或取消实时调整弹窗中的目标区域 */
function toggleRoutingEditZone(zone: string, checked: boolean): void {
  routingEditForm.targetZones = toggleSelectionItem(routingEditForm.targetZones, zone, checked)
}

/** 勾选或取消实时调整弹窗中的目标节点 */
function toggleRoutingEditWorker(workerId: string, checked: boolean): void {
  routingEditForm.targetWorkerIds = toggleSelectionItem(routingEditForm.targetWorkerIds, workerId, checked)
}

/** 从资源快照 scopes 中按作用域提取并发与限速策略 */
function findResourcePolicy(rawSnapshot: unknown, scope: string, scopeId?: string): ResourcePolicySummary | null {
  const scopes = extractRecordList(rawSnapshot, ['scopes'])
  const targetScope = scope.toLowerCase()
  const targetId = scopeId?.trim().toLowerCase()
  // 忽略大小写匹配作用域名称；非全局策略同时精确匹配 scopeId
  const matched = scopes.find((item) => {
    const itemScope = pickString(item, ['scope'], '').toLowerCase()
    if (itemScope !== targetScope)
      return false
    if (targetId === undefined)
      return true
    return pickString(item, ['scopeId'], '').toLowerCase() === targetId
  })
  if (!matched)
    return null
  return {
    policyRevision: pickNumber(matched, ['policyRevision'], null),
    maxConcurrency: pickNumber(matched, ['maxConcurrency'], null),
    maxRequestsPerSecond: pickNumber(matched, ['maxRequestsPerSecond'], null),
  }
}

/** 格式化并发与限速策略为可读单行文本 */
function formatPolicySummary(policy: ResourcePolicySummary | null, fallbackKey: string): string {
  if (!policy || (policy.maxConcurrency === null && policy.maxRequestsPerSecond === null))
    return t(fallbackKey)
  const rps = policy.maxRequestsPerSecond
  if (rps !== null && rps > 0) {
    return t('maguire.runs.config_policy_format', {
      concurrency: policy.maxConcurrency ?? '-',
      rps,
      interval: (1 / rps).toFixed(1),
    })
  }
  return `${t('maguire.resources.limit')}: ${policy.maxConcurrency ?? '-'}`
}

/** 查询当前运行关联的全局上限、爬虫默认策略及 Run 专属覆写策略 */
async function loadRunSpiderPolicy(spiderId: string, runId?: string | null): Promise<void> {
  if (!canReadResources.value) {
    policyGuard.invalidate()
    runGlobalPolicy.value = null
    runSpiderPolicy.value = null
    runOwnPolicy.value = null
    return
  }
  const seq = policyGuard.next()
  try {
    const resp = await mgResources.snapshot({
      ...ctx.queryContext(),
    })
    if (!policyGuard.isLatest(seq))
      return
    runGlobalPolicy.value = findResourcePolicy(resp.snapshot, 'Global')
    runSpiderPolicy.value = isActionableId(spiderId)
      ? findResourcePolicy(resp.snapshot, 'Spider', spiderId)
      : null
    runOwnPolicy.value = isActionableId(runId)
      ? findResourcePolicy(resp.snapshot, 'Run', runId!)
      : null
  }
  catch {
    if (!policyGuard.isLatest(seq))
      return
    runGlobalPolicy.value = null
    runSpiderPolicy.value = null
    runOwnPolicy.value = null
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
  resetRunTasksState()
  policyGuard.invalidate()
  runGlobalPolicy.value = null
  runSpiderPolicy.value = null
  runOwnPolicy.value = null
  detailOpen.value = true
  detailLoading.value = true
  drainPendingInfo.value = null
  showAdvancedControls.value = false
  // 并行发起分页任务首屏查询，保证切换页签与游标信息准确
  void loadRunTasks(runId, null)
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
    // 拿到 spiderId 后异步加载全局、爬虫默认与本次 Run 的生效策略
    void loadRunSpiderPolicy(normalized?.spiderId ?? '', runId)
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

/**
 * 从运行列表行直接发起重跑（默认脱敏模式，可选 raw 原样克隆根任务）
 */
async function rerunDirectly(runId: string, mode: 'scrubbed' | 'raw' = 'scrubbed'): Promise<void> {
  if (!canMutateRuns.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  try {
    const resp = await mgRuns.rerun({
      ...ctx.queryContext(),
      runId,
      mode,
      expectedRevision: null,
      idempotencyKey: nextIdempotencyKey(`rerun-${mode}`, runId),
    })
    const newRunId = resp.runId || runId
    const scrubbedCount = pickNumber(resp.data, ['scrubbedFieldCount'], 0)
    toast.success(t('maguire.runs.rerun_created_success', { runId: newRunId, scrubbed: scrubbedCount }))
    reloadRuns()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

const runMeta = computed(() => {
  const normalized = normalizeRunItem(detail.value?.run)
  const runNode = pickRecord(detail.value?.run, ['run']) ?? detail.value?.run
  const progress = normalizeRunProgress(detail.value?.progress)
  return {
    runId: activeRunId.value ?? '',
    spiderId: normalized?.spiderId ?? '-',
    packageId: pickString(runNode, ['packageId'], ''),
    spiderVersion: normalized?.spiderVersion ?? '',
    sourceKind: normalized?.sourceKind ?? '',
    planId: normalized?.planId ?? '',
    state: normalized?.state ?? 'Unknown',
    pauseMode: normalized?.pauseMode ?? '',
    commandRevision: normalized?.commandRevision ?? 0,
    isInputSealed: progress.isInputSealed || (normalized?.isInputSealed ?? false),
    startedAt: normalized?.startedAtUtc || normalized?.createdAtUtc || '',
    progress,
  }
})

/** 本次运行的首条种子任务摘要（优先读取详情内嵌任务列表，回退到分页首行） */
const firstRunTask = computed(() => {
  const first = extractRecordList(detail.value?.tasks, ['items', 'tasks', 'data'])[0] ?? taskRows.value[0]
  return {
    targetName: pickString(first, ['targetName'], '-'),
    sourceId: pickString(first, ['sourceId'], '-'),
  }
})

/** 格式化全局硬上限策略文本 */
const runGlobalPolicyText = computed(() =>
  formatPolicySummary(runGlobalPolicy.value, 'maguire.runs.policy_global_unset'),
)

const runGlobalMaxConcurrency = computed(() => runGlobalPolicy.value?.maxConcurrency ?? null)

/** 格式化当前 Run 生效策略文本（优先 Run 专属覆写，其次爬虫默认，最后跟随全局） */
const runEffectivePolicyText = computed(() => {
  if (runOwnPolicy.value)
    return formatPolicySummary(runOwnPolicy.value, 'maguire.runs.config_follow_global')
  return formatPolicySummary(runSpiderPolicy.value, 'maguire.runs.config_follow_global')
})

const runEffectivePolicyTag = computed<{ label: string, tone: 'info' | 'neutral' } | null>(() => {
  if (runOwnPolicy.value) {
    return {
      label: t('maguire.runs.policy_source_run'),
      tone: 'info',
    }
  }
  if (runSpiderPolicy.value) {
    return {
      label: t('maguire.runs.policy_source_spider'),
      tone: 'neutral',
    }
  }
  return null
})

/** 当前运行详情的分布式路由策略对象 */
const runRoutingPolicy = computed<RunRoutingPolicyState>(() =>
  parseRunRoutingPolicy(detail.value?.run),
)

/** 当前运行分布式路由策略的可读摘要标签 */
const runRoutingPolicyText = computed(() =>
  formatRoutingPolicySummary(runRoutingPolicy.value),
)

/** 当前运行分布式路由策略标签色调 */
const runRoutingPolicyTone = computed<'neutral' | 'info' | 'warning'>(() => {
  if (runRoutingPolicy.value.strategy === 'PinnedWorkers')
    return 'warning'
  if (runRoutingPolicy.value.strategy === 'Zone')
    return 'info'
  return 'neutral'
})

const createGlobalPolicyText = computed(() =>
  formatPolicySummary(createGlobalPolicy.value, 'maguire.runs.policy_global_unset'),
)

const createSpiderPolicyText = computed(() =>
  formatPolicySummary(createSpiderPolicy.value, 'maguire.runs.config_follow_global'),
)

const runControlState = computed(() =>
  computeRunControlState(
    runMeta.value.state,
    runMeta.value.isInputSealed,
    ctx.hasExplicitRuntime,
  ),
)

const canEditRunPolicy = computed(() =>
  canManageResources.value
  && ctx.hasExplicitRuntime
  && isActionableId(activeRunId.value)
  && !runControlState.value.isTerminalRun,
)

/** 是否允许对当前运行实时调整分布式路由策略 */
const canEditRunRouting = computed(() =>
  canMutateRuns.value
  && isActionableId(activeRunId.value)
  && !runControlState.value.isTerminalRun,
)

const editRunPolicyTitle = computed(() => {
  if (!ctx.hasExplicitRuntime)
    return t('maguire.runs.disabled_runtime_hint')
  return runControlState.value.isTerminalRun
    ? t('maguire.runs.policy_edit_terminal_hint')
    : undefined
})

/** 打开当前运行的在线策略调整弹窗 */
function openRunPolicyEdit(): void {
  if (!canEditRunPolicy.value)
    return
  const source = runOwnPolicy.value ?? runSpiderPolicy.value ?? runGlobalPolicy.value
  const cap = runGlobalMaxConcurrency.value
  const seedConcurrency = source?.maxConcurrency ?? cap ?? 1
  policyEditConcurrency.value = cap !== null
    ? Math.min(seedConcurrency, cap)
    : seedConcurrency
  policyEditRps.value = source?.maxRequestsPerSecond ?? null
  policyEditOpen.value = true
}

/** 保存当前 Run 专属并发与限速策略，并刷新概览展示 */
async function onRunPolicyEditSubmit(): Promise<void> {
  const runId = activeRunId.value
  if (!canEditRunPolicy.value || !runId || policyEditConcurrency.value === null)
    return
  const cap = runGlobalMaxConcurrency.value
  // 客户端先校验不超过全局硬上限，给出即时反馈
  if (cap !== null && policyEditConcurrency.value > cap) {
    toast.warning(t('maguire.runs.policy_exceeds_global_cap', { max: cap }))
    return
  }
  policyEditSaving.value = true
  try {
    const patch: Record<string, unknown> = {
      maxConcurrency: Math.trunc(policyEditConcurrency.value),
      maxRequestsPerSecond: policyEditRps.value !== null && policyEditRps.value > 0
        ? policyEditRps.value
        : null,
    }
    if (runOwnPolicy.value?.policyRevision !== null && runOwnPolicy.value?.policyRevision !== undefined && runOwnPolicy.value.policyRevision > 0)
      patch.expectedRevision = runOwnPolicy.value.policyRevision

    await mgResources.patchPolicy({
      ...ctx.queryContext(),
      scope: 'Run',
      scopeId: runId,
      policyPatchJson: JSON.stringify(patch),
    })
    toast.success(t('maguire.runs.policy_edit_saved'))
    policyEditOpen.value = false
    await loadRunSpiderPolicy(runMeta.value.spiderId, runId)
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    policyEditSaving.value = false
  }
}

/** 打开实时调整分布式节点分配策略弹窗，并预填当前 Run 策略 */
function openRunRoutingEdit(): void {
  if (!canEditRunRouting.value)
    return
  const current = runRoutingPolicy.value
  routingEditForm.strategy = current.strategy
  routingEditForm.targetZones = [...current.targetZones]
  routingEditForm.targetWorkerIds = [...current.targetWorkerIds]
  routingEditOpen.value = true
  void loadClusterTopology()
}

/** 保存实时调整的分布式路由策略并刷新运行详情 */
async function onRunRoutingEditSubmit(): Promise<void> {
  const runId = activeRunId.value
  if (!canEditRunRouting.value || !runId || !ctx.runtimeCode)
    return
  if (!validateRoutingSelection(routingEditForm.strategy, routingEditForm.targetZones, routingEditForm.targetWorkerIds))
    return
  routingEditSaving.value = true
  try {
    const resp = await mgRuns.updateRouting({
      runtimeCode: ctx.runtimeCode,
      targetTenantId: ctx.normalizedTenantId,
      runId,
      strategy: routingEditForm.strategy,
      targetZones: routingEditForm.strategy === 'Zone'
        ? [...routingEditForm.targetZones]
        : null,
      targetWorkerIds: routingEditForm.strategy === 'PinnedWorkers'
        ? [...routingEditForm.targetWorkerIds]
        : null,
    })
    const reassignedCount = pickNumber(resp.data, ['reassignedTaskCount'], 0) ?? 0
    toast.success(t('maguire.runs.routing_reassigned_toast', { count: reassignedCount }))
    routingEditOpen.value = false
    await openDetail(runId, detailTab.value)
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    routingEditSaving.value = false
  }
}

const taskTotalCount = computed(() =>
  runMeta.value.progress.discovered > 0
    ? runMeta.value.progress.discovered
    : taskRows.value.length,
)

const pauseButtonTitle = computed(() => {
  if (!ctx.hasExplicitRuntime)
    return t('maguire.runs.disabled_runtime_hint')
  return runControlState.value.canPauseRun
    ? undefined
    : t('maguire.runs.disabled_pause_hint')
})

const resumeButtonTitle = computed(() => {
  if (!ctx.hasExplicitRuntime)
    return t('maguire.runs.disabled_runtime_hint')
  return runControlState.value.canResumeRun
    ? undefined
    : t('maguire.runs.disabled_resume_hint')
})

const cancelButtonTitle = computed(() => {
  if (!ctx.hasExplicitRuntime)
    return t('maguire.runs.disabled_runtime_hint')
  return runControlState.value.canCancelRun
    ? undefined
    : t('maguire.runs.disabled_cancel_hint')
})

const appendButtonTitle = computed(() => {
  if (!ctx.hasExplicitRuntime)
    return t('maguire.runs.disabled_runtime_hint')
  return runControlState.value.canAppendTask
    ? undefined
    : t('maguire.runs.disabled_append_hint')
})

const rerunButtonTitle = computed(() =>
  ctx.hasExplicitRuntime
    ? undefined
    : t('maguire.runs.disabled_runtime_hint'),
)

// 进入终态时自动收起高级控制面板，避免暴露无效控制项
watch(() => runControlState.value.canShowAdvanced, (allowed) => {
  if (!allowed)
    showAdvancedControls.value = false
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
  const targetCacheKey = spiderNames.currentCacheKey.value
  try {
    const resp = await mgSpiders.list({
      ...ctx.queryContext(),
    })
    if (!spiderGuard.isLatest(seq))
      return
    spiderNames.registerFromResponse(resp, targetCacheKey, resp.coverage === 'complete')
    const bySpider = new Map<string, Set<string>>()
    for (const entry of extractRecordList(resp.data, ['items', 'spiders', 'data'])) {
      const state = pickString(entry, ['state', 'status'], 'Active')
      if (state.toLowerCase() !== 'active')
        continue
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

/** 清空并按给定对象重填引导表单与数组草稿，同步更新 payloadJson */
function applySchemaFormObject(source: Record<string, unknown>, extra: Record<string, unknown> = {}): void {
  for (const key of Object.keys(schemaFormValues))
    delete schemaFormValues[key]
  for (const key of Object.keys(schemaArrayDrafts))
    delete schemaArrayDrafts[key]
  schemaExtraPayload.value = extra
  for (const field of schemaFields.value) {
    if (Object.hasOwn(source, field.key)) {
      const value = source[field.key]
      schemaFormValues[field.key] = value
      if (field.type === 'array')
        schemaArrayDrafts[field.key] = formatArrayInputText(value)
    }
    else if (field.type === 'array') {
      schemaArrayDrafts[field.key] = ''
    }
  }
  createForm.payloadJson = schemaValuesToPayloadJson(schemaFields.value, schemaFormValues, schemaExtraPayload.value)
}

/** 一键将当前 Spider schema 声明的默认值/示例填入引导表单与 JSON */
function applyRecommendedDefaults(): void {
  if (schemaFields.value.length === 0)
    return
  const defaults = buildDefaultPayloadFromSchema(configSchema.value)
  applySchemaFormObject(defaults, {})
  toast.success(t('maguire.runs.defaults_applied'))
}

/** 更新单个引导表单字段值并实时同步 payloadJson */
function setSchemaFieldValue(field: SchemaFieldSpec, value: unknown): void {
  if (value === undefined || value === null || value === '')
    delete schemaFormValues[field.key]
  else
    schemaFormValues[field.key] = value
  createForm.payloadJson = schemaValuesToPayloadJson(schemaFields.value, schemaFormValues, schemaExtraPayload.value)
}

/** 处理引导表单数组文本框变更，转换为对应类型数组后同步 JSON */
function onSchemaArrayDraftChange(field: SchemaFieldSpec, raw: string): void {
  schemaArrayDrafts[field.key] = raw
  const parsed = parseArrayInputText(raw, field.itemType)
  if (parsed.length === 0)
    delete schemaFormValues[field.key]
  else
    schemaFormValues[field.key] = parsed
  createForm.payloadJson = schemaValuesToPayloadJson(schemaFields.value, schemaFormValues, schemaExtraPayload.value)
}

/** 处理引导表单嵌套对象 JSON 输入变更 */
function onSchemaObjectJsonChange(field: SchemaFieldSpec, raw: string): void {
  const trimmed = raw.trim()
  if (!trimmed) {
    delete schemaFormValues[field.key]
    createForm.payloadJson = schemaValuesToPayloadJson(schemaFields.value, schemaFormValues, schemaExtraPayload.value)
    return
  }
  try {
    const parsed = JSON.parse(trimmed) as unknown
    if (parsed !== null && typeof parsed === 'object' && !Array.isArray(parsed)) {
      schemaFormValues[field.key] = parsed
      createForm.payloadJson = schemaValuesToPayloadJson(schemaFields.value, schemaFormValues, schemaExtraPayload.value)
    }
  }
  catch {
    // 输入未完成时暂不同步非法 JSON 对象，交由最终提交校验兜底
  }
}

/** 安全将未知值转换为 XNumberInput 所需的可空数字 */
function asSchemaNumber(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value)
    ? value
    : null
}

/** 安全将未知值转换为文本输入字符串 */
function asSchemaString(value: unknown): string {
  if (value === undefined || value === null)
    return ''
  return typeof value === 'string'
    ? value
    : String(value)
}

/** 为指定爬虫构造真实可用的 2 行批量 JSONL 示例，避免出现空的 {}\n{} */
function buildBatchJsonlExample(spiderId: string, fields: ReadonlyArray<SchemaFieldSpec>): string {
  const normalizedId = spiderId.trim().toLowerCase()

  // 内置示例爬虫直接提供贴合业务的参数组合
  if (normalizedId === 'weather-forecast' || normalizedId.includes('weather-forecast')) {
    return [
      JSON.stringify({ city: 'Beijing', forecastDays: 3 }),
      JSON.stringify({ city: 'Shanghai', forecastDays: 3 }),
    ].join('\n')
  }

  if (normalizedId === 'global-pulse' || normalizedId.includes('global-pulse')) {
    const schemaDefaults = fields.length > 0
      ? buildDefaultPayloadFromSchema(configSchema.value)
      : {}
    const baseApi = typeof schemaDefaults.apiBaseUrl === 'string' && schemaDefaults.apiBaseUrl.trim()
      ? schemaDefaults.apiBaseUrl.trim()
      : 'https://api.open-meteo.com'
    const baseDays = typeof schemaDefaults.forecastDays === 'number'
      ? schemaDefaults.forecastDays
      : 3
    const baseDelay = typeof schemaDefaults.stepDelayMs === 'number'
      ? schemaDefaults.stepDelayMs
      : 200
    return [
      JSON.stringify({
        cities: ['Beijing', 'Shanghai'],
        forecastDays: baseDays,
        stepDelayMs: baseDelay,
        apiBaseUrl: baseApi,
      }),
      JSON.stringify({
        cities: ['Guangzhou', 'Shenzhen'],
        forecastDays: baseDays,
        stepDelayMs: baseDelay,
        apiBaseUrl: baseApi,
      }),
    ].join('\n')
  }

  // 有 configurationSchema 时按默认值/examples 派生两行有差异的合法 JSON
  if (fields.length > 0) {
    const row1 = buildDefaultPayloadFromSchema(configSchema.value)
    if (Object.keys(row1).length === 0) {
      for (const field of fields.slice(0, 2)) {
        if (field.type === 'integer' || field.type === 'number')
          row1[field.key] = field.minimum ?? 1
        else if (field.type === 'boolean')
          row1[field.key] = true
        else if (field.type === 'array')
          row1[field.key] = ['sample-1']
        else if (field.type === 'object')
          row1[field.key] = { key: 'value' }
        else
          row1[field.key] = 'sample-1'
      }
    }

    const row2: Record<string, unknown> = JSON.parse(JSON.stringify(row1)) as Record<string, unknown>
    let varied = false
    for (const field of fields) {
      // 优先选用 schema 中声明的第二个示例值
      if (field.examples.length > 1) {
        row2[field.key] = field.examples[1]
        varied = true
        break
      }
    }
    if (!varied) {
      for (const field of fields) {
        const val = row2[field.key]
        if (typeof val === 'string' && val.length > 0) {
          row2[field.key] = val.endsWith('-1')
            ? val.replace(/-1$/, '-2')
            : `${val}-2`
          varied = true
          break
        }
        if (Array.isArray(val) && val.length > 0 && typeof val[0] === 'string') {
          row2[field.key] = [`${val[0]}-2`]
          varied = true
          break
        }
        if (typeof val === 'number' && Number.isFinite(val)) {
          row2[field.key] = val + 1
          varied = true
          break
        }
      }
    }
    return [
      JSON.stringify(row1),
      JSON.stringify(row2),
    ].join('\n')
  }

  // 无 schema 时仍提供带明确语义键名的兜底示例
  return [
    JSON.stringify({ target: 'sample-1' }),
    JSON.stringify({ target: 'sample-2' }),
  ].join('\n')
}

/** 判断批量 JSONL 草稿是否仍为空、旧空对象占位或自动生成的示例 */
function shouldAutoFillBatchJsonl(): boolean {
  const current = createForm.batchJsonl.trim()
  if (!current || current === '{}\n{}' || current === '{}')
    return true
  return lastAutoBatchJsonl.value !== '' && current === lastAutoBatchJsonl.value.trim()
}

/** 按当前 Spider 与 Schema 自动刷新批量 JSONL 示例（不覆盖用户手工编辑内容） */
function syncBatchJsonlExample(force = false): void {
  if (!force && !shouldAutoFillBatchJsonl())
    return
  const example = buildBatchJsonlExample(createForm.spiderId, schemaFields.value)
  createForm.batchJsonl = example
  lastAutoBatchJsonl.value = example
}

/** 一键向批量 JSONL 末尾追加一行合法示例记录 */
function appendBatchExampleLine(): void {
  const exampleLines = buildBatchJsonlExample(createForm.spiderId, schemaFields.value)
    .split('\n')
    .map(line => line.trim())
    .filter(Boolean)
  const existingLines = createForm.batchJsonl
    .split('\n')
    .map(line => line.trim())
    .filter(Boolean)
  const nextLine = exampleLines[existingLines.length % exampleLines.length] ?? JSON.stringify({ target: `sample-${existingLines.length + 1}` })
  createForm.batchJsonl = existingLines.length > 0
    ? [...existingLines, nextLine].join('\n')
    : nextLine
  toast.success(t('maguire.runs.batch_example_appended'))
}

/** 将批量 JSONL 输入框重置为当前 Spider 的 2 行标准示例 */
function resetBatchJsonlExample(): void {
  syncBatchJsonlExample(true)
}

/** 切换发起运行输入模式时完成 原始 JSON ↔ 引导表单 双向同步及批量示例预填 */
function onCreateModeChange(next: 'guided' | 'single' | 'batch'): void {
  if (next === 'guided' && createMode.value !== 'guided') {
    const parsed = payloadJsonToSchemaValues(schemaFields.value, createForm.payloadJson)
    if (!parsed.valid) {
      toast.warning(t('maguire.runs.guided_sync_invalid_json'))
      return
    }
    applySchemaFormObject(parsed.values, parsed.extra)
  }
  if (next === 'batch')
    syncBatchJsonlExample(false)
  createMode.value = next
}

/** 拉取发起运行弹窗所需的全局硬上限与所选爬虫默认并发/限速策略 */
async function loadCreatePolicyContext(spiderId: string): Promise<void> {
  if (!canReadResources.value) {
    createPolicyGuard.invalidate()
    createGlobalPolicy.value = null
    createSpiderPolicy.value = null
    return
  }
  const seq = createPolicyGuard.next()
  createPolicyLoading.value = true
  try {
    const resp = await mgResources.snapshot({
      ...ctx.queryContext(),
    })
    if (!createPolicyGuard.isLatest(seq))
      return
    const gPolicy = findResourcePolicy(resp.snapshot, 'Global')
    const sPolicy = isActionableId(spiderId)
      ? findResourcePolicy(resp.snapshot, 'Spider', spiderId)
      : null
    createGlobalPolicy.value = gPolicy
    createSpiderPolicy.value = sPolicy
    // 预填覆写表单初值（若未手动开启覆写，保持随当前爬虫/全局动态同步）
    if (!createForm.overrideRunPolicy) {
      const base = sPolicy ?? gPolicy
      const cap = gPolicy?.maxConcurrency ?? null
      const seed = base?.maxConcurrency ?? cap ?? 1
      createForm.overrideMaxConcurrency = cap !== null
        ? Math.min(seed, cap)
        : seed
      createForm.overrideMaxRps = base?.maxRequestsPerSecond ?? null
    }
  }
  catch {
    if (!createPolicyGuard.isLatest(seq))
      return
    createGlobalPolicy.value = null
    createSpiderPolicy.value = null
  }
  finally {
    if (createPolicyGuard.isLatest(seq))
      createPolicyLoading.value = false
  }
}

async function loadOperationOptions(spiderId: string, version?: string | null, preferredOp?: string): Promise<void> {
  const trimmed = spiderId.trim()
  if (!trimmed || !ctx.hasExplicitRuntime) {
    opGuard.invalidate()
    operationOptions.value = []
    configSchema.value = null
    if (createMode.value === 'guided')
      createMode.value = 'single'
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
    else if (list.length > 0 && !list.some(item => item.operationId === createForm.targetName))
      createForm.targetName = list[0]!.operationId
    else if (list.length === 0)
      createForm.targetName = ''

    // 读取包内 configurationSchema 并自动切换引导表单模式，同时刷新批量 JSONL 示例
    const rawSchema = pickRecord(resp.data, ['configurationSchema', 'configSchema'])
    configSchema.value = rawSchema
    if (extractSchemaFields(rawSchema).length > 0) {
      const defaults = buildDefaultPayloadFromSchema(rawSchema)
      applySchemaFormObject(defaults, {})
      createMode.value = 'guided'
    }
    else if (createMode.value === 'guided') {
      createMode.value = 'single'
    }
    syncBatchJsonlExample(false)
  }
  catch {
    if (!opGuard.isLatest(seq))
      return
    operationOptions.value = []
    createForm.targetName = ''
    configSchema.value = null
    if (createMode.value === 'guided')
      createMode.value = 'single'
  }
  finally {
    if (opGuard.isLatest(seq))
      opsLoading.value = false
  }
}

/** 展开或收起「发起运行」抽屉内的爬虫默认策略编辑区，并预填当前真实值 */
function toggleSpiderDefaultEditor(): void {
  if (editingSpiderDefault.value) {
    editingSpiderDefault.value = false
    return
  }
  const source = createSpiderPolicy.value ?? createGlobalPolicy.value
  const cap = createGlobalMaxConcurrency.value
  const seed = source?.maxConcurrency ?? cap ?? 1
  spiderDefaultConcurrency.value = cap !== null
    ? Math.min(seed, cap)
    : seed
  spiderDefaultRps.value = source?.maxRequestsPerSecond ?? null
  editingSpiderDefault.value = true
}

/** 在「发起运行」抽屉内直接保存当前爬虫默认并发与限速策略（Spider 作用域） */
async function saveSpiderDefaultPolicy(): Promise<void> {
  const spiderId = createForm.spiderId.trim()
  if (!canManageResources.value || !ctx.hasExplicitRuntime || !isActionableId(spiderId) || spiderDefaultConcurrency.value === null)
    return
  const cap = createGlobalMaxConcurrency.value
  // 客户端提前校验全局硬上限，避免提交无效并发值
  if (cap !== null && spiderDefaultConcurrency.value > cap) {
    toast.warning(t('maguire.runs.policy_exceeds_global_cap', { max: cap }))
    return
  }
  spiderDefaultSaving.value = true
  try {
    const patch: Record<string, unknown> = {
      maxConcurrency: Math.trunc(spiderDefaultConcurrency.value),
      maxRequestsPerSecond: spiderDefaultRps.value !== null && spiderDefaultRps.value > 0
        ? spiderDefaultRps.value
        : null,
    }
    if (createSpiderPolicy.value?.policyRevision !== null && createSpiderPolicy.value?.policyRevision !== undefined && createSpiderPolicy.value.policyRevision > 0)
      patch.expectedRevision = createSpiderPolicy.value.policyRevision

    await mgResources.patchPolicy({
      ...ctx.queryContext(),
      scope: 'Spider',
      scopeId: spiderId,
      policyPatchJson: JSON.stringify(patch),
    })
    toast.success(t('maguire.runs.spider_default_saved'))
    editingSpiderDefault.value = false
    await loadCreatePolicyContext(spiderId)
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    spiderDefaultSaving.value = false
  }
}

function onCreateSpiderChange(val: string | number | Array<string | number> | null): void {
  createForm.spiderId = typeof val === 'string'
    ? val
    : ''
  createForm.spiderVersion = ''
  createForm.targetName = ''
  createForm.overrideRunPolicy = false
  editingSpiderDefault.value = false
  void loadOperationOptions(createForm.spiderId, null)
  void loadCreatePolicyContext(createForm.spiderId)
}

function openCreate(presetSpiderId?: string, presetOperationId?: string, presetVersion?: string): void {
  if (!canMutateRuns.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  createForm.spiderId = presetSpiderId ?? ''
  createForm.spiderVersion = presetVersion ?? ''
  createForm.targetName = presetOperationId ?? ''
  createForm.sourceId = ''
  createForm.sealInput = true
  createForm.maxAttempts = 3
  createForm.dedupEnabled = true
  createForm.overrideRunPolicy = false
  createForm.overrideMaxConcurrency = null
  createForm.overrideMaxRps = null
  createForm.routingStrategy = 'AutoBalanced'
  createForm.targetZones = []
  createForm.targetWorkerIds = []
  editingSpiderDefault.value = false
  spiderDefaultConcurrency.value = null
  spiderDefaultRps.value = null
  createForm.payloadJson = '{}'
  configSchema.value = null
  const initialBatch = buildBatchJsonlExample(createForm.spiderId, [])
  createForm.batchJsonl = initialBatch
  lastAutoBatchJsonl.value = initialBatch
  schemaExtraPayload.value = {}
  for (const key of Object.keys(schemaFormValues))
    delete schemaFormValues[key]
  for (const key of Object.keys(schemaArrayDrafts))
    delete schemaArrayDrafts[key]
  createMode.value = 'single'
  createErrors.clear()
  createOpen.value = true
  // 并行拉取 Spider 列表、策略上下文与集群节点实时压力
  void loadSpiderOptions()
  void loadCreatePolicyContext(createForm.spiderId)
  void loadClusterTopology()
  if (createForm.spiderId)
    void loadOperationOptions(createForm.spiderId, createForm.spiderVersion || null, presetOperationId)
}

function buildCreatePayload(): string {
  const targetName = createForm.targetName.trim()
  const sourceId = createForm.sourceId.trim()
  const maxAttempts = Math.max(1, Math.trunc(createForm.maxAttempts ?? 3))
  const rawInputs: unknown[] = createMode.value === 'batch'
    ? createForm.batchJsonl.split('\n').map(line => line.trim()).filter(Boolean).map(line => JSON.parse(line) as unknown)
    : [
        JSON.parse(createForm.payloadJson) as unknown,
      ]

  const tasks = rawInputs.map(input => ({
    kind: 'Operation',
    targetName,
    input,
    maxAttempts,
    dedupEnabled: createForm.dedupEnabled,
    ...(sourceId
      ? { sourceId }
      : {}),
  }))

  const body: Record<string, unknown> = {
    spiderId: createForm.spiderId.trim(),
    sealInput: createForm.sealInput,
    tasks,
    routingPolicy: {
      strategy: createForm.routingStrategy,
      targetZones: createForm.routingStrategy === 'Zone'
        ? [...createForm.targetZones]
        : null,
      targetWorkerIds: createForm.routingStrategy === 'PinnedWorkers'
        ? [...createForm.targetWorkerIds]
        : null,
    },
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
  // 操作列表仍在加载中时阻止提交，避免将旧 Spider 的操作或空操作提交到后端
  if (opsLoading.value)
    return
  // 引导表单模式下提交前再同步一次 JSON，确保校验与提交内容一致
  if (createMode.value === 'guided')
    createForm.payloadJson = schemaValuesToPayloadJson(schemaFields.value, schemaFormValues, schemaExtraPayload.value)
  if (!createErrors.check())
    return
  if (!validateRoutingSelection(createForm.routingStrategy, createForm.targetZones, createForm.targetWorkerIds))
    return
  if (createForm.overrideRunPolicy && createForm.overrideMaxConcurrency !== null) {
    const cap = createGlobalMaxConcurrency.value
    if (cap !== null && createForm.overrideMaxConcurrency > cap) {
      toast.warning(t('maguire.runs.policy_exceeds_global_cap', { max: cap }))
      return
    }
  }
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
    const resp = await mgRuns.create({
      ...ctx.queryContext(),
      payloadJson,
    })
    const createdRunId = resp.runId || pickString(resp.data, ['runId', 'id'], '')
    // 开启本次运行策略覆写时，自动为新生成的 runId 下发 Run 作用域并发/限速策略
    if (
      createForm.overrideRunPolicy
      && canManageResources.value
      && isActionableId(createdRunId)
      && createForm.overrideMaxConcurrency !== null
    ) {
      try {
        await mgResources.patchPolicy({
          ...ctx.queryContext(),
          scope: 'Run',
          scopeId: createdRunId,
          policyPatchJson: JSON.stringify({
            maxConcurrency: Math.trunc(createForm.overrideMaxConcurrency),
            maxRequestsPerSecond: createForm.overrideMaxRps !== null && createForm.overrideMaxRps > 0
              ? createForm.overrideMaxRps
              : null,
          }),
        })
        toast.success(t('maguire.runs.create_with_policy_saved', { runId: createdRunId }))
      }
      catch (patchError) {
        toast.warning(t('maguire.runs.create_policy_patch_failed', {
          runId: createdRunId,
          msg: patchError instanceof Error
            ? patchError.message
            : String(patchError),
        }))
      }
    }
    else {
      toast.success(t('maguire.runs.control_success', { action: 'create' }))
    }
    createOpen.value = false
    reloadRuns()
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    createSubmitting.value = false
  }
}

/** 打开追加任务弹窗，并按当前运行真实入口操作与输入载荷预填合法示例 */
function openAppendModal(): void {
  const firstTask = extractRecordList(detail.value?.tasks, ['items', 'tasks', 'data'])[0] ?? taskRows.value[0]
  const rawTarget = firstRunTask.value.targetName !== '-'
    ? firstRunTask.value.targetName
    : (operationOptions.value[0]?.operationId ?? '')
  const rawInput = pickRecord(firstTask, ['input'])
  let seedInput: unknown = rawInput
  if (!seedInput || Object.keys(seedInput).length === 0) {
    const firstExampleLine = buildBatchJsonlExample(runMeta.value.spiderId, []).split('\n')[0] ?? ''
    try {
      seedInput = JSON.parse(firstExampleLine) as unknown
    }
    catch {
      seedInput = { target: 'sample-1' }
    }
  }
  appendPayloadJson.value = JSON.stringify({
    tasks: [
      {
        kind: 'Operation',
        targetName: rawTarget,
        input: seedInput,
      },
    ],
    seal: false,
  }, null, 2)
  appendErrors.clear()
  appendOpen.value = true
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

/**
 * 在运行详情抽屉中执行暂停、恢复、取消或重跑（支持脱敏重跑与原样重跑）
 */
async function controlRun(action: 'pause' | 'resume' | 'cancel' | 'rerun' | 'rerunRaw'): Promise<void> {
  if (!canMutateRuns.value || !activeRunId.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const runId = activeRunId.value
  const title = action === 'rerunRaw'
    ? t('maguire.runs.confirm_rerun_raw_title')
    : t(`maguire.runs.confirm_${action}_title`)
  const description = action === 'rerunRaw'
    ? t('maguire.runs.confirm_rerun_raw_desc', { runId })
    : t(`maguire.runs.confirm_${action}_desc`, { runId })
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
    // 区分脱敏重跑（scrubbed）与原样重跑（raw）模式
    const req = {
      ...ctx.queryContext(),
      runId,
      mode: action === 'pause'
        ? pauseMode.value
        : action === 'rerunRaw'
          ? 'raw'
          : action === 'rerun'
            ? 'scrubbed'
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

    const isRerun = action === 'rerun' || action === 'rerunRaw'
    if (isRerun) {
      const newRunId = resp.runId || runId
      const scrubbedCount = pickNumber(resp.data, ['scrubbedFieldCount'], 0)
      drainPendingInfo.value = null
      toast.success(t('maguire.runs.rerun_created_success', { runId: newRunId, scrubbed: scrubbedCount }))
      reloadRuns()
      await openDetail(newRunId)
      return
    }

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
    key: 'businessKey',
    title: t('maguire.failures.business_key'),
    minWidth: 128,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, pickString(row, ['businessKey'], '-')),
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
  policyGuard.invalidate()
  createPolicyGuard.invalidate()
  clusterGuard.invalidate()
  resetRunTasksState()
  detailOpen.value = false
  policyEditOpen.value = false
  routingEditOpen.value = false
  attemptDrawerOpen.value = false
  replayModalOpen.value = false
  activeRunId.value = null
  activeFailure.value = null
  attempts.value = []
  detail.value = null
  waitAge.value = null
  runGlobalPolicy.value = null
  runSpiderPolicy.value = null
  runOwnPolicy.value = null
  createGlobalPolicy.value = null
  createSpiderPolicy.value = null
  clusterWorkerOptions.value = []
  clusterPartitionCount.value = 0
  editingSpiderDefault.value = false
  drainPendingInfo.value = null
  createOpen.value = false
  appendOpen.value = false
  reloadRuns()
  reloadFailures()
  // 切换运行域后同步刷新集群拓扑快照，确保节点压力视图保持最新
  if (canReadCluster.value && ctx.hasExplicitRuntime)
    void loadClusterTopology()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  reloadRuns()
  reloadFailures()
})

// 关闭运行详情抽屉时清理选中 Run、任务筛选与在途请求，确保下次打开时状态干净
watch(detailOpen, (open) => {
  if (open)
    return
  detailGuard.invalidate()
  policyGuard.invalidate()
  resetRunTasksState()
  activeRunId.value = null
  traceTaskFilter.value = null
  detail.value = null
  waitAge.value = null
  drainPendingInfo.value = null
  showAdvancedControls.value = false
})

onMounted(async () => {
  const qRuntime = typeof route.query.runtimeCode === 'string'
    ? route.query.runtimeCode
    : null
  const qTenant = typeof route.query.targetTenantId === 'string'
    ? route.query.targetTenantId
    : null
  const qRunId = typeof route.query.runId === 'string'
    ? route.query.runId
    : null
  const qSpiderId = typeof route.query.spiderId === 'string'
    ? route.query.spiderId
    : undefined
  const qOperationId = typeof route.query.operationId === 'string'
    ? route.query.operationId
    : undefined
  const qVersion = typeof route.query.version === 'string'
    ? route.query.version
    : undefined

  let switchedRuntime = false
  if (qRuntime && qRuntime !== ctx.runtimeCode) {
    ctx.setRuntimeCode(qRuntime)
    switchedRuntime = true
  }
  if (qTenant)
    ctx.setTargetTenantId(qTenant)
  // 若切换了运行域，等待 watcher 清理完旧状态后再打开深链 Run 详情，避免抽屉被立即关闭
  if (switchedRuntime)
    await nextTick()

  if (route.query.tab === 'failures' && canReadFailures.value)
    activeTopTab.value = 'failures'

  if (isActionableId(qRunId)) {
    activeTopTab.value = 'runs'
    void openDetail(qRunId)
  }
  else if (route.query.action === 'create' && canManageRuns.value && ctx.hasExplicitRuntime) {
    openCreate(qSpiderId, qOperationId, qVersion)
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
                <XhDescriptionsValue>{{ spiderNames.formatSpiderLabel(runMeta.spiderId) }}</XhDescriptionsValue>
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
                <span class="mg-control-slot" :title="pauseButtonTitle">
                  <XhButton
                    size="sm"
                    variant="outline"
                    tone="warning"
                    :disabled="!runControlState.canPauseRun"
                    @click="controlRun('pause')"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.action_pause') }}</XhButtonLabel>
                  </XhButton>
                </span>
                <span class="mg-control-slot" :title="resumeButtonTitle">
                  <XhButton
                    size="sm"
                    variant="subtle"
                    tone="success"
                    :disabled="!runControlState.canResumeRun"
                    @click="controlRun('resume')"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.action_resume') }}</XhButtonLabel>
                  </XhButton>
                </span>
                <span class="mg-control-slot" :title="cancelButtonTitle">
                  <XhButton
                    size="sm"
                    variant="outline"
                    tone="danger"
                    :disabled="!runControlState.canCancelRun"
                    @click="controlRun('cancel')"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.action_cancel') }}</XhButtonLabel>
                  </XhButton>
                </span>
                <span class="mg-control-slot" :title="appendButtonTitle">
                  <XhButton
                    size="sm"
                    variant="outline"
                    :disabled="!runControlState.canAppendTask"
                    @click="openAppendModal"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.action_append') }}</XhButtonLabel>
                  </XhButton>
                </span>
                <span class="mg-control-slot" :title="rerunButtonTitle">
                  <XhButton
                    size="sm"
                    variant="outline"
                    :disabled="!runControlState.canRerun"
                    @click="controlRun('rerunRaw')"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.action_rerun_raw') }}</XhButtonLabel>
                  </XhButton>
                </span>
                <span class="mg-control-slot" :title="rerunButtonTitle">
                  <XhButton
                    size="sm"
                    variant="subtle"
                    :disabled="!runControlState.canRerun"
                    @click="controlRun('rerun')"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.action_rerun_scrubbed') }}</XhButtonLabel>
                  </XhButton>
                </span>
                <XhButton
                  v-if="runControlState.canShowAdvanced"
                  size="sm"
                  variant="ghost"
                  @click="showAdvancedControls = !showAdvancedControls"
                >
                  <XhButtonLabel>{{ t('maguire.runs.advanced_options') }}</XhButtonLabel>
                </XhButton>
              </div>
              <div v-if="showAdvancedControls && runControlState.canShowAdvanced" class="mg-advanced-panel">
                <div class="mg-advanced-field">
                  <span class="mg-advanced-label">{{ t('maguire.runs.pause_mode_label') }}</span>
                  <XSegmented v-model:value="pauseMode" :options="pauseModeOptions" />
                  <p class="mg-advanced-hint">
                    {{ t('maguire.runs.pause_mode_hint') }}
                  </p>
                </div>
                <div class="mg-advanced-field">
                  <span class="mg-advanced-label">{{ t('maguire.runs.expected_revision_label') }}</span>
                  <XNumberInput
                    v-model:value="expectedRevision"
                    :min="0"
                    :precision="0"
                    :placeholder="t('maguire.runs.expected_revision')"
                  />
                  <p class="mg-advanced-hint">
                    {{ t('maguire.runs.expected_revision_hint') }}
                  </p>
                </div>
                <div class="mg-advanced-field">
                  <span class="mg-advanced-label">{{ t('maguire.runs.idempotency_key_label') }}</span>
                  <XInput
                    v-model:value="idempotencyKey"
                    clearable
                    :placeholder="t('maguire.runs.idempotency_key')"
                  />
                  <p class="mg-advanced-hint">
                    {{ t('maguire.runs.idempotency_key_hint') }}
                  </p>
                </div>
              </div>
            </div>

            <XhTabsRoot v-model:value="detailTab" variant="line">
              <XhTabsList>
                <XhTabsTrigger value="overview">
                  {{ t('maguire.runs.tab_overview') }}
                </XhTabsTrigger>
                <XhTabsTrigger value="tasks">
                  {{ t('maguire.runs.tab_tasks') }} ({{ taskTotalCount }})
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
                  icon="lucide:sliders-horizontal"
                  :title="t('maguire.runs.config_snapshot_title')"
                >
                  <template v-if="canManageResources" #extra>
                    <span class="mg-control-slot" :title="editRunPolicyTitle">
                      <XhButton
                        size="sm"
                        variant="outline"
                        :disabled="!canEditRunPolicy"
                        @click="openRunPolicyEdit"
                      >
                        <XhButtonLabel>{{ t('maguire.runs.policy_edit_btn') }}</XhButtonLabel>
                      </XhButton>
                    </span>
                  </template>
                  <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
                    <XhDescriptionsItem>
                      <XhDescriptionsLabel>{{ t('maguire.runs.config_seed_operation') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue class="mg-mono">
                        {{ firstRunTask.targetName }}
                      </XhDescriptionsValue>
                    </XhDescriptionsItem>
                    <XhDescriptionsItem>
                      <XhDescriptionsLabel>{{ t('maguire.runs.config_source_id') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue class="mg-mono">
                        {{ firstRunTask.sourceId }}
                      </XhDescriptionsValue>
                    </XhDescriptionsItem>
                    <XhDescriptionsItem>
                      <XhDescriptionsLabel>{{ t('maguire.runs.config_package_version') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue class="mg-mono">
                        {{ runMeta.packageId || '-' }} @ {{ runMeta.spiderVersion || '-' }}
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
                      <XhDescriptionsLabel>{{ t('maguire.runs.config_plan_id') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue class="mg-mono">
                        {{ runMeta.planId || t('maguire.runs.config_manual_trigger') }}
                      </XhDescriptionsValue>
                    </XhDescriptionsItem>
                    <XhDescriptionsItem>
                      <XhDescriptionsLabel>{{ t('maguire.runs.policy_global_cap_label') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue>{{ runGlobalPolicyText }}</XhDescriptionsValue>
                    </XhDescriptionsItem>
                    <XhDescriptionsItem :span="2">
                      <XhDescriptionsLabel>{{ t('maguire.runs.policy_run_effective_label') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue>
                        <div class="mg-cell-inline">
                          <span>{{ runEffectivePolicyText }}</span>
                          <XhTagRoot v-if="runEffectivePolicyTag" variant="subtle" size="sm" :tone="runEffectivePolicyTag.tone">
                            <XhTagLabel>{{ runEffectivePolicyTag.label }}</XhTagLabel>
                          </XhTagRoot>
                        </div>
                      </XhDescriptionsValue>
                    </XhDescriptionsItem>
                    <XhDescriptionsItem :span="2">
                      <XhDescriptionsLabel>{{ t('maguire.runs.routing_current_label') }}</XhDescriptionsLabel>
                      <XhDescriptionsValue>
                        <div class="mg-routing-summary-row">
                          <XhTagRoot variant="subtle" size="sm" :tone="runRoutingPolicyTone">
                            <XhTagLabel>{{ runRoutingPolicyText }}</XhTagLabel>
                          </XhTagRoot>
                          <XhButton
                            v-if="canEditRunRouting"
                            size="sm"
                            variant="outline"
                            type="button"
                            @click="openRunRoutingEdit"
                          >
                            <XhButtonLabel>{{ t('maguire.runs.routing_edit_btn') }}</XhButtonLabel>
                          </XhButton>
                        </div>
                      </XhDescriptionsValue>
                    </XhDescriptionsItem>
                  </XhDescriptionsRoot>
                </MaguirePageCard>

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
                <div class="mg-toolbar">
                  <XSelect
                    v-model:value="taskStateFilter"
                    :options="taskStateFilterOptions"
                    class="mg-task-state-select"
                    :aria-label="t('maguire.common.status')"
                    @update:value="applyTaskFilters"
                  />
                  <XInput
                    v-model:value="taskBusinessKeyFilter"
                    clearable
                    class="mg-task-key-input"
                    :placeholder="t('maguire.runs.tasks_business_key_placeholder')"
                    :aria-label="t('maguire.failures.business_key')"
                    @keydown.enter="applyTaskFilters"
                  />
                  <XhButton size="sm" variant="outline" :disabled="tasksLoading" @click="applyTaskFilters">
                    <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
                  </XhButton>
                </div>

                <XDataTable
                  :columns="taskColumns"
                  :data="taskRows"
                  row-key="_rowKey"
                  :loading="tasksLoading"
                />

                <div class="mg-task-pager">
                  <span class="mg-task-pager__meta">
                    {{ t('maguire.runs.tasks_page_summary', {
                      page: taskPageIndex + 1,
                      count: taskRows.length,
                      total: taskTotalCount,
                    }) }}
                  </span>
                  <div class="mg-task-pager__actions">
                    <XSelect
                      :value="String(taskPageSize)"
                      :options="taskPageSizeOptions"
                      class="mg-task-size-select"
                      :aria-label="t('maguire.runs.tasks_page_size_label')"
                      @update:value="onTaskPageSizeChange"
                    />
                    <XhButton
                      size="sm"
                      variant="outline"
                      :disabled="taskPageIndex === 0 || tasksLoading"
                      @click="goTaskFirstPage"
                    >
                      <XhButtonLabel>{{ t('maguire.runs.tasks_page_first') }}</XhButtonLabel>
                    </XhButton>
                    <XhButton
                      size="sm"
                      variant="outline"
                      :disabled="taskPageIndex === 0 || tasksLoading"
                      @click="goTaskPrevPage"
                    >
                      <XhButtonLabel>{{ t('maguire.runs.tasks_page_prev') }}</XhButtonLabel>
                    </XhButton>
                    <XhButton
                      size="sm"
                      variant="outline"
                      :disabled="!taskHasMore || tasksLoading"
                      @click="goTaskNextPage"
                    >
                      <XhButtonLabel>{{ t('maguire.runs.tasks_page_next') }}</XhButtonLabel>
                    </XhButton>
                  </div>
                </div>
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

    <!-- 新建 Run 宽幅抽屉 -->
    <XhDrawerRoot v-model:open="createOpen" placement="right">
      <XhDrawerContent class="mg-drawer-create">
        <XhDrawerHeader>
          <XhDrawerTitle>{{ t('maguire.runs.create_title') }}</XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div class="mg-drawer-stack">
            <!-- 扇出机制直白说明：单条种子会自动扇出大量子任务 -->
            <XhAlertRoot tone="info" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:git-fork" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>{{ t('maguire.runs.fanout_explainer') }}</XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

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
                    @blur="() => { void loadOperationOptions(createForm.spiderId, createForm.spiderVersion || null); void loadCreatePolicyContext(createForm.spiderId) }"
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
                  <XInput
                    v-model:value="createForm.spiderVersion"
                    clearable
                    @blur="() => void loadOperationOptions(createForm.spiderId, createForm.spiderVersion || null)"
                  />
                </XhFieldControl>
              </XhFieldRoot>

              <XhFieldRoot>
                <XFieldLabel>{{ t('maguire.runs.source_id') }}</XFieldLabel>
                <XhFieldControl>
                  <XInput v-model:value="createForm.sourceId" clearable />
                </XhFieldControl>
              </XhFieldRoot>

              <div class="xh-span-2 mg-mode-toolbar">
                <div class="mg-mode-toolbar__left">
                  <span class="mg-advanced-label">{{ t('maguire.runs.input_mode') }}</span>
                  <XSegmented :value="createMode" :options="createModeOptions" @update:value="val => onCreateModeChange(val as 'guided' | 'single' | 'batch')" />
                </div>
                <XhButton
                  v-if="schemaFields.length > 0 && createMode !== 'batch'"
                  size="sm"
                  variant="outline"
                  type="button"
                  @click="applyRecommendedDefaults"
                >
                  <XhButtonLabel>{{ t('maguire.runs.fill_defaults_btn') }}</XhButtonLabel>
                </XhButton>
              </div>

              <!-- 引导表单模式：基于包内 configurationSchema 自动生成 -->
              <div v-if="createMode === 'guided'" class="xh-span-2 mg-guided-section">
                <div class="mg-guided-grid">
                  <XhFieldRoot v-for="field in schemaFields" :key="field.key" :required="field.required">
                    <XFieldLabel>
                      <span>{{ field.title }}</span>
                      <span v-if="field.title !== field.key" class="mg-field-key-hint mg-mono">{{ field.key }}</span>
                    </XFieldLabel>
                    <p v-if="field.description" class="mg-field-desc">
                      {{ field.description }}
                    </p>
                    <XhFieldControl>
                      <XhSwitch
                        v-if="field.type === 'boolean'"
                        :checked="Boolean(schemaFormValues[field.key])"
                        @update:checked="val => setSchemaFieldValue(field, val)"
                      />
                      <XNumberInput
                        v-else-if="field.type === 'integer'"
                        :value="asSchemaNumber(schemaFormValues[field.key])"
                        :min="field.minimum ?? undefined"
                        :max="field.maximum ?? undefined"
                        :precision="0"
                        @update:value="val => setSchemaFieldValue(field, val)"
                      />
                      <XNumberInput
                        v-else-if="field.type === 'number'"
                        :value="asSchemaNumber(schemaFormValues[field.key])"
                        :min="field.minimum ?? undefined"
                        :max="field.maximum ?? undefined"
                        :step="0.1"
                        :precision="2"
                        @update:value="val => setSchemaFieldValue(field, val)"
                      />
                      <XInput
                        v-else-if="field.type === 'array'"
                        :value="schemaArrayDrafts[field.key] ?? ''"
                        clearable
                        :placeholder="t('maguire.runs.array_input_placeholder')"
                        @update:value="val => onSchemaArrayDraftChange(field, val)"
                      />
                      <XJsonInput
                        v-else-if="field.type === 'object'"
                        :value="schemaFormValues[field.key] ? JSON.stringify(schemaFormValues[field.key], null, 2) : '{}'"
                        @update:value="val => onSchemaObjectJsonChange(field, val)"
                      />
                      <XInput
                        v-else
                        :value="asSchemaString(schemaFormValues[field.key])"
                        clearable
                        @update:value="val => setSchemaFieldValue(field, val)"
                      />
                    </XhFieldControl>
                  </XhFieldRoot>
                </div>
                <div class="mg-guided-preview">
                  <span class="mg-advanced-label">{{ t('maguire.runs.generated_json_preview') }}</span>
                  <XJsonBlock :raw="createForm.payloadJson" :default-expanded-depth="2" max-height="12rem" />
                </div>
              </div>

              <template v-else-if="createMode === 'single'">
                <XhAlertRoot v-if="schemaFields.length === 0" tone="info" variant="subtle" class="xh-span-2">
                  <XhAlertIndicator>
                    <Icon icon="lucide:info" width="16" height="16" />
                  </XhAlertIndicator>
                  <XhAlertContent>
                    <XhAlertDescription>{{ t('maguire.runs.no_schema_payload_hint') }}</XhAlertDescription>
                  </XhAlertContent>
                </XhAlertRoot>
                <XhFieldRoot class="xh-span-2" :invalid="createErrors.invalid('payloadJson')" required @focusout="createErrors.reveal('payloadJson')">
                  <XFieldLabel>{{ t('maguire.runs.payload_json') }}</XFieldLabel>
                  <XhFieldControl>
                    <XJsonInput v-model:value="createForm.payloadJson" />
                  </XhFieldControl>
                  <XhFieldErrorText>{{ createErrors.error('payloadJson') }}</XhFieldErrorText>
                </XhFieldRoot>
              </template>

              <XhFieldRoot v-else class="xh-span-2" :invalid="createErrors.invalid('payloadJson')" required @focusout="createErrors.reveal('payloadJson')">
                <div class="mg-batch-toolbar">
                  <XFieldLabel :help="t('maguire.runs.batch_jsonl_help')">
                    {{ t('maguire.runs.batch_jsonl') }}
                  </XFieldLabel>
                  <div class="mg-batch-toolbar__actions">
                    <XhButton
                      size="sm"
                      variant="outline"
                      type="button"
                      @click="appendBatchExampleLine"
                    >
                      <XhButtonPrefix>
                        <Icon icon="lucide:plus" width="13" height="13" />
                      </XhButtonPrefix>
                      <XhButtonLabel>{{ t('maguire.runs.batch_append_example_btn') }}</XhButtonLabel>
                    </XhButton>
                    <XhButton
                      size="sm"
                      variant="ghost"
                      type="button"
                      @click="resetBatchJsonlExample"
                    >
                      <XhButtonLabel>{{ t('maguire.runs.batch_reset_example_btn') }}</XhButtonLabel>
                    </XhButton>
                  </div>
                </div>
                <XhFieldControl>
                  <XInput v-model:value="createForm.batchJsonl" type="textarea" :rows="6" />
                </XhFieldControl>
                <XhFieldErrorText>{{ createErrors.error('payloadJson') }}</XhFieldErrorText>
              </XhFieldRoot>

              <!-- 基础执行选项 -->
              <div class="xh-span-2 mg-option-box">
                <div class="mg-option-box__head">
                  <span class="mg-advanced-label">{{ t('maguire.runs.exec_options_title') }}</span>
                </div>
                <div class="mg-exec-options-grid">
                  <XhFieldRoot>
                    <XFieldLabel>{{ t('maguire.runs.max_attempts_label') }}</XFieldLabel>
                    <XhFieldControl>
                      <XNumberInput v-model:value="createForm.maxAttempts" :min="1" :precision="0" />
                    </XhFieldControl>
                  </XhFieldRoot>
                  <XhFieldRoot>
                    <XFieldLabel>{{ t('maguire.runs.dedup_enabled_label') }}</XFieldLabel>
                    <XhFieldControl>
                      <XhSwitch v-model:checked="createForm.dedupEnabled" />
                    </XhFieldControl>
                  </XhFieldRoot>
                  <XhFieldRoot>
                    <XFieldLabel>{{ t('maguire.runs.seal_input') }}</XFieldLabel>
                    <XhFieldControl>
                      <XhSwitch v-model:checked="createForm.sealInput" />
                    </XhFieldControl>
                  </XhFieldRoot>
                </div>
              </div>

              <!-- 分布式节点与队列分配策略 -->
              <div class="xh-span-2 mg-option-box">
                <div class="mg-option-box__head">
                  <span class="mg-advanced-label">{{ t('maguire.runs.routing_section_title') }}</span>
                  <XhSpinner v-if="clusterLoading" />
                </div>
                <p class="mg-advanced-hint">
                  {{ t('maguire.runs.routing_section_hint') }}
                </p>

                <!-- 集群各节点实时压力紧凑条带 -->
                <div v-if="clusterWorkerOptions.length > 0" class="mg-routing-pressure">
                  <span class="mg-routing-subhead">{{ t('maguire.runs.routing_cluster_pressure_title') }}</span>
                  <div class="mg-routing-pressure__grid">
                    <div
                      v-for="worker in clusterWorkerOptions"
                      :key="worker.workerId"
                      class="mg-worker-pill"
                    >
                      <div class="mg-worker-pill__head">
                        <span class="mg-mono mg-worker-pill__id">{{ worker.workerId }}</span>
                        <XhTagRoot v-if="worker.zone" variant="outline" size="sm" tone="info">
                          <XhTagLabel>{{ worker.zone }}</XhTagLabel>
                        </XhTagRoot>
                      </div>
                      <div class="mg-worker-pill__meta">
                        <span>{{ formatWorkerShards(worker.ownedPartitions) }}</span>
                        <span>CPU {{ formatWorkerCpu(worker.cpuPercent) }}</span>
                        <span>{{ t('maguire.runs.active_tasks') }} {{ worker.executing }}</span>
                      </div>
                    </div>
                  </div>
                </div>

                <!-- 策略切换器 -->
                <div class="mg-routing-strategy-row">
                  <span class="mg-advanced-label">{{ t('maguire.runs.routing_strategy_label') }}</span>
                  <XSegmented
                    :value="createForm.routingStrategy"
                    :options="routingStrategyOptions"
                    @update:value="onCreateRoutingStrategyChange"
                  />
                </div>

                <!-- 自动均衡说明 -->
                <XhAlertRoot v-if="createForm.routingStrategy === 'AutoBalanced'" tone="info" variant="subtle">
                  <XhAlertIndicator>
                    <Icon icon="lucide:network" width="16" height="16" />
                  </XhAlertIndicator>
                  <XhAlertContent>
                    <XhAlertDescription>
                      {{ t('maguire.runs.routing_auto_desc', { workers: clusterWorkerOptions.length, shards: clusterPartitionCount }) }}
                    </XhAlertDescription>
                  </XhAlertContent>
                </XhAlertRoot>

                <!-- 按区域 / 机房多选 -->
                <div v-else-if="createForm.routingStrategy === 'Zone'" class="mg-routing-selector">
                  <span class="mg-routing-subhead">{{ t('maguire.runs.routing_zone_label') }}</span>
                  <div v-if="availableZoneEntries.length > 0" class="mg-routing-check-grid">
                    <XhCheckbox
                      v-for="entry in availableZoneEntries"
                      :key="entry.zone"
                      :checked="createForm.targetZones.includes(entry.zone)"
                      @update:checked="checked => toggleCreateZone(entry.zone, Boolean(checked))"
                    >
                      <span class="mg-routing-check-label">
                        <span class="mg-mono">{{ entry.zone }}</span>
                        <XhTagRoot variant="subtle" size="sm" tone="neutral">
                          <XhTagLabel>{{ entry.workerCount }}</XhTagLabel>
                        </XhTagRoot>
                      </span>
                    </XhCheckbox>
                  </div>
                  <XhAlertRoot v-else tone="warning" variant="subtle">
                    <XhAlertIndicator>
                      <Icon icon="lucide:alert-triangle" width="16" height="16" />
                    </XhAlertIndicator>
                    <XhAlertContent>
                      <XhAlertDescription>{{ t('maguire.runs.routing_zone_empty') }}</XhAlertDescription>
                    </XhAlertContent>
                  </XhAlertRoot>
                </div>

                <!-- 指定采集节点多选 -->
                <div v-else class="mg-routing-selector">
                  <span class="mg-routing-subhead">{{ t('maguire.runs.routing_workers_label') }}</span>
                  <div v-if="clusterWorkerOptions.length > 0" class="mg-routing-worker-checks">
                    <div
                      v-for="worker in clusterWorkerOptions"
                      :key="worker.workerId"
                      class="mg-worker-check-card"
                    >
                      <XhCheckbox
                        :checked="createForm.targetWorkerIds.includes(worker.workerId)"
                        @update:checked="checked => toggleCreateWorker(worker.workerId, Boolean(checked))"
                      >
                        <div class="mg-worker-check-content">
                          <div class="mg-worker-pill__head">
                            <span class="mg-mono mg-worker-pill__id">{{ worker.workerId }}</span>
                            <XhTagRoot v-if="worker.zone" variant="outline" size="sm" tone="info">
                              <XhTagLabel>{{ worker.zone }}</XhTagLabel>
                            </XhTagRoot>
                          </div>
                          <div class="mg-worker-pill__meta">
                            <span>{{ formatWorkerShards(worker.ownedPartitions) }}</span>
                            <span>CPU {{ formatWorkerCpu(worker.cpuPercent) }}</span>
                            <span>{{ t('maguire.runs.active_tasks') }} {{ worker.executing }}</span>
                          </div>
                        </div>
                      </XhCheckbox>
                    </div>
                  </div>
                  <XhAlertRoot v-else tone="warning" variant="subtle">
                    <XhAlertIndicator>
                      <Icon icon="lucide:alert-triangle" width="16" height="16" />
                    </XhAlertIndicator>
                    <XhAlertContent>
                      <XhAlertDescription>{{ t('maguire.runs.routing_workers_empty') }}</XhAlertDescription>
                    </XhAlertContent>
                  </XhAlertRoot>
                </div>
              </div>

              <!-- 并发与限速策略：全局上限只读 + 爬虫默认策略内联编辑 + 本次运行覆写 -->
              <div v-if="canReadResources" class="xh-span-2 mg-option-box">
                <div class="mg-option-box__head">
                  <span class="mg-advanced-label">{{ t('maguire.runs.policy_override_title') }}</span>
                  <XhSpinner v-if="createPolicyLoading" />
                </div>

                <!-- 全局硬上限（只读） -->
                <div class="mg-toolbar">
                  <XhTagRoot variant="outline" size="sm" tone="neutral">
                    <XhTagLabel>{{ t('maguire.runs.policy_global_cap_label') }}: {{ createGlobalPolicyText }}</XhTagLabel>
                  </XhTagRoot>
                </div>

                <!-- 当前爬虫默认策略 + 内联修改入口 -->
                <div class="mg-policy-row">
                  <XhTagRoot variant="subtle" size="sm" tone="info">
                    <XhTagLabel>{{ t('maguire.runs.policy_spider_default_label') }}: {{ createSpiderPolicyText }}</XhTagLabel>
                  </XhTagRoot>
                  <XhButton
                    v-if="canManageResources && isActionableId(createForm.spiderId)"
                    size="sm"
                    variant="outline"
                    type="button"
                    @click="toggleSpiderDefaultEditor"
                  >
                    <XhButtonLabel>{{ t('maguire.runs.edit_spider_default_policy') }}</XhButtonLabel>
                  </XhButton>
                </div>

                <!-- 爬虫默认策略内联编辑器（Spider 作用域） -->
                <div
                  v-if="editingSpiderDefault && canManageResources && isActionableId(createForm.spiderId)"
                  class="mg-spider-policy-editor"
                >
                  <div class="xh-edit-form-grid">
                    <XhFieldRoot required>
                      <XFieldLabel>{{ t('maguire.resources.max_concurrency') }}</XFieldLabel>
                      <XhFieldControl>
                        <XNumberInput
                          v-model:value="spiderDefaultConcurrency"
                          :min="1"
                          :max="createGlobalMaxConcurrency ?? undefined"
                          :precision="0"
                        />
                      </XhFieldControl>
                    </XhFieldRoot>
                    <XhFieldRoot>
                      <XFieldLabel :help="t('maguire.runs.policy_rps_hint')">
                        {{ t('maguire.resources.max_rps') }}
                      </XFieldLabel>
                      <XhFieldControl>
                        <XNumberInput
                          v-model:value="spiderDefaultRps"
                          :min="0"
                          :step="0.1"
                          :precision="2"
                        />
                      </XhFieldControl>
                    </XhFieldRoot>
                  </div>
                  <div class="mg-spider-policy-editor__actions">
                    <XhButton
                      size="sm"
                      variant="ghost"
                      type="button"
                      @click="editingSpiderDefault = false"
                    >
                      <XhButtonLabel>{{ t('common.actions.cancel') }}</XhButtonLabel>
                    </XhButton>
                    <XhButton
                      size="sm"
                      variant="solid"
                      tone="brand"
                      type="button"
                      :loading="spiderDefaultSaving"
                      :disabled="spiderDefaultConcurrency === null"
                      @click="saveSpiderDefaultPolicy"
                    >
                      <XhButtonIndicator />
                      <XhButtonLabel>{{ t('maguire.runs.save_spider_default_policy') }}</XhButtonLabel>
                    </XhButton>
                  </div>
                </div>

                <p class="mg-advanced-hint">
                  {{ t('maguire.runs.policy_override_cap_hint') }}
                </p>

                <!-- 本次运行专属覆写（Run 作用域） -->
                <XhFieldRoot v-if="canManageResources">
                  <XFieldLabel>{{ t('maguire.runs.policy_override_switch') }}</XFieldLabel>
                  <XhFieldControl>
                    <XhSwitch v-model:checked="createForm.overrideRunPolicy" />
                  </XhFieldControl>
                </XhFieldRoot>
                <div v-if="canManageResources && createForm.overrideRunPolicy" class="xh-edit-form-grid">
                  <XhFieldRoot>
                    <XFieldLabel>{{ t('maguire.resources.max_concurrency') }}</XFieldLabel>
                    <XhFieldControl>
                      <XNumberInput
                        v-model:value="createForm.overrideMaxConcurrency"
                        :min="1"
                        :max="createGlobalMaxConcurrency ?? undefined"
                        :precision="0"
                      />
                    </XhFieldControl>
                  </XhFieldRoot>
                  <XhFieldRoot>
                    <XFieldLabel :help="t('maguire.runs.policy_rps_hint')">
                      {{ t('maguire.resources.max_rps') }}
                    </XFieldLabel>
                    <XhFieldControl>
                      <XNumberInput
                        v-model:value="createForm.overrideMaxRps"
                        :min="0"
                        :step="0.1"
                        :precision="2"
                      />
                    </XhFieldControl>
                  </XhFieldRoot>
                </div>
              </div>
            </XhFormRoot>
          </div>
        </XhDrawerBody>
        <XhDrawerFooter class="mg-drawer-footer">
          <XhButton variant="subtle" type="button" :disabled="createSubmitting" @click="createOpen = false">
            <XhButtonLabel>{{ t('common.actions.cancel') }}</XhButtonLabel>
          </XhButton>
          <XhButton
            variant="solid"
            tone="brand"
            type="button"
            :loading="createSubmitting"
            :disabled="!ctx.hasExplicitRuntime || opsLoading"
            @click="onCreateSubmit"
          >
            <XhButtonIndicator />
            <XhButtonLabel>{{ t('maguire.runs.create_btn') }}</XhButtonLabel>
          </XhButton>
        </XhDrawerFooter>
      </XhDrawerContent>
    </XhDrawerRoot>

    <!-- 实时调整分布式节点分配策略弹窗 -->
    <XEditModal
      v-model:show="routingEditOpen"
      :title="t('maguire.runs.routing_edit_title')"
      :loading="routingEditSaving"
      :save-disabled="!canEditRunRouting"
      :form-id="routingEditFormId"
      :width="680"
    >
      <XhFormRoot :id="routingEditFormId" class="mg-routing-modal-form" novalidate @submit="onRunRoutingEditSubmit">
        <XhAlertRoot tone="info" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:info" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>{{ t('maguire.runs.routing_edit_hint') }}</XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <!-- 集群节点实时压力紧凑条带 -->
        <div v-if="clusterWorkerOptions.length > 0" class="mg-routing-pressure">
          <div class="mg-option-box__head">
            <span class="mg-routing-subhead">{{ t('maguire.runs.routing_cluster_pressure_title') }}</span>
            <XhSpinner v-if="clusterLoading" />
          </div>
          <div class="mg-routing-pressure__grid">
            <div
              v-for="worker in clusterWorkerOptions"
              :key="worker.workerId"
              class="mg-worker-pill"
            >
              <div class="mg-worker-pill__head">
                <span class="mg-mono mg-worker-pill__id">{{ worker.workerId }}</span>
                <XhTagRoot v-if="worker.zone" variant="outline" size="sm" tone="info">
                  <XhTagLabel>{{ worker.zone }}</XhTagLabel>
                </XhTagRoot>
              </div>
              <div class="mg-worker-pill__meta">
                <span>{{ formatWorkerShards(worker.ownedPartitions) }}</span>
                <span>CPU {{ formatWorkerCpu(worker.cpuPercent) }}</span>
                <span>{{ t('maguire.runs.active_tasks') }} {{ worker.executing }}</span>
              </div>
            </div>
          </div>
        </div>

        <div class="mg-routing-strategy-row">
          <span class="mg-advanced-label">{{ t('maguire.runs.routing_strategy_label') }}</span>
          <XSegmented
            :value="routingEditForm.strategy"
            :options="routingStrategyOptions"
            @update:value="onRoutingEditStrategyChange"
          />
        </div>

        <XhAlertRoot v-if="routingEditForm.strategy === 'AutoBalanced'" tone="info" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:network" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>
              {{ t('maguire.runs.routing_auto_desc', { workers: clusterWorkerOptions.length, shards: clusterPartitionCount }) }}
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <div v-else-if="routingEditForm.strategy === 'Zone'" class="mg-routing-selector">
          <span class="mg-routing-subhead">{{ t('maguire.runs.routing_zone_label') }}</span>
          <div v-if="availableZones.length > 0" class="mg-routing-check-grid">
            <XhCheckbox
              v-for="entry in availableZoneEntries"
              :key="entry.zone"
              :checked="routingEditForm.targetZones.includes(entry.zone)"
              @update:checked="checked => toggleRoutingEditZone(entry.zone, Boolean(checked))"
            >
              <span class="mg-routing-check-label">
                <span class="mg-mono">{{ entry.zone }}</span>
                <XhTagRoot variant="subtle" size="sm" tone="neutral">
                  <XhTagLabel>{{ entry.workerCount }}</XhTagLabel>
                </XhTagRoot>
              </span>
            </XhCheckbox>
          </div>
          <XhAlertRoot v-else tone="warning" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:alert-triangle" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.runs.routing_zone_empty') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
        </div>

        <div v-else class="mg-routing-selector">
          <span class="mg-routing-subhead">{{ t('maguire.runs.routing_workers_label') }}</span>
          <div v-if="clusterWorkerOptions.length > 0" class="mg-routing-worker-checks">
            <div
              v-for="worker in clusterWorkerOptions"
              :key="worker.workerId"
              class="mg-worker-check-card"
            >
              <XhCheckbox
                :checked="routingEditForm.targetWorkerIds.includes(worker.workerId)"
                @update:checked="checked => toggleRoutingEditWorker(worker.workerId, Boolean(checked))"
              >
                <div class="mg-worker-check-content">
                  <div class="mg-worker-pill__head">
                    <span class="mg-mono mg-worker-pill__id">{{ worker.workerId }}</span>
                    <XhTagRoot v-if="worker.zone" variant="outline" size="sm" tone="info">
                      <XhTagLabel>{{ worker.zone }}</XhTagLabel>
                    </XhTagRoot>
                  </div>
                  <div class="mg-worker-pill__meta">
                    <span>{{ formatWorkerShards(worker.ownedPartitions) }}</span>
                    <span>CPU {{ formatWorkerCpu(worker.cpuPercent) }}</span>
                    <span>{{ t('maguire.runs.active_tasks') }} {{ worker.executing }}</span>
                  </div>
                </div>
              </XhCheckbox>
            </div>
          </div>
          <XhAlertRoot v-else tone="warning" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:alert-triangle" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.runs.routing_workers_empty') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
        </div>
      </XhFormRoot>
    </XEditModal>

    <!-- 在线调整本次运行策略弹窗 -->
    <XEditModal
      v-model:show="policyEditOpen"
      :title="t('maguire.runs.policy_edit_modal_title')"
      :loading="policyEditSaving"
      :save-disabled="!canEditRunPolicy || policyEditConcurrency === null"
      :form-id="policyEditFormId"
      :width="540"
    >
      <XhFormRoot :id="policyEditFormId" class="xh-edit-form-grid" novalidate @submit="onRunPolicyEditSubmit">
        <XhAlertRoot tone="info" variant="subtle" class="xh-span-2">
          <XhAlertIndicator>
            <Icon icon="lucide:info" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>{{ t('maguire.runs.policy_edit_live_tip') }}</XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <div class="xh-span-2 mg-toolbar">
          <XhTagRoot variant="outline" size="sm" tone="neutral">
            <XhTagLabel>{{ t('maguire.runs.policy_global_cap_label') }}: {{ runGlobalPolicyText }}</XhTagLabel>
          </XhTagRoot>
        </div>

        <XhFieldRoot required>
          <XFieldLabel>{{ t('maguire.resources.max_concurrency') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput
              v-model:value="policyEditConcurrency"
              :min="1"
              :max="runGlobalMaxConcurrency ?? undefined"
              :precision="0"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel :help="t('maguire.runs.policy_rps_hint')">
            {{ t('maguire.resources.max_rps') }}
          </XFieldLabel>
          <XhFieldControl>
            <XNumberInput
              v-model:value="policyEditRps"
              :min="0"
              :step="0.1"
              :precision="2"
            />
          </XhFieldControl>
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

.mg-control-slot {
  display: inline-flex;
}

.mg-advanced-panel {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr));
  gap: var(--xh-space-3);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-advanced-field {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}

.mg-advanced-label {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-advanced-hint {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-task-state-select {
  inline-size: 10rem;
}

.mg-task-key-input {
  flex: 1;
  min-inline-size: 12rem;
  max-inline-size: 20rem;
}

.mg-task-pager {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding-block-start: var(--xh-space-1);
}

.mg-task-pager__meta {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-task-pager__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-task-size-select {
  inline-size: 6rem;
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

.mg-mode-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-mode-toolbar__left {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-guided-section {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-guided-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(16rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-field-key-hint {
  margin-inline-start: var(--xh-space-1_5);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-field-desc {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-guided-preview {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-option-box {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-option-box__head {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-exec-options-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(10rem, 1fr));
  gap: var(--xh-space-3);
  align-items: center;
}

.mg-drawer-footer {
  display: flex;
  flex-shrink: 0;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: flex-end;
  padding: var(--xh-space-3) var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border-block-start: 1px solid var(--xh-border-subtle);
}

.mg-policy-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-spider-policy-editor {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-default);
  border-radius: var(--xh-shape-inset);
}

.mg-spider-policy-editor__actions {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: flex-end;
}

.mg-batch-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-batch-toolbar__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-routing-summary-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-routing-modal-form {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
}

.mg-routing-pressure {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
}

.mg-routing-subhead {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

.mg-routing-pressure__grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(13rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-worker-pill {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-worker-pill__head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
  justify-content: space-between;
}

.mg-worker-pill__id {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
  overflow-wrap: anywhere;
}

.mg-worker-pill__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-routing-strategy-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-routing-selector {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
}

.mg-routing-check-grid {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-routing-check-label {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-routing-worker-checks {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(15rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-worker-check-card {
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-worker-check-content {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}
</style>
