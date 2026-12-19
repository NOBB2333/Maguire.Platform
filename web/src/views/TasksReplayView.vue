<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import SideDrawer from '../components/SideDrawer.vue'
import { useMetricDrilldown } from '../composables/useMetricDrilldown'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  BatchReplayResult,
  CoverageKind,
  FailureItem,
  FailureMode,
  FailureSummary,
  RuntimeTaskAttempt,
  RuntimeTaskItem,
} from '../types/platform'
import { formatCoverageLabel, formatUtc, stateBadgeClass } from '../utils/format'

const route = useRoute()
const workspace = useWorkspaceContext()
const { parseDrilldownContextFromRoute } = useMetricDrilldown()

const drillContext = ref(parseDrilldownContextFromRoute(route))

const viewTab = ref<'cross' | 'single'>(
  route.query.mode === 'current' || route.query.mode === 'history'
    ? 'cross'
    : route.query.runId && !route.query.mode
      ? 'single'
      : 'cross',
)

const mode = ref<FailureMode>(route.query.mode === 'history' ? 'history' : 'current')
const expectedCountFromOrigin = ref<number | null>(
  typeof route.query.expectedCount === 'string' && route.query.expectedCount.trim() !== '' && Number.isFinite(Number(route.query.expectedCount))
    ? Number(route.query.expectedCount)
    : null,
)

const filters = reactive({
  runId: typeof route.query.runId === 'string' ? route.query.runId : '',
  spiderId: typeof route.query.spiderId === 'string' ? route.query.spiderId : '',
  businessKey: typeof route.query.businessKey === 'string' ? route.query.businessKey : '',
  eventKind: typeof route.query.eventKind === 'string' ? route.query.eventKind : '',
  state: typeof route.query.state === 'string' ? route.query.state : '',
  fromUtc: typeof route.query.fromUtc === 'string' ? route.query.fromUtc : '',
  toUtc: typeof route.query.toUtc === 'string' ? route.query.toUtc : '',
})

const failures = ref<FailureItem[]>([])
const failureSummary = ref<FailureSummary | null>(null)
const failureCursor = ref<string | null>(null)
const failureHasMore = ref(false)
const coverage = ref<CoverageKind>('legacy-id-only')
const coverageFromUtc = ref<string | null>(null)
const asOfUtc = ref('')
const cursorStack = ref<Array<string | undefined>>([undefined])

const singleTasks = ref<RuntimeTaskItem[]>([])
const selectedTaskIds = ref<string[]>([])
const replayReason = ref('Manual operator replay after upstream recovery')

// Attempt Drawer
const attemptDrawerOpen = ref(false)
const activeTask = ref<{ taskId: string; runId: string; spiderId?: string | null; spiderVersion?: string | null; businessKey?: string | null } | null>(null)
const attempts = ref<RuntimeTaskAttempt[]>([])
const attemptsLoading = ref(false)

// Batch Replay Preview & Result
const batchPreview = ref<BatchReplayResult | null>(null)
const batchResult = ref<BatchReplayResult | null>(null)
const frozenTaskIds = ref<string[]>([])
const batchBusy = ref(false)

const loading = ref(false)
const error = ref('')
const notice = ref('')

const canReplay = computed(() => workspace.hasPermission('tasks:replay'))

const currentLiveTotal = computed<number | null>(() => {
  if (failureSummary.value) return failureSummary.value.totalMatching
  return failures.value.length > 0 ? failures.value.length : null
})

const deltaBannerText = computed<string>(() => {
  if (mode.value !== 'current' || expectedCountFromOrigin.value === null || currentLiveTotal.value === null) {
    return ''
  }
  if (expectedCountFromOrigin.value === currentLiveTotal.value) {
    return ''
  }
  return `原看板观测 ${expectedCountFromOrigin.value} 条（${formatUtc(drillContext.value.asOfUtc)}） → 当前刷新为 ${currentLiveTotal.value} 条。`
})

const allSelectableTaskIds = computed<string[]>(() => {
  if (viewTab.value === 'cross') {
    return Array.from(new Set(failures.value.map((f) => f.taskId)))
  }
  return singleTasks.value
    .filter((t) => t.state === 'Dead' || t.state === 'Cancelled')
    .map((t) => t.taskId)
})

