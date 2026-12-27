<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries } from '@xihan-ui/headless'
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
  XhCartesianChartRoot,
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDrawerCloseTrigger,
  XhDrawerContent,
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
import { renderTag, XDataTable, XInput, XPageShell, XSelect } from '~/components'
import { toastLoadFailed } from '~/composables'
import { mgCalls } from '~/contracts'
import { blankToNull, formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  formatCount,
  formatDurationMs,
  formatPercent,
  isActionableId,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type SummaryResp = ResponseOf<'mg-calls.summary'>
type CallRow = ResponseOf<'mg-calls.list'>['items'][number]
type TimelineResp = ResponseOf<'mg-calls.timeline'>
type ReconciliationResp = ResponseOf<'mg-calls.reconciliation'>
type ReconciliationRow = ReconciliationResp['items'][number]
type LedgerRow = TimelineResp['ledgerEntries'][number]

const { t, locale } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const reqGuard = createRequestGuard()
const timelineGuard = createRequestGuard()

const loading = ref(false)
const activeTab = ref<'calls' | 'jobs' | 'reconciliation'>('calls')
const endpointFilter = ref('')
const statusFilter = ref('all')

const summary = ref<SummaryResp | null>(null)
const callRows = ref<CallRow[]>([])
const callTotal = ref(0)
const callPage = ref(1)
const callPageSize = ref(20)

const jobRows = ref<CallRow[]>([])
const jobTotal = ref(0)
const jobPage = ref(1)
const jobPageSize = ref(20)

const reconciliation = ref<ReconciliationResp | null>(null)

const timelineOpen = ref(false)
const timelineLoading = ref(false)
const timeline = ref<TimelineResp | null>(null)

const statusOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  { label: 'succeeded', value: 'succeeded' },
  { label: 'failed', value: 'failed' },
  { label: 'rejected', value: 'rejected' },
])

/** 拉取调用概览、日志、异步作业与月度账单对账 */
async function fetchAll(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const filters: Array<{ field: string, operator: 'eq', value: string }> = []
    if (endpointFilter.value.trim()) {
      filters.push({
        field: 'endpointCode',
        operator: 'eq',
        value: endpointFilter.value.trim(),
      })
    }
    if (statusFilter.value !== 'all')
      filters.push({ field: 'businessStatus', operator: 'eq', value: statusFilter.value })

    const [sumResp, listResp, jobsResp, recResp] = await Promise.all([
      mgCalls.summary({
        endpointCode: blankToNull(endpointFilter.value),
        hours: ctx.hoursNumber,
      }),
      mgCalls.list({
        page: { index: callPage.value, size: callPageSize.value },
        filters,
        sorts: [],
        keyword: null,
      }),
      mgCalls.jobs({
        page: { index: jobPage.value, size: jobPageSize.value },
        filters: [],
        sorts: [],
        keyword: null,
      }),
      mgCalls.reconciliation({}),
    ])
    if (!reqGuard.isLatest(seq))
      return
    summary.value = sumResp
    callRows.value = listResp.items
    callTotal.value = listResp.total
    jobRows.value = jobsResp.items
    jobTotal.value = jobsResp.total
    reconciliation.value = recResp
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

/** 打开 Viz #7：6 阶段 API 履约时间线抽屉 */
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

/** 跨平面跳转到运行工作台，显式携带 runtimeCode、targetTenantId 与 runId */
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

/** 状态码与平均延迟趋势图数据：严格使用服务端 `summary.buckets[]` 聚合结果 */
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

/** 标准化 6 阶段履约时间线：Accepted -> Auth & Quota -> Spider Execution -> Result Generated -> Webhook Delivered -> Billing Settled */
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

const callColumns = computed<XDataTableColumn<CallRow>[]>(() => [
  {
    key: 'requestId',
    title: t('maguire.calls.request_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.requestId),
  },
  {
    key: 'endpointCode',
    title: t('maguire.services.endpoint_code'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'httpStatus',
    title: 'HTTP',
    width: 76,
    align: 'right',
    render: row => renderTag(String(row.httpStatus), row.httpStatus < 400
      ? 'success'
      : (row.httpStatus < 500
          ? 'warning'
          : 'danger')),
  },
  {
    key: 'businessStatus',
    title: t('maguire.common.status'),
    width: 108,
    render: row => renderTag(row.businessStatus, statusTone(row.businessStatus)),
  },
  {
    key: 'durationMs',
    title: t('maguire.calls.duration'),
    width: 96,
    align: 'right',
    render: row => formatDurationMs(row.durationMs),
  },
  {
    key: 'primaryRunId',
    title: t('maguire.runs.run_id'),
    minWidth: 136,
    ellipsis: true,
    render: row => row.primaryRunId
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn',
          onClick: () => jumpToRun(row.primaryRunId!),
        }, row.primaryRunId)
      : '-',
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.calls.occurred_at'),
    width: 156,
    render: row => formatDate(row.occurredAtUtc),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 130,
    fixed: 'right',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'subtle',
      onClick: () => openTimeline(row.requestId),
    }, () => t('maguire.calls.timeline_btn')),
  },
])

