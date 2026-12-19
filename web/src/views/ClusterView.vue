<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import MetricChart from '../components/charts/MetricChart.vue'
import { useMetricDrilldown } from '../composables/useMetricDrilldown'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  ClusterTopologyResponse,
  CoverageKind,
  EnrichedWorkerSummary,
  OperationReceipt,
  RunWorkersResponse,
  RuntimePartitionSummary,
  WorkerActivityResponse,
  WorkerDrainPreview,
} from '../types/platform'
import { formatBytes, formatCoverageLabel, formatNumber, formatUtc, stateBadgeClass } from '../utils/format'

const props = defineProps<{ workerId?: string }>()
const route = useRoute()
const workspace = useWorkspaceContext()
const { restoreCurrentViewState } = useMetricDrilldown()

const topology = ref<ClusterTopologyResponse | null>(null)
const workerActivity = ref<WorkerActivityResponse | null>(null)
const runWorkers = ref<RunWorkersResponse | null>(null)
const coverage = ref<CoverageKind>('legacy-id-only')
const observedAtUtc = ref('')
const loading = ref(false)
const error = ref('')
const receipt = ref<OperationReceipt<unknown> | null>(null)
const drainPreview = ref<WorkerDrainPreview | null>(null)
const drainConfirmTarget = ref<string | null>(null)
const savedLegendState = ref<Record<string, boolean> | undefined>(
  restoreCurrentViewState(route)?.legendState,
)

const activeWorkerId = computed(
  () => props.workerId ?? (typeof route.params.workerId === 'string' ? route.params.workerId : ''),
)
const activeRunFilter = computed(() => (typeof route.query.runId === 'string' ? route.query.runId : ''))
const activeSpiderFilter = computed(() => (typeof route.query.spiderId === 'string' ? route.query.spiderId : ''))
const canDrain = computed(
  () => (workspace.user.value?.role ?? '').toLowerCase() === 'platformadmin',
)

function mergeWorkerWithActivity(
  w: EnrichedWorkerSummary,
  act?: WorkerActivityResponse | null,
): EnrichedWorkerSummary {
  if (!act) return w
  const proc = act.processSample ?? act.processMetrics ?? w.processMetrics ?? null
  const vol = act.volumeSample ?? null
  const host = act.hardwareSample ?? act.hostMetrics ?? w.hostMetrics ?? null
  const mergedProcess =
    proc || vol
      ? {
          cpuPercent: proc?.processCpuPercent ?? proc?.cpuPercent ?? null,
          processCpuPercent: proc?.processCpuPercent ?? proc?.cpuPercent ?? null,
          workingSetBytes: proc?.workingSetBytes ?? null,
          stagingVolumeFreeBytes: vol?.availableFreeBytes ?? proc?.stagingVolumeFreeBytes ?? null,
          stagingVolumeTotalBytes: vol?.totalSizeBytes ?? proc?.stagingVolumeTotalBytes ?? null,
          gcGen0Delta: proc?.gcGen0Delta ?? null,
          gcGen2Delta: proc?.gcGen2Delta ?? null,
          sampledAtUtc: proc?.sampledAtUtc ?? vol?.sampledAtUtc ?? null,
          isStale: Boolean(proc?.isStale || vol?.isStale),
        }
      : null
  const mergedHost = host
    ? {
        cpuPercent: host.cpuLoadPercent ?? host.cpuPercent ?? null,
        cpuLoadPercent: host.cpuLoadPercent ?? host.cpuPercent ?? null,
        memoryTotalBytes: host.totalPhysicalMemoryBytes ?? host.memoryTotalBytes ?? null,
        memoryUsedBytes:
          host.memoryUsedBytes ??
          (host.totalPhysicalMemoryBytes != null && host.availablePhysicalMemoryBytes != null
            ? host.totalPhysicalMemoryBytes - host.availablePhysicalMemoryBytes
            : null),
        machineId: host.machineId ?? w.machineId ?? null,
        sampledAtUtc: host.sampledAtUtc ?? null,
        isStale: Boolean(host.isStale),
      }
    : null
  const distinctRuns = new Set((act.activities ?? []).map((a) => a.runId).filter(Boolean)).size
  const pkgs = act.plugins ?? act.loadedPackages ?? w.loadedPackages ?? []
  return {
    ...w,
    activeRunCount: w.activeRunCount ?? distinctRuns,
    leasedPendingCount: w.leasedPendingCount ?? act.totalLeasedPending ?? 0,
    executingCount: w.executingCount ?? act.totalExecuting ?? 0,
    browserActiveSessions: w.browserActiveSessions ?? act.activeBrowserSessions ?? null,
    activeDownloads: w.activeDownloads ?? act.activeDownloads ?? null,
    processMetrics: mergedProcess,
    hostMetrics: mergedHost,
    loadedPackages: pkgs,
    telemetryUpdatedAtUtc: w.telemetryUpdatedAtUtc ?? act.telemetryUpdatedAtUtc ?? null,
    isTelemetryStale: Boolean(w.isTelemetryStale || act.isStale),
  }
}

