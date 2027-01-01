<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries } from '@xihan-ui/headless'
import type { NormalizedRunItem } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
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
  XhPieChartRoot,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { renderTag, XDataTable, XPageShell } from '~/components'
import { toastLoadFailed } from '~/composables'
import { mgAlerts, mgDashboard, mgRuns } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate, formatFileSize } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  coverageTone,
  createRequestGuard,
  estimateEtaMs,
  extractRecordList,
  formatCount,
  formatDurationMs,
  formatPercent,
  healthTone,
  isActionableId,
  normalizeRunItem,
  pickNumber,
  severityTone,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'
import { useSpiderDisplayNames } from '../../composables/useSpiderDisplayNames'

type OverviewResp = ResponseOf<'mg-dashboard.overview'>
type TrendsResp = ResponseOf<'mg-dashboard.trends'>
type OutputStatsResp = ResponseOf<'mg-dashboard.output-stats'>
type CoverageResp = ResponseOf<'mg-dashboard.coverage'>
type AlertIncidentRow = ResponseOf<'mg-alerts.incidents'>['items'][number]

const { t, locale } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const spiderNames = useSpiderDisplayNames()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canReadDashboard = computed(() => auth.can('maguire.mg-dashboard.read'))
const canReadAlerts = computed(() => auth.can('maguire.mg-alerts.read'))
const canReadRuns = computed(() => auth.can('maguire.mg-runs.read'))

const loading = ref(false)
const overview = ref<OverviewResp | null>(null)
const trends = ref<TrendsResp | null>(null)
const outputStats = ref<OutputStatsResp | null>(null)
const coverage = ref<CoverageResp | null>(null)
const activeIncidents = ref<AlertIncidentRow[]>([])
const recentRuns = ref<NormalizedRunItem[]>([])

/** 并行独立拉取总览页数据源，单子源无权限或失败不会拖垮整页 */
async function fetchAll(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const query = ctx.queryContext()
    const [ovRes, trRes, outRes, covRes, incRes, runsRes] = await Promise.allSettled([
      canReadDashboard.value
        ? mgDashboard.overview(query)
        : Promise.resolve(null),
      canReadDashboard.value
        ? mgDashboard.trends({ ...query, hours: ctx.hoursNumber })
        : Promise.resolve(null),
      canReadDashboard.value
        ? mgDashboard.outputStats(query)
        : Promise.resolve(null),
      canReadDashboard.value
        ? mgDashboard.coverage(query)
        : Promise.resolve(null),
      canReadAlerts.value
        ? mgAlerts.incidents({
            page: { index: 1, size: 8 },
            filters: [
              { field: 'status', operator: 'eq', value: 'open' },
            ],
            sorts: [],
            keyword: null,
          })
        : Promise.resolve(null),
      canReadRuns.value
        ? mgRuns.list({ ...query, limit: 8 })
        : Promise.resolve(null),
    ])
    if (!reqGuard.isLatest(seq))
      return

    let firstError: unknown = null
    if (ovRes.status === 'fulfilled')
      overview.value = ovRes.value
    else
      firstError ??= ovRes.reason

    if (trRes.status === 'fulfilled')
      trends.value = trRes.value
    else
      firstError ??= trRes.reason

    if (outRes.status === 'fulfilled')
      outputStats.value = outRes.value
    else
      firstError ??= outRes.reason

    if (covRes.status === 'fulfilled')
      coverage.value = covRes.value
    else
      firstError ??= covRes.reason

    if (incRes.status === 'fulfilled')
      activeIncidents.value = incRes.value?.items ?? []
    else
      activeIncidents.value = []

    if (runsRes.status === 'fulfilled' && runsRes.value) {
      recentRuns.value = extractRecordList(runsRes.value.data, ['items', 'runs', 'data'])
        .map(normalizeRunItem)
        .filter((item): item is NormalizedRunItem => item !== null)
    }
    else {
      recentRuns.value = []
    }

    if (firstError !== null && ovRes.status === 'rejected')
      toastLoadFailed(firstError)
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

/** 点击 KPI 卡片或运行 ID 下钻到对应业务页 */
function drillTo(path: string, query?: Record<string, string>): void {
  void router.push({ path, query })
}

/** 跳转到指定 Run 工作台并透传当前运行域与租户上下文 */
function jumpToRun(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  drillTo('/maguire/runs', query)
}

/** 顶部两行 8 项核心 KPI 卡片配置 */
const kpiCards = computed(() => {
  const ov = overview.value
  return [
    {
      key: 'runtimes',
      label: t('maguire.overview.kpi_runtimes'),
      value: ov
        ? `${ov.reachableRuntimes} / ${ov.configuredRuntimes}`
        : '-',
      icon: 'lucide:server',
      path: '/maguire/cluster?tab=runtimes',
    },
    {
      key: 'activeRuns',
      label: t('maguire.overview.kpi_active_runs'),
      value: formatCount(ov?.activeRuns),
      icon: 'lucide:play-circle',
      path: '/maguire/runs',
    },
    {
      key: 'onlineWorkers',
      label: t('maguire.overview.kpi_online_workers'),
      value: formatCount(ov?.onlineWorkers),
      icon: 'lucide:cpu',
      path: '/maguire/cluster',
    },
    {
      key: 'recentFailures',
      label: t('maguire.overview.kpi_recent_failures'),
      value: formatCount(ov?.recentFailures),
      icon: 'lucide:alert-triangle',
      path: '/maguire/runs',
      query: { tab: 'failures' } as Record<string, string>,
    },
    {
      key: 'browserSessions',
      label: t('maguire.overview.kpi_browser_sessions'),
      value: formatCount(ov?.browserActiveSessions),
      icon: 'lucide:globe',
      path: '/maguire/resources',
    },
    {
      key: 'openIncidents',
      label: t('maguire.overview.kpi_open_incidents'),
      value: formatCount(ov?.openIncidents),
      icon: 'lucide:bell-ring',
      path: '/maguire/alerts',
    },
    {
      key: 'apiCalls',
      label: t('maguire.overview.kpi_api_calls_24h'),
      value: formatCount(ov?.apiCalls24h),
      icon: 'lucide:activity',
      path: '/maguire/calls',
    },
    {
      key: 'apiSuccessRate',
      label: t('maguire.overview.kpi_api_success_rate'),
      value: ov
        ? formatPercent(ov.apiSuccessRate24h, ov.apiSuccessRate24h <= 1)
        : '-',
      icon: 'lucide:shield-check',
      path: '/maguire/calls',
    },
  ]
})

/** 可视化 #1：动态任务发现 vs 完成 vs 失败趋势桶 */
const trendRows = computed(() => {
  const byBucket = new Map<string, { bucket: string, discoveries: number, completions: number, failures: number }>()
  for (const point of trends.value?.points ?? []) {
    const key = point.bucketUtc
    const row = byBucket.get(key) ?? {
      bucket: formatDate(key, 'MM-DD HH:mm'),
      discoveries: 0,
      completions: 0,
      failures: 0,
    }
    if (point.metricName === 'discoveries')
      row.discoveries += point.latestValue
    else if (point.metricName === 'completions')
      row.completions += point.latestValue
    else if (point.metricName === 'failures')
      row.failures += point.latestValue
    byBucket.set(key, row)
  }
  return [
    ...byBucket.entries(),
  ]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([, row]) => row)
})

const trendSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'discoveries',
    mark: 'line',
    x: 'bucket',
    y: 'discoveries',
    name: t('maguire.overview.series_discoveries'),
    tone: 'info',
  },
  {
    id: 'completions',
    mark: 'line',
    x: 'bucket',
    y: 'completions',
    name: t('maguire.overview.series_completions'),
    tone: 'success',
  },
  {
    id: 'failures',
    mark: 'bar',
    x: 'bucket',
    y: 'failures',
    name: t('maguire.overview.series_failures'),
    tone: 'danger',
  },
])

/** 依据末端桶的净消耗斜率推算动态 ETA */
const etaDisplay = computed(() => {
  const rows = trendRows.value
  if (rows.length < 2)
    return t('maguire.overview.eta_estimating')
  const latest = rows[rows.length - 1]!
  const prev = rows[rows.length - 2]!
  const remaining = Math.max(0, latest.discoveries - latest.completions - latest.failures)
  if (remaining === 0)
    return t('maguire.overview.eta_done')
  const netRate = (latest.completions - prev.completions) - Math.max(0, latest.discoveries - prev.discoveries)
  const eta = estimateEtaMs(remaining, netRate)
  return eta === null
    ? t('maguire.overview.eta_expanding')
    : formatDurationMs(eta)
})