const jobColumns = computed<XDataTableColumn<CallRow>[]>(() => [
  {
    key: 'requestId',
    title: t('maguire.calls.request_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.requestId),
  },
  {
    key: 'endpointCode',
    title: t('maguire.services.endpoint_code'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'jobState',
    title: t('maguire.calls.job_state'),
    width: 120,
    render: row => renderTag(row.jobState ?? row.businessStatus, statusTone(row.jobState ?? row.businessStatus)),
  },
  {
    key: 'primaryRunId',
    title: t('maguire.runs.run_id'),
    minWidth: 140,
    render: row => row.primaryRunId
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn',
          onClick: () => jumpToRun(row.primaryRunId!),
        }, row.primaryRunId)
      : '-',
  },
  {
    key: 'durationMs',
    title: t('maguire.calls.duration'),
    width: 100,
    align: 'right',
    render: row => formatDurationMs(row.durationMs),
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.calls.occurred_at'),
    width: 156,
    render: row => formatDate(row.occurredAtUtc),
  },
  {
    key: 'completedAtUtc',
    title: t('maguire.calls.completed_at'),
    width: 156,
    render: row => formatDate(row.completedAtUtc),
  },
])

const reconciliationColumns = computed<XDataTableColumn<ReconciliationRow>[]>(() => [
  {
    key: 'grantId',
    title: t('maguire.calls.grant_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.grantId),
  },
  {
    key: 'usageTotal',
    title: t('maguire.calls.usage_total'),
    width: 108,
    align: 'right',
  },
  {
    key: 'ledgerNetTotal',
    title: t('maguire.calls.ledger_net'),
    width: 108,
    align: 'right',
  },
  {
    key: 'totalCharged',
    title: t('maguire.calls.charged'),
    width: 100,
    align: 'right',
  },
  {
    key: 'totalRefunded',
    title: t('maguire.calls.refunded'),
    width: 100,
    align: 'right',
  },
  {
    key: 'discrepancy',
    title: t('maguire.calls.discrepancy'),
    width: 100,
    align: 'right',
  },
  {
    key: 'isBalanced',
    title: t('maguire.common.status'),
    width: 110,
    render: row => renderTag(row.isBalanced
      ? t('maguire.calls.balanced')
      : t('maguire.calls.unbalanced'), row.isBalanced ? 'success' : 'danger'),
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
  void fetchAll()
})

onMounted(() => {
  void fetchAll()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.calls.title')"
        :show-tenant="false"
        :loading="loading"
      />
    </template>

    <div class="mg-page">
      <!-- 指标概览条 -->
      <section class="mg-kpi-grid" :aria-label="t('maguire.calls.summary_title')">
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

      <!-- 状态码趋势与 P95 延迟双图 -->
      <div class="mg-grid-2">
        <MaguirePageCard
          icon="lucide:bar-chart-2"
          :title="t('maguire.calls.status_trend_title')"
          :loading="loading"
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
          :loading="loading"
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

      <!-- 三标签工作区：调用日志 / 异步作业 / 月度对账 -->
      <MaguirePageCard
        icon="lucide:receipt"
        :title="t('maguire.calls.workspace_title')"
        :loading="loading"
      >
        <XhTabsRoot v-model:value="activeTab" variant="line">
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

          <XhTabsContent value="calls" class="mg-tab-body">
            <div class="mg-toolbar">
              <XInput
                v-model:value="endpointFilter"
                clearable
                class="mg-filter-input"
                :placeholder="t('maguire.services.endpoint_code')"
                @enter="fetchAll"
              />
              <XSelect
                v-model:value="statusFilter"
                :options="statusOptions"
                class="mg-state-select"
                :aria-label="t('maguire.common.status')"
              />
              <XhButton size="sm" variant="outline" @click="fetchAll">
                <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
              </XhButton>
            </div>
            <XDataTable
              :columns="callColumns"
              :data="callRows"
              row-key="id"
              :loading="loading"
              :pagination="{
                page: callPage,
                pageSize: callPageSize,
                itemCount: callTotal,
                onUpdatePage: (next) => { callPage = next; void fetchAll() },
                onUpdatePageSize: (next) => { callPageSize = next; callPage = 1; void fetchAll() },
              }"
            />
          </XhTabsContent>

          <XhTabsContent value="jobs" class="mg-tab-body">
            <XDataTable
              :columns="jobColumns"
              :data="jobRows"
              row-key="id"
              :loading="loading"
              :pagination="{
                page: jobPage,
                pageSize: jobPageSize,
                itemCount: jobTotal,
                onUpdatePage: (next) => { jobPage = next; void fetchAll() },
              }"
            />
          </XhTabsContent>

          <XhTabsContent value="reconciliation" class="mg-tab-body">
            <XhAlertRoot v-if="reconciliation?.truncated" tone="warning" variant="subtle" class="mb-3">
              <XhAlertIndicator>
                <Icon icon="lucide:triangle-alert" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>{{ t('maguire.calls.reconciliation_truncated') }}</XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>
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
            <XDataTable
              :columns="reconciliationColumns"
              :data="reconciliation?.items ?? []"
              row-key="grantId"
              :loading="loading"
            />
          </XhTabsContent>
        </XhTabsRoot>
      </MaguirePageCard>
    </div>

    <!-- Viz #7: 6-Stage API Fulfillment Timeline 抽屉 -->
    <XhDrawerRoot v-model:open="timelineOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.calls.viz_timeline_title') }} · {{ timeline?.call.requestId }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div class="xh-loading-stage" :class="{ 'is-loading': timelineLoading }">
          <div class="xh-loading-stage__veil">
            <XhSpinner />
          </div>
          <div v-if="timeline" class="mg-drawer-stack">
            <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.services.endpoint_code') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ timeline.call.endpointCode }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.calls.duration') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ formatDurationMs(timeline.call.durationMs) }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>HTTP / {{ t('maguire.common.status') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ timeline.call.httpStatus }} · {{ timeline.call.businessStatus }}</XhDescriptionsValue>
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

            <div class="mg-chart-box">
              <XhCartesianChartRoot
                :data="sixStageTimeline"
                :series="stageChartSeries"
                orientation="horizontal"
                :locale="locale"
                :aria-label="t('maguire.calls.viz_timeline_title')"
              />
            </div>

            <XhSeparator>{{ t('maguire.calls.ledger_entries') }} ({{ timeline.ledgerEntries.length }})</XhSeparator>
            <XDataTable :columns="ledgerColumns" :data="timeline.ledgerEntries" row-key="id" size="sm" />
          </div>
        </div>
      </XhDrawerContent>
    </XhDrawerRoot>
  </XPageShell>
</template>

<style scoped>
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}

.mg-kpi-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(12rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-tile {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  padding: var(--xh-space-3) var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-tile__label {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-tile__value {
  font-size: var(--xh-font-size-lg);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-grid-2 {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-4);
}

@media (max-width: 64rem) {
  .mg-grid-2 {
    grid-template-columns: minmax(0, 1fr);
  }
}

.mg-chart-box {
  min-block-size: 15rem;
}

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  margin-block-end: var(--xh-space-3);
}

.mg-filter-input {
  inline-size: 14rem;
}

.mg-state-select {
  inline-size: 10rem;
}

.mg-tab-body {
  padding-block-start: var(--xh-space-3);
}

.mg-drawer-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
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