const workers = computed<EnrichedWorkerSummary[]>(() => {
  const rawWorkers = topology.value?.workers ?? []
  const actById = new Map<string, WorkerActivityResponse>()
  for (const act of topology.value?.workerActivities ?? []) {
    actById.set(act.workerId, act)
  }
  return rawWorkers.map((w) => mergeWorkerWithActivity(w, actById.get(w.workerId)))
})
const partitions = computed<RuntimePartitionSummary[]>(() => topology.value?.partitions ?? [])

const selectedWorker = computed<EnrichedWorkerSummary | null>(() => {
  if (!activeWorkerId.value) return null
  const base = workers.value.find((w) => w.workerId === activeWorkerId.value) ?? null
  if (!base) return null
  return workerActivity.value && workerActivity.value.workerId === base.workerId
    ? mergeWorkerWithActivity(base, workerActivity.value)
    : base
})

const selectedWorkerPackages = computed(
  () =>
    workerActivity.value?.plugins ??
    workerActivity.value?.loadedPackages ??
    selectedWorker.value?.loadedPackages ??
    [],
)

const distinctMachineCount = computed<number | null>(() => {
  if (!topology.value?.hasReliableMachineIds) return null
  const ids = new Set(workers.value.map((w) => w.machineId || w.hostMetrics?.machineId).filter(Boolean))
  return ids.size > 0 ? ids.size : null
})

async function refresh() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const topo = await platformApi.getClusterTopology({
      runId: activeRunFilter.value || undefined,
      spiderId: activeSpiderFilter.value || undefined,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    topology.value = topo
    coverage.value = topo.coverage ?? 'complete'
    observedAtUtc.value = topo.asOfUtc ?? new Date().toISOString()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      await loadLegacyCluster(epoch)
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }

  if (activeWorkerId.value) {
    void loadWorkerActivity(activeWorkerId.value, epoch)
  } else {
    workerActivity.value = null
  }

  if (activeRunFilter.value) {
    void loadRunWorkers(activeRunFilter.value, epoch)
  } else {
    runWorkers.value = null
  }
}

async function loadLegacyCluster(epoch: number) {
  try {
    const raw = await platformApi.getMonitoringOverview()
    if (!workspace.isCurrentEpoch(epoch)) return
    workspace.applyWorkspaceCapabilitiesFromOverview(raw)
    const nowIso = new Date().toISOString()
    topology.value = {
      workers: raw.workers.map((w) => ({ ...w })),
      partitions: raw.partitions,
      nodes: [
        ...raw.workers.map((w) => ({
          id: `worker:${w.workerId}`,
          kind: 'worker',
          label: `${w.workerId} (inc ${w.incarnation})`,
          state: w.state,
          workerId: w.workerId,
        })),
      ],
      edges: [],
      coverage: 'legacy-id-only',
      asOfUtc: nowIso,
      hasReliableMachineIds: false,
      notice: '当前 Host 未提供 F04 /cluster/topology，仅展示基础 Worker 进程与分区租约，不含进程资源与包实载明细。',
    }
    coverage.value = 'legacy-id-only'
    observedAtUtc.value = nowIso
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }
}

async function loadWorkerActivity(workerId: string, epoch = workspace.contextEpoch.value) {
  try {
    const res = await platformApi.getWorkerActivity(workerId)
    if (!workspace.isCurrentEpoch(epoch)) return
    workerActivity.value = res
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (!isEndpointUnavailableError(e)) {
      error.value = (e as Error).message
    }
  }
}

async function loadRunWorkers(runId: string, epoch = workspace.contextEpoch.value) {
  try {
    const res = await platformApi.getRunWorkers(runId)
    if (!workspace.isCurrentEpoch(epoch)) return
    runWorkers.value = res
  } catch {
    if (workspace.isCurrentEpoch(epoch)) {
      runWorkers.value = null
    }
  }
}

