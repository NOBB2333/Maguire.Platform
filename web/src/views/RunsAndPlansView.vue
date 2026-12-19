<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import DynamicOperationForm, {
  type OperationDraftOutput,
} from '../components/DynamicOperationForm.vue'
import SideDrawer from '../components/SideDrawer.vue'
import { useMetricDrilldown } from '../composables/useMetricDrilldown'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  CoverageKind,
  LaunchRunTaskPayload,
  ManagedRunSummary,
  OperationReceipt,
  RuntimeRunProgress,
} from '../types/platform'
import { formatCoverageLabel, formatUtc, stateBadgeClass } from '../utils/format'

const CHUNK_SIZE = 50

const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()
const { parseDrilldownContextFromRoute } = useMetricDrilldown()

const runs = ref<ManagedRunSummary[]>([])
const nextCursor = ref<string | null>(null)
const hasMore = ref(false)
const cursorStack = ref<Array<string | undefined>>([undefined])
const currentCursor = ref<string | undefined>(undefined)
const coverage = ref<CoverageKind>('legacy-id-only')
const asOfUtc = ref('')
const loading = ref(false)
const error = ref('')
const receipt = ref<OperationReceipt<unknown> | null>(null)
const pendingStatusMessage = ref('')

// Filters (hydrated from route query / drilldowns)
const filters = reactive({
  spiderId: typeof route.query.spiderId === 'string' ? route.query.spiderId : '',
  spiderVersion: typeof route.query.spiderVersion === 'string' ? route.query.spiderVersion : '',
  state: typeof route.query.state === 'string' ? route.query.state : '',
  sourceKind: typeof route.query.sourceKind === 'string' ? route.query.sourceKind : '',
  planId: typeof route.query.planId === 'string' ? route.query.planId : '',
  timeField: typeof route.query.timeField === 'string' ? route.query.timeField : '',
  fromUtc: typeof route.query.fromUtc === 'string' ? route.query.fromUtc : '',
  toUtc: typeof route.query.toUtc === 'string' ? route.query.toUtc : '',
  limit: 25,
})

// Generic Run Launch Form
const showLaunchPanel = ref(route.query.launch === '1')
const sealOnFinish = ref(true)
const launching = ref(false)
const launchDraft = ref<OperationDraftOutput | null>(null)

// Quick Preview Drawer
const previewRun = ref<ManagedRunSummary | null>(null)
const previewProgress = ref<RuntimeRunProgress | null>(null)
const previewLoading = ref(false)

const canControl = computed(() => workspace.hasPermission('runs:control'))
const drillContext = computed(() => parseDrilldownContextFromRoute(route))

function onDraftChange(draft: OperationDraftOutput) {
  launchDraft.value = draft
}