/** 可视化 #5：统一采集产出统计（对齐宿主 OutputsSummaryDto） */
const outputSummary = computed(() => {
  const raw = outputStats.value?.summary
  const validRecordCount = pickNumber(raw, ['validRecordCount'], 0) ?? 0
  const totalJsonBytes = pickNumber(raw, ['totalJsonBytes'], 0) ?? 0
  const fileReferenceCount = pickNumber(raw, ['fileReferenceCount'], 0) ?? 0
  const totalLogicalBytes = pickNumber(raw, ['totalLogicalBytes'], 0) ?? 0
  const deduplicatedPhysicalBytes = pickNumber(raw, ['deduplicatedPhysicalBytes'], 0) ?? 0
  const dedupSavingsBytes = pickNumber(raw, ['dedupSavingsBytes'], Math.max(0, totalLogicalBytes - deduplicatedPhysicalBytes)) ?? 0
  const dedupRatio = totalLogicalBytes > 0
    ? Math.max(0, (dedupSavingsBytes / totalLogicalBytes) * 100)
    : 0
  return {
    validRecordCount,
    totalJsonBytes,
    fileReferenceCount,
    totalLogicalBytes,
    deduplicatedPhysicalBytes,
    dedupSavingsBytes,
    dedupRatio,
  }
})

/** 可视化 #6：运行域健康覆盖率环形图（runtime-health 模式） */
const coverageMetrics = computed(() => {
  const items = coverage.value?.items ?? []
  const coverageMode = coverage.value?.coverageMode ?? 'runtime-health'
  let fresh = 0
  let stale = 0
  let missing = 0
  for (const item of items) {
    const cov = item.coverage.toLowerCase()
    const health = item.lastHealthState.toLowerCase()
    if (cov === 'complete' && (health === 'healthy' || health === 'ok'))
      fresh += 1
    else if (cov === 'partial' || health === 'degraded')
      stale += 1
    else
      missing += 1
  }
  const total = items.length
  const rate = total > 0
    ? (fresh / total) * 100
    : 0
  return {
    coverageMode,
    total,
    fresh,
    stale,
    missing,
    rate,
    slices: [
      {
        name: t('maguire.overview.coverage_fresh'),
        value: fresh,
      },
      {
        name: t('maguire.overview.coverage_stale'),
        value: stale,
      },
      {
        name: t('maguire.overview.coverage_missing'),
        value: missing,
      },
    ].filter(item => item.value > 0),
  }
})

const incidentColumns = computed<XDataTableColumn<AlertIncidentRow>[]>(() => [
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    width: 96,
    render: row => renderTag(row.severity, severityTone(row.severity)),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 120,
    ellipsis: true,
  },
  {
    key: 'targetKey',
    title: t('maguire.alerts.target_key'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'occurrenceCount',
    title: t('maguire.alerts.occurrences'),
    width: 88,
    align: 'right',
  },
  {
    key: 'lastOccurredAtUtc',
    title: t('maguire.alerts.last_occurred'),
    width: 156,
    render: row => formatDate(row.lastOccurredAtUtc),
  },
])

const recentRunColumns = computed<XDataTableColumn<NormalizedRunItem>[]>(() => [
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn',
      onClick: () => jumpToRun(row.runId),
    }, row.runId),
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => spiderNames.renderSpiderCell(row.spiderId),
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 112,
    render: row => renderTag(row.state, statusTone(row.state)),
  },
  {
    key: 'progress',
    title: t('maguire.runs.progress'),
    width: 148,
    render: row => `${row.succeededCount} / ${row.totalMaterializedTaskCount} (${row.deadCount})`,
  },
])

