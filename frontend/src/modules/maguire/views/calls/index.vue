<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries } from '@xihan-ui/headless'
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource, XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import type { SelectOption } from '~/types'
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
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDrawerBody,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerHeader,
  XhDrawerRoot,
  XhDrawerTitle,
  XhSeparator,
  XhSpinner,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
  XhTagLabel,
  XhTagRoot,
  XhTimelineConnector,
  XhTimelineContent,
  XhTimelineDescription,
  XhTimelineIndicator,
  XhTimelineItem,
  XhTimelineRoot,
  XhTimelineTitle,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { renderTag, SchemaPage, XDataTable, XJsonBlock } from '~/components'
import { toastLoadFailed } from '~/composables'
import { mgCalls, toPageRequest, toSchemaPageResult } from '~/contracts'
import { formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  formatCount,
  formatDurationMs,
  formatPercent,
  isActionableId,
  isJsonPayload,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

defineOptions({ name: 'MaguireCallsView' })

type SummaryResp = ResponseOf<'mg-calls.summary'>
type CallRow = ResponseOf<'mg-calls.list'>['items'][number]
type TimelineResp = ResponseOf<'mg-calls.timeline'>
type ReconciliationResp = ResponseOf<'mg-calls.reconciliation'>
type ReconciliationRow = ReconciliationResp['items'][number]
type LedgerRow = TimelineResp['ledgerEntries'][number]

const { t, locale } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const summaryGuard = createRequestGuard()
const timelineGuard = createRequestGuard()

const callsPageRef = ref<SchemaPageInstance | null>(null)
const jobsPageRef = ref<SchemaPageInstance | null>(null)
const recPageRef = ref<SchemaPageInstance | null>(null)

const loadingSummary = ref(false)
const loadingCalls = ref(false)
const loadingJobs = ref(false)
const loadingRec = ref(false)
const loading = computed(() => loadingSummary.value || loadingCalls.value || loadingJobs.value || loadingRec.value)

const showCharts = ref(false)
const activeTab = ref<'calls' | 'jobs' | 'reconciliation'>('calls')

const summary = ref<SummaryResp | null>(null)
const callTotal = ref(0)
const jobTotal = ref(0)
const reconciliation = ref<ReconciliationResp | null>(null)

const timelineOpen = ref(false)
const timelineLoading = ref(false)
const timeline = ref<TimelineResp | null>(null)

/** 行类型在 SchemaPage 边界放宽成 object，这里按对应行类型取用 */
const asCall = (row: object) => row as CallRow
const asRec = (row: object) => row as ReconciliationRow

const statusOptions: SelectOption[] = [
  { label: 'succeeded', value: 'succeeded' },
  { label: 'failed', value: 'failed' },
  { label: 'rejected', value: 'rejected' },
]

const balanceOptions = computed<SelectOption[]>(() => [
  {
    label: t('maguire.calls.balanced'),
    value: 'true',
  },
  {
    label: t('maguire.calls.unbalanced'),
    value: 'false',
  },
])

/** 拉取顶部 KPI 汇总与趋势桶数据 */
async function fetchSummary(): Promise<void> {
  const seq = summaryGuard.next()
  loadingSummary.value = true
  try {
    const resp = await mgCalls.summary({
      endpointCode: null,
      hours: ctx.hoursNumber,
    })
    if (!summaryGuard.isLatest(seq))
      return
    summary.value = resp
  }
  catch (error) {
    if (!summaryGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (summaryGuard.isLatest(seq))
      loadingSummary.value = false
  }
}

/** 刷新汇总与三张工作区列表 */
function reloadAll(): void {
  void fetchSummary()
  void callsPageRef.value?.reload()
  void jobsPageRef.value?.reload()
  void recPageRef.value?.reload()
}

/** 调用日志 SchemaPage 资源适配器 */
const callsResource: SchemaResource<CallRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingCalls.value = true
    try {
      const req = toPageRequest(params, {
        filters: {
          endpointCode: 'eq',
          businessStatus: 'eq',
        },
      })
      req.sorts = []
      const resp = await mgCalls.list(req)
      callTotal.value = resp.total
      return toSchemaPageResult(resp, params)
    }
    finally {
      loadingCalls.value = false
    }
  },
}

