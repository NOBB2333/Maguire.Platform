<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import SideDrawer from '../components/SideDrawer.vue'
import MetricChart from '../components/charts/MetricChart.vue'
import { useMetricDrilldown } from '../composables/useMetricDrilldown'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  DashboardOverviewResponse,
  DashboardTrendsResponse,
  RuntimeMonitoringOverview,
} from '../types/platform'
import {
  formatCoverageLabel,
  formatNumber,
  formatRate,
  formatUtc,
  stateBadgeClass,
} from '../utils/format'

const route = useRoute()
const workspace = useWorkspaceContext()
const { drilldown, restoreCurrentViewState } = useMetricDrilldown()

const dashboard = ref<DashboardOverviewResponse | null>(null)
const trends = ref<DashboardTrendsResponse | null>(null)
const rawMonitoring = ref<RuntimeMonitoringOverview | null>(null)

const loading = ref(false)
const trendsLoading = ref(false)
const error = ref('')
const showDiagnostics = ref(false)
const legacyFallback = ref(false)
const savedLegendState = ref<Record<string, boolean> | undefined>(
  restoreCurrentViewState(route)?.legendState,
)
const observedAtUtc = ref('')

const canViewAdminDiagnostics = computed(() =>
  workspace.hasPermission('users:manage') || workspace.hasPermission('cluster:observe'),
)
const canViewRuns = computed(() => workspace.hasPermission('runs:read'))
const canViewSpiders = computed(() => workspace.hasPermission('spiders:read'))
const canViewCluster = computed(() => workspace.hasPermission('cluster:observe'))
const canViewAlerts = computed(() => workspace.hasPermission('alerts:read'))
const canViewOpenApi = computed(() => workspace.hasPermission('users:manage'))

async function loadRawDiagnostics() {
  if (!canViewAdminDiagnostics.value) return
  const epoch = workspace.contextEpoch.value
  try {
    const data = await platformApi.getMonitoringOverview()
    if (!workspace.isCurrentEpoch(epoch)) return
    rawMonitoring.value = data
    workspace.applyWorkspaceCapabilitiesFromOverview(data)
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    // keep raw monitoring optional for limited roles
  }
}

async function refresh() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  trendsLoading.value = true
  error.value = ''
  legacyFallback.value = false

  try {
    if (canViewAdminDiagnostics.value) {
      void loadRawDiagnostics()
    }

    const overviewTask = platformApi.getDashboardOverview().catch(async (err) => {
      if (isAbortLikeError(err)) throw err
      if (isEndpointUnavailableError(err)) {
        legacyFallback.value = true
        if (!canViewAdminDiagnostics.value) return null
        const raw = await platformApi.getMonitoringOverview()
        if (!workspace.isCurrentEpoch(epoch)) return null
        rawMonitoring.value = raw
        workspace.applyWorkspaceCapabilitiesFromOverview(raw)
        const nowIso = new Date().toISOString()
        const activeWorkers = raw.workers.filter((w) => w.state === 'Active').length
        const fallbackOverview: DashboardOverviewResponse = {
          runtimeId: workspace.runtimeId.value,
          tenantId: workspace.tenantId.value || null,
          asOfUtc: nowIso,
          coverage: 'legacy-id-only',
          coverageNotice: '当前 Host 未提供 /dashboard/overview，已降级展示基础节点观测，未知业务指标留空不伪造 0。',
          spiders: { isCompleteScope: false, scopeNotice: '旧 Host 未提供授权 Spider 目录实时统计' },
          runs: { coverage: 'legacy-id-only' },
          failures: { coverage: 'legacy-id-only' },
          stages: {
            onlineWorkers: activeWorkers,
            totalWorkers: raw.workers.length,
            coverage: 'legacy-id-only',
            asOfUtc: nowIso,
          },
          governance: {},
        }
        return fallbackOverview
      }
      throw err
    })

    const trendsTask = platformApi
      .getDashboardTrends(workspace.timeRange.value.fromUtc, workspace.timeRange.value.toUtc)
      .catch((err) => {
        if (isAbortLikeError(err)) throw err
        if (isEndpointUnavailableError(err)) return null
        return null
      })

    const [ov, tr] = await Promise.all([overviewTask, trendsTask])
    if (!workspace.isCurrentEpoch(epoch)) return
    dashboard.value = ov
    trends.value = tr
    observedAtUtc.value = ov?.asOfUtc ?? new Date().toISOString()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
      trendsLoading.value = false
    }
  }
}

