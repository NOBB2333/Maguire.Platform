<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import MetricChart from '../components/charts/MetricChart.vue'
import { useMetricDrilldown } from '../composables/useMetricDrilldown'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  CoverageKind,
  RuntimeSpiderOperationsResponse,
  SpiderCatalogItem,
} from '../types/platform'
import { formatCoverageLabel, formatNumber, formatUtc, stateBadgeClass } from '../utils/format'

const props = defineProps<{ spiderId?: string }>()
const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()
const { restoreCurrentViewState } = useMetricDrilldown()

const catalog = ref<SpiderCatalogItem[]>([])
const coverage = ref<CoverageKind>('legacy-id-only')
const asOfUtc = ref('')
const notice = ref('')
const loading = ref(false)
const error = ref('')

const filterText = ref(typeof route.query.q === 'string' ? route.query.q : '')
const activityFilter = ref<string>(typeof route.query.activity === 'string' ? route.query.activity : 'all')
const rowVersionSelection = reactive<Record<string, string>>({})

const selectedOps = ref<RuntimeSpiderOperationsResponse | null>(null)
const opsLoading = ref(false)
const opsError = ref('')
const detailVersion = ref(typeof route.query.version === 'string' ? route.query.version : '')
const savedLegendState = ref<Record<string, boolean> | undefined>(
  restoreCurrentViewState(route)?.legendState,
)

const activeSpiderId = computed(
  () => props.spiderId ?? (typeof route.params.spiderId === 'string' ? route.params.spiderId : ''),
)

const filteredSpiders = computed<SpiderCatalogItem[]>(() => {
  const kw = filterText.value.trim().toLowerCase()
  return catalog.value.filter((item) => {
    const matchesText =
      !kw ||
      item.spiderId.toLowerCase().includes(kw) ||
      (item.displayName ?? '').toLowerCase().includes(kw) ||
      item.packageIds.some((p) => p.toLowerCase().includes(kw))
    if (!matchesText) return false

    if (activityFilter.value === 'running') return (item.activeRunCount ?? 0) > 0
    if (activityFilter.value === 'paused') return (item.activeRunCount ?? 0) === 0 && (item.pausedRunCount ?? 0) > 0
    if (activityFilter.value === 'idle') return item.activeRunCount === 0
    return true
  })
})

const selectedSpider = computed<SpiderCatalogItem | null>(() =>
  activeSpiderId.value ? catalog.value.find((s) => s.spiderId === activeSpiderId.value) ?? null : null,
)

function getSelectedVersion(item: SpiderCatalogItem): string {
  return rowVersionSelection[item.spiderId] || item.defaultVersion || item.versions[0]?.version || ''
}

function setSelectedVersion(spiderId: string, version: string) {
  rowVersionSelection[spiderId] = version
  if (spiderId === activeSpiderId.value) {
    detailVersion.value = version
    void router.replace({
      name: 'spider-detail',
      params: { spiderId },
      query: { ...route.query, version: version || undefined },
    })
  }
}