/** 异步作业 SchemaPage 资源适配器 */
const jobsResource: SchemaResource<CallRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingJobs.value = true
    try {
      const req = toPageRequest(params, {
        filters: {
          endpointCode: 'eq',
          jobState: 'eq',
        },
      })
      req.sorts = []
      const resp = await mgCalls.jobs(req)
      jobTotal.value = resp.total
      return toSchemaPageResult(resp, params)
    }
    finally {
      loadingJobs.value = false
    }
  },
}

/** 月度配额与账本对账 SchemaPage 资源适配器（服务端一次返回聚合明细，前端筛选与切片） */
const reconciliationResource: SchemaResource<ReconciliationRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingRec.value = true
    try {
      const resp = await mgCalls.reconciliation({})
      reconciliation.value = resp
      const keyword = typeof params.filters.keyword === 'string'
        ? params.filters.keyword.trim().toLowerCase()
        : ''
      const balancedFilter = params.filters.isBalanced
      const filtered = resp.items.filter((row) => {
        if (balancedFilter !== undefined && balancedFilter !== null && balancedFilter !== '') {
          const wantBalanced = String(balancedFilter) === 'true'
          if (row.isBalanced !== wantBalanced)
            return false
        }
        if (keyword) {
          const haystack = [
            row.clientName,
            row.clientCode,
            row.appName,
            row.appCode,
            row.serviceDisplayName,
            row.endpointCode,
            row.grantId,
          ].filter(Boolean).join(' ').toLowerCase()
          if (!haystack.includes(keyword))
            return false
        }
        return true
      })
      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: filtered.slice(start, start + params.pageSize),
        total: filtered.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      loadingRec.value = false
    }
  },
}

const callFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.calls.request_id'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.calls.request_id'),
    order: 0,
  },
  {
    key: 'requestId',
    title: t('maguire.calls.request_id'),
    dataType: 'string',
    visible: false,
    exportable: true,
    order: 1,
  },
  {
    key: 'clientName',
    title: t('maguire.calls.client_app'),
    dataType: 'string',
    minWidth: 180,
    ellipsis: true,
    exportable: true,
    order: 2,
    render: (row) => {
      const r = asCall(row)
      return r.clientName || r.appName
        ? `${r.clientName || r.clientCode || '-'} / ${r.appName || r.appCode || '-'}`
        : (r.keyPrefix
            ? `${r.keyPrefix}***`
            : '-')
    },
  },
  {
    key: 'endpointCode',
    title: t('maguire.calls.service_endpoint'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.services.endpoint_code'),
    minWidth: 190,
    ellipsis: true,
    exportable: true,
    order: 3,
    render: (row) => {
      const r = asCall(row)
      return r.displayName
        ? `${r.displayName} (${r.endpointCode})`
        : r.endpointCode
    },
  },
  {
    key: 'httpStatus',
    title: 'HTTP',
    dataType: 'number',
    width: 76,
    exportable: true,
    order: 4,
    render: row => renderTag(
      String(asCall(row).httpStatus),
      asCall(row).httpStatus < 400
        ? 'success'
        : (asCall(row).httpStatus < 500
            ? 'warning'
            : 'danger'),
    ),
  },
  {
    key: 'businessStatus',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: statusOptions,
    searchPlaceholder: t('maguire.common.status'),
    width: 108,
    exportable: true,
    order: 5,
    render: row => renderTag(asCall(row).businessStatus, statusTone(asCall(row).businessStatus)),
  },
  {
    key: 'durationMs',
    title: t('maguire.calls.duration'),
    dataType: 'number',
    width: 96,
    exportable: true,
    order: 6,
    render: row => formatDurationMs(asCall(row).durationMs),
  },
  {
    key: 'primaryRunId',
    title: t('maguire.runs.run_id'),
    dataType: 'string',
    minWidth: 136,
    ellipsis: true,
    exportable: true,
    order: 7,
    render: (row) => {
      const runId = asCall(row).primaryRunId
      return runId
        ? h('button', {
            type: 'button',
            class: 'mg-link-btn',
            onClick: () => jumpToRun(runId),
          }, runId)
        : '-'
    },
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.calls.occurred_at'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 8,
  },
])

const jobFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.calls.request_id'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.calls.request_id'),
    order: 0,
  },
  {
    key: 'clientName',
    title: t('maguire.calls.client_app'),
    dataType: 'string',
    minWidth: 170,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: (row) => {
      const r = asCall(row)
      return r.clientName || r.appName
        ? `${r.clientName || r.clientCode || '-'} / ${r.appName || r.appCode || '-'}`
        : '-'
    },
  },
  {
    key: 'endpointCode',
    title: t('maguire.calls.service_endpoint'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.services.endpoint_code'),
    minWidth: 180,
    ellipsis: true,
    exportable: true,
    order: 2,
    render: (row) => {
      const r = asCall(row)
      return r.displayName
        ? `${r.displayName} (${r.endpointCode})`
        : r.endpointCode
    },
  },
  {
    key: 'jobState',
    title: t('maguire.calls.job_state'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.calls.job_state'),
    width: 120,
    exportable: true,
    order: 3,
    render: (row) => {
      const r = asCall(row)
      const state = r.jobState ?? r.businessStatus
      return renderTag(state, statusTone(state))
    },
  },
  {
    key: 'primaryRunId',
    title: t('maguire.runs.run_id'),
    dataType: 'string',
    minWidth: 140,
    ellipsis: true,
    exportable: true,
    order: 4,
    render: (row) => {
      const runId = asCall(row).primaryRunId
      return runId
        ? h('button', {
            type: 'button',
            class: 'mg-link-btn',
            onClick: () => jumpToRun(runId),
          }, runId)
        : '-'
    },
  },
  {
    key: 'durationMs',
    title: t('maguire.calls.duration'),
    dataType: 'number',
    width: 100,
    exportable: true,
    order: 5,
    render: row => formatDurationMs(asCall(row).durationMs),
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.calls.occurred_at'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 6,
  },
  {
    key: 'completedAtUtc',
    title: t('maguire.calls.completed_at'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 7,
  },
])

const reconciliationFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.calls.client_app'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.calls.client_app'),
    order: 0,
  },
  {
    key: 'clientName',
    title: t('maguire.calls.client_app'),
    dataType: 'string',
    minWidth: 190,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: (row) => {
      const r = asRec(row)
      return r.clientName || r.appName
        ? `${r.clientName || r.clientCode || '-'} / ${r.appName || r.appCode || '-'}`
        : r.appId
    },
  },
  {
    key: 'serviceDisplayName',
    title: t('maguire.calls.service_endpoint'),
    dataType: 'string',
    minWidth: 190,
    ellipsis: true,
    exportable: true,
    order: 2,
    render: (row) => {
      const r = asRec(row)
      return r.serviceDisplayName || r.endpointCode
        ? `${r.serviceDisplayName || '-'} (${r.endpointCode || '-'})`
        : r.serviceBindingId
    },
  },
  {
    key: 'usageTotal',
    title: t('maguire.calls.usage_total'),
    dataType: 'number',
    width: 104,
    exportable: true,
    order: 3,
  },
  {
    key: 'ledgerNetTotal',
    title: t('maguire.calls.ledger_net'),
    dataType: 'number',
    width: 104,
    exportable: true,
    order: 4,
  },
  {
    key: 'totalCharged',
    title: t('maguire.calls.charged'),
    dataType: 'number',
    width: 96,
    exportable: true,
    order: 5,
  },
  {
    key: 'totalRefunded',
    title: t('maguire.calls.refunded'),
    dataType: 'number',
    width: 96,
    exportable: true,
    order: 6,
  },
  {
    key: 'discrepancy',
    title: t('maguire.calls.discrepancy'),
    dataType: 'number',
    width: 96,
    exportable: true,
    order: 7,
  },
  {
    key: 'isBalanced',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: balanceOptions.value,
    searchPlaceholder: t('maguire.common.status'),
    width: 110,
    exportable: true,
    order: 8,
    render: row => renderTag(
      asRec(row).isBalanced
        ? t('maguire.calls.balanced')
        : t('maguire.calls.unbalanced'),
      asRec(row).isBalanced
        ? 'success'
        : 'danger',
    ),
  },
])

const callsSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.calls.logs',
  pageName: t('maguire.calls.tab_logs'),
  exportPermission: 'maguire.mg-calls.read',
  rowKey: 'id',
  fields: callFields.value,
  resource: callsResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'timeline',
      title: t('maguire.calls.timeline_btn'),
      scope: 'row',
      icon: 'lucide:git-commit-horizontal',
    },
  ],
}))

const jobsSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.calls.jobs',
  pageName: t('maguire.calls.tab_jobs'),
  exportPermission: 'maguire.mg-calls.read',
  rowKey: 'id',
  fields: jobFields.value,
  resource: jobsResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'timeline',
      title: t('maguire.calls.timeline_btn'),
      scope: 'row',
      icon: 'lucide:git-commit-horizontal',
    },
  ],
}))

const reconciliationSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.calls.reconciliation',
  pageName: t('maguire.calls.tab_reconciliation'),
  exportPermission: 'maguire.mg-calls.read',
  rowKey: 'grantId',
  fields: reconciliationFields.value,
  resource: reconciliationResource as unknown as PageSchema['resource'],
  pageSize: 15,
}))

/** 打开 6 阶段履约时间轴抽屉 */
function onCallAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asCall(payload.row)
    : undefined
  if (payload.key === 'timeline' && row)
    void openTimeline(row.requestId)
}

/** 加载单次请求的 6 阶段履约时间轴与配额账本流水 */
async function openTimeline(requestId: string): Promise<void> {
  const seq = timelineGuard.next()
  timelineOpen.value = true
  timelineLoading.value = true
  timeline.value = null
  try {
    const resp = await mgCalls.timeline({ requestId })
    if (!timelineGuard.isLatest(seq))
      return
    timeline.value = resp
  }
  catch (error) {
    if (!timelineGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (timelineGuard.isLatest(seq))
      timelineLoading.value = false
  }
}

/** 跳转到关联采集运行工作台 */
function jumpToRun(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

const statusTrendRows = computed(() =>
  (summary.value?.buckets ?? []).map(bucket => ({
    bucket: formatDate(bucket.bucketUtc, ctx.hoursNumber > 72
      ? 'MM-DD'
      : 'MM-DD HH:mm'),
    succeededCalls: bucket.succeededCalls,
    rejectedCalls: bucket.rejectedCalls,
    failedCalls: bucket.failedCalls,
    avgDurationMs: bucket.avgDurationMs,
  })),
)

const statusSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'succeededCalls',
    mark: 'bar',
    x: 'bucket',
    y: 'succeededCalls',
    stack: 'http',
    name: 'Succeeded',
    tone: 'success',
  },
  {
    id: 'rejectedCalls',
    mark: 'bar',
    x: 'bucket',
    y: 'rejectedCalls',
    stack: 'http',
    name: 'Rejected',
    tone: 'warning',
  },
  {
    id: 'failedCalls',
    mark: 'bar',
    x: 'bucket',
    y: 'failedCalls',
    stack: 'http',
    name: 'Failed',
    tone: 'danger',
  },
])

const latencySeries = computed<CartesianSeries[]>(() => [
  {
    id: 'avgDurationMs',
    mark: 'line',
    x: 'bucket',
    y: 'avgDurationMs',
    name: 'Avg (ms)',
    tone: 'brand',
  },
])

const sixStageTimeline = computed(() => {
  const canonical = [
    {
      key: 'accepted',
      label: t('maguire.calls.stage_accepted'),
    },
    {
      key: 'auth_quota',
      label: t('maguire.calls.stage_auth_quota'),
    },
    {
      key: 'execution',
      label: t('maguire.calls.stage_spider_exec'),
    },
    {
      key: 'result',
      label: t('maguire.calls.stage_result_gen'),
    },
    {
      key: 'webhook',
      label: t('maguire.calls.stage_webhook'),
    },
    {
      key: 'billing',
      label: t('maguire.calls.stage_billing'),
    },
  ]
  const rawStages = timeline.value?.stages ?? []
  if (rawStages.length >= 6) {
    return rawStages.map((s, idx) => ({
      stage: canonical[idx]?.label ?? s.stage,
      status: s.status,
      durationMs: s.durationMs,
      detail: s.detail,
    }))
  }
  return canonical.map((slot, idx) => {
    const matched = rawStages[idx]
    return {
      stage: matched
        ? `${slot.label} (${matched.stage})`
        : slot.label,
      status: matched?.status ?? (timeline.value?.call.businessStatus === 'succeeded'
        ? 'ok'
        : 'skipped'),
      durationMs: matched?.durationMs ?? 0,
      detail: matched?.detail ?? '-',
    }
  })
})

const stageChartSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'durationMs',
    mark: 'bar',
    x: 'stage',
    y: 'durationMs',
    name: t('maguire.failures.phase_duration_ms'),
    labels: 'end',
  },
])

