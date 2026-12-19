<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import MetricChart from '../components/charts/MetricChart.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type { CoverageKind, ResourcesSnapshotResponse } from '../types/platform'
import { formatCoverageLabel, formatNumber, formatRate, formatUtc } from '../utils/format'

const route = useRoute()
const workspace = useWorkspaceContext()

const snapshot = ref<ResourcesSnapshotResponse | null>(null)
const coverage = ref<CoverageKind>('legacy-id-only')
const loading = ref(false)
const error = ref('')
const selectedStage = ref<string>(typeof route.query.stage === 'string' ? route.query.stage : '')
const runIdFilter = computed(() => (typeof route.query.runId === 'string' ? route.query.runId : ''))
const spiderIdFilter = computed(() => (typeof route.query.spiderId === 'string' ? route.query.spiderId : ''))
const workerIdFilter = computed(() => (typeof route.query.workerId === 'string' ? route.query.workerId : ''))
const sourceIdFilter = computed(() => (typeof route.query.sourceId === 'string' ? route.query.sourceId : ''))

async function load() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const res = await platformApi.getResourcesSnapshot({
      tenantId: workspace.tenantId.value || undefined,
      runId: runIdFilter.value || undefined,
      spiderId: spiderIdFilter.value || undefined,
      workerId: workerIdFilter.value || undefined,
      stage: selectedStage.value || undefined,
      scope: sourceIdFilter.value ? 'Source' : undefined,
      scopeId: sourceIdFilter.value || undefined,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    snapshot.value = res
    coverage.value = res.coverage ?? 'complete'
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      snapshot.value = null
      coverage.value = 'legacy-id-only'
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

const httpTrendOptions = computed<Options>(() => {
  const pts = snapshot.value?.trends ?? []
  return {
    xAxis: { type: 'datetime' },
    yAxis: { title: { text: 'req/s (有效计数差)' }, min: 0 },
    series: [
      {
        type: 'line',
        name: 'HTTP 实测速率 (req/s)',
        color: '#2563eb',
        data: pts.map((p) => ({
          x: Date.parse(p.bucketUtc),
          // Strictly null when unsampled — never display RPS limit as actual rate!
          y: p.httpActualRps ?? null,
        })),
      },
    ],
  }
})

const stageComparisonOptions = computed<Options>(() => {
  const breakdowns = snapshot.value?.breakdowns ?? []
  const byWorker = new Map<string, { sessions: number; slots: number; downloads: number; http: number }>()
  for (const b of breakdowns) {
    const cur = byWorker.get(b.workerId) ?? { sessions: 0, slots: 0, downloads: 0, http: 0 }
    if (b.stage === 'browser') {
      cur.sessions += b.activeSessions ?? 0
      cur.slots += b.slotsInUse ?? 0
    } else if (b.stage === 'download') {
      cur.downloads += b.activeCount ?? 0
    } else if (b.stage === 'http') {
      cur.http += b.activeCount ?? 0
    }
    byWorker.set(b.workerId, cur)
  }
  const workerIds = Array.from(byWorker.keys())
  const asOf = snapshot.value?.asOfUtc

  const makeBar = (vals: number[], label: string, color: string, stage: string) => ({
    type: 'bar' as const,
    name: label,
    color,
    data: workerIds.map((wid, idx) => ({
      y: vals[idx],
      custom: {
        detail: `${wid} · 点击查看节点详情 (P07)`,
        drilldown: {
          targetRouteName: 'worker-detail' as const,
          params: { workerId: wid },
          query: { stage },
          asOfUtc: asOf || undefined,
          sourceCard: 'activity-stage-bar',
          label: `${wid} (${label})`,
        },
      },
    })),
  })

  return {
    xAxis: { categories: workerIds, title: { text: 'Worker 进程' } },
    yAxis: { title: { text: '数量（按单位分列）' }, allowDecimals: false, min: 0 },
    series: [
      makeBar(workerIds.map((w) => byWorker.get(w)?.sessions ?? 0), '浏览器活跃会话', '#7c3aed', 'browser'),
      makeBar(workerIds.map((w) => byWorker.get(w)?.slots ?? 0), '浏览器已占槽位', '#0284c7', 'browser'),
      makeBar(workerIds.map((w) => byWorker.get(w)?.http ?? 0), 'HTTP 在用并发', '#2563eb', 'http'),
      makeBar(workerIds.map((w) => byWorker.get(w)?.downloads ?? 0), '文件下载活跃数', '#16a34a', 'download'),
    ],
  }
})

const filteredBreakdowns = computed(() => {
  const list = snapshot.value?.breakdowns ?? []
  if (!selectedStage.value) return list
  return list.filter((b) => b.stage.toLowerCase() === selectedStage.value.toLowerCase())
})

const hasSampledHttpRate = computed(() => {
  if (snapshot.value?.http.rateAvailable === false) return false
  return snapshot.value?.http.actualRps != null
})

watch(
  () => [
    workspace.contextEpoch.value,
    workspace.refreshTick.value,
    runIdFilter.value,
    spiderIdFilter.value,
    workerIdFilter.value,
    sourceIdFilter.value,
  ],
  load,
)
onMounted(load)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <!-- Always-visible header with asOfUtc & worker coverage -->
    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P09 · 采集活动（HTTP / Playwright / 文件下载）</h3>
          <p class="muted-note">
            覆盖度：
            <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
              {{ formatCoverageLabel(coverage) }}
            </span>
            <span v-if="snapshot">
              · 采样时刻：<code>{{ formatUtc(snapshot.asOfUtc) }}</code>
              · 有效 Worker 覆盖：
              <strong>{{ formatNumber(snapshot.onlineWorkerCount) }} / {{ formatNumber(snapshot.expectedWorkerCount) }}</strong>
            </span>
            <span v-if="runIdFilter"> · Run：<code>{{ runIdFilter }}</code></span>
            <span v-if="spiderIdFilter"> · Spider：<code>{{ spiderIdFilter }}</code></span>
          </p>
        </div>
        <div class="form-row">
          <select v-model="selectedStage" @change="load">
            <option value="">全部阶段</option>
            <option value="http">HTTP</option>
            <option value="browser">Playwright 浏览器</option>
            <option value="download">文件下载</option>
          </select>
          <button type="button" class="btn" :disabled="loading" @click="load">刷新</button>
        </div>
      </div>
      <div v-if="snapshot?.notice" class="notice-banner notice-warn" style="margin-top: 10px">{{ snapshot.notice }}</div>
    </div>

    <!-- Three Stage Summary Cards -->
    <div class="kpi-grid">
      <div class="kpi-card">
        <div class="kpi-label">HTTP 阶段（在用 / 容量）</div>
        <div class="kpi-value">
          {{ formatNumber(snapshot?.http.inUse) }}
          <span class="muted-inline" style="font-size: 13px">/ {{ formatNumber(snapshot?.http.capacity) }}</span>
        </div>
        <div class="kpi-sub">
          实测速率（计数差）：
          <strong>{{ hasSampledHttpRate ? formatRate(snapshot?.http.actualRps) : '未采样留空' }}</strong><br />
          RPS 上限配置（非实测速率）：{{ snapshot?.http.rpsLimit != null ? `${snapshot.http.rpsLimit} req/s` : '-' }}<br />
          等待：{{ formatNumber(snapshot?.http.waitingCount) }} · 失败：{{ formatNumber(snapshot?.http.failedCount) }}
        </div>
      </div>

      <div class="kpi-card" style="border-color: #c4b5fd">
        <div class="kpi-label">Playwright 浏览器 · 活跃会话数</div>
        <div class="kpi-value" style="color: #6d28d9">
          {{ formatNumber(snapshot?.browser.activeSessions) }}
        </div>
        <div class="kpi-sub">
          <strong>已占槽位：{{ formatNumber(snapshot?.browser.slotsInUse) }} / {{ formatNumber(snapshot?.browser.slotsCapacity) }}</strong><br />
          会话数与槽位独立计量 · 不采集子请求流量估算<br />
          等待：{{ formatNumber(snapshot?.browser.waitingCount) }} · 失败：{{ formatNumber(snapshot?.browser.failedCount) }}
        </div>
      </div>

      <div class="kpi-card">
        <div class="kpi-label">文件下载（活跃流 / 容量）</div>
        <div class="kpi-value" style="color: #15803d">
          {{ formatNumber(snapshot?.download.activeDownloads) }}
          <span class="muted-inline" style="font-size: 13px">/ {{ formatNumber(snapshot?.download.capacity) }}</span>
        </div>
        <div class="kpi-sub">
          吞吐：{{ snapshot?.download.bytesPerSec != null ? formatRate(snapshot.download.bytesPerSec, 'B/s') : '未采样留空' }}<br />
          等待：{{ formatNumber(snapshot?.download.waitingCount) }} · 失败：{{ formatNumber(snapshot?.download.failedCount) }}
        </div>
      </div>
    </div>

    <!-- Same-unit Highcharts Charts -->
    <div class="chart-grid-2">
      <MetricChart
        chart-type="line"
        title="HTTP 实测速率趋势 (req/s)"
        aria-label="HTTP 实测速率折线图"
        :height="270"
        :state="loading ? 'loading' : snapshot?.trends?.some((t) => t.httpActualRps != null) ? undefined : 'samplingGap'"
        :state-message="snapshot ? '无有效计数差采样窗口，已留空（未将 RPS 上限作为实际速率渲染）。' : '后端尚未提供 F03 /resources/snapshot 阶段采样接口。'"
        :options="httpTrendOptions"
        :sampling-info="`严格来自同一 Worker 世代有效计数差 · ${formatUtc(snapshot?.asOfUtc)}`"
      />
      <MetricChart
        chart-type="bar"
        title="各节点阶段占用分布（点击跳转 P07）"
        aria-label="各节点阶段占用条形图"
        :height="270"
        :state="loading ? 'loading' : snapshot?.breakdowns?.length ? undefined : snapshot ? 'empty' : 'samplingGap'"
        :state-message="snapshot ? '暂无节点级阶段活动明细' : '后端尚未提供 F03 /resources/snapshot 接口'"
        :options="stageComparisonOptions"
        :sampling-info="`活跃会话与已占槽位分列展示`"
      />
    </div>

    <!-- Stage Activity Breakdown Table -->
    <div class="card">
      <h3 class="card-title">按 Worker / Spider / Run 分组的阶段活动明细</h3>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>阶段</th>
              <th>Worker (Incarnation)</th>
              <th>Spider</th>
              <th>Run</th>
              <th>活跃会话</th>
              <th>槽位 / 在用</th>
              <th>等待</th>
            </tr>
          </thead>
          <tbody>
            <tr
              v-for="(b, idx) in filteredBreakdowns"
              :key="`${b.stage}-${b.workerId}-${b.runId ?? idx}`"
            >
              <td><span class="badge badge-info">{{ b.stage }}</span></td>
              <td>
                <RouterLink
                  class="link-btn"
                  :to="{ name: 'worker-detail', params: { workerId: b.workerId } }"
                >
                  <code>{{ b.workerId }}</code>
                  <span v-if="b.incarnation != null" class="muted-inline"> (inc {{ b.incarnation }})</span>
                </RouterLink>
              </td>
              <td>
                <RouterLink
                  v-if="b.spiderId"
                  class="link-btn"
                  :to="{ name: 'spider-detail', params: { spiderId: b.spiderId } }"
                >
                  {{ b.spiderId }}
                </RouterLink>
                <span v-else>-</span>
              </td>
              <td>
                <RouterLink
                  v-if="b.runId"
                  class="link-btn"
                  :to="{ name: 'run-detail', params: { runId: b.runId } }"
                >
                  <code>{{ b.runId }}</code>
                </RouterLink>
                <span v-else>-</span>
              </td>
              <td>{{ formatNumber(b.activeSessions) }}</td>
              <td>{{ formatNumber(b.slotsInUse ?? b.activeCount) }}</td>
              <td>{{ formatNumber(b.waitingCount) }}</td>
            </tr>
            <tr v-if="!loading && filteredBreakdowns.length === 0">
              <td colspan="7" class="muted-inline">暂无符合筛选条件的阶段活动明细</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>