async function loadCrossFailures(targetCursor?: string, resetStack = false) {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  notice.value = ''
  if (resetStack) {
    cursorStack.value = [undefined]
    targetCursor = undefined
  }
  selectedTaskIds.value = []

  try {
    const res = await platformApi.listFailures({
      mode: mode.value,
      tenantId: workspace.tenantId.value || undefined,
      runId: filters.runId.trim() || undefined,
      spiderId: filters.spiderId.trim() || undefined,
      businessKey: filters.businessKey.trim() || undefined,
      eventKind: filters.eventKind || undefined,
      fromUtc: mode.value === 'history' ? (filters.fromUtc.trim() || workspace.timeRange.value.fromUtc) : undefined,
      toUtc: mode.value === 'history' ? (filters.toUtc.trim() || workspace.timeRange.value.toUtc) : undefined,
      cursor: targetCursor,
      limit: 50,
      includeSummary: true,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    failures.value = Array.isArray(res.items) ? res.items : []
    failureSummary.value = res.summary ?? null
    failureCursor.value = res.nextCursor ?? null
    failureHasMore.value = Boolean(res.hasMore && res.nextCursor)
    coverage.value = res.coverage ?? 'complete'
    coverageFromUtc.value = res.coverageFromUtc ?? res.summary?.coverageFromUtc ?? null
    asOfUtc.value = res.asOfUtc ?? new Date().toISOString()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      coverage.value = 'legacy-id-only'
      failures.value = []
      notice.value = '当前 Host 未提供 F01 /failures 跨运行检索接口，已切换提示：请使用「单 Run 全部任务」按已知 Run ID 排查。'
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadSingleRunTasks() {
  const rid = filters.runId.trim()
  if (!rid) {
    error.value = '请输入 Run ID 查询任务'
    return
  }
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  selectedTaskIds.value = []
  try {
    const res = await platformApi.getRunTasks(rid, filters.state || undefined, undefined, {
      limit: 100,
      businessKey: filters.businessKey.trim() || undefined,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    singleTasks.value = res.items
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function openAttempts(task: {
  taskId: string
  runId: string
  spiderId?: string | null
  spiderVersion?: string | null
  businessKey?: string | null
}) {
  activeTask.value = task
  attemptDrawerOpen.value = true
  attemptsLoading.value = true
  attempts.value = []
  try {
    const res = await platformApi.getTaskAttempts(task.taskId)
    attempts.value = res.items
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  } finally {
    attemptsLoading.value = false
  }
}

async function replaySingle(taskId: string) {
  error.value = ''
  try {
    await platformApi.replayTask(taskId, replayReason.value)
    notice.value = `任务 ${taskId} 已发起重放（原失败证据与历史 Attempt 仍永久保留）。`
    if (viewTab.value === 'cross') {
      await loadCrossFailures(cursorStack.value[cursorStack.value.length - 1])
    } else {
      await loadSingleRunTasks()
    }
    if (activeTask.value?.taskId === taskId) {
      await openAttempts(activeTask.value)
    }
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function previewBatchReplay() {
  if (selectedTaskIds.value.length === 0) {
    error.value = '请先勾选至少一条待重放任务。'
    return
  }
  error.value = ''
  batchResult.value = null
  batchBusy.value = true
  frozenTaskIds.value = [...selectedTaskIds.value]
  try {
    batchPreview.value = await platformApi.batchReplayTasks({
      taskIds: frozenTaskIds.value,
      reason: replayReason.value,
      previewOnly: true,
    })
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  } finally {
    batchBusy.value = false
  }
}

async function executeBatchReplay() {
  if (frozenTaskIds.value.length === 0) return
  error.value = ''
  batchBusy.value = true
  try {
    const res = await platformApi.batchReplayTasks({
      taskIds: frozenTaskIds.value,
      reason: replayReason.value,
      previewOnly: false,
    })
    batchResult.value = res
    batchPreview.value = null
    if (viewTab.value === 'cross') {
      await loadCrossFailures(cursorStack.value[cursorStack.value.length - 1])
    } else {
      await loadSingleRunTasks()
    }
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  } finally {
    batchBusy.value = false
  }
}

function toggleAllSelected(checked: boolean) {
  selectedTaskIds.value = checked ? [...allSelectableTaskIds.value] : []
}

function toggleTaskSelection(taskId: string) {
  if (selectedTaskIds.value.includes(taskId)) {
    selectedTaskIds.value = selectedTaskIds.value.filter((id) => id !== taskId)
  } else {
    selectedTaskIds.value = [...selectedTaskIds.value, taskId]
  }
}

function switchTab(next: 'cross' | 'single') {
  viewTab.value = next
  selectedTaskIds.value = []
  batchPreview.value = null
  if (next === 'cross') {
    void loadCrossFailures(undefined, true)
  } else if (filters.runId.trim()) {
    void loadSingleRunTasks()
  }
}

function goNext() {
  if (!failureCursor.value) return
  cursorStack.value.push(failureCursor.value)
  void loadCrossFailures(failureCursor.value)
}

function goPrev() {
  if (cursorStack.value.length <= 1) return
  cursorStack.value.pop()
  void loadCrossFailures(cursorStack.value[cursorStack.value.length - 1])
}

watch(() => workspace.contextEpoch.value, () => {
  if (viewTab.value === 'cross') void loadCrossFailures(undefined, true)
  else if (filters.runId.trim()) void loadSingleRunTasks()
})

watch(() => workspace.refreshTick.value, () => {
  if (viewTab.value === 'cross') void loadCrossFailures(cursorStack.value[cursorStack.value.length - 1])
  else if (filters.runId.trim()) void loadSingleRunTasks()
})

onMounted(() => {
  if (viewTab.value === 'cross') {
    void loadCrossFailures(undefined, true)
  } else if (filters.runId.trim()) {
    void loadSingleRunTasks()
  }
})
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>
    <div v-if="notice" class="notice-banner notice-info">{{ notice }}</div>

    <div v-if="deltaBannerText" class="notice-banner notice-warn">
      <strong>计数变化提示：</strong>{{ deltaBannerText }}
    </div>

    <div v-if="drillContext.hasHistoricalWindow || drillContext.hasRealtimeObservation" class="notice-banner notice-info">
      <span v-if="drillContext.hasHistoricalWindow">
        历史下钻区间 (UTC)：<code>{{ drillContext.windowLabel }}</code>
      </span>
      <span v-if="drillContext.hasRealtimeObservation">
        <span v-if="drillContext.hasHistoricalWindow"> · </span>
        原观测时刻：<code>{{ formatUtc(drillContext.asOfUtc) }}</code>
      </span>
      <span v-if="coverageFromUtc"> · 失败事件覆盖起始：<code>{{ formatUtc(coverageFromUtc) }}</code></span>
    </div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P06 · 失败排查与受控批量重放</h3>
          <p class="muted-note">
            覆盖度：
            <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
              {{ formatCoverageLabel(coverage) }}
            </span>
            · 「当前 Dead」按任务状态过滤，「历史失败」按发生时间过滤，重放成功后原失败证据仍保留。
          </p>
        </div>
        <div class="tabs-bar" style="border-bottom: none; margin-bottom: 0; padding-bottom: 0">
          <button type="button" class="tab-btn" :class="{ active: viewTab === 'cross' }" @click="switchTab('cross')">
            跨运行失败检索 (F01)
          </button>
          <button type="button" class="tab-btn" :class="{ active: viewTab === 'single' }" @click="switchTab('single')">
            单 Run 全部任务
          </button>
        </div>
      </div>

      <div class="form-row" style="margin-top: 12px">
        <template v-if="viewTab === 'cross'">
          <select v-model="mode" @change="loadCrossFailures(undefined, true)">
            <option value="current">当前 Dead (mode=current)</option>
            <option value="history">历史失败事件 (mode=history)</option>
          </select>
          <select v-if="mode === 'history'" v-model="filters.eventKind">
            <option value="">全部事件类型</option>
            <option value="EnteredDead">EnteredDead (最终失败)</option>
            <option value="AttemptFailed">AttemptFailed (尝试失败)</option>
          </select>
        </template>
        <input v-model="filters.runId" placeholder="Run ID (可选)" style="width: 170px" />
        <input v-if="viewTab === 'cross'" v-model="filters.spiderId" placeholder="Spider ID" style="width: 150px" />
        <input v-model="filters.businessKey" placeholder="Business Key" style="width: 160px" />
        <select v-if="viewTab === 'single'" v-model="filters.state">
          <option value="">全部状态</option>
          <option value="Dead">Dead</option>
          <option value="Succeeded">Succeeded</option>
          <option value="Ready">Ready</option>
          <option value="Running">Running</option>
          <option value="Cancelled">Cancelled</option>
        </select>
        <button
          type="button"
          class="btn btn-primary"
          :disabled="loading"
          @click="viewTab === 'cross' ? loadCrossFailures(undefined, true) : loadSingleRunTasks()"
        >
          查询
        </button>
      </div>

      <div v-if="canReplay" class="form-row" style="margin-top: 10px">
        <input v-model="replayReason" placeholder="重放审计原因" style="min-width: 280px" />
        <button
          type="button"
          class="btn btn-warn"
          :disabled="batchBusy || selectedTaskIds.length === 0"
          @click="previewBatchReplay"
        >
          批量重放预览 ({{ selectedTaskIds.length }})
        </button>
      </div>
    </div>

    <!-- Batch Replay Result Summary -->
    <div v-if="batchResult" class="card">
      <div class="split-row" style="margin-bottom: 8px">
        <h4 class="sub-heading" style="margin: 0">批量重放执行结果（{{ formatUtc(batchResult.observedAtUtc) }}）</h4>
        <div class="stat-inline">
          <span class="badge badge-ok">成功 {{ batchResult.succeededCount }}</span>
          <span class="badge badge-neutral">跳过 {{ batchResult.skippedCount }}</span>
          <span class="badge badge-warn">冲突 {{ batchResult.conflictCount }}</span>
          <span class="badge badge-err">失败 {{ batchResult.failedCount }}</span>
        </div>
      </div>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Task ID</th>
              <th>Run ID</th>
              <th>结果</th>
              <th>说明 / 后续操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="item in batchResult.items" :key="item.taskId">
              <td><code>{{ item.taskId }}</code></td>
              <td><code>{{ item.runId || '-' }}</code></td>
              <td><span class="badge" :class="stateBadgeClass(item.outcome)">{{ item.outcome }}</span></td>
              <td>
                {{ item.reason || '-' }}
                <span v-if="item.requiresResume" class="badge badge-warn" style="margin-left: 6px">
                  父 Run 处于 Paused，仍需前往恢复
                </span>
                <RouterLink
                  v-if="item.outcome === 'BlockedCancelledRun'"
                  class="link-btn"
                  style="margin-left: 8px"
                  :to="{ name: 'runs', query: { launch: '1' } }"
                >
                  新建 Run (P04)
                </RouterLink>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Cross-Run Failures Table -->
    <div v-if="viewTab === 'cross'" class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <div class="stat-inline">
          <span>第 {{ cursorStack.length }} 页 · 本页 {{ failures.length }} 条</span>
          <span v-if="failureSummary" class="badge badge-info">匹配总计：{{ failureSummary.totalMatching }}</span>
          <span v-if="asOfUtc" class="muted-inline">观测于 {{ formatUtc(asOfUtc) }}</span>
        </div>
        <div class="form-row">
          <button type="button" class="btn btn-sm" :disabled="loading || cursorStack.length <= 1" @click="goPrev">上一页</button>
          <button type="button" class="btn btn-sm" :disabled="loading || !failureHasMore" @click="goNext">下一页</button>
        </div>
      </div>

      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th style="width: 36px">
                <input
                  type="checkbox"
                  :checked="allSelectableTaskIds.length > 0 && selectedTaskIds.length === allSelectableTaskIds.length"
                  @change="toggleAllSelected(($event.target as HTMLInputElement).checked)"
                />
              </th>
              <th>Task / Business Key</th>
              <th>Run (状态)</th>
              <th>Spider</th>
              <th>状态 / 事件</th>
              <th>错误摘要</th>
              <th>发生时间 (UTC)</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(f, idx) in failures" :key="`${f.taskId}-${f.attemptEpoch ?? idx}`">
              <td>
                <input
                  type="checkbox"
                  :checked="selectedTaskIds.includes(f.taskId)"
                  @change="toggleTaskSelection(f.taskId)"
                />
              </td>
              <td>
                <div><code>{{ f.taskId }}</code></div>
                <div class="muted-inline">{{ f.businessKey || '-' }}</div>
              </td>
              <td>
                <RouterLink class="link-btn" :to="{ name: 'run-detail', params: { runId: f.runId } }">
                  <code>{{ f.runId }}</code>
                </RouterLink>
                <div v-if="f.runState" class="muted-inline">{{ f.runState }}</div>
              </td>
              <td>
                <RouterLink
                  v-if="f.spiderId"
                  class="link-btn"
                  :to="{ name: 'spider-detail', params: { spiderId: f.spiderId }, query: { version: f.spiderVersion || undefined } }"
                >
                  {{ f.spiderId }}
                </RouterLink>
                <span v-else>-</span>
              </td>
              <td>
                <span class="badge" :class="stateBadgeClass(f.eventKind || f.state)">
                  {{ f.eventKind || f.state }}
                </span>
                <div v-if="f.replayedLater" class="muted-inline">后续已重放 ({{ f.currentTaskState || '-' }})</div>
              </td>
              <td>
                <div>{{ f.errorCategory || '-' }}</div>
                <div class="muted-inline" style="max-width: 260px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap">
                  {{ f.errorMessage || '-' }}
                </div>
              </td>
              <td>{{ formatUtc(f.occurredAtUtc) }}</td>
              <td>
                <div class="cell-actions">
                  <button type="button" class="btn btn-sm" @click="openAttempts(f)">Attempt</button>
                  <button
                    v-if="canReplay && f.runState !== 'Cancelled'"
                    type="button"
                    class="btn btn-sm btn-primary"
                    @click="replaySingle(f.taskId)"
                  >
                    重放
                  </button>
                  <RouterLink
                    v-else-if="f.runState === 'Cancelled'"
                    class="btn btn-sm"
                    :to="{ name: 'runs', query: { spiderId: f.spiderId || undefined, launch: '1' } }"
                  >
                    新建 Run
                  </RouterLink>
                </div>
              </td>
            </tr>
            <tr v-if="!loading && failures.length === 0">
              <td colspan="8" class="muted-inline">暂无符合条件的失败记录</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Single-Run All Tasks Table -->
    <div v-else class="card">
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th style="width: 36px">
                <input
                  type="checkbox"
                  :checked="allSelectableTaskIds.length > 0 && selectedTaskIds.length === allSelectableTaskIds.length"
                  @change="toggleAllSelected(($event.target as HTMLInputElement).checked)"
                />
              </th>
              <th>Task ID</th>
              <th>Operation</th>
              <th>Business Key</th>
              <th>状态</th>
              <th>Epoch</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in singleTasks" :key="t.taskId">
              <td>
                <input
                  type="checkbox"
                  :disabled="t.state !== 'Dead' && t.state !== 'Cancelled'"
                  :checked="selectedTaskIds.includes(t.taskId)"
                  @change="toggleTaskSelection(t.taskId)"
                />
              </td>
              <td><code>{{ t.taskId }}</code></td>
              <td>{{ t.targetName }}</td>
              <td>{{ t.businessKey ?? '-' }}</td>
              <td><span class="badge" :class="stateBadgeClass(t.state)">{{ t.state }}</span></td>
              <td>{{ t.attemptEpoch }}</td>
              <td>
                <div class="cell-actions">
                  <button type="button" class="btn btn-sm" @click="openAttempts({ taskId: t.taskId, runId: t.runId, businessKey: t.businessKey })">
                    Attempt
                  </button>
                  <button
                    v-if="canReplay"
                    type="button"
                    class="btn btn-sm btn-primary"
                    :disabled="t.state !== 'Dead' && t.state !== 'Cancelled'"
                    @click="replaySingle(t.taskId)"
                  >
                    重放
                  </button>
                </div>
              </td>
            </tr>
            <tr v-if="!loading && singleTasks.length === 0">
              <td colspan="7" class="muted-inline">请输入 Run ID 并点击查询</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Attempt History SideDrawer -->
    <SideDrawer
      :open="attemptDrawerOpen"
      :title="`Task 尝试历史：${activeTask?.taskId ?? ''}`"
      :subtitle="`Business Key: ${activeTask?.businessKey ?? '-'}`"
      wide
      @close="attemptDrawerOpen = false"
    >
      <div v-if="activeTask" class="form-row">
        <RouterLink class="btn btn-sm" :to="{ name: 'run-detail', params: { runId: activeTask.runId } }">
          查看父 Run (P04)
        </RouterLink>
        <RouterLink
          v-if="activeTask.spiderId"
          class="btn btn-sm"
          :to="{ name: 'spider-detail', params: { spiderId: activeTask.spiderId }, query: { version: activeTask.spiderVersion || undefined } }"
        >
          查看 Spider (P02)
        </RouterLink>
      </div>

      <div v-if="attemptsLoading" class="muted-note">读取 Attempt 历史中…</div>
      <div v-else class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Epoch</th>
              <th>Worker (Incarnation)</th>
              <th>Outcome</th>
              <th>Error Category</th>
              <th>Error Message</th>
              <th>Claimed / Completed</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="a in attempts" :key="a.attemptEpoch">
              <td>{{ a.attemptEpoch }}</td>
              <td>
                <RouterLink
                  class="link-btn"
                  :to="{ name: 'worker-detail', params: { workerId: a.workerId } }"
                >
                  <code>{{ a.workerId }}</code> (inc {{ a.workerIncarnation }})
                </RouterLink>
              </td>
              <td><span class="badge" :class="stateBadgeClass(a.outcome)">{{ a.outcome ?? '-' }}</span></td>
              <td>{{ a.errorCategory ?? '-' }}</td>
              <td>{{ a.errorMessage ?? '-' }}</td>
              <td>
                <div>{{ formatUtc(a.claimedAtUtc) }}</div>
                <div class="muted-inline">{{ formatUtc(a.completedAtUtc) }}</div>
              </td>
            </tr>
            <tr v-if="!attempts.length">
              <td colspan="6" class="muted-inline">暂无 Attempt 记录</td>
            </tr>
          </tbody>
        </table>
      </div>
    </SideDrawer>

    <!-- Batch Replay Preview Modal -->
    <div v-if="batchPreview" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="批量重放预览">
      <div class="modal-panel" style="width: min(720px, 96vw)">
        <h3 class="card-title" style="margin: 0">批量重放预览（已冻结 {{ frozenTaskIds.length }} 个选中目标）</h3>
        <p class="muted-note">
          确认后服务端将逐条复核归属、状态与版本，受控并发执行。已取消父 Run 禁止静默重开，已暂停父 Run 需随后手动恢复。
        </p>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Task ID</th>
                <th>Run (状态)</th>
                <th>预检判定</th>
                <th>原因</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="item in batchPreview.items" :key="item.taskId">
                <td><code>{{ item.taskId }}</code></td>
                <td><code>{{ item.runId || '-' }}</code> ({{ item.runState || '-' }})</td>
                <td><span class="badge" :class="stateBadgeClass(item.outcome)">{{ item.outcome }}</span></td>
                <td>
                  {{ item.reason || '-' }}
                  <span v-if="item.requiresResume" class="badge badge-warn" style="margin-left: 4px">需恢复 Run</span>
                  <RouterLink
                    v-if="item.outcome === 'BlockedCancelledRun'"
                    class="link-btn"
                    style="margin-left: 6px"
                    :to="{ name: 'runs', query: { launch: '1' } }"
                  >
                    新建 Run (P04)
                  </RouterLink>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <div class="form-row" style="justify-content: flex-end">
          <button type="button" class="btn" @click="batchPreview = null">取消</button>
          <button type="button" class="btn btn-primary" :disabled="batchBusy" @click="executeBatchReplay">
            {{ batchBusy ? '执行中…' : '确认受控批量重放' }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