async function loadCatalog() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  notice.value = ''
  try {
    const res = await platformApi.getSpiderCatalog()
    if (!workspace.isCurrentEpoch(epoch)) return
    catalog.value = res.items
    coverage.value = res.coverage
    asOfUtc.value = res.asOfUtc
    notice.value = res.notice ?? ''
    syncDefaultVersions()
    if (activeSpiderId.value) {
      await loadOperations(activeSpiderId.value, detailVersion.value || undefined, epoch)
    }
  } catch (err) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(err)) return
    if (isEndpointUnavailableError(err)) {
      await loadLegacySpiders(epoch)
    } else {
      error.value = (err as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadLegacySpiders(epoch: number) {
  try {
    const res = await platformApi.listSpiders()
    if (!workspace.isCurrentEpoch(epoch)) return
    const map = new Map<string, SpiderCatalogItem>()
    for (const pkg of res.items) {
      const ids = pkg.spiderIds.length > 0 ? pkg.spiderIds : [pkg.packageId]
      for (const sid of ids) {
        const existing = map.get(sid) ?? {
          spiderId: sid,
          displayName: sid,
          packageIds: [],
          versions: [],
          coverage: 'legacy-id-only' as CoverageKind,
        }
        if (!existing.packageIds.includes(pkg.packageId)) {
          existing.packageIds.push(pkg.packageId)
        }
        existing.versions.push({
          packageId: pkg.packageId,
          version: pkg.version,
          state: pkg.state,
          isDefaultActive: pkg.isDefaultActive,
          contentHash: pkg.contentHash,
          sdkVersion: pkg.sdkVersion,
          updatedAtUtc: pkg.updatedAtUtc,
        })
        if (pkg.isDefaultActive) {
          existing.defaultVersion = pkg.version
        }
        map.set(sid, existing)
      }
    }
    catalog.value = Array.from(map.values()).sort((a, b) => a.spiderId.localeCompare(b.spiderId))
    coverage.value = 'legacy-id-only'
    asOfUtc.value = new Date().toISOString()
    notice.value = '当前 Host 未提供 /spiders/catalog，已从包列表展开逻辑 Spider，运行统计留空。'
    syncDefaultVersions()
    if (activeSpiderId.value) {
      await loadOperations(activeSpiderId.value, detailVersion.value || undefined, epoch)
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }
}

function syncDefaultVersions() {
  for (const item of catalog.value) {
    if (!rowVersionSelection[item.spiderId]) {
      rowVersionSelection[item.spiderId] = item.defaultVersion || item.versions[0]?.version || ''
    }
  }
  if (activeSpiderId.value && !detailVersion.value) {
    const target = catalog.value.find((s) => s.spiderId === activeSpiderId.value)
    if (target) {
      detailVersion.value = getSelectedVersion(target)
    }
  }
}

async function loadOperations(spiderId: string, version?: string, epoch = workspace.contextEpoch.value) {
  opsLoading.value = true
  opsError.value = ''
  selectedOps.value = null
  try {
    const ops = await platformApi.getSpiderOperations(spiderId, version)
    if (!workspace.isCurrentEpoch(epoch)) return
    selectedOps.value = ops
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    opsError.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      opsLoading.value = false
    }
  }
}

function openSpiderDetail(item: SpiderCatalogItem) {
  const version = getSelectedVersion(item)
  detailVersion.value = version
  void router.push({
    name: 'spider-detail',
    params: { spiderId: item.spiderId },
    query: version ? { version } : {},
  })
}

const activityChartOptions = computed<Options>(() => {
  const buckets = selectedSpider.value?.activityBuckets ?? []
  const sid = activeSpiderId.value
  const ver = detailVersion.value
  return {
    xAxis: { type: 'datetime' },
    yAxis: { title: { text: '启动运行数' }, allowDecimals: false },
    series: [
      {
        type: 'column',
        name: '运行数',
        data: buckets.map((b) => ({
          x: Date.parse(b.fromUtc),
          y: b.runCount,
          custom: {
            detail: `成功 ${b.succeededCount ?? '-'} / 失败 ${b.failedCount ?? '-'} · 点击查看 P04`,
            drilldown: {
              targetRouteName: 'runs',
              query: {
                spiderId: sid,
                ...(ver ? { spiderVersion: ver } : {}),
              },
              fromUtc: b.fromUtc,
              toUtc: b.toUtc,
              asOfUtc: asOfUtc.value || undefined,
              sourceCard: 'spider-activity-chart',
              label: `${sid} ${formatUtc(b.fromUtc)}`,
            },
          },
        })),
      },
    ],
  }
})

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], loadCatalog)
watch([activeSpiderId, detailVersion], ([sid, ver]) => {
  if (sid) {
    void loadOperations(sid, ver || undefined)
  } else {
    selectedOps.value = null
  }
})
watch(
  () => route.query.version,
  (v) => {
    if (typeof v === 'string') {
      detailVersion.value = v
    }
  },
)

