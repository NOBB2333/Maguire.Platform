<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import DynamicOperationForm, {
  type OperationDraftOutput,
} from '../components/DynamicOperationForm.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  OperationReceipt,
  RunDetailResponse,
  RuntimeRunProgress,
} from '../types/platform'
import { formatUtc, scrubSecretsDeep, stateBadgeClass } from '../utils/format'

const props = defineProps<{ runId?: string }>()
const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()

const currentRunId = computed(
  () => props.runId ?? (typeof route.params.runId === 'string' ? route.params.runId : ''),
)

const detail = ref<RunDetailResponse | null>(null)
const progress = ref<RuntimeRunProgress | null>(null)
const loading = ref(false)
const error = ref('')
const receipt = ref<OperationReceipt<unknown> | null>(null)
const controlStageNote = ref('')

// Append & Seal panel
const showAppend = ref(false)
const sealOnAppend = ref(true)
const appending = ref(false)
const appendDraft = ref<OperationDraftOutput | null>(null)

// Rerun modal with secret scrubbing preview
const showRerunModal = ref(false)
const rerunning = ref(false)
const scrubbedPreviewJson = ref('{}')
const scrubbedRemovedKeys = ref<string[]>([])

// SSE stream
const sseConnected = ref(false)
const sseEvents = ref<string[]>([])
const lastEventId = ref<string | undefined>(undefined)

let sseController: AbortController | null = null
let unregisterStream: (() => void) | null = null

const canControl = computed(
  () =>
    workspace.hasPermission('runs:control') &&
    !detail.value?.readOnly &&
    !detail.value?.isReadOnly &&
    !detail.value?.binding?.readOnlyReason,
)

const effectiveSpiderId = computed(
  () => detail.value?.binding?.spiderId ?? detail.value?.liveRun?.spiderId ?? detail.value?.run?.spiderId ?? '',
)

const effectiveSpiderVersion = computed(
  () => detail.value?.binding?.spiderVersion ?? detail.value?.liveRun?.spiderVersion ?? detail.value?.run?.spiderVersion ?? '',
)

const effectivePlanId = computed(
  () => detail.value?.planId ?? detail.value?.binding?.planId ?? detail.value?.liveRun?.planId ?? detail.value?.run?.planId ?? '',
)

const effectiveState = computed(
  () => progress.value?.state ?? detail.value?.liveRun?.state ?? detail.value?.run?.state ?? detail.value?.binding?.state ?? '-',
)

const isSealed = computed(
  () =>
    progress.value?.isInputSealed ??
    detail.value?.liveRun?.isInputSealed ??
    detail.value?.run?.isInputSealed ??
    detail.value?.binding?.isInputSealed ??
    false,
)

function closeSse() {
  sseController?.abort()
  sseController = null
  unregisterStream?.()
  unregisterStream = null
  sseConnected.value = false
}