async function loadRuns(targetCursor?: string, resetStack = false) {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  if (resetStack) {
    cursorStack.value = [undefined]
    targetCursor = undefined
  }
  currentCursor.value = targetCursor

  try {
    const page = await platformApi.listRunsPaged({
      tenantId: workspace.tenantId.value || undefined,
      spiderId: filters.spiderId.trim() || undefined,
      spiderVersion: filters.spiderVersion.trim() || undefined,
      state: filters.state || undefined,
      sourceKind: filters.sourceKind || undefined,
      planId: filters.planId.trim() || undefined,
      timeField: filters.timeField || undefined,
      fromUtc: filters.fromUtc.trim() || undefined,
      toUtc: filters.toUtc.trim() || undefined,
      cursor: targetCursor,
      limit: filters.limit,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    runs.value = Array.isArray(page.items) ? page.items : []
    nextCursor.value = page.nextCursor ?? null
    hasMore.value = Boolean(page.hasMore && page.nextCursor)
    coverage.value = page.coverage ?? 'complete'
    asOfUtc.value = page.asOfUtc ?? new Date().toISOString()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      await loadLegacyRuns(epoch)
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadLegacyRuns(epoch: number) {
  try {
    const legacy = await platformApi.listRuns()
    if (!workspace.isCurrentEpoch(epoch)) return
    runs.value = legacy.items
    nextCursor.value = null
    hasMore.value = false
    coverage.value = 'legacy-id-only'
    asOfUtc.value = new Date().toISOString()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }
}

function applyFilters() {
  void router.replace({
    name: 'runs',
    query: {
      ...(filters.spiderId.trim() ? { spiderId: filters.spiderId.trim() } : {}),
      ...(filters.spiderVersion.trim() ? { spiderVersion: filters.spiderVersion.trim() } : {}),
      ...(filters.state ? { state: filters.state } : {}),
      ...(filters.sourceKind ? { sourceKind: filters.sourceKind } : {}),
      ...(filters.planId.trim() ? { planId: filters.planId.trim() } : {}),
      ...(filters.timeField ? { timeField: filters.timeField } : {}),
      ...(filters.fromUtc.trim() ? { fromUtc: filters.fromUtc.trim() } : {}),
      ...(filters.toUtc.trim() ? { toUtc: filters.toUtc.trim() } : {}),
    },
  })
  void loadRuns(undefined, true)
}

function clearFilters() {
  filters.spiderId = ''
  filters.spiderVersion = ''
  filters.state = ''
  filters.sourceKind = ''
  filters.planId = ''
  filters.timeField = ''
  filters.fromUtc = ''
  filters.toUtc = ''
  applyFilters()
}

function goNextPage() {
  if (!nextCursor.value) return
  cursorStack.value.push(nextCursor.value)
  void loadRuns(nextCursor.value)
}

function goPrevPage() {
  if (cursorStack.value.length <= 1) return
  cursorStack.value.pop()
  const prev = cursorStack.value[cursorStack.value.length - 1]
  void loadRuns(prev)
}

function buildTaskPayloads(draft: OperationDraftOutput): LaunchRunTaskPayload[] {
  return draft.inputs.map((inp, idx) => ({
    kind: 'Operation',
    targetName: draft.operationId,
    sourceId: draft.dataSourceId || undefined,
    businessKey: draft.businessKeys[idx],
    input: inp,
  }))
}

async function launchRun() {
  const draft = launchDraft.value
  if (!draft || !draft.valid) {
    error.value = draft?.errors.join('；') || '请完善运行配置并通过预检'
    return
  }

  const epoch = workspace.contextEpoch.value
  launching.value = true
  error.value = ''
  receipt.value = null
  pendingStatusMessage.value = ''

  const allTasks = buildTaskPayloads(draft)
  const firstChunk = allTasks.slice(0, CHUNK_SIZE)
  const remaining = allTasks.slice(CHUNK_SIZE)
  const shouldSealImmediately = remaining.length === 0 && sealOnFinish.value

  try {
    const createRes = await platformApi.launchRunWithReceipt({
      spiderId: draft.spiderId,
      spiderVersion: draft.spiderVersion || undefined,
      dataSourceId: draft.dataSourceId || undefined,
      sealInput: shouldSealImmediately,
      tasks: firstChunk,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    receipt.value = createRes

    if (createRes.state === 'pending_confirmation' || !createRes.data) {
      pendingStatusMessage.value = '创建请求超时（待确认），请先刷新列表核对是否已生成 Run，避免重复创建。'
      return
    }

    const createdRunId = getRunId(createRes.data)
    if (!createdRunId) {
      pendingStatusMessage.value = '已收到创建响应但缺少 Run ID，请刷新列表核对。'
      return
    }

    // Chunked append for large batches, sealing strictly after the final chunk succeeds.
    for (let offset = 0; offset < remaining.length; offset += CHUNK_SIZE) {
      const chunk = remaining.slice(offset, offset + CHUNK_SIZE)
      const isLast = offset + CHUNK_SIZE >= remaining.length
      const appendRes = await platformApi.appendRunTasksWithReceipt(createdRunId, {
        tasks: chunk as unknown as Array<Record<string, unknown>>,
        seal: isLast && sealOnFinish.value,
      })
      if (!workspace.isCurrentEpoch(epoch)) return
      if (appendRes.state === 'pending_confirmation') {
        pendingStatusMessage.value = `Run ${createdRunId} 分批追加第 ${Math.floor(offset / CHUNK_SIZE) + 2} 批超时（待确认），未执行封口；请进入详情核对后再决定是否续传。`
        return
      }
    }

    showLaunchPanel.value = false
    await loadRuns(undefined, true)
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      launching.value = false
    }
  }
}

async function controlRunTwoStep(runId: string, action: 'pause' | 'resume' | 'cancel') {
  const epoch = workspace.contextEpoch.value
  error.value = ''
  receipt.value = null
  pendingStatusMessage.value = ''

  try {
    const res = await platformApi.controlRunWithReceipt(runId, action)
    if (!workspace.isCurrentEpoch(epoch)) return
    receipt.value = res
    if (res.state === 'pending_confirmation') {
      pendingStatusMessage.value = `命令 ${action} 超时（待确认），请刷新核对 Run ${runId} 实际状态。`
      return
    }
    const targetVerb = action === 'pause' ? '暂停' : action === 'resume' ? '恢复' : '取消'
    pendingStatusMessage.value = `已受理${targetVerb}指令（Run ${runId}），正在回查实际状态…`
    await loadRuns(currentCursor.value)
    const updated = runs.value.find((r) => getRunId(r) === runId)
    const actualState = updated ? getRunState(updated) : undefined
    if (actualState) {
      pendingStatusMessage.value = `已受理${targetVerb}指令 · 当前观测状态：${actualState}`
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }
}

function getRunId(row: ManagedRunSummary): string {
  return row.binding?.runId ?? row.liveRun?.runId ?? row.run?.runId ?? row.runId ?? ''
}

function getSpiderId(row: ManagedRunSummary): string {
  return row.binding?.spiderId ?? row.liveRun?.spiderId ?? row.run?.spiderId ?? ''
}

function getSpiderVersion(row: ManagedRunSummary): string {
  return row.binding?.spiderVersion ?? row.liveRun?.spiderVersion ?? row.run?.spiderVersion ?? ''
}

function getRunState(row: ManagedRunSummary): string {
  return row.liveProgress?.state ?? row.liveRun?.state ?? row.run?.state ?? row.binding?.state ?? '-'
}

function getSourceKind(row: ManagedRunSummary): string {
  return row.sourceKind ?? row.binding?.sourceKind ?? row.liveRun?.sourceKind ?? row.run?.sourceKind ?? (isExternalRow(row) ? 'External' : 'PlatformManual')
}

function getCreatedBy(row: ManagedRunSummary): string {
  const actor = row.createdBy ?? row.binding?.createdBy
  return isExternalRow(row) ? (actor || '外部调用方') : (actor || '-')
}

function getStartedAtUtc(row: ManagedRunSummary): string | null {
  return row.binding?.startedAtUtc ?? row.liveRun?.startedAtUtc ?? row.run?.startedAtUtc ?? null
}

function getTerminalAtUtc(row: ManagedRunSummary): string | null {
  return row.binding?.terminalAtUtc ?? row.liveRun?.terminalAtUtc ?? row.run?.terminalAtUtc ?? null
}

function getIsInputSealed(row: ManagedRunSummary): boolean {
  return Boolean(row.liveProgress?.isInputSealed ?? row.liveRun?.isInputSealed ?? row.run?.isInputSealed ?? row.binding?.isInputSealed)
}

function getDiscoveredCount(row: ManagedRunSummary): number | string {
  return row.liveProgress?.discovered ?? row.liveRun?.discoveredCount ?? row.run?.discoveredCount ?? row.taskCounts?.totalMaterializedTaskCount ?? '-'
}

function getSucceededCount(row: ManagedRunSummary): number | string {
  return row.liveProgress?.succeeded ?? row.taskCounts?.succeededCount ?? '-'
}

function getDeadCount(row: ManagedRunSummary): number | string {
  return row.liveProgress?.dead ?? row.taskCounts?.deadCount ?? '-'
}

function getReadOnlyReason(row: ManagedRunSummary): string | null {
  if (row.readOnlyReason) return row.readOnlyReason
  if (row.binding?.readOnlyReason) return row.binding.readOnlyReason
  if (isExternalRow(row) && (row.readOnly || row.isReadOnly)) {
    return '外部创建的 Run 未绑定平台授权数据源，仅允许只读观测。'
  }
  return null
}

async function openPreview(row: ManagedRunSummary) {
  const targetId = getRunId(row)
  if (!targetId) return
  previewRun.value = row
  previewProgress.value = row.liveProgress ?? null
  previewLoading.value = true
  try {
    previewProgress.value = await platformApi.getRunProgress(targetId)
  } catch {
    // keep cached summary if progress read fails
  } finally {
    previewLoading.value = false
  }
}

function isExternalRow(row: ManagedRunSummary): boolean {
  return Boolean(
    row.isExternal ||
    !row.binding ||
    row.binding.isExternal ||
    row.sourceKind === 'External' ||
    row.binding.sourceKind === 'External',
  )
}

function isReadOnlyRow(row: ManagedRunSummary): boolean {
  return Boolean(row.readOnly || row.isReadOnly || row.binding?.readOnlyReason || !canControl.value)
}

watch(
  () => [workspace.contextEpoch.value, workspace.refreshTick.value],
  () => void loadRuns(undefined, true),
)

onMounted(() => void loadRuns(undefined, true))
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
      {{ pendingStatusMessage || receipt.message }}
      <span class="muted-inline">({{ formatUtc(receipt.observedAtUtc) }})</span>
    </div>

    <div v-if="drillContext.hasHistoricalWindow || drillContext.hasRealtimeObservation" class="notice-banner notice-info">
      <span v-if="drillContext.hasHistoricalWindow">下钻区间 (UTC)：<code>{{ drillContext.windowLabel }}</code></span>
      <span v-if="drillContext.hasRealtimeObservation">
        <span v-if="drillContext.hasHistoricalWindow"> · </span>
        观测时刻：<code>{{ formatUtc(drillContext.asOfUtc) }}</code>
      </span>
    </div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P04 · 通用运行管理</h3>
          <p class="muted-note">
            游标分页列表（F01）· 支持发现外部创建的 Run（未映射授权数据源时保持只读，不将当前查看者记作创建者）。
          </p>
        </div>
        <div class="form-row">
          <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
            {{ formatCoverageLabel(coverage) }}
          </span>
          <button
            v-if="canControl"
            type="button"
            class="btn btn-primary"
            @click="showLaunchPanel = !showLaunchPanel"
          >
            {{ showLaunchPanel ? '收起发起表单' : '发起新运行' }}
          </button>
          <button type="button" class="btn" :disabled="loading" @click="loadRuns(currentCursor)">刷新</button>
        </div>
      </div>
    </div>

    <!-- Generic Run Launcher -->
    <div v-if="showLaunchPanel && canControl" class="card" style="display: flex; flex-direction: column; gap: 12px">
      <div class="split-row">
        <h3 class="card-title" style="margin: 0">发起通用 Run（动态表单 / JSON / 批量分批提交）</h3>
        <label class="stat-inline">
          <input v-model="sealOnFinish" type="checkbox" />
          全部批次提交完成后自动封口 (Seal Input)
        </label>
      </div>
      <DynamicOperationForm
        :initial-spider-id="filters.spiderId || undefined"
        :initial-version="filters.spiderVersion || undefined"
        allow-batch
        require-data-source
        @change="onDraftChange"
      />
      <div class="form-row" style="justify-content: flex-end">
        <button type="button" class="btn" @click="showLaunchPanel = false">取消</button>
        <button
          type="button"
          class="btn btn-primary"
          :disabled="launching || !launchDraft?.valid"
          @click="launchRun"
        >
          {{ launching ? '提交中…' : `确认发起（${launchDraft?.inputs.length ?? 0} 条输入）` }}
        </button>
      </div>
    </div>

    <!-- Filters -->
    <div class="card">
      <div class="form-row">
        <input v-model="filters.spiderId" placeholder="Spider ID" @keyup.enter="applyFilters" />
        <input v-model="filters.spiderVersion" placeholder="版本 (可选)" style="width: 110px" @keyup.enter="applyFilters" />
        <select v-model="filters.state">
          <option value="">全部状态</option>
          <option value="Created">Created</option>
          <option value="Running">Running</option>
          <option value="Pausing">Pausing</option>
          <option value="Paused">Paused</option>
          <option value="Succeeded">Succeeded</option>
          <option value="CompletedWithErrors">CompletedWithErrors</option>
          <option value="Failed">Failed</option>
          <option value="Cancelled">Cancelled</option>
        </select>
        <select v-model="filters.sourceKind">
          <option value="">全部来源</option>
          <option value="PlatformManual">PlatformManual</option>
          <option value="ManualPlan">ManualPlan</option>
          <option value="ScheduledPlan">ScheduledPlan</option>
          <option value="Rerun">Rerun</option>
          <option value="CustomerApi">CustomerApi</option>
          <option value="External">External</option>
          <option value="Cli">Cli</option>
        </select>
        <input v-model="filters.planId" placeholder="Plan ID" style="width: 140px" @keyup.enter="applyFilters" />
        <select v-model.number="filters.limit">
          <option :value="20">20 / 页</option>
          <option :value="25">25 / 页</option>
          <option :value="50">50 / 页</option>
          <option :value="100">100 / 页</option>
        </select>
        <button type="button" class="btn btn-primary" @click="applyFilters">筛选</button>
        <button type="button" class="btn" @click="clearFilters">重置</button>
      </div>
    </div>

    <!-- Cursor-paginated Runs Table -->
    <div class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <span class="muted-inline">
          第 {{ cursorStack.length }} 页 · 本页 {{ runs.length }} 条
          <span v-if="asOfUtc"> · 观测于 {{ formatUtc(asOfUtc) }}</span>
        </span>
        <div class="form-row">
          <button type="button" class="btn btn-sm" :disabled="loading || cursorStack.length <= 1" @click="goPrevPage">
            上一页
          </button>
          <button type="button" class="btn btn-sm" :disabled="loading || !hasMore" @click="goNextPage">
            下一页
          </button>
        </div>
      </div>

      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Run ID</th>
              <th>Spider / 版本</th>
              <th>来源 / 创建者</th>
              <th>状态</th>
              <th>发现 / 成功 / Dead</th>
              <th>完成率</th>
              <th>开始 / 结束 (UTC)</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="r in runs" :key="getRunId(r)">
              <td>
                <RouterLink v-if="getRunId(r)" class="link-btn" :to="{ name: 'run-detail', params: { runId: getRunId(r) } }">
                  <code>{{ getRunId(r) }}</code>
                </RouterLink>
                <code v-else>-</code>
              </td>
              <td>
                <RouterLink
                  v-if="getSpiderId(r)"
                  class="link-btn"
                  :to="{ name: 'spider-detail', params: { spiderId: getSpiderId(r) }, query: getSpiderVersion(r) ? { version: getSpiderVersion(r) } : undefined }"
                >
                  {{ getSpiderId(r) }}
                </RouterLink>
                <span v-else>-</span>
                <div class="muted-inline">v{{ getSpiderVersion(r) || '-' }}</div>
              </td>
              <td>
                <div class="cell-actions">
                  <span class="badge" :class="isExternalRow(r) ? 'badge-purple' : 'badge-neutral'">
                    {{ getSourceKind(r) }}
                  </span>
                  <span v-if="r.readOnly || r.isReadOnly || r.binding?.readOnlyReason" class="badge badge-warn">只读</span>
                </div>
                <div class="muted-inline">
                  {{ getCreatedBy(r) }}
                </div>
              </td>
              <td>
                <span class="badge" :class="stateBadgeClass(getRunState(r))">
                  {{ getRunState(r) }}
                </span>
              </td>
              <td>
                {{ getDiscoveredCount(r) }} /
                {{ getSucceededCount(r) }} /
                {{ getDeadCount(r) }}
              </td>
              <td>
                <span v-if="r.liveProgress?.completionPercentage != null">
                  {{ r.liveProgress.completionPercentage.toFixed(1) }}%
                </span>
                <span v-else class="muted-inline">未封口/未知</span>
              </td>
              <td>
                <div>启：{{ formatUtc(getStartedAtUtc(r)) }}</div>
                <div class="muted-inline">终：{{ formatUtc(getTerminalAtUtc(r)) }}</div>
              </td>
              <td>
                <div class="cell-actions">
                  <button type="button" class="btn btn-sm" @click="openPreview(r)">预览</button>
                  <RouterLink v-if="getRunId(r)" class="btn btn-sm" :to="{ name: 'run-detail', params: { runId: getRunId(r) } }">
                    详情
                  </RouterLink>
                  <template v-if="canControl && !isReadOnlyRow(r) && getRunId(r)">
                    <button type="button" class="btn btn-sm" @click="controlRunTwoStep(getRunId(r), 'pause')">暂停</button>
                    <button type="button" class="btn btn-sm" @click="controlRunTwoStep(getRunId(r), 'resume')">恢复</button>
                    <button type="button" class="btn btn-sm btn-danger" @click="controlRunTwoStep(getRunId(r), 'cancel')">取消</button>
                  </template>
                </div>
              </td>
            </tr>
            <tr v-if="!loading && runs.length === 0">
              <td colspan="8" class="muted-inline">暂无符合条件的 Run</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Quick Preview SideDrawer -->
    <SideDrawer
      :open="Boolean(previewRun)"
      :title="`Run 快速预览：${previewRun ? getRunId(previewRun) : ''}`"
      subtitle="快速预览抽屉 · 完整控制、追加任务与 SSE 事件流请进入详情页"
      @close="previewRun = null"
    >
      <template v-if="previewRun">
        <div class="kpi-grid">
          <div class="kpi-card">
            <div class="kpi-label">状态</div>
            <div class="kpi-value-sm">{{ previewProgress?.state ?? getRunState(previewRun) }}</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-label">封口状态</div>
            <div class="kpi-value-sm">{{ (previewProgress?.isInputSealed ?? getIsInputSealed(previewRun)) ? '已封口' : '未封口' }}</div>
          </div>
          <div class="kpi-card">
            <div class="kpi-label">成功 / Dead / 取消</div>
            <div class="kpi-value-sm">
              {{ previewProgress?.succeeded ?? previewRun.taskCounts?.succeededCount ?? '-' }} /
              {{ previewProgress?.dead ?? previewRun.taskCounts?.deadCount ?? '-' }} /
              {{ previewProgress?.cancelled ?? '-' }}
            </div>
          </div>
          <div class="kpi-card">
            <div class="kpi-label">完成率</div>
            <div class="kpi-value-sm">
              {{ previewProgress?.completionPercentage != null ? `${previewProgress.completionPercentage.toFixed(1)}%` : '未封口/未知' }}
            </div>
          </div>
        </div>
        <div v-if="previewLoading" class="muted-note">正在读取实时进度…</div>
        <div v-if="getReadOnlyReason(previewRun)" class="notice-banner notice-warn">
          只读原因：{{ getReadOnlyReason(previewRun) }}
        </div>
        <div v-if="getRunId(previewRun)" class="form-row">
          <RouterLink class="btn btn-primary btn-sm" :to="{ name: 'run-detail', params: { runId: getRunId(previewRun) } }">
            进入运行详情 (P04)
          </RouterLink>
          <RouterLink class="btn btn-sm" :to="{ name: 'failures', query: { runId: getRunId(previewRun) } }">
            查看任务 (P06)
          </RouterLink>
          <RouterLink class="btn btn-sm" :to="{ name: 'cluster', query: { runId: getRunId(previewRun) } }">
            参与节点 (P07)
          </RouterLink>
          <RouterLink class="btn btn-sm" :to="{ name: 'results', query: { runId: getRunId(previewRun) } }">
            结果与文件 (P10)
          </RouterLink>
        </div>
      </template>
    </SideDrawer>
  </div>
</template>
