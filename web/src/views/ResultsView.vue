<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import JsonTreeNode from '../components/JsonTreeNode.vue'
import SideDrawer from '../components/SideDrawer.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  CoverageKind,
  RunAssetReference,
  RunAssetsResponse,
  RunResultItem,
  RunResultsResponse,
} from '../types/platform'
import { formatBytes, formatCoverageLabel, formatNumber, formatUtc, stateBadgeClass } from '../utils/format'

const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()

const runIdInput = ref(typeof route.query.runId === 'string' ? route.query.runId : '')
const businessKeyInput = ref(typeof route.query.businessKey === 'string' ? route.query.businessKey : '')
const activeRunId = computed(() => (typeof route.query.runId === 'string' ? route.query.runId : ''))
const activeTab = ref<'results' | 'assets'>('results')

const resultsMeta = ref<RunResultsResponse | null>(null)
const results = ref<RunResultItem[]>([])
const resultCursor = ref<string | null>(null)
const resultHasMore = ref(false)
const resultCursorStack = ref<Array<string | undefined>>([undefined])

const assetsMeta = ref<RunAssetsResponse | null>(null)
const assets = ref<RunAssetReference[]>([])
const assetCursor = ref<string | null>(null)
const assetHasMore = ref(false)
const assetCursorStack = ref<Array<string | undefined>>([undefined])
const assetsCoverage = ref<CoverageKind>('legacy-id-only')

const loading = ref(false)
const downloadingId = ref('')
const error = ref('')
const inspectingRow = ref<RunResultItem | null>(null)

const canViewRuns = computed(() => workspace.hasPermission('runs:read'))

interface SchemaGroup {
  schemaId: string
  rows: RunResultItem[]
  isUniformObject: boolean
  columns: string[]
}

const schemaGroups = computed<SchemaGroup[]>(() => {
  const bySchema = new Map<string, RunResultItem[]>()
  for (const r of results.value) {
    const sid = r.schemaId || 'default'
    const arr = bySchema.get(sid) ?? []
    arr.push(r)
    bySchema.set(sid, arr)
  }

  return Array.from(bySchema.entries()).map(([schemaId, rows]) => {
    const keySet = new Set<string>()
    let hasNestedOrArray = false
    for (const row of rows) {
      if (!row.payload || typeof row.payload !== 'object' || Array.isArray(row.payload)) {
        hasNestedOrArray = true
        break
      }
      for (const [k, v] of Object.entries(row.payload)) {
        keySet.add(k)
        if (v !== null && typeof v === 'object') {
          hasNestedOrArray = true
        }
      }
    }
    const cols = Array.from(keySet).slice(0, 10)
    return {
      schemaId,
      rows,
      isUniformObject: !hasNestedOrArray && cols.length > 0,
      columns: cols,
    }
  })
})

function flattenRowForTable(row: RunResultItem): Record<string, unknown> {
  return {
    __resultId: row.resultId,
    __taskId: row.taskId,
    __businessKey: row.businessKey ?? '-',
    __committedAtUtc: formatUtc(row.committedAtUtc),
    __deliveryStatus: row.deliveryStatus ?? '未知',
    __raw: row,
    ...(row.payload ?? {}),
  }
}