function goCard(
  targetRouteName: 'spiders' | 'runs' | 'failures' | 'cluster' | 'activity' | 'alerts' | 'open-api',
  query: Record<string, string>,
  sourceCard: string,
  extraWindow?: { fromUtc?: string | null; toUtc?: string | null },
) {
  const fromUtc =
    extraWindow?.fromUtc && extraWindow?.toUtc ? extraWindow.fromUtc : undefined
  const toUtc =
    extraWindow?.fromUtc && extraWindow?.toUtc ? extraWindow.toUtc : undefined
  void drilldown({
    targetRouteName,
    query,
    fromUtc,
    toUtc,
    asOfUtc: dashboard.value?.asOfUtc ?? (observedAtUtc.value || undefined),
    legendState: savedLegendState.value,
    sourceCard,
  })
}

const bucketSpanMs = computed(() => (trends.value?.bucketSeconds ?? 60) * 1000)

const throughputBacklogOptions = computed<Options>(() => {
  const buckets = trends.value?.buckets ?? []
  const asOf = trends.value?.asOfUtc ?? observedAtUtc.value
  return {
    xAxis: { type: 'datetime' },
    yAxis: [
      { title: { text: '吞吐 (tasks/min)' }, allowDecimals: false },
      { title: { text: '积压 (tasks)' }, allowDecimals: false, opposite: true },
    ],
    series: [
      {
        type: 'line',
        name: '任务吞吐',
        yAxis: 0,
        data: buckets.map((b) => {
          const startMs = Date.parse(b.bucketUtc)
          const endIso = new Date(startMs + bucketSpanMs.value).toISOString()
          return {
            x: startMs,
            y: b.throughput ?? null,
            custom: {
              detail: b.sampleCount != null ? `样本数 ${b.sampleCount}` : '无样本留空',
              drilldown: {
                targetRouteName: 'runs',
                fromUtc: b.bucketUtc,
                toUtc: endIso,
                asOfUtc: asOf || undefined,
                sourceCard: 'overview-throughput',
                label: `${formatUtc(b.bucketUtc)} 吞吐`,
              },
            },
          }
        }),
      },
      {
        type: 'line',
        name: '任务积压',
        yAxis: 1,
        color: '#d97706',
        data: buckets.map((b) => {
          const startMs = Date.parse(b.bucketUtc)
          const endIso = new Date(startMs + bucketSpanMs.value).toISOString()
          return {
            x: startMs,
            y: b.backlog ?? null,
            custom: {
              detail: b.sampleCount != null ? `样本数 ${b.sampleCount}` : '无样本留空',
              drilldown: {
                targetRouteName: 'runs',
                query: { state: 'Running' },
                fromUtc: b.bucketUtc,
                toUtc: endIso,
                asOfUtc: asOf || undefined,
                sourceCard: 'overview-backlog',
                label: `${formatUtc(b.bucketUtc)} 积压`,
              },
            },
          }
        }),
      },
    ],
  }
})

const failureTrendOptions = computed<Options>(() => {
  const buckets = trends.value?.buckets ?? []
  const asOf = trends.value?.asOfUtc ?? observedAtUtc.value
  return {
    xAxis: { type: 'datetime' },
    yAxis: { title: { text: '失败事件数' }, allowDecimals: false },
    series: [
      {
        type: 'column',
        name: '失败事件',
        color: '#dc2626',
        data: buckets.map((b) => {
          const startMs = Date.parse(b.bucketUtc)
          const endIso = new Date(startMs + bucketSpanMs.value).toISOString()
          return {
            x: startMs,
            y: b.failures ?? null,
            custom: {
              detail: '点击下钻历史失败记录 (P06)',
              drilldown: {
                targetRouteName: 'failures',
                query: { mode: 'history' },
                fromUtc: b.bucketUtc,
                toUtc: endIso,
                asOfUtc: asOf || undefined,
                sourceCard: 'overview-failures-trend',
                label: `${formatUtc(b.bucketUtc)} 失败事件`,
              },
            },
          }
        }),
      },
    ],
  }
})