watch([
  () => ctx.runtimeCode,
  () => ctx.normalizedTenantId,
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
        :title="t('maguire.overview.title')"
        :coverage="overview?.coverage ?? null"
        :loading="loading"
      />
    </template>

    <div class="mg-page">
      <!-- 两行 8 项 KPI，支持点击下钻 -->
      <section class="mg-kpi-grid" :aria-label="t('maguire.overview.kpi_section')">
        <button
          v-for="card in kpiCards"
          :key="card.key"
          type="button"
          class="mg-kpi-card"
          @click="drillTo(card.path, card.query)"
        >
          <span class="mg-kpi-card__head">
            <span class="mg-kpi-card__label">{{ card.label }}</span>
            <Icon :icon="card.icon" width="16" height="16" class="mg-kpi-card__icon" />
          </span>
          <span class="mg-kpi-card__value">{{ card.value }}</span>
        </button>
      </section>

      <!-- 核心可视化行：Viz #1 发现 vs 完成趋势 + Viz #6 运行域健康覆盖率 -->
      <div class="mg-grid-2-1">
        <MaguirePageCard
          icon="lucide:trending-up"
          :title="t('maguire.overview.viz_discovery_trend')"
          :subtitle="t('maguire.overview.viz_discovery_trend_desc')"
          :loading="loading"
          :empty="!trendRows.length"
        >
          <template #extra>
            <XhTagRoot variant="subtle" size="sm" tone="brand">
              <XhTagLabel>{{ t('maguire.overview.eta_label') }}: {{ etaDisplay }}</XhTagLabel>
            </XhTagRoot>
          </template>
          <div class="mg-chart-box">
            <XhCartesianChartRoot
              :data="trendRows"
              :series="trendSeries"
              zoom="x"
              :locale="locale"
              :aria-label="t('maguire.overview.viz_discovery_trend')"
            >
              <XhCartesianChartLegend />
              <XhCartesianChartViewport>
                <XhCartesianChartPlot />
                <XhCartesianChartEmpty />
              </XhCartesianChartViewport>
              <XhCartesianChartZoomSlider />
              <XhCartesianChartTooltip />
            </XhCartesianChartRoot>
          </div>
        </MaguirePageCard>

        <MaguirePageCard
          icon="lucide:pie-chart"
          :title="t('maguire.overview.viz_coverage')"
          :subtitle="t('maguire.overview.viz_coverage_desc')"
          :loading="loading"
          :empty="!coverageMetrics.total"
        >
          <template #extra>
            <XhButton
              size="sm"
              variant="subtle"
              @click="drillTo('/maguire/runs', { action: 'create' })"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:zap" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.overview.backfill_now') }}</XhButtonLabel>
            </XhButton>
          </template>

          <div class="mg-coverage-body">
            <XhPieChartRoot
              class="mg-coverage-pie"
              :data="coverageMetrics.slices"
              name-field="name"
              value-field="value"
              variant="donut"
              labels="outside"
              label-content="share"
              :locale="locale"
              :aria-label="t('maguire.overview.viz_coverage')"
            >
              <template #center>
                <span class="mg-donut-value">{{ formatPercent(coverageMetrics.rate) }}</span>
                <span class="mg-donut-label">{{ t('maguire.overview.coverage_center') }}</span>
              </template>
            </XhPieChartRoot>

            <div class="mg-coverage-pills">
              <XhTagRoot variant="outline" size="sm" tone="neutral">
                <XhTagLabel>{{ coverageMetrics.coverageMode }}</XhTagLabel>
              </XhTagRoot>
              <XhTagRoot variant="subtle" size="sm" tone="success">
                <XhTagLabel>{{ t('maguire.overview.coverage_fresh') }}: {{ coverageMetrics.fresh }}</XhTagLabel>
              </XhTagRoot>
              <XhTagRoot variant="subtle" size="sm" tone="warning">
                <XhTagLabel>{{ t('maguire.overview.coverage_stale') }}: {{ coverageMetrics.stale }}</XhTagLabel>
              </XhTagRoot>
              <XhTagRoot variant="subtle" size="sm" tone="danger">
                <XhTagLabel>{{ t('maguire.overview.coverage_missing') }}: {{ coverageMetrics.missing }}</XhTagLabel>
              </XhTagRoot>
            </div>
          </div>
        </MaguirePageCard>
      </div>

      <!-- Viz #5 统一采集产出统计 -->
      <MaguirePageCard
        icon="lucide:hard-drive"
        :title="t('maguire.overview.viz_output_summary')"
        :subtitle="t('maguire.overview.viz_output_summary_desc')"
        :loading="loading"
      >
        <template #extra>
          <XhButton size="sm" variant="ghost" @click="drillTo('/maguire/results')">
            <XhButtonLabel>{{ t('maguire.overview.inspect_results') }}</XhButtonLabel>
          </XhButton>
        </template>
        <div class="mg-output-grid">
          <div class="mg-metric-tile">
            <span class="mg-metric-tile__label">{{ t('maguire.overview.output_json_records') }}</span>
            <span class="mg-metric-tile__value">{{ formatCount(outputSummary.validRecordCount) }}</span>
          </div>
          <div class="mg-metric-tile">
            <span class="mg-metric-tile__label">{{ t('maguire.overview.output_json_bytes') }}</span>
            <span class="mg-metric-tile__value">{{ formatFileSize(outputSummary.totalJsonBytes) }}</span>
          </div>
          <div class="mg-metric-tile">
            <span class="mg-metric-tile__label">{{ t('maguire.overview.output_asset_files') }}</span>
            <span class="mg-metric-tile__value">{{ formatCount(outputSummary.fileReferenceCount) }}</span>
          </div>
          <div class="mg-metric-tile">
            <span class="mg-metric-tile__label">{{ t('maguire.overview.output_dedup_storage') }}</span>
            <span class="mg-metric-tile__value">{{ formatFileSize(outputSummary.deduplicatedPhysicalBytes) }}</span>
            <span class="mg-metric-tile__meta">{{ t('maguire.overview.output_dedup_saved') }}: {{ formatFileSize(outputSummary.dedupSavingsBytes) }} ({{ formatPercent(outputSummary.dedupRatio) }})</span>
          </div>
        </div>
      </MaguirePageCard>

      <!-- 联邦运行域健康摘要条 -->
      <MaguirePageCard
        v-if="overview?.runtimes.length"
        icon="lucide:network"
        :title="t('maguire.overview.runtime_federation')"
        :loading="loading"
      >
        <div class="mg-runtime-strip">
          <button
            v-for="rt in overview.runtimes"
            :key="rt.runtimeCode"
            type="button"
            class="mg-runtime-chip"
            @click="ctx.setRuntimeCode(rt.runtimeCode)"
          >
            <div class="mg-runtime-chip__top">
              <strong>{{ rt.name }}</strong>
              <XhTagRoot variant="subtle" size="sm" :tone="healthTone(rt.lastHealthState)">
                <XhTagLabel>{{ rt.lastHealthState }}</XhTagLabel>
              </XhTagRoot>
            </div>
            <div class="mg-runtime-chip__meta">
              <span>{{ rt.runtimeCode }}</span>
              <XhTagRoot variant="outline" size="sm" :tone="coverageTone(rt.coverage)">
                <XhTagLabel>{{ rt.coverage }}</XhTagLabel>
              </XhTagRoot>
              <span>{{ t('maguire.overview.kpi_active_runs') }}: {{ formatCount(rt.activeRuns) }}</span>
              <span>{{ t('maguire.overview.kpi_online_workers') }}: {{ formatCount(rt.onlineWorkers) }}</span>
            </div>
          </button>
        </div>
      </MaguirePageCard>

      <!-- 活动告警与最近运行双栏表 -->
      <div class="mg-grid-2">
        <MaguirePageCard
          v-if="canReadAlerts"
          icon="lucide:bell-ring"
          :title="t('maguire.overview.active_alerts')"
          :loading="loading"
        >
          <template #extra>
            <XhButton size="sm" variant="ghost" @click="drillTo('/maguire/alerts')">
              <XhButtonLabel>{{ t('maguire.common.view_all') }}</XhButtonLabel>
            </XhButton>
          </template>
          <XDataTable
            :columns="incidentColumns"
            :data="activeIncidents"
            row-key="id"
            :loading="loading"
          />
        </MaguirePageCard>

        <MaguirePageCard
          v-if="canReadRuns"
          icon="lucide:play-circle"
          :title="t('maguire.overview.recent_runs')"
          :loading="loading"
        >
          <template #extra>
            <XhButton size="sm" variant="ghost" @click="drillTo('/maguire/runs')">
              <XhButtonLabel>{{ t('maguire.common.view_all') }}</XhButtonLabel>
            </XhButton>
          </template>
          <XDataTable
            :columns="recentRunColumns"
            :data="recentRuns"
            row-key="runId"
            :loading="loading"
          />
        </MaguirePageCard>
      </div>
    </div>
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
  grid-template-columns: repeat(auto-fill, minmax(13rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-kpi-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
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

.mg-kpi-card:hover {
  background-color: var(--xh-bg-subtle-hover);
  border-color: var(--xh-border-strong);
}

.mg-kpi-card:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-kpi-card__head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--xh-space-2);
}

.mg-kpi-card__label {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-kpi-card__icon {
  color: var(--xh-fg-brand);
}

.mg-kpi-card__value {
  font-size: var(--xh-font-size-xl);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-grid-2-1 {
  display: grid;
  grid-template-columns: minmax(0, 2fr) minmax(0, 1fr);
  gap: var(--xh-space-4);
}

.mg-grid-2 {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-4);
}

@media (max-width: 64rem) {
  .mg-grid-2-1,
  .mg-grid-2 {
    grid-template-columns: minmax(0, 1fr);
  }
}

.mg-chart-box {
  min-block-size: 18rem;
}

.mg-coverage-body {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  align-items: center;
}

.mg-coverage-pie {
  inline-size: 100%;
  min-block-size: 14rem;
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

.mg-coverage-pills {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  justify-content: center;
}

.mg-output-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(12rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-metric-tile {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-metric-tile__label {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-metric-tile__value {
  font-size: var(--xh-font-size-lg);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-metric-tile__meta {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-success);
}

.mg-runtime-strip {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(16rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-runtime-chip {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  text-align: start;
  cursor: pointer;
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition: border-color 150ms ease;
}

.mg-runtime-chip:hover {
  border-color: var(--xh-border-strong);
}

.mg-runtime-chip__top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--xh-space-2);
}

.mg-runtime-chip__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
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