const ledgerColumns = computed<XDataTableColumn<LedgerRow>[]>(() => [
  {
    key: 'delta',
    title: t('maguire.calls.ledger_delta'),
    width: 90,
    align: 'right',
  },
  {
    key: 'reason',
    title: t('maguire.common.detail'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.calls.occurred_at'),
    width: 156,
    render: row => formatDate(row.occurredAtUtc),
  },
])

watch([
  () => ctx.rangeHours,
  () => ctx.refreshTick,
], () => {
  reloadAll()
})

watch(() => ctx.runtimeCode, () => {
  reloadAll()
})

onMounted(() => {
  void fetchSummary()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.calls.title')"
      :show-tenant="false"
      :loading="loading"
    >
      <template #actions>
        <XhButton size="sm" variant="ghost" @click="showCharts = !showCharts">
          <XhButtonPrefix>
            <Icon :icon="showCharts ? 'lucide:chevron-up' : 'lucide:bar-chart-2'" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ showCharts ? t('maguire.calls.hide_charts') : t('maguire.calls.show_charts') }}</XhButtonLabel>
        </XhButton>
      </template>
    </MaguireContextBar>

    <div class="mg-schema-body">
      <!-- 紧凑 KPI 汇总条 -->
      <section class="mg-kpi-grid shrink-0" :aria-label="t('maguire.calls.summary_title')">
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.calls.total_calls') }}</span>
          <strong class="mg-tile__value">{{ formatCount(summary?.totalCalls) }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.overview.kpi_api_success_rate') }}</span>
          <strong class="mg-tile__value">{{ summary ? formatPercent(summary.successRate, summary.successRate <= 1) : '-' }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.calls.p95_latency') }}</span>
          <strong class="mg-tile__value">{{ formatDurationMs(summary?.p95DurationMs) }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.calls.rejected_failed') }}</span>
          <strong class="mg-tile__value">{{ formatCount((summary?.rejectedCalls ?? 0) + (summary?.failedCalls ?? 0)) }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.calls.async_jobs_count') }}</span>
          <strong class="mg-tile__value">{{ formatCount(summary?.asyncJobs) }}</strong>
        </div>
      </section>

      <!-- 可折叠趋势图表，默认收起让数据表格首屏立即可见 -->
      <div v-if="showCharts" class="mg-charts-grid shrink-0">
        <MaguirePageCard
          icon="lucide:bar-chart-2"
          :title="t('maguire.calls.status_trend_title')"
          :loading="loadingSummary"
          :empty="!statusTrendRows.length"
        >
          <div class="mg-chart-box">
            <XhCartesianChartRoot
              :data="statusTrendRows"
              :series="statusSeries"
              :locale="locale"
              :aria-label="t('maguire.calls.status_trend_title')"
            />
          </div>
        </MaguirePageCard>

        <MaguirePageCard
          icon="lucide:activity"
          :title="t('maguire.calls.latency_trend_title')"
          :loading="loadingSummary"
          :empty="!statusTrendRows.length"
        >
          <div class="mg-chart-box">
            <XhCartesianChartRoot
              :data="statusTrendRows"
              :series="latencySeries"
              :locale="locale"
              :aria-label="t('maguire.calls.latency_trend_title')"
            />
          </div>
        </MaguirePageCard>
      </div>

      <!-- 全高三标签 SchemaPage 工作区 -->
      <XhTabsRoot v-model:value="activeTab" variant="line" class="mg-schema-tabs">
        <XhTabsList>
          <XhTabsTrigger value="calls">
            {{ t('maguire.calls.tab_logs') }} ({{ callTotal }})
          </XhTabsTrigger>
          <XhTabsTrigger value="jobs">
            {{ t('maguire.calls.tab_jobs') }} ({{ jobTotal }})
          </XhTabsTrigger>
          <XhTabsTrigger value="reconciliation">
            {{ t('maguire.calls.tab_reconciliation') }} ({{ reconciliation?.totalGrants ?? 0 }})
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="calls" class="mg-schema-tab-panel">
          <SchemaPage ref="callsPageRef" :schema="callsSchema" @action="onCallAction" />
        </XhTabsContent>

        <XhTabsContent value="jobs" class="mg-schema-tab-panel">
          <SchemaPage ref="jobsPageRef" :schema="jobsSchema" @action="onCallAction" />
        </XhTabsContent>

        <XhTabsContent value="reconciliation" class="mg-schema-tab-panel">
          <XhAlertRoot v-if="reconciliation?.truncated" tone="warning" variant="subtle" class="shrink-0">
            <XhAlertIndicator>
              <Icon icon="lucide:triangle-alert" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.calls.reconciliation_truncated') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <SchemaPage ref="recPageRef" :schema="reconciliationSchema">
            <template #toolbar-leading>
              <div v-if="reconciliation" class="mg-toolbar">
                <XhTagRoot variant="subtle" size="sm" tone="info">
                  <XhTagLabel>{{ t('maguire.calls.total_grants') }}: {{ reconciliation.totalGrants }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" :tone="reconciliation.unbalancedGrants > 0 ? 'danger' : 'success'">
                  <XhTagLabel>{{ t('maguire.calls.unbalanced_grants') }}: {{ reconciliation.unbalancedGrants }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="outline" size="sm" tone="neutral">
                  <XhTagLabel>{{ formatDate(reconciliation.reconciledAtUtc) }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </template>
          </SchemaPage>
        </XhTabsContent>
      </XhTabsRoot>
    </div>

    <!-- 6 阶段履约时间轴与响应体预览宽幅抽屉 -->
    <XhDrawerRoot v-model:open="timelineOpen" placement="right">
      <XhDrawerContent class="mg-drawer-wide">
        <XhDrawerHeader>
          <XhDrawerTitle>{{ t('maguire.calls.viz_timeline_title') }} · {{ timeline?.call.requestId }}</XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div class="mg-drawer-stack xh-loading-stage" :class="{ 'is-loading': timelineLoading }">
            <div class="xh-loading-stage__veil">
              <XhSpinner />
            </div>
            <template v-if="timeline">
              <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.calls.client_app') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>
                    {{ timeline.call.clientName || timeline.call.clientCode || '-' }} / {{ timeline.call.appName || timeline.call.appCode || '-' }}
                  </XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.calls.service_endpoint') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>
                    {{ timeline.call.displayName ? `${timeline.call.displayName} (${timeline.call.endpointCode})` : timeline.call.endpointCode }}
                  </XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>HTTP / {{ t('maguire.common.status') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>{{ timeline.call.httpStatus }} · {{ timeline.call.businessStatus }} ({{ formatDurationMs(timeline.call.durationMs) }})</XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.runs.run_id') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>
                    <button
                      v-if="timeline.call.primaryRunId"
                      type="button"
                      class="mg-link-btn"
                      @click="jumpToRun(timeline.call.primaryRunId)"
                    >
                      {{ timeline.call.primaryRunId }}
                    </button>
                    <span v-else>-</span>
                  </XhDescriptionsValue>
                </XhDescriptionsItem>
              </XhDescriptionsRoot>

              <template v-if="timeline.call.responseBodyPreview">
                <XhSeparator>{{ t('maguire.calls.response_preview') }}</XhSeparator>
                <XJsonBlock
                  v-if="isJsonPayload(timeline.call.responseBodyPreview)"
                  :raw="toPrettyJson(timeline.call.responseBodyPreview)"
                  :default-expanded-depth="2"
                  max-height="18rem"
                />
                <pre v-else class="mg-code-pre">{{ timeline.call.responseBodyPreview }}</pre>
              </template>

              <XhTimelineRoot>
                <XhTimelineItem
                  v-for="item in sixStageTimeline"
                  :key="item.stage"
                  :tone="statusTone(item.status)"
                >
                  <XhTimelineIndicator />
                  <XhTimelineConnector />
                  <XhTimelineContent>
                    <XhTimelineTitle>
                      {{ item.stage }} · {{ formatDurationMs(item.durationMs) }}
                    </XhTimelineTitle>
                    <XhTimelineDescription>
                      {{ item.status }} — {{ item.detail }}
                    </XhTimelineDescription>
                  </XhTimelineContent>
                </XhTimelineItem>
              </XhTimelineRoot>

              <div class="mg-stage-chart-box">
                <XhCartesianChartRoot
                  :data="sixStageTimeline"
                  :series="stageChartSeries"
                  orientation="horizontal"
                  :locale="locale"
                  :aria-label="t('maguire.calls.viz_timeline_title')"
                />
              </div>

              <XhSeparator>{{ t('maguire.calls.ledger_entries') }} ({{ timeline.ledgerEntries.length }})</XhSeparator>
              <XDataTable :columns="ledgerColumns" :data="timeline.ledgerEntries" row-key="id" />
            </template>
          </div>
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>

<style scoped>
.mg-charts-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-3);
}

@media (max-width: 64rem) {
  .mg-charts-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}

.mg-chart-box {
  block-size: 11rem;
  min-block-size: 10rem;
}

.mg-stage-chart-box {
  min-block-size: 13rem;
}
</style>