async function loadResults(targetCursor?: string, resetStack = false) {
  const rid = activeRunId.value.trim()
  if (!rid) return
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  if (resetStack) {
    resultCursorStack.value = [undefined]
    targetCursor = undefined
  }

  try {
    const res = await platformApi.getRunResults(rid, {
      cursor: targetCursor,
      limit: 50,
      businessKey: businessKeyInput.value.trim() || undefined,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    resultsMeta.value = res
    results.value = Array.isArray(res.items) ? res.items : []
    resultCursor.value = res.nextCursor ?? null
    resultHasMore.value = Boolean(res.hasMore && res.nextCursor)
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadAssets(targetCursor?: string, resetStack = false) {
  const rid = activeRunId.value.trim()
  if (!rid) return
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  if (resetStack) {
    assetCursorStack.value = [undefined]
    targetCursor = undefined
  }

  try {
    const res = await platformApi.getRunAssets(rid, {
      cursor: targetCursor,
      limit: 50,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    assetsMeta.value = res
    assets.value = Array.isArray(res.items) ? res.items : []
    assetCursor.value = res.nextCursor ?? null
    assetHasMore.value = Boolean(res.hasMore && res.nextCursor)
    assetsCoverage.value = res.coverage ?? 'complete'
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      assetsMeta.value = null
      assets.value = []
      assetsCoverage.value = 'legacy-id-only'
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function downloadAsset(asset: RunAssetReference) {
  const rid = activeRunId.value.trim()
  if (!rid) return
  error.value = ''
  downloadingId.value = asset.referenceId
  try {
    await platformApi.downloadRunAssetContent(rid, asset.referenceId, asset.fileName ?? undefined)
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = `文件下载失败（已执行服务端鉴权）：${(e as Error).message}`
    }
  } finally {
    downloadingId.value = ''
  }
}

function applyRunFilter() {
  const trimmed = runIdInput.value.trim()
  void router.replace({
    name: 'results',
    query: {
      ...(trimmed ? { runId: trimmed } : {}),
      ...(businessKeyInput.value.trim() ? { businessKey: businessKeyInput.value.trim() } : {}),
    },
  })
}

function nextResultPage() {
  if (!resultCursor.value) return
  resultCursorStack.value.push(resultCursor.value)
  void loadResults(resultCursor.value)
}

function prevResultPage() {
  if (resultCursorStack.value.length <= 1) return
  resultCursorStack.value.pop()
  void loadResults(resultCursorStack.value[resultCursorStack.value.length - 1])
}

function nextAssetPage() {
  if (!assetCursor.value) return
  assetCursorStack.value.push(assetCursor.value)
  void loadAssets(assetCursor.value)
}

function prevAssetPage() {
  if (assetCursorStack.value.length <= 1) return
  assetCursorStack.value.pop()
  void loadAssets(assetCursorStack.value[assetCursorStack.value.length - 1])
}

watch(activeRunId, (next) => {
  runIdInput.value = next
  if (next) {
    void loadResults(undefined, true)
    void loadAssets(undefined, true)
  } else {
    results.value = []
    assets.value = []
    resultsMeta.value = null
    assetsMeta.value = null
  }
})

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], () => {
  if (activeRunId.value) {
    void loadResults(undefined, true)
    void loadAssets(undefined, true)
  }
})

onMounted(() => {
  if (activeRunId.value) {
    void loadResults(undefined, true)
    void loadAssets(undefined, true)
  }
})
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <!-- Note: Accessible to BusinessAnalyst with zero Run control buttons! -->
    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P10 · 通用结果与文件资产 (schemaId / F05)</h3>
          <p class="muted-note">
            结构化结果按 <code>schemaId</code> 分组展示，分析员无需 Run 控制权即可查看已授权结果与重新鉴权下载文件；不回传原始存储路径。
          </p>
        </div>
        <div class="form-row">
          <input v-model="runIdInput" placeholder="输入 Run ID 定位结果与文件" style="min-width: 240px" @keyup.enter="applyRunFilter" />
          <input v-model="businessKeyInput" placeholder="Business Key (可选)" style="width: 170px" @keyup.enter="applyRunFilter" />
          <button type="button" class="btn btn-primary" @click="applyRunFilter">查询</button>
          <RouterLink v-if="activeRunId && canViewRuns" class="btn btn-sm" :to="{ name: 'failures', query: { runId: activeRunId } }">
            关联任务 (P06)
          </RouterLink>
        </div>
      </div>
    </div>

    <!-- Source attribution badges -->
    <div v-if="activeRunId" class="kpi-grid">
      <div class="kpi-card">
        <div class="kpi-label"><span class="badge badge-info">事件计数</span></div>
        <div class="kpi-value">{{ formatNumber(resultsMeta?.eventCount) }}</div>
        <div class="kpi-sub">来自 Run 事件流口径</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label"><span class="badge badge-ok">已提交记录</span></div>
        <div class="kpi-value">{{ formatNumber(resultsMeta?.committedRecordCount ?? results.length) }}</div>
        <div class="kpi-sub">来自 runtime.result（允许合法零结果）</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label"><span class="badge badge-purple">文件引用</span> / 去重对象</div>
        <div class="kpi-value">
          {{ formatNumber(assetsMeta?.referenceCount) }} / {{ formatNumber(assetsMeta?.deduplicatedObjectCount) }}
        </div>
        <div class="kpi-sub">覆盖度：{{ formatCoverageLabel(assetsCoverage) }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label"><span class="badge badge-neutral">业务入库 / 交付</span></div>
        <div class="kpi-value-sm">{{ resultsMeta?.businessIngestStatus || '未知（无业务回执）' }}</div>
        <div class="kpi-sub">仅展示已授权关联回执</div>
      </div>
    </div>

    <div v-if="activeRunId" class="card">
      <div class="tabs-bar">
        <button type="button" class="tab-btn" :class="{ active: activeTab === 'results' }" @click="activeTab = 'results'">
          结构化结果（按 schemaId 分组）
        </button>
        <button type="button" class="tab-btn" :class="{ active: activeTab === 'assets' }" @click="activeTab = 'assets'">
          文件资产清单 (F05)
        </button>
      </div>

      <!-- Results Tab -->
      <template v-if="activeTab === 'results'">
        <div class="split-row" style="margin-bottom: 10px">
          <span class="muted-inline">
            第 {{ resultCursorStack.length }} 页 · 本页 {{ results.length }} 条
            <span v-if="resultsMeta?.asOfUtc"> · 观测于 {{ formatUtc(resultsMeta.asOfUtc) }}</span>
          </span>
          <div class="form-row">
            <button type="button" class="btn btn-sm" :disabled="loading || resultCursorStack.length <= 1" @click="prevResultPage">
              上一页
            </button>
            <button type="button" class="btn btn-sm" :disabled="loading || !resultHasMore" @click="nextResultPage">
              下一页
            </button>
          </div>
        </div>

        <div v-if="!loading && schemaGroups.length === 0" class="notice-banner notice-info">
          当前 Run 暂无已提交结果（合法零结果或任务尚未提交结果）。
        </div>

        <div v-for="group in schemaGroups" :key="group.schemaId" style="margin-bottom: 18px">
          <div class="split-row" style="margin-bottom: 6px">
            <h4 class="sub-heading" style="margin: 0">
              Schema: <code>{{ group.schemaId }}</code>
              <span class="badge badge-neutral" style="margin-left: 6px">
                {{ group.rows.length }} 条 · {{ group.isUniformObject ? '统一结构表格' : '嵌套/异构结构' }}
              </span>
            </h4>
          </div>

          <vxe-table
            v-if="group.isUniformObject"
            :data="group.rows.map(flattenRowForTable)"
            border
            stripe
            size="small"
            :loading="loading"
          >
            <vxe-column field="__businessKey" title="Business Key" width="150" />
            <vxe-column v-for="col in group.columns" :key="col" :field="col" :title="col" min-width="120" />
            <vxe-column field="__taskId" title="Task" width="140">
              <template #default="{ row }">
                <RouterLink
                  v-if="canViewRuns"
                  class="link-btn"
                  :to="{ name: 'failures', query: { runId: activeRunId, businessKey: row.__businessKey !== '-' ? row.__businessKey : undefined } }"
                >
                  <code>{{ String(row.__taskId).slice(0, 12) }}</code>
                </RouterLink>
                <code v-else>{{ String(row.__taskId).slice(0, 12) }}</code>
              </template>
            </vxe-column>
            <vxe-column field="__deliveryStatus" title="交付状态" width="110" />
            <vxe-column title="详情" width="90" fixed="right">
              <template #default="{ row }">
                <button type="button" class="btn btn-sm" @click="inspectingRow = row.__raw">JSON</button>
              </template>
            </vxe-column>
          </vxe-table>

          <div v-else class="table-scroll">
            <table class="data-table">
              <thead>
                <tr>
                  <th>Business Key</th>
                  <th>Task ID</th>
                  <th>摘要</th>
                  <th>交付状态</th>
                  <th>提交时间</th>
                  <th>操作</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="row in group.rows" :key="row.resultId">
                  <td>{{ row.businessKey || '-' }}</td>
                  <td>
                    <RouterLink
                      v-if="canViewRuns"
                      class="link-btn"
                      :to="{ name: 'failures', query: { runId: activeRunId, businessKey: row.businessKey || undefined } }"
                    >
                      <code>{{ row.taskId }}</code>
                    </RouterLink>
                    <code v-else>{{ row.taskId }}</code>
                  </td>
                  <td style="max-width: 380px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap">
                    <code>{{ JSON.stringify(row.payload).slice(0, 140) }}</code>
                  </td>
                  <td><span class="badge" :class="stateBadgeClass(row.deliveryStatus)">{{ row.deliveryStatus || '未知' }}</span></td>
                  <td>{{ formatUtc(row.committedAtUtc) }}</td>
                  <td>
                    <button type="button" class="btn btn-sm" @click="inspectingRow = row">展开 JSON 树</button>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
        </div>
      </template>

      <!-- Assets Tab (F05) -->
      <template v-else>
        <div class="split-row" style="margin-bottom: 10px">
          <div class="stat-inline">
            <span class="badge badge-purple">引用数 {{ formatNumber(assetsMeta?.referenceCount) }}</span>
            <span class="badge badge-info">去重 CAS 对象数 {{ formatNumber(assetsMeta?.deduplicatedObjectCount) }}</span>
            <span class="muted-inline">下载通过 Bearer 鉴权 fetch → Blob，绝不暴露底层文件路径或签名源 URL。</span>
          </div>
          <div class="form-row">
            <button type="button" class="btn btn-sm" :disabled="loading || assetCursorStack.length <= 1" @click="prevAssetPage">
              上一页
            </button>
            <button type="button" class="btn btn-sm" :disabled="loading || !assetHasMore" @click="nextAssetPage">
              下一页
            </button>
          </div>
        </div>

        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Reference ID</th>
                <th>文件名</th>
                <th>类型 / 大小</th>
                <th>内容摘要</th>
                <th>关联 Task</th>
                <th>创建时间</th>
                <th>下载</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="a in assets" :key="a.referenceId">
                <td><code>{{ a.referenceId }}</code></td>
                <td>{{ a.fileName || '-' }}</td>
                <td>{{ a.contentType || '-' }} / {{ formatBytes(a.sizeBytes) }}</td>
                <td><code>{{ a.contentHash ? a.contentHash.slice(0, 14) : '-' }}</code></td>
                <td>
                  <RouterLink
                    v-if="a.taskId && canViewRuns"
                    class="link-btn"
                    :to="{ name: 'failures', query: { runId: activeRunId } }"
                  >
                    <code>{{ a.taskId }}</code>
                  </RouterLink>
                  <span v-else>{{ a.taskId || '-' }}</span>
                </td>
                <td>{{ formatUtc(a.createdAtUtc) }}</td>
                <td>
                  <button
                    type="button"
                    class="btn btn-sm btn-primary"
                    :disabled="downloadingId === a.referenceId"
                    @click="downloadAsset(a)"
                  >
                    {{ downloadingId === a.referenceId ? '下载中…' : '鉴权下载' }}
                  </button>
                </td>
              </tr>
              <tr v-if="!loading && assets.length === 0">
                <td colspan="7" class="muted-inline">
                  {{ assetsCoverage === 'legacy-id-only' ? '当前 Host 未提供 F05 /runs/{id}/assets 接口' : '当前 Run 暂无文件引用' }}
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>
    </div>

    <!-- Expandable JSON Tree Drawer -->
    <SideDrawer
      :open="Boolean(inspectingRow)"
      :title="`结果详情：${inspectingRow?.resultId ?? ''}`"
      :subtitle="`Schema: ${inspectingRow?.schemaId ?? '-'} · 来源: ${inspectingRow?.sourceAttribution ?? '已提交记录'}`"
      wide
      @close="inspectingRow = null"
    >
      <template v-if="inspectingRow">
        <div class="stat-inline">
          <span class="badge badge-ok">已提交记录</span>
          <span class="badge badge-neutral">Business Key: {{ inspectingRow.businessKey || '-' }}</span>
          <span class="badge badge-info">交付状态: {{ inspectingRow.deliveryStatus || '未知' }}</span>
        </div>
        <div class="card-subtle">
          <JsonTreeNode :value="inspectingRow.payload" label="payload" :depth="0" />
        </div>
        <div>
          <h4 class="sub-heading">原始 JSON</h4>
          <pre class="mono-box">{{ JSON.stringify(inspectingRow.payload, null, 2) }}</pre>
        </div>
      </template>
    </SideDrawer>
  </div>
</template>