onMounted(loadCatalog)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P02 · 逻辑 Spider 目录</h3>
          <p class="muted-note">
            多 Spider 制品包按逻辑 Spider ID 展开去重；包上传、默认激活与卸载请前往
            <RouterLink class="link-btn" :to="{ name: 'packages' }">P03 包与版本</RouterLink>。
          </p>
        </div>
        <div class="form-row">
          <input v-model="filterText" placeholder="筛选 Spider / 名称 / 包 ID" />
          <select v-model="activityFilter">
            <option value="all">全部状态</option>
            <option value="running">运行中</option>
            <option value="paused">仅暂停</option>
            <option value="idle">未运行</option>
          </select>
          <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
            {{ formatCoverageLabel(coverage) }}
          </span>
          <button type="button" class="btn" :disabled="loading" @click="loadCatalog">刷新</button>
        </div>
      </div>
      <div v-if="notice" class="notice-banner notice-warn" style="margin-top: 10px">{{ notice }}</div>
    </div>

    <div class="card">
      <vxe-table :data="filteredSpiders" border stripe size="small" :loading="loading" row-id="spiderId">
        <vxe-column field="spiderId" title="逻辑 Spider" min-width="190" sortable>
          <template #default="{ row }">
            <button type="button" class="link-btn" @click="openSpiderDetail(row)">
              <code>{{ row.spiderId }}</code>
            </button>
            <div v-if="row.displayName && row.displayName !== row.spiderId" class="muted-inline">
              {{ row.displayName }}
            </div>
            <span v-if="row.hasPendingMapping" class="badge badge-warn">待核对归属</span>
          </template>
        </vxe-column>
        <vxe-column title="来源包" min-width="160">
          <template #default="{ row }">
            {{ row.packageIds.join(', ') }}
            <div v-if="row.sourceKind" class="muted-inline">{{ row.sourceKind }}</div>
          </template>
        </vxe-column>
        <vxe-column title="版本选择 (含非默认)" width="170">
          <template #default="{ row }">
            <select
              :value="getSelectedVersion(row)"
              @change="setSelectedVersion(row.spiderId, ($event.target as HTMLSelectElement).value)"
            >
              <option v-for="v in row.versions" :key="`${v.packageId}@${v.version}`" :value="v.version">
                {{ v.version }}{{ v.isDefaultActive ? ' (默认)' : '' }} · {{ v.state }}
              </option>
            </select>
          </template>
        </vxe-column>
        <vxe-column title="活跃 Run / 暂停" width="120">
          <template #default="{ row }">
            {{ formatNumber(row.activeRunCount) }} / {{ formatNumber(row.pausedRunCount) }}
          </template>
        </vxe-column>
        <vxe-column title="参与 Worker" width="110">
          <template #default="{ row }">
            {{ formatNumber(row.participatingWorkerCount) }}
          </template>
        </vxe-column>
        <vxe-column title="最近启动 / 成功 (UTC)" min-width="200">
          <template #default="{ row }">
            <div>启：{{ formatUtc(row.lastStartedAtUtc) }}</div>
            <div class="muted-inline">成：{{ formatUtc(row.lastSucceededAtUtc) }}</div>
          </template>
        </vxe-column>
        <vxe-column title="下次计划" min-width="160">
          <template #default="{ row }">
            <RouterLink
              v-if="row.nextPlanId"
              class="link-btn"
              :to="{ name: 'plan-detail', params: { planId: row.nextPlanId } }"
            >
              {{ formatUtc(row.nextPlanAtUtc) }}
            </RouterLink>
            <span v-else class="muted-inline">-</span>
          </template>
        </vxe-column>
        <vxe-column title="联动操作" min-width="240" fixed="right">
          <template #default="{ row }">
            <div class="cell-actions">
              <button type="button" class="btn btn-sm" @click="openSpiderDetail(row)">能力详情</button>
              <RouterLink
                class="btn btn-sm btn-primary"
                :to="{
                  name: 'runs',
                  query: { spiderId: row.spiderId, spiderVersion: getSelectedVersion(row), launch: '1' },
                }"
              >
                启动
              </RouterLink>
              <RouterLink
                class="btn btn-sm"
                :to="{
                  name: 'plans',
                  query: { spiderId: row.spiderId, spiderVersion: getSelectedVersion(row) },
                }"
              >
                计划
              </RouterLink>
            </div>
          </template>
        </vxe-column>
      </vxe-table>
    </div>

    <div v-if="activeSpiderId" class="card" style="display: flex; flex-direction: column; gap: 16px">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">
            Spider 详情：<code>{{ activeSpiderId }}</code>
            <span v-if="detailVersion" class="badge badge-info" style="margin-left: 8px">
              v{{ detailVersion }}
            </span>
          </h3>
          <p class="muted-note">切换版本后，下方 Operations 与启动参数链接将立即随所选版本变化。</p>
        </div>
        <div class="form-row">
          <select
            v-if="selectedSpider && selectedSpider.versions.length > 0"
            :value="detailVersion"
            aria-label="详情版本选择"
            @change="setSelectedVersion(activeSpiderId, ($event.target as HTMLSelectElement).value)"
          >
            <option v-for="v in selectedSpider.versions" :key="`${v.packageId}@${v.version}`" :value="v.version">
              {{ v.packageId }} @ {{ v.version }}{{ v.isDefaultActive ? ' (默认)' : '' }}
            </option>
          </select>
          <RouterLink class="btn btn-sm" :to="{ name: 'spiders' }">返回目录</RouterLink>
        </div>
      </div>

      <!-- Cross-module deep links carrying (spiderId, version) -->
      <div class="form-row">
        <RouterLink
          class="btn btn-primary btn-sm"
          :to="{ name: 'runs', query: { spiderId: activeSpiderId, spiderVersion: detailVersion || undefined, launch: '1' } }"
        >
          启动运行 (P04)
        </RouterLink>
        <RouterLink
          class="btn btn-sm"
          :to="{ name: 'plans', query: { spiderId: activeSpiderId, spiderVersion: detailVersion || undefined } }"
        >
          采集计划 (P05)
        </RouterLink>
        <RouterLink class="btn btn-sm" :to="{ name: 'packages', query: { spiderId: activeSpiderId } }">
          包与版本 (P03)
        </RouterLink>
        <RouterLink
          class="btn btn-sm"
          :to="{ name: 'failures', query: { spiderId: activeSpiderId, mode: 'current' } }"
        >
          失败任务 (P06)
        </RouterLink>
        <RouterLink
          class="btn btn-sm"
          :to="{ name: 'activity', query: { spiderId: activeSpiderId } }"
        >
          采集活动 (P09)
        </RouterLink>
        <RouterLink
          class="btn btn-sm"
          :to="{ name: 'results', query: { spiderId: activeSpiderId } }"
        >
          结果与文件 (P10)
        </RouterLink>
        <RouterLink
          v-if="workspace.hasPermission('users:manage')"
          class="btn btn-sm"
          :to="{ name: 'open-api', query: { spiderId: activeSpiderId } }"
        >
          开放 API (P11)
        </RouterLink>
      </div>

      <MetricChart
        chart-type="column"
        title="单 Spider 执行活动分桶"
        aria-label="单 Spider 活动柱状图"
        :height="240"
        :state="loading ? 'loading' : selectedSpider?.activityBuckets?.length ? undefined : 'empty'"
        :state-message="
          selectedSpider?.activityBuckets?.length
            ? undefined
            : '当前 Host 未提供该 Spider 的历史活动分桶，仍可通过上方入口跳转 P04 查看运行。'
        "
        :initial-legend-state="savedLegendState"
        :options="activityChartOptions"
        :sampling-info="`按执行起始时间分桶 · 点击柱体打开 P04 并携带 spiderId 与 [fromUtc, toUtc)`"
        @legend-change="savedLegendState = $event"
      />

      <div v-if="selectedSpider">
        <h4 class="sub-heading">已注册版本列表（当前目录去重前共 {{ selectedSpider.versions.length }} 个版本）</h4>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Package ID</th>
                <th>Version</th>
                <th>状态</th>
                <th>默认激活</th>
                <th>Worker 加载</th>
                <th>Content Hash</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="v in selectedSpider.versions" :key="`${v.packageId}@${v.version}`">
                <td>{{ v.packageId }}</td>
                <td>
                  <button type="button" class="link-btn" @click="setSelectedVersion(activeSpiderId, v.version)">
                    <code>{{ v.version }}</code>
                  </button>
                </td>
                <td><span class="badge" :class="stateBadgeClass(v.state)">{{ v.state }}</span></td>
                <td>{{ v.isDefaultActive ? '是' : '否' }}</td>
                <td>
                  <span v-if="v.loadedWorkerCount != null">
                    {{ v.loadedWorkerCount }} / {{ v.expectedWorkerCount ?? '?' }}
                  </span>
                  <span v-else class="muted-inline">未上报</span>
                </td>
                <td><code>{{ v.contentHash.slice(0, 14) }}</code></td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div>
        <h4 class="sub-heading">
          版本专属 Operations 清单
          <span v-if="selectedOps" class="muted-inline">
            （{{ selectedOps.activePackageId }} @ {{ selectedOps.activeVersion }} · Hash {{ selectedOps.contentHash.slice(0, 12) }}）
          </span>
        </h4>
        <div v-if="opsLoading" class="muted-note">正在读取所选版本 Operations…</div>
        <div v-else-if="opsError" class="error-banner">{{ opsError }}</div>
        <div v-else-if="selectedOps" class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Operation ID</th>
                <th>Input Type</th>
                <th>Output Type</th>
                <th>OpenAPI</th>
                <th>Retryable</th>
                <th>描述</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="op in selectedOps.operations" :key="op.operationId">
                <td><code>{{ op.operationId }}</code></td>
                <td><code>{{ op.inputType }}</code></td>
                <td><code>{{ op.outputType }}</code></td>
                <td>{{ op.isOpenApi ? '是' : '否' }}</td>
                <td>{{ op.isRetryable ? '是' : '否' }}</td>
                <td>{{ op.description ?? '-' }}</td>
              </tr>
              <tr v-if="!selectedOps.operations.length">
                <td colspan="6" class="muted-inline">该版本未声明公开 Operation</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>
  </div>
</template>