async function requestDrain(workerId: string) {
  error.value = ''
  receipt.value = null
  drainConfirmTarget.value = workerId
  drainPreview.value = null
  try {
    drainPreview.value = await platformApi.getWorkerDrainPreview(workerId)
  } catch (e) {
    if (isEndpointUnavailableError(e)) {
      drainPreview.value = {
        workerId,
        activePartitionIds: partitions.value.filter((p) => p.ownerWorkerId === workerId).map((p) => p.partitionId),
        activeRunIds: [],
        inFlightTaskCount: 0,
        warning: 'Host 未提供排空影响预览，确认后将直接调用优雅排空并回查节点状态。',
        canDrain: true,
      }
    } else {
      drainConfirmTarget.value = null
      error.value = (e as Error).message
    }
  }
}

async function confirmDrain() {
  const workerId = drainConfirmTarget.value
  if (!workerId) return
  drainConfirmTarget.value = null
  const epoch = workspace.contextEpoch.value
  error.value = ''
  receipt.value = null
  try {
    const res = await platformApi.drainWorkerWithReceipt(workerId)
    if (!workspace.isCurrentEpoch(epoch)) return
    receipt.value = res
    if (res.state !== 'pending_confirmation') {
      await refresh()
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }
}

const partitionHeatmapOptions = computed<Options>(() => {
  const workerIds = workers.value.map((w) => w.workerId)
  const partitionIds = partitions.value.map((p) => `P${p.partitionId}`)

  const data = partitions.value
    .map((p, yIdx) => {
      const xIdx = workerIds.indexOf(p.ownerWorkerId)
      if (xIdx < 0) return null
      return {
        x: xIdx,
        y: yIdx,
        value: p.ownerEpoch,
        name: `Partition ${p.partitionId} → ${p.ownerWorkerId}`,
        custom: {
          detail: `Epoch ${p.ownerEpoch} · ${p.phase}`,
          drilldown: {
            targetRouteName: 'worker-detail',
            params: { workerId: p.ownerWorkerId },
            asOfUtc: observedAtUtc.value || undefined,
            sourceCard: 'cluster-partition-heatmap',
            label: `P${p.partitionId} (${p.ownerWorkerId})`,
          },
        },
      }
    })
    .filter((pt): pt is NonNullable<typeof pt> => pt !== null)

  return {
    xAxis: { categories: workerIds, title: { text: 'Worker 进程' } },
    yAxis: { categories: partitionIds, title: { text: 'Partition' }, reversed: true },
    colorAxis: { min: 0, minColor: '#dbeafe', maxColor: '#1d4ed8' },
    legend: { enabled: true },
    tooltip: {
      pointFormat: '{point.name}: Epoch <b>{point.value}</b>',
    },
    series: [
      {
        type: 'heatmap',
        name: '分区归属世代',
        data,
        dataLabels: { enabled: true },
      },
    ],
  }
})

const topologyGraphOptions = computed<Options>(() => {
  const rawNodes = topology.value?.nodes ?? []
  const rawEdges = topology.value?.edges ?? []

  if (rawNodes.length > 0 && rawEdges.length > 0) {
    const colorMap: Record<string, string> = {
      spider: '#7c3aed',
      run: '#10b981',
      worker: '#2563eb',
      package: '#d97706',
    }
    const nodes = rawNodes.map((n) => {
      const drilldown =
        n.kind === 'spider' && n.spiderId
          ? { targetRouteName: 'spider-detail' as const, params: { spiderId: n.spiderId }, query: n.version ? { version: n.version } : undefined, label: n.label }
          : n.kind === 'run' && n.runId
            ? { targetRouteName: 'run-detail' as const, params: { runId: n.runId }, label: n.label }
            : n.kind === 'worker' && n.workerId
              ? { targetRouteName: 'worker-detail' as const, params: { workerId: n.workerId }, label: n.label }
              : n.kind === 'package'
                ? { targetRouteName: 'packages' as const, query: n.packageId ? { packageId: n.packageId } : undefined, label: n.label }
                : undefined
      return {
        id: n.id,
        name: n.label,
        color: colorMap[n.kind] ?? '#64748b',
        custom: drilldown
          ? {
              detail: `${n.kind} · ${n.state ?? ''}`,
              drilldown: {
                ...drilldown,
                asOfUtc: observedAtUtc.value || undefined,
                sourceCard: 'cluster-networkgraph',
              },
            }
          : undefined,
      }
    })
    return {
      plotOptions: {
        networkgraph: {
          keys: ['from', 'to'],
          layoutAlgorithm: { enableSimulation: true },
        },
      },
      series: [
        {
          type: 'networkgraph',
          name: 'Spider ↔ Run ↔ Worker 协同拓扑',
          data: rawEdges.map((e) => [e.from, e.to]),
          nodes,
          dataLabels: { enabled: true, linkFormat: '' },
        },
      ],
    }
  }

  // Fallback graph from workers <-> partitions
  const links: Array<[string, string]> = partitions.value.map((p) => [
    p.ownerWorkerId,
    `Partition-${p.partitionId}`,
  ])
  const nodes = [
    ...workers.value.map((w) => ({
      id: w.workerId,
      name: `${w.workerId} (inc ${w.incarnation})`,
      color: w.state === 'Active' ? '#2563eb' : '#f59e0b',
      custom: {
        detail: `Worker ${w.state}`,
        drilldown: {
          targetRouteName: 'worker-detail',
          params: { workerId: w.workerId },
          asOfUtc: observedAtUtc.value || undefined,
          sourceCard: 'cluster-networkgraph',
          label: w.workerId,
        },
      },
    })),
    ...partitions.value.map((p) => ({
      id: `Partition-${p.partitionId}`,
      name: `P${p.partitionId} (${p.phase})`,
      color: '#10b981',
    })),
  ]

  return {
    plotOptions: {
      networkgraph: {
        keys: ['from', 'to'],
        layoutAlgorithm: { enableSimulation: true },
      },
    },
    series: [
      {
        type: 'networkgraph',
        name: 'Worker-分区归属拓扑',
        data: links,
        nodes,
        dataLabels: { enabled: true, linkFormat: '' },
      },
    ],
  }
})

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value, activeRunFilter.value, activeWorkerId.value], refresh)
onMounted(refresh)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div
      v-if="receipt"
      class="notice-banner"
      :class="receipt.state === 'pending_confirmation' ? 'notice-warn' : 'notice-info'"
    >
      <strong>{{ receipt.state === 'pending_confirmation' ? '待确认' : receipt.state === 'accepted' ? '已受理' : '已完成' }}：</strong>
      {{ receipt.message }}
    </div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P07 · 集群、分区与协同拓扑</h3>
          <p class="muted-note">
            覆盖度：
            <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
              {{ formatCoverageLabel(coverage) }}
            </span>
            <span v-if="activeRunFilter"> · Run 筛选：<code>{{ activeRunFilter }}</code></span>
            · Worker 进程数：<strong>{{ workers.length }}</strong>
            <span v-if="distinctMachineCount != null"> · 物理机/主机数：<strong>{{ distinctMachineCount }}</strong></span>
            <span v-else class="badge badge-neutral" style="margin-left: 6px">无可靠机器 ID，进程数不等于服务器数</span>
          </p>
        </div>
        <button type="button" class="btn" :disabled="loading" @click="refresh">刷新集群状态</button>
      </div>
      <div v-if="topology?.notice" class="notice-banner notice-warn" style="margin-top: 10px">
        {{ topology.notice }}
      </div>
    </div>

    <!-- Run-specific Worker Participation -->
    <div v-if="runWorkers" class="card">
      <h4 class="sub-heading">Run <code>{{ runWorkers.runId }}</code> 参与节点明细（F04）</h4>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Worker (Incarnation)</th>
              <th>状态</th>
              <th>Leased Pending</th>
              <th>Executing</th>
              <th>活跃浏览器会话</th>
              <th>活跃下载</th>
              <th>最近心跳</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="rw in runWorkers.workers" :key="`${rw.workerId}-${rw.incarnation ?? 0}`">
              <td>
                <RouterLink class="link-btn" :to="{ name: 'worker-detail', params: { workerId: rw.workerId } }">
                  <code>{{ rw.workerId }}</code> (inc {{ rw.incarnation ?? '-' }})
                </RouterLink>
              </td>
              <td><span class="badge" :class="stateBadgeClass(rw.state)">{{ rw.state }}</span></td>
              <td>{{ rw.leasedPendingCount }}</td>
              <td>{{ rw.executingCount }}</td>
              <td>{{ formatNumber(rw.activeBrowserSessions) }}</td>
              <td>{{ formatNumber(rw.activeDownloads) }}</td>
              <td>{{ formatUtc(rw.lastSeenUtc) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Highcharts Heatmap & Networkgraph -->
    <div class="chart-grid-2">
      <MetricChart
        chart-type="heatmap"
        title="分区归属矩阵 (Heatmap)"
        aria-label="分区归属热力图"
        :height="280"
        :state="loading ? 'loading' : undefined"
        :initial-legend-state="savedLegendState"
        :options="partitionHeatmapOptions"
        :sampling-info="observedAtUtc ? `观测于 ${formatUtc(observedAtUtc)}` : undefined"
        @legend-change="savedLegendState = $event"
      />
      <MetricChart
        chart-type="networkgraph"
        title="Spider ↔ Run ↔ Worker 邻接协同图"
        aria-label="协同关系拓扑图"
        :height="280"
        :state="loading ? 'loading' : undefined"
        :initial-legend-state="savedLegendState"
        :options="topologyGraphOptions"
        :sampling-info="`点击节点跳转 P02 / P04 / P07 / P03`"
        @legend-change="savedLegendState = $event"
      />
    </div>

    <!-- Worker Detail Section -->
    <div v-if="selectedWorker" class="card" style="display: flex; flex-direction: column; gap: 12px">
      <div class="split-row">
        <h3 class="card-title" style="margin: 0">
          Worker 详情：<code>{{ selectedWorker.workerId }}</code>
          <span class="badge badge-info" style="margin-left: 6px">inc {{ selectedWorker.incarnation }}</span>
          <span v-if="selectedWorker.isTelemetryStale || selectedWorker.processMetrics?.isStale" class="badge badge-warn" style="margin-left: 6px">
            遥测陈旧 (Stale)
          </span>
        </h3>
        <div class="form-row">
          <button
            v-if="canDrain && selectedWorker.state === 'Active'"
            type="button"
            class="btn btn-sm btn-warn"
            @click="requestDrain(selectedWorker.workerId)"
          >
            排空前影响预览与排空
          </button>
          <RouterLink class="btn btn-sm" :to="{ name: 'cluster' }">返回全部节点</RouterLink>
        </div>
      </div>

      <div class="kpi-grid">
        <div class="kpi-card">
          <div class="kpi-label">进程 CPU (M01)</div>
          <div class="kpi-value-sm">
            {{ selectedWorker.processMetrics?.cpuPercent != null ? `${selectedWorker.processMetrics.cpuPercent.toFixed(1)}%` : '未采样' }}
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">WorkingSet 内存 (M01)</div>
          <div class="kpi-value-sm">{{ formatBytes(selectedWorker.processMetrics?.workingSetBytes) }}</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">暂存卷可用 / 总量 (M01)</div>
          <div class="kpi-value-sm">
            {{ formatBytes(selectedWorker.processMetrics?.stagingVolumeFreeBytes) }} /
            {{ formatBytes(selectedWorker.processMetrics?.stagingVolumeTotalBytes) }}
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">整机负载 (M02 可选)</div>
          <div class="kpi-value-sm">
            {{ selectedWorker.hostMetrics?.cpuPercent != null ? `${selectedWorker.hostMetrics.cpuPercent.toFixed(1)}%` : '默认关闭/未采样' }}
          </div>
          <div v-if="selectedWorker.hostMetrics?.isStale" class="badge badge-warn">陈旧</div>
        </div>
      </div>

      <div v-if="workerActivity?.activities?.length">
        <h4 class="sub-heading">当前节点执行活动</h4>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Spider</th>
                <th>Run</th>
                <th>Leased Pending</th>
                <th>Executing</th>
                <th>活跃浏览器会话</th>
                <th>活跃下载</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(act, idx) in workerActivity.activities" :key="`${act.runId}-${act.spiderId}-${idx}`">
                <td>
                  <RouterLink class="link-btn" :to="{ name: 'spider-detail', params: { spiderId: act.spiderId }, query: { version: act.spiderVersion || undefined } }">
                    {{ act.spiderId }}
                  </RouterLink>
                </td>
                <td>
                  <RouterLink class="link-btn" :to="{ name: 'run-detail', params: { runId: act.runId } }">
                    <code>{{ act.runId }}</code>
                  </RouterLink>
                </td>
                <td>{{ formatNumber(act.leasedPending ?? act.leasedPendingCount) }}</td>
                <td>{{ formatNumber(act.executing ?? act.executingCount) }}</td>
                <td>{{ formatNumber(act.activeBrowserSessions) }}</td>
                <td>{{ formatNumber(act.activeDownloads) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div v-if="selectedWorkerPackages.length">
        <h4 class="sub-heading">节点实际加载包清单（含卸载/加载诊断）</h4>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Package</th>
                <th>Version</th>
                <th>状态</th>
                <th>诊断信息</th>
              </tr>
            </thead>
            <tbody>
              <tr
                v-for="lp in selectedWorkerPackages"
                :key="`${lp.packageId}@${lp.version}`"
              >
                <td><code>{{ lp.packageId }}</code></td>
                <td><code>{{ lp.version }}</code></td>
                <td><span class="badge" :class="stateBadgeClass(lp.state)">{{ lp.state }}</span></td>
                <td>{{ lp.sanitizedError || lp.errorMessage || '-' }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <!-- Worker Processes Table -->
    <div class="card">
      <h3 class="card-title">Worker 节点列表（按 Worker ID + Incarnation 区分世代）</h3>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Worker (Incarnation)</th>
              <th>状态 / 心跳</th>
              <th>活跃 Run</th>
              <th>Leased Pending / Executing</th>
              <th>M01 CPU / WorkingSet</th>
              <th>包加载异常</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="w in workers" :key="`${w.workerId}-${w.incarnation}`">
              <td>
                <RouterLink class="link-btn" :to="{ name: 'worker-detail', params: { workerId: w.workerId } }">
                  <code>{{ w.workerId }}</code>
                </RouterLink>
                <div class="muted-inline">inc {{ w.incarnation }} · Zone: {{ w.zone ?? '-' }}</div>
              </td>
              <td>
                <span class="badge" :class="stateBadgeClass(w.state)">{{ w.state }}</span>
                <span v-if="w.heartbeatValid === false" class="badge badge-err" style="margin-left: 4px">心跳过期</span>
                <div class="muted-inline">{{ formatUtc(w.lastSeenUtc) }}</div>
              </td>
              <td>{{ formatNumber(w.activeRunCount) }}</td>
              <td>{{ formatNumber(w.leasedPendingCount) }} / {{ formatNumber(w.executingCount) }}</td>
              <td>
                <div>{{ w.processMetrics?.cpuPercent != null ? `${w.processMetrics.cpuPercent.toFixed(1)}%` : '-' }} / {{ formatBytes(w.processMetrics?.workingSetBytes) }}</div>
                <span v-if="w.isTelemetryStale" class="badge badge-warn">陈旧</span>
              </td>
              <td>
                <span v-if="w.loadedPackages?.some((lp) => lp.state.includes('Failed'))" class="badge badge-err">
                  {{ w.loadedPackages.filter((lp) => lp.state.includes('Failed')).length }} 个异常
                </span>
                <span v-else class="muted-inline">无</span>
              </td>
              <td>
                <button
                  v-if="canDrain"
                  type="button"
                  class="btn btn-sm"
                  :disabled="w.state !== 'Active'"
                  @click="requestDrain(w.workerId)"
                >
                  排空预览
                </button>
              </td>
            </tr>
            <tr v-if="!loading && workers.length === 0">
              <td colspan="7" class="muted-inline">暂无 Worker 注册记录</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Drain Impact Preview Modal -->
    <div v-if="drainConfirmTarget" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="排空影响预览">
      <div class="modal-panel">
        <h3 class="card-title" style="margin: 0">排空影响预览：<code>{{ drainConfirmTarget }}</code></h3>
        <div v-if="drainPreview" style="display: flex; flex-direction: column; gap: 8px">
          <div class="kpi-grid">
            <div class="kpi-card">
              <div class="kpi-label">承载分区数</div>
              <div class="kpi-value-sm">{{ drainPreview.activePartitionIds.length }}</div>
            </div>
            <div class="kpi-card">
              <div class="kpi-label">在途执行任务</div>
              <div class="kpi-value-sm">{{ drainPreview.inFlightTaskCount }}</div>
            </div>
          </div>
          <div v-if="drainPreview.activePartitionIds.length > 0" class="muted-note">
            分区 IDs：<code>{{ drainPreview.activePartitionIds.join(', ') }}</code>
          </div>
          <div v-if="drainPreview.activeRunIds.length > 0" class="muted-note">
            受影响 Runs：<code>{{ drainPreview.activeRunIds.join(', ') }}</code>
          </div>
          <div v-if="drainPreview.warning" class="notice-banner notice-warn">{{ drainPreview.warning }}</div>
        </div>
        <div v-else class="muted-note">正在计算排空影响范围…</div>
        <div class="form-row" style="justify-content: flex-end">
          <button type="button" class="btn" @click="drainConfirmTarget = null">取消</button>
          <button type="button" class="btn btn-warn" :disabled="!drainPreview?.canDrain" @click="confirmDrain">
            确认优雅排空
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