const trendsState = computed(() => {
  if (trendsLoading.value) return 'loading'
  if (legacyFallback.value || !trends.value) return 'samplingGap'
  if (trends.value.samplingGapNotice) return 'samplingGap'
  return undefined
})

const trendsStateMsg = computed(() => {
  if (trends.value?.samplingGapNotice) return trends.value.samplingGapNotice
  if (legacyFallback.value) return '当前 Host 未提供 1 分钟趋势采样接口 (/dashboard/trends)，空值留空且不按 0 填充。'
  return undefined
})

const todayUtcBounds = computed(() => {
  const now = new Date()
  const start = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate()))
  const end = new Date(start.getTime() + 24 * 60 * 60 * 1000)
  return { fromUtc: start.toISOString(), toUtc: end.toISOString() }
})

const notRunningDisplay = computed(() => {
  const s = dashboard.value?.spiders
  if (!s) return '未知'
  if (!s.isCompleteScope) return '范围不完整'
  return formatNumber(s.notRunning)
})

function openDiagnostics() {
  showDiagnostics.value = true
  if (!rawMonitoring.value) {
    void loadRawDiagnostics()
  }
}

watch(
  () => [
    workspace.contextEpoch.value,
    workspace.refreshTick.value,
    workspace.timeRange.value.fromUtc,
    workspace.timeRange.value.toUtc,
  ],
  refresh,
)
onMounted(refresh)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P01 · 平台综合看板</h3>
          <p class="muted-note">
            覆盖度：
            <span class="badge" :class="dashboard?.coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
              {{ formatCoverageLabel(dashboard?.coverage ?? workspace.capabilities.value.coverage) }}
            </span>
            <span v-if="observedAtUtc"> · 观测时刻 (UTC)：<code>{{ formatUtc(observedAtUtc) }}</code></span>
          </p>
        </div>
        <div class="form-row">
          <button v-if="canViewAdminDiagnostics" type="button" class="btn" @click="openDiagnostics">
            原始诊断指标
          </button>
          <button type="button" class="btn btn-primary" :disabled="loading" @click="refresh">
            {{ loading ? '刷新中…' : '刷新看板' }}
          </button>
        </div>
      </div>
      <div v-if="dashboard?.coverageNotice" class="notice-banner notice-warn" style="margin-top: 10px">
        {{ dashboard.coverageNotice }}
      </div>
      <div
        v-if="!canViewRuns && !canViewSpiders && !canViewCluster"
        class="notice-banner notice-info"
        style="margin-top: 10px"
      >
        当前角色（{{ workspace.user.value?.role }}）仅具备数据查询权限，可前往
        <RouterLink class="link-btn" :to="{ name: 'results' }">通用结果与文件 (P10)</RouterLink>
        <span v-if="workspace.ecommerceEnabled.value">
          或 <RouterLink class="link-btn" :to="{ name: 'ecommerce' }">电商商品示例 (P14)</RouterLink>
        </span>
        查看已授权数据。
      </div>
    </div>

    <!-- Row 1: Spiders, Runs, Failures -->
    <section aria-label="业务核心指标">
      <div class="kpi-row-title">
        <span>第一行 · 逻辑 Spider、运行批次与失败概览</span>
        <span v-if="dashboard?.spiders && !dashboard.spiders.isCompleteScope" class="badge badge-warn">
          {{ dashboard.spiders.scopeNotice || '仅掌握部分 Spider 范围，不将未知差值当作空闲' }}
        </span>
      </div>
      <div class="kpi-grid">
        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewSpiders"
          @click="goCard('spiders', {}, 'overview-spiders-total')"
        >
          <div class="kpi-label">逻辑 Spider（总数 / 运行中 / 未运行）</div>
          <div class="kpi-value-sm">
            {{ formatNumber(dashboard?.spiders.total) }} /
            <span style="color: #16a34a">{{ formatNumber(dashboard?.spiders.running) }}</span> /
            <span style="color: #64748b">{{ notRunningDisplay }}</span>
          </div>
          <div class="kpi-sub">
            仅暂停：<strong>{{ formatNumber(dashboard?.spiders.pausedOnly) }}</strong>
            （按运行域+逻辑 ID 去重）
          </div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewRuns"
          @click="goCard('runs', { state: 'Running' }, 'overview-runs-active')"
        >
          <div class="kpi-label">活跃 Run</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.runs.active) }}</div>
          <div class="kpi-sub">按 Running 状态统计（非 Spider 数）</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewRuns"
          @click="goCard('runs', { timeField: 'startedAtUtc' }, 'overview-runs-started-today', todayUtcBounds)"
        >
          <div class="kpi-label">今日启动 Run</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.runs.startedToday) }}</div>
          <div class="kpi-sub">严格按 startedAtUtc（UTC 今日）</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewRuns"
          @click="goCard('runs', { timeField: 'terminalAtUtc' }, 'overview-runs-completed-today', todayUtcBounds)"
        >
          <div class="kpi-label">今日结束 Run</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.runs.completedToday) }}</div>
          <div class="kpi-sub">严格按 terminalAtUtc（UTC 今日）</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewRuns"
          @click="goCard('failures', { mode: 'current', expectedCount: String(dashboard?.failures.currentDeadTasks ?? '') }, 'overview-dead-current')"
        >
          <div class="kpi-label">当前 Dead 任务</div>
          <div class="kpi-value" style="color: #dc2626">{{ formatNumber(dashboard?.failures.currentDeadTasks) }}</div>
          <div class="kpi-sub">按任务当前状态 · 重放成功后移出</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewRuns"
          @click="goCard('failures', { mode: 'history' }, 'overview-failures-history', { fromUtc: dashboard?.failures.windowFromUtc ?? workspace.timeRange.value.fromUtc, toUtc: dashboard?.failures.windowToUtc ?? workspace.timeRange.value.toUtc })"
        >
          <div class="kpi-label">历史失败事件</div>
          <div class="kpi-value" style="color: #b45309">{{ formatNumber(dashboard?.failures.historicalFailureEvents) }}</div>
          <div class="kpi-sub">
            按事件发生时间
            <span v-if="dashboard?.failures.coverageFromUtc">（覆盖自 {{ formatUtc(dashboard.failures.coverageFromUtc) }}）</span>
          </div>
        </button>
      </div>
    </section>

    <!-- Row 2: Cluster, Stages & Governance -->
    <section aria-label="集群阶段与治理指标">
      <div class="kpi-row-title">
        <span>第二行 · 集群资源阶段与平台治理</span>
        <span class="muted-inline">
          采样时刻：{{ formatUtc(dashboard?.stages.asOfUtc ?? observedAtUtc) }}
        </span>
      </div>
      <div class="kpi-grid">
        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewCluster"
          @click="goCard('cluster', {}, 'overview-online-workers')"
        >
          <div class="kpi-label">在线 Worker</div>
          <div class="kpi-value">
            {{ formatNumber(dashboard?.stages.onlineWorkers) }}
            <span v-if="dashboard?.stages.totalWorkers != null" class="muted-inline" style="font-size: 13px">
              / {{ dashboard.stages.totalWorkers }}
            </span>
          </div>
          <div class="kpi-sub">按状态与心跳有效性判定</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewCluster"
          @click="goCard('activity', { stage: 'http' }, 'overview-stage-http')"
        >
          <div class="kpi-label">HTTP 阶段在用</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.stages.httpInUse) }}</div>
          <div class="kpi-sub">实测速率：{{ formatRate(dashboard?.stages.httpRatePerSec) }}</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewCluster"
          @click="goCard('activity', { stage: 'browser' }, 'overview-stage-browser')"
        >
          <div class="kpi-label">Playwright 活跃会话</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.stages.playwrightActiveSessions) }}</div>
          <div class="kpi-sub">
            槽位占用：{{ formatNumber(dashboard?.stages.playwrightSlotsInUse) }} /
            {{ formatNumber(dashboard?.stages.playwrightSlotsCapacity) }}
          </div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewCluster"
          @click="goCard('activity', { stage: 'download' }, 'overview-stage-download')"
        >
          <div class="kpi-label">活跃文件下载</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.stages.activeDownloads) }}</div>
          <div class="kpi-sub">并发下载流计数</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewAlerts"
          @click="goCard('alerts', { status: 'Open' }, 'overview-alerts-open')"
        >
          <div class="kpi-label">待处理告警 (Open)</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.governance.openAlerts) }}</div>
          <div class="kpi-sub">已确认：{{ formatNumber(dashboard?.governance.acknowledgedAlerts) }}</div>
        </button>

        <button
          type="button"
          class="kpi-card clickable"
          :disabled="!canViewOpenApi"
          @click="goCard('open-api', {}, 'overview-customer-api')"
        >
          <div class="kpi-label">客户开放 API 请求</div>
          <div class="kpi-value">{{ formatNumber(dashboard?.governance.customerApiRequests) }}</div>
          <div class="kpi-sub">异常响应：{{ formatNumber(dashboard?.governance.customerApiErrors) }}</div>
        </button>
      </div>
    </section>

    <!-- Trends Charts -->
    <div class="chart-grid-2">
      <MetricChart
        chart-type="line"
        title="任务吞吐与积压趋势"
        aria-label="任务吞吐与积压折线图"
        :height="270"
        :state="trendsState"
        :state-message="trendsStateMsg"
        :initial-legend-state="savedLegendState"
        :options="throughputBacklogOptions"
        :sampling-info="`1 分钟基础桶 · 缺失留空不补 0 · ${formatUtc(trends?.asOfUtc ?? observedAtUtc)}`"
        @legend-change="savedLegendState = $event"
      />
      <MetricChart
        chart-type="column"
        title="失败事件趋势"
        aria-label="失败事件柱状图"
        :height="270"
        :state="trendsState"
        :state-message="trendsStateMsg"
        :initial-legend-state="savedLegendState"
        :options="failureTrendOptions"
        :sampling-info="`点击柱体带 [fromUtc, toUtc) 跳转 P06 历史失败`"
        @legend-change="savedLegendState = $event"
      />
    </div>

    <!-- Bottom operational lists -->
    <div class="chart-grid-2">
      <div class="card">
        <div class="split-row" style="margin-bottom: 10px">
          <h3 class="card-title" style="margin: 0">待处理异常与告警</h3>
          <RouterLink v-if="canViewAlerts" class="btn btn-sm" :to="{ name: 'alerts' }">进入告警中心 (P12)</RouterLink>
        </div>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>严重度</th>
                <th>规则</th>
                <th>说明</th>
                <th>最近出现</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="inc in dashboard?.recentIncidents ?? []" :key="inc.incidentId">
                <td><span class="badge" :class="stateBadgeClass(inc.severity)">{{ inc.severity }}</span></td>
                <td><code>{{ inc.ruleId }}</code></td>
                <td>
                  <RouterLink
                    v-if="inc.runId && canViewRuns"
                    class="link-btn"
                    :to="{ name: 'run-detail', params: { runId: inc.runId } }"
                  >
                    {{ inc.message }}
                  </RouterLink>
                  <span v-else>{{ inc.message }}</span>
                </td>
                <td>{{ formatUtc(inc.lastSeenAtUtc ?? inc.createdAtUtc) }}</td>
              </tr>
              <tr v-if="!dashboard?.recentIncidents?.length">
                <td colspan="4" class="muted-inline">当前无待处理告警记录</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div class="card">
        <div class="split-row" style="margin-bottom: 10px">
          <h3 class="card-title" style="margin: 0">最近运行批次</h3>
          <RouterLink v-if="canViewRuns" class="btn btn-sm" :to="{ name: 'runs' }">进入运行管理 (P04)</RouterLink>
        </div>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Run ID</th>
                <th>Spider</th>
                <th>状态</th>
                <th>开始时间 (UTC)</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="r in dashboard?.recentRuns ?? []" :key="r.binding?.runId ?? r.liveRun?.runId ?? r.run?.runId ?? r.runId ?? ''">
                <td>
                  <RouterLink
                    v-if="r.binding?.runId ?? r.liveRun?.runId ?? r.run?.runId ?? r.runId"
                    class="link-btn"
                    :to="{ name: 'run-detail', params: { runId: (r.binding?.runId ?? r.liveRun?.runId ?? r.run?.runId ?? r.runId) as string } }"
                  >
                    <code>{{ r.binding?.runId ?? r.liveRun?.runId ?? r.run?.runId ?? r.runId }}</code>
                  </RouterLink>
                  <code v-else>-</code>
                </td>
                <td>{{ r.binding?.spiderId ?? r.liveRun?.spiderId ?? r.run?.spiderId ?? '-' }}</td>
                <td>
                  <span class="badge" :class="stateBadgeClass(r.liveProgress?.state ?? r.liveRun?.state ?? r.run?.state ?? r.binding?.state ?? '-')">
                    {{ r.liveProgress?.state ?? r.liveRun?.state ?? r.run?.state ?? r.binding?.state ?? '-' }}
                  </span>
                </td>
                <td>{{ formatUtc(r.binding?.startedAtUtc ?? r.liveRun?.startedAtUtc ?? r.run?.startedAtUtc ?? null) }}</td>
              </tr>
              <tr v-if="!dashboard?.recentRuns?.length">
                <td colspan="4" class="muted-inline">暂无最近运行记录</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <!-- Admin raw diagnostics drawer -->
    <SideDrawer
      :open="showDiagnostics"
      title="原始诊断指标 (/monitoring/overview)"
      subtitle="管理员只读诊断入口 · 不包含任何明文凭据"
      wide
      @close="showDiagnostics = false"
    >
      <div v-if="rawMonitoring" style="display: flex; flex-direction: column; gap: 14px">
        <div class="kpi-grid">
          <div class="kpi-card">
            <div class="kpi-label">Runtime 产品</div>
            <div class="kpi-value-sm">{{ rawMonitoring.capabilities.product ?? 'Maguire' }}</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-label">存储 / Schema</div>
            <div class="kpi-value-sm">
              {{ rawMonitoring.capabilities.storageProvider ?? 'unknown' }} / V{{ rawMonitoring.capabilities.schemaVersion ?? '-' }}
            </div>
          </div>
          <div class="kpi-card">
            <div class="kpi-label">注册 Worker 进程数</div>
            <div class="kpi-value-sm">{{ rawMonitoring.workers.length }}</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-label">分区租约数</div>
            <div class="kpi-value-sm">{{ rawMonitoring.partitions.length }}</div>
          </div>
        </div>

        <div>
          <h4 class="sub-heading">Host 能力声明 (JSON)</h4>
          <pre class="mono-box">{{ JSON.stringify(rawMonitoring.capabilities, null, 2) }}</pre>
        </div>

        <div v-if="rawMonitoring.metricsPrometheusText">
          <h4 class="sub-heading">Prometheus /metrics 原始文本</h4>
          <pre class="mono-box" style="max-height: 420px">{{ rawMonitoring.metricsPrometheusText }}</pre>
        </div>
      </div>
      <div v-else class="muted-note">正在读取原始诊断指标或当前账号无权限…</div>
    </SideDrawer>
  </div>
</template>