async function loadDetailAndProgress() {
  const id = currentRunId.value.trim()
  if (!id) return
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const [detailRes, progressRes] = await Promise.all([
      platformApi.getRunDetail(id).catch((err) => {
        if (isAbortLikeError(err)) throw err
        if (isEndpointUnavailableError(err)) return null
        return null
      }),
      platformApi.getRunProgress(id),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    detail.value = detailRes
    progress.value = progressRes
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function handleControl(action: 'pause' | 'resume' | 'cancel') {
  const id = currentRunId.value.trim()
  if (!id) return
  const epoch = workspace.contextEpoch.value
  error.value = ''
  receipt.value = null
  controlStageNote.value = ''

  const verb = action === 'pause' ? '暂停' : action === 'resume' ? '恢复' : '取消'
  const expected = action === 'pause' ? 'Paused' : action === 'resume' ? 'Running' : 'Cancelled'

  try {
    const res = await platformApi.controlRunWithReceipt(id, action)
    if (!workspace.isCurrentEpoch(epoch)) return
    receipt.value = res
    if (res.state === 'pending_confirmation') {
      controlStageNote.value = `${verb}指令超时（待确认），请点击「刷新进度」核对实际状态。`
      return
    }
    controlStageNote.value = `已受理${verb}指令，等待状态收敛至 ${expected}…`
    await loadDetailAndProgress()
    if (!workspace.isCurrentEpoch(epoch)) return
    if (progress.value?.state === expected) {
      controlStageNote.value = `已确认状态变更为 ${progress.value.state}。`
    } else {
      controlStageNote.value = `已受理${verb}指令，当前观测状态仍为 ${progress.value?.state ?? '未知'}（请稍后刷新或订阅 SSE 查看过渡）。`
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }
}

async function submitAppend() {
  const id = currentRunId.value.trim()
  const draft = appendDraft.value
  if (!id || !draft || !draft.valid) {
    error.value = draft?.errors.join('；') || '请完善追加任务内容'
    return
  }
  const epoch = workspace.contextEpoch.value
  appending.value = true
  error.value = ''
  receipt.value = null
  try {
    const tasks = draft.inputs.map((inp, idx) => ({
      kind: 'Operation',
      targetName: draft.operationId,
      sourceId: draft.dataSourceId || undefined,
      businessKey: draft.businessKeys[idx],
      input: inp,
    }))
    const res = await platformApi.appendRunTasksWithReceipt(id, {
      tasks,
      seal: sealOnAppend.value,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    receipt.value = res
    if (res.state === 'pending_confirmation') {
      controlStageNote.value = '追加任务超时（待确认），未确认幂等前请先核对任务列表再决定是否重发。'
      return
    }
    showAppend.value = false
    await loadDetailAndProgress()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      appending.value = false
    }
  }
}

async function openRerunModal() {
  const id = currentRunId.value.trim()
  const basePreview: Record<string, unknown> =
    detail.value?.scrubbedInputPreview && Object.keys(detail.value.scrubbedInputPreview).length > 0
      ? { ...detail.value.scrubbedInputPreview }
      : {
          sourceRunId: id,
          spiderId: effectiveSpiderId.value || undefined,
          spiderVersion: effectiveSpiderVersion.value || undefined,
          solutionId: detail.value?.binding?.solutionId ?? detail.value?.liveRun?.solutionId ?? detail.value?.run?.solutionId ?? undefined,
          dataSourceId: detail.value?.binding?.dataSourceId ?? undefined,
          sealInput: true,
        }

  if (id && !detail.value?.scrubbedInputPreview) {
    try {
      const sampleTasks = await platformApi.getRunTasks(id, undefined, undefined, { limit: 5 })
      if (sampleTasks.items.length > 0) {
        basePreview.sampleTasks = sampleTasks.items.map((t) => ({
          kind: t.kind,
          targetName: t.targetName,
          businessKey: t.businessKey ?? undefined,
          sourceId: t.sourceId || undefined,
        }))
      }
    } catch {
      // keep run metadata summary if tasks lookup is unavailable
    }
  }

  const { scrubbed, removedKeys } = scrubSecretsDeep(basePreview)
  scrubbedPreviewJson.value = JSON.stringify(scrubbed, null, 2)
  scrubbedRemovedKeys.value = removedKeys
  showRerunModal.value = true
}

async function confirmRerun() {
  const id = currentRunId.value.trim()
  if (!id) return
  const epoch = workspace.contextEpoch.value
  rerunning.value = true
  error.value = ''
  receipt.value = null
  try {
    const res = await platformApi.rerunRunWithReceipt(id, { sealInput: true })
    if (!workspace.isCurrentEpoch(epoch)) return
    showRerunModal.value = false
    receipt.value = res
    const nextRunId = res.data?.binding?.runId ?? res.data?.liveRun?.runId ?? res.data?.run?.runId ?? res.data?.runId
    if (res.state !== 'pending_confirmation' && nextRunId) {
      await router.push({ name: 'run-detail', params: { runId: nextRunId } })
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      rerunning.value = false
    }
  }
}

async function startSse() {
  const id = currentRunId.value.trim()
  if (!id) return
  closeSse()
  const controller = new AbortController()
  sseController = controller
  unregisterStream = workspace.registerScopedStream(() => controller.abort())
  sseConnected.value = true
  error.value = ''

  try {
    await platformApi.streamRunEvents(
      id,
      (ev) => {
        if (ev.id) lastEventId.value = ev.id
        sseEvents.value.unshift(`[${ev.id ?? '-'}] ${ev.event}: ${ev.data}`)
        if (sseEvents.value.length > 80) {
          sseEvents.value.pop()
        }
        // Refresh progress on terminal/state transition events
        if (ev.event.includes('state') || ev.event.includes('pause') || ev.event.includes('complete')) {
          void loadDetailAndProgress()
        }
      },
      controller.signal,
      { lastEventId: lastEventId.value },
    )
  } catch (e) {
    if (!controller.signal.aborted && !isAbortLikeError(e)) {
      error.value = `SSE 断开：${(e as Error).message}（可用当前 Last-Event-ID 续接或点击刷新进度）`
    }
  } finally {
    if (sseController === controller) {
      closeSse()
    }
  }
}

watch(currentRunId, () => {
  closeSse()
  sseEvents.value = []
  lastEventId.value = undefined
  receipt.value = null
  controlStageNote.value = ''
  void loadDetailAndProgress()
})

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], loadDetailAndProgress)

onMounted(loadDetailAndProgress)
onBeforeUnmount(closeSse)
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
      {{ controlStageNote || receipt.message }}
      <span class="muted-inline">({{ formatUtc(receipt.observedAtUtc) }})</span>
    </div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">
            P04 · 运行详情：<code>{{ currentRunId }}</code>
            <span class="badge" :class="stateBadgeClass(effectiveState)" style="margin-left: 8px">
              {{ effectiveState }}
            </span>
            <span v-if="detail?.isExternal" class="badge badge-purple" style="margin-left: 6px">外部 Run</span>
            <span v-if="detail?.readOnly || detail?.isReadOnly" class="badge badge-warn" style="margin-left: 6px">只读</span>
          </h3>
          <p class="muted-note">
            <span v-if="effectiveSpiderId">
              Spider: <code>{{ effectiveSpiderId }}</code> @ <code>{{ effectiveSpiderVersion || '-' }}</code>
              · 来源: {{ detail?.sourceKind ?? detail?.binding?.sourceKind ?? detail?.liveRun?.sourceKind ?? (detail?.isExternal ? 'External' : 'PlatformManual') }}
              · 创建者: {{ detail?.isExternal ? (detail?.createdBy || detail?.binding?.createdBy || '外部调用方') : (detail?.createdBy || detail?.binding?.createdBy || '-') }}
            </span>
            <span v-else>独立 URL 详情页，刷新不丢上下文；离开页面自动关闭 SSE 连接。</span>
          </p>
        </div>

        <div class="form-row">
          <RouterLink class="btn btn-sm" :to="{ name: 'runs' }">返回列表</RouterLink>
          <button type="button" class="btn btn-sm" :disabled="loading" @click="loadDetailAndProgress">刷新进度</button>
          <template v-if="canControl">
            <button type="button" class="btn btn-sm" :disabled="isSealed" @click="showAppend = !showAppend">
              {{ showAppend ? '收起追加' : '追加任务' }}
            </button>
            <button type="button" class="btn btn-sm" @click="openRerunModal">复制配置重新运行</button>
            <button type="button" class="btn btn-sm" @click="handleControl('pause')">暂停</button>
            <button type="button" class="btn btn-sm" @click="handleControl('resume')">恢复</button>
            <button type="button" class="btn btn-sm btn-danger" @click="handleControl('cancel')">取消</button>
          </template>
        </div>
      </div>

      <div v-if="detail?.readOnlyReason" class="notice-banner notice-warn" style="margin-top: 10px">
        只读提示：{{ detail.readOnlyReason }}
      </div>
    </div>

    <div v-if="progress" class="kpi-grid">
      <div class="kpi-card">
        <div class="kpi-label">当前状态 / 封口</div>
        <div class="kpi-value-sm">{{ progress.state }} / {{ progress.isInputSealed ? '已封口' : '未封口' }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">已发现 / 已准入 / 去重</div>
        <div class="kpi-value-sm">{{ progress.discovered }} / {{ progress.admitted }} / {{ progress.duplicate }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">Ready / Leased / Running</div>
        <div class="kpi-value-sm">{{ progress.ready }} / {{ progress.leased }} / {{ progress.running }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">成功 / Dead / 取消 / 重试等待</div>
        <div class="kpi-value-sm">
          {{ progress.succeeded }} / {{ progress.dead }} / {{ progress.cancelled }} / {{ progress.retryWait }}
        </div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">完成率（动态未封口可为空）</div>
        <div class="kpi-value-sm">
          {{ progress.completionPercentage != null ? `${progress.completionPercentage.toFixed(1)}%` : '未封口/未知' }}
        </div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">开始 / 终止时刻 (UTC)</div>
        <div class="kpi-sub">
          启：{{ formatUtc(detail?.binding?.startedAtUtc ?? detail?.liveRun?.startedAtUtc) }}<br />
          终：{{ formatUtc(detail?.binding?.terminalAtUtc ?? detail?.liveRun?.terminalAtUtc) }}
        </div>
      </div>
    </div>

    <!-- Append Tasks Form -->
    <div v-if="showAppend && canControl" class="card" style="display: flex; flex-direction: column; gap: 12px">
      <div class="split-row">
        <h3 class="card-title" style="margin: 0">追加任务至 Run <code>{{ currentRunId }}</code></h3>
        <label class="stat-inline">
          <input v-model="sealOnAppend" type="checkbox" />
          提交后立即封口 (Seal)
        </label>
      </div>
      <DynamicOperationForm
        :initial-spider-id="detail?.binding?.spiderId"
        :initial-version="detail?.binding?.spiderVersion"
        :initial-data-source-id="detail?.binding?.dataSourceId ?? undefined"
        allow-batch
        require-data-source
        @change="appendDraft = $event"
      />
      <div class="form-row" style="justify-content: flex-end">
        <button type="button" class="btn" @click="showAppend = false">取消</button>
        <button type="button" class="btn btn-primary" :disabled="appending || !appendDraft?.valid" @click="submitAppend">
          {{ appending ? '追加中…' : '提交追加' }}
        </button>
      </div>
    </div>

    <!-- Cross-module Navigation -->
    <div class="card">
      <h3 class="card-title">关联模块下钻</h3>
      <div class="form-row">
        <RouterLink class="btn" :to="{ name: 'failures', query: { runId: currentRunId, mode: 'current' } }">
          任务与失败重放 (P06)
        </RouterLink>
        <RouterLink class="btn" :to="{ name: 'cluster', query: { runId: currentRunId } }">
          参与节点与协同图 (P07)
        </RouterLink>
        <RouterLink class="btn" :to="{ name: 'activity', query: { runId: currentRunId } }">
          阶段活动 (P09)
        </RouterLink>
        <RouterLink class="btn" :to="{ name: 'results', query: { runId: currentRunId } }">
          结果与文件 (P10)
        </RouterLink>
        <RouterLink
          v-if="effectiveSpiderId"
          class="btn"
          :to="{ name: 'spider-detail', params: { spiderId: effectiveSpiderId }, query: effectiveSpiderVersion ? { version: effectiveSpiderVersion } : undefined }"
        >
          Spider 详情 (P02)
        </RouterLink>
        <RouterLink
          v-if="effectivePlanId"
          class="btn"
          :to="{ name: 'plan-detail', params: { planId: effectivePlanId } }"
        >
          来源计划 (P05)
        </RouterLink>
      </div>
    </div>

    <!-- Single-Run SSE Stream -->
    <div class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <div>
          <h3 class="card-title" style="margin: 0">单 Run SSE 实时事件流</h3>
          <p class="muted-note">
            当前续接游标 (Last-Event-ID)：<code>{{ lastEventId ?? '无（从最新/起始事件订阅）' }}</code>
          </p>
        </div>
        <div class="form-row">
          <span class="badge" :class="sseConnected ? 'badge-ok' : 'badge-neutral'">
            {{ sseConnected ? '已连接' : '未连接' }}
          </span>
          <button v-if="!sseConnected" type="button" class="btn btn-primary" @click="startSse">
            {{ lastEventId ? '续接事件流' : '订阅事件流' }}
          </button>
          <button v-else type="button" class="btn" @click="closeSse">断开连接</button>
        </div>
      </div>
      <pre class="mono-box">{{ sseEvents.join('\n') || '点击「订阅事件流」接收当前 Run 实时事件…' }}</pre>
    </div>

    <!-- Secret-scrubbed Rerun Modal -->
    <div v-if="showRerunModal" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="复制配置重新运行">
      <div class="modal-panel">
        <h3 class="card-title" style="margin: 0">复制配置重新运行（创建新 Run）</h3>
        <p class="muted-note">原 Run 记录完整保留。重新运行将创建一个全新 Run ID，并已自动清除输入中的敏感字段。</p>
        <div v-if="scrubbedRemovedKeys.length > 0" class="notice-banner notice-warn">
          已脱敏清除以下敏感键：<code>{{ scrubbedRemovedKeys.join(', ') }}</code>
        </div>
        <pre class="mono-box">{{ scrubbedPreviewJson }}</pre>
        <div class="form-row" style="justify-content: flex-end">
          <button type="button" class="btn" @click="showRerunModal = false">取消</button>
          <button type="button" class="btn btn-primary" :disabled="rerunning" @click="confirmRerun">
            {{ rerunning ? '创建中…' : '确认创建新 Run' }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
